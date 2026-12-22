using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.HairServices.GetHairServices;
using BarberSearch.Contracts.Specializations.GetSpecializations;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Location;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Search;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Экран поиска: фильтры витрины, справочники, список найденных мастеров и состояние загрузки.
/// </summary>
/// <remarks>
/// <para>
/// Набор фильтров повторяет веб (<c>frontend/src/components/home/search-form.tsx</c>): город,
/// дата, время, специализация, услуга справочника, дополнительная услуга и тип заведения.
/// Справочники специализаций и услуг грузятся из API один раз; их ошибка не блокирует город,
/// дату, время и тип заведения — как в вебе, где справочник лишь скрывает свой селект.
/// </para>
/// <para>
/// ViewModel не знает про MAUI: ни про страницы, ни про <c>Dispatcher</c>. Это позволяет
/// проверять его обычным xunit без эмулятора. Состояний ровно три — грузим, показали список,
/// показали ошибку; пустой результат — это список без элементов и подсказка из веба.
/// </para>
/// <para>
/// Поиск уходит только по нажатию «Найти»: правка фильтра ничего не перезапрашивает.
/// Исключение — подсказки города: они читаются по паузе в наборе, но выдачу не трогают
/// (<see cref="CitySuggestions"/>).
/// </para>
/// <para>
/// Пока экран виден, повторяемый сбой выдачи лечится сам: сеть, <c>5xx</c> и таймаут клиента
/// повторяются с нарастающей паузой (<see cref="Api.AutoRetryLoop"/>), а под причиной ошибки
/// видна строка «Пробуем снова…». «Повторить» остаётся и означает «повторить сейчас»:
/// останавливает цикл, читает сразу и запускает его снова, только если сбой снова повторяемый.
/// Окончательный отказ, отмена и уход со страницы повторов не запускают.
/// </para>
/// <para>
/// Тихий повтор повторяет ровно тот запрос, который упал, а не свежий из формы: пока видна
/// ошибка, правка полей остаётся в форме, и в сеть она уйдёт только по «Найти».
/// </para>
/// <para>
/// Справочники фильтров — отдельное чтение со своей ошибкой, поэтому у них свой, второй цикл,
/// поднимаемый тем же сигналом видимости. Сбои не связаны: падение справочников не запускает
/// повтор выдачи, а сбой выдачи не трогает справочники. Повтор несёт снимок того, какие из
/// двух запросов упали: частичный успех сохраняется, и заново запрашивается только упавшая
/// часть. <c>429</c> в справочниках окончателен — лимитер не лечится повтором, и его текст
/// «Слишком много запросов…» остаётся на экране.
/// </para>
/// <para>
/// Своя карточка в выдаче не показывается: вошедший мастер не должен записываться к себе.
/// Признак берётся из <c>GET api/auth/me</c> при каждом поиске
/// (<see cref="ResolveOwnBarberProfileIdAsync"/>): вход, выход и смена роли применяются к
/// следующей выдаче без перезапуска экрана, а в офлайне, когда ридер подключён, ответ на сбой
/// сети берётся из кэша той же сессии и пометку не включает. Без входа и при сбое чтения
/// аккаунта выдача не меняется: фильтр — удобство, а не условие поиска.
/// </para>
/// <para>
/// С подключённым <see cref="IOfflineReader"/> справочники фильтров и выдача читаются через
/// него: онлайн ответ обновляет кэш, а при отсутствии сети или повторяемом сбое экран
/// показывает последние сохранённые данные и пометку <see cref="OfflineNotice"/> с самым
/// ранним моментом их сохранения. Терминальные отказы кэшем не подменяются, а запросов записи
/// на этом экране нет. Без ридера (<c>offline: null</c>) экран работает ровно как раньше.
/// </para>
/// </remarks>
public sealed partial class SearchViewModel : ObservableObject
{
    /// <summary>
    /// Горизонт записи приложения в днях: верхняя граница календаря.
    /// </summary>
    /// <remarks>
    /// Веб не ограничивает дату сверху, а календарь на телефоне останавливается на горизонте:
    /// дальше него у салонов нет слотов, и день, на который записаться некуда, только сбивал бы
    /// с толку. Отклонение записано в <c>AGENT.md</c> §5.
    /// </remarks>
    private const int DateHorizonDays = 30;

    /// <summary>
    /// Сколько живёт снимок последнего поиска.
    /// </summary>
    /// <remarks>
    /// За сутки выдача и выбранная дата почти наверняка устарели, а «чужой» поиск на старте
    /// хуже пустой формы: восстановление — страховка от перезапуска, а не архив запросов.
    /// </remarks>
    private static readonly TimeSpan SavedSearchLifetime = TimeSpan.FromHours(24);

    /// <summary>
    /// Город, который фильтр получает, когда геопозицию определить не удалось.
    /// </summary>
    /// <remarks>
    /// «Москва» — город по умолчанию продукта, а не перевод: сервер сравнивает
    /// <c>Salon.City</c> точно, поэтому название должно совпадать с данными салонов даже
    /// в английском интерфейсе и не проходит через <c>Loc.T</c>.
    /// </remarks>
    public const string DefaultCity = "Москва";

    private static string AnySpecializationText => Loc.T("Любая специализация");
    private static string AnyServiceText => Loc.T("Любая услуга");
    private static string LoadingText => Loc.T("Загрузка…");
    private static string CatalogsLoadFailedText => Loc.T("Не удалось загрузить фильтры.");
    private static string SearchFailedText => Loc.T("Не удалось загрузить мастеров.");
    private static string NetworkText => Loc.T("Нет связи с сервером. Проверьте подключение и повторите попытку.");
    private static string RateLimitText => Loc.T("Слишком много запросов. Подождите минуту и повторите.");
    private static string NoSearchHintText => Loc.T("Введите город и нажмите «Найти»");
    private static string EmptyCityTitleText => Loc.T("В этом городе никого не нашли");
    private static string EmptyCityText => Loc.T("Проверьте написание — город учитывается точно, например «Москва».");
    private static string EmptyDateTitleText => Loc.T("На выбранную дату никого не нашли");
    private static string EmptyDateText => Loc.T("Фильтр оставляет мастеров с рабочим днём в этот день недели. Попробуйте другую дату.");
    private static string EmptyTimeTitleText => Loc.T("На выбранное время никого не нашли");
    private static string EmptyTimeText => Loc.T("В это время мастера заняты или не работают. Попробуйте другое время или дату.");
    private static string EmptyFiltersTitleText => Loc.T("С такими фильтрами никого не нашли");
    private static string EmptyFiltersText => Loc.T("Попробуйте другое время, специализацию, услугу, дополнительную услугу или тип заведения.");
    private static string EmptyNoBarbersTitleText => Loc.T("Мастеров пока нет");
    private static string EmptyNoBarbersText => Loc.T("Пока никто не подтверждён. Загляните позже.");
    private static string LocationDeniedText => Loc.T(
        "Геопозиция недоступна — показываем всех мастеров. Разрешите доступ в настройках телефона.");
    private static string LocationUnavailableText => Loc.T(
        "Не удалось определить геопозицию — показываем всех мастеров.");

    private readonly IBarberSearchApi _api;
    private readonly ILocationService _locationService;
    private readonly ICityLocator _cityLocator;
    private readonly TimeProvider _timeProvider;
    private readonly ISearchStateStore _stateStore;

    /// <summary>
    /// Ридер офлайн-чтения: отдаёт свежий ответ, а при сетевом сбое — сохранённую копию.
    /// </summary>
    /// <remarks>
    /// Необязателен, чтобы прежние вызовы (DI без ридера, существующие тесты) компилировались
    /// без правок: без него экран работает только через сеть и не показывает пометку о
    /// сохранённых данных.
    /// </remarks>
    private readonly IOfflineReader? _offline;

    /// <summary>
    /// Аккаунт текущей сессии: из него берётся профиль мастера, чью карточку не показывать.
    /// </summary>
    /// <remarks>
    /// Необязателен, чтобы позиционные вызовы (DI, тесты, дизайнер) не менялись: без него
    /// поиск работает как раньше и свою карточку не скрывает. DI передаёт его вместе с сессией.
    /// </remarks>
    private readonly IAccountApi? _accountApi;

    /// <summary>
    /// Сессия — источник правды о входе; без неё аккаунт не читается.
    /// </summary>
    /// <remarks>
    /// Хранится рядом с <see cref="_accountApi"/>: читать <c>/me</c> без входа нельзя, а
    /// <see cref="TokenSession.IsAuthenticated"/> до <see cref="TokenSession.EnsureLoadedAsync"/>
    /// на первом запуске ответил бы «нет» при живой сохранённой паре.
    /// </remarks>
    private readonly TokenSession? _session;

    private bool _isInitialized;
    private bool _hasSearched;
    private BarberSearchFilters? _appliedFilters;
    private DateOnly _dateBoundsToday;

    // Геопозиция читается один раз на экран: после отказа система не дёргается на каждый
    // «Найти», иначе Android показывал бы диалог разрешения повторно. «Повторить» в подсказке
    // сбрасывает этот флаг и пробует снова.
    private bool _locationAttempted;
    private GeoPosition? _position;
    private LocationStatus? _locationStatus;

    /// <summary>
    /// Чтение геопозиции в полёте: его делят автоподстановка города и «Найти».
    /// </summary>
    /// <remarks>
    /// Без общего чтения два потребителя, стартовавшие одновременно, спросили бы разрешение
    /// и GPS дважды: Android не любит одновременные запросы разрешения, а человек увидел бы
    /// второй диалог поверх первого.
    /// </remarks>
    private Task<LocationResult>? _locationRead;

    /// <summary>
    /// Автоподстановка города уже запускалась: экран читает геопозицию один раз за жизнь.
    /// </summary>
    private bool _cityFillStarted;

    /// <summary>
    /// Город, который экран подставил сам: его можно заменить новым ответом геокодера,
    /// а введённый человеком — нельзя.
    /// </summary>
    private string? _automaticCity;

    /// <summary>
    /// Программная подстановка города не должна открывать подсказки под полем.
    /// </summary>
    private bool _suppressCitySuggestions;

    private readonly AutoRetryLoop _autoRetry;
    private readonly AutoRetryLoop _catalogsAutoRetry;

    /// <summary>
    /// Последний загруженный справочник услуг: из него пересобираются группы при смене
    /// специализации.
    /// </summary>
    /// <remarks>
    /// Хранится ответ API, а не пункты <see cref="SearchHairServiceGroup"/>: сужение по
    /// специализации — это повторная раскладка одного и того же ответа, а не новый запрос.
    /// </remarks>
    private IReadOnlyList<HairServiceResponse> _hairServices = [];

    /// <summary>
    /// Последний загруженный справочник специализаций: он же задаёт заголовки и порядок групп.
    /// </summary>
    /// <remarks>
    /// Оба справочника грузятся параллельно, и порядок ответов не определён: группы собираются
    /// из того, что уже пришло, и пересобираются после каждого ответа.
    /// </remarks>
    private IReadOnlyList<SpecializationResponse> _specializations = [];

    /// <summary>
    /// Пункт «Любая услуга» / «Загрузка…»: к нему возвращается выбор, когда услуга не выбрана.
    /// </summary>
    /// <remarks>
    /// Живёт вне <see cref="HairServiceGroups"/>: «Любая услуга» — отсутствие выбора, а не
    /// услуга какой-то специализации, и в сгруппированном списке ей не место.
    /// </remarks>
    private SearchCatalogOption _anyHairServiceOption = SearchCatalogOption.Any(AnyServiceText);

