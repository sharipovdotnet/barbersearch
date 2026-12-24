using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.Bookings.Barber;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Barber;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Вид кабинета мастера: лента выбранного дня или история.
/// </summary>
public enum BarberBookingsView
{
    /// <summary>
    /// «Записи»: визиты выбранного дня и полоса дат.
    /// </summary>
    Schedule,

    /// <summary>
    /// «История»: второй серверный скоуп.
    /// </summary>
    Past,
}

/// <summary>
/// Запрос на запись клиента в свободное окно дня.
/// </summary>
/// <param name="Date">Календарная дата дня в поясе устройства.</param>
/// <param name="StartAt">Начало окна — желаемое начало визита.</param>
public sealed record BarberGapRequest(DateOnly Date, DateTimeOffset StartAt);

/// <summary>
/// Раздел «Записи» кабинета мастера: лента выбранного дня, история и пять действий над визитом.
/// </summary>
/// <remarks>
/// <para>
/// Кабинет повторяет веб (<c>frontend/src/pages/barber-cabinet-page.tsx</c>): сегодняшний
/// день — не отдельный запрос, а слияние первых страниц «Ближайших» и «Истории» по
/// календарной дате устройства, с дедупликацией по идентификатору (строка из «Ближайших»
/// свежее), сортировкой по началу и окнами не короче двадцати минут. В ленту дня попадают
/// только живые записи: завершённые, отменённые и неявки остаются в «Истории». Записи
/// будущего дня берутся из загруженных страниц «Ближайших» по той же календарной дате.
/// </para>
/// <para>
/// Дата дня считается в поясе устройства, как в вебе: мастер смотрит свой телефон.
/// Это осознанное отличие от слота и времени визита, которые всегда в поясе салона:
/// календарь дня принадлежит человеку, а время визита — салону.
/// </para>
/// <para>
/// У каждого скоупа свой цикл автоповтора первого чтения: сбой «Ближайших» не должен
/// перечитывать историю, и наоборот. Оба цикла останавливаются в <see cref="Deactivate"/>:
/// страница кабинета уходит на дочерний экран, Shell не поднимает <c>OnDisappearing</c>,
/// и повтор без остановки ходил бы в сеть под чужой страницей. Первая страница
/// «Ближайших» — только начало списка, поэтому для полосы дат и выбранного дня раздел
/// догружает следующие страницы, пока данные не покроют нужный день или сервер не отдаст
/// последнюю страницу.
/// </para>
/// <para>
/// Действия не оптимистичны: сервер отвечает <c>204</c> без тела, и строка применяет
/// результат только после успеха. <c>409</c> показывает причину в строке — «Запись уже
/// изменилась — обновите список.»; список перечитывается свайпом-обновлением
/// (<c>RefreshView</c>/<c>RefreshCommand</c>) или тридцатисекундным обновлением, отдельной
/// кнопки для этого нет.
/// </para>
/// </remarks>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "SemaphoreSlim без WaitHandle не держит неуправляемых ресурсов, а ViewModel живёт столько же, сколько экран.")]
public sealed partial class BarberBookingsViewModel : ObservableObject, IBarberCabinetSection
{
    /// <summary>
    /// Размер страницы: совпадает с умолчанием сервера и веба.
    /// </summary>
    public const int PageSize = 20;

    /// <summary>
    /// Минимальное окно, которое стоит показывать: меньше — визуальный шум.
    /// </summary>
    public const int MinVisibleGapMinutes = 20;

    /// <summary>
    /// Предел догрузки страниц «Ближайших»: защищает от бесконечного цикла на сервере,
    /// который всегда отдаёт следующий курсор.
    /// </summary>
    public const int MaxUpcomingPages = 20;

    /// <summary>
    /// Имя ресурса кэша для первой страницы «Ближайших».
    /// </summary>
    private const string UpcomingCacheResource = "barber-bookings:upcoming";

    /// <summary>
    /// Имя ресурса кэша для первой страницы «Истории».
    /// </summary>
    private const string PastCacheResource = "barber-bookings:past";

    private static string LoadErrorText => Loc.T("Не удалось загрузить записи.");
    private static string LoadMoreErrorText => Loc.T("Не удалось загрузить ещё записи.");
    private static string ConfirmFailedText => Loc.T("Не удалось подтвердить запись.");
    private static string CompleteFailedText => Loc.T("Не удалось завершить визит.");
    private static string CancelFailedText => Loc.T("Не удалось отменить запись.");
    private static string NoShowFailedText => Loc.T("Не удалось отметить неявку.");
    private static string NoteFailedText => Loc.T("Не удалось сохранить заметку.");
    private static string PriceFailedText => Loc.T("Не удалось изменить цену визита.");

    private readonly IBarberBookingsApi _bookingsApi;
    private readonly TimeProvider _timeProvider;
    private readonly AutoRetryLoop _upcomingAutoRetry;
    private readonly AutoRetryLoop _pastAutoRetry;
    private readonly BookingListState _upcoming;
    private readonly BookingListState _past;
    private readonly IOfflineReader? _offline;
    private readonly SemaphoreSlim _dataGate = new(1, 1);

    private Guid? _barberProfileId;
    private bool _isVisible;
    private bool _isActivating;
    private bool _isAutoRefreshing;
    private int _isActionRunning;

    /// <summary>
    /// Номер эпохи профиля: растёт, когда раздел переключается на другой профиль.
    /// </summary>
    /// <remarks>
    /// Ответ, начатый до переключения, не должен лечь в данные нового мастера. Эпоха
    /// проверяется после каждого ожидания вместе с поколением списка.
    /// </remarks>
    private int _profileEpoch;

    /// <summary>
    /// Номер запуска активации: старый запуск не сбрасывает признак более нового.
    /// </summary>
    private int _activationVersion;

    /// <summary>
    /// Выбранная календарная дата дня в поясе устройства.
    /// </summary>
    private DateOnly _selectedDate;

    /// <summary>
    /// Номер выбора даты: догрузка, начатая для прошлого выбора, не доливает день поверх нового.
    /// </summary>
    private int _selectedDateVersion;

    /// <summary>
    /// Идёт догрузка страниц под только что выбранную дату: пустое состояние ещё не показывается.
    /// </summary>
    private bool _isSelectingDate;

    /// <summary>
    /// Сколько раз пересборка строк отложена: первый ответ не должен мелькать пустым днём
    /// посреди цепочки страниц.
    /// </summary>
    private int _rebuildDeferral;

    /// <summary>
    /// Момент сохранения данных, которые сейчас показаны из кэша; <c>null</c> — свежие данные.
    /// </summary>
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Момент сохранения показанного снимка «Ближайших»; <c>null</c> — данные свежие.
    /// </summary>
    private DateTimeOffset? _upcomingOfflineSavedAt;

    /// <summary>
    /// Момент сохранения показанного снимка «Истории»; <c>null</c> — данные свежие.
    /// </summary>
    private DateTimeOffset? _pastOfflineSavedAt;

    /// <summary>
    /// Снимок ленты дня: по нему строятся подпись, сводка и строка следующего клиента.
    /// </summary>
    private DaySnapshot _day = DaySnapshot.Empty;

    /// <summary>
    /// Показанный день не проверен до конца: пустое состояние вместо «записей нет» должно
    /// говорить о неполной загрузке. Обновляется только пересборкой строк, поэтому тихое
    /// обновление не показывает ложную ошибку, пока цепочка страниц ещё идёт.
    /// </summary>
    private bool _coverageIncomplete;

    /// <summary>
    /// Создаёт раздел записей кабинета.
    /// </summary>
    /// <param name="bookingsApi">Список, действия и слоты переноса.</param>
    /// <param name="timeProvider">Часы: «сегодня», доступность действий и баннеры.</param>
    /// <param name="upcomingAutoRetry">
    /// Цикл повтора «Ближайших»; <c>null</c> — собственный цикл с обычным расписанием.
    /// </param>
    /// <param name="pastAutoRetry">
    /// Цикл повтора «Истории»; <c>null</c> — собственный цикл. Необязательные параметры
    /// стоят последними, чтобы DI и тесты не зависели от их порядка.
    /// </param>
    /// <param name="offline">
    /// Офлайн-чтение: <c>null</c> — раздел ходит только в API, как до появления кэша.
    /// </param>
    public BarberBookingsViewModel(
        IBarberBookingsApi bookingsApi,
        TimeProvider timeProvider,
        AutoRetryLoop? upcomingAutoRetry = null,
        AutoRetryLoop? pastAutoRetry = null,
        IOfflineReader? offline = null)
    {
        ArgumentNullException.ThrowIfNull(bookingsApi);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _bookingsApi = bookingsApi;
        _timeProvider = timeProvider;
        _offline = offline;
        _selectedDate = DeviceToday(timeProvider.GetUtcNow());

        _upcomingAutoRetry = upcomingAutoRetry ?? new AutoRetryLoop();
        _pastAutoRetry = pastAutoRetry ?? new AutoRetryLoop();
        _upcomingAutoRetry.StateChanged += OnAutoRetryStateChanged;
        _pastAutoRetry.StateChanged += OnAutoRetryStateChanged;

        _upcoming = new BookingListState("upcoming", isUpcoming: true);
        _past = new BookingListState("past", isUpcoming: false);
    }

    /// <summary>
    /// Мастер нажал «Записать клиента» в пустом дне или в шапке.
    /// </summary>
    public event EventHandler? CreateBookingRequested;

    /// <summary>
    /// Мастер нажал «Занять» в окне между визитами.
    /// </summary>
    public event EventHandler<BarberGapRequest>? FillGapRequested;

    /// <summary>
    /// Строки текущего вида; в ленте дня между визитами вставлены окна.
    /// </summary>
    public ObservableCollection<BarberBookingItem> Items { get; } = [];

    /// <summary>
    /// До четырнадцати карточек полосы дат; у выбранной даты стоит отметка выбора.
    /// </summary>
    public ObservableCollection<BookingDateOption> DateOptions { get; } = [];

    /// <summary>
    /// Идентификатор профиля мастера; <c>null</c> до инициализации.
    /// </summary>
    public Guid? BarberProfileId => _barberProfileId;

    /// <summary>
    /// Выбранная календарная дата дня в поясе устройства.
    /// </summary>
    public DateOnly SelectedDate => _selectedDate;

    /// <summary>
    /// Нижняя граница календаря — сегодняшняя дата устройства.
    /// </summary>
    public DateTime CalendarMinimumDate => DeviceToday(_timeProvider.GetUtcNow()).ToDateTime(TimeOnly.MinValue);

    /// <summary>
    /// Верхняя граница календаря — сегодня плюс девяносто дней включительно.
    /// </summary>
    public DateTime CalendarMaximumDate => CalendarMinimumDate.AddDays(BookingDateStrip.CalendarHorizonDays);

    /// <summary>
    /// Дата для привязки <c>DatePicker</c>: отражает <see cref="SelectedDate"/>.
    /// </summary>
    /// <remarks>
    /// Установщик пригождается двусторонней привязке нативного календаря: выбор в нём
    /// идёт тем же путём, что и команда из события. Даты вне календарного окна игнорируются.
    /// </remarks>
    public DateTime CalendarDate
    {
        get => _selectedDate.ToDateTime(TimeOnly.MinValue);
        set
        {
            var date = DateOnly.FromDateTime(value);

            if (date == _selectedDate)
            {
                return;
            }

            _ = SelectCalendarDateFromBindingAsync(date);
        }
    }

