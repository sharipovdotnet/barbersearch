using System.Collections.ObjectModel;
using System.Net;
using System.Runtime.ExceptionServices;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Bookings;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Экран «Записи»: предстоящие визиты и история, отмена, перенос и отзыв.
/// </summary>
/// <remarks>
/// <para>
/// Два независимых списка (<c>upcoming</c> и <c>past</c>) с собственными курсорами и
/// состоянием: переключение вкладок внутри экрана ничего не перезапрашивает, а история
/// грузится лениво при первом открытии. Строки приходят без имён, поэтому имя мастера,
/// услуга, салон и пояс догружаются публичной карточкой и кэшируются на жизнь ViewModel.
/// </para>
/// <para>
/// Список обновляется сам раз в 30 секунд, пока вкладка видна: <see cref="AutoRefreshAsync"/>
/// вызывает таймер страницы и перечитывает первую страницу молча, не показывая индикатор.
/// Свайп, появление вкладки и действия тоже обновляют список; отдельной кнопки «Обновить»
/// нет. Обратный отсчёт считает другой таймер страницы, а не сеть. Решение записано в
/// <c>mobile/AGENT.md</c> §5.
/// </para>
/// <para>
/// Ошибка первой страницы, пока вкладка видна, тоже повторяется сама: сеть, <c>5xx</c> и
/// таймаут клиента уходят в цикл с нарастающей паузой, а под причиной видна строка «Пробуем
/// снова…». «Повторить» остаётся и означает «повторить сейчас»: останавливает цикл, читает
/// без паузы и запускает его снова, только если сбой опять повторяемый. Тридцатисекундное
/// обновление в этот цикл не входит и живёт своей жизнью. Сбой <c>/me</c> повторяется тем же
/// циклом: без пользователя список не начинается, поэтому на холодном старте без сети цикл
/// обязан повторить именно чтение пользователя, а не страницу.
/// </para>
/// <para>
/// У догрузки следующей страницы свой, второй цикл: его снимок — активная вкладка и её
/// <c>NextCursor</c> на момент сбоя. Тихая попытка повторяет именно упавший запрос, а не
/// собирает новый из текущего экрана: пока видна ошибка, человек может переключить вкладку
/// или долистать, и эти правки не имеют права уйти в сеть. Успех стирает ошибку, неудача
/// оставляет строки, причину и курсор как были.
/// </para>
/// <para>
/// Ошибки показываются по статусу и публичным кодам, никогда по английскому <c>detail</c>.
/// <c>401</c> гасит сессию и возвращает гейт входа; <c>429</c> и сеть — это разные тексты.
/// </para>
/// <para>
/// Чтение списка, карточек мастеров и <c>/me</c> идёт через <see cref="IOfflineReader"/>: для
/// каждой вкладки сохраняется снимок «строки + курсор следующей страницы», карточки — под
/// публичным ключом мастера. Без сети экран показывает последний снимок с пометкой
/// <see cref="OfflineNotice"/>, а догрузка следующей страницы остаётся онлайн-операцией.
/// Ридер необязателен: без него экран работает как раньше, без кэша.
/// </para>
/// <para>
/// Этап 4 добавляет оверлей офлайн-брони: заявка на создание показывается синтетической
/// карточкой с предварительной ценой, а перенос — ожидающим статусом на существующей
/// строке со старым подтверждённым временем. Серверные данные остаются основой: после
/// подтверждения карточка перечитывается и показывает цену и время сервера. Непрочитанные
/// квитанции подтверждённых броней показываются строкой результата и отмечаются
/// прочитанными только после показа или закрытия.
/// </para>
/// </remarks>
public sealed partial class BookingsViewModel : ObservableObject
{
    /// <summary>
    /// Размер страницы списка: совпадает с умолчанием сервера и веба.
    /// </summary>
    public const int PageSize = 20;

    private const int MaxParallelProfiles = 4;

    private static string LoadErrorText => Loc.T("Не удалось загрузить записи.");
    private static string LoadMoreErrorText => Loc.T("Не удалось загрузить ещё записи.");
    private static string NetworkErrorText => Loc.T(
        "Нет связи с сервером. Проверьте подключение и повторите попытку.");
    private static string TooManyRequestsText => Loc.T(
        "Слишком много запросов. Подождите минуту и повторите.");
    private static string CancelFailedText => Loc.T("Не удалось отменить запись.");

    /// <summary>
    /// Сноска под списком, когда часть карточек мастеров не загрузилась.
    /// </summary>
    public static string ProfilesWarningText => Loc.T(
        "Часть карточек мастеров не загрузилась — имена и адреса могут быть неполными.");

    private static string UpcomingEmptyTitle => Loc.T("Пока ни одной записи");
    private static string UpcomingEmptyDescription => Loc.T(
        "Выберите мастера, услугу и свободное время — запись появится здесь. "
        + "Прошлые визиты останутся в истории.");
    private static string HistoryEmptyTitle => Loc.T("История пока пуста");
    private static string HistoryEmptyDescription => Loc.T(
        "После визита здесь останется запись и можно будет оставить отзыв.");

    private readonly IBookingsApi _bookingsApi;
    private readonly IBarberSearchApi _barberApi;
    private readonly IAccountApi _accountApi;
    private readonly TokenSession _session;
    private readonly TimeProvider _timeProvider;
    private readonly IOfflineReader? _offline;
    private readonly IOutbox? _outbox;
    private readonly IOutboxSync? _outboxSync;
    private readonly IOutboxReceipts? _outboxReceipts;

    /// <summary>
    /// Непрочитанные квитанции подтверждённых броней; первая показывается строкой результата.
    /// </summary>
    /// <remarks>
    /// Экран не хранит квитанции в кэше этапа 1: они принадлежат владельцу и читаются у
    /// <see cref="IOutboxReceipts"/>. Список обновляется при появлении вкладки, загрузке и
    /// событиях очереди и delta; сбой чтения не ломает уже показанный список.
    /// </remarks>
    private readonly List<OutboxReceipt> _unseenReceipts = [];

    /// <summary>
    /// Квитанции, уже показанные или поглощённые видимой бронью в этой сессии экрана.
    /// </summary>
    /// <remarks>
    /// Нужны, чтобы неудачная <see cref="IOutboxReceipts.MarkSeenAsync"/> не возвращала ту же
    /// строку на каждом обновлении. Живут только в памяти и очищаются при смене аккаунта.
    /// </remarks>
    private readonly HashSet<Guid> _dismissedReceiptIds = [];

    /// <summary>
    /// Последний прочитанный снимок операций очереди: по нему строится pending-наложение строк.
    /// </summary>
    /// <remarks>
    /// Чтение очереди — best-effort и только в памяти экрана: подтверждённые данные остаются
    /// в кэше этапа 1, а неподтверждённые в него не пишутся.
    /// </remarks>
    private readonly List<OutboxOperation> _outboxOperations = [];

    /// <summary>
    /// Тихих перечитываний списка после события очереди идёт не больше одного одновременно.
    /// </summary>
    private bool _isOutboxRefreshRunning;

    /// <summary>
    /// Пока идёт перечитывание, пришло ещё одно событие: по его завершении нужен ещё один проход.
    /// </summary>
    private bool _isOutboxRefreshPending;

    /// <summary>
    /// Тихих перечитываний после события delta идёт не больше одного одновременно.
    /// </summary>
    /// <remarks>
    /// <see cref="AutoRefreshAsync"/> уже не начинает второе чтение поверх действия, свайпа,
    /// таймера и догрузки; этот флаг добавляет очередь для самих событий delta, чтобы два
    /// события подряд дали один отложенный проход, а не два параллельных запроса.
    /// </remarks>
    private bool _isSyncRefreshRunning;

    /// <summary>
    /// Пока идёт тихое перечитывание после события delta, пришло ещё одно событие: по его
    /// завершении нужен ещё один проход.
    /// </summary>
    private bool _isSyncRefreshPending;

    /// <summary>
    /// Кэш карточек мастеров: <c>null</c> — карточка не загрузилась, повторять запрос не нужно.
    /// </summary>
    private readonly Dictionary<Guid, BarberProfileResponse?> _profiles = [];

    /// <summary>
    /// Момент сохранения карточки, если она пришла из кэша; <c>null</c> — свежая или карточки нет.
    /// </summary>
    /// <remarks>
    /// Живёт рядом с <see cref="_profiles"/>: карточка запрашивается один раз за жизнь
    /// ViewModel, поэтому и её происхождение не меняется до сброса аккаунта. В пометку о кэше
    /// попадает только карточка, применённая к строке активной вкладки.
    /// </remarks>
    private readonly Dictionary<Guid, DateTimeOffset?> _profileSavedAt = [];

    private readonly BookingListState _upcoming;
    private readonly BookingListState _history;

    private Guid? _userId;

    /// <summary>
    /// Момент сохранения самых старых показанных данных, пришедших из кэша; <c>null</c> — свежие.
    /// </summary>
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Поколение сессии, при котором прочитан <see cref="_userId"/>; <c>null</c> — ещё не читали.
    /// Заполняется и очищается только вместе с <see cref="_userId"/>.
    /// </summary>
    private int? _userIdGeneration;

    /// <summary>
    /// Чтение <c>/me</c> уже идёт: второй параллельный запрос не нужен.
    /// </summary>
    private bool _isUserIdLoading;

    /// <summary>
    /// Вид последнего сбоя <c>/me</c>: по нему цикл решает, повторять ли чтение пользователя.
    /// </summary>
    /// <remarks>
    /// Без <c>userId</c> список не читается, поэтому ошибка страницы и ошибка пользователя
    /// живут раздельно: терминальный отказ <c>/me</c> не должен оживляться видом сбоя,
    /// оставшимся от прошлого чтения списка.
    /// </remarks>
    private ApiFailureKind _userIdFailureKind;

    private bool _isActionRunning;
    private bool _isAutoRefreshing;
    private BookingsTab _tab = BookingsTab.Upcoming;

    private readonly AutoRetryLoop _autoRetry;
    private readonly AutoRetryLoop _loadMoreAutoRetry;

    /// <summary>
    /// Вкладка упавшей догрузки: цикл повторяет именно её, даже если человек уже переключился.
    /// </summary>
    private BookingListState? _loadMoreRetryState;

    /// <summary>
    /// Курсор упавшей догрузки: повтор несёт его, а не текущий курсор вкладки.
    /// </summary>
    private string? _loadMoreRetryCursor;

    /// <summary>
    /// Пользователь, от имени которого ушла упавшая догрузка: повтор идёт с ним же.
    /// </summary>
    private Guid _loadMoreRetryUserId;

    /// <summary>
    /// Страница сейчас видна: цикл автоповтора работает только пока это так.
    /// </summary>
    private bool _isPageVisible;

    /// <summary>
    /// Создаёт экран записей.
    /// </summary>
    /// <param name="bookingsApi">Список, отмена и перенос.</param>
    /// <param name="barberApi">Публичная карточка мастера для имён и адресов.</param>
    /// <param name="accountApi">Текущий пользователь: без него список не сузить до своих.</param>
    /// <param name="session">Сессия — источник правды о входе.</param>
    /// <param name="timeProvider">Часы: отсчёт и правила действий проверяются без ожидания.</param>
    /// <param name="autoRetry">
    /// Цикл автоповтора первой страницы; <c>null</c> — собственный цикл с обычным расписанием.
    /// Параметр необязательный, чтобы существующие позиционные вызовы (DI и тесты) не менялись.
    /// </param>
    /// <param name="loadMoreAutoRetry">
    /// Цикл автоповтора догрузки следующей страницы, отдельный от цикла первой страницы;
    /// <c>null</c> — собственный цикл с обычным расписанием. Параметр необязательный и стоит
    /// последним, чтобы существующие позиционные вызовы (DI и тесты) не менялись.
    /// </param>
    /// <param name="offline">
    /// Ридер с локальным кэшем; <c>null</c> — экран работает как раньше, без кэша. Параметр
    /// необязательный и стоит последним, чтобы существующие позиционные вызовы (DI и тесты)
    /// не менялись.
    /// </param>
    /// <param name="outbox">
    /// Очередь исходящих операций; <c>null</c> — прежний прямой путь отмены через API. Параметр
    /// необязательный и стоит после параметров этапа 1, чтобы существующие позиционные вызовы
    /// (DI и тесты) не менялись.
    /// </param>
    /// <param name="outboxSync">
    /// Движок отправки очереди: свайп и тридцатисекундный таймер просят его проверить очередь.
    /// Необязательный параметр; без него таймеры и свайп работают как раньше.
    /// </param>
    /// <param name="receipts">
    /// Квитанции подтверждённых броней для строки результата; <c>null</c> — экран работает без
    /// них, как до этапа 4. Параметр необязательный и стоит последним, чтобы существующие
    /// позиционные вызовы (DI и тесты) не менялись.
    /// </param>
    public BookingsViewModel(
        IBookingsApi bookingsApi,
        IBarberSearchApi barberApi,
        IAccountApi accountApi,
        TokenSession session,
        TimeProvider timeProvider,
        AutoRetryLoop? autoRetry = null,
        AutoRetryLoop? loadMoreAutoRetry = null,
        IOfflineReader? offline = null,
        IOutbox? outbox = null,
        IOutboxSync? outboxSync = null,
        IOutboxReceipts? receipts = null)
    {
        ArgumentNullException.ThrowIfNull(bookingsApi);
        ArgumentNullException.ThrowIfNull(barberApi);
        ArgumentNullException.ThrowIfNull(accountApi);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _bookingsApi = bookingsApi;
        _barberApi = barberApi;
        _accountApi = accountApi;
        _session = session;
        _timeProvider = timeProvider;
        _offline = offline;
        _outbox = outbox;
        _outboxSync = outboxSync;
        _outboxReceipts = receipts;

        _autoRetry = autoRetry ?? new AutoRetryLoop();
        _autoRetry.StateChanged += OnAutoRetryStateChanged;

        _loadMoreAutoRetry = loadMoreAutoRetry ?? new AutoRetryLoop();
        _loadMoreAutoRetry.StateChanged += OnLoadMoreAutoRetryStateChanged;

        _upcoming = new BookingListState(BookingScope.Upcoming, UpcomingGroups);
        _history = new BookingListState(BookingScope.Past, HistoryGroups);
    }

