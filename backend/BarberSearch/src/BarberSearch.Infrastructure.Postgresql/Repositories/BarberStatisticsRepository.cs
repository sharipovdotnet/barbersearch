using System.Runtime.CompilerServices;
using BarberSearch.Application.BarberStatistics;
using BarberSearch.Application.Common;
using BarberSearch.Domain.Bookings;
using Microsoft.EntityFrameworkCore;

namespace BarberSearch.Infrastructure.Postgresql.Repositories;

/// <summary>
/// Агрегатное чтение статистики мастера из PostgreSQL.
/// </summary>
/// <remarks>
/// <para>
/// Cross-aggregate read: срез собирает брони, профиль, салоны, услуги и отзывы мастера,
/// поэтому живёт отдельным репозиторием, как админская сводка. Только чтение — мутаций,
/// аудита и кеша здесь нет.
/// </para>
/// <para>
/// Все запросы выполняются <b>последовательно</b>: <see cref="ApplicationDbContext"/>
/// (и <c>DbContext</c> вообще) не потокобезопасен, поэтому <c>Task.WhenAll</c> запрещён.
/// Период задан локальными календарными днями салона: пояс разрешается первым чтением
/// и одним и тем же значением уходит параметром <c>{zone}</c> во все запросы снимка.
/// </para>
/// <para>
/// Предыдущий период считается всегда, даже при <c>compare = false</c>: репозиторий не решает,
/// что скрыть, — это делает обработчик при маппинге. Значения периода, пояса и статусов уходят
/// параметрами (<c>SqlQuery</c> с интерполяцией); склейки значений в SQL нет. Единственный
/// текстовый фрагмент — <see cref="GUEST_IDENTITY_SQL"/>: это константа SQL, а не данные,
/// поэтому она вклеена в формат запроса на этапе компиляции (см. <see cref="CLIENTS_SQL"/>).
/// </para>
/// <para>
/// «Визит» во всех запросах, кроме явно названных счётчиков, — только <c>Completed</c>.
/// Схема не меняется: индексы и миграции этому срезу не нужны.
/// </para>
/// </remarks>
public sealed class BarberStatisticsRepository : IBarberStatisticsRepository
{
    private const int TOP_LIMIT = 5;

    private const string PENDING_STATUS = nameof(BookingStatus.Pending);
    private const string CONFIRMED_STATUS = nameof(BookingStatus.Confirmed);
    private const string CANCELLED_STATUS = nameof(BookingStatus.Cancelled);
    private const string COMPLETED_STATUS = nameof(BookingStatus.Completed);
    private const string NO_SHOW_STATUS = nameof(BookingStatus.NoShow);

    private const string UTC = "UTC";

    /// <summary>
    /// Идентичность гостя для клиентских счётчиков: последние десять цифр телефона.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Домен (<c>Booking.Create</c> → <see cref="BarberSearch.Domain.Common.ValueObjects.PhoneNumber"/>)
    /// проверяет номер, но хранит исходную обрезанную запись, а не канонический вид:
    /// <c>+7 999 123-45-67</c>, <c>8 (999) 123-45-67</c> и <c>9991234567</c> — один клиент.
    /// Поэтому нормализация обязательна в SQL, а не в C#: сравнение идёт по последним десяти
    /// цифрам национального номера — общей части канонического вида <c>PhoneNumber</c>.
    /// </para>
    /// <para>
    /// <c>NULLIF(…, '')</c> важен: если после чистки цифр не осталось (легаси-мусор в
    /// <c>guest_phone</c>), идентичности нет, и такие визиты не схлопываются в одного
    /// фантомного клиента. Гость, позже заведший аккаунт, остаётся другим клиентом:
    /// связать <c>user_id</c> с телефоном гостя нечем.
    /// </para>
    /// </remarks>
    private const string GUEST_IDENTITY_SQL =
        "'g:' || NULLIF(right(regexp_replace(btrim(b.guest_phone), '[^0-9]', '', 'g'), 10), '')";

