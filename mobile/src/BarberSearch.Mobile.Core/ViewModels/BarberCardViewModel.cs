using System.Collections.ObjectModel;
using System.Net;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.Bookings.CreateBooking;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Bookings;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Media;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Search;
using BarberSearch.Mobile.Core.Sync;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Карточка мастера и запись: шапка, услуги, свободное время и панель брони.
/// </summary>
/// <remarks>
/// <para>
/// Один ViewModel на экран: три состояния загрузки карточки (индикатор, контент, ошибка),
/// отдельное «не найден», выбор услуги/салона/даты и отправка брони. Экрана «Записи» пока
/// нет, поэтому после успеха панель остаётся на месте с подтверждением, а не уводит клиента
/// в несуществующий раздел.
/// </para>
/// <para>
/// Время в ответах — UTC, но показывается всегда в поясе салона (<see cref="SalonClock"/>):
/// часам телефона здесь не место. Тексты ошибок взяты дословно из веба
/// (<c>frontend/src/hooks/use-create-booking.ts</c>, <c>frontend/src/lib/errors.ts</c>),
/// ветвление — только по коду состояния и публичным кодам, английский <c>detail</c> не
/// показывается никогда.
/// </para>
/// <para>
/// Снимок выбранного слота (<see cref="BookingSnapshot"/>) неизменяем: сводка и запрос читают
/// только его, поэтому перезапрос сетки после успеха не подменяет подтверждение.
/// Ключ идемпотентности создаётся на попытку и переиспользуется всеми повторами.
/// </para>
/// <para>
/// Карточка, открытая из поиска, получает <see cref="BookingPrefill"/> — день, время и услугу —
/// и применяет его один раз: дата проверяется по «сегодня» салона, услуга берётся только из
/// активного прайса, а первый ответ сетки выбирает слот тем же путём, что и ручной тап. Салон
/// при этом остаётся основным, а без переноса карточка открывается как раньше.
/// </para>
/// <para>
/// Пока экран виден, повторяемый сбой чтения лечится сам: профиль, а затем недостающая сетка
/// повторяются с нарастающей паузой (<see cref="Api.AutoRetryLoop"/>), а под причиной видна
/// строка «Пробуем снова…». Запись не повторяется: бронь, отмена и отзыв по-прежнему только
/// по нажатию. «Повторить» у профиля и у слотов значит «повторить сейчас»: останавливает цикл,
/// читает без паузы и запускает его снова, только если сбой опять повторяемый.
/// </para>
/// <para>
/// Отзывы — отдельное чтение со своим снимком и своим циклом: у первой страницы и у следующей
/// страницы разные запросы, поэтому ошибившаяся страница повторяется секцией, а не карточкой.
/// Цикл отзывов армит и снимает та же пара <see cref="StartAutoRetry"/>/<see cref="StopAutoRetry"/>:
/// сигнал видимости у карточки один, и другого жизненного цикла у секции нет.
/// </para>
/// <para>
/// Избранное — тоже секция (<see cref="Favorite"/>): своё состояние, своя занятость и своя
/// причина сбоя. Карточка передаёт ей профиль после загрузки и повторяет чтение только при
/// смене входа, поэтому возврат на экран не делает лишнего запроса ради вида одной кнопки.
/// </para>
/// <para>
/// Профиль, первая страница отзывов и состояние избранного читаются через локальный кэш: при
/// сетевом сбое показывается последняя сохранённая копия, а над карточкой появляется пометка
/// с самой ранней датой сохранения из показанных частей. Слоты и бронь кэшу не принадлежат —
/// они всегда идут в сеть, и их отказ не стирает показанные профиль и отзывы.
/// </para>
/// </remarks>
public sealed partial class BarberCardViewModel : ObservableObject
{
    /// <summary>
    /// Предел комментария клиента: совпадает с доменным <c>Constants.MAX_CUSTOMER_NOTE_LENGTH</c>
    /// (в базе <c>varchar(500)</c>). Превышение — ошибка поля, а не молчаливая обрезка:
    /// потерянные данные клиент не увидел бы.
    /// </summary>
    public const int MaxNoteLength = Constants.MAX_CUSTOMER_NOTE_LENGTH;

    /// <summary>
    /// Горизонт записи в днях: сервер разрешает 90, интерфейс повторяет веб — 30.
    /// </summary>
    private const int SlotHorizonDays = 30;

    private static string NoReviewsTextValue => Loc.T("Пока нет отзывов");
    private static string OtherServicesGroupTitle => Loc.T("Прочие услуги");
    private static string VenueFallbackText => Loc.T("Салон");
    private static string NotWorkingDayValue => Loc.T("В этот день мастер не работает.");
    private static string NoFreeTimeValue => Loc.T("Свободного времени на этот день нет.");
    private static string ProfileLoadFailedValue => Loc.T("Не удалось загрузить профиль мастера.");
    private static string SlotsLoadFailedValue => Loc.T("Не удалось загрузить свободное время.");
    private static string RateLimitValue => Loc.T("Слишком много запросов. Подождите минуту и повторите.");
    private static string NetworkValue => Loc.T("Нет связи с сервером. Проверьте подключение и повторите попытку.");
    private static string BookingFailedValue => Loc.T("Не удалось записаться.");
    private static string SessionExpiredValue => Loc.T("Сессия истекла — войдите снова.");
    private static string SignInToBookValue => Loc.T("Войдите, чтобы подтвердить запись");
    private static string NoteTooLongValue => Loc.T("Комментарий — не длиннее {0} символов.", MaxNoteLength);
    private static string OverlapValue => Loc.T("Это время только что заняли. Выберите другое.");
    private static string LockTimeoutValue => Loc.T("Не удалось занять время, попробуйте ещё раз.");
    private static string StartAtInPastValue => Loc.T("Это время уже прошло. Обновите свободное время.");
    private static string StartAtTooFarValue => Loc.T("Это время слишком далеко. Обновите свободное время.");
    private static string ServiceGoneValue => Loc.T("Эта услуга или салон больше недоступны.");
    private static string RetryValue => Loc.T("Повторить");
    private static string BookValue => Loc.T("Записаться");
    private static string SendingValue => Loc.T("Отправляем…");
    private static string ChangeTimeValue => Loc.T("Выбрать другое время");
    private static string RefreshSlotsValue => Loc.T("Обновить свободное время");
    private static string TryAgainValue => Loc.T("Попробовать снова");

    // Коды создания брони живут в Application/Domain и на клиенте сравниваются строкой,
    // как auth.login.* в ProfileViewModel: в Contracts их нет.
    private const string IdempotencyKeyConflictCode = "booking.create.idempotencyKeyConflict";
    private const string StartAtInPastCode = "booking.create.startAt.inPast";
    private const string StartAtTooFarCode = "booking.create.startAt.tooFar";

    private readonly IBarberSearchApi _api;
    private readonly BarberSearchApiOptions _apiOptions;
    private readonly IBookingsApi _bookingsApi;
    private readonly TokenSession _session;
    private readonly TimeProvider _timeProvider;
    private readonly IOfflineReader? _offline;

    private Guid _barberProfileId;
    private Guid? _loadedProfileId;
    private BarberProfileResponse? _profile;
    private DateTimeOffset? _profileSavedAt;
    private DateTimeOffset? _offlineSavedAt;
    private string _primaryTimeZoneId = string.Empty;
    private string _latePolicy = string.Empty;

    private CancellationTokenSource? _slotsCts;
    private int _slotsGeneration;
    private bool _hasSlotsResponse;
    private DateOnly _slotsDate;
    private string _slotsTimeZoneId = string.Empty;
    private Guid _slotsSalonId;
    private Guid? _slotsBarberServiceId;

    private BookingSnapshot? _snapshot;
    private BarberSlotOption? _selectedSlot;
    private DateTimeOffset? _pendingStartAt;
    private string? _idempotencyKey;
    private BookingFailureKind _failureKind;
    private bool _sessionExpired;

    /// <summary>
    /// Контекст записи из поиска, ещё не применённый к форме; <c>null</c> — переноса нет.
    /// </summary>
    /// <remarks>
    /// Живёт от <see cref="SetBookingPrefill"/> до первого разложенного профиля: до него ещё
    /// неизвестны ни салон, ни его «сегодня», ни прайс, поэтому проверить дату и услугу нельзя.
    /// </remarks>
    private BookingPrefill? _pendingPrefill;

    /// <summary>
    /// Время из поиска для первого ответа сетки; <c>null</c> — автовыбор не нужен.
    /// </summary>
    /// <remarks>
    /// Снимается в начале первой загрузки сетки и живёт до её ответа: повтор, смена даты,
    /// услуги или салона и возврат на экран уже не выбирают слот сами.
    /// </remarks>
    private TimeOnly? _prefillSlotTime;

    /// <summary>
    /// Перенос уже израсходован: повторный переход по тому же маршруту его не вернёт.
    /// </summary>
    /// <remarks>
    /// Shell может применять параметры маршрута повторно при возврате на страницу из стека,
    /// поэтому одного «применено один раз» внутри <see cref="ApplyProfile"/> мало.
    /// </remarks>
    private bool _prefillCompleted;

    /// <summary>
    /// Специализация с открытой подсказкой; <c>null</c> — все подсказки закрыты.
    /// </summary>
    /// <remarks>
    /// Одно поле вместо перебора коллекции: открыта ровно одна подсказка, и прежний пункт
    /// снимается по этой ссылке. Загрузка профиля поле очищает — новый профиль приходит с
    /// новыми экземплярами пунктов, и старая ссылка показывала бы чужое описание.
    /// </remarks>
    private BarberSpecializationOption? _selectedSpecialization;

    // Границы календаря в календарных датах салона; DatePicker получает их же в DateTime.
    private DateOnly _minDate;
    private DateOnly _maxDate;

    private readonly AutoRetryLoop _autoRetry;

    /// <summary>
    /// Вид последнего сбоя чтения профиля или слотов: по нему решает автоповтор.
    /// </summary>
    private ApiFailureKind _lastFailureKind;

    /// <summary>
    /// Страница сейчас видна: без этого сигнала цикл повторов не запускается.
    /// </summary>
    private bool _isPageVisible;

