using BarberSearch.Application.BarberProfiles.ScheduleConflicts;
using BarberSearch.Application.Bookings.Admin;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.Bookings.Admin;
using BarberSearch.Contracts.Bookings.Barber;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.Bookings;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.Bookings;

/// <summary>
/// Доступ к агрегату <see cref="Booking"/>: чтение и запись.
/// </summary>
/// <remarks>
/// Метода удаления нет: бронь не удаляют, а переводят в статус
/// <c>Cancelled</c> через <c>Booking.Cancel()</c>.
/// «Активной» здесь считается бронь в статусе <c>Pending</c> или <c>Confirmed</c> —
/// именно она занимает слот.
/// </remarks>
public interface IBookingRepository
{
    /// <summary>
    /// Бронь по идентификатору. Сущность отслеживается контекстом.
    /// </summary>
    Task<Result<Booking, Failure>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Профиль барбера брони — узкая проекция без отслеживания.
    /// </summary>
    /// <remarks>
    /// Нужен переносу визита <b>до</b> advisory-блокировки: ключ блокировки — профиль барбера,
    /// а <see cref="GetByIdAsync"/> вернул бы ту же отслеживаемую сущность и после блокировки,
    /// то есть проверки увидели бы устаревшие данные. Читается один столбец
    /// <c>barber_profile_id</c>. Отсутствующая бронь — <c>404 booking.notFound</c>.
    /// </remarks>
    /// <param name="id">Идентификатор брони.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<Guid, Failure>> GetBarberProfileIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Бронь по ключу идемпотентности в рамках пользователя.
    /// Повторный запрос создания с тем же ключом должен вернуть существующую бронь,
    /// а не создать вторую (см. AGENT.md §15.5).
    /// </summary>
    Task<Result<Booking, Failure>> GetByIdempotencyKeyAsync(
        Guid userId,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Бронь гостя (walk-in) по ключу идемпотентности в рамках профиля барбера.
    /// </summary>
    /// <remarks>
    /// У гостевой брони <c>user_id</c> = <c>null</c>, поэтому уникальный ключ клиента
    /// <c>(user_id, idempotency_key)</c> её не покрывает: гость скоупится парой
    /// <c>(barber_profile_id, idempotency_key)</c> и частичным уникальным индексом
    /// <c>ux_bookings_barber_profile_id_idempotency_key_guest</c>. Повтор запроса барбера
    /// с тем же ключом обязан вернуть ту же гостевую бронь, а не создать вторую.
    /// </remarks>
    /// <param name="barberProfileId">Профиль барбера, создавшего гостевую бронь.</param>
    /// <param name="idempotencyKey">Нормализованный ключ идемпотентности.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<Booking, Failure>> GetByGuestIdempotencyKeyAsync(
        Guid barberProfileId,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница броней клиента, свежие сверху. Читается без отслеживания.
    /// </summary>
    Task<Result<IReadOnlyList<Booking>, Failure>> GetByUserAsync(
        Guid userId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница броней выбранного скоупа.
    /// </summary>
    /// <remarks>
    /// <paramref name="userId"/> = <c>null</c> — все брони (сценарий администратора).
    /// Граница и направление keyset-сравнения зависят от <paramref name="scope"/>:
    /// <c>all</c> — прежний <c>start_at DESC, id ASC</c>, «ближайшие» — активные брони
    /// с <c>EndAt &gt; now</c> по возрастанию, история — всё остальное по убыванию.
    /// Keyset-условие берётся из <paramref name="cursor"/>; <paramref name="limit"/> —
    /// это pageSize + 1, чтобы обработчик отличил последнюю страницу от неполной.
    /// Читается без отслеживания и проецируется сразу в <see cref="BookingResponse"/>.
    /// </remarks>
    /// <param name="userId">Клиент или <c>null</c> для всех броней.</param>
    /// <param name="scope">Скоуп выдачи.</param>
    /// <param name="now">Текущий момент UTC — граница скоупов.</param>
    /// <param name="cursor">Позиция продолжения или <c>null</c> для первой страницы.</param>
    /// <param name="limit">Сколько строк прочитать.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<BookingResponse>, Failure>> GetPageAsync(
        Guid? userId,
        BookingScope scope,
        DateTimeOffset now,
        BookingCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница записей барбера для кабинета: ближайшие или история.
    /// </summary>
    /// <remarks>
    /// Фильтр по <paramref name="barberProfileId"/> обязателен — профиль приходит из claim'а
    /// сессии. Граница скоупа и направление keyset-сравнения зависят от
    /// <paramref name="scope"/>: «ближайшие» — активные брони с <c>EndAt &gt; now</c> по
    /// возрастанию, «история» — всё остальное по убыванию. Проекция собирает имя и телефон
    /// клиента, услугу и салон; email и идентификаторы в ответ не попадают.
    /// </remarks>
    /// <param name="barberProfileId">Профиль барбера из claim'а текущей сессии.</param>
    /// <param name="scope">Скоуп выдачи.</param>
    /// <param name="now">Текущий момент UTC — граница скоупов.</param>
    /// <param name="cursor">Позиция продолжения или <c>null</c> для первой страницы.</param>
    /// <param name="limit">Сколько строк прочитать (pageSize + 1).</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<BarberBookingResponse>, Failure>> GetBarberPageAsync(
        Guid barberProfileId,
        BarberBookingScope scope,
        DateTimeOffset now,
        BookingCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница всех броней для админского списка: фильтр статуса, поиск и keyset.
    /// </summary>
    /// <remarks>
    /// Порядок — <c>start_at DESC, id ASC</c>: свежие сверху, а второй ключ не даёт страницам
    /// терять и дублировать строки, когда у разных барберов визит начинается в одну минуту.
    /// <paramref name="filters"/> уже разобраны обработчиком: пустой поиск — <c>null</c>,
    /// отсутствие статуса — <c>null</c>.
    /// <paramref name="limit"/> — это pageSize + 1, чтобы обработчик отличил последнюю
    /// страницу от неполной.
    /// </remarks>
    /// <param name="filters">Разобранные фильтры статуса и поиска.</param>
    /// <param name="cursor">Позиция продолжения или <c>null</c> для первой страницы.</param>
    /// <param name="limit">Сколько строк прочитать (pageSize + 1).</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<AdminBookingResponse>, Failure>> GetAdminPageAsync(
        AdminBookingFilters filters,
        AdminBookingCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Бронь для админской карточки: тот же контекст, что и в списке, по идентификатору.
    /// </summary>
    /// <remarks>
    /// Отсутствующая бронь — <c>Error.NotFound</c> с кодом <c>admin.bookings.notFound</c>.
    /// Чтение проецируется в контракт, поэтому сущность <see cref="Booking"/> не покидает
    /// инфраструктуру.
    /// </remarks>
    /// <param name="id">Идентификатор брони.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<AdminBookingResponse, Failure>> GetAdminByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Последние брони клиента для админской карточки поддержки: до <paramref name="limit"/>
    /// записей, свежие сверху (<c>start_at DESC, id DESC</c>).
    /// </summary>
    /// <remarks>
    /// Фильтр строго по <c>bookings.user_id</c>: поиск по подстроке email недопустим — он
    /// захватил бы чужие визиты и был бы oracle'ом существования адресов. Проекция содержит
    /// только контекст визита (услуга, мастер, салон с часовым поясом, статус) без телефона и
    /// заметок. Отсутствие броней — пустой список, а не ошибка.
    /// </remarks>
    /// <param name="userId">Клиент — владелец броней.</param>
    /// <param name="limit">Сколько записей вернуть; должно быть положительным.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<AdminSupportRecentBookingResponse>, Failure>> GetRecentByUserAsync(
        Guid userId,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сколько броней подтверждено — ровно фильтр «Подтверждена» админского списка.
    /// </summary>
    /// <remarks>
    /// Предикат совпадает с фильтром раздела — это контракт, а не деталь реализации:
    /// <c>status = Confirmed</c>, включая прошедшие визиты. Ограничение «только предстоящие»
    /// (<c>start_at &gt;= now</c>) разошлось бы с размером раздела.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<int, Failure>> CountConfirmedAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Активные брони барбера, пересекающиеся с интервалом, — вход для расчёта свободных слотов.
    /// Читается без отслеживания.
    /// </summary>
    Task<Result<IReadOnlyList<Booking>, Failure>> GetActiveByBarberAsync(
        Guid barberProfileId,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Активные брони барбера для проверки конфликтов расписания — плоская проекция с клиентом,
    /// услугой и поясом салона. Читается без отслеживания.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Фильтр тот же, что у <see cref="GetActiveByBarberAsync"/>: <c>Pending</c>/<c>Confirmed</c>
    /// и пересечение с <c>[from, to)</c>. <c>from</c> — текущий момент: прошедшие визиты не
    /// проверяются, а уже начавшиеся отбрасывает вызывающий обработчик (D5).
    /// </para>
    /// <para>
    /// Joins — как у списка записей барбера: <c>users</c> <b>LEFT</b> (гость остаётся строкой),
    /// <c>barber_services → hair_services</c> и <c>salons</c> (нужен <c>time_zone_id</c>).
    /// Имя собирается из <c>first_name</c>/<c>last_name</c> или гостевого снимка; пустое имя
    /// заменяется на «Гость». Телефон, email и заметки в проекцию не входят. Порядок —
    /// <c>StartAt</c>: ответ <c>409</c> детерминирован.
    /// </para>
    /// </remarks>
    /// <param name="barberProfileId">Профиль барбера.</param>
    /// <param name="from">Нижняя граница интервала (обычно «сейчас»).</param>
    /// <param name="to">Верхняя граница интервала — конец проверяемого окна.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<ScheduleConflictBooking>, Failure>> GetActiveForScheduleAsync(
        Guid barberProfileId,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Занят ли интервал у барбера. Проверка перед вставкой; окончательная защита от
    /// двойной брони — exclusion-ограничение в БД.
    /// </summary>
    Task<Result<bool, Failure>> HasActiveOverlapAsync(
        Guid barberProfileId,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Берёт транзакционную advisory-блокировку на барбера, сериализуя создание его броней.
    /// </summary>
    /// <remarks>
    /// Блокировка живёт до конца транзакции, поэтому вызывать метод можно только внутри
    /// <c>IUnitOfWork.ExecuteAsync</c>: вне транзакции PostgreSQL снимет её сразу после
    /// выполнения запроса. Транзакцию метод не открывает — её границей владеет вызывающий
    /// сценарий. Блокировка не решает, кто получит слот (это делает exclusion-ограничение
    /// <c>ex_bookings_no_overlap</c>), а не даёт параллельным GiST-проверкам уйти в deadlock.
    /// <para>
    /// Ожидание ограничено <c>lock_timeout</c> (2 секунды, задаётся через <c>SET LOCAL</c>
    /// в той же транзакции). Если блокировку взять не удалось, метод возвращает
    /// <c>Error.Conflict</c> с кодом <c>booking.add.lockTimeout</c> (409): это осознанно
    /// ограниченное ожидание, а не сбой сервера, поэтому клиенту достаточно повторить запрос.
    /// </para>
    /// </remarks>
    /// <param name="barberProfileId">Барбер, чьи брони сериализуются.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Успех после взятия блокировки; <c>Failure</c> — истёк <c>lock_timeout</c>.</returns>
    Task<UnitResult<Failure>> AcquireBarberLockAsync(
        Guid barberProfileId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Берёт advisory-блокировку барбера и возвращает заданный код ошибки при таймауте.
    /// </summary>
    /// <remarks>
    /// Перегрузка нужна расписанию: механизм блокировки общий с созданием брони, но публичный
    /// код ошибки — свой, <c>barberSchedule.lockTimeout</c>. Старая сигнатура остаётся рабочей
    /// и отвечает <c>booking.add.lockTimeout</c>, поэтому создание брони не меняется.
    /// </remarks>
    /// <param name="barberProfileId">Барбер, чьи правки расписания сериализуются.</param>
    /// <param name="timeoutCode">
    /// Полный публичный код ошибки таймаута (например, <c>barberSchedule.lockTimeout</c>).
    /// </param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<UnitResult<Failure>> AcquireBarberLockAsync(
        Guid barberProfileId,
        string timeoutCode,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Добавляет бронь. Повтор ключа идемпотентности — <c>Error.Conflict</c>.
    /// </summary>
    /// <remarks>
    /// Метод только добавляет сущность и сохраняет её: транзакцию не открывает, потому что
    /// её границей владеет <c>IUnitOfWork</c> (R-15). Неудачная вставка снимается
    /// с change tracker, чтобы повторный <c>SaveChanges</c> в том же scope не пытался
    /// записать её снова.
    /// </remarks>
    Task<UnitResult<Failure>> AddAsync(Booking booking, CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет изменения брони (подтверждение, отмена, завершение, неявка, заметка).
    /// </summary>
    Task<UnitResult<Failure>> UpdateAsync(Booking booking, CancellationToken cancellationToken = default);
}