    /// <summary>
    /// Шаблон клиентского запроса: один проход по <c>Completed</c>-визитам мастера.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Позиционные параметры: <c>{0}</c> — профиль, <c>{1}</c> — салон (<c>null</c> — все),
    /// <c>{2}</c> — IANA-пояс салона, <c>{3}</c> — статус <c>Completed</c>, <c>{4}</c> — <c>from</c>,
    /// <c>{5}</c> — <c>to</c>, <c>{6}</c> — <c>previous.from</c>. Значения уходят параметрами через
    /// <see cref="FormattableStringFactory"/>: <see cref="GUEST_IDENTITY_SQL"/> вклеена в формат
    /// на этапе компиляции, а не собрана из данных.
    /// </para>
    /// <para>
    /// <c>completed_visits</c> — история визитов мастера (и салона при <c>salonId</c>) до конца
    /// текущего периода. «Новый» и «повторный» — <c>NOT EXISTS</c>/<c>EXISTS</c> по локальным дням
    /// <b>до</b> <c>from</c> (для предыдущего периода — до <c>previous.from</c>), поэтому
    /// <c>new + returning = withVisit</c> выполняется по построению. Гость без цифр в телефоне
    /// получает <c>null</c>-идентичность: в клиентов он не попадает, но в <c>guestVisits</c>
    /// остаётся — это визит, а не клиент.
    /// </para>
    /// </remarks>
    private const string CLIENTS_SQL = $$"""
        WITH completed_visits AS (
            SELECT
                b.user_id,
                (b.start_at AT TIME ZONE {2})::date AS local_date,
                CASE
                    WHEN b.user_id IS NOT NULL THEN 'u:' || b.user_id::text
                    ELSE {{GUEST_IDENTITY_SQL}}
                END AS identity
            FROM bookings b
            WHERE b.barber_profile_id = {0}
              AND ({1}::uuid IS NULL OR b.salon_id = {1})
              AND b.status = {3}
              AND b.start_at < ((({5}::date + 2)::timestamp) AT TIME ZONE 'UTC')
        ),
        current_clients AS (
            SELECT DISTINCT identity
            FROM completed_visits
            WHERE local_date BETWEEN {4} AND {5}
              AND identity IS NOT NULL
        ),
        previous_clients AS (
            SELECT DISTINCT identity
            FROM completed_visits
            WHERE local_date BETWEEN {6} AND ({4}::date - 1)
              AND identity IS NOT NULL
        )
        SELECT
            (SELECT count(*) FROM current_clients)::int AS "WithVisit",
            (SELECT count(*) FROM current_clients c
             WHERE NOT EXISTS (
                 SELECT 1
                 FROM completed_visits p
                 WHERE p.identity = c.identity
                   AND p.local_date < {4}))::int AS "New",
            (SELECT count(*) FROM current_clients c
             WHERE EXISTS (
                 SELECT 1
                 FROM completed_visits p
                 WHERE p.identity = c.identity
                   AND p.local_date < {4}))::int AS "Returning",
            (SELECT count(*) FROM completed_visits
             WHERE user_id IS NULL
               AND local_date BETWEEN {4} AND {5})::int AS "GuestVisits",
            (SELECT count(*) FROM previous_clients)::int AS "PreviousWithVisit",
            (SELECT count(*) FROM previous_clients c
             WHERE NOT EXISTS (
                 SELECT 1
                 FROM completed_visits p
                 WHERE p.identity = c.identity
                   AND p.local_date < {6}))::int AS "PreviousNew",
            (SELECT count(*) FROM previous_clients c
             WHERE EXISTS (
                 SELECT 1
                 FROM completed_visits p
                 WHERE p.identity = c.identity
                   AND p.local_date < {6}))::int AS "PreviousReturning",
            (SELECT count(*) FROM completed_visits
             WHERE user_id IS NULL
               AND local_date BETWEEN {6} AND ({4}::date - 1))::int AS "PreviousGuestVisits"
        """;

    private readonly ApplicationDbContext _context;

    public BarberStatisticsRepository(ApplicationDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;
    }