    /// <summary>
    /// Создаёт карточку мастера.
    /// </summary>
    /// <param name="api">Публичные чтения: карточка, слоты и отзывы.</param>
    /// <param name="apiOptions">Адрес API: от него зависят абсолютные адреса медиа.</param>
    /// <param name="bookingsApi">Создание брони через клиент с Bearer.</param>
    /// <param name="session">Сессия — источник правды о входе.</param>
    /// <param name="timeProvider">Текущий момент: «сегодня» в поясе салона проверяется тестом.</param>
    /// <param name="accountApi">Текущий пользователь: идентификатор и свой профиль мастера.</param>
    /// <param name="favoritesApi">Избранное: состояние кнопки и две записи.</param>
    /// <param name="autoRetry">
    /// Цикл автоповтора профиля и слотов; <c>null</c> — собственный цикл с обычным расписанием.
    /// Параметр необязательный, чтобы существующие позиционные вызовы (DI и тесты) не менялись.
    /// </param>
    /// <param name="reviewsAutoRetry">
    /// Цикл автоповтора отзывов, отдельный от профиля и слотов: у секции свой снимок упавшей
    /// страницы, и её сбой не должен повторять сетку. <c>null</c> — обычное расписание.
    /// Параметр последний и необязательный, чтобы существующие позиционные вызовы не менялись.
    /// </param>
    /// <param name="offline">
    /// Локальный кэш чтений; <c>null</c> — прежнее поведение без кэша, все чтения идут в сеть.
    /// Необязательный параметр, чтобы существующие позиционные вызовы не менялись.
    /// </param>
    /// <param name="outbox">
    /// Очередь исходящих операций; <c>null</c> — избранное по-прежнему пишется прямо в API.
    /// </param>
    /// <param name="outboxSync">
    /// Движок очереди: передаётся переключателю избранного для вежливого запроса синхронизации.
    /// </param>
    public BarberCardViewModel(
        IBarberSearchApi api,
        BarberSearchApiOptions apiOptions,
        IBookingsApi bookingsApi,
        TokenSession session,
        TimeProvider timeProvider,
        IAccountApi accountApi,
        IFavoritesApi favoritesApi,
        AutoRetryLoop? autoRetry = null,
        AutoRetryLoop? reviewsAutoRetry = null,
        IOfflineReader? offline = null,
        IOutbox? outbox = null,
        IOutboxSync? outboxSync = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(apiOptions);
        ArgumentNullException.ThrowIfNull(bookingsApi);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(accountApi);
        ArgumentNullException.ThrowIfNull(favoritesApi);

        _api = api;
        _apiOptions = apiOptions;
        _bookingsApi = bookingsApi;
        _session = session;
        _timeProvider = timeProvider;
        _offline = offline;

        _autoRetry = autoRetry ?? new AutoRetryLoop();
        _autoRetry.StateChanged += OnAutoRetryStateChanged;

        Reviews = new BarberReviewsSection(api, reviewsAutoRetry, offline);

        // Кнопка избранного — отдельная секция: у неё свои занятость, причина сбоя и
        // идемпотентность, и карточке не нужно знать про эти состояния больше, чем «она есть».
        Favorite = new BarberFavoriteToggle(
            favoritesApi,
            accountApi,
            session,
            offline,
            outbox,
            outboxSync);

        // Пометка о сохранённых данных собирается из всех показанных частей, поэтому карточка
        // узнаёт о смене происхождения у секций, а не только в момент своей загрузки.
        Reviews.OfflineStateChanged += OnOfflineStateChanged;
        Favorite.OfflineStateChanged += OnOfflineStateChanged;
    }

    /// <summary>
    /// Идёт загрузка карточки.
    /// </summary>
    /// <remarks>
    /// Стартует взведённым: до первого ответа на экране индикатор, а не пустая шапка.
    /// </remarks>
    [ObservableProperty]
    private bool _isLoading = true;

    /// <summary>
    /// Профиль скрыт, не подтверждён или ссылка устарела.
    /// </summary>
    [ObservableProperty]
    private bool _isNotFound;

    /// <summary>
    /// Текст ошибки загрузки карточки; <c>null</c>, когда ошибки нет.
    /// </summary>
    [ObservableProperty]
    private string? _loadErrorText;

    /// <summary>
    /// Идёт запрос сетки слотов.
    /// </summary>
    [ObservableProperty]
    private bool _isSlotsLoading;

    /// <summary>
    /// Текст ошибки загрузки свободного времени; <c>null</c>, когда ошибки нет.
    /// </summary>
    [ObservableProperty]
    private string? _slotsErrorText;

    /// <summary>
    /// Цикл сам повторяет профиль или слоты: под причиной ошибки видна строка «Пробуем снова…».
    /// </summary>
    /// <remarks>
    /// Состояние цикла, а не экрана: свойство переключается подпиской на
    /// <see cref="AutoRetryLoop.StateChanged"/> и ничего не решает само.
    /// </remarks>
    [ObservableProperty]
    private bool _isAutoRetrying;

    /// <summary>
    /// Почему свободного времени нет: нерабочий день или всё занято.
    /// </summary>
    [ObservableProperty]
    private string? _emptySlotsText;

    /// <summary>
    /// Подсказка после смены услуги; <c>null</c>, когда прежний старт вернулся или его не было.
    /// </summary>
    [ObservableProperty]
    private BarberSlotChangeNotice? _serviceChangeNotice;

    /// <summary>
    /// Есть ли действующая сессия: без неё запись не отправляется.
    /// </summary>
    [ObservableProperty]
    private bool _isAuthenticated;

    /// <summary>
    /// Текст ошибки отправки брони; <c>null</c>, когда ошибки нет.
    /// </summary>
    [ObservableProperty]
    private string? _bookingErrorText;

    /// <summary>
    /// Идёт отправка брони: кнопка называется «Отправляем…», повтор игнорируется.
    /// </summary>
    [ObservableProperty]
    private bool _isBooking;

    /// <summary>
    /// Бронь создана: панель показывает подтверждение вместо формы.
    /// </summary>
    [ObservableProperty]
    private bool _isBooked;

    /// <summary>
    /// Комментарий клиента; обрезается по краям при отправке.
    /// </summary>
    [ObservableProperty]
    private string _customerNote = string.Empty;

    /// <summary>
    /// Выбранная услуга; <c>null</c> — только до загрузки профиля. Пункт «Любая услуга» — это
    /// экземпляр <see cref="AnyServiceOption"/> из <see cref="ServiceOptions"/>, а не <c>null</c>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServiceFieldText))]
    private BarberServiceOption? _selectedService;

    /// <summary>
    /// Подпись поля «Услуга»: название выбранной услуги или «Любая услуга».
    /// </summary>
    /// <remarks>
    /// «Любая услуга» больше не пункт плоского <c>Picker</c>: поле показывает текст выбора, а
    /// не строку сгруппированного списка, поэтому без выбора оно читается как первый пункт
    /// селекта веба, а не остаётся пустым.
    /// </remarks>
    public string ServiceFieldText => SelectedService?.DisplayText ?? Loc.T("Любая услуга");

    /// <summary>
    /// Тот же экземпляр «Любой услуги», что лежит в <see cref="ServiceOptions"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="SelectServiceAsync"/> выходит по <c>ReferenceEquals</c> и игнорирует
    /// <c>null</c>, поэтому новый <see cref="BarberServiceOption.AnyService"/> на каждый тап
    /// не подошёл бы: экран выбора возвращает именно этот пункт.
    /// </remarks>
    public BarberServiceOption AnyServiceOption => ServiceOptions[0];

    /// <summary>
    /// Выбранный салон: от него зависят пояс, «сегодня» и сетка.
    /// </summary>
    [ObservableProperty]
    private BarberSalonOption? _selectedSalon;

    /// <summary>
    /// Выбранная календарная дата салона.
    /// </summary>
    /// <remarks>
    /// Хранится как <see cref="DateTime"/>, потому что столько ждёт <c>DatePicker</c>; время
    /// суток не используется никогда — в запрос уходят только компоненты даты.
    /// </remarks>
    [ObservableProperty]
    private DateTime _selectedDate = DateTime.Today;

    /// <summary>
    /// Минимальная дата календаря: сегодня в поясе выбранного салона.
    /// </summary>
    [ObservableProperty]
    private DateTime _minimumDate = DateTime.Today;

    /// <summary>
    /// Максимальная дата календаря: сегодня + 30 дней.
    /// </summary>
    [ObservableProperty]
    private DateTime _maximumDate = DateTime.Today.AddDays(SlotHorizonDays);

    /// <summary>
    /// Услуги в прайсе карточки (только активные).
    /// </summary>
    public ObservableCollection<BarberServiceOption> Services { get; } = [];

    /// <summary>
    /// Тот же прайс, разложенный по специализациям: заголовок группы и её строки.
    /// </summary>
    /// <remarks>
    /// Источник для блока «Услуги»: специализация читается заголовком, а не бейджем на каждой
    /// строке, поэтому длинное название больше не обрезается. Порядок групп и строк повторяет
    /// <see cref="Services"/> (категория → специализация → название), а строки без
    /// специализации собраны в последнюю группу «Прочие услуги».
    /// </remarks>
    public ObservableCollection<BarberServiceGroup> ServiceGroups { get; } = [];

    /// <summary>
    /// Пункты выбора услуги: «Любая услуга» плюс активные услуги прайса.
    /// </summary>
    /// <remarks>
    /// Источник и для групп фильтра, и для пункта «Любая услуга»; порядок — порядок ответа API.
    /// </remarks>
    public ObservableCollection<BarberServiceOption> ServiceOptions { get; } = [];

    /// <summary>
    /// Тот же прайс, разложенный по специализациям для экрана выбора услуги.
    /// </summary>
    /// <remarks>
    /// Группы идут по алфавиту специализаций (русская локаль), строки внутри — в порядке API, а
    /// «Любая услуга» стоит над списком и в группы не попадает. Раскладку делает чистая
    /// <see cref="BarberServiceFilterGroups.Build"/>.
    /// </remarks>
    public ObservableCollection<BarberServiceFilterGroup> ServiceFilterGroups { get; } = [];

    /// <summary>
    /// Салоны мастера вместе с поясами.
    /// </summary>
    public ObservableCollection<BarberSalonOption> Salons { get; } = [];

    /// <summary>
    /// Свободные слоты выбранного дня.
    /// </summary>
    public ObservableCollection<BarberSlotOption> Slots { get; } = [];

    /// <summary>
    /// Фотографии портфолио в порядке сервера: он уже отсортировал их по <c>sortOrder</c>.
    /// </summary>
    public ObservableCollection<BarberPhotoOption> Photos { get; } = [];

    /// <summary>
    /// Чипы языков общения в порядке сервера.
    /// </summary>
    public ObservableCollection<string> LanguageChips { get; } = [];

    /// <summary>
    /// Списки раздела «О мастере» в веб-порядке; пустые списки сюда не попадают.
    /// </summary>
    public ObservableCollection<BarberInfoList> AboutLists { get; } = [];

    /// <summary>
    /// Специализации из справочника в порядке сервера.
    /// </summary>
    /// <remarks>
    /// Названия показываются бейджами-чипами, а описание открывается тапом: hover на телефоне
    /// нет, поэтому веб-подсказка адаптирована под палец. Открыт максимум один пункт — см.
    /// <see cref="ToggleSpecializationCommand"/>.
    /// </remarks>
    public ObservableCollection<BarberSpecializationOption> Specializations { get; } = [];

    /// <summary>
    /// Чипы способов оплаты в порядке сервера.
    /// </summary>
    public ObservableCollection<string> PaymentChips { get; } = [];

    /// <summary>
    /// Секция отзывов: своя пагинация, свои ошибки и «Повторить».
    /// </summary>
    public BarberReviewsSection Reviews { get; }

    /// <summary>
    /// Переключатель «в избранном» в шапке карточки.
    /// </summary>
    /// <remarks>
    /// Секция, как и <see cref="Reviews"/>: страница биндится к <c>Favorite</c>, а карточка
    /// только передаёт ей профиль и признак входа. Свой профиль кнопка прячет сама — по
    /// ответу <c>GET api/auth/me</c>, а не по данным публичной карточки.
    /// </remarks>
    public BarberFavoriteToggle Favorite { get; }

    /// <summary>
    /// Пометка о показанных сохранённых данных; <c>null</c>, пока на экране только свежие.
    /// </summary>
    /// <remarks>
    /// Показываются профиль, отзывы и состояние избранного — пометка появляется, если хотя бы
    /// одна из этих частей пришла из кэша, и содержит самый ранний момент сохранения. Слоты
    /// в кэш не пишутся и в пометку не входят.
    /// </remarks>
    public string? OfflineNotice => _offlineSavedAt is { } savedAt ? OfflineText.Notice(savedAt) : null;