    /// <summary>
    /// Пункт «Любая специализация» / «Загрузка…»: отсутствие выбора, а не категория.
    /// </summary>
    /// <remarks>
    /// Как и «Любая услуга», живёт вне <see cref="SpecializationGroups"/>: в вебе это первый
    /// пункт селекта перед <c>optgroup</c>, а не строка какой-то категории.
    /// </remarks>
    private SearchCatalogOption _anySpecializationOption =
        SearchCatalogOption.Any(AnySpecializationText);

    /// <summary>
    /// Фильтры последней неудачной попытки: цикл повторов обязан повторить именно этот запрос.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Пока на экране ошибка, человек может править город, дату, время и услуги. Если бы тихая
    /// попытка собирала фильтры из формы заново, она отправила бы эту правку, хотя по
    /// <c>AGENT.md</c> §5 фильтры уходят в запрос только по «Найти». Поэтому повтор берёт
    /// снимок отправленного запроса целиком: и значения полей, и координаты, которые к нему
    /// приложила геопозиция.
    /// </para>
    /// <para>
    /// Снимок живёт ровно пока есть повторяемый сбой: успех и окончательный отказ его забывают,
    /// а новый ручной поиск начинает с чистого листа и запоминает свои фильтры, если упадёт
    /// повторяемо.
    /// </para>
    /// </remarks>
    private BarberSearchFilters? _retryFilters;

    /// <summary>
    /// Вид последнего сбоя выдачи: по нему <see cref="StartAutoRetry"/> решает, повторять ли
    /// запрос сам.
    /// </summary>
    private ApiFailureKind _lastFailureKind;

    /// <summary>
    /// Какие запросы справочников упали и должны быть повторены.
    /// </summary>
    /// <remarks>
    /// Снимок для второго цикла: загрузка запрашивает оба справочника, а повтор — только
    /// упавший. Частичный успех сохраняется: удавшаяся часть остаётся на экране и из снимка
    /// уходит, иначе каждый повтор заново дёргал бы оба запроса и терял уже полученные данные.
    /// </remarks>
    private bool _catalogsNeedsSpecializations = true;

    /// <summary>
    /// Упавший справочник услуг — вторая половина того же снимка.
    /// </summary>
    private bool _catalogsNeedsHairServices = true;

    /// <summary>
    /// Вид последнего сбоя справочников: по нему второй цикл решает, повторять ли запрос.
    /// </summary>
    /// <remarks>
    /// Запоминается для каждого неуспеха, а не только для повторяемого: иначе «транспорт,
    /// потом 404» оставил бы в памяти старый <see cref="ApiFailureKind.Transport"/>, и кнопка
    /// запустила бы цикл на отказе, который не изменится.
    /// </remarks>
    private ApiFailureKind _catalogsFailureKind;

    /// <summary>
    /// Снимок, который ещё не восстановлен до конца: ждёт справочники и свой единственный поиск.
    /// </summary>
    /// <remarks>
    /// Простые фильтры применяются сразу при первом показе, а специализация и услуга — только
    /// по id из загруженных справочников: отправить поиск без них значило бы молча выбросить
    /// фильтры. Пока снимок здесь, повторный показ вкладки ничего не восстанавливает, а
    /// «Найти» и успешная загрузка справочников (кнопкой или тихим циклом) доводят дело до
    /// одного поиска и очищают поле.
    /// </remarks>
    private SavedSearch? _pendingRestore;

    /// <summary>
    /// Страница сейчас видна: без этого сигнала цикл повторов не запускается.
    /// </summary>
    private bool _isPageVisible;

    /// <summary>
    /// Момент сохранения показанного справочника специализаций; <c>null</c> — он свежий или
    /// его нет на экране.
    /// </summary>
    private DateTimeOffset? _specializationsCachedAt;

    /// <summary>
    /// Момент сохранения показанного справочника услуг; <c>null</c> — он свежий или его нет
    /// на экране.
    /// </summary>
    private DateTimeOffset? _hairServicesCachedAt;

    /// <summary>
    /// Момент сохранения показанной выдачи поиска; <c>null</c> — она свежая или её нет.
    /// </summary>
    private DateTimeOffset? _searchResultsCachedAt;

    /// <summary>
    /// Самый ранний момент сохранения среди показанных кэшированных данных; <c>null</c> —
    /// показывать пометку не о чем.
    /// </summary>
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Создаёт ViewModel поиска.
    /// </summary>
    /// <param name="api">Чтения API: поиск и справочники фильтров.</param>
    /// <param name="locationService">
    /// Геопозиция для сортировки «сначала ближайшие»; отказ и недоступность не блокируют поиск.
    /// </param>
    /// <param name="timeProvider">
    /// Текущий день устройства: от него отсчитываются границы календаря, поэтому тест задаёт его сам.
    /// </param>
    /// <param name="citySuggestions">
    /// Подсказки города под полем; живут рядом с экраном, потому что повторяют его судьбу.
    /// </param>
    /// <param name="cityLocator">
    /// Название города по координатам: им заполняется поле «Город» при первом показе
    /// вкладки; <c>null</c> от него означает «город по умолчанию».
    /// </param>
    /// <param name="autoRetry">
    /// Цикл автоповтора выдачи; <c>null</c> — собственный цикл с обычным расписанием. Параметр
    /// необязательный, чтобы существующие позиционные вызовы (DI и тесты) не менялись.
    /// </param>
    /// <param name="catalogsAutoRetry">
    /// Второй цикл — для справочников фильтров; <c>null</c> — собственный цикл с обычным
    /// расписанием. Он стоит последним и необязателен по той же причине, что и первый: выдача
    /// и справочники повторяются независимо, и общий цикл связал бы их сбои.
    /// </param>
    /// <param name="stateStore">
    /// Хранилище последнего отправленного поиска; <c>null</c> — хранилище в памяти, то есть
    /// снимка нет. Так существующие вызовы (тесты и дизайнер) не меняются.
    /// </param>
    /// <param name="accountApi">
    /// Текущий аккаунт: из него берётся свой <c>barberProfileId</c>, чтобы не показывать
    /// собственную карточку. Необязателен и стоит последним, как и остальные концы:
    /// без него поиск работает как раньше.
    /// </param>
    /// <param name="session">
    /// Сессия — источник правды о входе. Необязательна вместе с
    /// <paramref name="accountApi"/>: без пары аккаунт не читается.
    /// </param>
    /// <param name="offline">
    /// Ридер офлайн-чтения; <c>null</c> — экран работает только через сеть, как раньше.
    /// </param>
    public SearchViewModel(
        IBarberSearchApi api,
        ILocationService locationService,
        TimeProvider timeProvider,
        CitySuggestions citySuggestions,
        ICityLocator cityLocator,
        AutoRetryLoop? autoRetry = null,
        AutoRetryLoop? catalogsAutoRetry = null,
        ISearchStateStore? stateStore = null,
        IAccountApi? accountApi = null,
        TokenSession? session = null,
        IOfflineReader? offline = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(locationService);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(citySuggestions);
        ArgumentNullException.ThrowIfNull(cityLocator);

        _api = api;
        _locationService = locationService;
        _timeProvider = timeProvider;
        _cityLocator = cityLocator;
        _stateStore = stateStore ?? new InMemorySearchStateStore();
        _accountApi = accountApi;
        _session = session;
        _offline = offline;
        CitySuggestions = citySuggestions;

        _autoRetry = autoRetry ?? new AutoRetryLoop();
        _autoRetry.StateChanged += OnAutoRetryStateChanged;

        _catalogsAutoRetry = catalogsAutoRetry ?? new AutoRetryLoop();
        _catalogsAutoRetry.StateChanged += OnCatalogsAutoRetryStateChanged;

        FillSalonTypes();
        RefreshDateBounds();
        ShowCatalogPlaceholders();
    }

    /// <summary>
    /// Поиск завершён — успехом или ошибкой: страница прокручивает к результатам.
    /// </summary>
    /// <remarks>
    /// Событие нужно вёрстке: сама прокрутка — платформенная операция, а Core про неё не знает.
    /// </remarks>
    public event EventHandler? SearchCompleted;

    /// <summary>
    /// Подсказки города под полем «Город»: список, пустой ответ и тихий отказ.
    /// </summary>
    /// <remarks>
    /// Отдельная секция, а не поля экрана: у подсказок своя жизнь — дебаунс, отмена запроса и
    /// закрытие по выбору, — и держать её рядом с фильтрами и выдачей значило бы смешать два
    /// состояния в одном файле. Экран по-прежнему один, <see cref="CitySuggestions"/> не второй
    /// <c>BindingContext</c>: страница биндится к <see cref="SearchViewModel"/>, а к подсказкам
    /// обращается через это свойство.
    /// </remarks>
    public CitySuggestions CitySuggestions { get; }

    /// <summary>
    /// Найденные мастера в порядке выдачи сервера.
    /// </summary>
    public ObservableCollection<BarberSearchItemResponse> Barbers { get; } = [];

    /// <summary>
    /// Специализации для фильтра, сгруппированные по категориям.
    /// </summary>
    /// <remarks>
    /// Порядок групп каталожный, внутри группы — порядок ответа API. Пункта «Любая
    /// специализация» в списке нет: это отсутствие выбора (<see cref="SelectedSpecialization"/>),
    /// как и у «Любой услуги».
    /// </remarks>
    public ObservableCollection<SearchSpecializationGroup> SpecializationGroups { get; } = [];

    /// <summary>
    /// Услуги справочника для фильтра, сгруппированные по специализациям.
    /// </summary>
    /// <remarks>
    /// Группы собирает <see cref="SearchServiceGroups.Build"/>: выбранная специализация сужает
    /// список до её услуг, а услуги с неизвестной специализацией остаются в последней группе
    /// «Прочие услуги». Пункта «Любая услуга» в списке нет — это отсутствие выбора
    /// (<see cref="SelectedHairService"/>).
    /// </remarks>
    public ObservableCollection<SearchHairServiceGroup> HairServiceGroups { get; } = [];

    /// <summary>
    /// Типы заведения для фильтра: «Любой тип» первым, дальше четыре формата в порядке веба.
    /// </summary>
    /// <remarks>
    /// Список локальный: он не приходит из API и не зависит от загрузки справочников, поэтому
    /// поле остаётся доступным даже при ошибке каталогов.
    /// </remarks>
    public ObservableCollection<SearchSalonTypeOption> SalonTypeOptions { get; } = [];

    /// <summary>
    /// Город поиска; пусто — сервер не фильтрует.
    /// </summary>
    [ObservableProperty]
    private string _city = string.Empty;

    /// <summary>
    /// Подстрока дополнительной услуги; пусто — сервер не фильтрует.
    /// </summary>
    [ObservableProperty]
    private string _additionalService = string.Empty;

    /// <summary>
    /// Выбранное время; <c>null</c> — «Любое время», фильтр не задан.
    /// </summary>
    /// <remarks>
    /// Хранится как <see cref="TimeSpan"/>: именно этот тип принимает нативный
    /// <c>TimePicker</c> MAUI 10, и он же допускает <c>null</c> так же, как <c>DatePicker</c>
    /// допускает пустую дату. В фильтры уходит уже <see cref="TimeOnly"/>.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedTime))]
    [NotifyPropertyChangedFor(nameof(IsAnyTime))]
    private TimeSpan? _selectedTime;

    /// <summary>
    /// Выбрано ли время: от этого зависит видимость кнопки «×».
    /// </summary>
    public bool HasSelectedTime => SelectedTime is not null;

    /// <summary>
    /// Пора ли показать «Любое время»: <c>TimePicker</c> не рисует подпись для пустого
    /// значения, поэтому её показывает отдельный <c>Label</c> на месте поля.
    /// </summary>
    public bool IsAnyTime => SelectedTime is null;