    /// <summary>
    /// Текущий вид раздела.
    /// </summary>
    [ObservableProperty]
    private BarberBookingsView _view = BarberBookingsView.Schedule;

    /// <summary>
    /// Идёт первое чтение обоих списков.
    /// </summary>
    [ObservableProperty]
    private bool _isFirstLoading;

    /// <summary>
    /// Идёт обновление свайпом: индикатор держит <c>RefreshView</c>.
    /// </summary>
    [ObservableProperty]
    private bool _isRefreshing;

    /// <summary>
    /// Цикл автоповтора сам перечитывает упавший список.
    /// </summary>
    [ObservableProperty]
    private bool _isAutoRetrying;

    /// <summary>
    /// Баннер о результате действия; <c>null</c>, когда баннера нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnnouncement))]
    private string? _announcement;

    /// <summary>
    /// Когда списки последний раз пришли с сервера.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdatedAtText))]
    private DateTimeOffset? _updatedAt;

    /// <summary>
    /// Видны ли записи выбранного дня.
    /// </summary>
    public bool IsSchedule => View == BarberBookingsView.Schedule;

    /// <summary>
    /// Видна ли «История».
    /// </summary>
    public bool IsPast => View == BarberBookingsView.Past;

    /// <summary>
    /// Полоса дат рисуется только в записях: у истории своя лента.
    /// </summary>
    public bool ShowDateStrip => IsSchedule;

    /// <summary>
    /// Показывать действие «Записать клиента»: в «Истории» его нет — новая запись всё равно
    /// попадёт в записи, а прошлое читают, а не дописывают.
    /// </summary>
    public bool ShowCreateBooking => !IsPast;

    /// <summary>
    /// Заголовок дня рисуется только в записях.
    /// </summary>
    public bool ShowDayHeader => IsSchedule;

    /// <summary>
    /// Заголовок выбранного дня: «Сегодня», «Завтра» или дата.
    /// </summary>
    public string DayHeadingText => BarberCabinetText.DayHeading(
        _selectedDate,
        DeviceToday(_timeProvider.GetUtcNow()));

    /// <summary>
    /// Заголовок выбранного дня под именем, которое читает новая разметка.
    /// </summary>
    public string SelectedDateHeading => DayHeadingText;

    /// <summary>
    /// Подпись дня: «сб, 15 ноября · 2 визита · 1 окно».
    /// </summary>
    public string DaySubtitleText => _day.Subtitle;

    /// <summary>
    /// Сводка дня: «2 визита · 4 800 ₽».
    /// </summary>
    public string TodaySummaryText => _day.Summary;

    /// <summary>
    /// Сводка выбранного дня под общим именем для новой разметки.
    /// </summary>
    public string DaySummaryText => _day.Summary;

    /// <summary>
    /// Строка о ближайшем клиенте; <c>null</c>, когда визитов впереди нет.
    /// </summary>
    public string? NextClientText => _day.NextClient;

    /// <summary>
    /// Есть ли строка о ближайшем клиенте: пустая строка не должна занимать место.
    /// </summary>
    public bool HasNextClient => !string.IsNullOrEmpty(NextClientText);

    /// <summary>
    /// В дне больше двадцати записей: показаны только первые.
    /// </summary>
    public bool ShowDayTruncated => IsSchedule && _day.IsTruncated;

    /// <summary>
    /// Подсказка об усечённом дне.
    /// </summary>
    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Свойство связано XAML: статическое свойство сломало бы привязку.")]
    public string TodayTruncatedText => Loc.T("Показаны первые 20 записей дня.");

    /// <summary>
    /// Подсказка об усечённом дне под общим именем для новой разметки.
    /// </summary>
    public string DayTruncatedText => TodayTruncatedText;

    /// <summary>
    /// Виден ли баннер о результате действия.
    /// </summary>
    public bool HasAnnouncement => !string.IsNullOrEmpty(Announcement);