    /// <summary>
    /// Показывать ли пометку о показанных сохранённых данных.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// Есть ли загруженная карточка.
    /// </summary>
    public bool HasProfile => _profile is not null;

    /// <summary>
    /// Видно ли содержимое карточки: профиль загружен и не «не найден».
    /// </summary>
    public bool IsContentVisible => _profile is not null && !IsNotFound;

    /// <summary>
    /// Есть ли ошибка загрузки карточки, которую надо показать.
    /// </summary>
    public bool HasLoadError => LoadErrorText is not null;

    /// <summary>
    /// Имя мастера.
    /// </summary>
    public string DisplayName => _profile?.DisplayName ?? string.Empty;

    /// <summary>
    /// Грейд по-русски.
    /// </summary>
    public string GradeText => _profile is null ? string.Empty : BarberText.GradeText(_profile.Grade);

    /// <summary>
    /// Рейтинг и отзывы одной строкой; без рейтинга — «Пока нет отзывов».
    /// </summary>
    public string RatingText => _profile is null
        ? string.Empty
        : _profile.Rating is null
            ? NoReviewsTextValue
            : string.Concat(
                BarberText.Rating(_profile.Rating),
                " · ",
                BarberText.Reviews(_profile.ReviewsCount));

    /// <summary>
    /// Место приёма основного салона.
    /// </summary>
    public string PlaceText
    {
        get
        {
            var salon = Salons.FirstOrDefault(item => item.IsPrimary) ?? Salons.FirstOrDefault();

            return salon is null
                ? Loc.T("Салон не указан")
                : BarberText.Place(salon.Kind, salon.Name, salon.City);
        }
    }

    /// <summary>
    /// Есть ли активные услуги в прайсе.
    /// </summary>
    public bool HasServices => Services.Count > 0;

    /// <summary>
    /// Нужно ли показать, что прайс пуст.
    /// </summary>
    public bool HasNoServices => Services.Count == 0;

    /// <summary>
    /// Есть ли у мастера хотя бы один салон: без места приёма записываться некуда.
    /// </summary>
    public bool HasSalons => Salons.Count > 0;

    /// <summary>
    /// Нужно ли показать, что мастер не указал место приёма.
    /// </summary>
    public bool HasNoSalons => Salons.Count == 0;

    /// <summary>
    /// Ровно один салон: вместо выбора места показывается его название.
    /// </summary>
    public bool HasSingleSalon => Salons.Count == 1;

    /// <summary>
    /// Больше одного салона: только тогда показывается выбор места.
    /// </summary>
    public bool HasMultipleSalons => Salons.Count > 1;

    /// <summary>
    /// Абсолютный адрес аватара: вариант <c>md</c> (192 px) на 64 pt при тройной плотности.
    /// </summary>
    /// <remarks>
    /// <c>null</c> — аватара нет или он скрыт администратором. Управления аватаром на
    /// карточке нет: она только читает публичное поле.
    /// </remarks>
    public string? AvatarImageUrl => string.IsNullOrWhiteSpace(_profile?.AvatarUrl)
        ? null
        : MediaUrl.Resolve(_apiOptions.BaseAddress, MediaUrl.Resize(_profile!.AvatarUrl!, "md"));

    /// <summary>
    /// Есть ли аватар для показа картинкой.
    /// </summary>
    public bool HasAvatar => AvatarImageUrl is not null;

    /// <summary>
    /// Показывать ли инициалы: заглушка вместо картинки.
    /// </summary>
    public bool ShowInitials => !HasAvatar;

    /// <summary>
    /// Инициалы мастера для заглушки аватара.
    /// </summary>
    public string Initials => BarberText.Initials(DisplayName);

    /// <summary>
    /// Подтверждён ли профиль администратором.
    /// </summary>
    public bool IsVerified => _profile?.IsVerified ?? false;

    /// <summary>
    /// Стаж в шапке: «Стаж: 8 лет».
    /// </summary>
    public string ExperienceText => _profile is null
        ? string.Empty
        : Loc.T("Стаж: {0}", BarberText.Experience(_profile.YearsOfExperience));

    /// <summary>
    /// Есть ли языки общения.
    /// </summary>
    public bool HasLanguages => LanguageChips.Count > 0;

    /// <summary>
    /// Показывать ли раздел «О мастере»: нужен хотя бы один из его блоков.
    /// </summary>
    public bool HasAbout => !string.IsNullOrWhiteSpace(_profile?.Bio)
        || HasLanguages
        || AboutLists.Count > 0;

    /// <summary>
    /// Описание мастера как есть, с переносами строк; пусто, если его нет.
    /// </summary>
    public string Bio => _profile?.Bio?.Trim() ?? string.Empty;

    /// <summary>
    /// Есть ли описание «о себе».
    /// </summary>
    public bool HasBio => Bio.Length > 0;

    /// <summary>
    /// Есть ли чем заполнить «Специализации».
    /// </summary>
    public bool HasSpecializations => Specializations.Count > 0;

    /// <summary>
    /// Описание открытой специализации для панели под рядом чипов; <c>null</c> — панели нет.
    /// </summary>
    public string? SelectedSpecializationDescription => _selectedSpecialization?.HasDescription == true
        ? _selectedSpecialization.Description!.Trim()
        : null;

    /// <summary>
    /// Видна ли панель описания под рядом чипов.
    /// </summary>
    public bool HasSelectedSpecializationDescription => SelectedSpecializationDescription is not null;

    /// <summary>
    /// Есть ли способы оплаты.
    /// </summary>
    public bool HasPayments => PaymentChips.Count > 0;

    /// <summary>
    /// Правило опозданий: «Опоздания: 10 minutes»; пусто, если правила нет.
    /// </summary>
    public string LatePolicyText => _latePolicy.Length == 0
        ? string.Empty
        : Loc.T("Опоздания: {0}", _latePolicy);

    /// <summary>
    /// Есть ли правило опозданий: пустая строка и пробелы секции не создают.
    /// </summary>
    public bool HasLatePolicy => _latePolicy.Length > 0;

    /// <summary>
    /// Есть ли фотографии портфолио: без них секции «Работы» нет.
    /// </summary>
    public bool HasPhotos => Photos.Count > 0;

    /// <summary>
    /// Есть ли ошибка загрузки слотов.
    /// </summary>
    public bool HasSlotsError => SlotsErrorText is not null;

    /// <summary>
    /// Нужно ли показать причину пустой сетки.
    /// </summary>
    public bool HasEmptySlots => EmptySlotsText is not null;

    /// <summary>
    /// Видна ли подсказка «выберите услугу»: слоты показаны, но записаться нельзя.
    /// </summary>
    public bool ShowSlotsHint => _hasSlotsResponse && !CanSelectSlots;

    /// <summary>
    /// Можно ли выбирать слот: услуга выбрана и сервер вернул её <c>barberServiceId</c>.
    /// </summary>
    /// <remarks>
    /// В режиме «Любая услуга» сетка видна, но пара для брони неизвестна — сервер отдаёт
    /// <c>barberServiceId = null</c>. Поэтому выбор слота в этом режиме ничего не делает.
    /// </remarks>
    public bool CanSelectSlots => _slotsBarberServiceId is not null && !IsSlotsLoading;

    /// <summary>
    /// Показывать подсказку после смены услуги.
    /// </summary>
    public bool HasServiceChangeNotice => ServiceChangeNotice is not null;

    /// <summary>
    /// Текст подсказки: «Время 14:00 не подходит для услуги „Стрижка“ (60 мин). Ближайшее
    /// свободное — 14:30.».
    /// </summary>
    public string ServiceChangeNoticeText => ServiceChangeNotice is { } notice
        ? Loc.T(
            "Время {0} не подходит для услуги „{1}“ ({2} мин). Ближайшее свободное — {3}.",
            notice.TargetTimeText,
            notice.ServiceName,
            notice.DurationMinutes,
            notice.NearestTimeText)
        : string.Empty;

    /// <summary>
    /// Подпись действия подсказки: «Выбрать 14:30».
    /// </summary>
    public string ServiceChangeActionText => ServiceChangeNotice is { } notice
        ? Loc.T("Выбрать {0}", notice.NearestTimeText)
        : string.Empty;

    /// <summary>
    /// Календарная дата выбранного дня.
    /// </summary>
    public DateOnly SelectedDateOnly => DateOnly.FromDateTime(SelectedDate);

    /// <summary>
    /// Выбранная дата для показа: «воскресенье, 15 ноября».
    /// </summary>
    public string SelectedDateText => SalonClock.FormatDate(SelectedDateOnly);

    /// <summary>
    /// Видна ли панель записи: есть снимок слота, ошибка отправки или подтверждение.
    /// </summary>
    public bool IsBookingPanelVisible => _snapshot is not null || IsBooked || BookingErrorText is not null;

    /// <summary>
    /// Видна ли сводка выбранного слота.
    /// </summary>
    public bool IsSummaryVisible => _snapshot is not null;

    /// <summary>
    /// Сводка: «воскресенье, 15 ноября, 18:30–19:15».
    /// </summary>
    public string SummaryDateText => _snapshot is null
        ? string.Empty
        : string.Concat(SalonClock.FormatDate(_snapshot.Date), ", ", _snapshot.TimeRangeText);

    /// <summary>
    /// Сводка: услуга и салон.
    /// </summary>
    public string SummaryServiceText => _snapshot is null
        ? string.Empty
        : string.Concat(_snapshot.ServiceName, " · ", VenueName);

    /// <summary>
    /// Сводка: цена на момент выбора.
    /// </summary>
    public string SummaryPriceText => _snapshot is null
        ? string.Empty
        : BarberText.Price(_snapshot.Price);

    /// <summary>
    /// Видна ли просьба войти вместо формы записи.
    /// </summary>
    public bool IsSignInVisible => _snapshot is not null && !IsAuthenticated && !IsBooked;

    /// <summary>
    /// Текст просьбы войти: обычный или «сессия истекла» после <c>401</c>.
    /// </summary>
    public string SignInText => _sessionExpired ? SessionExpiredValue : SignInToBookValue;

    /// <summary>
    /// Видна ли форма записи: сводка уже есть, вход выполнен.
    /// </summary>
    public bool IsBookFormVisible => _snapshot is not null && IsAuthenticated && !IsBooked;

    /// <summary>
    /// Видна ли ошибка отправки брони.
    /// </summary>
    public bool IsBookingErrorVisible => BookingErrorText is not null;

    /// <summary>
    /// Видна ли основная кнопка отправки.
    /// </summary>
    public bool IsSubmitVisible => IsBookFormVisible
        && _failureKind is BookingFailureKind.None
            or BookingFailureKind.Retry
            or BookingFailureKind.KeyConflict;

    /// <summary>
    /// Можно ли нажимать основные кнопки: идёт запрос или комментарий длиннее предела.
    /// </summary>
    public bool IsSubmitEnabled => !IsBooking && !IsNoteTooLong;

    /// <summary>
    /// Надпись на основной кнопке: от неё зависит, повтор это или новая попытка.
    /// </summary>
    public string SubmitButtonText => IsBooking
        ? SendingValue
        : _failureKind switch
        {
            BookingFailureKind.Retry => RetryValue,
            BookingFailureKind.KeyConflict => TryAgainValue,
            _ => BookValue,
        };

    /// <summary>
    /// Видна ли второстепенная кнопка («Выбрать другое время» / «Обновить свободное время»).
    /// </summary>
    public bool IsBookingActionsVisible => IsBookingPanelVisible && !IsBooked && !IsBooking;