    /// <summary>
    /// Возвращает фильтр к «Любое время»: «×» в поле снимает выбранный час.
    /// </summary>
    /// <remarks>
    /// Дата остаётся: человек мог выбрать её раньше и ещё ищет по дню. Если же время выбрано
    /// не было, команда ничего не меняет.
    /// </remarks>
    [RelayCommand]
    private void ClearTime() => SelectedTime = null;

    /// <summary>
    /// Выбор времени без даты подставляет сегодняшний день устройства.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Сервер толкует время в поясе салона, и «14:30» без дня означало бы «сегодня» уже на его
    /// стороне: без явной даты клиент и салон могли бы разойтись на сутки. Поэтому форма
    /// показывает день, который имеет в виду, и оставляет его редактируемым — человек может
    /// сразу переключить время на завтра.
    /// </para>
    /// <para>
    /// Обратное не действует: «×» в поле времени дату не снимает, а «×» в поле даты снимает
    /// и время (<see cref="ClearDate"/>), потому что время без дня не имеет смысла.
    /// </para>
    /// </remarks>
    /// <param name="value">Новое время; <c>null</c> — «Любое время».</param>
    partial void OnSelectedTimeChanged(TimeSpan? value)
    {
        if (value is not null && SelectedDate is null)
        {
            SelectedDate = _timeProvider.GetLocalNow().Date;
        }
    }

    /// <summary>
    /// Выбранная специализация; пункт «Любая специализация» отправляет <c>null</c>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpecializationFieldText))]
    private SearchCatalogOption? _selectedSpecialization;

    /// <summary>
    /// Подпись поля «Специализация»: название выбранной строки или «Любая специализация».
    /// </summary>
    /// <remarks>
    /// «Любая специализация» больше не строка <see cref="SpecializationGroups"/>: поле
    /// показывает текст выбора, а не пункт сгруппированного списка.
    /// </remarks>
    public string SpecializationFieldText =>
        SelectedSpecialization?.DisplayText ?? AnySpecializationText;

    /// <summary>
    /// Выбранная услуга справочника; пункт «Любая услуга» отправляет <c>null</c>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HairServiceFieldText))]
    private SearchCatalogOption? _selectedHairService;

    /// <summary>
    /// Подпись поля «Услуга»: название выбранной услуги или «Любая услуга».
    /// </summary>
    /// <remarks>
    /// Отдельное свойство нужно потому, что «Любая услуга» больше не строка
    /// <see cref="HairServiceGroups"/>: поле показывает текст выбора, а не пункт сгруппированного
    /// списка.
    /// </remarks>
    public string HairServiceFieldText => SelectedHairService?.DisplayText ?? AnyServiceText;

    /// <summary>
    /// Выбранный тип заведения; пункт «Любой тип» отправляет <c>null</c>.
    /// </summary>
    /// <remarks>
    /// Фильтр не зависит от справочников: поле остаётся активным, пока каталоги грузятся или
    /// упали, — это не селект API, а локальный список форматов витрины.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SalonTypeHint))]
    private SearchSalonTypeOption? _selectedSalonTypeOption;

    /// <summary>
    /// Подсказка выбранного формата — строка под полем «Тип заведения».
    /// </summary>
    public string SalonTypeHint => SelectedSalonTypeOption?.Hint ?? string.Empty;

    /// <summary>
    /// Ставит выбранную специализацию, пришедшую с экрана выбора.
    /// </summary>
    /// <remarks>
    /// Экран выбора показывает сгруппированный по категориям список и возвращает выбранную
    /// строку; <c>null</c> означает «Любая специализация» — отсутствие фильтра.
    /// </remarks>
    /// <param name="specialization">Выбранная специализация; <c>null</c> — «любая».</param>
    public void SelectSpecialization(SearchCatalogOption? specialization) =>
        SelectedSpecialization = specialization ?? _anySpecializationOption;

    /// <summary>
    /// Ставит выбранную услугу, пришедшую с экрана выбора услуги.
    /// </summary>
    /// <remarks>
    /// Экран выбора показывает сгруппированный список и возвращает выбранную строку; отдельного
    /// <c>Picker</c> здесь нет, поэтому выбор приходит из code-behind страницы, а не командой.
    /// <c>null</c> означает «Любая услуга» — отсутствие фильтра.
    /// </remarks>
    /// <param name="service">Выбранная услуга; <c>null</c> — «Любая услуга».</param>
    public void SelectHairService(SearchCatalogOption? service) =>
        SelectedHairService = service ?? _anyHairServiceOption;

    /// <summary>
    /// Выбранная дата в календаре; <c>null</c> — «Любая дата», фильтр не задан.
    /// </summary>
    /// <remarks>
    /// Нативный <c>DatePicker</c> в MAUI 10 принимает пустое значение, поэтому отдельного
    /// пункта «Любая дата» больше не нужно: пустое поле и есть отсутствие фильтра.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedDate))]
    [NotifyPropertyChangedFor(nameof(IsAnyDate))]
    private DateTime? _selectedDate;

    /// <summary>
    /// Выбрана ли дата: от этого зависит видимость кнопки «×».
    /// </summary>
    public bool HasSelectedDate => SelectedDate is not null;

    /// <summary>
    /// Пора ли показать «Любая дата»: нативный <c>DatePicker</c> не рисует подпись для пустого
    /// значения, поэтому её показывает отдельный <c>Label</c> на месте поля.
    /// </summary>
    public bool IsAnyDate => SelectedDate is null;

    /// <summary>
    /// Нижняя граница календаря — сегодняшний день устройства.
    /// </summary>
    /// <remarks>
    /// Прошедшие дни недоступны: записаться на них нельзя, и хотя веб ввод не ограничивает,
    /// листать назад на телефоне незачем.
    /// </remarks>
    public DateTime MinimumDate { get; private set; }

    /// <summary>
    /// Верхняя граница календаря — горизонт записи приложения: сегодня + 30 дней.
    /// </summary>
    /// <remarks>
    /// Веб не ограничивает дату сверху, но дальше горизонта у салонов нет слотов, поэтому
    /// календарь останавливается здесь, а не предлагает день, на который записаться некуда.
    /// </remarks>
    public DateTime MaximumDate { get; private set; }

    /// <summary>
    /// Возвращает фильтр к «Любая дата»: «×» в поле снимает выбранный день.
    /// </summary>
    /// <remarks>
    /// Вместе с днём снимается и время: «14:30» без даты сервер истолковал бы как сегодня,
    /// и форма показывала бы одно, а искала другое. Обратное неверно — «×» у времени день
    /// не трогает (<see cref="ClearTime"/>).
    /// </remarks>
    [RelayCommand]
    private void ClearDate()
    {
        SelectedTime = null;
        SelectedDate = null;
    }

    /// <summary>
    /// Идёт запрос выдачи: кнопка блокируется, в результатах виден индикатор.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _isLoading;

    /// <summary>
    /// Идёт чтение геопозиции: экран объясняет задержку перед запросом выдачи.
    /// </summary>
    [ObservableProperty]
    private bool _isLocating;

    /// <summary>
    /// Идёт автоподстановка города: под полем «Город» видно, почему он ещё не заполнен.
    /// </summary>
    /// <remarks>
    /// Отдельный признак, а не <see cref="IsLocating"/>: тот объясняет задержку «Найти»,
    /// а этот — пустое поле при первом показе вкладки.
    /// </remarks>
    [ObservableProperty]
    private bool _isCityLocating;

    /// <summary>
    /// Подсказка о том, что геопозиции нет; <c>null</c>, когда сортировка по расстоянию работает
    /// или поиск ещё не запускался.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocationHint))]
    private string? _locationHint;

    /// <summary>
    /// Текст ошибки поиска для пользователя; <c>null</c>, когда ошибки нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private string? _errorMessage;

    /// <summary>
    /// Цикл сам повторяет выдачу: под причиной ошибки видна строка «Пробуем снова…».
    /// </summary>
    /// <remarks>
    /// Состояние цикла, а не экрана: свойство переключается подпиской на
    /// <see cref="AutoRetryLoop.StateChanged"/> и ничего не решает само.
    /// </remarks>
    [ObservableProperty]
    private bool _isAutoRetrying;

    /// <summary>
    /// Идёт загрузка справочников фильтров.
    /// </summary>
    [ObservableProperty]
    private bool _isCatalogsLoading = true;

    /// <summary>
    /// Второй цикл повторяет справочники: под их ошибкой видна строка «Пробуем снова…».
    /// </summary>
    /// <remarks>
    /// Отдельно от <see cref="IsAutoRetrying"/>: это второй цикл, и его строка живёт в блоке
    /// справочников, а не в блоке выдачи. Свойство переключается подпиской на
    /// <see cref="AutoRetryLoop.StateChanged"/> и ничего не решает само.
    /// </remarks>
    [ObservableProperty]
    private bool _isCatalogsAutoRetrying;

    /// <summary>
    /// Текст ошибки загрузки справочников; <c>null</c>, когда ошибки нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCatalogsError))]
    [NotifyPropertyChangedFor(nameof(IsCatalogsEnabled))]
    [NotifyPropertyChangedFor(nameof(ShowSpecializationPicker))]
    [NotifyPropertyChangedFor(nameof(ShowHairServicePicker))]
    private string? _catalogsErrorText;

    /// <summary>
    /// Есть ли ошибка поиска, которую надо показать.
    /// </summary>
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>
    /// Есть ли ошибка загрузки справочников, которую надо показать.
    /// </summary>
    public bool HasCatalogsError => CatalogsErrorText is not null;

    /// <summary>
    /// Пометка «Нет доступа к серверу. Показаны сохранённые данные на …» для показанных
    /// сохранённых данных; <c>null</c>, когда пометка не нужна.
    /// </summary>
    /// <remarks>
    /// Текст собирается из самого раннего момента сохранения среди показанных кэшированных
    /// частей экрана: справочников фильтров и выдачи. Вспомогательное чтение аккаунта пометку
    /// не включает: человеку показывается выдача, а не идентификатор собственного профиля.
    /// </remarks>
    public string? OfflineNotice => _offlineSavedAt is { } at ? OfflineText.Notice(at) : null;

    /// <summary>
    /// Нужно ли показать плашку о показанных сохранённых данных.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// Можно ли выбирать значения справочников: пока они не загрузились или упали — нет.
    /// </summary>
    public bool IsCatalogsEnabled => !IsCatalogsLoading && !HasCatalogsError;

    /// <summary>
    /// Видно ли поле специализации: пока справочник не готов — да, пустой — нет.
    /// </summary>
    /// <remarks>
    /// Пустой справочник скрывает поле, как в вебе, чтобы не висел мёртвый список. Поле, а
    /// не <c>Picker</c>, с тех пор как специализации группируются по категориям: у нативного
    /// <c>Picker</c> нет <c>optgroup</c>, поэтому выбор открывается отдельным экраном.
    /// </remarks>
    public bool ShowSpecializationPicker =>
        SpecializationGroups.Count > 0 || IsCatalogsLoading || HasCatalogsError;

    /// <summary>
    /// Виден ли селект услуги: пока справочник не готов — да, пустой — нет.
    /// </summary>
    /// <remarks>
    /// Проверяется весь загруженный справочник, а не собранные группы, как в вебе
    /// (<c>showHairServices</c>): выбранная специализация может сузить список до нуля услуг,
    /// но поле «Услуга» остаётся на месте и показывает «Любая услуга» — форма не прыгает,
    /// а состояние выбора не становится недоступным.
    /// </remarks>
    public bool ShowHairServicePicker =>
        _hairServices.Count > 0 || IsCatalogsLoading || HasCatalogsError;

    /// <summary>
    /// Нужно ли показать пустое состояние: не грузим, ошибки нет, список пуст.
    /// </summary>
    /// <remarks>
    /// До первого поиска это тоже оно: подсказка «Введите город и нажмите «Найти»».
    /// </remarks>
    public bool ShowEmptyState => !IsLoading && !HasError && Barbers.Count == 0;