    /// <inheritdoc />
    public async Task<BarberStatisticsSnapshot> ReadAsync(
        BarberStatisticsFilters filters,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filters);

        var timeZoneId = await ReadScopeAsync(filters, ct);
        var counters = await ReadOverviewAsync(filters, timeZoneId, ct);
        var series = await ReadSeriesAsync(filters, timeZoneId, ct);
        var weekdays = await ReadWeekdaysAsync(filters, timeZoneId, ct);
        var clients = await ReadClientsAsync(filters, timeZoneId, ct);
        var services = await ReadServicesAsync(filters, timeZoneId, ct);
        var salons = await ReadSalonsAsync(filters, timeZoneId, ct);
        var quality = await ReadQualityAsync(filters, timeZoneId, ct);
        var attention = await ReadAttentionAsync(filters, ct);

        return new BarberStatisticsSnapshot(
            TimeZoneId: timeZoneId,
            Counters: counters,
            Series: series,
            Clients: clients,
            Weekdays: weekdays,
            Services: services,
            Salons: salons,
            Quality: quality,
            Attention: attention);
    }

    /// <summary>
    /// Пояс салона для всего снимка: явный салон, иначе основной, иначе первый по имени.
    /// </summary>
    /// <remarks>
    /// В <c>barber_profiles</c> основного салона нет — он живёт флагом <c>barber_salons.is_primary</c>
    /// (частичное ограничение «не больше одного», но не «ровно один»). Салонов у профиля может
    /// не быть вовсе: тогда <c>UTC</c>. Сохранённый пояс отдаётся как есть, но сначала проверяется
    /// <see cref="SalonTimeZone.TryResolve"/>: неразрешимая строка превратилась бы в ошибку
    /// <c>AT TIME ZONE</c>, поэтому для неё снимок считается и отдаётся как <c>UTC</c>.
    /// </remarks>
    private async Task<string> ReadScopeAsync(
        BarberStatisticsFilters filters,
        CancellationToken cancellationToken)
    {
        var row = await _context.Database.SqlQuery<ScopeRow>($"""
            SELECT
                s.time_zone_id AS "TimeZoneId"
            FROM barber_salons bs
            JOIN salons s ON s.id = bs.salon_id
            WHERE bs.barber_profile_id = {filters.BarberProfileId}
              AND ({filters.SalonId}::uuid IS NULL OR bs.salon_id = {filters.SalonId})
            ORDER BY bs.is_primary DESC, s.name, s.id
            LIMIT 1
            """)
            .FirstOrDefaultAsync(cancellationToken);

        if (row?.TimeZoneId is not { } candidate
            || !SalonTimeZone.TryResolve(candidate, out _))
        {
            return UTC;
        }

        return candidate;
    }

    /// <summary>
    /// Обзор: визиты, оборот, созданные брони, отмены и неявки за оба периода одним проходом.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Один скан <c>bookings</c> с <c>FILTER</c>: текущий и предыдущий периоды считаются вместе,
    /// как в админской сводке. Внешнее окно — грубое и заведомо широкое (±1 сутки от локальных
    /// границ): оно оставляет диапазон по <c>start_at</c> индексным, а точную семантику задаёт
    /// локальная дата <c>(… AT TIME ZONE {zone})::date</c>.
    /// </para>
    /// <para>
    /// <c>bookingsCreated</c> — брони, <b>созданные</b> в периоде, любого статуса: фильтра по
    /// статусу нет, поэтому внешнее окно объединено по <c>start_at</c> и <c>created_at</c>.
    /// Отмены и неявки считаются по <c>start_at</c>, знаменатель неявок — <c>Completed + NoShow</c>.
    /// </para>
    /// </remarks>
    private async Task<BarberStatisticsCounters> ReadOverviewAsync(
        BarberStatisticsFilters filters,
        string timeZoneId,
        CancellationToken cancellationToken)
    {
        var from = filters.From;
        var to = filters.To;
        var previousFrom = filters.PreviousFrom;
        var previousTo = filters.PreviousTo;

        var row = await _context.Database.SqlQuery<CountersRow>($"""
            SELECT
                count(*) FILTER (
                    WHERE status = {COMPLETED_STATUS}
                      AND (start_at AT TIME ZONE {timeZoneId})::date BETWEEN {from} AND {to})::int AS "Visits",
                COALESCE(sum(price) FILTER (
                    WHERE status = {COMPLETED_STATUS}
                      AND (start_at AT TIME ZONE {timeZoneId})::date BETWEEN {from} AND {to}), 0)::numeric AS "Turnover",
                count(*) FILTER (
                    WHERE (created_at AT TIME ZONE {timeZoneId})::date BETWEEN {from} AND {to})::int AS "BookingsCreated",
                count(*) FILTER (
                    WHERE status = {CANCELLED_STATUS}
                      AND (start_at AT TIME ZONE {timeZoneId})::date BETWEEN {from} AND {to})::int AS "Cancellations",
                count(*) FILTER (
                    WHERE status = {NO_SHOW_STATUS}
                      AND (start_at AT TIME ZONE {timeZoneId})::date BETWEEN {from} AND {to})::int AS "NoShowCount",
                count(*) FILTER (
                    WHERE status IN ({COMPLETED_STATUS}, {NO_SHOW_STATUS})
                      AND (start_at AT TIME ZONE {timeZoneId})::date BETWEEN {from} AND {to})::int AS "NoShowSample",
                count(*) FILTER (
                    WHERE status = {COMPLETED_STATUS}
                      AND (start_at AT TIME ZONE {timeZoneId})::date BETWEEN {previousFrom} AND {previousTo})::int AS "PreviousVisits",
                COALESCE(sum(price) FILTER (
                    WHERE status = {COMPLETED_STATUS}
                      AND (start_at AT TIME ZONE {timeZoneId})::date BETWEEN {previousFrom} AND {previousTo}), 0)::numeric AS "PreviousTurnover",
                count(*) FILTER (
                    WHERE (created_at AT TIME ZONE {timeZoneId})::date BETWEEN {previousFrom} AND {previousTo})::int AS "PreviousBookingsCreated",
                count(*) FILTER (
                    WHERE status = {CANCELLED_STATUS}
                      AND (start_at AT TIME ZONE {timeZoneId})::date BETWEEN {previousFrom} AND {previousTo})::int AS "PreviousCancellations",
                count(*) FILTER (
                    WHERE status = {NO_SHOW_STATUS}
                      AND (start_at AT TIME ZONE {timeZoneId})::date BETWEEN {previousFrom} AND {previousTo})::int AS "PreviousNoShowCount",
                count(*) FILTER (
                    WHERE status IN ({COMPLETED_STATUS}, {NO_SHOW_STATUS})
                      AND (start_at AT TIME ZONE {timeZoneId})::date BETWEEN {previousFrom} AND {previousTo})::int AS "PreviousNoShowSample"
            FROM bookings b
            WHERE b.barber_profile_id = {filters.BarberProfileId}
              AND ({filters.SalonId}::uuid IS NULL OR b.salon_id = {filters.SalonId})
              AND (
                  (b.start_at >= (({previousFrom}::date - 1)::timestamp AT TIME ZONE 'UTC')
                   AND b.start_at <  ((({to}::date + 2)::timestamp) AT TIME ZONE 'UTC'))
                  OR
                  (b.created_at >= (({previousFrom}::date - 1)::timestamp AT TIME ZONE 'UTC')
                   AND b.created_at <  ((({to}::date + 2)::timestamp) AT TIME ZONE 'UTC'))
              )
            """)
            .SingleAsync(cancellationToken);

        return new BarberStatisticsCounters(
            Visits: row.Visits,
            Turnover: row.Turnover,
            BookingsCreated: row.BookingsCreated,
            Cancellations: row.Cancellations,
            NoShowCount: row.NoShowCount,
            NoShowSample: row.NoShowSample,
            PreviousVisits: row.PreviousVisits,
            PreviousTurnover: row.PreviousTurnover,
            PreviousBookingsCreated: row.PreviousBookingsCreated,
            PreviousCancellations: row.PreviousCancellations,
            PreviousNoShowCount: row.PreviousNoShowCount,
            PreviousNoShowSample: row.PreviousNoShowSample);
    }

    /// <summary>
    /// Разреженный ряд: <c>created</c> по <c>created_at</c>, <c>completed</c> по <c>start_at</c>.
    /// </summary>
    /// <remarks>
    /// Оба потока раскладываются по одному и тому же локальному дню
    /// <c>(… AT TIME ZONE {zone})::date</c>. Недельные бакеты здесь не считаются — только
    /// непустые дни: обработчик сам складывает их в ISO-недели и добавляет пропуски нулями.
    /// </remarks>
    private async Task<IReadOnlyList<BarberStatisticsSeriesBucket>> ReadSeriesAsync(
        BarberStatisticsFilters filters,
        string timeZoneId,
        CancellationToken cancellationToken)
    {
        var from = filters.From;
        var to = filters.To;

        var rows = await _context.Database.SqlQuery<SeriesRow>($"""
            SELECT
                point.local_date AS "Date",
                sum(point.created)::int AS "Created",
                sum(point.completed)::int AS "Completed"
            FROM (
                SELECT
                    (b.created_at AT TIME ZONE {timeZoneId})::date AS local_date,
                    1 AS created,
                    0 AS completed
                FROM bookings b
                WHERE b.barber_profile_id = {filters.BarberProfileId}
                  AND ({filters.SalonId}::uuid IS NULL OR b.salon_id = {filters.SalonId})
                  AND b.created_at >= (({from}::date - 1)::timestamp AT TIME ZONE 'UTC')
                  AND b.created_at <  ((({to}::date + 2)::timestamp) AT TIME ZONE 'UTC')
                  AND (b.created_at AT TIME ZONE {timeZoneId})::date BETWEEN {from} AND {to}

                UNION ALL

                SELECT
                    (b.start_at AT TIME ZONE {timeZoneId})::date,
                    0,
                    1
                FROM bookings b
                WHERE b.barber_profile_id = {filters.BarberProfileId}
                  AND ({filters.SalonId}::uuid IS NULL OR b.salon_id = {filters.SalonId})
                  AND b.status = {COMPLETED_STATUS}
                  AND b.start_at >= (({from}::date - 1)::timestamp AT TIME ZONE 'UTC')
                  AND b.start_at <  ((({to}::date + 2)::timestamp) AT TIME ZONE 'UTC')
                  AND (b.start_at AT TIME ZONE {timeZoneId})::date BETWEEN {from} AND {to}
            ) AS point
            GROUP BY point.local_date
            ORDER BY point.local_date
            """)
            .ToListAsync(cancellationToken);

        return rows
            .Select(row => new BarberStatisticsSeriesBucket(
                row.Date,
                row.Created,
                row.Completed))
            .ToList();
    }

    /// <summary>
    /// Визиты периода по ISO-дням недели: только непустые дни, ровно по одному разу.
    /// </summary>
    private async Task<IReadOnlyList<BarberStatisticsWeekdayBucket>> ReadWeekdaysAsync(
        BarberStatisticsFilters filters,
        string timeZoneId,
        CancellationToken cancellationToken)
    {
        var from = filters.From;
        var to = filters.To;

        var rows = await _context.Database.SqlQuery<WeekdayRow>($"""
            SELECT
                extract(isodow FROM (b.start_at AT TIME ZONE {timeZoneId}))::int AS "Weekday",
                count(*)::int AS "Visits"
            FROM bookings b
            WHERE b.barber_profile_id = {filters.BarberProfileId}
              AND ({filters.SalonId}::uuid IS NULL OR b.salon_id = {filters.SalonId})
              AND b.status = {COMPLETED_STATUS}
              AND b.start_at >= (({from}::date - 1)::timestamp AT TIME ZONE 'UTC')
              AND b.start_at <  ((({to}::date + 2)::timestamp) AT TIME ZONE 'UTC')
              AND (b.start_at AT TIME ZONE {timeZoneId})::date BETWEEN {from} AND {to}
            GROUP BY 1
            ORDER BY 1
            """)
            .ToListAsync(cancellationToken);

        return rows
            .Select(row => new BarberStatisticsWeekdayBucket(
                row.Weekday,
                row.Visits))
            .ToList();
    }

    /// <summary>
    /// Клиенты обоих периодов по нормализованной идентичности (см. <see cref="CLIENTS_SQL"/>).
    /// </summary>
    private async Task<BarberStatisticsClients> ReadClientsAsync(
        BarberStatisticsFilters filters,
        string timeZoneId,
        CancellationToken cancellationToken)
    {
        var sql = FormattableStringFactory.Create(
            CLIENTS_SQL,
            filters.BarberProfileId,
            filters.SalonId,
            timeZoneId,
            COMPLETED_STATUS,
            filters.From,
            filters.To,
            filters.PreviousFrom);

        var row = await _context.Database.SqlQuery<ClientsRow>(sql)
            .SingleAsync(cancellationToken);

        return new BarberStatisticsClients(
            WithVisit: row.WithVisit,
            New: row.New,
            Returning: row.Returning,
            GuestVisits: row.GuestVisits,
            PreviousWithVisit: row.PreviousWithVisit,
            PreviousNew: row.PreviousNew,
            PreviousReturning: row.PreviousReturning,
            PreviousGuestVisits: row.PreviousGuestVisits);
    }

    /// <summary>
    /// Топ услуг мастера: строки прайса, по которым были завершённые визиты периода.
    /// </summary>
    /// <remarks>
    /// Строка топа — <c>barber_services.id</c>, название — из справочника <c>hair_services</c>
    /// (снимка названия в <c>bookings</c> нет). Сортировку и лимит задаёт SQL
    /// (<c>visits DESC, turnover DESC, name, id</c>), обработчик не пересортировывает.
    /// Неактивные строки прайса остаются: на них есть исторические визиты. Визит без строки
    /// прайса в топ не попадает (INNER JOIN), но остаётся в итогах и уходит в «Остальные»
    /// вычитанием — сверка «строки + other = итоги» держится.
    /// </remarks>
    private async Task<IReadOnlyList<BarberStatisticsServiceRow>> ReadServicesAsync(
        BarberStatisticsFilters filters,
        string timeZoneId,
        CancellationToken cancellationToken)
    {
        var from = filters.From;
        var to = filters.To;

        var rows = await _context.Database.SqlQuery<ServiceTopRow>($"""
            SELECT
                bs.id AS "BarberServiceId",
                h.name AS "Name",
                count(*)::int AS "Visits",
                COALESCE(sum(b.price), 0)::numeric AS "Turnover"
            FROM bookings b
            JOIN barber_services bs ON bs.id = b.barber_service_id
            JOIN hair_services h ON h.id = bs.hair_service_id
            WHERE b.barber_profile_id = {filters.BarberProfileId}
              AND ({filters.SalonId}::uuid IS NULL OR b.salon_id = {filters.SalonId})
              AND b.status = {COMPLETED_STATUS}
              AND b.start_at >= (({from}::date - 1)::timestamp AT TIME ZONE 'UTC')
              AND b.start_at <  ((({to}::date + 2)::timestamp) AT TIME ZONE 'UTC')
              AND (b.start_at AT TIME ZONE {timeZoneId})::date BETWEEN {from} AND {to}
            GROUP BY bs.id, h.name
            ORDER BY "Visits" DESC, "Turnover" DESC, h.name, bs.id
            LIMIT {TOP_LIMIT}
            """)
            .ToListAsync(cancellationToken);

        return rows
            .Select(row => new BarberStatisticsServiceRow(
                row.BarberServiceId,
                row.Name,
                row.Visits,
                row.Turnover))
            .ToList();
    }

    /// <summary>
    /// Все привязанные к мастеру салоны с визитами периода; нулевые строки допустимы.
    /// </summary>
    /// <remarks>
    /// Строкой считается привязка <c>barber_salons</c>, а не подзапрос визитов: салон без
    /// визитов остаётся с нулями. Счётчики — скалярные подзапросы по <c>bookings.salon_id</c>,
    /// а не <c>LEFT JOIN</c> с агрегатом: так <c>count(*)</c> не считает отсутствующий визит
    /// за единицу и не нужен отдельный <c>COALESCE</c> для числа визитов. Визит в салоне,
    /// привязка к которому позже удалена, в список не попадёт — это не ошибка, и дополнять
    /// список искусственной строкой нельзя: сумма строк тогда может быть меньше обзора.
    /// </remarks>
    private async Task<IReadOnlyList<BarberStatisticsSalonRow>> ReadSalonsAsync(
        BarberStatisticsFilters filters,
        string timeZoneId,
        CancellationToken cancellationToken)
    {
        var from = filters.From;
        var to = filters.To;

        var rows = await _context.Database.SqlQuery<SalonRow>($"""
            SELECT
                s.id AS "SalonId",
                s.name AS "Name",
                (SELECT count(*)
                 FROM bookings b
                 WHERE b.barber_profile_id = {filters.BarberProfileId}
                   AND b.salon_id = s.id
                   AND b.status = {COMPLETED_STATUS}
                   AND b.start_at >= (({from}::date - 1)::timestamp AT TIME ZONE 'UTC')
                   AND b.start_at <  ((({to}::date + 2)::timestamp) AT TIME ZONE 'UTC')
                   AND (b.start_at AT TIME ZONE {timeZoneId})::date BETWEEN {from} AND {to})::int AS "Visits",
                (SELECT COALESCE(sum(b.price), 0)
                 FROM bookings b
                 WHERE b.barber_profile_id = {filters.BarberProfileId}
                   AND b.salon_id = s.id
                   AND b.status = {COMPLETED_STATUS}
                   AND b.start_at >= (({from}::date - 1)::timestamp AT TIME ZONE 'UTC')
                   AND b.start_at <  ((({to}::date + 2)::timestamp) AT TIME ZONE 'UTC')
                   AND (b.start_at AT TIME ZONE {timeZoneId})::date BETWEEN {from} AND {to})::numeric AS "Turnover"
            FROM barber_salons bs
            JOIN salons s ON s.id = bs.salon_id
            WHERE bs.barber_profile_id = {filters.BarberProfileId}
              AND ({filters.SalonId}::uuid IS NULL OR bs.salon_id = {filters.SalonId})
            ORDER BY "Visits" DESC, "Turnover" DESC, s.name, s.id
            """)
            .ToListAsync(cancellationToken);

        return rows
            .Select(row => new BarberStatisticsSalonRow(
                row.SalonId,
                row.Name,
                row.Visits,
                row.Turnover))
            .ToList();
    }

    /// <summary>
    /// Качество профиля: снимок рейтинга и отзывов плюс отзывы периода и очередь модерации.
    /// </summary>
    /// <remarks>
    /// <c>rating</c> и <c>reviewsCount</c> — снимок <c>barber_profiles</c>, а не пересчёт за период.
    /// <c>newReviews</c> — отзывы мастера, созданные в периоде, любого статуса публикации;
    /// <c>pendingReviews</c> — все неопубликованные отзывы профиля, от периода не зависит.
    /// Отбор по <c>reviews.barber_profile_id</c>: FK на профиль нет, осиротевшие строки
    /// в выборку просто не попадают.
    /// </remarks>
    private async Task<BarberStatisticsQuality> ReadQualityAsync(
        BarberStatisticsFilters filters,
        string timeZoneId,
        CancellationToken cancellationToken)
    {
        var from = filters.From;
        var to = filters.To;

        var row = await _context.Database.SqlQuery<QualityRow>($"""
            SELECT
                p.rating AS "Rating",
                p.reviews_count AS "ReviewsCount",
                (SELECT count(*)
                 FROM reviews r
                 WHERE r.barber_profile_id = {filters.BarberProfileId}
                   AND r.created_at >= (({from}::date - 1)::timestamp AT TIME ZONE 'UTC')
                   AND r.created_at <  ((({to}::date + 2)::timestamp) AT TIME ZONE 'UTC')
                   AND (r.created_at AT TIME ZONE {timeZoneId})::date BETWEEN {from} AND {to})::int AS "NewReviews",
                (SELECT count(*)
                 FROM reviews r
                 WHERE r.barber_profile_id = {filters.BarberProfileId}
                   AND NOT r.is_published)::int AS "PendingReviews"
            FROM barber_profiles p
            WHERE p.id = {filters.BarberProfileId}
            """)
            .SingleAsync(cancellationToken);

        return new BarberStatisticsQuality(
            Rating: row.Rating,
            ReviewsCount: row.ReviewsCount,
            NewReviews: row.NewReviews,
            PendingReviews: row.PendingReviews);
    }

    /// <summary>
    /// «Требуют внимания»: <c>Pending</c>/<c>Confirmed</c> с началом в прошлом за последние 90 дней.
    /// </summary>
    /// <remarks>
    /// Снимок от периода запроса не зависит: окно считается от <c>filters.Now</c>
    /// (<see cref="TimeProvider"/>), поэтому у секции нет предыдущего значения.
    /// </remarks>
    private async Task<BarberStatisticsAttention> ReadAttentionAsync(
        BarberStatisticsFilters filters,
        CancellationToken cancellationToken)
    {
        var row = await _context.Database.SqlQuery<AttentionRow>($"""
            SELECT
                count(*)::int AS "UnclosedVisits",
                min(b.start_at) AS "OldestStartAt"
            FROM bookings b
            WHERE b.barber_profile_id = {filters.BarberProfileId}
              AND b.status IN ({PENDING_STATUS}, {CONFIRMED_STATUS})
              AND b.start_at < {filters.Now}
              AND b.start_at >= {filters.Now} - interval '90 days'
            """)
            .SingleAsync(cancellationToken);

        return new BarberStatisticsAttention(
            UnclosedVisits: row.UnclosedVisits,
            OldestStartAt: row.OldestStartAt);
    }

    private sealed class ScopeRow
    {
        public string? TimeZoneId { get; set; }
    }

    private sealed class CountersRow
    {
        public int Visits { get; set; }
        public decimal Turnover { get; set; }
        public int BookingsCreated { get; set; }
        public int Cancellations { get; set; }
        public int NoShowCount { get; set; }
        public int NoShowSample { get; set; }
        public int PreviousVisits { get; set; }
        public decimal PreviousTurnover { get; set; }
        public int PreviousBookingsCreated { get; set; }
        public int PreviousCancellations { get; set; }
        public int PreviousNoShowCount { get; set; }
        public int PreviousNoShowSample { get; set; }
    }

    private sealed class SeriesRow
    {
        public DateOnly Date { get; set; }
        public int Created { get; set; }
        public int Completed { get; set; }
    }

    private sealed class WeekdayRow
    {
        public int Weekday { get; set; }
        public int Visits { get; set; }
    }

    private sealed class ClientsRow
    {
        public int WithVisit { get; set; }
        public int New { get; set; }
        public int Returning { get; set; }
        public int GuestVisits { get; set; }
        public int PreviousWithVisit { get; set; }
        public int PreviousNew { get; set; }
        public int PreviousReturning { get; set; }
        public int PreviousGuestVisits { get; set; }
    }

    private sealed class ServiceTopRow
    {
        public Guid BarberServiceId { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Visits { get; set; }
        public decimal Turnover { get; set; }
    }

    private sealed class SalonRow
    {
        public Guid SalonId { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Visits { get; set; }
        public decimal Turnover { get; set; }
    }

    private sealed class QualityRow
    {
        public decimal? Rating { get; set; }
        public int ReviewsCount { get; set; }
        public int NewReviews { get; set; }
        public int PendingReviews { get; set; }
    }

    private sealed class AttentionRow
    {
        public int UnclosedVisits { get; set; }
        public DateTimeOffset? OldestStartAt { get; set; }
    }
}