    /// <summary>
    /// Надпись на второстепенной кнопке.
    /// </summary>
    public string SecondaryButtonText =>
        _failureKind == BookingFailureKind.Unavailable ? RefreshSlotsValue : ChangeTimeValue;

    /// <summary>
    /// Видно ли подтверждение созданной брони.
    /// </summary>
    public bool IsSuccessVisible => IsBooked;

    /// <summary>
    /// Можно ли начать новую запись после подтверждения.
    /// </summary>
    public bool IsBookAgainVisible => IsBooked && !IsBooking;

    /// <summary>
    /// Сколько символов комментария ещё помещается.
    /// </summary>
    public string NoteHintText => Loc.T(
        "Осталось {0}",
        (MaxNoteLength - CustomerNote.Length).ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// Комментарий длиннее предела: в таком виде он на сервер не уходит.
    /// </summary>
    /// <remarks>
    /// Длина считается без пробелов по краям — ровно то значение, которое ушло бы в запрос.
    /// Поле в разметке ограничено <c>MaxLength</c>, поэтому руками предел не превысить, но
    /// проверка живёт здесь: обрезать текст молча нельзя, а другой клиент или будущая
    /// разметка могут прислать и более длинный.
    /// </remarks>
    public bool IsNoteTooLong => CustomerNote.Trim().Length > MaxNoteLength;

    /// <summary>
    /// Ошибка поля комментария; пустая строка, пока предел не превышен.
    /// </summary>
    public string NoteErrorText => IsNoteTooLong ? NoteTooLongValue : string.Empty;

    /// <summary>
    /// Принимает контекст записи из выполненного поиска до первой загрузки карточки.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Вызывается страницей из параметра маршрута. Значения применяются в
    /// <see cref="ApplyProfile"/>, когда уже известны салон, его «сегодня» и активный прайс:
    /// только тогда можно проверить дату и убедиться, что услугу мастер оказывает.
    /// </para>
    /// <para>
    /// Перенос одноразовый: после первого разложенного профиля метод ничего не делает, поэтому
    /// повторное применение параметров Shell на возврате из стека, смена даты, услуги, салона
    /// или слота не возвращают выбор к поиску. Пустой контекст — обычное открытие карточки.
    /// </para>
    /// </remarks>
    /// <param name="prefill">Контекст поиска; <c>null</c> или пустой — переноса нет.</param>
    public void SetBookingPrefill(BookingPrefill? prefill)
    {
        if (_prefillCompleted || _loadedProfileId is not null)
        {
            return;
        }

        _pendingPrefill = prefill is { IsEmpty: false } ? prefill : null;
    }

    /// <summary>
    /// Открывает карточку: проверяет сессию, грузит профиль и слоты один раз на <paramref name="barberId"/>.
    /// </summary>
    /// <remarks>
    /// Повторное появление экрана (возврат с вкладки «Профиль») только перечитывает признак
    /// входа: карточка и выбранный слот остаются на месте, сеть не трогается. Отсутствующий
    /// или невалидный идентификатор даёт состояние «не найден» без запроса.
    /// </remarks>
    /// <param name="barberId">Идентификатор профиля из маршрута; <c>null</c> — ссылка битая.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task InitializeAsync(Guid? barberId, CancellationToken cancellationToken = default)
    {
        await _session.EnsureLoadedAsync(cancellationToken);

        IsAuthenticated = _session.IsAuthenticated;

        if (IsAuthenticated)
        {
            _sessionExpired = false;
        }

        if (barberId is null)
        {
            IsNotFound = true;
            IsLoading = false;
            Favorite.ApplySignedOutState();
            SyncOfflineNotice();

            return;
        }

        if (_loadedProfileId == barberId)
        {
            // Возврат на экран: профиль и слоты не перечитываются, а вот вход мог измениться.
            // Состояние избранного читается только на переходе «вышел → вошёл» (и наоборот):
            // у секции уже есть ответ, и второй запрос на каждое появление не нужен.
            if (!IsAuthenticated)
            {
                Favorite.ApplySignedOutState();
            }
            else if (!Favorite.IsAuthenticated)
            {
                await Favorite.InitializeAsync(barberId.Value, cancellationToken);
            }
            else if (Favorite.HasPendingOperation)
            {
                // Пока страница была скрыта, подписки на очередь не было: операция могла
                // завершиться или исчезнуть. Тихое перечитывание сверяет сердечко с сервером.
                await Favorite.ReconcileAsync(cancellationToken);
            }

            SyncOfflineNotice();

            return;
        }

        await LoadProfileAsync(barberId.Value, cancellationToken);
    }

    /// <summary>
    /// Применяет изменение очереди к показанному состоянию карточки.
    /// </summary>
    /// <remarks>
    /// Карточка только делегирует: у избранного своё состояние и своё тихое перечитывание.
    /// Страница зовёт метод из обработчика <c>IOutboxEvents.Changed</c> на UI-потоке.
    /// </remarks>
    /// <param name="args">Изменение очереди.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public Task OnOutboxChangedAsync(
        OutboxChangedEventArgs args,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);