    /// <summary>
    /// Есть ли заголовок пустой выдачи: до первого поиска его нет, есть только подсказка.
    /// </summary>
    public bool HasEmptyTitle => EmptyTitle.Length > 0;

    /// <summary>
    /// Заголовок пустой выдачи по последним отправленным фильтрам.
    /// </summary>
    /// <remarks>
    /// Порядок подсказок — как в вебе: город и дата понятнее пользователю, поэтому их
    /// подсказки приоритетнее общего «с такими фильтрами».
    /// </remarks>
    public string EmptyTitle
    {
        get
        {
            if (!_hasSearched)
            {
                return string.Empty;
            }

            var filters = _appliedFilters ?? BarberSearchFilters.Empty;

            if (!string.IsNullOrWhiteSpace(filters.City))
            {
                return EmptyCityTitleText;
            }

            // Время точнее даты: когда выбрано и то и другое, подсказка говорит о времени.
            if (filters.Time is not null)
            {
                return EmptyTimeTitleText;
            }

            if (filters.Date is not null)
            {
                return EmptyDateTitleText;
            }

            return HasChoiceFilters(filters) ? EmptyFiltersTitleText : EmptyNoBarbersTitleText;
        }
    }

    /// <summary>
    /// Пояснение пустой выдачи по последним отправленным фильтрам.
    /// </summary>
    public string EmptyDescription
    {
        get
        {
            if (!_hasSearched)
            {
                return NoSearchHintText;
            }

            var filters = _appliedFilters ?? BarberSearchFilters.Empty;

            if (!string.IsNullOrWhiteSpace(filters.City))
            {
                return EmptyCityText;
            }

            if (filters.Time is not null)
            {
                return EmptyTimeText;
            }

            if (filters.Date is not null)
            {
                return EmptyDateText;
            }

            return HasChoiceFilters(filters) ? EmptyFiltersText : EmptyNoBarbersText;
        }
    }

    /// <summary>
    /// Виден ли счётчик найденных.
    /// </summary>
    public bool ShowResultsCount => Barbers.Count > 0;

    /// <summary>
    /// Есть ли подсказка о недоступной геопозиции.
    /// </summary>
    public bool HasLocationHint => LocationHint is not null;

    /// <summary>
    /// Показан ли список в порядке «сначала ближайшие».
    /// </summary>
    /// <remarks>
    /// Подпись появляется только у непустой выдачи: пустой экран уже объясняет себя
    /// подсказкой, и «сначала ближайшие» над ним ничего не добавляет. Кроме того, нужен хотя бы
    /// один мастер с расстоянием: сервер, который ещё не знает координат, вернул бы прежний
    /// порядок по рейтингу, и подпись обманывала бы.
    /// </remarks>
    public bool ShowNearbySort => _position is not null
        && Barbers.Any(barber => barber.DistanceKm is not null);

    /// <summary>
    /// Счётчик найденных: «Показаны 2 мастера».
    /// </summary>
    public string ResultsCountText => BarberText.ShownBarbers(Barbers.Count);

    /// <summary>
    /// Контекст записи из последнего выполненного поиска: день, время и услуга.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Собирается из фильтров, которые реально ушли в сеть и вернули текущую выдачу, а не из
    /// формы: правка после «Найти» ещё не поиск, и карточка не должна наследовать черновик.
    /// Остальные фильтры сюда не входят — см. <see cref="BarberSearch.Mobile.Core.Search.BookingPrefill"/>.
    /// </para>
    /// <para>
    /// До первого успешного поиска контекст пуст: открытая из другого места карточка получает
    /// пустой перенос и ведёт себя как раньше.
    /// </para>
    /// </remarks>
    public BookingPrefill BookingPrefill =>
        BarberSearch.Mobile.Core.Search.BookingPrefill.FromFilters(_appliedFilters);

    /// <summary>
    /// Готовит экран к показу: пересчитывает границы календаря, восстанавливает последний поиск
    /// и один раз грузит справочники.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Вызывается при каждом появлении вкладки. Границы календаря пересчитываются, если
    /// сменился день — приложение могло висеть в фоне, — а справочники только при первом
    /// показе: их ошибка лечится кнопкой «Повторить» и вторым циклом автоповтора, а не
    /// повторным заходом на вкладку. После неудачной загрузки цикл справочников поднимается
    /// здесь же: страница сообщила «видна» до неё, и сбой обязан включить повтор сразу.
    /// </para>
    /// <para>
    /// Снимок последнего отправленного поиска применяется здесь же, до первого кадра формы:
    /// город, дата, время, тип заведения и дополнительная услуга видны сразу, а специализация
    /// и услуга — после справочников, и тогда же выполняется единственный поиск
    /// (<see cref="_pendingRestore"/>). Обычный возврат из фона сюда не попадает: во втором
    /// вызове <c>_isInitialized</c> уже <c>true</c>, и ни восстановления, ни запроса нет.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        RefreshDateBounds();

        if (_isInitialized)
        {
            return;
        }

        _isInitialized = true;

        ApplySavedSearch(ReadSavedSearch());

        // Город подставляется параллельно справочникам: диалог разрешения не должен
        // задерживать загрузку фильтров, а поле заполнится, как только придёт ответ.
        // Восстановленный город уже стоит в форме, и геокодер его не перетирает: экран
        // знает, что человек искал, и ждать ему нечего.
        CityFillCompletion = _pendingRestore is null
            ? FillCityFromLocationAsync(cancellationToken)
            : Task.CompletedTask;

        await LoadCatalogsAsync(silent: false, cancellationToken);