    /// <summary>
    /// Запрос на перенос записи: страница открывает экран переноса.
    /// </summary>
    public event EventHandler<BookingListItem>? RescheduleRequested;

    /// <summary>
    /// Запрос на отзыв: страница открывает экран отзыва.
    /// </summary>
    public event EventHandler<BookingListItem>? ReviewRequested;

    /// <summary>
    /// Нажата «Войти» в гейте: страница уводит на вкладку «Профиль».
    /// </summary>
    public event EventHandler? SignInRequested;

    /// <summary>
    /// Нажата «Вернуться к поиску» или «Найти мастера»: страница уводит на поиск.
    /// </summary>
    public event EventHandler? SearchRequested;

    /// <summary>
    /// Нажата «Решить» у операции в статусе <c>Conflict</c>: страница открывает экран сравнения.
    /// </summary>
    /// <remarks>
    /// Core не знает маршрутов Shell, поэтому страница получает идентификатор операции и сама
    /// переходит на <c>sync-conflict?id=…</c>. Это относится к конфликтам отмены и отзыва;
    /// новые конфликты брони поднимают <see cref="BookingConflictRequested"/>, чтобы открыть
    /// отдельный экран выбора времени и цены.
    /// </remarks>
    public event EventHandler<Guid>? ResolveConflictRequested;

    /// <summary>
    /// Нажата «Решить» у конфликта создания или переноса брони: страница открывает
    /// <c>booking-conflict?id=…</c>.
    /// </summary>
    public event EventHandler<Guid>? BookingConflictRequested;

    /// <summary>
    /// Записи «Предстоящие», сгруппированные по месяцам.
    /// </summary>
    public ObservableCollection<BookingMonthGroup> UpcomingGroups { get; } = [];

    /// <summary>
    /// История визитов, сгруппированная по месяцам.
    /// </summary>
    public ObservableCollection<BookingMonthGroup> HistoryGroups { get; } = [];

    /// <summary>
    /// Список активной вкладки; при переключении меняет привязку одним уведомлением.
    /// </summary>
    public IEnumerable<BookingMonthGroup> ActiveGroups =>
        _tab == BookingsTab.Upcoming ? UpcomingGroups : HistoryGroups;

    /// <summary>
    /// Пользователь вошёл: показаны списки, а не гейт.
    /// </summary>
    [ObservableProperty]
    private bool _isSignedIn;

    /// <summary>
    /// Сессия умерла во время работы: гейт объясняет, что вход нужен заново.
    /// </summary>
    [ObservableProperty]
    private bool _isSessionExpired;

    /// <summary>
    /// Идёт обновление свайпом: <c>RefreshView</c> держит индикатор.
    /// </summary>
    [ObservableProperty]
    private bool _isRefreshing;

    /// <summary>
    /// Цикл сам повторяет первую страницу: под причиной ошибки видна строка «Пробуем снова…».
    /// </summary>
    /// <remarks>
    /// Состояние цикла, а не экрана: свойство переключается подпиской на
    /// <see cref="AutoRetryLoop.StateChanged"/> и ничего не решает само.
    /// </remarks>
    [ObservableProperty]
    private bool _isAutoRetrying;

    /// <summary>
    /// Цикл сам повторяет догрузку следующей страницы: в футере видна строка «Пробуем снова…».
    /// </summary>
    /// <remarks>
    /// Отдельно от <see cref="IsAutoRetrying"/>: это второй цикл, и его строка в футере не
    /// должна загораться от повтора первой страницы. Состояние цикла, а не экрана: свойство
    /// переключается подпиской на <see cref="AutoRetryLoop.StateChanged"/>.
    /// </remarks>
    [ObservableProperty]
    private bool _isLoadMoreAutoRetrying;

    /// <summary>
    /// Хотя бы одна карточка мастера не загрузилась: под списком сноска.
    /// </summary>
    [ObservableProperty]
    private bool _showProfilesWarning;

    /// <summary>
    /// Текст баннера об успешном действии; <c>null</c>, когда баннера нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnnouncementVisible))]
    private string? _announcement;

    /// <summary>
    /// Текст непрочитанной квитанции подтверждённой брони; <c>null</c>, когда результата нет.
    /// </summary>
    /// <remarks>
    /// Показывается одна квитанция за раз в порядке подтверждения: человек нажимает
    /// «Понятно», и только тогда она отмечается прочитанной. Строка не дублирует бронь,
    /// которая уже видна в списке: такую квитанцию экран поглощает и отмечает прочитанной.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReceipt))]
    private string? _receiptMessage;

    /// <summary>
    /// Видна ли вкладка «Предстоящие».
    /// </summary>
    public bool IsUpcomingSelected => _tab == BookingsTab.Upcoming;

    /// <summary>
    /// Видна ли вкладка «История».
    /// </summary>
    public bool IsHistorySelected => !IsUpcomingSelected;

    /// <summary>
    /// Показывать гейт входа вместо списка.
    /// </summary>
    public bool ShowGate => !IsSignedIn;

    /// <summary>
    /// Показывать индикатор первой загрузки активной вкладки.
    /// </summary>
    public bool ShowLoading => IsSignedIn && ActiveState.IsFirstLoading;

    /// <summary>
    /// Показывать ошибку первой страницы с кнопкой «Повторить».
    /// </summary>
    public bool ShowError => IsSignedIn && ActiveState.Error is not null;

    /// <summary>
    /// Причина ошибки второй строкой под заголовком.
    /// </summary>
    public string? ErrorMessage => ActiveState.Error;

    /// <summary>
    /// Показывать список: вошли, ошибки нет.
    /// </summary>
    public bool ShowList => IsSignedIn && !ShowError;

    /// <summary>
    /// Показывать пустое состояние; пока идёт первая загрузка — не показывать.
    /// </summary>
    /// <remarks>
    /// Иначе на каждом открытии вкладки пустое состояние мигало бы до ответа сервера.
    /// </remarks>
    public bool ShowEmptyState =>
        IsSignedIn
        && !ActiveState.IsFirstLoading
        && ActiveState.Error is null
        && ActiveState.HasLoaded
        && ActiveState.Groups.Count == 0;

    /// <summary>
    /// Заголовок пустого состояния активной вкладки.
    /// </summary>
    public string EmptyTitle => IsUpcomingSelected ? UpcomingEmptyTitle : HistoryEmptyTitle;

    /// <summary>
    /// Объяснение пустого состояния активной вкладки.
    /// </summary>
    public string EmptyDescription =>
        IsUpcomingSelected ? UpcomingEmptyDescription : HistoryEmptyDescription;

    /// <summary>
    /// Идёт догрузка следующей страницы.
    /// </summary>
    public bool IsLoadingMore => ActiveState.IsLoadingMore;

    /// <summary>
    /// Есть ли следующая страница.
    /// </summary>
    public bool CanLoadMore => ActiveState.NextCursor is not null;

    /// <summary>
    /// Ошибка догрузки: уже загруженные строки остаются, под списком «Повторить».
    /// </summary>
    public bool ShowLoadMoreError => ActiveState.LoadMoreError is not null;

    /// <summary>
    /// Виден ли баннер о результате действия.
    /// </summary>
    public bool IsAnnouncementVisible => !string.IsNullOrEmpty(Announcement);

    /// <summary>
    /// Видна ли строка непрочитанного результата подтверждённой брони.
    /// </summary>
    public bool HasReceipt => !string.IsNullOrEmpty(ReceiptMessage);

    /// <summary>
    /// Пометка о показанных сохранённых данных; <c>null</c>, когда на экране только свежие.
    /// </summary>
    /// <remarks>
    /// Берётся самая ранняя из дат сохранения показанных данных, пришедших из кэша: снимка
    /// активной вкладки и карточек мастеров её строк. Вкладка, скрытая сейчас, в расчёт не
    /// входит, как и <c>/me</c>: его человек не видит. Дата форматируется
    /// <see cref="OfflineText.Notice"/> в местном времени устройства.
    /// </remarks>
    public string? OfflineNotice => _offlineSavedAt is { } at ? OfflineText.Notice(at) : null;

    /// <summary>
    /// Показывать ли пометку о сохранённых данных над списком.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    private BookingListState ActiveState =>
        _tab == BookingsTab.Upcoming ? _upcoming : _history;

    /// <summary>
    /// Проверяет сессию и тихо обновляет активную вкладку.
    /// </summary>
    /// <remarks>
    /// Вызывается при каждом появлении страницы. <c>/me</c> спрашивается один раз за жизнь
    /// ViewModel: без сессии не делается ни одного запроса. Экран помнит поколение сессии, при
    /// котором прочитан пользователь, и при появлении сверяет его с текущим: расхождение значит,
    /// что аккаунт сменился, пока вкладка была скрыта, и строки прошлого пользователя
    /// забываются до любых запросов и до отрисовки списка. Новый пользователь затем читается
    /// обычным путём, поэтому <c>/me</c> по-прежнему один на идентичность. Первая загрузка
    /// вкладки показывает индикатор, повторная — оставляет строки до ответа.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _session.EnsureLoadedAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_userIdGeneration is { } loaded && loaded != _session.SessionGeneration)
        {
            ForgetAccountState();
        }

        if (!_session.IsAuthenticated)
        {
            ApplySignedOutState();
            return;
        }

        IsSignedIn = true;
        IsSessionExpired = false;

        await RefreshOutboxOverlayAsync(cancellationToken);

        if (_isActionRunning)
        {
            await RefreshReceiptsAsync(cancellationToken);

            return;
        }

        if (_userId is null && !await LoadUserIdAsync(cancellationToken))
        {
            await RefreshReceiptsAsync(cancellationToken);

            return;
        }

        var state = ActiveState;

        await LoadFirstPageAsync(
            state,
            state.HasLoaded ? FirstPageMode.Silent : FirstPageMode.Initial,
            cancellationToken);

