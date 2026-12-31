using BarberSearch.Application.BarberProfiles.Admin;
using BarberSearch.Application.BarberProfiles.GetBarberSlots;
using BarberSearch.Application.BarberProfiles.SearchBarbers;
using BarberSearch.Application.Photos.Admin;
using BarberSearch.Contracts.Admin;
using BarberSearch.Contracts.BarberProfiles.Admin;
using BarberSearch.Contracts.BarberProfiles.GetBarberBookingOptions;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfileSalons;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Salons.GetSalonBarbers;
using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.BarberSalons;
using BarberSearch.Domain.BarberServices;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.BarberProfiles;

/// <summary>
/// Доступ к агрегату <see cref="BarberProfile"/>: чтение и запись.
/// </summary>
/// <remarks>
/// Профиль барбера — самый крупный агрегат: у него пять дочерних коллекций
/// (салоны с расписанием, услуги, специализации, портфолио, отпуска).
/// Write-пути не грузят граф целиком: <c>GetRootByIdAsync</c> читает только корень,
/// а методы <c>GetWith…Async</c> — корень и ровно ту коллекцию, которую меняет операция.
/// Полный граф с пятью <c>Include</c> не нужен ни одному обработчику (см. AGENT.md §15.6).
/// <c>GetByIdsAsync</c> и <c>GetPagedAsync</c> тоже читают только корни: их используют
/// списки и поиск, где коллекции не нужны.
/// </remarks>
public interface IBarberProfileRepository
{
    /// <summary>
    /// Корень профиля без дочерних коллекций. Сущность отслеживается контекстом.
    /// </summary>
    /// <remarks>
    /// Для операций, которые меняют только поля корня (активация, верификация, грейд,
    /// редактирование профиля): коллекции им не нужны, а их загрузка — лишние SQL-запросы.
    /// </remarks>
    Task<Result<BarberProfile, Failure>> GetRootByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Корень профиля вместе с салонами, без расписания. Сущность отслеживается контекстом.
    /// </summary>
    /// <remarks>
    /// Для добавления, удаления и назначения основного салона: домен проверяет уникальность
    /// <c>SalonId</c> и единственность <c>IsPrimary</c> по коллекции салонов.
    /// </remarks>
    Task<Result<BarberProfile, Failure>> GetWithSalonsAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Корень профиля владельца вместе с салонами. Сущность отслеживается контекстом.
    /// </summary>
    /// <remarks>
    /// У пользователя не больше одного профиля (уникальный индекс <c>ux_barber_profiles_user_id</c>).
    /// Отсутствие профиля — успех с <c>null</c>, а не <c>404</c>: прикрепление барбера по email
    /// создаёт минимальный профиль, когда онбординг ещё не завершён.
    /// </remarks>
    /// <param name="userId">Владелец профиля (<c>barber_profiles.user_id</c>).</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<BarberProfile?, Failure>> GetWithSalonsByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Профиль с ожидающим подтверждением имени Telegram по хешу кода.
    /// </summary>
    /// <remarks>
    /// Хеш идентифицирует ожидающее подтверждение, а не сам открытый код: в базе лежит
    /// только SHA-256. Сущность отслеживается контекстом — вызывающий подтверждает
    /// владение именем через доменный метод и сохраняет агрегат. Срок действия здесь
    /// не фильтруется: истёкший код решает домен, чтобы неверный отправитель или
    /// просроченный код не снимали ожидание до отдельного решения. <c>null</c> — строки
    /// с таким хешем нет; это штатный ответ, а не <c>404</c>.
    /// </remarks>
    /// <param name="codeHash">SHA-256 от открытого кода в нижнем регистре.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<BarberProfile?, Failure>> FindByTelegramVerificationCodeHashAsync(
        string codeHash,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Корень профиля с салонами и их расписанием. Сущность отслеживается контекстом.
    /// </summary>
    /// <remarks>
    /// Для операций над рабочими днями: инварианты расписания (уникальный день недели,
    /// границы времени) проверяет <c>BarberSalon</c>, поэтому нужны и салоны, и их расписание.
    /// </remarks>
    Task<Result<BarberProfile, Failure>> GetWithSalonsAndSchedulesAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Корень профиля вместе с услугами. Сущность отслеживается контекстом.
    /// </summary>
    /// <remarks>
    /// Проверка дубликата <c>HairServiceId</c> и изменение одной услуги остаются в домене,
    /// но остальные четыре коллекции не загружаются.
    /// </remarks>
    Task<Result<BarberProfile, Failure>> GetWithServicesAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Корень профиля вместе с портфолио. Сущность отслеживается контекстом.
    /// </summary>
    /// <remarks>
    /// Лимит фотографий и операции над одной фотографией проверяет агрегат; остальные
    /// коллекции для этого не нужны.
    /// </remarks>
    Task<Result<BarberProfile, Failure>> GetWithPhotosAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Корень профиля вместе со специализациями. Сущность отслеживается контекстом.
    /// </summary>
    /// <remarks>
    /// Дубликат <c>SpecializationId</c> проверяет агрегат по этой коллекции.
    /// </remarks>
    Task<Result<BarberProfile, Failure>> GetWithSpecializationsAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Корень профиля вместе с отпусками. Сущность отслеживается контекстом.
    /// </summary>
    /// <remarks>
    /// Пересечение периодов — инвариант агрегата, поэтому для <c>AddTimeOff</c> нужны
    /// существующие отпуска; услуги, салоны и портфолио не загружаются.
    /// </remarks>
    Task<Result<BarberProfile, Failure>> GetWithTimeOffsAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Корень профиля с салонами, недельным расписанием, исключениями на даты и отпусками.
    /// Сущность отслеживается контекстом.
    /// </summary>
    /// <remarks>
    /// Чтение для экрана расписания и для команд, которые меняют исключения: нужны
    /// и недельный шаблон, и исключения, и отпуска, но услуги, фото и специализации — нет.
    /// Три коллекции загружаются split-запросами, чтобы не получить декартово произведение.
    /// </remarks>
    Task<Result<BarberProfile, Failure>> GetWithScheduleAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Идентификатор владельца профиля, без загрузки агрегата. Читается без отслеживания.
    /// </summary>
    /// <remarks>
    /// Узкая проверка владения для запросов, которым сам профиль не нужен.
    /// </remarks>
    Task<Result<Guid, Failure>> GetOwnerIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Салон барбера вместе с расписанием пары (барбер, салон). Читается без отслеживания.
    /// </summary>
    /// <remarks>
    /// Узкое чтение для <c>FindBarberProfileSalon</c>: остальные салоны и четыре другие
    /// коллекции профиля этому запросу не нужны.
    /// </remarks>
    Task<Result<BarberSalon, Failure>> GetSalonAsync(
        Guid barberProfileId,
        Guid salonId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Список привязанных салонов для экрана «Мои салоны». Читается без отслеживания.
    /// </summary>
    /// <remarks>
    /// Возвращаются все привязки профиля, включая салоны, которые #48 добавит со статусом
    /// «на проверке»: фильтра по <c>is_active</c> здесь нет намеренно. Порядок — основной
    /// салон первым, затем по названию.
    /// </remarks>
    /// <param name="barberProfileId">Идентификатор профиля барбера.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<BarberSalonSummaryResponse>, Failure>> GetSalonSummariesAsync(
        Guid barberProfileId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Барберы, прикреплённые к салону: профиль, владелец и статусы. Читается без отслеживания.
    /// </summary>
    /// <remarks>
    /// Экран «Барберы салона» — рабочий список владельца, поэтому салон на проверке
    /// и отклонённый тоже возвращают своих барберов: салон может быть ещё не опубликован.
    /// Порядок — отображаемое имя, затем идентификатор профиля, чтобы список не менялся
    /// между запросами.
    /// </remarks>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<SalonBarberResponse>, Failure>> GetSalonBarbersAsync(
        Guid salonId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Ищет активных барберов, ещё не прикреплённых к салону, по имени или email.
    /// </summary>
    /// <remarks>
    /// Подсказка формы, а не справочник: результат ограничен <paramref name="limit"/>,
    /// пагинации нет. Уже прикреплённые профили исключаются тем же <c>NOT EXISTS</c>,
    /// поэтому повторно предложить их нельзя. Профиль без подтверждения находится:
    /// прикрепить мастера можно до верификации.
    /// </remarks>
    /// <param name="salonId">Салон, к которому идёт прикрепление.</param>
    /// <param name="search">Имя или email после обрезки пробелов.</param>
    /// <param name="limit">Сколько строк вернуть; не больше десяти на уровне обработчика.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<SalonBarberResponse>, Failure>> SearchSalonBarberCandidatesAsync(
        Guid salonId,
        string search,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Корень профиля, заблокированный для пересчёта рейтинга (<c>SELECT … FOR UPDATE</c>).
    /// </summary>
    /// <remarks>
    /// Дочерние коллекции не загружаются: для <c>UpdateRating</c> нужен только корень.
    /// Блокировка снимается при завершении транзакции, поэтому метод обязан вызываться
    /// внутри <c>IUnitOfWork</c>. Он сериализует конкурентные пересчёты одного профиля:
    /// второй писатель ждёт коммита первого и читает сводку уже с его изменениями.
    /// </remarks>
    Task<Result<BarberProfile, Failure>> GetForRatingUpdateAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Корни профилей по списку идентификаторов, без дочерних коллекций.
    /// Порядок результата не гарантирован. Пустой список — пустой результат, а не ошибка.
    /// </summary>
    Task<Result<IReadOnlyList<BarberProfile>, Failure>> GetByIdsAsync(
        IEnumerable<Guid> ids,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница профилей для выдачи: сначала с рейтингом, затем «без отзывов»,
    /// внутри группы — по убыванию рейтинга. Читается без отслеживания.
    /// </summary>
    /// <remarks>
    /// Глубина offset-выдачи ограничена: <c>page * pageSize</c> не может превышать 10 000,
    /// иначе <c>400</c> с кодом <c>barberProfile.paging.depth</c>. Проверка глубины выполняется
    /// после проверки параметров, поэтому при недопустимых <c>page</c>/<c>pageSize</c> клиент
    /// получает прежние <c>barberProfile.paging.page</c> / <c>barberProfile.paging.pageSize</c>.
    /// </remarks>
    /// <param name="page">Номер страницы, начиная с 1.</param>
    /// <param name="pageSize">Размер страницы, не больше 200.</param>
    /// <param name="onlyActive">Только активные профили (для публичной выдачи — <c>true</c>).</param>
    Task<Result<IReadOnlyList<BarberProfile>, Failure>> GetPagedAsync(
        int page,
        int pageSize,
        bool onlyActive = true,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Профили, у которых отпуск накрывает весь календарный день в поясе основного салона.
    /// </summary>
    /// <remarks>
    /// Поиск по дате исключает такие профили: отпуск на часть дня и свои часы барбера из выдачи
    /// не убирают. Пояс разрешается в C#, поэтому в базе только окно чтения отпусков и join
    /// к основному салону. Профиль без основного салона или с неразрешимым поясом не
    /// исключается — прятать барбера из-за битой строки в данных нельзя. Пустой список —
    /// нормальный ответ, а не ошибка.
    /// </remarks>
    /// <param name="date">Локальная дата, на которую ищется барбер.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<Guid>, Failure>> GetDayBlockedProfileIdsAsync(
        DateOnly date,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница поиска активных и подтверждённых барберов.
    /// </summary>
    /// <remarks>
    /// Читается без отслеживания и без Include коллекций: фильтры выражаются через EXISTS,
    /// а результат сразу проецируется в <see cref="BarberSearchItemResponse"/>.
    /// <see cref="BarberSearchFilter.HairServiceId"/> — услуга справочника
    /// (<c>hair_services.id</c>), не строка «услуга барбера» (R-20).
    /// Порядок — <c>rating DESC NULLS LAST, id</c>; при заданном
    /// <see cref="BarberSearchFilter.Location"/> — <c>distance IS NULL, distance, id</c>, где
    /// расстояние считается до ближайшего активного салона профиля. Keyset-условие берётся из
    /// <see cref="BarberSearchFilter.Cursor"/>.
    /// </remarks>
    /// <param name="filter">Фильтры, позиция курсора и лимит строк.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<BarberSearchItemResponse>, Failure>> SearchAsync(
        BarberSearchFilter filter,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Различные дополнительные услуги видимых барберов — подсказки фильтра витрины.
    /// </summary>
    /// <remarks>
    /// Читается без отслеживания и без загрузки профилей: <c>unnest</c> по массиву
    /// <c>additional_services</c> плюс <c>DISTINCT</c>. Предикат видимости тот же, что
    /// у поиска (<c>is_active</c> и <c>is_verified</c>), иначе подсказка предлагала бы
    /// значение, которого нет в выдаче. Порядок — по значению, лимит — 100 строк.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<string>, Failure>> GetAdditionalServicesAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Карточка активного и подтверждённого барбера: профиль, услуги, салоны, специализации
    /// и видимые фотографии портфолио.
    /// </summary>
    /// <remarks>
    /// Читается без отслеживания. Если профиля нет, он неактивен или не подтверждён —
    /// <c>Error.NotFound</c>; доменный граф наружу не отдаётся. В <c>Photos</c> попадают
    /// только <c>IsPublished &amp;&amp; !IsBlocked</c>, порядок — <c>SortOrder</c>, затем
    /// <c>CreatedAt</c>.
    /// </remarks>
    /// <param name="id">Идентификатор профиля барбера.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<BarberProfileResponse, Failure>> GetCardByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Собственная карточка барбера: профиль любого статуса, услуги — включая выключенные.
    /// </summary>
    /// <remarks>
    /// Публичная карточка <see cref="GetCardByIdAsync"/> отдаёт только активный и подтверждённый
    /// профиль и скрывает выключенные услуги. Кабинету нужно обратное: барбер заполняет карточку
    /// до верификации и должен видеть скрытые строки прайса, чтобы вернуть их в работу.
    /// Поэтому фильтра <c>IsActive &amp;&amp; IsVerified</c> нет, а <c>LoadServicesAsync</c>
    /// вызывается с <c>includeInactive: true</c>. Фотографии отдаются все, включая скрытые
    /// владельцем и заблокированные администратором. Владение проверяет обработчик;
    /// отсутствие профиля — <c>Error.NotFound</c>.
    /// </remarks>
    /// <param name="barberProfileId">Идентификатор профиля барбера.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<BarberProfileResponse, Failure>> GetOwnCardByIdAsync(
        Guid barberProfileId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Услуги и салоны собственного профиля для формы ручной записи клиента.
    /// </summary>
    /// <remarks>
    /// Публичная карточка <see cref="GetCardByIdAsync"/> отдаёт только активный и
    /// подтверждённый профиль. Кабинету нужны те же коллекции у профиля любого статуса:
    /// барбер может записать клиента до публикации. Фильтрация активных услуг и салонов
    /// остаётся той же; отсутствие профиля — <c>Error.NotFound</c>.
    /// </remarks>
    /// <param name="barberProfileId">Идентификатор собственного профиля из claim'а.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<BarberBookingOptionsResponse, Failure>> GetBookingOptionsAsync(
        Guid barberProfileId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Данные для расчёта слотов: выбранный активный салон, его таймзона, расписание,
    /// длительность услуги и отпуска.
    /// </summary>
    /// <remarks>
    /// Профиль должен быть активным и подтверждённым. Если <paramref name="salonId"/>
    /// не задан, выбирается основной активный салон; если услуга не задана — длительность
    /// <c>Constants.DEFAULT_SLOT_DURATION_MINUTES</c> (30 минут). Отсутствие профиля, салона
    /// или услуги — <c>Error.NotFound</c>. <see cref="BarberSlotContext.BufferMinutes"/>
    /// читается из <c>barber_profiles.buffer_minutes</c>: это перерыв между клиентами,
    /// который входит в шаг сетки, но не в длительность визита.
    /// <paramref name="hairServiceId"/> — услуга справочника (<c>hair_services.id</c>),
    /// а не строка «услуга барбера»: длительность и <c>BarberServiceId</c> читаются
    /// из одной строки <c>barber_services</c> этой услуги (R-20).
    /// </remarks>
    /// <param name="barberProfileId">Идентификатор профиля барбера.</param>
    /// <param name="salonId">Салон или <c>null</c> для основного.</param>
    /// <param name="hairServiceId">
    /// Услуга справочника или <c>null</c> для шага <c>Constants.DEFAULT_SLOT_DURATION_MINUTES</c>
    /// (30 минут).
    /// </param>
    /// <param name="date">Локальная дата салона.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<BarberSlotContext, Failure>> GetSlotContextAsync(
        Guid barberProfileId,
        Guid? salonId,
        Guid? hairServiceId,
        DateOnly date,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Данные для слотов собственного профиля барбера — без проверки публичной видимости.
    /// </summary>
    /// <remarks>
    /// Публичное чтение слотов отдаёт только активный и подтверждённый профиль. Кабинет
    /// позволяет записать клиента и до публикации, поэтому здесь проверка
    /// <c>IsActive &amp;&amp; IsVerified</c> пропускается: профиль уже подтверждён claim'ом
    /// сессии. Активность салона и услуги по-прежнему обязательна. Буфер профиля
    /// (<see cref="BarberSlotContext.BufferMinutes"/>) читается так же, как у публичного
    /// чтения: кабинет и витрина считают сетку одинаково.
    /// </remarks>
    /// <param name="barberProfileId">Идентификатор собственного профиля из claim'а.</param>
    /// <param name="salonId">Салон или <c>null</c> для основного.</param>
    /// <param name="hairServiceId">Услуга справочника или <c>null</c> для длительности 30 минут.</param>
    /// <param name="date">Локальная дата салона.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<BarberSlotContext, Failure>> GetOwnSlotContextAsync(
        Guid barberProfileId,
        Guid? salonId,
        Guid? hairServiceId,
        DateOnly date,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Услуга, предложенная конкретным профилем барбера.
    /// </summary>
    /// <remarks>
    /// Узкое чтение для пути создания брони: достаточно строки <c>barber_services</c>, а не
    /// всего агрегата с пятью коллекциями. Неактивная услуга возвращается как есть — решение
    /// «можно ли по ней бронировать» принимает Application. Если услуга не принадлежит
    /// профилю, возвращается <c>Error.NotFound</c>.
    /// </remarks>
    /// <param name="barberProfileId">Идентификатор профиля барбера.</param>
    /// <param name="barberServiceId">Идентификатор услуги барбера (<c>BarberService.Id</c>).</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<BarberService, Failure>> GetServiceAsync(
        Guid barberProfileId,
        Guid barberServiceId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Фотография портфолио по паре (профиль, URL) — данные для проверки права на раздачу.
    /// Читается без отслеживания.
    /// </summary>
    /// <remarks>
    /// Один join фотографии с профилем: раздача файла обязана проверять видимость по БД
    /// на каждый запрос, иначе скрытый или заблокированный кадр остался бы доступен по
    /// известному URL. <c>null</c> означает, что такой строки нет; индекса сверх
    /// <c>ix_portfolio_photos_barber_profile_id_sort_order</c> не нужно — на профиль
    /// максимум <c>Constants.MAX_PHOTOS_COUNT</c> строк (см. backend/AGENT.md §15.2).
    /// </remarks>
    /// <param name="barberProfileId">Профиль, которому принадлежит фотография.</param>
    /// <param name="url">URL фотографии (относительный media-URL или абсолютная ссылка).</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<PortfolioPhotoAccess?> GetPortfolioPhotoAccessAsync(
        Guid barberProfileId,
        string url,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Существует ли профиль с таким идентификатором.
    /// </summary>
    Task<Result<bool, Failure>> ExistsAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Принадлежит ли профиль пользователю. Проверка существования, без загрузки агрегата
    /// и его коллекций: используется при проверке прав барбера на бронь.
    /// </summary>
    Task<Result<bool, Failure>> IsOwnedByAsync(
        Guid barberProfileId,
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Работает ли барбер в указанном салоне. Узкий <c>EXISTS</c> по <c>barber_salons</c>:
    /// проверка нужна при создании брони, чтобы <c>bookings.salon_id</c> указывал на салон,
    /// в котором барбер действительно работает.
    /// </summary>
    /// <param name="barberProfileId">Идентификатор профиля барбера.</param>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<bool, Failure>> HasSalonAsync(
        Guid barberProfileId,
        Guid salonId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница админского списка барберов: поиск по имени и email, фильтр по статусу.
    /// </summary>
    /// <remarks>
    /// Читается без отслеживания и без Include коллекций: email берётся join'ом по владельцу
    /// профиля, счётчики готовности в списке не нужны. Порядок задаёт
    /// <paramref name="status"/>: очередь проверки — <c>created_at ASC, id</c>, остальные —
    /// <c>created_at DESC, id</c>. <paramref name="limit"/> — это pageSize + 1, поэтому
    /// <c>limit &lt;= 0</c> — <c>400 admin.barbers.page.limit</c>.
    /// </remarks>
    /// <param name="status">Фильтр: все, на проверке или скрытые.</param>
    /// <param name="search">Поиск по имени или email либо <c>null</c>.</param>
    /// <param name="cursor">Позиция продолжения или <c>null</c> для первой страницы.</param>
    /// <param name="limit">Сколько строк прочитать.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<AdminBarberResponse>, Failure>> GetAdminPageAsync(
        AdminBarberStatus status,
        string? search,
        AdminBarberCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сколько профилей ждёт подтверждения — ровно <see cref="AdminBarberStatus.Pending"/>.
    /// </summary>
    /// <remarks>
    /// Предикат — <c>is_verified = false</c> и <b>без</b> <c>is_active</c>: очередь «На проверке»
    /// не прячет профиль, выключенный из поиска, и добавление <c>is_active</c> разошлось бы
    /// с разделом. Счётчик не делает join'ов с владельцем: email в сводке не нужен, а строка
    /// с оборванной ссылкой (сегодня это невозможно) была бы посчитана и не показана в списке.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<int, Failure>> CountPendingAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница очереди «Портфолио» на проверку: только <c>Pending</c>-фотографии, FIFO.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Предикат ровно тот же, что у счётчика сводки: <c>ModerationStatus == Pending</c>.
    /// Порядок — <c>created_at ASC, id ASC</c>: отдельной метки поступления у фотографии
    /// нет, кадр создаётся сразу в очередь; курсор — пара <c>(createdAt, photoId)</c>.
    /// </para>
    /// <para>
    /// Поиск — подстрока без учёта регистра по отображаемому имени барбера и email владельца
    /// профиля, служебные символы <c>%</c>, <c>_</c> и <c>\</c> экранируются.
    /// <paramref name="limit"/> — уже увеличенный на единицу размер страницы.
    /// </para>
    /// </remarks>
    /// <param name="cursor">Позиция последней строки предыдущей страницы.</param>
    /// <param name="search">Поиск по имени барбера или email владельца; <c>null</c> — без фильтра.</param>
    /// <param name="limit">Сколько строк прочитать; <c>limit &lt;= 0</c> — <c>400 admin.photos.page.limit</c>.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<AdminPortfolioPhotoResponse>, Failure>> GetAdminPortfolioPhotosPageAsync(
        AdminPhotoCursor? cursor,
        string? search,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сколько работ портфолио ждёт проверки.
    /// </summary>
    /// <remarks>
    /// Предикат совпадает с чтением очереди: <c>moderation_status = Pending</c>. Скрытие
    /// владельцем (<c>is_published = false</c>) и административная блокировка статус
    /// не меняют, поэтому такие кадры остаются в счётчике, пока их не проверили.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<int, Failure>> CountPendingPortfolioPhotosAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Карточка барбера любого статуса вместе с чек-листом готовности.
    /// </summary>
    /// <remarks>
    /// Публичное чтение <c>GetCardByIdAsync</c> отдаёт только активные и подтверждённые
    /// профили; админскому экрану нужны и остальные. Счётчики готовности считаются
    /// подзапросами, а фотографии читаются вторым запросом — <b>все</b>, включая скрытые
    /// и заблокированные, чтобы администратор видел, что именно скрыто. Коллекции
    /// профиля через <c>Include</c> не загружаются.
    /// </remarks>
    /// <param name="id">Идентификатор профиля барбера.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<AdminBarberDetailResponse, Failure>> GetAdminByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Добавляет новый профиль вместе с дочерними коллекциями.
    /// </summary>
    Task<UnitResult<Failure>> AddAsync(BarberProfile barberProfile, CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет изменения агрегата: правки корня, добавленные и удалённые дочерние сущности.
    /// </summary>
    Task<UnitResult<Failure>> UpdateAsync(BarberProfile barberProfile, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет профиль. Дочерние сущности уходят каскадом на уровне БД.
    /// </summary>
    Task<UnitResult<Failure>> DeleteAsync(BarberProfile barberProfile, CancellationToken cancellationToken = default);
}