    /// <summary>
    /// Подпись свежести списка: «Обновлено в 18:30».
    /// </summary>
    public string? UpdatedAtText => UpdatedAt is { } moment
        ? Loc.T("Обновлено в {0}", moment.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture))
        : null;

    /// <summary>
    /// Пометка «данные из кэша»; <c>null</c>, когда показаны только свежие данные.
    /// </summary>
    public string? OfflineNotice => _offlineSavedAt is { } at ? OfflineText.Notice(at) : null;

    /// <summary>
    /// Показывать ли пометку о сохранённых данных.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// Первое чтение или догрузка выбранного дня ещё идёт: список и пустое состояние не показываются.
    /// </summary>
    public bool ShowFirstLoading => IsLoadingVisible;

    /// <summary>
    /// Причина ошибки, которую надо показать; у дня с частичным успехом её нет.
    /// </summary>
    public string? ErrorMessage
    {
        get
        {
            if (IsPast)
            {
                return _past.Error;
            }

            if (Items.Count > 0)
            {
                return null;
            }

            var error = IsSelectedToday
                ? _upcoming.Error ?? _past.Error
                : _upcoming.Error;

            return error ?? (_coverageIncomplete ? LoadMoreErrorText : null);
        }
    }

    /// <summary>
    /// Есть ли ошибка, которую надо показать.
    /// </summary>
    public bool HasError => ErrorMessage is not null;

    /// <summary>
    /// Показывать карточку ошибки вместо списка.
    /// </summary>
    public bool ShowError => !IsLoadingVisible && Items.Count == 0 && HasError;

    /// <summary>
    /// Показывать строки.
    /// </summary>
    public bool ShowList => !IsLoadingVisible && Items.Count > 0;

    /// <summary>
    /// Показывать пустое состояние: чтение закончилось, ошибки нет и строк нет.
    /// </summary>
    public bool ShowEmpty => !IsLoadingVisible
        && !HasError
        && HasActiveLoaded
        && Items.Count == 0
        && (IsPast || !_coverageIncomplete);

    /// <summary>
    /// Заголовок пустого состояния текущего вида и выбранного дня.
    /// </summary>
    public string EmptyTitle => IsPast
        ? Loc.T("История пуста.")
        : IsSelectedToday
            ? Loc.T("На сегодня записей нет.")
            : Loc.T("Ближайших записей нет.");

    /// <summary>
    /// Объяснение пустого состояния текущего вида и выбранного дня.
    /// </summary>
    public string EmptyDescription
    {
        get
        {
            if (IsPast)
            {
                return string.Empty;
            }

            return IsSelectedToday
                ? Loc.T("Запишите клиента, если он придёт без записи.")
                : Loc.T("Новые заявки появятся здесь, как только клиент запишется.");
        }
    }

    /// <summary>
    /// У «Ближайших» упало первое чтение.
    /// </summary>
    public bool HasUpcomingError => _upcoming.Error is not null;

    /// <summary>
    /// У «Истории» упало первое чтение.
    /// </summary>
    public bool HasPastError => _past.Error is not null;

    /// <summary>
    /// День показывает строки, но один из списков не обновился.
    /// </summary>
    public bool HasPartialError => IsSchedule
        && Items.Count > 0
        && (IsSelectedToday
            ? HasUpcomingError || HasPastError
            : HasUpcomingError);

    /// <summary>
    /// Предупреждение о частичном сбое дня.
    /// </summary>
    public string? PartialErrorText => HasPartialError
        ? Loc.T("Не удалось обновить часть записей.")
        : null;

    /// <summary>
    /// Показывать пейджер: он есть только у истории, у ленты дня его нет.
    /// </summary>
    public bool ShowPager => IsPast && Items.Count > 0 && ErrorMessage is null;

    /// <summary>
    /// Подпись пейджера для экранного диктора.
    /// </summary>
    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Свойство связано XAML: статическое свойство сломало бы привязку.")]
    public string PageLabel => Loc.T("Страницы записей");

    /// <summary>
    /// Номер показанной страницы с единицы.
    /// </summary>
    public int PageNumber => _past.PageIndex + 1;

    /// <summary>
    /// Подпись страницы: «Страница 2».
    /// </summary>
    public string PageText => Loc.T("Страница {0}", PageNumber);

    /// <summary>
    /// Сколько строк было на предыдущих страницах.
    /// </summary>
    public int Offset => _past.PageIndex * PageSize;

    /// <summary>
    /// Есть ли предыдущая страница в кэше.
    /// </summary>
    public bool HasPrev => IsPast && _past.PageIndex > 0;

    /// <summary>
    /// Есть ли следующая страница — в кэше или на сервере.
    /// </summary>
    public bool HasNext => IsPast && _past.HasNext;

    /// <summary>
    /// Курсор следующей страницы текущего списка.
    /// </summary>
    public string? NextCursor => IsPast ? _past.NextCursor : null;

    /// <summary>
    /// Идёт чтение следующей страницы.
    /// </summary>
    public bool IsLoadingPage => ActiveState.IsLoadingPage;

    /// <summary>
    /// Ошибка чтения следующей страницы: показанные строки остаются.
    /// </summary>
    public string? PageError => IsPast ? _past.PageError : null;

    /// <summary>
    /// Завершается, когда оба цикла автоповтора останавливаются: тесты ждут его вместо пауз.
    /// </summary>
    internal Task AutoRetryCompletion => Task.WhenAll(
        _upcomingAutoRetry.Completion,
        _pastAutoRetry.Completion);

    /// <summary>
    /// Цикл повтора «Ближайших»: тестам нужен счётчик попыток.
    /// </summary>
    internal AutoRetryLoop UpcomingAutoRetry => _upcomingAutoRetry;

    /// <summary>
    /// Цикл повтора «Истории»: тестам нужен счётчик попыток.
    /// </summary>
    internal AutoRetryLoop PastAutoRetry => _pastAutoRetry;

    /// <summary>
    /// Ошибка первой страницы «Ближайших»: тестам нужен текст, экрану — только факт.
    /// </summary>
    internal string? UpcomingError => _upcoming.Error;

    /// <summary>
    /// Ошибка первой страницы «Истории».
    /// </summary>
    internal string? PastError => _past.Error;

    /// <summary>
    /// Сколько страниц «Ближайших» сейчас загружено: тестам нужен факт, экрану — нет.
    /// </summary>
    internal int UpcomingPageCount => _upcoming.Pages.Count;

    /// <summary>
    /// Идёт выбор даты с догрузкой страниц.
    /// </summary>
    internal bool IsSelectingDate => _isSelectingDate;

    /// <summary>
    /// Идёт активация раздела.
    /// </summary>
    internal bool IsActivating => _isActivating;

    private BookingListState ActiveState =>
        IsPast ? _past : _upcoming;

    private bool IsSelectedToday =>
        _selectedDate == DeviceToday(_timeProvider.GetUtcNow());

    private bool IsLoadingVisible => IsFirstLoading || _isSelectingDate;

    private bool HasActiveLoaded => IsPast
        ? _past.HasLoaded
        : IsSelectedToday
            ? _upcoming.HasLoaded && _past.HasLoaded
            : _upcoming.HasLoaded;

    /// <summary>
    /// Привязывает раздел к профилю мастера; данные прошлого профиля стираются.
    /// </summary>
    /// <param name="barberProfileId">Профиль из текущей сессии.</param>
    public void Initialize(Guid barberProfileId)
    {
        if (_barberProfileId == barberProfileId)
        {
            return;
        }

        Deactivate();

        _barberProfileId = barberProfileId;
        View = BarberBookingsView.Schedule;
        _selectedDate = DeviceToday(_timeProvider.GetUtcNow());
        _profileEpoch++;
        _activationVersion++;
        _selectedDateVersion++;
        _isActivating = false;
        _isSelectingDate = false;
        _rebuildDeferral = 0;
        _day = DaySnapshot.Empty;
        UpdatedAt = null;
        Announcement = null;
        _upcomingOfflineSavedAt = null;
        _pastOfflineSavedAt = null;
        IsFirstLoading = false;
        IsRefreshing = false;

        ResetState(_upcoming);
        ResetState(_past);

        Items.Clear();
        RebuildItems();
    }

    /// <summary>
    /// Показывает раздел: первое чтение обоих списков или тихое обновление.
    /// </summary>
    /// <remarks>
    /// Оба списка нужны всегда: сегодняшний день собирается из их первых страниц, а история
    /// остаётся соседней вкладкой. После первых страниц «Ближайшие» догружаются до конца
    /// полосы дат: иначе будущий день на полосе выглядел бы пустым, хотя его записи ещё не
    /// пришли. Повторный вызов идемпотентен, пока идёт первое чтение.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача чтения.</returns>
    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        _isVisible = true;

        if (_barberProfileId is null || _isActivating)
        {
            NotifyViewState();

            return;
        }

        var activationVersion = ++_activationVersion;
        var profileEpoch = _profileEpoch;
        _isActivating = true;
        InvalidatePendingPageLoads();

        await _dataGate.WaitAsync(CancellationToken.None);

        var startRetries = false;
        try
        {
            ResetPageLoadFlags();

            if (activationVersion != _activationVersion
                || profileEpoch != _profileEpoch
                || _barberProfileId is null)
            {
                return;
            }

            ClampSelectedDate(DeviceToday(_timeProvider.GetUtcNow()));

            if (!_upcoming.HasLoaded || !_past.HasLoaded)
            {
                IsFirstLoading = true;
            }

            await RefreshScheduleDataAsync(
                _upcoming.HasLoaded ? FirstPageMode.Silent : FirstPageMode.Initial,
                _past.HasLoaded ? FirstPageMode.Silent : FirstPageMode.Initial,
                reportCoverageError: true,
                _selectedDateVersion,
                cancellationToken);

            startRetries = activationVersion == _activationVersion
                && profileEpoch == _profileEpoch;
        }
        finally
        {
            _dataGate.Release();

            if (activationVersion == _activationVersion && profileEpoch == _profileEpoch)
            {
                _isActivating = false;
                IsFirstLoading = false;
                RebuildItems();
            }
        }

        if (startRetries)
        {
            TryStartAutoRetry(_upcoming);
            TryStartAutoRetry(_past);
        }
    }

    /// <summary>
    /// Скрывает раздел: останавливает оба цикла автоповтора, данные остаются.
    /// </summary>
    public void Deactivate()
    {
        _isVisible = false;

        _upcomingAutoRetry.Stop();
        _pastAutoRetry.Stop();

        IsAutoRetrying = false;
    }

    /// <summary>
    /// Тихо перечитывает день или активный список по таймеру страницы.
    /// </summary>
    /// <remarks>
    /// Вызывается каждые тридцать секунд, пока раздел виден. Вкладка «История» таймером
    /// не обновляется: её первая страница перечитывается при открытии, потому что запись
    /// может уехать туда по времени, без действия мастера. Обновление уступает первому
    /// чтению, свайпу, действию и циклам повтора. Перечитанные первые страницы заново
    /// догружаются до конца полосы дат, поэтому выбранный день не пустеет и не
    /// возвращается к сегодняшнему.
    /// </remarks>
    /// <returns>Задача чтения.</returns>
    public async Task AutoRefreshAsync()
    {
        if (!_isVisible
            || IsPast
            || IsFirstLoading
            || IsRefreshing
            || IsLoadingPage
            || _isAutoRefreshing
            || _isActivating
            || _isSelectingDate
            || _isActionRunning > 0
            || _upcomingAutoRetry.IsRunning
            || _pastAutoRetry.IsRunning)
        {
            return;
        }

        _isAutoRefreshing = true;
        var profileEpoch = _profileEpoch;
        InvalidatePendingPageLoads();

        await _dataGate.WaitAsync(CancellationToken.None);
        try
        {
            ResetPageLoadFlags();

            if (profileEpoch != _profileEpoch
                || !_isVisible
                || IsPast
                || IsFirstLoading
                || IsRefreshing
                || IsLoadingPage
                || _isActivating
                || _isSelectingDate
                || _isActionRunning > 0
                || _upcomingAutoRetry.IsRunning
                || _pastAutoRetry.IsRunning)
            {
                return;
            }

            ClampSelectedDate(DeviceToday(_timeProvider.GetUtcNow()));
            var selectedVersion = _selectedDateVersion;

            await RefreshScheduleDataAsync(
                FirstPageMode.Silent,
                FirstPageMode.Silent,
                reportCoverageError: false,
                selectedVersion,
                CancellationToken.None);
        }
        finally
        {
            _isAutoRefreshing = false;
            _dataGate.Release();
        }
    }

    /// <summary>
    /// Перечитывает активный вид: записи — оба списка, история — только себя.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача чтения.</returns>
    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        if (_barberProfileId is null)
        {
            return;
        }

        var profileEpoch = _profileEpoch;
        InvalidatePendingPageLoads();

        await _dataGate.WaitAsync(CancellationToken.None);
        try
        {
            ResetPageLoadFlags();

            if (profileEpoch != _profileEpoch || _barberProfileId is null)
            {
                return;
            }

            StopAutoRetryLoops();
            ClampSelectedDate(DeviceToday(_timeProvider.GetUtcNow()));

            if (IsPast)
            {
                await LoadFirstPageAsync(
                    _past,
                    _past.HasLoaded ? FirstPageMode.Silent : FirstPageMode.Initial,
                    cancellationToken);
            }
            else
            {
                await RefreshScheduleDataAsync(
                    _upcoming.HasLoaded ? FirstPageMode.Silent : FirstPageMode.Initial,
                    _past.HasLoaded ? FirstPageMode.Silent : FirstPageMode.Initial,
                    reportCoverageError: true,
                    _selectedDateVersion,
                    cancellationToken);
            }
        }
        finally
        {
            _dataGate.Release();
        }

        if (profileEpoch == _profileEpoch)
        {
            TryStartAutoRetry(_upcoming);
            TryStartAutoRetry(_past);
        }
    }

    /// <summary>
    /// Свайп-обновление активного вида.
    /// </summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsRefreshing
            || IsFirstLoading
            || IsLoadingPage
            || _isSelectingDate
            || _isAutoRefreshing
            || _isActivating
            || _isActionRunning > 0)
        {
            IsRefreshing = false;

            return;
        }

        IsRefreshing = true;

        try
        {
            await ReloadAsync();
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>
    /// Повторяет упавшее первое чтение — сразу, без паузы.
    /// </summary>
    [RelayCommand]
    private async Task RetryAsync()
    {
        if (_barberProfileId is null)
        {
            return;
        }

        var profileEpoch = _profileEpoch;
        InvalidatePendingPageLoads();

        await _dataGate.WaitAsync(CancellationToken.None);
        try
        {
            ResetPageLoadFlags();

            if (profileEpoch != _profileEpoch || _barberProfileId is null)
            {
                return;
            }

            StopAutoRetryLoops();
            ClampSelectedDate(DeviceToday(_timeProvider.GetUtcNow()));

            if (IsPast)
            {
                await LoadFirstPageAsync(
                    _past,
                    _past.Error is not null || !_past.HasLoaded
                        ? FirstPageMode.Initial
                        : FirstPageMode.Silent,
                    CancellationToken.None);
            }
            else
            {
                await RefreshScheduleDataAsync(
                    _upcoming.Error is not null || !_upcoming.HasLoaded
                        ? FirstPageMode.Initial
                        : FirstPageMode.Silent,
                    _past.Error is not null || !_past.HasLoaded
                        ? FirstPageMode.Initial
                        : FirstPageMode.Silent,
                    reportCoverageError: true,
                    _selectedDateVersion,
                    CancellationToken.None);
            }
        }
        finally
        {
            _dataGate.Release();
        }

        if (profileEpoch == _profileEpoch)
        {
            TryStartAutoRetry(_upcoming);
            TryStartAutoRetry(_past);
        }
    }

    /// <summary>
    /// Переключает на записи выбранного дня и возвращает пейджер истории на первую страницу.
    /// </summary>
    [RelayCommand]
    private async Task SelectScheduleAsync() =>
        await SelectViewAsync(BarberBookingsView.Schedule);

    /// <summary>
    /// Переключает на «Историю».
    /// </summary>
    [RelayCommand]
    private async Task SelectPastAsync() =>
        await SelectViewAsync(BarberBookingsView.Past);

    /// <summary>
    /// Выбирает дату из полосы и показывает её записи.
    /// </summary>
    /// <param name="option">Нажатая карточка даты.</param>
    /// <returns>Задача чтения недостающих страниц.</returns>
    [RelayCommand]
    private Task SelectDate(BookingDateOption? option) =>
        option is null ? Task.CompletedTask : SelectDateAsync(option.Date);

    /// <summary>
    /// Выбирает дату календаря и показывает её записи.
    /// </summary>
    /// <param name="date">Дата из нативного <c>DatePicker</c>.</param>
    /// <returns>Задача чтения недостающих страниц.</returns>
    [RelayCommand]
    private Task SelectCalendarDate(DateTime? date) =>
        date is { } value ? SelectCalendarDateAsync(DateOnly.FromDateTime(value)) : Task.CompletedTask;

    /// <summary>
    /// Выбирает календарную дату и показывает её записи.
    /// </summary>
    /// <param name="date">Дата в пределах календаря.</param>
    /// <returns>Задача чтения недостающих страниц.</returns>
    public Task SelectDateAsync(DateOnly date) => SelectDateCoreAsync(date);

    /// <summary>
    /// Выбирает дату календаря, держа её в разрешённом окне.
    /// </summary>
    /// <param name="date">Дата, выбранная в календаре.</param>
    /// <returns>Задача чтения недостающих страниц; дата вне окна игнорируется.</returns>
    public Task SelectCalendarDateAsync(DateOnly date)
    {
        var today = DeviceToday(_timeProvider.GetUtcNow());

        if (date < today || date > today.AddDays(BookingDateStrip.CalendarHorizonDays))
        {
            return Task.CompletedTask;
        }

        return SelectDateCoreAsync(date);
    }

    /// <summary>
    /// Выбирает дату календаря, пришедшую из события <c>DatePicker</c>.
    /// </summary>
    /// <param name="date">Дата, выбранная в календаре.</param>
    /// <returns>Задача чтения недостающих страниц.</returns>
    public Task SelectCalendarDateAsync(DateTime date) =>
        SelectCalendarDateAsync(DateOnly.FromDateTime(date));

    /// <summary>
    /// Применяет дату, пришедшую из двусторонней привязки календаря.
    /// </summary>
    /// <remarks>
    /// Установщик свойства не может ждать: два быстрых выбора просто встают в очередь
    /// сериализованного выбора даты, и побеждает последний. Сбой не должен вылетать в
    /// привязку, поэтому он здесь гасится и пересборка возвращает экран к известному состоянию.
    /// </remarks>
    /// <param name="date">Дата из календаря.</param>
    /// <returns>Задача выбора даты.</returns>
    private async Task SelectCalendarDateFromBindingAsync(DateOnly date)
    {
        try
        {
            await SelectCalendarDateAsync(date);
        }
        catch (Exception)
        {
            // Привязка не должна ронять экран; следующий выбор или обновление поправят день.
            NotifyViewState();
        }
    }

    /// <summary>
    /// Показывает следующую страницу: из кэша или с сервера.
    /// </summary>
    [RelayCommand]
    private async Task GoNextAsync() => await GoNextCoreAsync();

    /// <summary>
    /// Возвращает предыдущую страницу из кэша — без запроса.
    /// </summary>
    [RelayCommand]
    private void GoPrev()
    {
        if (!IsPast || _past.PageIndex == 0)
        {
            return;
        }

        _past.PageIndex--;
        RebuildItems();
        NotifyViewState();
    }

    /// <summary>
    /// Открывает форму записи клиента.
    /// </summary>
    [RelayCommand]
    private void CreateBooking() => CreateBookingRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Открывает форму записи с началом выбранного окна.
    /// </summary>
    /// <param name="gap">Строка окна.</param>
    [RelayCommand]
    private void FillGap(BarberBookingItem? gap)
    {
        if (gap is null || !gap.IsGap)
        {
            return;
        }

        FillGapRequested?.Invoke(
            this,
            new BarberGapRequest(_selectedDate, gap.StartAt));
    }

    /// <summary>
    /// Закрывает баннер о результате действия.
    /// </summary>
    [RelayCommand]
    private void DismissAnnouncement() => Announcement = null;

    /// <summary>
    /// Подтверждает запись.
    /// </summary>
    /// <param name="item">Строка записи.</param>
    /// <returns><c>true</c>, если сервер подтвердил действие.</returns>
    public async Task<bool> ConfirmAsync(BarberBookingItem item)
    {
        if (item is null || !item.CanConfirm || !TryBeginAction(item))
        {
            return false;
        }

        try
        {
            await _bookingsApi.ConfirmAsync(item.Id);

            item.ApplyConfirmed();
            Announcement = Loc.T("Запись подтверждена.");
            RebuildItems();

            return true;
        }
        catch (Exception exception)
        {
            SetActionFailure(item, exception, ConfirmFailedText);

            return false;
        }
        finally
        {
            EndAction(item);
        }
    }

    /// <summary>
    /// Завершает визит; терминальная строка уходит из «Ближайших».
    /// </summary>
    /// <param name="item">Строка записи.</param>
    /// <returns><c>true</c>, если сервер подтвердил действие.</returns>
    public async Task<bool> CompleteAsync(BarberBookingItem item)
    {
        if (item is null || !item.CanComplete || !TryBeginAction(item))
        {
            return false;
        }

        try
        {
            await _bookingsApi.CompleteAsync(item.Id);

            item.ApplyCompleted();
            RemoveTerminal(item);
            Announcement = Loc.T("Визит завершён.");
            RebuildItems();

            return true;
        }
        catch (Exception exception)
        {
            SetActionFailure(item, exception, CompleteFailedText);

            return false;
        }
        finally
        {
            EndAction(item);
        }
    }

    /// <summary>
    /// Отмечает неявку клиента.
    /// </summary>
    /// <param name="item">Строка записи.</param>
    /// <returns><c>true</c>, если сервер подтвердил действие.</returns>
    public async Task<bool> MarkNoShowAsync(BarberBookingItem item)
    {
        if (item is null || !item.CanNoShow || !TryBeginAction(item))
        {
            return false;
        }

        try
        {
            await _bookingsApi.MarkNoShowAsync(item.Id);

            item.ApplyNoShow();
            RemoveTerminal(item);
            Announcement = Loc.T("Отмечена неявка.");
            RebuildItems();

            return true;
        }
        catch (Exception exception)
        {
            SetActionFailure(item, exception, NoShowFailedText);

            return false;
        }
        finally
        {
            EndAction(item);
        }
    }

    /// <summary>
    /// Отменяет запись с причиной.
    /// </summary>
    /// <param name="item">Строка записи.</param>
    /// <param name="reason">Причина отмены; сервер требует непустую.</param>
    /// <returns><c>true</c>, если сервер подтвердил действие.</returns>
    public async Task<bool> CancelAsync(BarberBookingItem item, string reason)
    {
        if (item is null || !item.CanCancel || !TryBeginAction(item))
        {
            return false;
        }

        try
        {
            await _bookingsApi.CancelAsync(item.Id, reason);

            item.ApplyCancelled(reason);
            RemoveTerminal(item);
            Announcement = Loc.T("Запись отменена.");
            RebuildItems();

            return true;
        }
        catch (Exception exception)
        {
            SetActionFailure(item, exception, CancelFailedText);

            return false;
        }
        finally
        {
            EndAction(item);
        }
    }

    /// <summary>
    /// Сохраняет заметку мастера.
    /// </summary>
    /// <param name="item">Строка записи.</param>
    /// <param name="note">Текст заметки; пустая строка очищает её.</param>
    /// <returns><c>true</c>, если сервер сохранил заметку.</returns>
    public async Task<bool> SaveNoteAsync(BarberBookingItem item, string note)
    {
        if (item is null || !item.CanWriteNote || !TryBeginAction(item))
        {
            return false;
        }

        try
        {
            await _bookingsApi.SaveNoteAsync(item.Id, note);

            item.ApplyNote(note);
            Announcement = Loc.T("Заметка сохранена.");
            RebuildItems();

            return true;
        }
        catch (Exception exception)
        {
            SetActionFailure(item, exception, NoteFailedText);

            return false;
        }
        finally
        {
            EndAction(item);
        }
    }

    /// <summary>
    /// Меняет цену визита.
    /// </summary>
    /// <param name="item">Строка записи.</param>
    /// <param name="price">Новая цена.</param>
    /// <returns><c>true</c>, если сервер сохранил цену.</returns>
    public async Task<bool> ChangePriceAsync(BarberBookingItem item, decimal price)
    {
        if (item is null || !item.CanChangePrice || !TryBeginAction(item))
        {
            return false;
        }

        try
        {
            await _bookingsApi.ChangePriceAsync(item.Id, price);

            item.ApplyPrice(price);
            Announcement = Loc.T("Цена визита обновлена.");
            RebuildItems();

            return true;
        }
        catch (Exception exception)
        {
            SetActionFailure(item, exception, PriceFailedText);

            return false;
        }
        finally
        {
            EndAction(item);
        }
    }

    /// <summary>
    /// Применяет заметку, сохранённую отдельным экраном.
    /// </summary>
    /// <param name="item">Строка записи.</param>
    /// <param name="note">Сохранённый текст заметки.</param>
    public void ApplyNote(BarberBookingItem item, string note)
    {
        ArgumentNullException.ThrowIfNull(item);

        item.ApplyNote(note);
        Announcement = Loc.T("Заметка сохранена.");
        RebuildItems();
    }

    /// <summary>
    /// Применяет перенос, подтверждённый экраном переноса.
    /// </summary>
    /// <param name="item">Строка записи.</param>
    /// <param name="slot">Слот, который подтвердил сервер.</param>
    public void ApplyRescheduled(BarberBookingItem item, BarberSlotResponse slot)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(slot);

        item.ApplyRescheduled(slot.StartAt, slot.EndAt);
        Announcement = BookingText.RescheduleAnnouncement(item.MomentText);
        RebuildItems();
    }

    /// <summary>
    /// Применяет только что созданную запись: баннер и перечитывание списков.
    /// </summary>
    /// <param name="name">Имя клиента для баннера.</param>
    /// <returns>Задача перечитывания.</returns>
    public async Task OnBookingCreated(string name)
    {
        Announcement = Loc.T("Клиент записан: {0}.", name);

        if (View == BarberBookingsView.Past)
        {
            View = BarberBookingsView.Schedule;
        }

        _upcoming.PageIndex = 0;
        _past.PageIndex = 0;

        await ReloadAsync();
    }

    /// <summary>
    /// Пересчитывает время и доступные действия во всех строках без сети.
    /// </summary>
    public void RecomputeTimes()
    {
        RebuildItems();
        NotifyViewState();
    }

    /// <summary>
    /// Заменяет первую страницу списка и запоминает, откуда пришли показанные данные.
    /// </summary>
    /// <param name="state">Список.</param>
    /// <param name="bookings">Записи страницы.</param>
    /// <param name="nextCursor">Курсор следующей страницы.</param>
    /// <param name="cacheSavedAt">
    /// Момент сохранения кэша; <c>null</c> — страница пришла из сети.
    /// </param>
    /// <param name="preserveTailWhenCursorMatches">
    /// Оставить догруженные страницы, если новая первая страница продолжает ту же цепочку
    /// курсоров: тогда догрузка не нужна.
    /// </param>
    private void ApplyFirstPage(
        BookingListState state,
        IReadOnlyList<BarberBookingResponse> bookings,
        string? nextCursor,
        DateTimeOffset? cacheSavedAt,
        bool preserveTailWhenCursorMatches)
    {
        var now = _timeProvider.GetUtcNow();
        var items = bookings
            .Select(booking => new BarberBookingItem(booking, state.IsUpcoming, now))
            .ToList();

        var keepTail = preserveTailWhenCursorMatches
            && state.Pages.Count > 1
            && state.NextCursors.Count > 0
            && string.Equals(state.NextCursors[0], nextCursor, StringComparison.Ordinal);

        if (keepTail)
        {
            state.Pages[0] = [.. items];
            state.NextCursors[0] = nextCursor;
            state.PageIndex = 0;
        }
        else
        {
            state.ReplaceFirstPage(items, nextCursor);
        }

        state.HasLoaded = true;
        state.Error = null;
        state.PageError = null;
        state.FailureKind = ApiFailureKind.None;

        if (state.IsUpcoming)
        {
            _upcomingOfflineSavedAt = cacheSavedAt;
        }
        else
        {
            _pastOfflineSavedAt = cacheSavedAt;
        }

        UpdatedAt = cacheSavedAt ?? now;
        RebuildItems();
    }

    /// <summary>
    /// Добавляет прочитанную страницу к списку.
    /// </summary>
    /// <param name="state">Список.</param>
    /// <param name="page">Ответ страницы.</param>
    /// <param name="cursor">Курсор, которым запрошена страница.</param>
    private void ApplyNextPage(
        BookingListState state,
        PagedResponse<BarberBookingResponse> page,
        string cursor)
    {
        var now = _timeProvider.GetUtcNow();
        var items = page.Items
            .Select(booking => new BarberBookingItem(booking, state.IsUpcoming, now))
            .ToList();

        state.AppendPage(items, cursor, page.NextCursor);
        state.PageIndex = state.Pages.Count - 1;

        UpdatedAt = now;
        RebuildItems();
    }

    /// <summary>
    /// Собирает снимок уже загруженных записей вместе с новой страницей.
    /// </summary>
    /// <param name="state">Список с загруженными страницами.</param>
    /// <param name="page">Только что прочитанная страница.</param>
    /// <returns>Снимок всех загруженных записей и курсор следующей страницы.</returns>
    private static PagedResponse<BarberBookingResponse> BuildNextSnapshot(
        BookingListState state,
        PagedResponse<BarberBookingResponse> page)
    {
        var loaded = new List<BarberBookingResponse>();

        foreach (var pageItems in state.Pages)
        {
            foreach (var item in pageItems)
            {
                if (item.Booking is { } booking)
                {
                    loaded.Add(booking);
                }
            }
        }

        loaded.AddRange(page.Items);

        return new PagedResponse<BarberBookingResponse>(loaded, page.NextCursor);
    }

    /// <summary>
    /// Ключ кэша скоупа: курсор в ключ не входит, он лежит в снимке.
    /// </summary>
    /// <param name="state">Список.</param>
    /// <returns>Ключ данных текущей сессии.</returns>
    private static string CacheKey(BookingListState state) =>
        CacheKeys.User(state.IsUpcoming ? UpcomingCacheResource : PastCacheResource);

    /// <summary>
    /// Пересчитывает пометку о кэше по данным, видимым в текущем виде.
    /// </summary>
    private void UpdateOfflineSavedAt()
    {
        var savedAt = IsPast
            ? _pastOfflineSavedAt
            : IsSelectedToday
                ? Earliest(_upcomingOfflineSavedAt, _pastOfflineSavedAt)
                : _upcomingOfflineSavedAt;

        if (_offlineSavedAt == savedAt)
        {
            return;
        }

        _offlineSavedAt = savedAt;
        OnPropertyChanged(nameof(OfflineNotice));
        OnPropertyChanged(nameof(HasOfflineNotice));
    }

    /// <summary>
    /// Берёт самую старую из двух меток сохранения.
    /// </summary>
    /// <param name="first">Первая метка.</param>
    /// <param name="second">Вторая метка.</param>
    /// <returns>Самая ранняя метка или <c>null</c>, если обе пусты.</returns>
    private static DateTimeOffset? Earliest(DateTimeOffset? first, DateTimeOffset? second)
    {
        if (first is null)
        {
            return second;
        }

        if (second is null)
        {
            return first;
        }

        return first.Value <= second.Value ? first : second;
    }

    /// <summary>
    /// Читает первую страницу списка — обычным чтением или тихим повтором.
    /// </summary>
    /// <param name="state">Список.</param>
    /// <param name="mode">Показывать индикатор, обновлять молча или повторять.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <param name="preserveTailWhenCursorMatches">
    /// Догруженные страницы «Ближайших» остаются, когда новая первая страница продолжает
    /// ту же цепочку курсоров: тогда их не надо перечитывать каждые тридцать секунд.
    /// </param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё попытка.</returns>
    private async Task<ApiFailureKind> LoadFirstPageAsync(
        BookingListState state,
        FirstPageMode mode,
        CancellationToken cancellationToken,
        bool preserveTailWhenCursorMatches = false)
    {
        state.Generation++;
        var generation = state.Generation;
        var profileEpoch = _profileEpoch;

        if (mode != FirstPageMode.Retry)
        {
            state.Error = null;
            state.PageError = null;
            state.FailureKind = ApiFailureKind.None;
        }

        if (mode == FirstPageMode.Initial)
        {
            state.IsFirstLoading = true;
        }

        NotifyViewState();

        var kind = ApiFailureKind.None;

        try
        {
            if (_offline is null)
            {
                var page = await _bookingsApi.GetAsync(
                    state.Scope,
                    cursor: null,
                    PageSize,
                    cancellationToken);

                if (generation != state.Generation || profileEpoch != _profileEpoch)
                {
                    return ApiFailureKind.None;
                }

                ApplyFirstPage(
                    state,
                    page.Items,
                    page.NextCursor,
                    cacheSavedAt: null,
                    preserveTailWhenCursorMatches);
            }
            else
            {
                var result = await _offline.ReadAsync(
                    CacheKey(state),
                    token => _bookingsApi.GetAsync(
                        state.Scope,
                        cursor: null,
                        PageSize,
                        token),
                    CacheDurations.UserData,
                    cancellationToken);

                if (generation != state.Generation || profileEpoch != _profileEpoch)
                {
                    return ApiFailureKind.None;
                }

                ApplyFirstPage(
                    state,
                    result.Value.Items,
                    result.Value.NextCursor,
                    result.FromCache ? result.SavedAt : null,
                    preserveTailWhenCursorMatches);
            }
        }
        catch (Exception exception)
        {
            if (generation == state.Generation && profileEpoch == _profileEpoch)
            {
                kind = ApiFailureClassifier.Classify(exception, cancellationToken);

                if (kind != ApiFailureKind.None)
                {
                    var message = BarberCabinetText.ReadError(exception, LoadErrorText);

                    // Тихий повтор не стирает уже показанные строки. Причина при этом
                    // остаётся видимой только у пустого списка: у списка со строками
                    // ошибка выглядела бы как поломка данных, которых он не касается.
                    if (state.Pages.Count == 0 || mode != FirstPageMode.Silent)
                    {
                        state.Error = message;
                    }

                    state.FailureKind = kind;
                }
            }
        }
        finally
        {
            if (generation == state.Generation && profileEpoch == _profileEpoch)
            {
                state.IsFirstLoading = false;
                NotifyViewState();
            }
        }

        return kind;
    }

    /// <summary>
    /// Догружает страницы «Ближайших», пока данные не покроют нужный день.
    /// </summary>
    /// <remarks>
    /// Список «Ближайших» идёт по возрастанию начала визита, поэтому день покрыт, когда
    /// загружена запись позже него или сервер отдал последнюю страницу. Догрузка идёт тем же
    /// путём, что и первая страница: через офлайн-читатель, с тем же кэшем и классификацией
    /// сбоев. Офлайн-ответ из кэша не ошибка: он просто не покрывает дальний день.
    /// </remarks>
    /// <param name="selectedDate">Выбранный день.</param>
    /// <param name="coverStripEnd">Догружать до последней карточки полосы, а не только дня.</param>
    /// <param name="reportCoverageError">Показывать сбой догрузки как причину пустого дня.</param>
    /// <param name="selectedDateVersion">
    /// Номер выбора даты: если он изменился, догрузка прошлого выбора прекращается.
    /// </param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если данные проверены до конца нужного дня.</returns>
    private async Task<bool> EnsureUpcomingCoverageAsync(
        DateOnly selectedDate,
        bool coverStripEnd,
        bool reportCoverageError,
        int selectedDateVersion,
        CancellationToken cancellationToken)
    {
        if (!_upcoming.HasLoaded)
        {
            return false;
        }

        var today = DeviceToday(_timeProvider.GetUtcNow());
        var target = coverStripEnd
            ? BookingDateStrip.WindowStart(today, selectedDate).AddDays(BookingDateStrip.Days - 1)
            : selectedDate;
        var horizon = today.AddDays(BookingDateStrip.CalendarHorizonDays);

        if (target > horizon)
        {
            target = horizon;
        }

        while (_isVisible
            && selectedDateVersion == _selectedDateVersion
            && _upcoming.Pages.Count < MaxUpcomingPages
            && !UpcomingCovers(target))
        {
            if (!await LoadNextPageAsync(
                _upcoming,
                forCoverage: true,
                reportCoverageError,
                cancellationToken))
            {
                break;
            }
        }

        return UpcomingCovers(target);
    }

    /// <summary>
    /// Загруженные «Ближайшие» уже покрывают день: за ним есть запись или сервер отдал всё.
    /// </summary>
    /// <param name="day">Календарный день в поясе устройства.</param>
    /// <returns><c>true</c>, если пустой день на самом деле проверен до конца.</returns>
    private bool UpcomingCovers(DateOnly day)
    {
        if (!_upcoming.HasLoaded || _upcoming.Pages.Count == 0)
        {
            return false;
        }

        if (_upcoming.NextCursors.Count == 0 || _upcoming.NextCursors[^1] is null)
        {
            return true;
        }

        foreach (var page in _upcoming.Pages)
        {
            foreach (var booking in page)
            {
                if (!booking.IsGap && DeviceDay(booking.StartAt) > day)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Перечитывает первые страницы обоих списков и догружает полосу дат как одну операцию.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Перед чтением снимается снимок загруженных «Ближайших». Если догрузка не дошла до
    /// нужного дня, прежние страницы возвращаются: таймер не должен превращать дальний
    /// выбранный день с записями в «записей нет». Если же упало только первое чтение, старые
    /// страницы остаются как были, а ошибка не подменяется кэшем.
    /// </para>
    /// <para>
    /// Догруженные страницы не выбрасываются, когда новая первая страница продолжает ту же
    /// цепочку курсоров: без этого таймер перечитывал бы всю полосу каждые тридцать секунд.
    /// Если выбранный день лежит дальше первой страницы, хвост всё равно сбрасывается и
    /// читается заново — выбранный день обязан быть свежим.
    /// </para>
    /// </remarks>
    /// <param name="upcomingMode">Как читать первую страницу «Ближайших».</param>
    /// <param name="pastMode">Как читать первую страницу «Истории».</param>
    /// <param name="reportCoverageError">Показывать сбой догрузки как причину пустого дня.</param>
    /// <param name="selectedVersion">Номер выбора даты на момент начала операции.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если дни полосы покрыты загруженными данными.</returns>
    private async Task<bool> RefreshScheduleDataAsync(
        FirstPageMode upcomingMode,
        FirstPageMode pastMode,
        bool reportCoverageError,
        int selectedVersion,
        CancellationToken cancellationToken)
    {
        var profileEpoch = _profileEpoch;
        var snapshot = CaptureScheduleSnapshot();

        DeferRebuild();
        try
        {
            var upcomingKind = await LoadFirstPageAsync(
                _upcoming,
                upcomingMode,
                cancellationToken,
                preserveTailWhenCursorMatches: _upcoming.HasLoaded);

            if (upcomingKind == ApiFailureKind.None)
            {
                TrimUpcomingTailWhenSelectedIsBeyondFirstPage(_selectedDate);
            }

            if (profileEpoch != _profileEpoch || selectedVersion != _selectedDateVersion)
            {
                return false;
            }

            await LoadFirstPageAsync(_past, pastMode, cancellationToken);

            if (profileEpoch != _profileEpoch || selectedVersion != _selectedDateVersion)
            {
                return false;
            }

            var covered = await EnsureUpcomingCoverageAsync(
                _selectedDate,
                coverStripEnd: true,
                reportCoverageError,
                selectedVersion,
                cancellationToken);

            if (profileEpoch != _profileEpoch || selectedVersion != _selectedDateVersion)
            {
                return false;
            }

            if (!covered && snapshot.Upcoming.Pages.Count > 0)
            {
                RestoreScheduleSnapshot(snapshot);
            }

            return covered;
        }
        finally
        {
            ResumeRebuild();
        }
    }

    /// <summary>
    /// Первая страница «Ближайших» сама покрывает день: дальше него есть запись или сервер
    /// отдал последнюю страницу.
    /// </summary>
    /// <param name="day">Календарный день в поясе устройства.</param>
    /// <returns><c>true</c>, если день уже виден на первой странице.</returns>
    private bool FirstPageCovers(DateOnly day)
    {
        if (!_upcoming.HasLoaded || _upcoming.Pages.Count == 0)
        {
            return false;
        }

        if (_upcoming.NextCursors.Count == 0 || _upcoming.NextCursors[0] is null)
        {
            return true;
        }

        foreach (var booking in _upcoming.Pages[0])
        {
            if (!booking.IsGap && DeviceDay(booking.StartAt) > day)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Сбрасывает сохранённый хвост «Ближайших», если выбранный день не помещается в первую
    /// страницу: иначе он остался бы устаревшим после перечитывания только первой страницы.
    /// </summary>
    /// <param name="selectedDate">Выбранный день.</param>
    private void TrimUpcomingTailWhenSelectedIsBeyondFirstPage(DateOnly selectedDate)
    {
        // Сегодняшняя лента по устройству строится только из первой страницы (с обрезкой
        // до двадцати строк), поэтому сохранённый хвост её не устаревает.
        if (selectedDate == DeviceToday(_timeProvider.GetUtcNow()))
        {
            return;
        }

        if (_upcoming.Pages.Count > 1 && !FirstPageCovers(selectedDate))
        {
            _upcoming.TruncateToFirstPage();
        }
    }

    /// <summary>
    /// Снимает снимок загруженных «Ближайших» и их меток для отката операции.
    /// </summary>
    /// <returns>Снимок состояния.</returns>
    private ScheduleSnapshot CaptureScheduleSnapshot() =>
        new(_upcoming.Capture(), _upcomingOfflineSavedAt, UpdatedAt);

    /// <summary>
    /// Возвращает снимок «Ближайших» после неудачной операции.
    /// </summary>
    /// <param name="snapshot">Снимок, снятый до операции.</param>
    private void RestoreScheduleSnapshot(ScheduleSnapshot snapshot)
    {
        _upcoming.Restore(snapshot.Upcoming);
        _upcomingOfflineSavedAt = snapshot.UpcomingOfflineSavedAt;
        UpdatedAt = snapshot.UpdatedAt;
    }

    /// <summary>
    /// Читает следующую страницу списка и добавляет её к загруженным.
    /// </summary>
    /// <param name="state">Список.</param>
    /// <param name="forCoverage">
    /// Страница догружается под день, а не листается человеком: тогда сбой не превращается
    /// в ошибку следующей страницы, а офлайн-ответ не показывает «не удалось загрузить ещё».
    /// </param>
    /// <param name="reportCoverageError">
    /// Для догрузки: записать сбой в <c>Error</c>, чтобы день не показал ложное «пусто».
    /// </param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если страница добавлена.</returns>
    private async Task<bool> LoadNextPageAsync(
        BookingListState state,
        bool forCoverage,
        bool reportCoverageError,
        CancellationToken cancellationToken)
    {
        if (state.IsLoadingPage)
        {
            return false;
        }

        var cursor = state.NextCursors.Count == 0 ? null : state.NextCursors[^1];

        if (cursor is null || state.PageCursors.Contains(cursor, StringComparer.Ordinal))
        {
            return false;
        }

        var generation = state.Generation;
        var profileEpoch = _profileEpoch;
        var profileId = _barberProfileId;
        var pageCount = state.Pages.Count;

        state.IsLoadingPage = true;
        state.PageError = null;
        NotifyViewState();

        var appended = false;

        try
        {
            if (_offline is null)
            {
                var page = await _bookingsApi.GetAsync(
                    state.Scope,
                    cursor,
                    PageSize,
                    cancellationToken);

                if (!IsCurrentPageLoad(state, generation, profileEpoch, profileId, cursor, pageCount))
                {
                    return false;
                }

                ApplyNextPage(state, page, cursor);
                appended = true;
            }
            else
            {
                PagedResponse<BarberBookingResponse>? fetchedPage = null;

                var result = await _offline.ReadAsync(
                    CacheKey(state),
                    async token =>
                    {
                        var page = await _bookingsApi.GetAsync(
                            state.Scope,
                            cursor,
                            PageSize,
                            token);

                        fetchedPage = page;

                        return BuildNextSnapshot(state, page);
                    },
                    CacheDurations.UserData,
                    cancellationToken);

                if (!IsCurrentPageLoad(state, generation, profileEpoch, profileId, cursor, pageCount))
                {
                    return false;
                }

                if (result.FromCache)
                {
                    if (!forCoverage)
                    {
                        // «Дальше» догружает только онлайн: сохранённый снимок уже показан,
                        // поэтому офлайн-ответ — обычная ошибка догрузки, а строки остаются.
                        state.PageError = BarberCabinetText.ReadError(
                            new HttpRequestException(),
                            LoadMoreErrorText);
                    }
                }
                else if (fetchedPage is not null)
                {
                    ApplyNextPage(state, fetchedPage, cursor);
                    appended = true;
                }
            }
        }
        catch (Exception exception)
        {
            var kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind != ApiFailureKind.None
                && IsCurrentPageLoad(state, generation, profileEpoch, profileId, cursor, pageCount))
            {
                if (forCoverage)
                {
                    if (reportCoverageError)
                    {
                        state.Error = BarberCabinetText.ReadError(exception, LoadErrorText);
                        state.FailureKind = kind;
                    }
                }
                else
                {
                    state.PageError = BarberCabinetText.ReadError(exception, LoadMoreErrorText);
                }
            }
        }
        finally
        {
            if (IsCurrentList(state, generation, profileEpoch, profileId))
            {
                if (appended && forCoverage)
                {
                    state.Error = null;
                    state.FailureKind = ApiFailureKind.None;
                }

                state.IsLoadingPage = false;
                NotifyViewState();
            }
        }

        return appended;
    }

    /// <summary>
    /// Проверяет, что ответ страницы ещё принадлежит текущему списку и курсору.
    /// </summary>
    /// <param name="state">Список.</param>
    /// <param name="generation">Поколение списка на момент запроса.</param>
    /// <param name="profileEpoch">Эпоха профиля на момент запроса.</param>
    /// <param name="profileId">Профиль на момент запроса.</param>
    /// <param name="cursor">Курсор, которым запрошена страница.</param>
    /// <param name="pageCount">Сколько страниц было загружено до запроса.</param>
    /// <returns><c>true</c>, если ответ можно применить.</returns>
    private bool IsCurrentPageLoad(
        BookingListState state,
        int generation,
        int profileEpoch,
        Guid? profileId,
        string cursor,
        int pageCount) =>
        generation == state.Generation
        && profileEpoch == _profileEpoch
        && profileId == _barberProfileId
        && state.Pages.Count == pageCount
        && state.NextCursors.Count > 0
        && string.Equals(state.NextCursors[^1], cursor, StringComparison.Ordinal);

    /// <summary>
    /// Проверяет, что список всё ещё тот же после запроса страницы.
    /// </summary>
    /// <param name="state">Список.</param>
    /// <param name="generation">Поколение списка на момент запроса.</param>
    /// <param name="profileEpoch">Эпоха профиля на момент запроса.</param>
    /// <param name="profileId">Профиль на момент запроса.</param>
    /// <returns><c>true</c>, если признак загрузки принадлежит этому запросу.</returns>
    private bool IsCurrentList(
        BookingListState state,
        int generation,
        int profileEpoch,
        Guid? profileId) =>
        generation == state.Generation
        && profileEpoch == _profileEpoch
        && profileId == _barberProfileId;

    /// <summary>
    /// Читает следующую страницу истории.
    /// </summary>
    private async Task GoNextCoreAsync()
    {
        if (!IsPast || IsFirstLoading || _isActionRunning > 0 || _past.IsLoadingPage)
        {
            return;
        }

        var profileEpoch = _profileEpoch;

        await _dataGate.WaitAsync(CancellationToken.None);
        try
        {
            if (profileEpoch != _profileEpoch
                || !IsPast
                || IsFirstLoading
                || _isActionRunning > 0
                || _past.IsLoadingPage)
            {
                return;
            }

            if (_past.PageIndex + 1 < _past.Pages.Count)
            {
                _past.PageIndex++;
                RebuildItems();
                NotifyViewState();

                return;
            }

            await LoadNextPageAsync(
                _past,
                forCoverage: false,
                reportCoverageError: true,
                CancellationToken.None);
        }
        finally
        {
            _dataGate.Release();
        }
    }

    /// <summary>
    /// Переключает вид; записи возвращают пейджер истории на первую страницу из кэша.
    /// </summary>
    /// <remarks>
    /// «История» при открытии перечитывает первую страницу: карточка может переехать туда
    /// по времени, без действия мастера, и закэшированный список окажется устаревшим.
    /// </remarks>
    private async Task SelectViewAsync(BarberBookingsView view)
    {
        if (View == view)
        {
            return;
        }

        if (view == BarberBookingsView.Schedule)
        {
            _upcoming.PageIndex = 0;
            _past.PageIndex = 0;
        }

        View = view;
        Announcement = null;

        RebuildItems();
        NotifyViewState();

        if (view != BarberBookingsView.Past)
        {
            return;
        }

        var profileEpoch = _profileEpoch;
        _past.Generation++;

        await _dataGate.WaitAsync(CancellationToken.None);
        try
        {
            _past.IsLoadingPage = false;
            _past.IsFirstLoading = false;

            if (profileEpoch != _profileEpoch || !IsPast)
            {
                return;
            }

            if (_past.HasLoaded && !_past.IsFirstLoading)
            {
                // Живая запись уходит в историю после десяти минут грейса, без действия мастера,
                // поэтому открытие вкладки должно перечитать её, а не показать кэш.
                await LoadFirstPageAsync(_past, FirstPageMode.Silent, CancellationToken.None);
            }
            else if (!_past.HasLoaded && !_past.IsFirstLoading)
            {
                await LoadFirstPageAsync(_past, FirstPageMode.Initial, CancellationToken.None);
            }
        }
        finally
        {
            _dataGate.Release();
        }

        if (profileEpoch == _profileEpoch)
        {
            TryStartAutoRetry(_past);
        }
    }

    /// <summary>
    /// Начинает действие над строкой и берёт её под защиту от двойного нажатия.
    /// </summary>
    private bool TryBeginAction(BarberBookingItem? item)
    {
        if (item is null || item.IsGap || item.IsBusy || _barberProfileId is null)
        {
            return false;
        }

        item.IsBusy = true;
        item.SetActionError(null);

        Interlocked.Increment(ref _isActionRunning);

        return true;
    }

    /// <summary>
    /// Освобождает строку после действия.
    /// </summary>
    private void EndAction(BarberBookingItem item)
    {
        item.IsBusy = false;

        Interlocked.Decrement(ref _isActionRunning);
    }

    /// <summary>
    /// Переводит сбой действия в текст и ставит его строке.
    /// </summary>
    private static void SetActionFailure(
        BarberBookingItem item,
        Exception exception,
        string fallback)
    {
        item.SetActionError(BarberCabinetText.ActionError(exception, fallback));
    }

    /// <summary>
    /// Убирает терминальную строку из списков.
    /// </summary>
    /// <remarks>
    /// Строка из «Ближайших» уходит целиком: завершённая, отменённая и неявка живут
    /// в истории. У строки из истории статус меняется на месте, но копия в «Ближайших»
    /// (если она там была) удаляется — иначе день показал бы устаревший статус.
    /// </remarks>
    private void RemoveTerminal(BarberBookingItem item)
    {
        _upcoming.Remove(item.Id);

        if (item.IsUpcoming)
        {
            _past.Remove(item.Id);
        }
    }

    /// <summary>
    /// Сбрасывает состояние списка.
    /// </summary>
    private static void ResetState(BookingListState state)
    {
        state.Generation++;
        state.Pages.Clear();
        state.PageCursors.Clear();
        state.NextCursors.Clear();
        state.PageIndex = 0;
        state.Error = null;
        state.PageError = null;
        state.FailureKind = ApiFailureKind.None;
        state.HasLoaded = false;
        state.IsFirstLoading = false;
        state.IsLoadingPage = false;
    }

    /// <summary>
    /// Запускает цикл повтора списка, если сбой повторяемый и раздел виден.
    /// </summary>
    private void TryStartAutoRetry(BookingListState state)
    {
        if (!_isVisible
            || state.Error is null
            || !state.FailureKind.IsRetryable()
            || state.IsFirstLoading
            || IsFirstLoading)
        {
            return;
        }

        var loop = state.IsUpcoming ? _upcomingAutoRetry : _pastAutoRetry;

        loop.Start(cancellationToken => RetryFirstPageAsync(state, cancellationToken));
    }

    /// <summary>
    /// Одна попытка цикла: повторить именно упавший список.
    /// </summary>
    private async Task<ApiFailureKind> RetryFirstPageAsync(
        BookingListState state,
        CancellationToken cancellationToken)
    {
        if (!_isVisible
            || state.Error is null
            || !state.FailureKind.IsRetryable())
        {
            return ApiFailureKind.None;
        }

        var profileEpoch = _profileEpoch;

        await _dataGate.WaitAsync(CancellationToken.None);
        try
        {
            if (profileEpoch != _profileEpoch
                || !_isVisible
                || state.Error is null
                || !state.FailureKind.IsRetryable()
                || _isSelectingDate)
            {
                return ApiFailureKind.None;
            }

            var selectedVersion = _selectedDateVersion;
            var snapshot = state.IsUpcoming ? CaptureScheduleSnapshot() : null;

            var kind = await LoadFirstPageAsync(
                state,
                FirstPageMode.Retry,
                cancellationToken,
                preserveTailWhenCursorMatches: state.IsUpcoming && state.HasLoaded);

            if (kind == ApiFailureKind.None && state.IsUpcoming)
            {
                TrimUpcomingTailWhenSelectedIsBeyondFirstPage(_selectedDate);
            }

            if (profileEpoch != _profileEpoch)
            {
                return ApiFailureKind.None;
            }

            if (kind == ApiFailureKind.None
                && state.IsUpcoming
                && View == BarberBookingsView.Schedule
                && selectedVersion == _selectedDateVersion)
            {
                var covered = await EnsureUpcomingCoverageAsync(
                    _selectedDate,
                    coverStripEnd: true,
                    reportCoverageError: true,
                    selectedVersion,
                    cancellationToken);

                if (profileEpoch != _profileEpoch || selectedVersion != _selectedDateVersion)
                {
                    return ApiFailureKind.None;
                }

                if (!covered && snapshot is not null && snapshot.Upcoming.Pages.Count > 0)
                {
                    _upcoming.RestorePages(snapshot.Upcoming);
                    _upcomingOfflineSavedAt = snapshot.UpcomingOfflineSavedAt;
                    NotifyViewState();
                }

                if (state.Error is not null && state.FailureKind.IsRetryable())
                {
                    return state.FailureKind;
                }
            }

            return kind;
        }
        finally
        {
            _dataGate.Release();
        }
    }

    /// <summary>
    /// Останавливает оба цикла, не трогая признак видимости.
    /// </summary>
    private void StopAutoRetryLoops()
    {
        _upcomingAutoRetry.Stop();
        _pastAutoRetry.Stop();
    }

    /// <summary>
    /// Переключает строку «Пробуем снова…» вслед за состоянием обоих циклов.
    /// </summary>
    private void OnAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _upcomingAutoRetry.IsRunning || _pastAutoRetry.IsRunning;

    /// <summary>
    /// Выбирает дату дня и догружает страницы, если выбранный день ещё не покрыт.
    /// </summary>
    /// <param name="date">Дата в пределах календарного окна.</param>
    /// <returns>Задача чтения недостающих страниц.</returns>
    private async Task SelectDateCoreAsync(DateOnly date)
    {
        if (_barberProfileId is null)
        {
            return;
        }

        var today = DeviceToday(_timeProvider.GetUtcNow());

        if (date < today || date > today.AddDays(BookingDateStrip.CalendarHorizonDays))
        {
            return;
        }

        var selectedVersion = ++_selectedDateVersion;
        var profileEpoch = _profileEpoch;
        _selectedDate = date;
        _isSelectingDate = true;
        RebuildItems();

        await _dataGate.WaitAsync(CancellationToken.None);
        try
        {
            if (selectedVersion != _selectedDateVersion || profileEpoch != _profileEpoch)
            {
                return;
            }

            await EnsureUpcomingCoverageAsync(
                _selectedDate,
                coverStripEnd: true,
                reportCoverageError: true,
                selectedVersion,
                CancellationToken.None);
        }
        finally
        {
            _dataGate.Release();

            if (selectedVersion == _selectedDateVersion && profileEpoch == _profileEpoch)
            {
                _isSelectingDate = false;
                RebuildItems();
                TryStartAutoRetry(_upcoming);
            }
        }
    }

    /// <summary>
    /// Держит выбранную дату внутри календарного окна при смене дня.
    /// </summary>
    /// <param name="today">Сегодняшняя дата устройства.</param>
    private void ClampSelectedDate(DateOnly today)
    {
        var clamped = BookingDateStrip.ClampSelected(today, _selectedDate);

        if (clamped == _selectedDate)
        {
            return;
        }

        _selectedDate = clamped;
        _selectedDateVersion++;
    }

    /// <summary>
    /// Откладывает пересборку строк до конца цепочки страниц.
    /// </summary>
    private void DeferRebuild() => _rebuildDeferral++;

    /// <summary>
    /// Снимает откладывание и пересобирает строки, когда цепочка закончилась.
    /// </summary>
    private void ResumeRebuild()
    {
        if (_rebuildDeferral > 0)
        {
            _rebuildDeferral--;
        }

        if (_rebuildDeferral == 0)
        {
            RebuildItems();
        }
    }

    /// <summary>
    /// Помечает уже идущие загрузки страниц устаревшими: начинается перечитывание списка.
    /// </summary>
    private void InvalidatePendingPageLoads()
    {
        _upcoming.Generation++;
        _past.Generation++;
    }

    /// <summary>
    /// Сбрасывает признаки загрузки, оставшиеся от отброшенных запросов.
    /// </summary>
    private void ResetPageLoadFlags()
    {
        _upcoming.IsLoadingPage = false;
        _past.IsLoadingPage = false;
        _upcoming.IsFirstLoading = false;
        _past.IsFirstLoading = false;
    }

    /// <summary>
    /// Обновляет карточки полосы дат: окно, выбор и точки наличия записей.
    /// </summary>
    /// <param name="today">Сегодняшняя дата устройства.</param>
    private void RefreshDateStrip(DateOnly today)
    {
        var desired = BookingDateStrip.Build(today, _selectedDate);
        var rebuild = DateOptions.Count != desired.Count;

        if (!rebuild)
        {
            for (var index = 0; index < desired.Count; index++)
            {
                if (DateOptions[index].Date != desired[index].Date)
                {
                    rebuild = true;

                    break;
                }
            }
        }

        var activeDays = LoadedActiveUpcomingDays();

        if (rebuild)
        {
            DateOptions.Clear();

            foreach (var option in desired)
            {
                option.HasBookings = activeDays.Contains(option.Date);
                DateOptions.Add(option);
            }

            return;
        }

        for (var index = 0; index < DateOptions.Count; index++)
        {
            var option = DateOptions[index];

            option.IsSelected = desired[index].IsSelected;
            option.HasBookings = activeDays.Contains(option.Date);
        }
    }

    /// <summary>
    /// Дни, на которые в загруженных «Ближайших» есть живые записи.
    /// </summary>
    /// <returns>Множество календарных дат устройства.</returns>
    private HashSet<DateOnly> LoadedActiveUpcomingDays()
    {
        var days = new HashSet<DateOnly>();

        foreach (var page in _upcoming.Pages)
        {
            foreach (var booking in page)
            {
                if (!booking.IsGap
                    && booking.IsUpcoming
                    && IsActiveStatus(booking.Status))
                {
                    days.Add(DeviceDay(booking.StartAt));
                }
            }
        }

        return days;
    }

    /// <summary>
    /// Записи «Ближайших» для ленты дня: сегодня — только первая страница, будущее — все
    /// загруженные страницы.
    /// </summary>
    /// <param name="day">Выбранный день.</param>
    /// <param name="today">Сегодняшняя дата устройства.</param>
    /// <returns>Источник записей для снимка дня.</returns>
    private List<BarberBookingItem> UpcomingItemsFor(DateOnly day, DateOnly today)
    {
        if (day == today)
        {
            return _upcoming.FirstPageItems;
        }

        var items = new List<BarberBookingItem>();

        foreach (var page in _upcoming.Pages)
        {
            items.AddRange(page);
        }

        return items;
    }

    /// <summary>
    /// Пересобирает строки текущего вида и снимок дня.
    /// </summary>
    private void RebuildItems()
    {
        if (_rebuildDeferral > 0)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow();
        var today = DeviceToday(now);

        ClampSelectedDate(today);

        _day = BuildDaySnapshot(now);

        var source = IsPast ? _past.CurrentItems : _day.Items;

        Items.Clear();

        foreach (var item in source)
        {
            item.UpdateNow(now);
            Items.Add(item);
        }

        _coverageIncomplete = IsSchedule
            && _upcoming.HasLoaded
            && Items.Count == 0
            && !UpcomingCovers(_selectedDate);

        RefreshDateStrip(today);
        NotifyViewState();
    }

    /// <summary>
    /// Собирает день: фильтр по дате устройства, слияние, сортировка и окна.
    /// </summary>
    /// <remarks>
    /// <para>
    /// В ленту попадают только живые записи — ожидающие подтверждения и подтверждённые.
    /// Завершённые, отменённые и неявки мастеру в ленте дня не нужны: они остаются в
    /// «Истории», а в дне занимали бы место рядом с работой, которую ещё нужно сделать.
    /// </para>
    /// <para>
    /// Сервер держит живую запись в «Ближайших» ещё десять минут после окончания визита,
    /// а затем отдаёт её только в «Истории», не меняя статус. Поэтому строка показывает
    /// день, только пока сервер вернул её в «Ближайших»: после грейса она уходит из
    /// дня и ждёт мастера в «Истории».
    /// </para>
    /// </remarks>
    private DaySnapshot BuildDaySnapshot(DateTimeOffset now)
    {
        var today = DeviceToday(now);
        var day = _selectedDate;
        var byId = new Dictionary<Guid, BarberBookingItem>();

        if (day == today)
        {
            foreach (var booking in _past.FirstPageItems)
            {
                if (!booking.IsGap && IsDeviceDay(booking.StartAt, day))
                {
                    byId[booking.Id] = booking;
                }
            }
        }

        foreach (var booking in UpcomingItemsFor(day, today))
        {
            if (!booking.IsGap && IsDeviceDay(booking.StartAt, day))
            {
                byId[booking.Id] = booking;
            }
        }

        var ordered = byId.Values
            .Where(booking => IsActiveStatus(booking.Status) && booking.IsUpcoming)
            .OrderBy(booking => booking.StartAt)
            .ThenBy(booking => booking.Id.ToString("D", CultureInfo.InvariantCulture), StringComparer.Ordinal)
            .ToList();

        var gapBefore = new Dictionary<Guid, BarberBookingItem>();
        var gapCount = 0;

        for (var index = 1; index < ordered.Count; index++)
        {
            var previous = ordered[index - 1];
            var following = ordered[index];
            var minutes = (int)Math.Round(
                (following.StartAt - previous.EndAt).TotalMinutes,
                MidpointRounding.AwayFromZero);

            if (minutes < MinVisibleGapMinutes)
            {
                continue;
            }

            gapBefore[following.Id] = BarberBookingItem.Gap(
                previous.EndAt,
                following.StartAt,
                minutes,
                following.TimeZone);

            gapCount++;
        }

        var visible = new List<BarberBookingItem>(PageSize);

        for (var index = 0; index < ordered.Count && index < PageSize; index++)
        {
            var booking = ordered[index];

            if (gapBefore.TryGetValue(booking.Id, out var gap))
            {
                visible.Add(gap);
            }

            visible.Add(booking);
        }

        foreach (var booking in ordered)
        {
            booking.UpdateNow(now);
        }

        // В ленте уже только живые записи; отменённая строка следующим клиентом не
        // считается, даже если её время ещё не прошло.
        var next = ordered.FirstOrDefault(booking => booking.EndAt > now);
        var revenue = ordered
            .Where(booking => booking.Status != BookingStatus.Cancelled)
            .Sum(booking => booking.Price);

        return new DaySnapshot(
            visible,
            BarberCabinetText.TodaySubtitle(day, ordered.Count, gapCount),
            BarberCabinetText.Summary(ordered.Count, revenue),
            next is null
                ? null
                : BarberCabinetText.NextClient(
                    next.StartAt,
                    next.EndAt,
                    now,
                    next.TimeZone),
            ordered.Count > PageSize);
    }

    /// <summary>
    /// Поднимает уведомления обо всех вычисляемых свойствах вида и состояния.
    /// </summary>
    private void NotifyViewState()
    {
        UpdateOfflineSavedAt();

        OnPropertyChanged(nameof(IsSchedule));
        OnPropertyChanged(nameof(IsPast));
        OnPropertyChanged(nameof(ShowDateStrip));
        OnPropertyChanged(nameof(SelectedDate));
        OnPropertyChanged(nameof(CalendarDate));
        OnPropertyChanged(nameof(CalendarMinimumDate));
        OnPropertyChanged(nameof(CalendarMaximumDate));
        OnPropertyChanged(nameof(ShowCreateBooking));
        OnPropertyChanged(nameof(ShowDayHeader));
        OnPropertyChanged(nameof(DayHeadingText));
        OnPropertyChanged(nameof(SelectedDateHeading));
        OnPropertyChanged(nameof(DaySubtitleText));
        OnPropertyChanged(nameof(TodaySummaryText));
        OnPropertyChanged(nameof(DaySummaryText));
        OnPropertyChanged(nameof(NextClientText));
        OnPropertyChanged(nameof(HasNextClient));
        OnPropertyChanged(nameof(ShowDayTruncated));
        OnPropertyChanged(nameof(DayTruncatedText));
        OnPropertyChanged(nameof(ShowFirstLoading));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyDescription));
        OnPropertyChanged(nameof(HasUpcomingError));
        OnPropertyChanged(nameof(HasPastError));
        OnPropertyChanged(nameof(HasPartialError));
        OnPropertyChanged(nameof(PartialErrorText));
        OnPropertyChanged(nameof(ShowPager));
        OnPropertyChanged(nameof(PageLabel));
        OnPropertyChanged(nameof(PageNumber));
        OnPropertyChanged(nameof(PageText));
        OnPropertyChanged(nameof(Offset));
        OnPropertyChanged(nameof(HasPrev));
        OnPropertyChanged(nameof(HasNext));
        OnPropertyChanged(nameof(NextCursor));
        OnPropertyChanged(nameof(IsLoadingPage));
        OnPropertyChanged(nameof(PageError));
    }

    /// <summary>
    /// Сегодняшняя дата в поясе устройства.
    /// </summary>
    private static DateOnly DeviceToday(DateTimeOffset now) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local).DateTime);

    /// <summary>
    /// Календарная дата устройства для момента.
    /// </summary>
    private static DateOnly DeviceDay(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.Local).DateTime);

    /// <summary>
    /// Запись ещё живая: ждёт подтверждения или уже подтверждена.
    /// </summary>
    /// <remarks>
    /// Ровно эти строки мастеру нужно отработать в ленте дня; завершённые, отменённые
    /// и неявки остаются в «Истории».
    /// </remarks>
    private static bool IsActiveStatus(BookingStatus status) =>
        status is BookingStatus.Pending or BookingStatus.Confirmed;

    /// <summary>
    /// Момент попадает в заданную календарную дату устройства.
    /// </summary>
    private static bool IsDeviceDay(DateTimeOffset instant, DateOnly day) =>
        DeviceDay(instant) == day;

    /// <summary>
    /// Как читать первую страницу: с индикатором, молча или тихим повтором.
    /// </summary>
    private enum FirstPageMode
    {
        /// <summary>
        /// Первое чтение: показать индикатор.
        /// </summary>
        Initial,

        /// <summary>
        /// Тихое обновление: строки остаются до ответа.
        /// </summary>
        Silent,

        /// <summary>
        /// Попытка цикла: не стирать причину ошибки до ответа.
        /// </summary>
        Retry,
    }

    /// <summary>
    /// Снимок дня для подписей и списка.
    /// </summary>
    private sealed record DaySnapshot(
        IReadOnlyList<BarberBookingItem> Items,
        string Subtitle,
        string Summary,
        string? NextClient,
        bool IsTruncated)
    {
        /// <summary>
        /// Пустой день до первого чтения.
        /// </summary>
        public static DaySnapshot Empty { get; } = new([], string.Empty, string.Empty, null, false);
    }

    /// <summary>
    /// Снимок состояния одного списка для отката операции.
    /// </summary>
    /// <param name="Pages">Страницы и их строки.</param>
    /// <param name="PageCursors">Курсоры запроса страниц.</param>
    /// <param name="NextCursors">Курсоры следования страниц.</param>
    /// <param name="PageIndex">Показанная страница.</param>
    /// <param name="Error">Ошибка первого чтения.</param>
    /// <param name="PageError">Ошибка следующей страницы.</param>
    /// <param name="FailureKind">Вид последнего сбоя.</param>
    /// <param name="HasLoaded">Первая страница когда-либо загружена.</param>
    /// <param name="IsFirstLoading">Идёт первое чтение.</param>
    private sealed record BookingListStateSnapshot(
        List<List<BarberBookingItem>> Pages,
        List<string?> PageCursors,
        List<string?> NextCursors,
        int PageIndex,
        string? Error,
        string? PageError,
        ApiFailureKind FailureKind,
        bool HasLoaded,
        bool IsFirstLoading);

    /// <summary>
    /// Снимок «Ближайших» и меток свежести для отката операции.
    /// </summary>
    /// <param name="Upcoming">Состояние списка «Ближайших».</param>
    /// <param name="UpcomingOfflineSavedAt">Момент сохранения кэша «Ближайших».</param>
    /// <param name="UpdatedAt">Показанная свежесть списков.</param>
    private sealed record ScheduleSnapshot(
        BookingListStateSnapshot Upcoming,
        DateTimeOffset? UpcomingOfflineSavedAt,
        DateTimeOffset? UpdatedAt);

    /// <summary>
    /// Состояние одного серверного списка: страницы, курсоры и ошибки.
    /// </summary>
    private sealed class BookingListState(string scope, bool isUpcoming)
    {
        public string Scope { get; } = scope;

        public bool IsUpcoming { get; } = isUpcoming;

        /// <summary>
        /// Закэшированные страницы: страница 0 — первая.
        /// </summary>
        public List<List<BarberBookingItem>> Pages { get; } = [];

        /// <summary>
        /// Курсор, которым запрошена каждая страница; у первой — <c>null</c>.
        /// </summary>
        public List<string?> PageCursors { get; } = [];

        /// <summary>
        /// Курсор следующей страницы каждого ответа.
        /// </summary>
        public List<string?> NextCursors { get; } = [];

        public int PageIndex { get; set; }

        public string? Error { get; set; }

        public string? PageError { get; set; }

        public ApiFailureKind FailureKind { get; set; } = ApiFailureKind.None;

        public bool HasLoaded { get; set; }

        public bool IsFirstLoading { get; set; }

        public bool IsLoadingPage { get; set; }

        public int Generation { get; set; }

        public IReadOnlyList<BarberBookingItem> CurrentItems =>
            Pages.Count == 0 || PageIndex >= Pages.Count ? [] : Pages[PageIndex];

        public List<BarberBookingItem> FirstPageItems =>
            Pages.Count == 0 ? [] : Pages[0];

        public string? NextCursor =>
            Pages.Count == 0 || PageIndex >= NextCursors.Count ? null : NextCursors[PageIndex];

        public bool HasNext =>
            PageIndex + 1 < Pages.Count
            || (Pages.Count > 0 && NextCursors[^1] is not null);

        /// <summary>
        /// Снимает копию состояния для возможного отката.
        /// </summary>
        /// <returns>Снимок страниц, курсоров и ошибок.</returns>
        public BookingListStateSnapshot Capture() => new(
            Pages.Select(page => new List<BarberBookingItem>(page)).ToList(),
            [.. PageCursors],
            [.. NextCursors],
            PageIndex,
            Error,
            PageError,
            FailureKind,
            HasLoaded,
            IsFirstLoading);

        /// <summary>
        /// Возвращает сохранённые страницы, курсоры и ошибки.
        /// </summary>
        /// <param name="snapshot">Снимок до операции.</param>
        public void Restore(BookingListStateSnapshot snapshot)
        {
            RestorePages(snapshot);
            Error = snapshot.Error;
            PageError = snapshot.PageError;
            FailureKind = snapshot.FailureKind;
            IsFirstLoading = snapshot.IsFirstLoading;
        }

        /// <summary>
        /// Возвращает только страницы и курсоры, оставляя свежую причину ошибки.
        /// </summary>
        /// <param name="snapshot">Снимок до операции.</param>
        public void RestorePages(BookingListStateSnapshot snapshot)
        {
            Pages.Clear();

            foreach (var page in snapshot.Pages)
            {
                Pages.Add([.. page]);
            }

            PageCursors.Clear();
            PageCursors.AddRange(snapshot.PageCursors);
            NextCursors.Clear();
            NextCursors.AddRange(snapshot.NextCursors);
            PageIndex = snapshot.PageIndex;
            HasLoaded = snapshot.HasLoaded;
            IsLoadingPage = false;
            Generation++;
        }

        /// <summary>
        /// Оставляет только первую страницу: хвост перечитается заново.
        /// </summary>
        public void TruncateToFirstPage()
        {
            if (Pages.Count <= 1)
            {
                return;
            }

            var nextCursor = NextCursors.Count > 0 ? NextCursors[0] : null;
            var firstPage = Pages[0];

            Pages.Clear();
            Pages.Add([.. firstPage]);
            PageCursors.Clear();
            PageCursors.Add(null);
            NextCursors.Clear();
            NextCursors.Add(nextCursor);
            PageIndex = 0;
        }

        /// <summary>
        /// Заменяет список первой страницей; долистанные страницы больше не нужны.
        /// </summary>
        public void ReplaceFirstPage(
            IReadOnlyList<BarberBookingItem> items,
            string? nextCursor)
        {
            Pages.Clear();
            PageCursors.Clear();
            NextCursors.Clear();

            Pages.Add([.. items]);
            PageCursors.Add(null);
            NextCursors.Add(nextCursor);
            PageIndex = 0;
        }

        /// <summary>
        /// Добавляет следующую страницу.
        /// </summary>
        public void AppendPage(
            IReadOnlyList<BarberBookingItem> items,
            string requestCursor,
            string? nextCursor)
        {
            Pages.Add([.. items]);
            PageCursors.Add(requestCursor);
            NextCursors.Add(nextCursor);
        }

        /// <summary>
        /// Удаляет строку из всех закэшированных страниц.
        /// </summary>
        public void Remove(Guid id)
        {
            foreach (var page in Pages)
            {
                page.RemoveAll(booking => booking.Id == id);
            }
        }
    }
}