        // Первая страница могла не загрузиться (сеть или 401): квитанции всё равно читаются,
        // чтобы подтверждённый фоном результат не потерялся за ошибкой списка.
        await RefreshReceiptsAsync(cancellationToken);
    }

    /// <summary>
    /// Сообщает, что вкладка видна, и запускает автоповтор ошибок первой страницы и догрузки.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Зовётся страницей при каждом появлении и каждом возврате из фона. Идемпотентен: без
    /// ошибки, при окончательном отказе или уже работающем цикле ничего не делает. Повтор
    /// не запускается и когда показан индикатор первой загрузки — два чтения одного списка
    /// одновременно не нужны.
    /// </para>
    /// <para>
    /// Оба цикла поднимаются одним сигналом видимости: у догрузки нет своего жизненного
    /// цикла, а второй подписки на окно быть не должно — она разошлась бы с этой в том, когда
    /// именно вкладка считается видимой. Каждый цикл сам решает по своему сбою, начинать ли
    /// попытку, поэтому лишний вызов ничего не стоит.
    /// </para>
    /// <para>
    /// Запуск и остановка обязаны идти из UI-потока: <see cref="AutoRetryLoop.StateChanged"/>
    /// синхронно меняет привязанные <see cref="IsAutoRetrying"/> и
    /// <see cref="IsLoadMoreAutoRetrying"/>. Поэтому метод зовут только из жизненного цикла
    /// страницы, а не из фонового <c>catch</c>.
    /// </para>
    /// </remarks>
    public void StartAutoRetry()
    {
        _isPageVisible = true;

        TryStartAutoRetry();
        TryStartLoadMoreAutoRetry();
    }

    /// <summary>
    /// Сообщает, что вкладка скрыта, и останавливает оба автоповтора.
    /// </summary>
    /// <remarks>
    /// Идемпотентен. Остановка отменяет паузу и запрос в полёте, а <see cref="IsAutoRetrying"/>
    /// и <see cref="IsLoadMoreAutoRetrying"/> сразу становятся <c>false</c>: скрытая вкладка
    /// не показывает работающий повтор и не ходит в сеть.
    /// </remarks>
    public void StopAutoRetry()
    {
        _isPageVisible = false;

        StopAutoRetryLoop();
        StopLoadMoreAutoRetryLoop();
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
    /// Завершается, когда цикл повтора догрузки останавливается: тесты ждут его вместо пауз.
    /// </summary>
    internal Task LoadMoreAutoRetryCompletion => _loadMoreAutoRetry.Completion;

    /// <summary>
    /// Цикл повтора догрузки: тестам нужен счётчик попыток, приложению — нет.
    /// </summary>
    internal AutoRetryLoop LoadMoreAutoRetry => _loadMoreAutoRetry;

    /// <summary>
    /// Текст ошибки догрузки активной вкладки.
    /// </summary>
    /// <remarks>
    /// Экрану достаточно факта ошибки — футер показывает свою строку каталога, — а тестам
    /// нужен именно текст: по нему видно, что таймаут стал «нет связи», а не общей ошибкой.
    /// Поэтому свойство внутреннее, а не публичное.
    /// </remarks>
    internal string? LoadMoreErrorMessage => ActiveState.LoadMoreError;

    /// <summary>
    /// Обрабатывает событие delta-слоя: тихо перечитывает активную вкладку, если изменились записи.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Событие — логическая инвалидация, а не подтверждение очереди: метод не показывает успех
    /// outbox и не трогает pending-наложения. Перечитывание идёт тем же тихим путём
    /// <see cref="RefreshActiveSilentlyAsync"/>, что и <see cref="AutoRefreshAsync"/>, поэтому
    /// вторая загруженная страница не сбрасывается, а ошибка чтения оставляет текущие строки и
    /// пометку офлайна.
    /// </para>
    /// <para>
    /// Параллельного чтения нет: пока идёт проход, следующее событие только взводит флаг, а по
    /// завершении выполняется один отложенный проход. Чужие ресурсы игнорируются.
    /// </para>
    /// </remarks>
    /// <param name="resource">Ресурс, который изменился.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnSyncAppliedAsync(
        SyncResource resource,
        CancellationToken cancellationToken = default)
    {
        if (resource != SyncResource.Bookings || !IsSignedIn)
        {
            return;
        }

        if (_isSyncRefreshRunning)
        {
            _isSyncRefreshPending = true;

            return;
        }

        _isSyncRefreshRunning = true;

        try
        {
            do
            {
                _isSyncRefreshPending = false;

                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                // Тихое чтение само пропускает занятый экран, догруженную вторую страницу и
                // идущее действие; ошибка чтения гасится внутри и строки не стирает.
                await RefreshActiveSilentlyAsync(cancellationToken);
            }
            while (_isSyncRefreshPending);
        }
        finally
        {
            _isSyncRefreshRunning = false;
        }
    }

    /// <summary>
    /// Тихо перечитывает первую страницу активной вкладки по таймеру страницы.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Вызывается каждые 30 секунд, пока вкладка видна. Индикатор не показывается: строки
    /// остаются на экране до ответа, а ошибка тихого обновления их не стирает — иначе один
    /// пропавший пакет каждые полминуты гасил бы уже показанный список.
    /// </para>
    /// <para>
    /// Обновление пропускается, когда экран занят другим: пользователь не вошёл, идёт отмена,
    /// свайп-обновление, первая загрузка или догрузка страницы. Список, в котором догрузили
    /// вторую страницу, тоже не трогается: тихое обновление заменило бы его первой страницей
    /// и выбросило строки, до которых пользователь уже долистал.
    /// </para>
    /// <para>
    /// Пока работает любой цикл повторов, тик пропускается: цикл уже читает тот же список
    /// сам, а второе чтение поверх него сдвинуло бы поколение и отбросило ответ повтора —
    /// то есть убило бы попытку, которую человек как раз ждёт. Когда цикл закончится, таймер
    /// продолжит обновлять список как обычно.
    /// </para>
    /// </remarks>
    public async Task AutoRefreshAsync()
    {
        if (!IsSignedIn)
        {
            return;
        }

        // Тридцатисекундный таймер — один из штатных поводов отправить накопленную очередь.
        _outboxSync?.RequestSync(OutboxSyncTrigger.ScreenTimer);

        await RefreshActiveSilentlyAsync(CancellationToken.None);
    }

    /// <summary>
    /// Тихо читает первую страницу активной вкладки, если экран свободен и вторая страница
    /// ещё не загружена.
    /// </summary>
    /// <remarks>
    /// Общая часть таймера и события delta: очередь запрашивает только таймер, событие delta —
    /// лишь инвалидация уже показанных данных. Флаг <see cref="_isAutoRefreshing"/> не даёт
    /// двум тихим чтениям идти одновременно.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RefreshActiveSilentlyAsync(CancellationToken cancellationToken)
    {
        if (_isActionRunning
            || IsRefreshing
            || _isAutoRefreshing
            || _autoRetry.IsRunning
            || _loadMoreAutoRetry.IsRunning)
        {
            return;
        }

        var state = ActiveState;

        if (!state.HasLoaded
            || state.IsFirstLoading
            || state.IsLoadingMore
            || state.ItemCount > PageSize)
        {
            return;
        }

        _isAutoRefreshing = true;

        try
        {
            await LoadFirstPageAsync(state, FirstPageMode.Silent, cancellationToken);
        }
        finally
        {
            _isAutoRefreshing = false;
        }
    }

    /// <summary>
    /// Сбрасывает экран в гейт входа и стирает данные предыдущего пользователя.
    /// </summary>
    /// <remarks>
    /// Вызывается страницей по <see cref="TokenSession.SessionEnded"/> и самим ViewModel при
    /// <c>401</c>. Общий сброс данных живёт в <see cref="ForgetAccountState"/>; здесь к нему
    /// добавляется только гейт. Списки, кэш профилей и id пользователя очищаются, поколения
    /// сдвигаются: ответы, которые ещё летят, не вернут чужие записи на экран.
    /// </remarks>
    public void ApplySignedOutState()
    {
        ForgetAccountState();

        IsSignedIn = false;
        NotifyViewState();
    }

    /// <summary>
    /// Сбрасывает экран в «пользователь неизвестен»: строки, кэш карточек и id пользователя.
    /// </summary>
    /// <remarks>
    /// Не переключает <see cref="IsSignedIn"/>: вызывающий сам решает, гейт это или загрузка
    /// под новым аккаунтом. Поколения списков сдвигаются, поэтому ответы, которые ещё летят,
    /// не вернут чужие записи.
    /// </remarks>
    private void ForgetAccountState()
    {
        // Выход — это и есть «повторять больше нечего»: циклы могли ждать паузу, пока сессию
        // гасили, и без остановки сходили бы в сеть без токена.
        StopAutoRetryLoop();
        StopLoadMoreAutoRetryLoop();
        ClearLoadMoreRetrySnapshot();

        _userId = null;
        _userIdGeneration = null;
        _userIdFailureKind = ApiFailureKind.None;
        _profiles.Clear();
        _profileSavedAt.Clear();
        _outboxOperations.Clear();
        _unseenReceipts.Clear();
        _dismissedReceiptIds.Clear();
        ReceiptMessage = null;
        ShowProfilesWarning = false;
        Announcement = null;
        IsRefreshing = false;
        _tab = BookingsTab.Upcoming;

        ResetState(_upcoming);
        ResetState(_history);

        NotifyViewState();
    }

    /// <summary>
    /// Пересчитывает время, отсчёт и доступность переноса во всех строках.
    /// </summary>
    /// <remarks>
    /// Вызывается минутным таймером страницы и сразу после возврата приложения из фона: сеть
    /// при этом не трогается.
    /// </remarks>
    public void RecomputeTimes()
    {
        var now = Now();

        foreach (var item in EnumerateItems())
        {
            item.RecomputeTimes(now);
        }
    }

    /// <summary>
    /// Применяет результат переноса: новое время строки и баннер.
    /// </summary>
    /// <param name="item">Строка, которую перенесли.</param>
    /// <param name="slot">Слот, который подтвердил сервер.</param>
    public void ApplyRescheduled(BookingListItem item, BarberSlotResponse slot)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(slot);

        item.ApplyRescheduled(slot, Now());
        Announcement = BookingText.RescheduleAnnouncement(item.MomentText);

        MarkHistoryDirty();
        UpdateNextBadge();
    }

    /// <summary>
    /// Применяет результат отзыва: кнопка становится «Отзыв отправлен», история устаревает.
    /// </summary>
    /// <param name="item">Строка, по которой оставили отзыв.</param>
    public void ApplyReviewed(BookingListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        item.ApplyReviewed();
        Announcement = BookingText.ReviewSubmittedAnnouncement;

        MarkHistoryDirty();
    }

    /// <summary>
    /// Отменяет запись после подтверждения на странице.
    /// </summary>
    /// <remarks>
    /// Возвращает текст для нативного диалога либо <c>null</c>, когда всё получилось (или
    /// сессия истекла — тогда экран уже показал гейт). Повторное нажатие во время запроса
    /// игнорируется: строка помечена <see cref="BookingListItem.IsCancelling"/>.
    /// При заданной очереди отмена лишь ставится в неё и сразу не удаляет строку и не
    /// показывает подтверждение: это сделает событие <c>Completed</c> после ответа сервера.
    /// </remarks>
    /// <param name="item">Строка, которую отменяют.</param>
    /// <returns>Причина ошибки для показа либо <c>null</c>.</returns>
    public async Task<string?> CancelBookingAsync(BookingListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.IsCancelling || !item.CanCancel || item.HasPendingOperation)
        {
            return null;
        }

        if (_outbox is not null)
        {
            return await CancelQueuedAsync(item);
        }

        item.IsCancelling = true;
        _isActionRunning = true;

        try
        {
            await _bookingsApi.CancelBookingAsync(item.Id);

            RemoveItem(item);
            Announcement = BookingText.CancelAnnouncement(item.MomentText);
            MarkHistoryDirty();
            UpdateNextBadge();

            return null;
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            await EndSessionAsync();

            return null;
        }
        catch (BarberSearchApiException exception)
        {
            // 404 и 409 значат, что строка устарела: список перечитывается, а текст
            // остаётся тем же — пользователю нужен повтор, а не подробности.
            if (exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
            {
                await RefreshActiveListAsync();
            }

            return DescribeFailure(exception, CancelFailedText);
        }
        catch (HttpRequestException)
        {
            return NetworkErrorText;
        }
        catch (OperationCanceledException)
        {
            // Таймаут транспорта приходит отменой: для человека это отсутствие связи.
            return NetworkErrorText;
        }
        finally
        {
            item.IsCancelling = false;
            _isActionRunning = false;
        }
    }

    /// <summary>
    /// Ставит отмену в очередь и показывает на строке ожидающее состояние.
    /// </summary>
    /// <remarks>
    /// Строка в списке и баннер не меняются: подтверждением служит только событие
    /// <see cref="OutboxChangeKind.Completed"/> после ответа сервера. Без сессии экран
    /// возвращается к гейту входа, а сбой хранилища даёт прежний текст ошибки отмены.
    /// </remarks>
    private async Task<string?> CancelQueuedAsync(BookingListItem item)
    {
        item.IsCancelling = true;
        _isActionRunning = true;

        try
        {
            var result = await _outbox!.EnqueueAsync(OutboxOperations.CancelBooking(item.Id));

            switch (result.Outcome)
            {
                case OutboxOperationOutcome.Enqueued:
                    if (result.Operation is not null)
                    {
                        // Строка показывает ожидание сразу, не дожидаясь чтения всей очереди.
                        var (hasReschedule, expectedStartAt) = GetPendingReschedule(item.Id);

                        item.ApplyPendingOperation(
                            result.Operation,
                            hasReschedule,
                            expectedStartAt);
                    }

                    await RefreshOutboxOverlayAsync(CancellationToken.None);

                    return null;

                case OutboxOperationOutcome.NoSession:
                    ApplySignedOutState();

                    return null;

                default:
                    return CancelFailedText;
            }
        }
        finally
        {
            item.IsCancelling = false;
            _isActionRunning = false;
        }
    }

    /// <summary>
    /// Пересчитывает pending-наложение и применяет подтверждённые события очереди.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Вызывается страницей по <see cref="IOutboxEvents.Changed"/> уже в UI-потоке. На любое
    /// событие своей брони пересчитывается наложение из очереди; <c>Completed</c> дополнительно
    /// применяет однозначный подтверждённый эффект (снятая строка отменённой записи, баннер) и
    /// запускает тихое перечитывание активного списка; терминальные отказы <c>409</c>/<c>404</c>
    /// тоже перечитывают список, чтобы строка перестала выглядеть актуальной. Переход в
    /// <c>Conflict</c> и снятие конфликта «Оставить серверное» перечитывают серверное состояние,
    /// но успех отмены не объявляют: его не было.
    /// </para>
    /// <para>
    /// Тихих перечитываний одновременно идёт не больше одного: событие, пришедшее во время
    /// чтения, ставит ещё один проход после него. Ответ сервера об успехе не откатывается,
    /// если перечитывание не удалось.
    /// </para>
    /// </remarks>
    /// <param name="args">Событие очереди.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnOutboxChangedAsync(
        OutboxChangedEventArgs args,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (_outbox is null || !IsSignedIn)
        {
            return;
        }

        var operation = args.Operation;

        if (operation.Kind is not (OutboxOperationKind.BookingCancel
            or OutboxOperationKind.ReviewCreate
            or OutboxOperationKind.CreateBooking
            or OutboxOperationKind.RescheduleBooking))
        {
            return;
        }

        await RefreshOutboxOverlayAsync(cancellationToken);

        switch (args.Kind)
        {
            case OutboxChangeKind.Completed:
                ApplyCompletedEffect(operation);
                await RefreshAfterOutboxAsync();

                if (operation.Kind is OutboxOperationKind.CreateBooking
                    or OutboxOperationKind.RescheduleBooking)
                {
                    // Успех брони мог прийти с фонового потока: квитанция должна стать видимой
                    // (или поглотиться уже показанной бронью) независимо от того, успела ли
                    // первая страница перечитаться.
                    await RefreshReceiptsAsync(cancellationToken);
                }

                break;

            case OutboxChangeKind.Conflict:
                // Сервер уже изменил сущность: строка должна показать актуальное состояние, а
                // наложение — «Нужно решить». Успеха отмены здесь нет: его не было.
                if (IsBookingKind(operation.Kind))
                {
                    MarkBookingListsDirty();
                }

                await RefreshAfterOutboxAsync();
                break;

            case OutboxChangeKind.Deleted:
                // «Оставить серверное» удаляет конфликтную строку: экран перечитывает серверное
                // состояние, иначе на записи остался бы устаревший вид с кнопкой отмены.
                if (operation.Status == OutboxOperationStatus.Conflict)
                {
                    if (IsBookingKind(operation.Kind))
                    {
                        MarkBookingListsDirty();
                    }

                    await RefreshAfterOutboxAsync();
                }

                break;

            case OutboxChangeKind.Failed:
                if (NeedsRefreshAfterFailure(operation))
                {
                    if (IsBookingKind(operation.Kind))
                    {
                        MarkBookingListsDirty();
                    }

                    await RefreshAfterOutboxAsync();
                }

                break;
        }
    }

    /// <summary>
    /// Повторяет отклонённую операцию очереди по строке.
    /// </summary>
    /// <param name="item">Строка с отклонённой операцией.</param>
    public async Task RetryPendingAsync(BookingListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (_outbox is null || item.PendingOperationId is not { } operationId)
        {
            return;
        }

        await _outbox.RetryAsync(operationId);
        await RefreshOutboxOverlayAsync(CancellationToken.None);
    }

    /// <summary>
    /// Удаляет неотправленную операцию очереди по строке.
    /// </summary>
    /// <param name="item">Строка с неотправленной операцией.</param>
    public async Task DeletePendingAsync(BookingListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (_outbox is null || item.PendingOperationId is not { } operationId)
        {
            return;
        }

        await _outbox.DeleteAsync(operationId);
        await RefreshOutboxOverlayAsync(CancellationToken.None);
    }

    /// <summary>
    /// Открывает экран переноса для строки.
    /// </summary>
    /// <param name="item">Строка списка.</param>
    [RelayCommand]
    private void RequestReschedule(BookingListItem? item)
    {
        if (item is null || !item.CanReschedule)
        {
            return;
        }

        RescheduleRequested?.Invoke(this, item);
    }

    /// <summary>
    /// Открывает экран отзыва для строки.
    /// </summary>
    /// <param name="item">Строка списка.</param>
    [RelayCommand]
    private void RequestReview(BookingListItem? item)
    {
        if (item is null || !item.CanReview)
        {
            return;
        }

        ReviewRequested?.Invoke(this, item);
    }

    /// <summary>
    /// Просит страницу открыть экран решения для конфликтной операции.
    /// </summary>
    /// <remarks>
    /// Конфликт отмены и отзыва ведёт на общий экран сравнения, а создание и перенос брони —
    /// на экран выбора времени и цены: у них другая форма решения и другие безопасные действия.
    /// </remarks>
    /// <param name="item">Строка с конфликтом операции.</param>
    [RelayCommand]
    private void ResolveConflict(BookingListItem? item)
    {
        if (item is null
            || !item.HasPendingConflict
            || item.PendingOperationId is not { } operationId)
        {
            return;
        }

        if (item.PendingOperationKind is OutboxOperationKind.CreateBooking
            or OutboxOperationKind.RescheduleBooking)
        {
            BookingConflictRequested?.Invoke(this, operationId);

            return;
        }

        ResolveConflictRequested?.Invoke(this, operationId);
    }

    /// <summary>
    /// Закрывает показанную строку результата подтверждённой брони и отмечает квитанцию
    /// прочитанной.
    /// </summary>
    /// <remarks>
    /// Отметка ставится по нажатию «Понятно», то есть после того, как человек увидел результат.
    /// Если хранилище недоступно, квитанция всё равно не вернётся в этой сессии экрана:
    /// повторять один и тот же результат бесконечно хуже, чем один раз не записать отметку.
    /// </remarks>
    [RelayCommand]
    private async Task DismissReceiptAsync()
    {
        if (_unseenReceipts.Count == 0)
        {
            return;
        }

        var receipt = _unseenReceipts[0];

        _unseenReceipts.RemoveAt(0);
        _dismissedReceiptIds.Add(receipt.OperationId);
        UpdateReceiptMessage();

        await MarkReceiptSeenAsync(receipt.OperationId);
    }

    /// <summary>
    /// Переключает на «Предстоящие»; грузит вкладку, только если она ещё не загружена.
    /// </summary>
    [RelayCommand]
    private async Task SelectUpcomingAsync()
    {
        if (_tab == BookingsTab.Upcoming)
        {
            return;
        }

        AbandonLoad(_history);

        _tab = BookingsTab.Upcoming;
        NotifyViewState();

        await EnsureActiveListLoadedAsync();
    }

    /// <summary>
    /// Переключает на «Историю»; первая загрузка и грязный список читаются, остальное — нет.
    /// </summary>
    [RelayCommand]
    private async Task SelectHistoryAsync()
    {
        if (_tab == BookingsTab.History)
        {
            return;
        }

        AbandonLoad(_upcoming);

        _tab = BookingsTab.History;
        NotifyViewState();

        await EnsureActiveListLoadedAsync();
    }

    /// <summary>
    /// Отбрасывает ответ, который ещё летит для скрытой вкладки.
    /// </summary>
    /// <remarks>
    /// Смена вкладки — это и есть «список больше не показывается»: поколение сдвигается, иначе
    /// запоздавший ответ уже скрытого списка всплыл бы на экране и перебил более свежие данные.
    /// Индикаторы сбрасываются здесь же: <c>finally</c> загрузки их уже не тронет — она сверяет
    /// поколение и намеренно молчит.
    /// </remarks>
    private static void AbandonLoad(BookingListState state)
    {
        state.Generation++;
        state.IsFirstLoading = false;
        state.IsLoadingMore = false;
    }

    /// <summary>
    /// Обновляет первую страницу активной вкладки свайпом.
    /// </summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (!IsSignedIn)
        {
            IsRefreshing = false;

            return;
        }

        // Свайп вниз — явный повод отправить очередь, даже если список занят действием.
        _outboxSync?.RequestSync(OutboxSyncTrigger.PullToRefresh);

        if (_isActionRunning)
        {
            IsRefreshing = false;

            return;
        }

        if (_userId is null && !await LoadUserIdAsync(CancellationToken.None))
        {
            IsRefreshing = false;

            return;
        }

        IsRefreshing = true;

        try
        {
            await LoadFirstPageAsync(ActiveState, FirstPageMode.Silent, CancellationToken.None);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>
    /// Догружает следующую страницу активной вкладки.
    /// </summary>
    /// <remarks>
    /// Обычная догрузка: показывает «Идёт догрузка…» и стирает старую ошибку, потому что её
    /// запустил человек прокруткой. Само чтение живёт в <see cref="LoadMorePageAsync"/>: тем же
    /// путём ходит и тихая попытка цикла, и кнопка «Повторить».
    /// </remarks>
    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        var state = ActiveState;
        var cursor = state.NextCursor;

        if (!IsSignedIn
            || _isActionRunning
            || _userId is null
            || state.IsFirstLoading
            || state.IsLoadingMore
            || cursor is null)
        {
            return;
        }

        await LoadMorePageAsync(
            state,
            cursor,
            _userId.Value,
            LoadMoreMode.Normal,
            CancellationToken.None);
    }

    /// <summary>
    /// Повторяет первую загрузку активной вкладки после ошибки — сразу, по кнопке.
    /// </summary>
    /// <remarks>
    /// Кнопка «Повторить» значит «повторить сейчас»: сначала цикл автоповтора останавливается,
    /// затем страница читается без паузы. Если сбой снова повторяемый, цикл запускается заново;
    /// успех цикл не запускает — повторять больше нечего.
    /// </remarks>
    [RelayCommand]
    private async Task RetryAsync()
    {
        if (!IsSignedIn)
        {
            return;
        }

        StopAutoRetryLoop();

        if (_userId is null && !await LoadUserIdAsync(CancellationToken.None))
        {
            return;
        }

        var state = ActiveState;
        state.Error = null;
        NotifyViewState();

        await LoadFirstPageAsync(state, FirstPageMode.Initial, CancellationToken.None);

        TryStartAutoRetry();
    }

    /// <summary>
    /// Повторяет догрузку после ошибки, не трогая уже загруженные строки.
    /// </summary>
    /// <remarks>
    /// Кнопка «Повторить» в футере значит «повторить сейчас»: цикл догрузки останавливается
    /// приватно (публичный <see cref="StopAutoRetry"/> ещё и пометил бы вкладку скрытой),
    /// страница читается без паузы, а цикл запускается заново только если новый сбой снова
    /// повторяемый — это делает <see cref="SetLoadMoreFailure"/>. Нажатие не «оживляет»
    /// скрытую вкладку: запуск цикла проверяет <c>_isPageVisible</c>.
    /// </remarks>
    [RelayCommand]
    private async Task RetryLoadMoreAsync()
    {
        StopLoadMoreAutoRetryLoop();

        var state = ActiveState;
        var cursor = state.NextCursor;

        if (!IsSignedIn || _isActionRunning || _userId is null || cursor is null)
        {
            return;
        }

        await LoadMorePageAsync(
            state,
            cursor,
            _userId.Value,
            LoadMoreMode.Normal,
            CancellationToken.None);
    }

    /// <summary>
    /// Закрывает баннер о результате действия.
    /// </summary>
    [RelayCommand]
    private void DismissAnnouncement() => Announcement = null;

    /// <summary>
    /// Просит страницу открыть вход.
    /// </summary>
    [RelayCommand]
    private void SignIn() => SignInRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Просит страницу вернуться к поиску.
    /// </summary>
    [RelayCommand]
    private void Search() => SearchRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Грузит активную вкладку, если она ещё ни разу не загружалась или помечена грязной.
    /// </summary>
    private async Task EnsureActiveListLoadedAsync()
    {
        if (!IsSignedIn || _isActionRunning)
        {
            return;
        }

        var state = ActiveState;

        if (state.IsFirstLoading || (state.HasLoaded && !state.IsDirty))
        {
            return;
        }

        if (_userId is null && !await LoadUserIdAsync(CancellationToken.None))
        {
            return;
        }

        await LoadFirstPageAsync(
            state,
            state.Groups.Count == 0 ? FirstPageMode.Initial : FirstPageMode.Silent,
            CancellationToken.None);
    }

    /// <summary>
    /// Читает первую страницу списка и заменяет его содержимое.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Поколение списка сдвигается на старте: ответ, пришедший после смены вкладки или
    /// обновления, отбрасывается. Ошибка тихого обновления не стирает уже загруженные строки.
    /// </para>
    /// <para>
    /// Сбои сведены классификатором к одному виду: отмена — тихий выход, «нет связи» — свой
    /// текст, окончательный отказ не повторяется. Таймаут транспорта классификатор уже считает
    /// «нет связи», поэтому он больше не проглатывается как отмена.
    /// </para>
    /// </remarks>
    /// <param name="state">Вкладка, чью первую страницу читаем.</param>
    /// <param name="mode">Показывать индикатор, обновлять молча или повторять в фоне.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadFirstPageAsync(
        BookingListState state,
        FirstPageMode mode,
        CancellationToken cancellationToken)
    {
        if (_userId is null)
        {
            return ApiFailureKind.None;
        }

        var userId = _userId.Value;

        state.Generation++;
        var generation = state.Generation;

        if (mode != FirstPageMode.Retry)
        {
            // Попытка автоповтора не стирает ошибку до ответа: иначе карточка с причиной и
            // «Повторить» мигала бы пустым экраном на каждой паузе между попытками.
            state.Error = null;
            state.LoadMoreError = null;
            state.LoadMoreFailureKind = ApiFailureKind.None;
            state.FailureKind = ApiFailureKind.None;
            ClearLoadMoreRetrySnapshot(state);
        }

        if (mode == FirstPageMode.Initial)
        {
            state.IsFirstLoading = true;
        }

        NotifyViewState();

        var kind = ApiFailureKind.None;

        try
        {
            var result = await ReadFirstPageAsync(
                state,
                userId,
                generation,
                cancellationToken);

            if (generation != state.Generation)
            {
                return ApiFailureKind.None;
            }

            ReplaceItems(state, result.Value.Items);
            state.NextCursor = result.Value.NextCursor;
            state.CachedSavedAt = result.FromCache ? result.SavedAt : null;
            state.HasLoaded = true;
            state.IsDirty = false;
            state.IsFirstLoading = false;
            state.Error = null;
            state.LoadMoreError = null;
            state.LoadMoreFailureKind = ApiFailureKind.None;
            state.FailureKind = ApiFailureKind.None;
            ClearLoadMoreRetrySnapshot(state);

            NotifyViewState();

            await ResolveProfilesAsync(result.Value.Items.Select(booking => booking.BarberProfileId));

            // Список уже обновлён: квитанция для только что показанной брони не должна
            // подниматься отдельной строкой результата.
            await RefreshReceiptsAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind != ApiFailureKind.None)
            {
                if (exception is BarberSearchApiException
                    {
                        StatusCode: HttpStatusCode.Unauthorized,
                    })
                {
                    // 401 окончателен по классификации и вдобавок гасит сессию: гейт входа
                    // важнее любого текста в списке.
                    await EndSessionAsync();
                }
                else
                {
                    SetPageFailure(state, generation, DescribeFirstPageFailure(exception, kind), kind);
                }
            }
        }
        finally
        {
            if (generation == state.Generation)
            {
                state.IsFirstLoading = false;
                NotifyViewState();
            }
        }

        return kind;
    }

    /// <summary>
    /// Одна попытка цикла: повторить <c>/me</c>, если он не удался, затем первую страницу.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Без <c>userId</c> повторяется именно <c>/me</c>: на холодном старте без сети список
    /// не начинался, и одно чтение страницы ничего бы не исправило. Когда пользователь
    /// известен, повтор несёт первую страницу активной вкладки, как и раньше.
    /// </para>
    /// <para>
    /// Вкладку проверяем заново: пока цикл ждал паузу, человек мог переключиться на список без
    /// ошибки. Тогда повторять нечего, и цикл останавливается вместо тихой загрузки чужой
    /// вкладки.
    /// </para>
    /// </remarks>
    private async Task<ApiFailureKind> RetryFirstPageAsync(CancellationToken cancellationToken)
    {
        var retriedUser = false;

        if (_userId is null)
        {
            var userKind = await LoadUserIdCoreAsync(cancellationToken);

            if (userKind != ApiFailureKind.None)
            {
                return userKind;
            }

            if (_userId is null)
            {
                // /me уже читает другой вызов: этот повтор уступает ему, а не начинает
                // второй параллельный запрос. Тот вызов сам загрузит первую страницу.
                return ApiFailureKind.None;
            }

            retriedUser = true;
        }

        var state = ActiveState;

        // Пользователь только что прочитан: список ещё ни разу не запрашивался, и грузить
        // нужно активную вкладку, даже если человек успел переключить её, пока /me падал.
        if (!retriedUser && (state.Error is null || !state.FailureKind.IsRetryable()))
        {
            return ApiFailureKind.None;
        }

        return await LoadFirstPageAsync(state, FirstPageMode.Retry, cancellationToken);
    }

    /// <summary>
    /// Показывает ошибку страницы, но не стирает уже показанные строки.
    /// </summary>
    /// <param name="state">Вкладка, в которой случился сбой.</param>
    /// <param name="generation">Поколение ответов, к которому относится сбой.</param>
    /// <param name="message">Текст для человека.</param>
    /// <param name="kind">Вид сбоя: по нему решает цикл автоповтора.</param>
    private void SetPageFailure(
        BookingListState state,
        int generation,
        string message,
        ApiFailureKind kind)
    {
        if (generation != state.Generation)
        {
            return;
        }

        state.IsFirstLoading = false;
        state.FailureKind = kind;

        if (state.Groups.Count == 0)
        {
            state.Error = message;
        }

        NotifyViewState();

        // Сбой пришёл, пока вкладка видна: цикл может повторить чтение сам. Если он уже
        // работает, Start ничего не сделает — второй цикл удвоил бы запросы.
        TryStartAutoRetry();
    }

    /// <summary>
    /// Переводит сбой чтения первой страницы в текст, не показывая английский <c>detail</c>.
    /// </summary>
    private static string DescribeFirstPageFailure(Exception exception, ApiFailureKind kind) =>
        kind == ApiFailureKind.Transport
            ? NetworkErrorText
            : exception is BarberSearchApiException apiException
                ? DescribeFailure(apiException, LoadErrorText)
                : LoadErrorText;

    /// <summary>
    /// Читает следующую страницу вкладки — обычной догрузкой или тихой попыткой цикла.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Вкладка, курсор и пользователь приходят аргументами, а не берутся из текущего
    /// <see cref="ActiveState"/>: тихая попытка обязана повторить упавший запрос, даже если
    /// человек уже переключил вкладку или долистал. Поэтому повтор никогда не собирает запрос
    /// из текущего состояния экрана.
    /// </para>
    /// <para>
    /// Обычная догрузка стирает старую ошибку: её запустил человек прокруткой, и он ждёт
    /// свежий ответ. Тихая попытка ошибку не стирает — блок с причиной и «Повторить» остаётся
    /// на экране, пока не придёт ответ; успех его убирает, неудача оставляет строки, причину
    /// и курсор как были.
    /// </para>
    /// <para>
    /// Оба режима поднимают <see cref="BookingListState.IsLoadingMore"/>: это по-прежнему одно
    /// чтение одной страницы. Поэтому догрузка, которую запустит прокрутка во время тихой
    /// попытки, просто не начнётся — второе чтение того же курсора добавило бы те же строки
    /// дважды. Попытка, которая должна начаться поверх уже идущей обычной догрузки, уступает
    /// ей и не делает запроса вовсе (см. <see cref="RetryLoadMoreAttemptAsync"/>).
    /// </para>
    /// </remarks>
    /// <param name="state">Вкладка, чью страницу читаем.</param>
    /// <param name="cursor">Курсор упавшей страницы: повтор несёт именно его.</param>
    /// <param name="userId">Пользователь, от имени которого ушёл запрос.</param>
    /// <param name="mode">Обычная догрузка или тихая попытка цикла.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadMorePageAsync(
        BookingListState state,
        string cursor,
        Guid userId,
        LoadMoreMode mode,
        CancellationToken cancellationToken)
    {
        state.IsLoadingMore = true;

        if (mode == LoadMoreMode.Normal)
        {
            state.LoadMoreError = null;
            state.LoadMoreFailureKind = ApiFailureKind.None;
        }

        NotifyViewState();

        var generation = state.Generation;
        var kind = ApiFailureKind.None;

        try
        {
            var result = await ReadNextPageAsync(
                state,
                generation,
                userId,
                cursor,
                cancellationToken);

            if (generation != state.Generation || state.NextCursor != cursor)
            {
                // Пока читали, вкладку перечитали первой страницей или страницу уже
                // догрузила обычная догрузка: ответ устарел. Курсор, снятый на старте, и
                // есть защита от второго добавления той же страницы.
                return ApiFailureKind.None;
            }

            AppendItems(state, result.Value.Items);
            state.NextCursor = result.Value.NextCursor;
            state.LoadMoreError = null;
            state.LoadMoreFailureKind = ApiFailureKind.None;
            ClearLoadMoreRetrySnapshot(state);

            NotifyViewState();

            await ResolveProfilesAsync(result.Value.Items.Select(booking => booking.BarberProfileId));
        }
        catch (Exception exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind != ApiFailureKind.None)
            {
                if (exception is BarberSearchApiException
                    {
                        StatusCode: HttpStatusCode.Unauthorized,
                    })
                {
                    // 401 окончателен по классификации и вдобавок гасит сессию: гейт входа
                    // важнее любого текста в подвале списка.
                    await EndSessionAsync();
                }
                else if (generation == state.Generation && state.NextCursor == cursor)
                {
                    SetLoadMoreFailure(
                        state,
                        cursor,
                        userId,
                        DescribeLoadMoreFailure(exception, kind),
                        kind);
                }
            }
        }
        finally
        {
            // Флаг снимается всегда, а не только при совпавшем поколении: первая страница,
            // перечитанная поверх догрузки, поколение сдвигает, но флаг не трогает — иначе
            // он остался бы поднятым навсегда и догрузка больше не запустилась бы.
            // Тихая попытка поднимала тот же флаг, поэтому снимает его тоже она.
            state.IsLoadingMore = false;
            NotifyViewState();
        }

        return kind;
    }

    /// <summary>
    /// Одна попытка цикла: повторить упавшую догрузку той вкладки и тем курсором.
    /// </summary>
    /// <remarks>
    /// Условия перепроверяются на момент попытки: пока цикл ждал паузу, ошибку могли снять
    /// или страницу могли уже догрузить. Тогда повторять нечего, и цикл останавливается —
    /// так терминальный сбой после повторяемого не оживляет цикл, а обычная догрузка не
    /// получает второе чтение той же страницы.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private Task<ApiFailureKind> RetryLoadMoreAttemptAsync(CancellationToken cancellationToken)
    {
        if (_loadMoreRetryState is not { } state
            || _loadMoreRetryCursor is not { } cursor
            || state.LoadMoreError is null
            || !state.LoadMoreFailureKind.IsRetryable()
            || state.NextCursor != cursor
            || state.IsLoadingMore)
        {
            return Task.FromResult(ApiFailureKind.None);
        }

        return LoadMorePageAsync(
            state,
            cursor,
            _loadMoreRetryUserId,
            LoadMoreMode.Retry,
            cancellationToken);
    }

    /// <summary>
    /// Показывает ошибку догрузки и запоминает снимок упавшего запроса.
    /// </summary>
    /// <remarks>
    /// Вид сбоя запоминается для каждого неуспеха, а не только для повторяемого: иначе
    /// «транспорт, потом 404» оставил бы в памяти старый <see cref="ApiFailureKind.Transport"/>,
    /// и «Повторить» снова запустила бы цикл на отказе, который не изменится.
    /// </remarks>
    /// <param name="state">Вкладка, в которой случился сбой.</param>
    /// <param name="cursor">Курсор упавшей страницы.</param>
    /// <param name="userId">Пользователь, от имени которого ушёл запрос.</param>
    /// <param name="message">Текст для человека.</param>
    /// <param name="kind">Вид сбоя: по нему решает цикл автоповтора.</param>
    private void SetLoadMoreFailure(
        BookingListState state,
        string cursor,
        Guid userId,
        string message,
        ApiFailureKind kind)
    {
        state.IsLoadingMore = false;
        state.LoadMoreError = message;
        state.LoadMoreFailureKind = kind;

        _loadMoreRetryState = state;
        _loadMoreRetryCursor = cursor;
        _loadMoreRetryUserId = userId;

        NotifyViewState();

        // Сбой пришёл, пока вкладка видна: цикл может повторить догрузку сам. Если он уже
        // работает, Start ничего не сделает — второй цикл удвоил бы запросы.
        TryStartLoadMoreAutoRetry();
    }

    /// <summary>
    /// Переводит сбой догрузки в текст, не показывая английский <c>detail</c>.
    /// </summary>
    /// <remarks>
    /// Таймаут транспорта классификатор уже считает «нет связи»: раньше он приходил
    /// отменой и получал общий текст догрузки, а человек не видел, что ответа не было.
    /// </remarks>
    private static string DescribeLoadMoreFailure(Exception exception, ApiFailureKind kind) =>
        kind == ApiFailureKind.Transport
            ? NetworkErrorText
            : exception is BarberSearchApiException apiException
                ? DescribeFailure(apiException, LoadMoreErrorText)
                : LoadMoreErrorText;

    /// <summary>
    /// Запускает цикл догрузки, если вкладка видна, сбой повторяемый и есть снимок запроса.
    /// </summary>
    /// <remarks>
    /// Снимок — вкладка и курсор на момент сбоя, а не текущие: переключение вкладок и
    /// прокрутка не должны подменить повторяемый запрос. Уступать обычной догрузке цикл
    /// умеет сам — <see cref="RetryLoadMoreAttemptAsync"/> перепроверяет условия.
    /// </remarks>
    private void TryStartLoadMoreAutoRetry()
    {
        if (!_isPageVisible || !IsSignedIn)
        {
            return;
        }

        if (_loadMoreRetryState is not { } state
            || _loadMoreRetryCursor is not { } cursor
            || state.LoadMoreError is null
            || !state.LoadMoreFailureKind.IsRetryable()
            || state.IsFirstLoading)
        {
            return;
        }

        _loadMoreAutoRetry.Start(RetryLoadMoreAttemptAsync);
    }

    /// <summary>
    /// Запускает цикл, если вкладка видна, сбой повторяемый и ничего не грузится.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ошибка хранится в состоянии вкладки, а не в отдельном поле: переключение вкладок не
    /// должно оставлять цикл, повторяющий чужой список. Отдельный метод нужен потому, что
    /// «видна» — сигнал страницы, а не следствие нажатия: повтор после сбоя запускается и из
    /// завершения загрузки, но только пока вкладка видна.
    /// </para>
    /// <para>
    /// Пока <c>/me</c> в полёте, цикл не стартует: попытка не должна начинать второй
    /// параллельный запрос пользователя. Без <c>userId</c> решение принимает вид сбоя
    /// <c>/me</c>, а не ошибка списка: терминальный отказ пользователя повторять нельзя,
    /// даже если на экране остался прежний повторяемый вид.
    /// </para>
    /// </remarks>
    private void TryStartAutoRetry()
    {
        if (!_isPageVisible || !IsSignedIn || ShowLoading || _isUserIdLoading)
        {
            return;
        }

        var state = ActiveState;

        if (_userId is null)
        {
            if (!_userIdFailureKind.IsRetryable())
            {
                return;
            }
        }
        else if (state.Error is null || !state.FailureKind.IsRetryable())
        {
            return;
        }

        _autoRetry.Start(RetryFirstPageAsync);
    }

    /// <summary>
    /// Останавливает цикл, не трогая признак «вкладка видна».
    /// </summary>
    /// <remarks>
    /// Нужен кнопке «Повторить»: она останавливает фон, но вкладка остаётся видимой, и после
    /// ответа цикл имеет право запуститься снова. Публичный <see cref="StopAutoRetry"/>
    /// дополнительно помечает вкладку скрытой — для кнопки это неверно.
    /// </remarks>
    private void StopAutoRetryLoop() => _autoRetry.Stop();

    /// <summary>
    /// Переключает строку «Пробуем снова…» вслед за состоянием цикла.
    /// </summary>
    private void OnAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _autoRetry.IsRunning;

    /// <summary>
    /// Останавливает цикл догрузки, не трогая признак «вкладка видна».
    /// </summary>
    /// <remarks>
    /// Нужен кнопке «Повторить» в футере: она останавливает фон, но вкладка остаётся видимой,
    /// и после ответа цикл имеет право запуститься снова. Публичный
    /// <see cref="StopAutoRetry"/> дополнительно пометил бы вкладку скрытой — для кнопки это
    /// неверно.
    /// </remarks>
    private void StopLoadMoreAutoRetryLoop() => _loadMoreAutoRetry.Stop();

    /// <summary>
    /// Переключает строку «Пробуем снова…» в футере вслед за состоянием цикла догрузки.
    /// </summary>
    private void OnLoadMoreAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsLoadMoreAutoRetrying = _loadMoreAutoRetry.IsRunning;

    /// <summary>
    /// Забывает снимок упавшей догрузки.
    /// </summary>
    /// <remarks>
    /// <paramref name="state"/> ограничивает очистку одной вкладкой: успешная догрузка
    /// соседней вкладки не должна отменять повтор, который ещё ждёт на этой.
    /// </remarks>
    /// <param name="state">Вкладка, чей снимок забываем; <c>null</c> — любой.</param>
    private void ClearLoadMoreRetrySnapshot(BookingListState? state = null)
    {
        if (state is not null && !ReferenceEquals(_loadMoreRetryState, state))
        {
            return;
        }

        _loadMoreRetryState = null;
        _loadMoreRetryCursor = null;
        _loadMoreRetryUserId = default;
    }

    /// <summary>
    /// Заменяет строки списка страницей с сервера и пересобирает группы месяцев.
    /// </summary>
    private void ReplaceItems(BookingListState state, IReadOnlyList<BookingResponse> bookings)
    {
        state.Groups.Clear();

        foreach (var booking in bookings)
        {
            var item = new BookingListItem(booking, Now());
            ApplyCachedProfile(item);
            ApplyOutboxOverlay(item);
            AppendItem(state, item);
        }

        SyncSyntheticCreateCards();
        UpdateNextBadge();
    }

    /// <summary>
    /// Дополняет список следующей страницей: существующая группа месяца не дублируется.
    /// </summary>
    /// <remarks>
    /// Строка, которая уже есть в списке, не добавляется второй раз. Повтор упавшей догрузки
    /// идёт тем же курсором, и сервер может вернуть ту же строку (страница «сдвинулась»):
    /// без этой проверки повтор добавил бы дубль и сломал порядок. Обычной догрузке проверка
    /// ничего не меняет — в норме страницы не пересекаются.
    /// </remarks>
    private void AppendItems(BookingListState state, IReadOnlyList<BookingResponse> bookings)
    {
        foreach (var booking in bookings)
        {
            if (state.Groups.Any(group => group.Any(item => item.Id == booking.Id)))
            {
                continue;
            }

            var item = new BookingListItem(booking, Now());
            ApplyCachedProfile(item);
            ApplyOutboxOverlay(item);
            AppendItem(state, item);
        }

        SyncSyntheticCreateCards();
        UpdateNextBadge();
    }

    /// <summary>
    /// Кладёт строку в группу её месяца, создавая группу только при переходе на новый месяц.
    /// </summary>
    private static void AppendItem(BookingListState state, BookingListItem item)
    {
        foreach (var group in state.Groups)
        {
            if (group.Key == item.MonthKey)
            {
                group.Add(item);

                return;
            }
        }

        var created = new BookingMonthGroup(item.MonthKey, item.MonthTitle);
        created.Add(item);
        state.Groups.Add(created);
    }

    /// <summary>
    /// Убирает строку из списка и удаляет опустевшую группу.
    /// </summary>
    private void RemoveItem(BookingListItem item)
    {
        foreach (var group in _upcoming.Groups.Concat(_history.Groups).ToList())
        {
            if (!group.Remove(item))
            {
                continue;
            }

            if (group.Count == 0)
            {
                _upcoming.Groups.Remove(group);
                _history.Groups.Remove(group);
            }

            break;
        }

        NotifyViewState();
    }

    /// <summary>
    /// Переносит бейдж «Ближайшая запись» на первую строку «Предстоящих».
    /// </summary>
    private void UpdateNextBadge()
    {
        // Неподтверждённая заявка на создание ещё не визит: бейдж «Ближайшая запись» остаётся
        // у первой серверной брони, иначе человек принял бы желаемое время за подтверждённое.
        BookingListItem? first = _upcoming.Groups
            .SelectMany(group => group)
            .FirstOrDefault(item => !item.IsSynthetic);

        foreach (var item in _upcoming.Groups.SelectMany(group => group))
        {
            item.IsNext = ReferenceEquals(item, first);
        }
    }

    /// <summary>
    /// Помечает историю устаревшей: она перечитается при следующем открытии вкладки.
    /// </summary>
    private void MarkHistoryDirty() => _history.IsDirty = true;

    /// <summary>
    /// Помечает обе вкладки устаревшими: после изменения брони серверное состояние могло
    /// измениться в любой из них, а активная вкладка перечитается сразу после события.
    /// </summary>
    private void MarkBookingListsDirty()
    {
        _upcoming.IsDirty = true;
        _history.IsDirty = true;
    }

    /// <summary>
    /// Вид операции относится к брони (создание или перенос).
    /// </summary>
    /// <param name="kind">Вид операции очереди.</param>
    /// <returns><c>true</c> для новых видов брони.</returns>
    private static bool IsBookingKind(OutboxOperationKind kind) =>
        kind is OutboxOperationKind.CreateBooking or OutboxOperationKind.RescheduleBooking;

    /// <summary>
    /// Перечитывает первую страницу активной вкладки, сохраняя строки до ответа.
    /// </summary>
    private async Task RefreshActiveListAsync()
    {
        if (_userId is null)
        {
            return;
        }

        await LoadFirstPageAsync(ActiveState, FirstPageMode.Silent, CancellationToken.None);
    }

    /// <summary>
    /// Перечитывает операции очереди и накладывает их на строки обеих вкладок.
    /// </summary>
    /// <remarks>
    /// Чтение очереди best-effort: сбой не должен ломать уже показанный список. В кэш этапа 1
    /// ничего не пишется — это только наложение в памяти экрана.
    /// </remarks>
    private async Task RefreshOutboxOverlayAsync(CancellationToken cancellationToken)
    {
        if (_outbox is null)
        {
            return;
        }

        var generation = _session.SessionGeneration;
        IReadOnlyList<OutboxOperation> operations;

        try
        {
            operations = await _outbox.GetOperationsAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            return;
        }

        if (generation != _session.SessionGeneration)
        {
            // Пока читали очередь, аккаунт сменился: чужие операции накладывать нельзя.
            return;
        }

        _outboxOperations.Clear();

        foreach (var operation in operations)
        {
            if (operation.Kind is OutboxOperationKind.BookingCancel
                or OutboxOperationKind.ReviewCreate
                or OutboxOperationKind.CreateBooking
                or OutboxOperationKind.RescheduleBooking)
            {
                _outboxOperations.Add(operation);
            }
        }

        foreach (var item in EnumerateItems())
        {
            if (item.IsSynthetic)
            {
                continue;
            }

            var (hasReschedule, expectedStartAt) = GetPendingReschedule(item.Id);

            item.ApplyPendingOperation(
                FindOutboxOperation(item.Id),
                hasReschedule,
                expectedStartAt);
        }

        SyncSyntheticCreateCards();
        NotifyViewState();
    }

    /// <summary>
    /// Накладывает последний прочитанный снимок очереди на строку.
    /// </summary>
    private void ApplyOutboxOverlay(BookingListItem item)
    {
        var (hasReschedule, expectedStartAt) = GetPendingReschedule(item.Id);

        item.ApplyPendingOperation(
            FindOutboxOperation(item.Id),
            hasReschedule,
            expectedStartAt);
    }

    /// <summary>
    /// Ищет ожидающий перенос брони и его ожидаемое время.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Перенос может стоять за отменой той же сущности: голова очереди — отмена, но действия
    /// брони всё равно должны быть заблокированы до решения по переносу, а ожидаемое время
    /// берётся из самой строки переноса, а не из головы.
    /// </para>
    /// <para>
    /// Если переносов несколько, берётся первая строка в порядке <c>seq</c>: именно она
    /// уйдёт на сервер следующей. Битый payload не роняет строку — ожидаемое время тогда
    /// неизвестно, а состояние ожидания остаётся.
    /// </para>
    /// </remarks>
    /// <param name="bookingId">Идентификатор брони.</param>
    /// <returns>
    /// Признак переноса в снимке очереди и ожидаемое время из его payload либо <c>null</c>.
    /// </returns>
    private (bool HasPendingReschedule, DateTimeOffset? ExpectedStartAt) GetPendingReschedule(
        Guid bookingId)
    {
        var key = OutboxEntityKeys.Booking(bookingId);

        foreach (var operation in _outboxOperations)
        {
            if (operation.Kind != OutboxOperationKind.RescheduleBooking
                || !string.Equals(operation.EntityKey, key, StringComparison.Ordinal))
            {
                continue;
            }

            var expectedStartAt = BookingSlotOverlay.TryReadRescheduleBooking(
                operation,
                out var payload)
                    ? payload.StartAt
                    : (DateTimeOffset?)null;

            return (true, expectedStartAt);
        }

        return (false, null);
    }

    /// <summary>
    /// Ищет операцию очереди по брони.
    /// </summary>
    /// <remarks>
    /// <see cref="_outboxOperations"/> уже в порядке <c>seq</c>, поэтому первая подходящая
    /// строка — голова сущности: именно она и показывает состояние, пока за ней ждёт следующая.
    /// </remarks>
    private OutboxOperation? FindOutboxOperation(Guid bookingId)
    {
        var key = OutboxEntityKeys.Booking(bookingId);

        foreach (var operation in _outboxOperations)
        {
            if (string.Equals(operation.EntityKey, key, StringComparison.Ordinal))
            {
                return operation;
            }
        }

        return null;
    }

    /// <summary>
    /// Пересобирает синтетические карточки ожидающих заявок на создание.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Карточка — только оверлей очереди, а не строка кэша: она живёт, пока операция
    /// <c>CreateBooking</c> есть в хранилище, и удаляется, когда сервер подтвердил заявку или
    /// человек удалил её. Появление настоящей брони с теми же услугами, салоном и временем
    /// скрывает синтетику даже при задержавшейся строке очереди, поэтому две карточки на один
    /// визит не показываются.
    /// </para>
    /// <para>
    /// Синтетика всегда кладётся в «Предстоящие» и не попадает в историю: неподтверждённая
    /// заявка не является визитом. Порядок внутри месяца — по времени начала.
    /// </para>
    /// </remarks>
    private void SyncSyntheticCreateCards()
    {
        foreach (var state in new[] { _upcoming, _history })
        {
            foreach (var group in state.Groups.ToList())
            {
                foreach (var item in group.Where(candidate => candidate.IsSynthetic).ToList())
                {
                    group.Remove(item);
                }

                if (group.Count == 0)
                {
                    state.Groups.Remove(group);
                }
            }
        }

        foreach (var operation in _outboxOperations)
        {
            if (operation.Kind != OutboxOperationKind.CreateBooking
                || !BookingSlotOverlay.TryReadCreateBooking(operation, out var payload))
            {
                continue;
            }

            if (HasMatchingServerBooking(payload))
            {
                continue;
            }

            InsertItemInOrder(_upcoming, new BookingListItem(payload, operation, Now()));
        }

        UpdateNextBadge();
    }

    /// <summary>
    /// Есть ли в списке серверная бронь, в которую уже превратилась заявка на создание.
    /// </summary>
    /// <param name="payload">Payload заявки.</param>
    /// <returns><c>true</c>, если активная серверная бронь совпадает по мастеру, услуге, салону и времени.</returns>
    private bool HasMatchingServerBooking(CreateBookingPayload payload) =>
        EnumerateItems().Any(item =>
            !item.IsSynthetic
            && item.BarberProfileId == payload.BarberProfileId
            && item.BarberServiceId == payload.BarberServiceId
            && item.SalonId == payload.SalonId
            && item.StartAt == payload.StartAt
            && item.Status is BookingStatus.Pending or BookingStatus.Confirmed);

    /// <summary>
    /// Вставляет строку в её месяц по времени начала, не ломая порядок серверных записей.
    /// </summary>
    /// <param name="state">Вкладка, куда добавляется строка.</param>
    /// <param name="item">Новая строка.</param>
    private static void InsertItemInOrder(BookingListState state, BookingListItem item)
    {
        var group = state.Groups.FirstOrDefault(candidate => candidate.Key == item.MonthKey);

        if (group is null)
        {
            var created = new BookingMonthGroup(item.MonthKey, item.MonthTitle);
            created.Add(item);

            var groupIndex = 0;

            while (groupIndex < state.Groups.Count
                && string.CompareOrdinal(state.Groups[groupIndex].Key, item.MonthKey) < 0)
            {
                groupIndex++;
            }

            state.Groups.Insert(groupIndex, created);

            return;
        }

        var itemIndex = 0;

        while (itemIndex < group.Count && group[itemIndex].StartAt <= item.StartAt)
        {
            itemIndex++;
        }

        group.Insert(itemIndex, item);
    }

    /// <summary>
    /// Читает непрочитанные квитанции текущего владельца и обновляет строку результата.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Вызывается при появлении вкладки, после загрузки списка и по событиям очереди/delta.
    /// Квитанция создания, чья бронь уже видна в списке, не показывается отдельной строкой:
    /// результат уже перед человеком, а повтор был бы дублем; она отмечается прочитанной.
    /// Квитанция переноса показывается всегда, пока человек её не подтвердит: видимая строка
    /// может ещё нести старое время, и по одному идентификатору результат не поглощается.
    /// </para>
    /// <para>
    /// Любой сбой хранилища, кроме отмены, гасится: квитанция — вспомогательный результат и
    /// не должна ломать список. Смена аккаунта во время чтения отбрасывает чужой результат.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    internal async Task RefreshReceiptsAsync(CancellationToken cancellationToken = default)
    {
        if (_outboxReceipts is null)
        {
            return;
        }

        if (!IsSignedIn)
        {
            ClearReceiptView();

            return;
        }

        var generation = _session.SessionGeneration;
        IReadOnlyList<OutboxReceipt> receipts;

        try
        {
            receipts = await _outboxReceipts.GetUnseenAsync(cancellationToken);
        }
        catch (Exception)
        {
            // Сервис квитанций сам не бросает наружу сбои хранилища; отмена вызывающего
            // тоже не должна доходить до загрузки списка.
            return;
        }

        if (generation != _session.SessionGeneration || !IsSignedIn)
        {
            return;
        }

        var next = new List<OutboxReceipt>();

        foreach (var receipt in receipts)
        {
            if (receipt.Kind is not (OutboxOperationKind.CreateBooking
                or OutboxOperationKind.RescheduleBooking))
            {
                continue;
            }

            if (_dismissedReceiptIds.Contains(receipt.OperationId))
            {
                continue;
            }

            // Создание подтверждено, и бронь уже видна в списке — строка результата была бы
            // дублем. Перенос так не поглощается: список может всё ещё показывать старое
            // время (ошибка перечитывания, офлайн), и тогда человек потерял бы результат.
            if (receipt.Kind == OutboxOperationKind.CreateBooking && IsCreateBookingVisible(receipt))
            {
                _dismissedReceiptIds.Add(receipt.OperationId);
                await MarkReceiptSeenAsync(receipt.OperationId, cancellationToken);

                continue;
            }

            next.Add(receipt);
        }

        _unseenReceipts.Clear();
        _unseenReceipts.AddRange(next);
        UpdateReceiptMessage();
    }

    /// <summary>
    /// Показана ли уже серверная бронь, созданная квитанцией.
    /// </summary>
    /// <remarks>
    /// Проверка используется только для <c>CreateBooking</c>: у переноса видимая строка может
    /// нести старое время, и поглощать его квитанцию по одному идентификатору нельзя.
    /// </remarks>
    /// <param name="receipt">Квитанция подтверждённого создания брони.</param>
    /// <returns><c>true</c>, если серверная строка этой брони уже видна.</returns>
    private bool IsCreateBookingVisible(OutboxReceipt receipt) =>
        receipt.BookingId is { } bookingId
        && EnumerateItems().Any(item => !item.IsSynthetic && item.Id == bookingId);

    /// <summary>
    /// Показывает первую непрочитанную квитанцию либо убирает строку результата.
    /// </summary>
    private void UpdateReceiptMessage()
    {
        var message = _unseenReceipts.Count > 0
            ? BookingOutboxText.ReceiptText(_unseenReceipts[0])
            : null;

        ReceiptMessage = string.IsNullOrEmpty(message) ? null : message;
    }

    /// <summary>
    /// Убирает строку результата из памяти экрана, не трогая хранилище.
    /// </summary>
    private void ClearReceiptView()
    {
        _unseenReceipts.Clear();
        UpdateReceiptMessage();
    }

    /// <summary>
    /// Отмечает квитанцию прочитанной, не давая сбою хранилища подняться в экран.
    /// </summary>
    /// <param name="operationId">Идентификатор операции квитанции.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task MarkReceiptSeenAsync(
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (_outboxReceipts is null)
        {
            return;
        }

        try
        {
            await _outboxReceipts.MarkSeenAsync(operationId, cancellationToken);
        }
        catch (Exception)
        {
            // Отметка не должна ломать экран: локальный список уже скрыл результат.
        }
    }

    /// <summary>
    /// Применяет подтверждённый сервером эффект операции очереди.
    /// </summary>
    private void ApplyCompletedEffect(OutboxOperation operation)
    {
        if (operation.Kind == OutboxOperationKind.CreateBooking)
        {
            // Подтверждённая заявка превращается в серверную бронь: синтетическая карточка
            // исчезает сразу, даже если чтение очереди для пересборки наложения не удалось.
            var synthetic = EnumerateItems().FirstOrDefault(item =>
                item.IsSynthetic && item.PendingOperationId == operation.Id);

            if (synthetic is not null)
            {
                RemoveItem(synthetic);
                UpdateNextBadge();
            }

            // Серверная бронь может прийти в «Предстоящие» позже, в том числе пока открыта
            // история: вкладка должна перечитаться при следующем показе.
            _upcoming.IsDirty = true;

            return;
        }

        if (operation.Kind == OutboxOperationKind.RescheduleBooking)
        {
            // Сервер подтвердил перенос: ожидание снимается, а новое время придёт из
            // перечитанного списка. Если наложение уже пересобрано, строка операции другая.
            var item = EnumerateItems().FirstOrDefault(candidate =>
                candidate.PendingOperationId == operation.Id);

            if (item is not null)
            {
                var (hasReschedule, expectedStartAt) = GetPendingReschedule(item.Id);

                item.ApplyPendingOperation(null, hasReschedule, expectedStartAt);
            }

            // Новая дата может перенести визит в другой месяц и даже в другую вкладку.
            _upcoming.IsDirty = true;
            _history.IsDirty = true;

            return;
        }

        if (operation.Kind == OutboxOperationKind.BookingCancel)
        {
            var item = FindItem(operation.EntityKey);

            if (item is null)
            {
                return;
            }

            var moment = item.MomentText;

            RemoveItem(item);
            UpdateNextBadge();
            Announcement = BookingText.CancelAnnouncement(moment);
            MarkHistoryDirty();

            return;
        }

        if (operation.Kind == OutboxOperationKind.ReviewCreate)
        {
            // Кнопку и «Отзыв отправлен» обновит тихое перечитывание по данным сервера.
            Announcement = BookingText.ReviewSubmittedAnnouncement;
            MarkHistoryDirty();
        }
    }

    /// <summary>
    /// Ищет строку по ключу сущности очереди.
    /// </summary>
    private BookingListItem? FindItem(string entityKey) =>
        EnumerateItems().FirstOrDefault(item =>
            string.Equals(OutboxEntityKeys.Booking(item.Id), entityKey, StringComparison.Ordinal));

    /// <summary>
    /// Нужно ли перечитать список после терминального отказа операции.
    /// </summary>
    /// <remarks>
    /// <c>409 booking.cancel.invalidStatus</c> и <c>404 booking.notFound</c> значат, что строка
    /// устарела; <c>409 review.add.uniqueViolation</c> — что отзыв уже есть на сервере.
    /// </remarks>
    private static bool NeedsRefreshAfterFailure(OutboxOperation operation)
    {
        var code = operation.LastErrorCode;
        var codes = operation.LastErrorCodes;

        bool Has(string candidate) =>
            string.Equals(code, candidate, StringComparison.Ordinal)
            || codes.Contains(candidate, StringComparer.Ordinal);

        return operation.Kind switch
        {
            OutboxOperationKind.BookingCancel =>
                Has("booking.cancel.invalidStatus") || Has("booking.notFound"),
            OutboxOperationKind.ReviewCreate => Has("review.add.uniqueViolation"),
            OutboxOperationKind.CreateBooking =>
                Has("booking.create.idempotencyKeyConflict") || Has("booking.notFound"),
            OutboxOperationKind.RescheduleBooking =>
                Has("booking.notFound") || Has("booking.reschedule.idempotencyConflict"),
            _ => false,
        };
    }

    /// <summary>
    /// Тихо перечитывает активный список после события очереди, не более одного раза одновременно.
    /// </summary>
    private async Task RefreshAfterOutboxAsync()
    {
        if (_isOutboxRefreshRunning)
        {
            _isOutboxRefreshPending = true;

            return;
        }

        _isOutboxRefreshRunning = true;

        try
        {
            do
            {
                _isOutboxRefreshPending = false;

                if (!IsSignedIn || _userId is null)
                {
                    return;
                }

                await LoadFirstPageAsync(ActiveState, FirstPageMode.Silent, CancellationToken.None);
            }
            while (_isOutboxRefreshPending);
        }
        finally
        {
            _isOutboxRefreshRunning = false;
        }
    }

    /// <summary>
    /// Ключ снимка вкладки в локальном кэше: курсора в ключе нет, он лежит в самом снимке.
    /// </summary>
    /// <param name="scope">Вкладка списка.</param>
    /// <returns>Ключ пользовательского пространства кэша.</returns>
    private static string CacheKeyFor(BookingScope scope) =>
        CacheKeys.User(scope == BookingScope.Upcoming ? "bookings:upcoming" : "bookings:past");

    /// <summary>
    /// Читает первую страницу вкладки через ридер: онлайн — с записью снимка, офлайн — из него.
    /// </summary>
    /// <param name="state">Вкладка: её скоуп, строки и поколение ответов.</param>
    /// <param name="userId">Пользователь, от имени которого читаем.</param>
    /// <param name="generation">Поколение ответов на старте чтения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Снимок первой страницы и признак, что он взят из кэша.</returns>
    private async Task<OfflineResult<BookingsCacheSnapshot>> ReadFirstPageAsync(
        BookingListState state,
        Guid userId,
        int generation,
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            var page = await _bookingsApi.GetBookingsAsync(
                state.Scope,
                userId,
                cursor: null,
                PageSize,
                cancellationToken);

            return new OfflineResult<BookingsCacheSnapshot>(
                new BookingsCacheSnapshot(page.Items, page.NextCursor),
                FromCache: false,
                SavedAt: null);
        }

        return await _offline.ReadAsync(
            CacheKeyFor(state.Scope),
            async token =>
            {
                var page = await _bookingsApi.GetBookingsAsync(
                    state.Scope,
                    userId,
                    cursor: null,
                    PageSize,
                    token);

                if (generation != state.Generation)
                {
                    // Пока страница летела, вкладку перечитали, скрыли или аккаунт сбросили:
                    // ответ устарел, и снимок из него затёр бы более свежие или чужие данные.
                    // Ридер не должен его записывать; экран этот сбой не покажет.
                    throw new HttpRequestException("Страница записей устарела.");
                }

                return new BookingsCacheSnapshot(page.Items, page.NextCursor);
            },
            CacheDurations.UserData,
            cancellationToken);
    }

    /// <summary>
    /// Читает следующую страницу вкладки и обновляет снимок уже загруженного.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Догрузка бывает только онлайн. Снимок пишется после успешной страницы и содержит уже
    /// весь показанный список с новым курсором; без этого офлайн-восстановление потеряло бы
    /// догруженные строки.
    /// </para>
    /// <para>
    /// Сохранённая копия здесь — не ответ «Дальше», а признак, что сеть страницу не дала.
    /// Поэтому при признаке кэша наружу уходит исходный сбой (или транспорт, если сеть не
    /// трогали вовсе): экран покажет прежнюю ошибку догрузки, строки и курсор останутся.
    /// </para>
    /// </remarks>
    /// <param name="state">Вкладка, чью страницу читаем: из её строк собирается снимок.</param>
    /// <param name="generation">Поколение ответов на старте чтения.</param>
    /// <param name="userId">Пользователь, от имени которого читаем.</param>
    /// <param name="cursor">Курсор следующей страницы.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Снимок после догрузки и признак, что он взят из кэша.</returns>
    private async Task<OfflineResult<BookingsCacheSnapshot>> ReadNextPageAsync(
        BookingListState state,
        int generation,
        Guid userId,
        string cursor,
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            var page = await _bookingsApi.GetBookingsAsync(
                state.Scope,
                userId,
                cursor,
                PageSize,
                cancellationToken);

            return new OfflineResult<BookingsCacheSnapshot>(
                new BookingsCacheSnapshot(page.Items, page.NextCursor),
                FromCache: false,
                SavedAt: null);
        }

        Exception? failure = null;

        var result = await _offline.ReadAsync(
            CacheKeyFor(state.Scope),
            async token =>
            {
                try
                {
                    var page = await _bookingsApi.GetBookingsAsync(
                        state.Scope,
                        userId,
                        cursor,
                        PageSize,
                        token);

                    if (generation != state.Generation || state.NextCursor != cursor)
                    {
                        // Список успели перечитать или курсор сдвинулся: страница устарела,
                        // и её снимок затёр бы уже показанное. Ридер не должен его писать;
                        // экран этот сбой тоже не покажет.
                        throw new HttpRequestException("Страница записей устарела.");
                    }

                    return MergeSnapshot(state, page);
                }
                catch (Exception exception)
                {
                    // Ридер сам решит, отдавать ли кэш; исходный сбой нужен, чтобы вернуть
                    // экрану тот же вид отказа и текст, что был бы без кэша.
                    failure = exception;
                    throw;
                }
            },
            CacheDurations.UserData,
            cancellationToken);

        if (!result.FromCache)
        {
            return result;
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        // Сеть не трогали (подсказка «офлайн»): для догрузки это обычный транспортный сбой.
        throw new HttpRequestException("Сети нет, а следующая страница не загружена.");
    }

    /// <summary>
    /// Собирает снимок «все показанные строки + новый курсор» после успешной догрузки.
    /// </summary>
    /// <remarks>
    /// В снимок попадает состояние строк на экране, а не исходный ответ первой страницы:
    /// перенесённый визит и оставленный отзыв должны пережить офлайн-восстановление. Строка,
    /// уже показанная, второй раз не добавляется — повтор упавшей догрузки может вернуть ту же
    /// страницу.
    /// </remarks>
    /// <param name="state">Вкладка с уже показанными строками.</param>
    /// <param name="page">Успешный ответ следующей страницы.</param>
    /// <returns>Кумулятивный снимок вкладки.</returns>
    private static BookingsCacheSnapshot MergeSnapshot(
        BookingListState state,
        PagedResponse<BookingResponse> page)
    {
        var items = new List<BookingResponse>(state.ItemCount + page.Items.Count);
        var known = new HashSet<Guid>();

        foreach (var item in state.Groups.SelectMany(group => group))
        {
            if (item.IsSynthetic)
            {
                // Неподтверждённая заявка не попадает в снимок серверных записей этапа 1:
                // иначе после перезапуска она выглядела бы как обычная бронь.
                continue;
            }

            known.Add(item.Id);
            items.Add(item.Booking with
            {
                StartAt = item.StartAt,
                EndAt = item.EndAt,
                HasReview = item.HasReview,
            });
        }

        foreach (var booking in page.Items)
        {
            if (known.Add(booking.Id))
            {
                items.Add(booking);
            }
        }

        return new BookingsCacheSnapshot(items, page.NextCursor);
    }

    /// <summary>
    /// Пересчитывает пометку о сохранённых данных по тому, что реально показано.
    /// </summary>
    /// <remarks>
    /// Берётся самая ранняя дата сохранения среди снимка активной вкладки и карточек её строк.
    /// Карточка мастера общая для обеих вкладок, но в расчёт идёт, только пока её строка видна:
    /// скрытая вкладка не должна держать пометку. <c>/me</c> вспомогательный и в расчёт не
    /// входит, а пустой снимок из кэша — тоже показанный ответ, поэтому пометку ставит.
    /// </remarks>
    private void UpdateOfflineNotice()
    {
        var state = ActiveState;
        var earliest = state.CachedSavedAt;

        foreach (var item in state.Groups.SelectMany(group => group))
        {
            if (item.IsSynthetic
                || !_profileSavedAt.TryGetValue(item.BarberProfileId, out var savedAt)
                || savedAt is not { } profileSavedAt)
            {
                continue;
            }

            if (earliest is not { } current || profileSavedAt < current)
            {
                earliest = profileSavedAt;
            }
        }

        if (earliest == _offlineSavedAt)
        {
            return;
        }

        _offlineSavedAt = earliest;
        OnPropertyChanged(nameof(OfflineNotice));
        OnPropertyChanged(nameof(HasOfflineNotice));
    }

    /// <summary>
    /// Читает <c>/me</c>: идентификатор нужен для <c>userId</c> в списке.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>401</c> по-прежнему гасит сессию. Остальные сбои сведены классификатором: таймаут
    /// транспорта теперь показывает «нет связи», а не исчезает как отмена.
    /// </para>
    /// <para>
    /// Повторяемый сбой <c>/me</c> запускает цикл сам: на холодном старте без сети это
    /// единственное чтение экрана, и без него список не начнётся никогда. Повтор несёт
    /// параметрический <c>/me</c>, а не запрос, собранный из состояния экрана, поэтому
    /// правки вкладки его не подменяют.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если пользователь известен.</returns>
    private async Task<bool> LoadUserIdAsync(CancellationToken cancellationToken)
    {
        var kind = await LoadUserIdCoreAsync(cancellationToken);

        if (kind != ApiFailureKind.None)
        {
            // Сбой пришёл, пока вкладка видна: цикл может повторить /me и первое чтение сам.
            // Если он уже работает, Start ничего не сделает — второй цикл удвоил бы запросы.
            TryStartAutoRetry();

            return false;
        }

        // Пока /me уже читался, второй запрос не начинается: пользователя загрузит тот,
        // кто читает его сейчас. Для этого вызова пользователь ещё не известен.
        return _userId is not null;
    }

    /// <summary>
    /// Читает <c>/me</c>, запоминает вид сбоя и не запускает цикл сам.
    /// </summary>
    /// <remarks>
    /// Отделено от <see cref="LoadUserIdAsync"/>: попытке цикла нужен именно вид сбоя, чтобы
    /// решить, продолжать ли повторы. Запуск цикла остаётся у вызывающего: попытка выполняется
    /// уже внутри работающего цикла, и второй <c>Start</c> ей не нужен. Пока чтение в полёте,
    /// второй параллельный <c>/me</c> не начинается: на холодном старте появление вкладки и
    /// попытка цикла могут прийти одновременно.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>
    /// Вид сбоя; <see cref="ApiFailureKind.None"/>, если пользователь известен или чтение уже идёт.
    /// </returns>
    private async Task<ApiFailureKind> LoadUserIdCoreAsync(CancellationToken cancellationToken)
    {
        if (_isUserIdLoading)
        {
            return ApiFailureKind.None;
        }

        _isUserIdLoading = true;

        try
        {
            var generation = _session.SessionGeneration;

            var me = _offline is null
                ? await _accountApi.GetMeAsync(cancellationToken)
                : (await _offline.ReadAsync(
                    CacheKeys.User(CacheKeys.AuthMe),
                    token => _accountApi.GetMeAsync(token),
                    CacheDurations.UserData,
                    cancellationToken)).Value;

            if (generation != _session.SessionGeneration)
            {
                // Пока читали /me, аккаунт сменился: ответ относится к прошлому пользователю.
                return ApiFailureKind.None;
            }

            _userId = me.Id;
            _userIdGeneration = generation;
            _userIdFailureKind = ApiFailureKind.None;

            return ApiFailureKind.None;
        }
        catch (Exception exception)
        {
            var kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind == ApiFailureKind.None)
            {
                return ApiFailureKind.None;
            }

            if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Unauthorized })
            {
                await EndSessionAsync();

                return kind;
            }

            ActiveState.Error = kind == ApiFailureKind.Transport
                ? NetworkErrorText
                : exception is BarberSearchApiException apiException
                    ? DescribeFailure(apiException, LoadErrorText)
                    : LoadErrorText;

            // Вид сбоя хранится вместе с причиной: без него прежний повторяемый вид
            // пережил бы этот отказ и «Повторить» снова запустил бы цикл.
            ActiveState.FailureKind = kind;
            _userIdFailureKind = kind;
            NotifyViewState();

            return kind;
        }
        finally
        {
            _isUserIdLoading = false;
        }
    }

    /// <summary>
    /// Загружает карточки незакэшированных мастеров, не больше четырёх одновременно.
    /// </summary>
    /// <remarks>
    /// Один упавший профиль не ломает список: строка остаётся с подписями-заглушками,
    /// а под списком появляется сноска. Повторно тот же мастер не запрашивается — в том
    /// числе после ошибки, иначе один мёртвый профиль тормозил бы каждую страницу.
    /// </remarks>
    private async Task ResolveProfilesAsync(IEnumerable<Guid> barberProfileIds)
    {
        var missing = barberProfileIds
            .Distinct()
            .Where(id => !_profiles.ContainsKey(id))
            .ToList();

        foreach (var chunk in missing.Chunk(MaxParallelProfiles))
        {
            await Task.WhenAll(chunk.Select(FetchProfileAsync));
        }
    }

    /// <summary>
    /// Загружает одну карточку мастера и применяет её к строкам обеих вкладок.
    /// </summary>
    private async Task FetchProfileAsync(Guid barberProfileId)
    {
        try
        {
            if (_offline is null)
            {
                var profile = await _barberApi.GetBarberProfileAsync(barberProfileId);

                _profiles[barberProfileId] = profile;
                _profileSavedAt[barberProfileId] = null;
                ApplyProfile(barberProfileId, profile);

                return;
            }

            var result = await _offline.ReadAsync(
                CacheKeys.Public(CacheKeys.BarberProfile(barberProfileId)),
                token => _barberApi.GetBarberProfileAsync(barberProfileId, token),
                CacheDurations.PublicCard,
                CancellationToken.None);

            _profiles[barberProfileId] = result.Value;
            _profileSavedAt[barberProfileId] = result.FromCache ? result.SavedAt : null;
            ApplyProfile(barberProfileId, result.Value);
        }
        catch (BarberSearchApiException)
        {
            RecordProfileFailure(barberProfileId);
        }
        catch (HttpRequestException)
        {
            RecordProfileFailure(barberProfileId);
        }
        catch (OperationCanceledException)
        {
            RecordProfileFailure(barberProfileId);
        }
        catch (InvalidOperationException)
        {
            // Пустой ответ сервера: для экрана это та же недоступная карточка.
            RecordProfileFailure(barberProfileId);
        }
    }

    /// <summary>
    /// Запоминает, что карточку получить не удалось, и показывает сноску под списком.
    /// </summary>
    private void RecordProfileFailure(Guid barberProfileId)
    {
        _profiles[barberProfileId] = null;
        _profileSavedAt[barberProfileId] = null;
        ShowProfilesWarning = true;

        ApplyProfile(barberProfileId, null);
    }

    /// <summary>
    /// Применяет карточку (или её отсутствие) ко всем строкам этого мастера.
    /// </summary>
    /// <remarks>
    /// Пояс салона приходит только с карточкой, а заголовок месяца считается в поясе салона.
    /// Поэтому после ответа проверяется, не переехала ли строка в соседний месяц: визит
    /// в 22:30 UTC 30 ноября — это уже 1 декабря в Москве. Пересобираются только группы с
    /// несовпавшим ключом, обычный ответ карточки список не трогает.
    /// </remarks>
    private void ApplyProfile(Guid barberProfileId, BarberProfileResponse? profile)
    {
        var applied = false;

        foreach (var item in EnumerateItems())
        {
            if (!item.IsSynthetic && item.BarberProfileId == barberProfileId)
            {
                item.ApplyProfile(profile);
                applied = true;
            }
        }

        if (!applied)
        {
            return;
        }

        RegroupIfNeeded(_upcoming);
        RegroupIfNeeded(_history);
        UpdateNextBadge();
        UpdateOfflineNotice();
    }

    /// <summary>
    /// Пересобирает группы месяцев, если пояс салона перенёс строку в другой месяц.
    /// </summary>
    private static void RegroupIfNeeded(BookingListState state)
    {
        if (!state.Groups.Any(group => group.Any(item => group.Key != item.MonthKey)))
        {
            return;
        }

        var items = state.Groups.SelectMany(group => group).ToList();

        state.Groups.Clear();

        foreach (var item in items)
        {
            AppendItem(state, item);
        }
    }

    /// <summary>
    /// Применяет уже загруженную карточку к новой строке, не ходя в сеть.
    /// </summary>
    private void ApplyCachedProfile(BookingListItem item)
    {
        if (item.IsSynthetic)
        {
            // Синтетическая заявка показывает снимок названий из payload; карточка мастера
            // не должна перетереть его, пока серверная бронь ещё не пришла.
            return;
        }

        if (_profiles.TryGetValue(item.BarberProfileId, out var profile))
        {
            item.ApplyProfile(profile);
        }
    }

    /// <summary>
    /// Перебирает строки обеих вкладок.
    /// </summary>
    private IEnumerable<BookingListItem> EnumerateItems() =>
        _upcoming.Groups.SelectMany(group => group).Concat(_history.Groups.SelectMany(group => group));

    /// <summary>
    /// Гасит сессию и возвращает гейт: токен мёртв, дальше requests бессмысленны.
    /// </summary>
    private async Task EndSessionAsync()
    {
        ApplySignedOutState();

        await _session.ClearAsync(CancellationToken.None);

        IsSessionExpired = true;
    }

    /// <summary>
    /// Возвращает список в исходное состояние, сдвигая поколение.
    /// </summary>
    private static void ResetState(BookingListState state)
    {
        state.Generation++;
        state.Groups.Clear();
        state.NextCursor = null;
        state.HasLoaded = false;
        state.IsDirty = false;
        state.IsFirstLoading = false;
        state.IsLoadingMore = false;
        state.Error = null;
        state.LoadMoreError = null;
        state.LoadMoreFailureKind = ApiFailureKind.None;
        state.FailureKind = ApiFailureKind.None;
        state.CachedSavedAt = null;
    }

    /// <summary>
    /// Переводит сбой API в текст, не показывая английский <c>detail</c>.
    /// </summary>
    private static string DescribeFailure(BarberSearchApiException exception, string fallback) =>
        exception.StatusCode == HttpStatusCode.TooManyRequests ? TooManyRequestsText : fallback;

    /// <summary>
    /// Текущий момент по часам приложения.
    /// </summary>
    private DateTimeOffset Now() => _timeProvider.GetUtcNow();

    /// <summary>
    /// Поднимает уведомления обо всех вычисляемых свойствах экрана.
    /// </summary>
    private void NotifyViewState()
    {
        OnPropertyChanged(nameof(ActiveGroups));
        OnPropertyChanged(nameof(IsUpcomingSelected));
        OnPropertyChanged(nameof(IsHistorySelected));
        OnPropertyChanged(nameof(ShowGate));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyDescription));
        OnPropertyChanged(nameof(IsLoadingMore));
        OnPropertyChanged(nameof(CanLoadMore));
        OnPropertyChanged(nameof(ShowLoadMoreError));
        UpdateOfflineNotice();
    }

    /// <summary>
    /// Вкладки экрана «Записи».
    /// </summary>
    private enum BookingsTab
    {
        Upcoming,
        History,
    }

    /// <summary>
    /// Режим загрузки первой страницы: показать индикатор, обновить молча или повторить в фоне.
    /// </summary>
    private enum FirstPageMode
    {
        Initial,

        Silent,

        /// <summary>
        /// Попытка цикла автоповтора: как <see cref="Silent"/>, но ошибка не стирается до ответа.
        /// </summary>
        /// <remarks>
        /// Иначе карточка с причиной и «Повторить» исчезала бы на каждой паузе, и человек видел
        /// бы мигание пустого экрана вместо того, что уже знает.
        /// </remarks>
        Retry,
    }

    /// <summary>
    /// Режим догрузки следующей страницы: обычная по прокрутке или тихая попытка цикла.
    /// </summary>
    /// <remarks>
    /// Третьего режима нет: кнопка «Повторить» в футере останавливает цикл и читает страницу
    /// обычным режимом — для неё это и есть «повторить сейчас», с индикатором и свежим ответом.
    /// </remarks>
    private enum LoadMoreMode
    {
        /// <summary>
        /// Обычная догрузка: индикатор, старая ошибка стирается, потому что её сменил жест.
        /// </summary>
        Normal,

        /// <summary>
        /// Тихая попытка цикла: причина и строки остаются, ответ решает исход.
        /// </summary>
        Retry,
    }

    /// <summary>
    /// Состояние одной вкладки: строки, курсор, ошибки и поколение ответов.
    /// </summary>
    private sealed class BookingListState(BookingScope scope, ObservableCollection<BookingMonthGroup> groups)
    {
        /// <summary>
        /// Скоуп запроса сервера.
        /// </summary>
        public BookingScope Scope { get; } = scope;

        /// <summary>
        /// Группы месяцев этой вкладки.
        /// </summary>
        public ObservableCollection<BookingMonthGroup> Groups { get; } = groups;

        /// <summary>
        /// Курсор следующей страницы; <c>null</c> — страниц больше нет.
        /// </summary>
        public string? NextCursor { get; set; }

        /// <summary>
        /// Момент сохранения снимка, из которого показаны строки; <c>null</c> — строки свежие.
        /// </summary>
        /// <remarks>
        /// Не сбрасывается неудачным обновлением или догрузкой: показанные из кэша строки
        /// остаются на экране и после сбоя. Сбрасывается свежей первой страницей и сбросом
        /// аккаунта.
        /// </remarks>
        public DateTimeOffset? CachedSavedAt { get; set; }

        /// <summary>
        /// Первая страница уже загружалась.
        /// </summary>
        public bool HasLoaded { get; set; }

        /// <summary>
        /// Список устарел после действия и перечитается при открытии вкладки.
        /// </summary>
        public bool IsDirty { get; set; }

        /// <summary>
        /// Идёт первая загрузка: показывается индикатор, пустое состояние скрыто.
        /// </summary>
        public bool IsFirstLoading { get; set; }

        /// <summary>
        /// Идёт догрузка следующей страницы.
        /// </summary>
        public bool IsLoadingMore { get; set; }

        /// <summary>
        /// Ошибка первой страницы; <c>null</c>, когда ошибки нет.
        /// </summary>
        public string? Error { get; set; }

        /// <summary>
        /// Вид последнего сбоя первой страницы: по нему решает цикл автоповтора.
        /// </summary>
        public ApiFailureKind FailureKind { get; set; }

        /// <summary>
        /// Ошибка догрузки; <c>null</c>, когда догрузка прошла.
        /// </summary>
        public string? LoadMoreError { get; set; }

        /// <summary>
        /// Вид последнего сбоя догрузки: по нему решает цикл автоповтора.
        /// </summary>
        /// <remarks>
        /// Хранится рядом с текстом ошибки, а не в общем поле первой страницы: у двух чтений
        /// разные сбои, и терминальный отказ догрузки не должен ни отменять повтор первой
        /// страницы, ни оживлять свой цикл после повторяемого сбоя.
        /// </remarks>
        public ApiFailureKind LoadMoreFailureKind { get; set; }

        /// <summary>
        /// Сколько серверных строк уже загружено: больше страницы — список догружали.
        /// </summary>
        /// <remarks>
        /// Синтетические заявки на создание не считаются: они не пришли со страницы сервера и
        /// не должны отключать тихое обновление списка, пока ждут подтверждения.
        /// </remarks>
        public int ItemCount => Groups.Sum(group => group.Count(item => !item.IsSynthetic));

        /// <summary>
        /// Поколение ответов: старый ответ после смены вкладки или обновления отбрасывается.
        /// </summary>
        public int Generation { get; set; }
    }
}