        return Favorite.OnOutboxChangedAsync(args, cancellationToken);
    }

    /// <summary>
    /// Применяет событие delta-синхронизации к карточке мастера.
    /// </summary>
    /// <remarks>
    /// Избранное — единственный синхронизируемый ресурс карточки: профиль, отзывы и слоты
    /// остаются онлайн- или TTL-чтениями. Событие <c>favorites</c> тихо перечитывает признак
    /// «в избранном» штатным путём переключателя, не сбрасывая неподтверждённую операцию;
    /// другие ресурсы карточку не интересуют. Страница зовёт метод на UI-потоке из
    /// обработчика <see cref="ISyncEvents.Changed"/>.
    /// </remarks>
    /// <param name="resource">Ресурс, изменения которого применил delta-движок.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public Task OnSyncAppliedAsync(
        SyncResource resource,
        CancellationToken cancellationToken = default)
    {
        if (resource != SyncResource.Favorites)
        {
            return Task.CompletedTask;
        }

        return Favorite.OnSyncAppliedAsync(resource, cancellationToken);
    }

    /// <summary>
    /// Сообщает, что страница видна, и запускает автоповтор недостающего чтения.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Зовётся страницей при каждом появлении и каждом возврате из фона. Идемпотентен: без
    /// повторяемого сбоя, при окончательном отказе, во время загрузки или при работающем цикле
    /// ничего не делает.
    /// </para>
    /// <para>
    /// Тот же сигнал армит цикл отзывов: второй подписки на видимость у секции нет, и её сбой
    /// повторяется, только пока карточка на экране. Секция начинает повтор лишь при своём
    /// повторяемом снимке — решение остаётся за ней.
    /// </para>
    /// <para>
    /// Запуск и остановка обязаны идти из UI-потока: <see cref="AutoRetryLoop.StateChanged"/>
    /// синхронно меняет привязанное <see cref="IsAutoRetrying"/>. Поэтому метод зовут только
    /// из жизненного цикла страницы, а не из фонового <c>catch</c>.
    /// </para>
    /// </remarks>
    public void StartAutoRetry()
    {
        _isPageVisible = true;

        TryStartAutoRetry();
        Reviews.StartAutoRetry();
    }

    /// <summary>
    /// Сообщает, что страница скрыта, и останавливает автоповтор.
    /// </summary>
    /// <remarks>
    /// Идемпотентен. Остановка отменяет паузу и запрос в полёте, а <see cref="IsAutoRetrying"/>
    /// сразу становится <c>false</c>: ушедшая страница не показывает повтор и не ходит в сеть.
    /// Цикл отзывов гаснет вместе с карточкой — у секции своего жизненного цикла нет.
    /// </remarks>
    public void StopAutoRetry()
    {
        _isPageVisible = false;

        StopAutoRetryLoop();
        Reviews.StopAutoRetry();
    }

    /// <summary>
    /// Завершается, когда цикл автоповтора останавливается: тесты ждут его вместо пауз.
    /// </summary>
    internal Task AutoRetryCompletion => _autoRetry.Completion;

    /// <summary>
    /// Цикл автоповтора: тестам нужен счётчик попыток, приложению — нет.
    /// </summary>
    internal AutoRetryLoop AutoRetry => _autoRetry;

    /// <summary>
    /// Меняет услугу и перезапрашивает сетку: у услуги своя длительность и шаг.
    /// </summary>
    /// <param name="service">Новый пункт выбора; <c>null</c> игнорируется.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task SelectServiceAsync(
        BarberServiceOption? service,
        CancellationToken cancellationToken = default)
    {
        if (service is null || _profile is null || ReferenceEquals(service, SelectedService))
        {
            return;
        }

        // Явно выбранный старт переживает смену услуги: после ответа он ищется в новой сетке,
        // а снимок брони собирается заново — иначе POST ушёл бы со старой услугой и ценой.
        _pendingStartAt = _selectedSlot?.StartAt;
        ServiceChangeNotice = null;

        SelectedService = service;
        ResetBookingState();

        await LoadSlotsAsync(cancellationToken);
    }

    /// <summary>
    /// Меняет салон: пересчитывает «сегодня» в его поясе и перезапрашивает сетку.
    /// </summary>
    /// <remarks>
    /// В другом поясе выбранная дата могла оказаться в прошлом — тогда берётся сегодня
    /// нового салона, как в вебе.
    /// </remarks>
    /// <param name="salon">Новый салон; <c>null</c> игнорируется.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task SelectSalonAsync(
        BarberSalonOption? salon,
        CancellationToken cancellationToken = default)
    {
        if (salon is null || _profile is null || ReferenceEquals(salon, SelectedSalon))
        {
            return;
        }

        SelectedSalon = salon;
        UpdateDateBounds();

        if (SelectedDateOnly < _minDate || SelectedDateOnly > _maxDate)
        {
            SelectedDate = MinimumDate;
        }

        // Другое место — другая сетка: прежний старт не восстанавливаем и подсказку не рождаем.
        _pendingStartAt = null;
        ServiceChangeNotice = null;

        ResetBookingState();

        await LoadSlotsAsync(cancellationToken);
    }

    /// <summary>
    /// Меняет дату и перезапрашивает сетку.
    /// </summary>
    /// <param name="date">Новая дата из календаря.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task SelectDateAsync(DateTime date, CancellationToken cancellationToken = default)
    {
        var onlyDate = DateOnly.FromDateTime(date);

        if (_profile is null || onlyDate == SelectedDateOnly)
        {
            return;
        }

        SelectedDate = date.Date;

        if (onlyDate < _minDate || onlyDate > _maxDate)
        {
            // Календарь уже ограничен, но защищаемся: дату вне горизонта сервер отвергнет.
            return;
        }

        // Другой день — другая сетка: прежний старт не восстанавливаем и подсказку не рождаем.
        _pendingStartAt = null;
        ServiceChangeNotice = null;

        ResetBookingState();

        await LoadSlotsAsync(cancellationToken);
    }

    /// <summary>
    /// Открывает или закрывает описание специализации: на телефоне тап заменяет веб-hover.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Открыта ровно одна подсказка: тап по выбранному чипу закрывает её, тап по другому
    /// переключает, снимая выделение с прежнего. Пункт без описания статичен — тап по нему
    /// ничего не меняет и ничего не показывает: пустая подсказка хуже её отсутствия.
    /// </para>
    /// <para>
    /// Описание берётся из того же <see cref="BarberSpecializationOption"/>, поэтому второго
    /// списка описаний нет: чип и панель всегда говорят об одном пункте.
    /// </para>
    /// </remarks>
    /// <param name="specialization">Чип, по которому нажали.</param>
    [RelayCommand]
    private void ToggleSpecialization(BarberSpecializationOption? specialization)
    {
        if (specialization is null || !specialization.HasDescription)
        {
            return;
        }

        // Повторный тап по открытому пункту закрывает подсказку, а не открывает её заново.
        var close = ReferenceEquals(specialization, _selectedSpecialization);

        if (_selectedSpecialization is not null)
        {
            _selectedSpecialization.IsSelected = false;
            _selectedSpecialization = null;
        }

        if (!close)
        {
            specialization.IsSelected = true;
            _selectedSpecialization = specialization;
        }

        OnPropertyChanged(nameof(SelectedSpecializationDescription));
        OnPropertyChanged(nameof(HasSelectedSpecializationDescription));
    }

    /// <summary>
    /// Повторяет загрузку карточки после ошибки — сразу, по кнопке.
    /// </summary>
    /// <remarks>
    /// Кнопка значит «повторить сейчас»: цикл автоповтора останавливается, карточка читается
    /// без паузы, и цикл запускается заново только при повторяемом сбое.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RetryLoadAsync(CancellationToken cancellationToken)
    {
        if (_barberProfileId == Guid.Empty)
        {
            return;
        }

        StopAutoRetryLoop();

        await LoadProfileAsync(_barberProfileId, cancellationToken);

        TryStartAutoRetry();
    }

    /// <summary>
    /// Повторяет загрузку свободного времени после ошибки — сразу, по кнопке.
    /// </summary>
    /// <remarks>
    /// Как и у профиля: фон останавливается, сетка читается без паузы, цикл возвращается только
    /// при повторяемом сбое.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RetrySlotsAsync(CancellationToken cancellationToken)
    {
        StopAutoRetryLoop();

        SlotsErrorText = null;

        await LoadSlotsAsync(cancellationToken);

        TryStartAutoRetry();
    }

    /// <summary>
    /// Выбирает слот и делает неизменяемый снимок будущей брони.
    /// </summary>
    /// <remarks>
    /// Без выбранной услуги тап ничего не делает: паре «услуга + длительность» взяться
    /// неоткуда, а отправлять бронь без <c>barberServiceId</c> сервер не станет.
    /// </remarks>
    /// <param name="slot">Слот, по которому нажали.</param>
    [RelayCommand(CanExecute = nameof(CanSelectSlot))]
    private void SelectSlot(BarberSlotOption? slot)
    {
        if (slot is null || !CanSelectSlots || SelectedService is null || ReferenceEquals(slot, _selectedSlot))
        {
            return;
        }

        ApplySlotSelection(slot);
    }

    /// <summary>
    /// Выбирает ближайший слот из подсказки после смены услуги — обычным путём выбора.
    /// </summary>
    [RelayCommand]
    private void SelectNearestSlot()
    {
        if (IsBooking
            || !CanSelectSlots
            || SelectedService is null
            || ServiceChangeNotice is not { } notice)
        {
            return;
        }

        ApplySlotSelection(notice.Nearest);
    }

    /// <summary>
    /// Отмечает слот выбранным и собирает новый неизменяемый снимок брони.
    /// </summary>
    /// <remarks>
    /// Снимок строится только здесь и только из текущих <see cref="SelectedService"/>,
    /// <see cref="Slots"/> и идентификаторов последнего ответа сетки. Поэтому восстановление
    /// старта после смены услуги не может оставить старую услугу или цену: снимок создаётся
    /// заново. Ручной выбор всегда снимает подсказку.
    /// </remarks>
    /// <param name="slot">Слот текущей сетки.</param>
    private void ApplySlotSelection(BarberSlotOption slot)
    {
        if (_selectedSlot is not null)
        {
            _selectedSlot.IsSelected = false;
        }

        slot.IsSelected = true;
        _selectedSlot = slot;
        _snapshot = new BookingSnapshot(
            _slotsDate,
            _slotsTimeZoneId,
            _slotsSalonId,
            _slotsBarberServiceId!.Value,
            slot.StartAt,
            slot.EndAt,
            SelectedService!.Name,
            SelectedService.Price,
            slot.TimeText);
        ServiceChangeNotice = null;
        _idempotencyKey = NewKey();
        _failureKind = BookingFailureKind.None;
        _sessionExpired = false;
        BookingErrorText = null;
        IsBooked = false;
        CustomerNote = string.Empty;

        RaiseBookingChanged();
    }

    /// <summary>
    /// Отправляет бронь по выбранному снимку.
    /// </summary>
    /// <remarks>
    /// Пока запрос в полёте, повтор игнорируется: двойное нажатие не создаёт вторую бронь.
    /// Без сессии запрос не уходит вовсе — панель вместо формы просит войти. После
    /// <c>401</c> обработчик уже погасил пару, поэтому панель сразу переходит в то же
    /// состояние с текстом «Сессия истекла — войдите снова.».
    /// Комментарий длиннее предела тоже не отправляется: его ошибка стоит у поля, а не
    /// в <see cref="BookingErrorText"/> — это ошибка ввода, а не ответа сервера.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task BookAsync(CancellationToken cancellationToken)
    {
        if (IsBooking || _snapshot is null || !IsAuthenticated || IsNoteTooLong)
        {
            return;
        }

        var snapshot = _snapshot;

        if (_failureKind == BookingFailureKind.KeyConflict)
        {
            // Конфликт ключа не лечится повтором: нужен новый ключ, иначе сервер снова
            // ответит тем же конфликтом.
            _idempotencyKey = NewKey();
            _failureKind = BookingFailureKind.None;
        }

        var key = _idempotencyKey ??= NewKey();

        IsBooking = true;
        BookingErrorText = null;
        _failureKind = BookingFailureKind.None;
        RaiseBookingChanged();

        try
        {
            await _bookingsApi.CreateBookingAsync(
                new CreateBookingRequest(
                    _barberProfileId,
                    snapshot.BarberServiceId,
                    snapshot.SalonId,
                    snapshot.StartAt,
                    key,
                    NormalizedNote()),
                cancellationToken);

            await ShowBookedAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран закрыли — ответ уже никому не нужен.
        }
        catch (OperationCanceledException)
        {
            // Таймаут транспорта приходит отменой: для человека это отсутствие связи.
            ApplyFailure(NetworkValue, BookingFailureKind.Retry);
        }
        catch (BarberSearchApiException exception)
        {
            await ApplyBookingFailureAsync(exception, cancellationToken);
        }
        catch (HttpRequestException)
        {
            ApplyFailure(NetworkValue, BookingFailureKind.Retry);
        }
        catch (InvalidOperationException)
        {
            // Пустой ответ при 201: контракт нарушен, повторять вслепую нечего.
            ApplyFailure(BookingFailedValue, BookingFailureKind.Fatal);
        }
        finally
        {
            IsBooking = false;
            RaiseBookingChanged();
        }
    }

    /// <summary>
    /// Закрывает панель записи и обновляет свободное время.
    /// </summary>
    /// <remarks>
    /// Тот же путь у «Выбрать другое время» и «Обновить свободное время»: после ошибки,
    /// которая лечится только новым временем, снимок и ключ уже сброшены.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task ChangeTimeAsync(CancellationToken cancellationToken)
    {
        ResetBookingState();

        await LoadSlotsAsync(cancellationToken);
    }

    /// <summary>
    /// Начинает новую запись после подтверждения.
    /// </summary>
    /// <remarks>
    /// Сетка уже перезапрошена после успеха, поэтому здесь достаточно закрыть панель:
    /// занятого слота в ней быть не может.
    /// </remarks>
    [RelayCommand]
    private void BookAgain() => ResetBookingState();

    /// <summary>
    /// Выбирает слот, если услуга уже выбрана.
    /// </summary>
    private bool CanSelectSlot(BarberSlotOption? slot) => CanSelectSlots;

    partial void OnLoadErrorTextChanged(string? value) => OnPropertyChanged(nameof(HasLoadError));

    partial void OnIsNotFoundChanged(bool value) => OnPropertyChanged(nameof(IsContentVisible));

    partial void OnSlotsErrorTextChanged(string? value) => OnPropertyChanged(nameof(HasSlotsError));

    partial void OnEmptySlotsTextChanged(string? value) => OnPropertyChanged(nameof(HasEmptySlots));

    /// <summary>
    /// Подсказка после смены услуги появилась или исчезла: пересчитываются её тексты.
    /// </summary>
    /// <param name="value">Подсказка либо <c>null</c>.</param>
    partial void OnServiceChangeNoticeChanged(BarberSlotChangeNotice? value)
    {
        OnPropertyChanged(nameof(HasServiceChangeNotice));
        OnPropertyChanged(nameof(ServiceChangeNoticeText));
        OnPropertyChanged(nameof(ServiceChangeActionText));
    }

    partial void OnSelectedDateChanged(DateTime value) => OnPropertyChanged(nameof(SelectedDateText));

    partial void OnCustomerNoteChanged(string value)
    {
        OnPropertyChanged(nameof(NoteHintText));
        OnPropertyChanged(nameof(IsNoteTooLong));
        OnPropertyChanged(nameof(NoteErrorText));
        OnPropertyChanged(nameof(IsSubmitEnabled));
    }

    partial void OnIsSlotsLoadingChanged(bool value) => NotifySlotsState();

    partial void OnIsBookingChanged(bool value) => RaiseBookingChanged();

    partial void OnIsBookedChanged(bool value) => RaiseBookingChanged();

    partial void OnIsAuthenticatedChanged(bool value) => RaiseBookingChanged();

    partial void OnBookingErrorTextChanged(string? value) => RaiseBookingChanged();

    /// <summary>
    /// Грузит карточку и сразу за ней сетку слотов.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Идентификатор запоминается до запроса: повторное появление экрана после ошибки не
    /// должно само повторять сетевой запрос — для этого есть «Повторить» и цикл автоповтора.
    /// </para>
    /// <para>
    /// Сбои сведены классификатором: отмена — тихий выход, «нет связи» — свой текст,
    /// <c>404</c> — «не найден», <c>429</c> — просьба подождать. Таймаут транспорта больше не
    /// проглатывается как отмена: человек видит «нет связи», и цикл повторяет чтение.
    /// </para>
    /// </remarks>
    /// <param name="barberProfileId">Профиль, который открыли.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <param name="silent">
    /// Попытка цикла автоповтора: причина ошибки и индикатор загрузки не меняются на старте,
    /// иначе на каждой паузе экран показывал бы пустоту вместо уже известного состояния.
    /// </param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadProfileAsync(
        Guid barberProfileId,
        CancellationToken cancellationToken,
        bool silent = false)
    {
        _barberProfileId = barberProfileId;
        _loadedProfileId = barberProfileId;
        _profile = null;
        _profileSavedAt = null;
        SyncOfflineNotice();

        if (!silent)
        {
            IsLoading = true;
            IsNotFound = false;
            LoadErrorText = null;
        }

        RaiseProfileChanged();

        var kind = ApiFailureKind.None;
        var slotsKind = ApiFailureKind.None;
        var reviewsKind = ApiFailureKind.None;

        try
        {
            var profile = await ReadProfileAsync(barberProfileId, cancellationToken);

            _profile = profile;
            ApplyProfile(profile);
            RaiseProfileChanged();

            // Карточка уже на экране: пометка о сохранённом профиле появляется сразу, не
            // дожидаясь медленного отказа сетки слотов. Секции дополнят её своими датами.
            SyncOfflineNotice();

            // Тихий повтор не стирал причину на старте, поэтому успех снимает её здесь.
            LoadErrorText = null;
            _lastFailureKind = ApiFailureKind.None;

            // Карточка уже видна: индикатор относится к профилю, а не к сетке слотов.
            IsLoading = false;

            // Избранное читается параллельно слотам и отзывам: ошибка этой секции не влияет
            // ни на карточку, ни на запись, а ответ нужен только для вида кнопки в шапке.
            var favoriteTask = Favorite.InitializeAsync(profile.Id, cancellationToken);

            // Отзывы идут параллельно слотам и не задерживают показ карточки: ошибка секции
            // не должна ломать ни профиль, ни запись.
            var reviewsTask = Reviews.InitializeAsync(
                profile.Id,
                _primaryTimeZoneId,
                profile.ReviewsCount,
                RatingText,
                cancellationToken);

            slotsKind = await LoadSlotsAsync(cancellationToken, silent);
            reviewsKind = await reviewsTask;

            await favoriteTask;

            // Профиль, отзывы и избранное уже разложены: пометка собирается из всех частей
            // сразу, поэтому сбой слотов не может скрыть сохранённый профиль и наоборот.
            SyncOfflineNotice();
        }
        catch (Exception exception)
        {
            SyncOfflineNotice();

            kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind != ApiFailureKind.None)
            {
                if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.NotFound })
                {
                    // «Не найден» — доменное состояние экрана, а не текст ошибки.
                    IsNotFound = true;
                    kind = ApiFailureKind.Terminal;
                }
                else
                {
                    LoadErrorText = kind == ApiFailureKind.Transport
                        ? NetworkValue
                        : exception is BarberSearchApiException apiException
                            ? DescribeReadFailure(apiException, ProfileLoadFailedValue)
                            : ProfileLoadFailedValue;
                }

                // Вид сбоя запоминается и для окончательного отказа: иначе после прежней
                // сетевой ошибки «Повторить» снова запустил бы цикл на 400/403/409.
                _lastFailureKind = kind;
            }
        }
        finally
        {
            IsLoading = false;
        }

        // Сбой отзывов — такая же часть этой попытки: успех профиля и сетки не имеет права его
        // погасить, иначе цикл отзывов не узнал бы, что повторять ещё есть что. Сетка могла
        // упасть уже после успешного профиля, и тогда повторять нужно именно её.
        var failureKind = Heaviest(Heaviest(kind, slotsKind), reviewsKind);

        if (failureKind.IsRetryable())
        {
            TryStartAutoRetry();
        }

        return failureKind;
    }

    /// <summary>
    /// Читает публичную карточку через локальный кэш.
    /// </summary>
    /// <remarks>
    /// Профиль — публичные данные: при сетевом сбое показывается последняя сохранённая копия,
    /// а недельный срок её жизни проверяет ридер. Терминальные ответы сервера и отмена кэшем
    /// не подменяются и приходят сюда как есть. Без ридера чтение идёт в API напрямую.
    /// </remarks>
    /// <param name="barberProfileId">Профиль, который открыли.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Карточка мастера; происхождение запоминается для пометки о кэше.</returns>
    private async Task<BarberProfileResponse> ReadProfileAsync(
        Guid barberProfileId,
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            _profileSavedAt = null;

            return await _api.GetBarberProfileAsync(barberProfileId, cancellationToken);
        }

        var result = await _offline.ReadAsync(
            CacheKeys.Public(CacheKeys.BarberProfile(barberProfileId)),
            token => _api.GetBarberProfileAsync(barberProfileId, token),
            CacheDurations.PublicCard,
            cancellationToken);

        _profileSavedAt = result.FromCache ? result.SavedAt : null;

        return result.Value;
    }

    /// <summary>
    /// Раскладывает загруженный профиль по коллекциям и выбирает начальное состояние.
    /// </summary>
    /// <remarks>
    /// Без переноса начало, как в вебе: основной салон, «Любая услуга» и сегодняшняя дата в
    /// поясе салона. Перенос из поиска подставляет день, услугу и время, но салон остаётся
    /// основным: карточка не выбирает место за клиента. Выключенные услуги в прайс не попадают:
    /// сервер отдаёт их вместе с активными, но записаться на них нельзя.
    /// </remarks>
    private void ApplyProfile(BarberProfileResponse profile)
    {
        Services.Clear();
        ServiceGroups.Clear();
        ServiceOptions.Clear();
        ServiceFilterGroups.Clear();
        Salons.Clear();
        Photos.Clear();
        LanguageChips.Clear();
        AboutLists.Clear();

        // Новый профиль приходит с новыми экземплярами пунктов: старое выделение снимается,
        // иначе панель описания показывала бы специализацию, которой на экране уже нет.
        _selectedSpecialization = null;
        Specializations.Clear();
        PaymentChips.Clear();

        _latePolicy = profile.LatePolicy?.Trim() ?? string.Empty;

        // Пояс отзывов — пояс основного салона: отзыв относится к мастеру, а не к текущему
        // выбору в «Свободном времени».
        var primarySalon = profile.Salons.FirstOrDefault(salon => salon.IsPrimary)
            ?? (profile.Salons.Count > 0 ? profile.Salons[0] : null);

        _primaryTimeZoneId = primarySalon?.TimeZoneId ?? string.Empty;

        // Прайс идёт каталожным порядком, а «Свободное время» сохраняет порядок ответа API:
        // объект услуги у обоих списков общий, поэтому порядок задаётся порядком добавления.
        var options = new List<(BarberProfileServiceResponse Service, BarberServiceOption Option)>();

        foreach (var service in profile.Services.Where(service => service.IsActive))
        {
            var option = BarberServiceOption.From(service);

            options.Add((service, option));
            ServiceOptions.Add(option);
        }

        options.Sort((left, right) => BarberServicesOrder.Compare(left.Service, right.Service));

        foreach (var (_, option) in options)
        {
            Services.Add(option);
        }

        // Группы собираются из уже отсортированного прайса: заголовок специализации заменяет
        // её бейдж на каждой строке, порядок групп повторяет порядок строк.
        foreach (var group in BarberServiceGroups.Build(Services, OtherServicesGroupTitle))
        {
            ServiceGroups.Add(group);
        }

        ServiceOptions.Insert(0, BarberServiceOption.AnyService());

        // Группы фильтра собираются из того же списка: «Любая услуга» отсекается внутри
        // helper'а, поэтому она остаётся над списком, а не отдельной группой.
        foreach (var group in BarberServiceFilterGroups.Build(ServiceOptions, OtherServicesGroupTitle))
        {
            ServiceFilterGroups.Add(group);
        }

        foreach (var salon in profile.Salons)
        {
            Salons.Add(BarberSalonOption.From(salon));
        }

        // Номер кадра — порядок сервера: карточка не пересортировывает портфолио.
        for (var index = 0; index < profile.Photos.Count; index++)
        {
            Photos.Add(BarberPhotoOption.From(
                profile.Photos[index],
                _apiOptions.BaseAddress,
                profile.DisplayName,
                index + 1));
        }

        foreach (var language in profile.Languages)
        {
            LanguageChips.Add(BarberText.LanguageText(language));
        }

        AddInfoList(Loc.T("Дополнительные услуги"), profile.AdditionalServices);
        AddInfoList(Loc.T("Сертификаты и обучение"), profile.CertificatesAndTraining);
        AddInfoList(Loc.T("Достижения"), profile.Achievements);
        AddInfoList(Loc.T("Особенности"), profile.Goodies);
        AddInfoList(Loc.T("Формат общения"), profile.CommunicationFormat);

        foreach (var specialization in profile.Specializations)
        {
            Specializations.Add(BarberSpecializationOption.From(specialization));
        }

        foreach (var paymentMethod in profile.PaymentMethods)
        {
            PaymentChips.Add(BarberText.PaymentText(paymentMethod));
        }

        SelectedSalon = Salons.FirstOrDefault(salon => salon.IsPrimary) ?? Salons.FirstOrDefault();
        UpdateDateBounds();

        var prefill = _pendingPrefill;

        _pendingPrefill = null;
        _prefillCompleted = true;

        if (prefill is { IsEmpty: false } carried)
        {
            // Услуга — только из активного прайса: чужой или выключенный id означает
            // «Любая услуга», иначе запись ушла бы на услугу, которой мастер не оказывает.
            SelectedService = FindPrefilledService(carried) ?? ServiceOptions[0];
            SelectedDate = carried.ResolveDate(_minDate, SlotHorizonDays).ToDateTime(TimeOnly.MinValue);
            _prefillSlotTime = carried.Time;
        }
        else
        {
            SelectedService = ServiceOptions[0];
            SelectedDate = MinimumDate;
            _prefillSlotTime = null;
        }

        RaiseProfileChanged();
    }

    /// <summary>
    /// Находит услугу из переноса в активном прайсе мастера.
    /// </summary>
    /// <remarks>
    /// <see cref="ServiceOptions"/> уже содержит только активные услуги (плюс синтетическую
    /// «Любую услугу» с <c>null</c> в <see cref="BarberServiceOption.HairServiceId"/>), поэтому
    /// выключенная или чужая услуга здесь не найдётся и карточка останется на «Любой услуге».
    /// </remarks>
    private BarberServiceOption? FindPrefilledService(BookingPrefill prefill) =>
        prefill.ServiceId is { } serviceId
            ? ServiceOptions.FirstOrDefault(option => option.HairServiceId == serviceId)
            : null;

    /// <summary>
    /// Добавляет список «О мастере», если в нём есть хоть одна непустая строка.
    /// </summary>
    private void AddInfoList(string title, IReadOnlyList<string> items)
    {
        var list = BarberInfoList.Create(title, items);

        if (list is not null)
        {
            AboutLists.Add(list);
        }
    }

    /// <summary>
    /// Пересчитывает границы календаря в поясе выбранного салона.
    /// </summary>
    private void UpdateDateBounds()
    {
        var timeZone = SalonClock.TryResolve(SelectedSalon?.TimeZoneId);
        var today = SalonClock.Today(timeZone, _timeProvider.GetUtcNow());

        _minDate = today;
        _maxDate = today.AddDays(SlotHorizonDays);
        MinimumDate = _minDate.ToDateTime(TimeOnly.MinValue);
        MaximumDate = _maxDate.ToDateTime(TimeOnly.MinValue);
    }

    /// <summary>
    /// Грузит сетку слотов для текущего выбора.
    /// </summary>
    /// <remarks>
    /// <para>
    /// В полёте всегда один запрос: новый отменяет предыдущий, а устаревший ответ
    /// отбрасывается по номеру поколения. Старый список не очищается до ответа, чтобы
    /// сетка не мигала; на время запроса выбор слотов выключен.
    /// </para>
    /// <para>
    /// Сбои сведены классификатором: отмена и устаревший ответ — тихий выход, «нет связи» —
    /// свой текст, <c>429</c> — просьба подождать, пустое тело — «не удалось загрузить».
    /// Таймаут транспорта больше не проглатывается как отмена, и цикл повторяет сетку.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <param name="silent">
    /// Попытка цикла автоповтора: причина ошибки и индикатор загрузки не меняются на старте,
    /// иначе на каждой паузе карточка ошибки с «Повторить» мигала бы пустотой.
    /// </param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadSlotsAsync(
        CancellationToken cancellationToken,
        bool silent = false)
    {
        if (_profile is null || SelectedSalon is null)
        {
            _hasSlotsResponse = false;
            _slotsBarberServiceId = null;
            Slots.Clear();
            EmptySlotsText = null;
            NotifySlotsState();

            return ApiFailureKind.None;
        }

        // Время из поиска живёт ровно до первой попытки: снимаем его до запроса, поэтому
        // повтор после сбоя, смена выбора и возврат на экран слот сами уже не выберут.
        var prefillTime = _prefillSlotTime;

        _prefillSlotTime = null;

        var generation = ++_slotsGeneration;

        _slotsCts?.Cancel();

        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _slotsCts = cts;

        if (!silent)
        {
            IsSlotsLoading = true;
            SlotsErrorText = null;
            EmptySlotsText = null;
        }

        _hasSlotsResponse = false;
        _slotsBarberServiceId = null;
        NotifySlotsState();

        var kind = ApiFailureKind.None;

        try
        {
            var response = await _api.GetSlotsAsync(
                _barberProfileId,
                SelectedDateOnly,
                SelectedService?.HairServiceId,
                SelectedSalon.SalonId,
                cts.Token);

            if (generation != _slotsGeneration)
            {
                return ApiFailureKind.None;
            }

            ApplySlots(response, prefillTime);
            SlotsErrorText = null;
            _lastFailureKind = ApiFailureKind.None;
        }
        catch (Exception exception)
        {
            if (generation != _slotsGeneration)
            {
                // Выбор сменился: ответ устарел, и его сбой никого не касается.
                return ApiFailureKind.None;
            }

            kind = ApiFailureClassifier.Classify(exception, cts.Token);

            if (kind != ApiFailureKind.None)
            {
                Slots.Clear();
                SlotsErrorText = kind == ApiFailureKind.Transport
                    ? NetworkValue
                    : exception is BarberSearchApiException apiException
                        ? DescribeReadFailure(apiException, SlotsLoadFailedValue)
                        : SlotsLoadFailedValue;
                _lastFailureKind = kind;
            }
        }
        finally
        {
            if (ReferenceEquals(_slotsCts, cts))
            {
                _slotsCts = null;
                IsSlotsLoading = false;
            }

            cts.Dispose();
        }

        if (kind.IsRetryable())
        {
            TryStartAutoRetry();
        }

        return kind;
    }

    /// <summary>
    /// Одна попытка цикла: повторяет то чтение, которое ещё не удалось.
    /// </summary>
    /// <remarks>
    /// Карточка не загрузилась — читаем профиль; профиль уже на экране — значит, не хватает
    /// сетки. Выбранные дата, салон и услуга не сбрасываются: страница не меняла выбор, и
    /// повторять запрос нужно с тем же. Уже исправленный сбой (его закрыла кнопка или смена
    /// выбора) не повторяется: иначе цикл сходил бы в сеть без причины.
    /// </remarks>
    private Task<ApiFailureKind> RetryFailedReadAsync(CancellationToken cancellationToken)
    {
        if (_profile is null)
        {
            return LoadErrorText is null
                ? Task.FromResult(ApiFailureKind.None)
                : LoadProfileAsync(_barberProfileId, cancellationToken, silent: true);
        }

        return SlotsErrorText is null
            ? Task.FromResult(ApiFailureKind.None)
            : LoadSlotsAsync(cancellationToken, silent: true);
    }

    /// <summary>
    /// Запускает цикл, если страница видна, сбой повторяемый и ничего не грузится.
    /// </summary>
    /// <remarks>
    /// Ошибка профиля и ошибка сетки — два разных чтения, но цикл один: одновременно не
    /// удалось загрузиться только чему-то одному, и <see cref="RetryFailedReadAsync"/>
    /// выбирает недостающее. Отдельный метод нужен потому, что «видна» — сигнал страницы, а не
    /// следствие нажатия: повтор запускается и из завершения загрузки, но только пока страница
    /// видна.
    /// </remarks>
    private void TryStartAutoRetry()
    {
        if (!_isPageVisible || IsLoading || IsSlotsLoading || _barberProfileId == Guid.Empty)
        {
            return;
        }

        var hasFailure = _profile is null ? LoadErrorText is not null : SlotsErrorText is not null;

        if (!hasFailure || !_lastFailureKind.IsRetryable())
        {
            return;
        }

        _autoRetry.Start(RetryFailedReadAsync);
    }

    /// <summary>
    /// Останавливает цикл, не трогая признак «страница видна».
    /// </summary>
    /// <remarks>
    /// Нужен кнопкам «Повторить»: они останавливают фон, но страница остаётся видимой, и после
    /// ответа цикл имеет право запуститься снова. Публичный <see cref="StopAutoRetry"/>
    /// дополнительно помечает страницу скрытой — для кнопок это неверно.
    /// </remarks>
    private void StopAutoRetryLoop() => _autoRetry.Stop();

    /// <summary>
    /// Самый тяжёлый вид сбоя из сделанных в одной попытке.
    /// </summary>
    /// <remarks>
    /// Успех одной части не должен гасить сбой другой: пока на экране есть повторяемая ошибка,
    /// цикл обязан продолжать. Поэтому повторяемый сбой тяжелее окончательного (тот лишь
    /// останавливает свой цикл), а «нет ответа» тяжелее ответа сервера — именно оно чаще всего
    /// лечится следующей попыткой. Отсутствие сбоя не перевешивает ничего.
    /// </remarks>
    private static ApiFailureKind Heaviest(ApiFailureKind left, ApiFailureKind right) =>
        Rank(left) >= Rank(right) ? left : right;

    /// <summary>
    /// Вес вида сбоя для выбора самого тяжёлого: отмена — ничто, окончательный отказ — меньше
    /// повторяемого ответа сервера, а отсутствие ответа — самое тяжёлое.
    /// </summary>
    private static int Rank(ApiFailureKind kind) => kind switch
    {
        ApiFailureKind.Transport => 3,
        ApiFailureKind.RetryableServer => 2,
        ApiFailureKind.Terminal => 1,
        _ => 0,
    };

    /// <summary>
    /// Переключает строку «Пробуем снова…» вслед за состоянием цикла.
    /// </summary>
    private void OnAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _autoRetry.IsRunning;

    /// <summary>
    /// Секция сменила происхождение показанных данных: пометка карточки пересобирается.
    /// </summary>
    private void OnOfflineStateChanged(object? sender, EventArgs e) => SyncOfflineNotice();

    /// <summary>
    /// Пересчитывает пометку по показанным частям карточки.
    /// </summary>
    /// <remarks>
    /// Дата пометки — самый ранний момент сохранения среди показанных сохранённых данных:
    /// профиль, видимая страница отзывов и состояние избранного. Пока профиля нет, показывать
    /// нечего, и пометка гаснет. Свежие данные в расчёт не входят.
    /// </remarks>
    private void SyncOfflineNotice()
    {
        var savedAt = _profile is null
            ? null
            : Earliest(Earliest(_profileSavedAt, Reviews.OfflineSavedAt), Favorite.OfflineSavedAt);

        if (savedAt == _offlineSavedAt)
        {
            return;
        }

        _offlineSavedAt = savedAt;

        OnPropertyChanged(nameof(OfflineNotice));
        OnPropertyChanged(nameof(HasOfflineNotice));
    }

    /// <summary>
    /// Более ранний из двух моментов сохранения; отсутствие одного из них — не дата.
    /// </summary>
    private static DateTimeOffset? Earliest(DateTimeOffset? left, DateTimeOffset? right)
    {
        if (left is null)
        {
            return right;
        }

        if (right is null)
        {
            return left;
        }

        return left.Value <= right.Value ? left : right;
    }

    /// <summary>
    /// Показывает ответ сетки: чипы, пустое состояние и признак выбора.
    /// </summary>
    /// <param name="response">Ответ сетки слотов.</param>
    /// <param name="prefillTime">
    /// Время из поиска для автовыбора; <c>null</c> — сетка ничего не выбирает сама.
    /// </param>
    private void ApplySlots(BarberSlotsResponse response, TimeOnly? prefillTime)
    {
        _slotsDate = response.Date;
        _slotsTimeZoneId = response.TimeZoneId;
        _slotsSalonId = response.SalonId;
        _slotsBarberServiceId = response.BarberServiceId;

        var timeZone = SalonClock.TryResolve(response.TimeZoneId);

        Slots.Clear();

        foreach (var slot in response.Slots)
        {
            Slots.Add(new BarberSlotOption(
                slot.StartAt,
                slot.EndAt,
                SalonClock.FormatTimeRange(slot.StartAt, slot.EndAt, timeZone))
            {
                SelectCommand = SelectSlotCommand,
            });
        }

        _hasSlotsResponse = true;
        EmptySlotsText = !response.IsWorkingDay
            ? NotWorkingDayValue
            : response.Slots.Count == 0
                ? NoFreeTimeValue
                : null;

        RestorePendingStart(timeZone, response);
        RefreshServiceChangeNotice(timeZone, response);
        ApplyPrefilledSlot(prefillTime, timeZone);

        NotifySlotsState();
    }

    /// <summary>
    /// Выбирает слот по времени из поиска — ровно тем же путём, что и тап по чипу.
    /// </summary>
    /// <remarks>
    /// Точное время, иначе первый слот позже, иначе первый слот дня. В режиме «Любая услуга»
    /// сервер не отдаёт <c>barberServiceId</c>, пары для брони нет, и выбор не делается — как
    /// и при ручном тапе. Пустая сетка оставляет обычное пустое состояние.
    /// </remarks>
    /// <param name="prefillTime">Время из поиска; <c>null</c> — автовыбора нет.</param>
    /// <param name="timeZone">Пояс салона из ответа.</param>
    private void ApplyPrefilledSlot(TimeOnly? prefillTime, TimeZoneInfo? timeZone)
    {
        if (prefillTime is not { } time || SelectedService is null || _slotsBarberServiceId is null)
        {
            return;
        }

        if (BookingSlotChoice.Find(Slots, time, timeZone) is { } slot)
        {
            ApplySlotSelection(slot);
        }
    }

    /// <summary>
    /// Восстанавливает явно выбранный до смены услуги старт или показывает подсказку.
    /// </summary>
    /// <remarks>
    /// Pending очищается в обоих случаях: он живёт ровно один ответ сетки. Сравнение — по
    /// абсолютным инстантам, а не по строкам. При восстановлении снимок брони собирается
    /// заново в <see cref="ApplySlotSelection"/> — со старой услугой он бы не обновился.
    /// Подсказка не появляется, если новая сетка пуста: выбирать в ней нечего.
    /// </remarks>
    /// <param name="zone">Пояс салона из ответа.</param>
    /// <param name="response">Ответ сетки слотов.</param>
    private void RestorePendingStart(TimeZoneInfo? zone, BarberSlotsResponse response)
    {
        var pendingStart = _pendingStartAt;

        _pendingStartAt = null;

        if (pendingStart is not { } target
            || response.BarberServiceId is null
            || SelectedService is null
            || _slotsBarberServiceId is null)
        {
            return;
        }

        foreach (var option in Slots)
        {
            if (option.StartAt == target)
            {
                ApplySlotSelection(option);

                return;
            }
        }

        if (BarberSlotNearest.Find(Slots, target) is not { } nearest)
        {
            return;
        }

        ServiceChangeNotice = new BarberSlotChangeNotice(
            target,
            SalonClock.FormatTime(target, zone),
            SelectedService.Name,
            response.DurationMinutes,
            nearest,
            SalonClock.FormatTime(nearest.StartAt, zone));
    }

    /// <summary>
    /// Пересчитывает ближайший слот подсказки после нового ответа сетки.
    /// </summary>
    /// <remarks>
    /// Повторное чтение строит новые <see cref="BarberSlotOption"/>: ближайший слот прежнего
    /// ответа к текущей сетке уже не относится, и кнопка выбрала бы время, которого на экране
    /// нет. Цель хранится инстантом, поэтому подсказка пересобирается без запроса.
    /// </remarks>
    /// <param name="zone">Пояс салона из ответа.</param>
    /// <param name="response">Ответ сетки слотов.</param>
    private void RefreshServiceChangeNotice(TimeZoneInfo? zone, BarberSlotsResponse response)
    {
        if (ServiceChangeNotice is not { } notice)
        {
            return;
        }

        if (BarberSlotNearest.Find(Slots, notice.TargetStartAt) is not { } nearest)
        {
            ServiceChangeNotice = null;

            return;
        }

        var nearestTimeText = SalonClock.FormatTime(nearest.StartAt, zone);

        // Подсказку только что собрал RestorePendingStart: второй set дал бы скринридеру
        // двойное объявление одного и того же события.
        if (ReferenceEquals(notice.Nearest, nearest)
            && notice.DurationMinutes == response.DurationMinutes
            && string.Equals(notice.NearestTimeText, nearestTimeText, StringComparison.Ordinal))
        {
            return;
        }

        ServiceChangeNotice = notice with
        {
            DurationMinutes = response.DurationMinutes,
            Nearest = nearest,
            NearestTimeText = nearestTimeText,
        };
    }

    /// <summary>
    /// Сообщает об изменении состояния сетки.
    /// </summary>
    private void NotifySlotsState()
    {
        OnPropertyChanged(nameof(CanSelectSlots));
        OnPropertyChanged(nameof(ShowSlotsHint));
        SelectSlotCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Показывает подтверждение и перезапрашивает сетку: занятого слота в ней быть не должно.
    /// </summary>
    private async Task ShowBookedAsync(CancellationToken cancellationToken)
    {
        DropSnapshot();
        _failureKind = BookingFailureKind.None;
        _sessionExpired = false;
        BookingErrorText = null;
        CustomerNote = string.Empty;
        IsBooked = true;
        RaiseBookingChanged();

        await LoadSlotsAsync(cancellationToken);
    }

    /// <summary>
    /// Переводит отказ сервера при создании брони в текст и следующий шаг.
    /// </summary>
    /// <remarks>
    /// Порядок, как в вебе: <c>401</c> → коды <c>409</c> → коды <c>400</c> → <c>404</c> →
    /// <c>429</c> и остальное. Ветки, которые лечатся только новым временем, сразу
    /// перезапрашивают сетку и сбрасывают снимок.
    /// </remarks>
    private async Task ApplyBookingFailureAsync(
        BarberSearchApiException exception,
        CancellationToken cancellationToken)
    {
        if (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Обработчик уже очистил пару; второй просьбы войти быть не должно.
            _sessionExpired = true;
            IsAuthenticated = _session.IsAuthenticated;
            _failureKind = BookingFailureKind.None;
            RaiseBookingChanged();

            return;
        }

        if (exception.StatusCode == HttpStatusCode.Conflict)
        {
            if (HasCode(exception, ApiErrorCodes.Booking.AddOverlap))
            {
                await DropSnapshotAndReloadAsync(OverlapValue, BookingFailureKind.StaleTime, cancellationToken);

                return;
            }

            if (HasCode(exception, ApiErrorCodes.Booking.AddLockTimeout))
            {
                ApplyFailure(LockTimeoutValue, BookingFailureKind.Retry);

                return;
            }

            if (HasCode(exception, IdempotencyKeyConflictCode))
            {
                ApplyFailure(BookingFailedValue, BookingFailureKind.KeyConflict);

                return;
            }

            ApplyFailure(BookingFailedValue, BookingFailureKind.Retry);

            return;
        }

        if (exception.StatusCode == HttpStatusCode.BadRequest)
        {
            if (HasCode(exception, StartAtInPastCode))
            {
                await DropSnapshotAndReloadAsync(StartAtInPastValue, BookingFailureKind.StaleTime, cancellationToken);

                return;
            }

            if (HasCode(exception, StartAtTooFarCode))
            {
                await DropSnapshotAndReloadAsync(StartAtTooFarValue, BookingFailureKind.StaleTime, cancellationToken);

                return;
            }

            ApplyFailure(BookingFailedValue, BookingFailureKind.Fatal);

            return;
        }

        if (exception.StatusCode == HttpStatusCode.NotFound)
        {
            await DropSnapshotAndReloadAsync(ServiceGoneValue, BookingFailureKind.Unavailable, cancellationToken);

            return;
        }

        ApplyFailure(
            exception.StatusCode == HttpStatusCode.TooManyRequests ? RateLimitValue : BookingFailedValue,
            BookingFailureKind.Retry);
    }

    /// <summary>
    /// Запоминает ошибку, которая лечится повтором с тем же ключом.
    /// </summary>
    private void ApplyFailure(string message, BookingFailureKind kind)
    {
        BookingErrorText = message;
        _failureKind = kind;

        RaiseBookingChanged();
    }

    /// <summary>
    /// Сбрасывает снимок и перезапрашивает сетку: старое время больше не предлагается.
    /// </summary>
    private async Task DropSnapshotAndReloadAsync(
        string message,
        BookingFailureKind kind,
        CancellationToken cancellationToken)
    {
        BookingErrorText = message;
        _failureKind = kind;
        DropSnapshot();

        RaiseBookingChanged();

        await LoadSlotsAsync(cancellationToken);
    }

    /// <summary>
    /// Забывает выбранный слот, снимок и ключ идемпотентности.
    /// </summary>
    private void DropSnapshot()
    {
        if (_selectedSlot is not null)
        {
            _selectedSlot.IsSelected = false;
            _selectedSlot = null;
        }

        _snapshot = null;
        _idempotencyKey = null;
    }

    /// <summary>
    /// Приводит панель записи в исходное состояние.
    /// </summary>
    private void ResetBookingState()
    {
        DropSnapshot();
        _failureKind = BookingFailureKind.None;
        _sessionExpired = false;
        BookingErrorText = null;
        IsBooked = false;

        RaiseBookingChanged();
    }

    /// <summary>
    /// Комментарий для сервера: обрезан по краям, пустой — <c>null</c>.
    /// </summary>
    /// <remarks>
    /// Длина здесь не режется: превышение предела ловит <see cref="IsNoteTooLong"/> до
    /// отправки, поэтому значение либо уходит целиком, либо не уходит вовсе.
    /// </remarks>
    private string? NormalizedNote()
    {
        var note = CustomerNote.Trim();

        return note.Length == 0 ? null : note;
    }

    /// <summary>
    /// Новый ключ идемпотентности: в логи и на экран он не попадает.
    /// </summary>
    private static string NewKey() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// Есть ли в ответе заданный публичный код ошибки.
    /// </summary>
    private static bool HasCode(BarberSearchApiException exception, string code) =>
        exception.ErrorCodes.Contains(code, StringComparer.Ordinal);

    /// <summary>
    /// Текст ошибки чтения: <c>429</c> — про лимит, остальное — заголовок раздела.
    /// </summary>
    private static string DescribeReadFailure(BarberSearchApiException exception, string fallback) =>
        exception.StatusCode == HttpStatusCode.TooManyRequests ? RateLimitValue : fallback;

    /// <summary>
    /// Сообщает об изменении шапки и прайса.
    /// </summary>
    private void RaiseProfileChanged()
    {
        OnPropertyChanged(nameof(HasProfile));
        OnPropertyChanged(nameof(IsContentVisible));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(GradeText));
        OnPropertyChanged(nameof(RatingText));
        OnPropertyChanged(nameof(PlaceText));
        OnPropertyChanged(nameof(HasServices));
        OnPropertyChanged(nameof(HasNoServices));
        OnPropertyChanged(nameof(HasSalons));
        OnPropertyChanged(nameof(HasNoSalons));
        OnPropertyChanged(nameof(HasSingleSalon));
        OnPropertyChanged(nameof(HasMultipleSalons));
        OnPropertyChanged(nameof(AvatarImageUrl));
        OnPropertyChanged(nameof(HasAvatar));
        OnPropertyChanged(nameof(ShowInitials));
        OnPropertyChanged(nameof(Initials));
        OnPropertyChanged(nameof(IsVerified));
        OnPropertyChanged(nameof(ExperienceText));
        OnPropertyChanged(nameof(HasPhotos));
        OnPropertyChanged(nameof(HasLanguages));
        OnPropertyChanged(nameof(HasAbout));
        OnPropertyChanged(nameof(Bio));
        OnPropertyChanged(nameof(HasBio));
        OnPropertyChanged(nameof(HasSpecializations));
        OnPropertyChanged(nameof(SelectedSpecializationDescription));
        OnPropertyChanged(nameof(HasSelectedSpecializationDescription));
        OnPropertyChanged(nameof(HasPayments));
        OnPropertyChanged(nameof(LatePolicyText));
        OnPropertyChanged(nameof(HasLatePolicy));
    }

    /// <summary>
    /// Сообщает об изменении панели записи.
    /// </summary>
    /// <remarks>
    /// Панель зависит от снимка, ключа, признака входа и вида ошибки — это обычные поля,
    /// а не наблюдаемые свойства, поэтому уведомления рассылаются одним списком.
    /// </remarks>
    private void RaiseBookingChanged()
    {
        OnPropertyChanged(nameof(IsBookingPanelVisible));
        OnPropertyChanged(nameof(IsSummaryVisible));
        OnPropertyChanged(nameof(SummaryDateText));
        OnPropertyChanged(nameof(SummaryServiceText));
        OnPropertyChanged(nameof(SummaryPriceText));
        OnPropertyChanged(nameof(IsSignInVisible));
        OnPropertyChanged(nameof(SignInText));
        OnPropertyChanged(nameof(IsBookFormVisible));
        OnPropertyChanged(nameof(IsBookingErrorVisible));
        OnPropertyChanged(nameof(IsSubmitVisible));
        OnPropertyChanged(nameof(IsSubmitEnabled));
        OnPropertyChanged(nameof(SubmitButtonText));
        OnPropertyChanged(nameof(IsBookingActionsVisible));
        OnPropertyChanged(nameof(SecondaryButtonText));
        OnPropertyChanged(nameof(IsSuccessVisible));
        OnPropertyChanged(nameof(IsBookAgainVisible));
    }

    /// <summary>
    /// Название салона из снимка: сводка показывает место, а не его идентификатор.
    /// </summary>
    private string VenueName =>
        _snapshot is null
            ? VenueFallbackText
            : Salons.FirstOrDefault(salon => salon.SalonId == _snapshot.SalonId)?.Name
                ?? VenueFallbackText;

    /// <summary>
    /// Вид ошибки отправки: от него зависит набор кнопок панели.
    /// </summary>
    private enum BookingFailureKind
    {
        /// <summary>Ошибки нет: обычная форма записи.</summary>
        None,

        /// <summary>Временная ошибка: повтор с тем же ключом.</summary>
        Retry,

        /// <summary>Конфликт ключа идемпотентности: повтор с новым ключом.</summary>
        KeyConflict,

        /// <summary>Время ушло: сетка перезапрошена, нужен другой слот.</summary>
        StaleTime,

        /// <summary>Услуга или салон исчезли: сетка перезапрошена.</summary>
        Unavailable,

        /// <summary>Повторять ту же попытку бессмысленно.</summary>
        Fatal,
    }
}
