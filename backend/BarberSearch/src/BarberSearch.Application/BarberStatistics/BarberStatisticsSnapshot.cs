namespace BarberSearch.Application.BarberStatistics;

/// <summary>
/// Сырые агрегаты статистики мастера до округления, долей и «Остальных».
/// </summary>
/// <remarks>
/// <para>
/// Репозиторий отдаёт то, что посчитала база, без бизнес-решений: нулевые знаменатели
/// остаются нулями, а <c>null</c> для доли появляется в обработчике. Так unit-тесты
/// проверяют округление, плотность ряда и сравнение периодов без PostgreSQL, а SQL —
/// только фильтры.
/// </para>
/// <para>
/// <see cref="TimeZoneId"/> — уже разрешённый пояс салона в виде IANA-строки. Если
/// сохранённый пояс не разрешался, репозиторий подставил <c>UTC</c> и считал по нему:
/// иначе <c>AT TIME ZONE</c> упал бы на неизвестном идентификаторе.
/// </para>
/// <para>
/// Предыдущий период считается всегда, даже при <c>compare=false</c>: репозиторий не решает,
/// что скрыть. Скрывает обработчик — при маппинге контракта.
/// </para>
/// </remarks>
/// <param name="TimeZoneId">IANA-идентификатор пояса салона, уже разрешённый репозиторием.</param>
/// <param name="Counters">Обзор текущего и предыдущего периодов.</param>
/// <param name="Series">Разреженные дни ряда; плотность добавляет обработчик.</param>
/// <param name="Clients">Клиентские счётчики текущего и предыдущего периодов.</param>
/// <param name="Weekdays">Разреженные визиты по ISO-дням недели.</param>
/// <param name="Services">Топ услуг, уже отсортированный SQL; не больше пяти строк.</param>
/// <param name="Salons">Все привязанные салоны с визитами периода.</param>
/// <param name="Quality">Снимок рейтинга и отзывов профиля.</param>
/// <param name="Attention">Снимок незакрытых визитов, требующих внимания.</param>
public sealed record BarberStatisticsSnapshot(
    string TimeZoneId,
    BarberStatisticsCounters Counters,
    IReadOnlyList<BarberStatisticsSeriesBucket> Series,
    BarberStatisticsClients Clients,
    IReadOnlyList<BarberStatisticsWeekdayBucket> Weekdays,
    IReadOnlyList<BarberStatisticsServiceRow> Services,
    IReadOnlyList<BarberStatisticsSalonRow> Salons,
    BarberStatisticsQuality Quality,
    BarberStatisticsAttention Attention);

/// <summary>
/// Счётчики обзора: визиты и оборот, созданные брони, отмены и неявки за оба периода.
/// </summary>
/// <remarks>
/// Знаменатель неявок — завершённые плюс неявившиеся: доля без базы ничего не означает.
/// «Визит» здесь и везде в снимке — только <c>Completed</c>.
/// </remarks>
/// <param name="Visits">Завершённые визиты периода.</param>
/// <param name="Turnover">Сумма цен завершённых визитов периода; оборот, не выручка.</param>
/// <param name="BookingsCreated">Брони, созданные в периоде, любого статуса.</param>
/// <param name="Cancellations">Отменённые визиты с началом в периоде.</param>
/// <param name="NoShowCount">Неявки периода.</param>
/// <param name="NoShowSample">Завершённые плюс неявившиеся периода.</param>
/// <param name="PreviousVisits">Завершённые визиты предыдущего периода.</param>
/// <param name="PreviousTurnover">Оборот предыдущего периода.</param>
/// <param name="PreviousBookingsCreated">Брони, созданные в предыдущем периоде.</param>
/// <param name="PreviousCancellations">Отменённые визиты предыдущего периода.</param>
/// <param name="PreviousNoShowCount">Неявки предыдущего периода.</param>
/// <param name="PreviousNoShowSample">Знаменатель неявок предыдущего периода.</param>
public sealed record BarberStatisticsCounters(
    int Visits,
    decimal Turnover,
    int BookingsCreated,
    int Cancellations,
    int NoShowCount,
    int NoShowSample,
    int PreviousVisits,
    decimal PreviousTurnover,
    int PreviousBookingsCreated,
    int PreviousCancellations,
    int PreviousNoShowCount,
    int PreviousNoShowSample);

/// <summary>
/// Разреженный день ряда: база возвращает только непустые локальные дни.
/// </summary>
/// <remarks>
/// Недельные бакеты в SQL не считаются: обработчик складывает эти дни по ISO-неделям,
/// поэтому и дневной, и недельный ряд строятся из одной выборки.
/// </remarks>
/// <param name="Date">Локальный календарный день салона.</param>
/// <param name="Created">Брони, созданные в этот день, любого статуса.</param>
/// <param name="Completed">Завершённые визиты с началом в этот день.</param>
public sealed record BarberStatisticsSeriesBucket(
    DateOnly Date,
    int Created,
    int Completed);