        TryStartCatalogsAutoRetry();
    }

    /// <summary>
    /// Завершается, когда автоподстановка города закончилась: тесты ждут его вместо пауз.
    /// </summary>
    /// <remarks>
    /// Приложение его не читает: поле заполняется само, а поиск не обязан ждать геокодер.
    /// </remarks>
    internal Task CityFillCompletion { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Читает снимок последнего поиска и отбрасывает устаревший.
    /// </summary>
    /// <remarks>
    /// Битая строка и недоступное хранилище — это «снимка нет»: исключение не доходит до
    /// экрана, и холодный старт идёт обычным путём. Просроченный снимок удаляется здесь же,
    /// чтобы следующий старт не читал его снова.
    /// </remarks>
    /// <returns>Живой снимок либо <c>null</c>.</returns>
    private SavedSearch? ReadSavedSearch()
    {
        var saved = _stateStore.Read();

        if (saved is null)
        {
            return null;
        }

        if (_timeProvider.GetUtcNow() - saved.SavedAt > SavedSearchLifetime)
        {
            _stateStore.Clear();

            return null;
        }

        return saved;
    }

    /// <summary>
    /// Применяет снимок к форме: простые фильтры и координаты сразу, id — после справочников.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Восстановленный город — это отправленный город, а не подсказка: поле заполняется с
    /// подавлением списка подсказок, геокодер больше не вызывается, а прошлый автоматический
    /// город забывается, чтобы подстановка не перетёрла восстановленное значение.
    /// </para>
    /// <para>
    /// Координаты кладутся в <see cref="_position"/> готовыми: восстановленный поиск не
    /// открывает диалог разрешения и не читает GPS. Если их не было, восстановленный запрос
    /// уйдёт без координат, как уходил исходный.
    /// </para>
    /// <para>
    /// Дата, выпавшая из горизонта календаря, отбрасывается: за сутки она могла оказаться
    /// вчерашней, а «такая дата» на экране была бы ложью.
    /// </para>
    /// </remarks>
    /// <param name="saved">Прочитанный снимок; <c>null</c> — восстанавливать нечего.</param>
    private void ApplySavedSearch(SavedSearch? saved)
    {
        if (saved is null)
        {
            return;
        }

        _pendingRestore = saved;

        _suppressCitySuggestions = true;

        try
        {
            City = saved.City;
        }
        finally
        {
            _suppressCitySuggestions = false;
        }

        CitySuggestions.Close();

        _automaticCity = null;
        _cityFillStarted = true;

        AdditionalService = saved.AdditionalService;
        SelectedDate = SavedDate(saved.Date);

        // Время ставится только с уцелевшей датой: день вне горизонта отбрасывается вместе
        // с временем, иначе «вчера 14:30» молча превратилось бы в «сегодня 14:30».
        SelectedTime = SelectedDate is not null ? saved.Time?.ToTimeSpan() : null;
        SelectedSalonTypeOption = SalonTypeOptions
            .FirstOrDefault(option => option.Type == saved.SalonType)
            ?? SalonTypeOptions[0];

        if (saved is { Latitude: { } latitude, Longitude: { } longitude })
        {
            _position = new GeoPosition(latitude, longitude);
            _locationAttempted = true;
            _locationStatus = LocationStatus.Available;
        }
    }

    /// <summary>
    /// Дата снимка в пределах календаря; выпавшая из горизонта дата становится «Любой датой».
    /// </summary>
    /// <param name="date">Дата из снимка.</param>
    /// <returns>Дата для <c>DatePicker</c> либо <c>null</c>.</returns>
    private DateTime? SavedDate(DateOnly? date)
    {
        if (date is not { } day
            || day < DateOnly.FromDateTime(MinimumDate)
            || day > DateOnly.FromDateTime(MaximumDate))
        {
            return null;
        }

        return day.ToDateTime(TimeOnly.MinValue);
    }

    /// <summary>
    /// Доводит восстановление до конца, когда оба справочника уже на экране.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Специализация и услуга ставятся по id после загрузки: до неё отправить запрос значило
    /// бы молча выбросить фильтры. Исчезнувший из справочника id — это «Любая …», а не ошибка:
    /// справочник мог измениться за сутки.
    /// </para>
    /// <para>
    /// Поиск выполняется ровно один раз и без чтения геопозиции: координаты берутся из снимка,
    /// а если их не было — запрос уходит без них и без диалога разрешения. Снимок при этом
    /// перезаписывается обычным путём (<see cref="LoadResultsAsync"/>), и срок его жизни
    /// отсчитывается заново от факта восстановления.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task CompleteSavedSearchRestoreAsync(CancellationToken cancellationToken)
    {
        if (_pendingRestore is not { } saved
            || _catalogsNeedsSpecializations
            || _catalogsNeedsHairServices)
        {
            return;
        }

        _pendingRestore = null;

        SelectedSpecialization = SpecializationGroups
            .SelectMany(group => group)
            .FirstOrDefault(option => option.Id == saved.SpecializationId)
            ?? _anySpecializationOption;

        // Специализация выставлена первой: её сеттер пересобирает группы, и услугу нужно
        // искать уже в новых, иначе сужение по специализации её бы выбросило.
        SelectedHairService = HairServiceGroups
            .SelectMany(group => group)
            .FirstOrDefault(option => option.Id == saved.HairServiceId)
            ?? _anyHairServiceOption;

        await LoadResultsAsync(
            BuildFilters() with
            {
                Latitude = saved.Latitude,
                Longitude = saved.Longitude,
            },
            silent: false,
            cancellationToken,
            withLocation: false);

        // Сбой восстановленного поиска — такой же сбой, как у «Найти»: пока страница видна,
        // повторяемый отказ лечится циклом.
        TryStartAutoRetry();
    }

    /// <summary>
    /// Сообщает, что страница видна, и запускает автоповтор, если показывать есть что.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Зовётся страницей при каждом появлении и каждом возврате из фона. Метод идемпотентен:
    /// повторный вызов при работающем цикле ничего не делает, а без повторяемого сбоя лишь
    /// запоминает, что страница видна. Иначе говоря, «видна» — это сигнал, а не команда:
    /// решение о повторе принимает вид последнего сбоя.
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
        TryStartCatalogsAutoRetry();
    }

    /// <summary>
    /// Сообщает, что страница скрыта, и останавливает автоповтор.
    /// </summary>
    /// <remarks>
    /// Идемпотентен: остановка уже стоящего цикла ничего не делает. Пауза, запрос в полёте и
    /// завершение цикла отменяются, а <see cref="IsAutoRetrying"/> сразу становится
    /// <c>false</c> — экран не показывает работающий повтор поверх ушедшей страницы.
    /// Останавливаются оба цикла: сигнал видимости у них общий, а чтения независимы.
    /// </remarks>
    public void StopAutoRetry()
    {
        _isPageVisible = false;

        StopAutoRetryLoop();
        StopCatalogsAutoRetryLoop();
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
    /// Завершается, когда останавливается второй цикл — повтора справочников.
    /// </summary>
    internal Task CatalogsAutoRetryCompletion => _catalogsAutoRetry.Completion;

    /// <summary>
    /// Второй цикл: тестам нужен счётчик попыток, приложению — нет.
    /// </summary>
    internal AutoRetryLoop CatalogsAutoRetry => _catalogsAutoRetry;

    /// <summary>
    /// Подставляет выбранную подсказку в фильтр города.
    /// </summary>
    /// <remarks>
    /// В поле идёт голое имя города (<see cref="CitySuggestionResponse.City"/>), а не подпись из
    /// списка: сервер сравнивает город точно, поэтому «Екатеринбург» из подсказки находит салоны,
    /// а «г. Екатеринбург» — уже нет. Список закрывается здесь, клавиатуру убирает страница:
    /// это платформенная операция, и Core про неё не знает.
    /// </remarks>
    /// <param name="suggestion">Подсказка, по которой нажали.</param>
    [RelayCommand]
    private void UseCitySuggestion(CitySuggestionResponse suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);

        CitySuggestions.Select(suggestion);

        if (!string.Equals(City, suggestion.City, StringComparison.Ordinal))
        {
            City = suggestion.City;
        }
    }

    /// <summary>
    /// Загружает первую страницу выдачи по текущим фильтрам — вручную, по кнопке «Найти».
    /// </summary>
    /// <remarks>
    /// <para>
    /// Перед запросом список очищается: старые карточки под новым фильтром — ложь, так же
    /// поступает веб. Ошибки API и сети сведены классификатором к одному виду: отмена — тихий
    /// выход, «нет связи» и отказ сервера — свои тексты для человека.
    /// </para>
    /// <para>
    /// Ручной поиск останавливает автоповтор: человек сам попросил свежий результат, и два
    /// запроса одновременно ему не нужны. После ответа цикл запускается заново, только если
    /// сбой повторяемый и страница всё ещё видна.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task SearchAsync(CancellationToken cancellationToken)
    {
        // Список подсказок не переживает отправку формы: он относится к вводу, а не к выдаче.
        CitySuggestions.Close();

        StopAutoRetryLoop();

        // Новый ручной поиск забывает снимок прошлой неудачи: повторять можно только то, что
        // уйдёт в этом запросе, а не смесь новой формы со старым сбоем.
        _retryFilters = null;

        // Ручной поиск отменяет и восстановление: человек сам отправил форму, и второй,
        // «восстановленный» запрос после неё был бы уже не тем, что уходило в сеть.
        _pendingRestore = null;

        // Город приходит из той же геопозиции, что и координаты: «Найти», нажатое во время
        // обратного геокодирования, иначе ушло бы без города, который появится в поле
        // через секунду, и выдача не совпала бы с фильтром на экране.
        await CityFillCompletion;

        await LoadResultsAsync(BuildFilters(), silent: false, cancellationToken);

        TryStartAutoRetry();
    }

    /// <summary>
    /// Читает выдачу и раскладывает её по экрану; в тихом режиме — без мигания.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ручной режим (<paramref name="silent"/> = <c>false</c>) показывает индикатор и очищает
    /// старые карточки до ответа. Тихий режим — попытка цикла автоповтора: строки и текст
    /// ошибки остаются на экране, пока не придёт ответ, иначе каждая пауза между попытками
    /// мигала бы пустым экраном.
    /// </para>
    /// <para>
    /// Геопозиция читается до ручного запроса и только один раз на экран. Отказ или отсутствие
    /// GPS не блокируют поиск: запрос уходит без координат, а экран показывает подсказку
    /// с «Повторить». Тихий повтор не читает геопозицию заново: он несёт снимок уже
    /// отправленного запроса — с координатами, если они были, и без них, если их не было.
    /// </para>
    /// <para>
    /// Повторяемый сбой запоминает отправленные фильтры целиком, а успех и окончательный отказ
    /// этот снимок забывают: только он и имеет право уйти в следующую тихую попытку.
    /// </para>
    /// </remarks>
    /// <param name="filters">
    /// Фильтры запроса: ручной режим собирает их из формы, тихий приносит снимок прошлой неудачи.
    /// </param>
    /// <param name="silent">Тихая попытка цикла: не показывать индикатор и не чистить экран.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <param name="withLocation">
    /// Читать ли геопозицию перед запросом. Восстановленный поиск приходит с
    /// <c>false</c>: его координаты лежат в снимке, и диалог разрешения открывать не за что.
    /// </param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadResultsAsync(
        BarberSearchFilters filters,
        bool silent,
        CancellationToken cancellationToken,
        bool withLocation = true)
    {
        if (!silent)
        {
            IsLoading = true;
            ErrorMessage = null;
            Barbers.Clear();
            _searchResultsCachedAt = null;
            UpdateOfflineNotice();
            NotifyResultsChanged();
        }

        // Снимок того, что реально ушло в сеть: координаты прикладываются уже после сборки
        // фильтров, и повтор обязан помнить их вместе с полями формы.
        var sentFilters = filters;
        var kind = ApiFailureKind.None;

        try
        {
            if (!silent)
            {
                if (withLocation)
                {
                    filters = await ApplyLocationAsync(filters, cancellationToken);
                }

                sentFilters = filters;

                // Снимок пишется до ответа API: он описывает отправленный запрос, а не удачный
                // ответ, поэтому сохраняется и при ошибке. Правка формы, не подтверждённая
                // «Найти», сюда не попадает — фильтры уходят в сеть только по кнопке.
                _stateStore.Write(ToSavedSearch(sentFilters));
            }

            var searchResult = await ReadSearchResultsAsync(filters, cancellationToken);
            var page = searchResult.Value;

            // Своя карточка скрывается до раскладки: счётчик и пустое состояние считаются по
            // Barbers, поэтому выдача из одной своей карточки покажет «никого не нашли», а не
            // пустой список. Идентичность читается на каждый поиск — вход, выход и смена роли
            // применяются к следующей выдаче без перезапуска экрана, а в офлайне берётся из
            // кэша той же сессии.
            var ownBarberProfileId = await ResolveOwnBarberProfileIdAsync(cancellationToken);

            Barbers.Clear();

            foreach (var barber in page.Items)
            {
                if (barber.Id == ownBarberProfileId)
                {
                    // Мастер не должен записываться к себе: его карточку не показываем вовсе.
                    continue;
                }

                Barbers.Add(barber);
            }

            _appliedFilters = filters;
            _hasSearched = true;
            _searchResultsCachedAt = searchResult.FromCache ? searchResult.SavedAt : null;
            UpdateOfflineNotice();
            ErrorMessage = null;
            _retryFilters = null;
        }
        catch (Exception exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind != ApiFailureKind.None)
            {
                // Английский detail сервера не показывается: текст для человека живёт на клиенте.
                // Таймаут транспорта классификатор уже свёл к «нет связи», поэтому он больше не
                // проглатывается как отмена.
                ErrorMessage = kind == ApiFailureKind.Transport ? NetworkText : SearchFailedText;
            }

            // Окончательный отказ повторять нечем, поэтому и снимок ему не нужен.
            _retryFilters = kind.IsRetryable() ? sentFilters : null;
        }
        finally
        {
            if (!silent)
            {
                IsLoading = false;
                UpdateLocationHint();
                SearchCompleted?.Invoke(this, EventArgs.Empty);
            }

            NotifyResultsChanged();
        }

        _lastFailureKind = kind;

        return kind;
    }

    /// <summary>
    /// Читает выдачу через ридер, если он подключён, иначе напрямую из API.
    /// </summary>
    /// <param name="filters">Фильтры запроса; из них строится ключ кэша.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>
    /// Страница и признак, пришла ли она из кэша; без ридера признак всегда <c>false</c>.
    /// </returns>
    private Task<OfflineResult<PagedResponse<BarberSearchItemResponse>>> ReadSearchResultsAsync(
        BarberSearchFilters filters,
        CancellationToken cancellationToken) =>
        _offline is null
            ? FetchSearchResultsAsync(filters, cancellationToken)
            : _offline.ReadAsync(
                SearchResultsCacheKey(filters),
                ct => _api.SearchBarbersAsync(filters, cancellationToken: ct),
                CacheDurations.SearchResults,
                cancellationToken);

    /// <summary>
    /// Запрашивает выдачу из сети как раньше — без ридера.
    /// </summary>
    /// <param name="filters">Фильтры запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Свежая страница без пометки кэша.</returns>
    private async Task<OfflineResult<PagedResponse<BarberSearchItemResponse>>> FetchSearchResultsAsync(
        BarberSearchFilters filters,
        CancellationToken cancellationToken)
    {
        var page = await _api.SearchBarbersAsync(filters, cancellationToken: cancellationToken);

        return new OfflineResult<PagedResponse<BarberSearchItemResponse>>(page, false, null);
    }

    /// <summary>
    /// Возвращает профиль мастера текущего аккаунта: его карточку поиск не показывает.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Идентичность читается на каждый поиск, поэтому вход, выход и смена роли применяются к
    /// следующей выдаче без перезапуска экрана. Лишнее чтение случается только у вошедшего
    /// человека — до <c>/me</c> дело доходит после проверки сессии. С ридером офлайн-чтения
    /// ответ на сбой сети берётся из сохранённой копии <c>user:auth-me</c>: она принадлежит
    /// текущей сессии и очищается при её завершении, а пометку «показаны сохранённые данные»
    /// это вспомогательное чтение не включает — человеку показывается выдача, а не идентификатор.
    /// </para>
    /// <para>
    /// Сбой чтения аккаунта не роняет поиск и не показывает ошибку: без идентификатора фильтр
    /// просто не применяется, и выдача остаётся полной. Отмена отличается от сбоя — она
    /// прекращает и поиск, как везде на экране: токен отменён, экран уже ушёл.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>
    /// <c>barberProfileId</c> текущего аккаунта; <c>null</c> — гость, не барбер, чтение не
    /// удалось или зависимости не переданы.
    /// </returns>
    private async Task<Guid?> ResolveOwnBarberProfileIdAsync(CancellationToken cancellationToken)
    {
        var accountApi = _accountApi;

        if (accountApi is null || _session is null)
        {
            return null;
        }

        try
        {
            await _session.EnsureLoadedAsync(cancellationToken);

            if (!_session.IsAuthenticated)
            {
                return null;
            }

            var me = _offline is null
                ? await accountApi.GetMeAsync(cancellationToken)
                : (await _offline.ReadAsync(
                    CacheKeys.User(CacheKeys.AuthMe),
                    ct => accountApi.GetMeAsync(ct),
                    CacheDurations.UserData,
                    cancellationToken)).Value;

            return me.BarberProfileId;
        }
        catch (Exception exception)
        {
            // Отмена — не сбой: экран ушёл, и поиск не должен продолжаться. Любой другой сбой
            // идентичности не мешает выдаче: своя карточка не скрыта, зато список есть.
            if (ApiFailureClassifier.Classify(exception, cancellationToken) == ApiFailureKind.None)
            {
                throw;
            }

            return null;
        }
    }

    /// <summary>
    /// Запускает цикл, если страница видна, сбой повторяемый и ничего не грузится.
    /// </summary>
    /// <remarks>
    /// Второй цикл поверх первого удвоил бы запросы, поэтому <see cref="AutoRetryLoop.Start"/>
    /// при работающем цикле ничего не делает. Отдельный метод нужен потому, что «видна» — это
    /// сигнал страницы, а не следствие нажатия: повтор после сбоя запускается и из фонового
    /// завершения загрузки, но только пока страница видна.
    /// <para>
    /// Делегат замыкает снимок упавшего запроса, а не собирает фильтры заново: правка формы,
    /// пока видна ошибка, не должна попасть в сеть без «Найти».
    /// </para>
    /// </remarks>
    private void TryStartAutoRetry()
    {
        if (!_isPageVisible
            || IsLoading
            || !HasError
            || !_lastFailureKind.IsRetryable()
            || _retryFilters is not { } filters)
        {
            return;
        }

        _autoRetry.Start(cancellationToken =>
            LoadResultsAsync(filters, silent: true, cancellationToken));
    }

    /// <summary>
    /// Останавливает цикл, не трогая признак «страница видна».
    /// </summary>
    /// <remarks>
    /// Нужен ручному поиску: он останавливает фон, но страница остаётся видимой, и после
    /// ответа цикл имеет право запуститься снова. Публичный <see cref="StopAutoRetry"/>
    /// дополнительно помечает страницу скрытой — для него это неверно.
    /// </remarks>
    private void StopAutoRetryLoop() => _autoRetry.Stop();

    /// <summary>
    /// Переключает строку «Пробуем снова…» вслед за состоянием цикла.
    /// </summary>
    private void OnAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _autoRetry.IsRunning;

    /// <summary>
    /// Повторяет чтение геопозиции и поиск: подсказка под списком объясняет, что расстояния нет.
    /// </summary>
    /// <remarks>
    /// Сбрасывает запомненный отказ: человек мог разрешить доступ в настройках телефона, и без
    /// сброса экран до перезапуска приложения продолжал бы показывать всех подряд. Заодно
    /// заново определяется город: после разрешения «Москва» по умолчанию уступает настоящему.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RetryLocationAsync(CancellationToken cancellationToken)
    {
        _locationAttempted = false;
        _position = null;
        _locationStatus = null;
        LocationHint = null;

        await ResolveCityAsync(cancellationToken);

        await SearchAsync(cancellationToken);
    }

    /// <summary>
    /// Дочитывает геопозицию и добавляет её в фильтры, если координаты есть.
    /// </summary>
    /// <remarks>
    /// Повторный заход не переспрашивает систему, пока попытка уже была: иначе каждый «Найти»
    /// после отказа заново открывал бы диалог разрешения. Успешные координаты остаются на всё
    /// время жизни экрана — за минуты поиска человек не переезжает.
    /// </remarks>
    /// <param name="filters">Фильтры без координат.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Фильтры с координатами, если они получены, иначе исходные.</returns>
    private async Task<BarberSearchFilters> ApplyLocationAsync(
        BarberSearchFilters filters,
        CancellationToken cancellationToken)
    {
        IsLocating = true;

        try
        {
            var position = await LocateOnceAsync(cancellationToken);

            return position is { } located
                ? filters with
                {
                    Latitude = located.Latitude,
                    Longitude = located.Longitude,
                }
                : filters;
        }
        finally
        {
            IsLocating = false;
        }
    }

    /// <summary>
    /// Читает геопозицию один раз на экран и возвращает координаты, если они есть.
    /// </summary>
    /// <remarks>
    /// Общий шаг сортировки «сначала ближайшие» и автоподстановки города: диалог разрешения
    /// и чтение GPS выполняются один раз, а второй потребитель берёт уже готовый результат.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Координаты либо <c>null</c>.</returns>
    private async Task<GeoPosition?> LocateOnceAsync(CancellationToken cancellationToken)
    {
        if (_locationAttempted)
        {
            return _position;
        }

        // Чтение в полёте одно на экран: второй потребитель ждёт то же самое, а не открывает
        // второе разрешение. После завершения поле очищается, чтобы отменённая попытка не
        // стала вечным отказом для следующей.
        var read = _locationRead ??= _locationService.GetPositionAsync(cancellationToken);

        try
        {
            var result = await read;

            _position = result.Position;
            _locationStatus = result.Status;
            _locationAttempted = true;
        }
        finally
        {
            _locationRead = null;
        }

        return _position;
    }

    /// <summary>
    /// Запускает автоподстановку города один раз за жизнь экрана.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task FillCityFromLocationAsync(CancellationToken cancellationToken)
    {
        if (_cityFillStarted)
        {
            return;
        }

        _cityFillStarted = true;

        await ResolveCityAsync(cancellationToken);
    }

    /// <summary>
    /// Определяет город по геопозиции, а при любом отказе подставляет город по умолчанию.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Отказ разрешения, отсутствие GPS, таймаут геокодера и пустой ответ платформы — всё
    /// это один исход для человека: поле получает «Москву». Поэтому причины не различаются,
    /// в отличие от подсказки о сортировке, где отказ и недоступность объясняются по-разному.
    /// </para>
    /// <para>
    /// Подстановка не трогает город, который человек уже ввёл или выбрал из подсказок:
    /// она заменяет только пустое поле и собственный прошлый результат.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task ResolveCityAsync(CancellationToken cancellationToken)
    {
        IsCityLocating = true;

        try
        {
            var position = await LocateOnceAsync(cancellationToken);
            var city = position is { } located
                ? CityName.Normalize(await _cityLocator.GetCityAsync(located, cancellationToken))
                : null;

            ApplyAutomaticCity(city ?? DefaultCity);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран ушёл до ответа: подставлять город в ушедшую форму не нужно.
        }
        catch (Exception)
        {
            // Геокодер — подсказка поля, а не ответ API: любой сбой даёт город по умолчанию.
            ApplyAutomaticCity(DefaultCity);
        }
        finally
        {
            IsCityLocating = false;
        }
    }

    /// <summary>
    /// Подставляет автоматический город, не перетирая введённый человеком.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Собственный прошлый результат запоминается в <c>_automaticCity</c>: повтор чтения
    /// геопозиции после «Повторить» имеет право заменить «Москву» по умолчанию настоящим
    /// городом, но не набранный вручную текст.
    /// </para>
    /// <para>
    /// Подсказки на программную подстановку не запрашиваются: <c>OnCityChanged</c> увидел бы
    /// новый текст как ввод и открыл бы список прямо при запуске вкладки.
    /// </para>
    /// </remarks>
    /// <param name="city">Город от геокодера или город по умолчанию.</param>
    private void ApplyAutomaticCity(string city)
    {
        if (!string.IsNullOrWhiteSpace(City)
            && !string.Equals(City, _automaticCity, StringComparison.Ordinal))
        {
            return;
        }

        _suppressCitySuggestions = true;

        try
        {
            City = city;
        }
        finally
        {
            _suppressCitySuggestions = false;
        }

        _automaticCity = city;
    }

    /// <summary>
    /// Показывает или скрывает подсказку о недоступной геопозиции.
    /// </summary>
    private void UpdateLocationHint()
    {
        LocationHint = !_locationAttempted || _position is not null
            ? null
            : _locationStatus == LocationStatus.Denied
                ? LocationDeniedText
                : LocationUnavailableText;
    }

    /// <summary>
    /// Повторяет загрузку справочников после ошибки.
    /// </summary>
    /// <remarks>
    /// «Повторить» значит «повторить сейчас»: цикл справочников останавливается приватно
    /// (публичный <see cref="StopAutoRetry"/> ещё и пометил бы страницу скрытой), оба
    /// справочника или только упавший читаются без паузы, а цикл запускается заново только
    /// если новый сбой снова повторяемый. Отдельная команда, а не повторный
    /// <see cref="InitializeAsync"/>: пока идёт повтор, селекты показывают «Загрузка…», а не
    /// старую ошибку.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RetryCatalogsAsync(CancellationToken cancellationToken)
    {
        _isInitialized = true;

        StopCatalogsAutoRetryLoop();

        await LoadCatalogsAsync(silent: false, cancellationToken);

        TryStartCatalogsAutoRetry();
    }

    /// <summary>
    /// Читает справочник специализаций через ридер, если он подключён, иначе напрямую из API.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>
    /// Справочник и признак, пришёл ли он из кэша; без ридера признак всегда <c>false</c>.
    /// </returns>
    private Task<OfflineResult<IReadOnlyList<SpecializationResponse>>> ReadSpecializationsAsync(
        CancellationToken cancellationToken) =>
        _offline is null
            ? FetchSpecializationsAsync(cancellationToken)
            : _offline.ReadAsync(
                CacheKeys.Public(CacheKeys.Specializations),
                ct => _api.GetSpecializationsAsync(ct),
                CacheDurations.Catalog,
                cancellationToken);

    /// <summary>
    /// Запрашивает справочник специализаций из сети как раньше — без ридера.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Свежий справочник без пометки кэша.</returns>
    private async Task<OfflineResult<IReadOnlyList<SpecializationResponse>>> FetchSpecializationsAsync(
        CancellationToken cancellationToken)
    {
        var specializations = await _api.GetSpecializationsAsync(cancellationToken);

        return new OfflineResult<IReadOnlyList<SpecializationResponse>>(
            specializations,
            false,
            null);
    }

    /// <summary>
    /// Читает справочник услуг через ридер, если он подключён, иначе напрямую из API.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>
    /// Справочник и признак, пришёл ли он из кэша; без ридера признак всегда <c>false</c>.
    /// </returns>
    private Task<OfflineResult<IReadOnlyList<HairServiceResponse>>> ReadHairServicesAsync(
        CancellationToken cancellationToken) =>
        _offline is null
            ? FetchHairServicesAsync(cancellationToken)
            : _offline.ReadAsync(
                CacheKeys.Public(CacheKeys.HairServices),
                ct => _api.GetHairServicesAsync(ct),
                CacheDurations.Catalog,
                cancellationToken);

    /// <summary>
    /// Запрашивает справочник услуг из сети как раньше — без ридера.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Свежий справочник без пометки кэша.</returns>
    private async Task<OfflineResult<IReadOnlyList<HairServiceResponse>>> FetchHairServicesAsync(
        CancellationToken cancellationToken)
    {
        var hairServices = await _api.GetHairServicesAsync(cancellationToken);

        return new OfflineResult<IReadOnlyList<HairServiceResponse>>(
            hairServices,
            false,
            null);
    }

    /// <summary>
    /// Грузит справочники — оба или только ту часть, которая упала в прошлый раз.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ошибка справочника не блокирует поиск: город, дата, время и тип заведения работают
    /// и без него, поэтому экран показывает текст ошибки с «Повторить», а не отказ всей
    /// формы. Каждая часть сводится классификатором отдельно: частичный успех сохраняется,
    /// и повтор запрашивает только упавшую часть, а не оба справочника заново.
    /// </para>
    /// <para>
    /// Тихий режим — попытка второго цикла: причина ошибки и уже загруженные справочники
    /// остаются на экране до ответа, иначе каждая пауза между попытками мигала бы формой.
    /// Успех очищает ошибку и снимок, неудача оставляет всё как было и возвращает вид сбоя.
    /// </para>
    /// <para>
    /// <c>429</c> в справочниках окончателен: лимитер просит сбавить темп, и повтор лишь
    /// повторил бы отказ, поэтому для этого чтения он не повторяется, а его текст остаётся.
    /// </para>
    /// </remarks>
    /// <param name="silent">Тихая попытка цикла: не очищать ошибку и загруженное до ответа.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему второй цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadCatalogsAsync(
        bool silent,
        CancellationToken cancellationToken)
    {
        var needsSpecializations = _catalogsNeedsSpecializations;
        var needsHairServices = _catalogsNeedsHairServices;

        if (!needsSpecializations && !needsHairServices)
        {
            return ApiFailureKind.None;
        }

        if (!silent)
        {
            IsCatalogsLoading = true;
            CatalogsErrorText = null;

            if (needsSpecializations && needsHairServices)
            {
                ShowCatalogPlaceholders();
            }
            else if (needsSpecializations)
            {
                ShowSpecializationPlaceholder();
            }
            else
            {
                ShowHairServicePlaceholder();
            }
        }

        // Оба запроса уходят параллельно, как и раньше; ждём их по очереди, чтобы сбой одной
        // части не отменял уже полученный ответ другой.
        var specializationsTask = needsSpecializations
            ? ReadSpecializationsAsync(cancellationToken)
            : null;
        var hairServicesTask = needsHairServices
            ? ReadHairServicesAsync(cancellationToken)
            : null;

        IReadOnlyList<SpecializationResponse>? specializations = null;
        DateTimeOffset? specializationsCachedAt = null;
        IReadOnlyList<HairServiceResponse>? hairServices = null;
        DateTimeOffset? hairServicesCachedAt = null;
        var specializationsFailure = ApiFailureKind.None;
        var hairServicesFailure = ApiFailureKind.None;
        var rateLimited = false;

        if (specializationsTask is not null)
        {
            try
            {
                var result = await specializationsTask;
                specializations = result.Value;
                specializationsCachedAt = result.FromCache ? result.SavedAt : null;
            }
            catch (Exception exception)
            {
                specializationsFailure = ClassifyCatalogsFailure(exception, cancellationToken);
                rateLimited |= IsRateLimited(exception);
            }
        }

        if (hairServicesTask is not null)
        {
            try
            {
                var result = await hairServicesTask;
                hairServices = result.Value;
                hairServicesCachedAt = result.FromCache ? result.SavedAt : null;
            }
            catch (Exception exception)
            {
                hairServicesFailure = ClassifyCatalogsFailure(exception, cancellationToken);
                rateLimited |= IsRateLimited(exception);
            }
        }

        if (specializations is not null)
        {
            ApplySpecializations(specializations, specializationsCachedAt);
            _catalogsNeedsSpecializations = false;
        }

        if (hairServices is not null)
        {
            ApplyHairServices(hairServices, hairServicesCachedAt);
            _catalogsNeedsHairServices = false;
        }

        var kind = WorstCatalogsFailure(specializationsFailure, hairServicesFailure);

        if (kind != ApiFailureKind.None)
        {
            CatalogsErrorText = rateLimited
                ? RateLimitText
                : kind == ApiFailureKind.Transport
                    ? NetworkText
                    : CatalogsLoadFailedText;
            _catalogsFailureKind = kind;
        }
        else if (!_catalogsNeedsSpecializations && !_catalogsNeedsHairServices)
        {
            CatalogsErrorText = null;
            _catalogsFailureKind = ApiFailureKind.None;
        }

        if (!silent)
        {
            IsCatalogsLoading = false;

            // У упавшей части вместо «Загрузка…» возвращается «Любая …»: селект не должен
            // обещать загрузку, которой уже не будет. Удавшаяся часть свои значения сохранила.
            if (_catalogsNeedsSpecializations)
            {
                ShowSpecializationPlaceholder();
            }

            if (_catalogsNeedsHairServices)
            {
                ShowHairServicePlaceholder();
            }

            if (kind == ApiFailureKind.None
                && (_catalogsNeedsSpecializations || _catalogsNeedsHairServices))
            {
                // Экран закрыли до ответа: следующий показ начнёт загрузку заново.
                _isInitialized = false;
            }
        }

        NotifyCatalogOptionsChanged();

        // Оба справочника на месте — восстановление снимка можно довести до конца: применить
        // id и выполнить свой единственный поиск. Сюда попадают все три пути загрузки:
        // первый показ вкладки, «Повторить» и тихий цикл, поэтому восстановление не зависит
        // от того, каким из них справочники в итоге пришли.
        if (kind == ApiFailureKind.None)
        {
            await CompleteSavedSearchRestoreAsync(cancellationToken);
        }

        return kind;
    }

    /// <summary>
    /// Запускает второй цикл, если страница видна, сбой повторяемый и есть что повторять.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Снимок — какие из двух справочников упали: удавшаяся часть не запрашивается заново.
    /// «Видна» — сигнал страницы, а не следствие нажатия: повтор запускается и из завершения
    /// загрузки, но только пока страница видна.
    /// </para>
    /// <para>
    /// <c>429</c> сюда не попадает: <see cref="ClassifyCatalogsFailure"/> сделал его
    /// окончательным, поэтому <see cref="_catalogsFailureKind"/> не повторяемый и цикл не
    /// стартует, а текст «Слишком много запросов…» остаётся на экране.
    /// </para>
    /// </remarks>
    private void TryStartCatalogsAutoRetry()
    {
        if (!_isPageVisible
            || IsCatalogsLoading
            || !HasCatalogsError
            || !_catalogsFailureKind.IsRetryable()
            || (!_catalogsNeedsSpecializations && !_catalogsNeedsHairServices))
        {
            return;
        }

        _catalogsAutoRetry.Start(cancellationToken =>
            LoadCatalogsAsync(silent: true, cancellationToken));
    }

    /// <summary>
    /// Останавливает второй цикл, не трогая признак «страница видна».
    /// </summary>
    /// <remarks>
    /// Нужен кнопке «Повторить» в блоке справочников: она останавливает фон, но страница
    /// остаётся видимой, и после ответа цикл имеет право запуститься снова. Публичный
    /// <see cref="StopAutoRetry"/> дополнительно пометил бы страницу скрытой.
    /// </remarks>
    private void StopCatalogsAutoRetryLoop() => _catalogsAutoRetry.Stop();

    /// <summary>
    /// Переключает строку «Пробуем снова…» справочников вслед за состоянием второго цикла.
    /// </summary>
    private void OnCatalogsAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsCatalogsAutoRetrying = _catalogsAutoRetry.IsRunning;

    /// <summary>
    /// Сводит сбой одного справочника к виду, по которому решает второй цикл.
    /// </summary>
    /// <remarks>
    /// <c>429</c> — единственное отклонение от классификатора: лимитер просит сбавить темп, а
    /// не сообщает о временном сбое, и повтор лишь повторил бы отказ. Для справочников он
    /// поэтому окончателен, а его текст («Слишком много запросов…») остаётся на экране.
    /// </remarks>
    private static ApiFailureKind ClassifyCatalogsFailure(
        Exception exception,
        CancellationToken cancellationToken) =>
        IsRateLimited(exception)
            ? ApiFailureKind.Terminal
            : ApiFailureClassifier.Classify(exception, cancellationToken);

    /// <summary>
    /// Ответил ли сервер просьбой сбавить темп.
    /// </summary>
    private static bool IsRateLimited(Exception exception) =>
        exception is BarberSearchApiException { StatusCode: HttpStatusCode.TooManyRequests };

    /// <summary>
    /// Вид сбоя попытки по двум справочникам: худший из двух.
    /// </summary>
    /// <remarks>
    /// Окончательный отказ важнее остальных: повторять его бессмысленно, и цикл должен
    /// остановиться, даже если вторая часть упала повторяемо. Иначе «транспорт» одной части
    /// прятал бы 404 другой, и цикл крутился бы на отказе, который не изменится.
    /// </remarks>
    private static ApiFailureKind WorstCatalogsFailure(
        ApiFailureKind specializations,
        ApiFailureKind hairServices)
    {
        if (specializations == ApiFailureKind.Terminal || hairServices == ApiFailureKind.Terminal)
        {
            return ApiFailureKind.Terminal;
        }

        if (specializations == ApiFailureKind.Transport || hairServices == ApiFailureKind.Transport)
        {
            return ApiFailureKind.Transport;
        }

        return specializations == ApiFailureKind.None && hairServices == ApiFailureKind.None
            ? ApiFailureKind.None
            : ApiFailureKind.RetryableServer;
    }

    /// <summary>
    /// Раскладывает загруженные специализации по категориям и ставит «любой» выбор.
    /// </summary>
    /// <remarks>
    /// Справочник сохраняется целиком: он задаёт заголовки и порядок групп услуг. Группы
    /// пересобираются здесь же, потому что специализации могли прийти после услуг — порядок
    /// ответов у параллельных запросов не определён.
    /// </remarks>
    /// <param name="specializations">Загруженный справочник специализаций.</param>
    /// <param name="cachedAt">
    /// Момент сохранения, если справочник пришёл из кэша; <c>null</c> — свежий ответ сети.
    /// </param>
    private void ApplySpecializations(
        IReadOnlyList<SpecializationResponse> specializations,
        DateTimeOffset? cachedAt)
    {
        _specializations = specializations;
        _specializationsCachedAt = specializations.Count > 0 ? cachedAt : null;

        SpecializationGroups.Clear();

        foreach (var group in SearchSpecializationGroups.Build(specializations))
        {
            SpecializationGroups.Add(group);
        }

        _anySpecializationOption = SearchCatalogOption.Any(AnySpecializationText);
        SelectedSpecialization = _anySpecializationOption;

        OnPropertyChanged(nameof(ShowSpecializationPicker));

        RebuildHairServiceGroups();
        UpdateOfflineNotice();
    }

    /// <summary>
    /// Раскладывает загруженные услуги по специализациям и сбрасывает выбор на «Любую услугу».
    /// </summary>
    /// <remarks>
    /// Загрузка справочника — это новый каталог: выбранная услуга могла в нём исчезнуть, как и
    /// её специализация, поэтому выбор возвращается к «Любой услуге». Пункт «Любая услуга»
    /// создаётся заново уже с настоящим текстом: до ответа на его месте стояло «Загрузка…».
    /// </remarks>
    /// <param name="hairServices">Загруженный справочник услуг.</param>
    /// <param name="cachedAt">
    /// Момент сохранения, если справочник пришёл из кэша; <c>null</c> — свежий ответ сети.
    /// </param>
    private void ApplyHairServices(
        IReadOnlyList<HairServiceResponse> hairServices,
        DateTimeOffset? cachedAt)
    {
        _hairServices = hairServices;
        _hairServicesCachedAt = hairServices.Count > 0 ? cachedAt : null;

        RebuildHairServiceGroups();

        _anyHairServiceOption = SearchCatalogOption.Any(AnyServiceText);
        SelectedHairService = _anyHairServiceOption;
        UpdateOfflineNotice();
    }

    /// <summary>
    /// Пересобирает группы услуг под текущую специализацию.
    /// </summary>
    /// <remarks>
    /// Раскладку делает чистая <see cref="SearchServiceGroups.Build"/>: она не меняет
    /// загруженные справочники, поэтому смена специализации — это повторная раскладка того же
    /// ответа API, без запроса в сеть.
    /// </remarks>
    private void RebuildHairServiceGroups()
    {
        var groups = SearchServiceGroups.Build(
            _hairServices,
            _specializations,
            SelectedSpecialization?.Id,
            Loc.T("Прочие услуги"));

        HairServiceGroups.Clear();

        foreach (var group in groups)
        {
            HairServiceGroups.Add(group);
        }

        OnPropertyChanged(nameof(ShowHairServicePicker));
    }

    /// <summary>
    /// Показывает в обоих селектах «Загрузка…» или «Любая …», пока данных справочников нет.
    /// </summary>
    private void ShowCatalogPlaceholders()
    {
        ShowSpecializationPlaceholder();
        ShowHairServicePlaceholder();
    }

    /// <summary>
    /// Показывает заглушку поля специализаций.
    /// </summary>
    /// <remarks>
    /// Группы очищаются: до ответа показывать нечего, а «Любая специализация» остаётся
    /// выбранной — она вне групп и не даёт фильтру специализации уйти в запрос.
    /// </remarks>
    private void ShowSpecializationPlaceholder()
    {
        SpecializationGroups.Clear();
        _anySpecializationOption = SearchCatalogOption.Any(
            IsCatalogsLoading ? LoadingText : AnySpecializationText);
        SelectedSpecialization = _anySpecializationOption;

        OnPropertyChanged(nameof(ShowSpecializationPicker));
    }

    /// <summary>
    /// Показывает заглушку селекта услуг.
    /// </summary>
    /// <remarks>
    /// Группы очищаются: до ответа показывать нечего, а «Любая услуга» остаётся выбранной —
    /// она вне групп и не даёт фильтру услуги уйти в запрос.
    /// </remarks>
    private void ShowHairServicePlaceholder()
    {
        HairServiceGroups.Clear();
        _anyHairServiceOption = SearchCatalogOption.Any(
            IsCatalogsLoading ? LoadingText : AnyServiceText);
        SelectedHairService = _anyHairServiceOption;

        OnPropertyChanged(nameof(ShowHairServicePicker));
    }

    /// <summary>
    /// Заполняет список типов заведения: «Любой тип» первым, дальше четыре формата веба.
    /// </summary>
    /// <remarks>
    /// Список локальный и создаётся сразу, поэтому поле не ждёт справочников и не гаснет при
    /// их ошибке. Выбор по умолчанию — «Любой тип»: фильтра нет, параметр <c>salonType</c> не
    /// отправляется.
    /// </remarks>
    private void FillSalonTypes()
    {
        foreach (var option in SearchSalonTypeOption.CreateAll())
        {
            SalonTypeOptions.Add(option);
        }

        SelectedSalonTypeOption = SalonTypeOptions[0];
    }

    /// <summary>
    /// Пересчитывает границы календаря, если сменился день устройства.
    /// </summary>
    /// <remarks>
    /// Выбранная дата остаётся выбранной, пока попадает в горизонт; иначе — «Любая дата»
    /// вместе со временем: время без дня не фильтрует. Смена дня сдвигает обе границы,
    /// поэтому приложение, провисевшее в фоне, не предложит вчерашний день и не отрежет новый.
    /// </remarks>
    private void RefreshDateBounds()
    {
        var today = DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);

        // Сначала снимаем фильтр, выпавший из горизонта: иначе смена MinimumDate
        // заставит DatePicker самому подставить новую границу и фильтр включится снова.
        // Проверка стоит до выхода по тому же дню: InitializeAsync зовут при каждом показе
        // вкладки, и дата, выставленная в обход календаря, не должна пережить этот показ.
        if (SelectedDate is { } selected
            && (DateOnly.FromDateTime(selected) < today
                || DateOnly.FromDateTime(selected) > today.AddDays(DateHorizonDays)))
        {
            SelectedTime = null;
            SelectedDate = null;
        }

        if (today == _dateBoundsToday)
        {
            return;
        }

        _dateBoundsToday = today;

        MinimumDate = today.ToDateTime(TimeOnly.MinValue);
        MaximumDate = today.AddDays(DateHorizonDays).ToDateTime(TimeOnly.MinValue);

        OnPropertyChanged(nameof(MinimumDate));
        OnPropertyChanged(nameof(MaximumDate));
    }

    /// <summary>
    /// Собирает фильтры из текущего выбора; пустые значения уходят как «фильтра нет».
    /// </summary>
    private BarberSearchFilters BuildFilters() => new()
    {
        City = City.Trim(),
        Date = SelectedDate is { } date ? DateOnly.FromDateTime(date) : null,
        Time = SelectedTime is { } time ? TimeOnly.FromTimeSpan(time) : null,
        SpecializationId = SelectedSpecialization?.Id,
        HairServiceId = SelectedHairService?.Id,
        AdditionalService = AdditionalService.Trim(),
        SalonType = SelectedSalonTypeOption?.Type,
    };

    /// <summary>
    /// Ключ кэша выдачи поиска: одна сохранённая выдача на один набор фильтров.
    /// </summary>
    /// <remarks>
    /// <para>
    /// В ключ входят все параметры, от которых зависит ответ: город, дата, время, специализация,
    /// услуга, дополнительная услуга, тип заведения, координаты и размер страницы. Порядок полей
    /// фиксирован, числа и даты записаны в инвариантной культуре, строки экранированы: иначе
    /// разделитель полей склеил бы два разных запроса в один ключ. Языка в фильтрах больше нет
    /// (<c>AGENT.md</c> §5), поэтому и поля для него нет.
    /// </para>
    /// <para>
    /// Экран читает только первую страницу, поэтому курсора в ключе нет. Размер страницы в
    /// текущем вызове не передаётся, но параметр оставлен, чтобы ключ не разошёлся, если экран
    /// начнёт задавать его явно.
    /// </para>
    /// </remarks>
    /// <param name="filters">Фильтры отправленного запроса.</param>
    /// <param name="pageSize">Размер страницы; <c>null</c> — серверный по умолчанию.</param>
    /// <returns>Ключ вида <c>public:search:…</c>.</returns>
    internal static string SearchResultsCacheKey(BarberSearchFilters filters, int? pageSize = null)
    {
        ArgumentNullException.ThrowIfNull(filters);

        var query = string.Join(
            '&',
            string.Concat("city=", Uri.EscapeDataString(filters.City)),
            string.Concat(
                "date=",
                filters.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty),
            string.Concat(
                "time=",
                filters.Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty),
            string.Concat(
                "specializationId=",
                filters.SpecializationId?.ToString("D", CultureInfo.InvariantCulture) ?? string.Empty),
            string.Concat(
                "hairServiceId=",
                filters.HairServiceId?.ToString("D", CultureInfo.InvariantCulture) ?? string.Empty),
            string.Concat(
                "additionalService=",
                Uri.EscapeDataString(filters.AdditionalService)),
            string.Concat(
                "salonType=",
                filters.SalonType?.ToString() ?? string.Empty),
            string.Concat(
                "latitude=",
                filters.Latitude?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty),
            string.Concat(
                "longitude=",
                filters.Longitude?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty),
            string.Concat(
                "pageSize=",
                pageSize?.ToString(CultureInfo.InvariantCulture) ?? string.Empty));

        return CacheKeys.Public(string.Concat("search:", query));
    }

    /// <summary>
    /// Снимок отправленного запроса: те же фильтры и координаты плюс момент отправки по UTC.
    /// </summary>
    /// <param name="filters">Фильтры, с которыми запрос ушёл в сеть.</param>
    /// <returns>Снимок для хранилища.</returns>
    private SavedSearch ToSavedSearch(BarberSearchFilters filters) => new()
    {
        City = filters.City,
        Date = filters.Date,
        Time = filters.Time,
        SpecializationId = filters.SpecializationId,
        HairServiceId = filters.HairServiceId,
        AdditionalService = filters.AdditionalService,
        SalonType = filters.SalonType,
        Latitude = filters.Latitude,
        Longitude = filters.Longitude,
        SavedAt = _timeProvider.GetUtcNow(),
    };

    /// <summary>
    /// Заданы ли фильтры, кроме города, даты и времени: специализация, услуга, доп. услуга,
    /// тип заведения.
    /// </summary>
    private static bool HasChoiceFilters(BarberSearchFilters filters) =>
        filters.SpecializationId is not null
        || filters.HairServiceId is not null
        || !string.IsNullOrWhiteSpace(filters.AdditionalService)
        || filters.SalonType is not null;

    /// <summary>
    /// Сообщает об изменении списка выдачи и зависящих от него подсказок.
    /// </summary>
    private void NotifyResultsChanged()
    {
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(HasEmptyTitle));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyDescription));
        OnPropertyChanged(nameof(ShowResultsCount));
        OnPropertyChanged(nameof(ResultsCountText));
        OnPropertyChanged(nameof(ShowNearbySort));
    }

    /// <summary>
    /// Сообщает об изменении видимости и доступности селектов справочников.
    /// </summary>
    private void NotifyCatalogOptionsChanged()
    {
        OnPropertyChanged(nameof(IsCatalogsEnabled));
        OnPropertyChanged(nameof(ShowSpecializationPicker));
        OnPropertyChanged(nameof(ShowHairServicePicker));
    }

    /// <summary>
    /// Пересчитывает пометку о сохранённых данных по тому, что сейчас показано.
    /// </summary>
    /// <remarks>
    /// В пометку идёт самый ранний момент сохранения среди показанных кэшированных частей,
    /// чтобы человек видел срок самых старых данных, а не случайной из них. Свежая часть своего
    /// момента не даёт; когда кэшированных данных на экране не осталось, пометка снимается.
    /// Вспомогательное чтение аккаунта в расчёт не входит: оно не показывает пользователю
    /// никаких кэшированных данных, а лишь скрывает собственную карточку.
    /// </remarks>
    private void UpdateOfflineNotice()
    {
        var earliest = Earliest(
            _specializationsCachedAt,
            _hairServicesCachedAt,
            _searchResultsCachedAt);

        if (earliest == _offlineSavedAt)
        {
            return;
        }

        _offlineSavedAt = earliest;

        OnPropertyChanged(nameof(OfflineNotice));
        OnPropertyChanged(nameof(HasOfflineNotice));
    }

    /// <summary>
    /// Самый ранний из заданных моментов сохранения.
    /// </summary>
    /// <param name="moments">Моменты сохранения показанных кэшированных частей.</param>
    /// <returns>Самый ранний момент либо <c>null</c>, если моментов нет.</returns>
    private static DateTimeOffset? Earliest(params DateTimeOffset?[] moments)
    {
        DateTimeOffset? earliest = null;

        foreach (var moment in moments)
        {
            if (moment is { } value
                && (earliest is not { } current || value < current))
            {
                earliest = value;
            }
        }

        return earliest;
    }

    partial void OnIsCatalogsLoadingChanged(bool value) => NotifyCatalogOptionsChanged();

    /// <summary>
    /// Смена специализации сужает группы услуг и сбрасывает ставшую чужой услугу.
    /// </summary>
    /// <remarks>
    /// Поведение веба (<c>handleSpecializationChange</c> в
    /// <c>frontend/src/components/home/search-form.tsx</c>): у услуги ровно одна специализация,
    /// поэтому после смены специализации выбранная услуга может из списка выпасть. Такой выбор
    /// сбрасывается на «Любую услугу», иначе на сервер ушла бы противоречивая пара фильтров.
    /// Возврат к «Любой специализации» ничего не сбрасывает: прежний выбор снова допустим.
    /// </remarks>
    /// <param name="value">Новый пункт фильтра специализаций; <c>null</c> — «любая».</param>
    partial void OnSelectedSpecializationChanged(SearchCatalogOption? value)
    {
        RebuildHairServiceGroups();

        if (value?.Id is { } specializationId
            && SelectedHairService?.SpecializationId is { } serviceSpecializationId
            && serviceSpecializationId != specializationId)
        {
            SelectedHairService = _anyHairServiceOption;
        }
    }

    /// <summary>
    /// Каждый символ города запускает подсказки; паузу и отмену держит секция.
    /// </summary>
    /// <remarks>
    /// Задача намеренно не ожидается: ввод не должен ждать ни паузы, ни сети. Ошибки внутри
    /// секции пойманы, поэтому бросить здесь нечего.
    /// </remarks>
    partial void OnCityChanged(string value)
    {
        if (_suppressCitySuggestions)
        {
            return;
        }

        _ = CitySuggestions.QueryAsync(value);
    }
}