/// <summary>
/// Клиентские счётчики текущего и предыдущего периодов.
/// </summary>
/// <remarks>
/// Идентичность клиента — аккаунт (<c>user_id</c>), а для записи без аккаунта — последние
/// десять цифр телефона гостя. «Новый» и «повторный» считаются по визитам этого мастера
/// (и этого салона при <c>salonId</c>), а не по всей платформе.
/// </remarks>
/// <param name="WithVisit">Уникальные клиенты с завершённым визитом в периоде.</param>
/// <param name="New">Из них без завершённого визита раньше периода.</param>
/// <param name="Returning">Из них с завершённым визитом раньше периода.</param>
/// <param name="GuestVisits">Завершённые визиты без аккаунта (визиты, а не клиенты).</param>
/// <param name="PreviousWithVisit">Уникальные клиенты предыдущего периода.</param>
/// <param name="PreviousNew">Из них без визита раньше предыдущего периода.</param>
/// <param name="PreviousReturning">Из них с визитом раньше предыдущего периода.</param>
/// <param name="PreviousGuestVisits">Завершённые визиты без аккаунта в предыдущем периоде.</param>
public sealed record BarberStatisticsClients(
    int WithVisit,
    int New,
    int Returning,
    int GuestVisits,
    int PreviousWithVisit,
    int PreviousNew,
    int PreviousReturning,
    int PreviousGuestVisits);

/// <summary>
/// Разреженный бакет дней недели: база возвращает только дни с визитами.
/// </summary>
/// <param name="Weekday">Номер дня по ISO: <c>1</c> — понедельник, <c>7</c> — воскресенье.</param>
/// <param name="Visits">Завершённые визиты периода, попавшие на этот день недели.</param>
public sealed record BarberStatisticsWeekdayBucket(
    int Weekday,
    int Visits);

/// <summary>
/// Снимок качества профиля и отзывов периода.
/// </summary>
/// <param name="Rating">Средняя оценка профиля или <c>null</c>, пока отзывов нет.</param>
/// <param name="ReviewsCount">Общее число отзывов профиля на момент расчёта.</param>
/// <param name="NewReviews">Отзывы, созданные в периоде, любого статуса публикации.</param>
/// <param name="PendingReviews">Все неопубликованные отзывы профиля; от периода не зависит.</param>
public sealed record BarberStatisticsQuality(
    decimal? Rating,
    int ReviewsCount,
    int NewReviews,
    int PendingReviews);

/// <summary>
/// Снимок «Требуют внимания»: активные брони с началом в прошлом.
/// </summary>
/// <remarks>
/// Окно — 90 дней до момента расчёта; его отсекает SQL, поэтому в снимке только результат.
/// От периода запроса снимок не зависит, и предыдущего значения у него нет.
/// </remarks>
/// <param name="UnclosedVisits">Число активных визитов с началом в прошлом.</param>
/// <param name="OldestStartAt">Начало самого раннего из них или <c>null</c>, если таких нет.</param>
public sealed record BarberStatisticsAttention(
    int UnclosedVisits,
    DateTimeOffset? OldestStartAt);

/// <summary>
/// Строка топа услуг: услуга прайса мастера, название из справочника, визиты и оборот.
/// </summary>
/// <remarks>
/// Сортировку (<c>visits DESC, turnover DESC, name, id</c>) и лимит в пять строк задаёт SQL:
/// обработчик не пересортировывает. Неактивные строки прайса остаются — на них есть
/// исторические визиты.
/// </remarks>
/// <param name="BarberServiceId">Идентификатор услуги в прайсе мастера (<c>barber_services.id</c>).</param>
/// <param name="Name">Текущее название услуги из справочника.</param>
/// <param name="Visits">Завершённые визиты по этой услуге в периоде.</param>
/// <param name="Turnover">Оборот по этим визитам; оборот, не выручка.</param>
public sealed record BarberStatisticsServiceRow(
    Guid BarberServiceId,
    string Name,
    int Visits,
    decimal Turnover);

/// <summary>
/// Строка разбивки по салонам: салон, визиты и оборот в нём за период.
/// </summary>
/// <remarks>
/// Строки — все привязанные к мастеру салоны (при <c>salonId</c> — только он), нулевые
/// строки допустимы. Сумма строк может быть меньше обзора: визит в отвязанном позже салоне
/// в список не попадает, и дополнять список искусственной строкой нельзя.
/// </remarks>
/// <param name="SalonId">Идентификатор салона.</param>
/// <param name="Name">Название салона.</param>
/// <param name="Visits">Завершённые визиты в этом салоне за период.</param>
/// <param name="Turnover">Оборот по этим визитам; оборот, не выручка.</param>
public sealed record BarberStatisticsSalonRow(
    Guid SalonId,
    string Name,
    int Visits,
    decimal Turnover);
