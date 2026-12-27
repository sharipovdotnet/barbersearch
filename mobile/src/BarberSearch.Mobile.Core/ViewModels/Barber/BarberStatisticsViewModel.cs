using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using BarberSearch.Contracts.BarberStatistics;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Barber;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Экран «Статистика» мастера: период, плитки обзора, клиенты, услуги, ритм недели,
/// отзывы, салоны и «требуют внимания».
/// </summary>
/// <remarks>
/// <para>
/// Экран отвечает на три вопроса: сколько мастер заработал, растёт ли он и что стоит
/// изменить. Поэтому данные лежат не одной таблицей, а секциями контракта: плитки
/// читают <c>overview</c>, строки — <c>clients</c>/<c>services</c>/<c>weekdays</c>/
/// <c>salons</c>, а репутация и незакрытые визиты — снимки профиля, не зависящие от
/// периода. Секция <c>series</c> не читается вовсе: вместо линии по дням телефон
/// показывает семь полос по дням недели (<c>mobile/AGENT.md</c> §5).
/// </para>
/// <para>
/// Период — последние 30 дней, сравнение включено. Пресеты и «сегодня» считаются от
/// <see cref="TimeProvider.GetLocalNow"/>: вечером в Екатеринбурге UTC-дата уже «вчера»,
/// и окно, собранное по UTC, потеряло бы сегодняшний день. Смена периода — новая
/// загрузка с индикатором, а не тихое обновление: числа другого периода нельзя выдавать
/// за текущие. Ответ прошлого периода не применяется — смена периода отменяет прежний
/// <see cref="CancellationTokenSource"/> и двигает поколение ответов.
/// </para>
/// <para>
/// Каждый ответ за период сохраняется через <see cref="IOfflineReader"/> в локальный кэш
/// под ключом из периода и режима сравнения. В офлайне экран показывает сохранённый период
/// с пометкой о сохранённых данных; смена периода, для которого записи нет, ведёт себя как
/// раньше — ошибка связи и повтор. <c>401</c>, <c>403</c> и <c>400</c> кэшем не подменяются.
/// Без ридера (<c>offline: null</c>) экран читает API напрямую, как до офлайн-режима.
/// </para>
/// <para>
/// Состояния ошибок повторяют кабинет: <c>401</c> завершает пару и показывает карточку
/// входа, <c>403</c> — «только мастеру», <c>400 barber.statistics.period</c> — подсказку
/// о периоде; ни один из них не повторяется. <c>429</c>, транспорт и <c>5xx</c>
/// повторяются сами (<see cref="AutoRetryLoop"/>), пока страница видна, — но только
/// чтение, не pull-to-refresh: у обновления свайпом своя строка ошибки. Ошибка тихого
/// перечитывания не стирает уже показанные числа.
/// </para>
/// <para>
/// ViewModel живёт в Core и не знает про MAUI: <see cref="FromDate"/> и
/// <see cref="ToDate"/> — <see cref="DateTime"/> ради <c>DatePicker</c>, но сам
/// контрол сюда не проникает.
/// </para>
/// <para>
/// Экран одинаково открывается страницей маршрута и разделом кабинета: контракт
/// <see cref="IBarberCabinetSection"/> сообщает, когда раздел показан и скрыт.
/// <see cref="Deactivate"/> останавливает только автоповтор и не стирает уже
/// прочитанные числа — их заменит следующее чтение при новом показе.
/// </para>
/// </remarks>
public sealed partial class BarberStatisticsViewModel : ObservableObject, IBarberCabinetSection, IDisposable
{
    /// <summary>
    /// Период по умолчанию: последние 30 дней, включая сегодня.
    /// </summary>
    private const int DefaultPeriodDays = 30;

    /// <summary>
    /// Максимальная длина своего периода: серверное правило и подпись ошибки.
    /// </summary>
    private const int MaxPeriodDays = 366;

    /// <summary>
    /// Порог малой выборки неявок: процент и дельта не печатаются.
    /// </summary>
    private const int SmallSampleThreshold = 10;

    /// <summary>
    /// Код ответа «период не проходит серверную проверку».
    /// </summary>
    private const string PeriodErrorCode = "barber.statistics.period";

    /// <summary>
    /// Прочерк для отсутствующего значения: <c>null</c> не подменяется нулём.
    /// </summary>
    private const string Dash = "—";

    private static string LoadFailedText => Loc.T("Не удалось загрузить статистику.");

    private static string PeriodErrorText => Loc.T("Проверьте период: максимум — 366 дней.");

    private readonly IBarberStatisticsApi _api;
    private readonly TokenSession _session;
    private readonly TimeProvider _timeProvider;
    private readonly AutoRetryLoop _autoRetry;
    private readonly IOfflineReader? _offline;

    private Guid _profileId = Guid.Empty;
    private bool _isInitialized;

    /// <summary>
    /// Экран или раздел виден: только тогда автоповтор ходит в сеть.
    /// </summary>
    private bool _isPageVisible;
    private bool _disposed;

    /// <summary>
    /// Начало применённого периода: по нему собирается запрос.
    /// </summary>
    private DateOnly _from;

    /// <summary>
    /// Конец применённого периода включительно.
    /// </summary>
    private DateOnly _to;

    /// <summary>
    /// Поколение ответов: поздний ответ прошлого периода не применяется.
    /// </summary>
    private int _generation;

    /// <summary>
    /// Источник отмены текущего чтения: новый запрос отменяет предыдущий.
    /// </summary>
    private CancellationTokenSource? _loadCts;

    /// <summary>
    /// Вид последнего сбоя чтения: по нему решает цикл автоповтора.
    /// </summary>
    private ApiFailureKind _failureKind;

    /// <summary>
    /// Момент сохранения показанных данных в кэше; <c>null</c>, когда показано свежее.
    /// </summary>
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Период пуст: ни визитов, ни записей, ни отмен, ни клиентов.
    /// </summary>
    private bool _isEmpty = true;

    /// <summary>
    /// Завершённых визитов в применённом ответе: от него зависит подсказка first-run.
    /// </summary>
    private int _visits;

    /// <summary>
    /// Создаёт экран статистики.
    /// </summary>
    /// <param name="api">Чтение статистики за период.</param>
    /// <param name="session">Сессия: <c>401</c> завершает пару токенов.</param>
    /// <param name="timeProvider">Часы: «сегодня» и пресеты считаются по местному времени.</param>
    /// <param name="autoRetry">
    /// Цикл автоповтора упавшего чтения; <c>null</c> — собственный цикл с обычным расписанием.
    /// </param>
    /// <param name="offline">
    /// Офлайн-чтение с локальным кэшем; <c>null</c> — читать API напрямую, как до офлайн-режима.
    /// </param>
    public BarberStatisticsViewModel(
        IBarberStatisticsApi api,
        TokenSession session,
        TimeProvider timeProvider,
        AutoRetryLoop? autoRetry = null,
        IOfflineReader? offline = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _api = api;
        _session = session;
        _timeProvider = timeProvider;
        _offline = offline;

        _autoRetry = autoRetry ?? new AutoRetryLoop();
        _autoRetry.StateChanged += OnAutoRetryStateChanged;
    }

    /// <inheritdoc />
    public Guid? BarberProfileId => _profileId == Guid.Empty ? null : _profileId;

    /// <summary>
    /// Строки клиентов: подпись и значение.
    /// </summary>
    public ObservableCollection<BarberStatisticsClientRow> ClientRows { get; } = [];

    /// <summary>
    /// Строки топ-услуг: название и «21 визит · 26 000 ₽».
    /// </summary>
    public ObservableCollection<BarberStatisticsServiceRow> ServiceRows { get; } = [];

    /// <summary>
    /// Семь дней недели: подпись, среднее и доля от лучшего дня.
    /// </summary>
    public ObservableCollection<BarberStatisticsWeekdayRow> WeekdayRows { get; } = [];

    /// <summary>
    /// Строки салонов: название и визиты с оборотом.
    /// </summary>
    public ObservableCollection<BarberStatisticsSalonRow> SalonRows { get; } = [];

    /// <summary>
    /// Идёт первое чтение периода: на экране индикатор, а не пустое состояние.
    /// </summary>
    [ObservableProperty]
    private bool _isFirstLoading;

    /// <summary>
    /// Идёт обновление: свайп вниз или тихое перечитывание при возврате на экран.
    /// </summary>
    [ObservableProperty]
    private bool _isRefreshing;

    /// <summary>
    /// Текущий период прочитан: экран показывает числа, а не первое чтение и не ошибку.
    /// </summary>
    [ObservableProperty]
    private bool _isReady;

    /// <summary>
    /// Сервер ответил <c>401</c>: пары токенов больше нет, нужен вход.
    /// </summary>
    [ObservableProperty]
    private bool _isSignInRequired;

    /// <summary>
    /// Сервер ответил <c>403</c>: раздел доступен только мастеру.
    /// </summary>
    [ObservableProperty]
    private bool _isForbidden;

    /// <summary>
    /// Причина сбоя первого чтения; <c>null</c>, пока данные показаны.
    /// </summary>
    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>
    /// Причина сбоя обновления: числа остаются, строка объясняет, что случилось.
    /// </summary>
    [ObservableProperty]
    private string? _refreshError;

    /// <summary>
    /// Цикл сам повторяет упавшее чтение: видна строка «Пробуем снова…».
    /// </summary>
    [ObservableProperty]
    private bool _isAutoRetrying;

    /// <summary>
    /// Причина отказа своего периода; <c>null</c> или пусто, когда ошибки нет.
    /// </summary>
    [ObservableProperty]
    private string? _customPeriodError;

    /// <summary>
    /// Время последнего чтения: «Обновлено в 12:40»; пусто, пока снимка нет.
    /// </summary>
    [ObservableProperty]
    private string? _updatedAtText;

    /// <summary>
    /// Подпись периода: «1–30 ноября 2026».
    /// </summary>
    [ObservableProperty]
    private string _periodLabel = string.Empty;

    /// <summary>
    /// Сравнение с прошлым периодом: по умолчанию включено.
    /// </summary>
    [ObservableProperty]
    private bool _compare;

    /// <summary>
    /// Выбранный пресет: 7, 30, 90 или 365; <c>null</c> — свои даты.
    /// </summary>
    [ObservableProperty]
    private int? _selectedPresetDays;

    /// <summary>
    /// Начало своих дат для <c>DatePicker</c>.
    /// </summary>
    [ObservableProperty]
    private DateTime _fromDate;

    /// <summary>
    /// Конец своих дат для <c>DatePicker</c>.
    /// </summary>
    [ObservableProperty]
    private DateTime _toDate;

    /// <summary>
    /// Панель своих дат раскрыта; состояние показа, а не данных.
    /// </summary>
    [ObservableProperty]
    private bool _isCustomPeriodOpen;

    /// <summary>
    /// Значение плитки «Визиты».
    /// </summary>
    [ObservableProperty]
    private string _visitsValue = Dash;

    /// <summary>
    /// Дельта визитов к прошлому периоду; <c>null</c>, когда сравнивать не с чем.
    /// </summary>
    [ObservableProperty]
    private string? _visitsDelta;

    /// <summary>
    /// Значение плитки «Оборот».
    /// </summary>
    [ObservableProperty]
    private string _turnoverValue = Dash;

    /// <summary>
    /// Дельта оборота к прошлому периоду; <c>null</c>, когда сравнивать не с чем.
    /// </summary>
    [ObservableProperty]
    private string? _turnoverDelta;

    /// <summary>
    /// Значение плитки «Средний чек»; при нуле визитов — прочерк.
    /// </summary>
    [ObservableProperty]
    private string _averageCheckValue = Dash;

    /// <summary>
    /// Дельта среднего чека; <c>null</c>, когда одной из сторон нет.
    /// </summary>
    [ObservableProperty]
    private string? _averageCheckDelta;

    /// <summary>
    /// Значение плитки «Неявки»: «3 из 8» на малой выборке, иначе «3 · 6 %».
    /// </summary>
    [ObservableProperty]
    private string _noShowValue = Dash;

    /// <summary>
    /// Дельта неявок в процентных пунктах; <c>null</c> на малой выборке.
    /// </summary>
    [ObservableProperty]
    private string? _noShowDelta;

    /// <summary>
    /// Строка под плитками: «Создано 52 · завершено 47».
    /// </summary>
    [ObservableProperty]
    private string _summaryText = string.Empty;

    /// <summary>
    /// Есть строки клиентов: блок «Клиенты» виден.
    /// </summary>
    [ObservableProperty]
    private bool _hasClients;

    /// <summary>
    /// Есть строки услуг: блок «Услуги» виден.
    /// </summary>
    [ObservableProperty]
    private bool _hasServices;

    /// <summary>
    /// Салоны есть и их больше одного: блок «Салоны» виден.
    /// </summary>
    [ObservableProperty]
    private bool _hasSalons;

    /// <summary>
    /// Есть дни недели: блок «Когда вы работаете» виден.
    /// </summary>
    [ObservableProperty]
    private bool _hasWeekdays;

    /// <summary>
    /// Строка «Остальные» с визитами и оборотом; <c>null</c>, когда остатка нет.
    /// </summary>
    [ObservableProperty]
    private string? _otherServicesText;

    /// <summary>
    /// Текущий рейтинг профиля: «4,8»; без отзывов — прочерк.
    /// </summary>
    [ObservableProperty]
    private string _ratingText = Dash;

    /// <summary>
    /// Все отзывы профиля: «26 отзывов».
    /// </summary>
    [ObservableProperty]
    private string _reviewsText = string.Empty;

    /// <summary>
    /// Отзывы, созданные в периоде.
    /// </summary>
    [ObservableProperty]
    private string _newReviewsText = string.Empty;

    /// <summary>
    /// Отзывы, ждущие публикации.
    /// </summary>
    [ObservableProperty]
    private string _pendingReviewsText = string.Empty;

    /// <summary>
    /// У профиля есть отзывы хотя бы в одном состоянии: снимок, новые или на модерации.
    /// </summary>
    [ObservableProperty]
    private bool _hasReviews;

    /// <summary>
    /// Лучший день недели: «Лучший день — понедельник»; пусто, когда визитов не было.
    /// </summary>
    [ObservableProperty]
    private string _bestWeekdayText = string.Empty;

    /// <summary>
    /// Пояс салона для блока «Как считаем»: «Часовой пояс: Asia/Yekaterinburg».
    /// </summary>
    [ObservableProperty]
    private string _timeZoneText = string.Empty;

    /// <summary>
    /// Есть незакрытые визиты: блок «Требуют внимания» виден.
    /// </summary>
    [ObservableProperty]
    private bool _hasAttention;

    /// <summary>
    /// Строка «3 визита не закрыты»: только счётчик, без пояснения.
    /// </summary>
    [ObservableProperty]
    private string _attentionText = string.Empty;

    /// <summary>
    /// Начало самого старого незакрытого визита: «27 ноября 2026, 14:00».
    /// </summary>
    [ObservableProperty]
    private string _attentionOldestText = string.Empty;

    /// <summary>
    /// Период прочитан и в нём есть хоть что-то: плитки и секции видны.
    /// </summary>
    /// <remarks>
    /// Период с одними созданными записями пустым не считается: плитки показывают
    /// честные нули, а <see cref="ShowFirstRun"/> объясняет, почему визитов ещё нет.
    /// </remarks>
    public bool HasData => IsReady && !_isEmpty;

    /// <summary>
    /// Период пуст: ни визитов, ни записей, ни отмен, ни клиентов.
    /// </summary>
    public bool ShowEmpty => IsReady && _isEmpty;

    /// <summary>
    /// Записи в периоде есть, а завершённых визитов нет: статистика появится после первого.
    /// </summary>
    public bool ShowFirstRun => IsReady && !_isEmpty && _visits == 0;

    /// <summary>
    /// Пометка «показаны сохранённые данные» с моментом сохранения; <c>null</c>, когда
    /// показан свежий ответ или данных нет.
    /// </summary>
    public string? OfflineNotice => _offlineSavedAt is { } at ? OfflineText.Notice(at) : null;

    /// <summary>
    /// Показаны ли сохранённые данные: тогда над содержимым видна пометка.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// Цикл автоповтора: тестам нужен счётчик попыток и завершение.
    /// </summary>
    internal AutoRetryLoop AutoRetry => _autoRetry;

    /// <summary>
    /// Завершается, когда цикл автоповтора останавливается.
    /// </summary>
    internal Task AutoRetryCompletion => _autoRetry.Completion;

    /// <summary>
    /// Готовит экран к профилю мастера и ставит период по умолчанию один раз.
    /// </summary>
    /// <remarks>
    /// Повторный вызов с тем же профилем ничего не делает: Shell может применить
    /// параметры маршрута ещё раз, и сброс уже прочитанного периода был бы ложным
    /// возвратом к «последним 30 дням». Другой профиль — другая статистика, поэтому
    /// состояние сбрасывается полностью.
    /// </remarks>
    /// <param name="barberProfileId">Профиль мастера: сервер берёт его из claim'а токена.</param>
    public void Initialize(Guid barberProfileId)
    {
        if (_isInitialized && _profileId == barberProfileId)
        {
            OnPropertyChanged(nameof(BarberProfileId));

            return;
        }

        _profileId = barberProfileId;
        _isInitialized = true;

        OnPropertyChanged(nameof(BarberProfileId));

        StopAutoRetry();
        CancelLoad();

        _generation++;
        _failureKind = ApiFailureKind.None;

        IsReady = false;
        ClearData();

        IsFirstLoading = false;
        IsRefreshing = false;
        IsSignInRequired = false;
        IsForbidden = false;
        ErrorMessage = null;
        RefreshError = null;
        IsAutoRetrying = false;
        CustomPeriodError = null;
        IsCustomPeriodOpen = false;

        Compare = true;
        SelectedPresetDays = DefaultPeriodDays;

        var today = LocalToday();

        SetPeriod(today.AddDays(-(DefaultPeriodDays - 1)), today);
    }

    /// <summary>
    /// Читает период при появлении экрана или раздела: первый раз с индикатором, дальше — тихо.
    /// </summary>
    /// <remarks>
    /// Тихое перечитывание не стирает показанные числа: сбой после успешного чтения
    /// оставляет данные и пишет причину строкой обновления, а не карточкой ошибки.
    /// Вызов помечает экран видимым: сбой повторяемого чтения уже может запустить
    /// автоповтор, даже если раздел кабинета не вызывал <see cref="StartAutoRetry"/>.
    /// </remarks>
    /// <param name="cancellationToken">Токен экрана.</param>
    /// <returns>Задача чтения.</returns>
    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        if (_profileId == Guid.Empty)
        {
            return;
        }

        _isPageVisible = true;

        if (IsReady)
        {
            if (IsFirstLoading)
            {
                return;
            }

            IsRefreshing = true;

            try
            {
                await LoadAsync(LoadMode.Silent, cancellationToken);
            }
            finally
            {
                IsRefreshing = false;
            }

            return;
        }

        if (IsFirstLoading)
        {
            return;
        }

        await LoadAsync(LoadMode.Initial, cancellationToken);
    }

    /// <summary>
    /// Перечитывает текущий период свайпом вниз.
    /// </summary>
    /// <remarks>
    /// Ошибка обновления сохраняет числа и показывается строкой; цикл автоповтора
    /// сюда не подключается: жест человека — это уже повтор, и второй фон ему не нужен.
    /// </remarks>
    /// <returns>Задача чтения.</returns>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (!IsReady || IsFirstLoading || IsRefreshing || _profileId == Guid.Empty)
        {
            IsRefreshing = false;

            return;
        }

        _autoRetry.Stop();
        IsRefreshing = true;

        try
        {
            await LoadAsync(LoadMode.Pull, CancellationToken.None);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>
    /// Повторяет первое чтение по кнопке.
    /// </summary>
    /// <returns>Задача чтения.</returns>
    [RelayCommand]
    private async Task RetryAsync()
    {
        if (_profileId == Guid.Empty || IsSignInRequired || IsForbidden)
        {
            return;
        }

        _autoRetry.Stop();

        _failureKind = ApiFailureKind.None;
        IsReady = false;
        ErrorMessage = null;
        RefreshError = null;

        // Пока идёт повтор, числа не видны: пометка о сохранённых данных не должна
        // пережить экран, на котором этих данных уже нет.
        SetOfflineSavedAt(null);

        await LoadAsync(LoadMode.Initial, CancellationToken.None);
    }

    /// <summary>
    /// Переключает период на пресет 7/30/90/365 дней и перезагружает статистику.
    /// </summary>
    /// <remarks>
    /// «Сегодня» и начало окна считаются от местного времени устройства, а не от UTC:
    /// вечером в Екатеринбурге UTC-дата уже «вчера», и пресет потерял бы день.
    /// Смена периода — новая загрузка с индикатором: числа прошлого периода не должны
    /// остаться под новой подписью.
    /// </remarks>
    /// <param name="days">Длина периода в днях, включая сегодня.</param>
    /// <returns>Задача чтения.</returns>
    public async Task SelectPresetAsync(int days)
    {
        if (_profileId == Guid.Empty || days <= 0)
        {
            return;
        }

        _autoRetry.Stop();

        _failureKind = ApiFailureKind.None;
        CustomPeriodError = null;
        SelectedPresetDays = days;

        var today = LocalToday();

        SetPeriod(today.AddDays(-(days - 1)), today);

        await ReloadAsync();
    }

    /// <summary>
    /// Применяет свои даты: проверяет границы и загружает период.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Проверка на клиенте — <c>from &lt;= to</c> и не больше 366 дней; сообщение одно на
    /// обе причины, потому что обе означают «такой период не посчитать». При ошибке
    /// запрос не уходит, а прежние данные остаются на экране.
    /// </para>
    /// <para>
    /// Успешное применение снимает выбор пресета: подсвеченных кнопок периода больше нет,
    /// даты пришли из полей. Сервер всё равно проверяет тот же период и может ответить
    /// <c>400 barber.statistics.period</c>; тогда причина показывается здесь же.
    /// </para>
    /// </remarks>
    /// <returns>Задача чтения.</returns>
    public async Task ApplyCustomPeriodAsync()
    {
        if (_profileId == Guid.Empty)
        {
            return;
        }

        var from = DateOnly.FromDateTime(FromDate);
        var to = DateOnly.FromDateTime(ToDate);
        var days = to.DayNumber - from.DayNumber + 1;

        if (days < 1 || days > MaxPeriodDays)
        {
            CustomPeriodError = PeriodErrorText;

            return;
        }

        _autoRetry.Stop();

        _failureKind = ApiFailureKind.None;
        CustomPeriodError = null;
        SelectedPresetDays = null;

        SetPeriod(from, to);

        await ReloadAsync();
    }

    /// <summary>
    /// Включает или выключает сравнение с прошлым периодом и перезагружает текущий.
    /// </summary>
    /// <remarks>
    /// Сравнение — отдельный флажок, а не часть пресета: смена периода его сохраняет,
    /// а выключение убирает все <c>previous</c> из ответа и дельты с экрана.
    /// </remarks>
    /// <param name="compare">Сравнивать ли с прошлым периодом.</param>
    /// <returns>Задача чтения.</returns>
    public async Task SetCompareAsync(bool compare)
    {
        if (_profileId == Guid.Empty || Compare == compare)
        {
            return;
        }

        Compare = compare;

        _autoRetry.Stop();

        _failureKind = ApiFailureKind.None;

        await ReloadAsync();
    }

    /// <summary>
    /// Включает автоповтор: экран или раздел виден.
    /// </summary>
    /// <remarks>
    /// Идемпотентен: без повторяемого сбоя или уже работающего цикла ничего не делает.
    /// </remarks>
    public void StartAutoRetry()
    {
        _isPageVisible = true;

        TryStartAutoRetry();
    }

    /// <summary>
    /// Останавливает автоповтор, не стирая показанные числа.
    /// </summary>
    public void StopAutoRetry()
    {
        _isPageVisible = false;

        _autoRetry.Stop();

        IsAutoRetrying = false;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Это тот же <see cref="StopAutoRetry"/>: скрытый раздел не опрашивает сеть, а
    /// прочитанные числа остаются до следующего показа.
    /// </remarks>
    public void Deactivate() => StopAutoRetry();

    /// <summary>
    /// Освобождает экран: останавливает цикл и отписывается от него.
    /// </summary>
    /// <remarks>
    /// Страница уходит из стека, и тихая попытка не должна пережить свой ViewModel.
    /// Цикл останавливается до отписки, чтобы <see cref="IsAutoRetrying"/> успел стать
    /// <c>false</c> и привязка не осталась в положении «повтор идёт». Идущее чтение
    /// отменяется и не сможет применить ответ: поколение ответов уже сдвинуто.
    /// </remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _isPageVisible = false;

        _autoRetry.Stop();
        _autoRetry.StateChanged -= OnAutoRetryStateChanged;

        _generation++;
        CancelLoad();

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Читает период и раскладывает ответ по экрану.
    /// </summary>
    /// <param name="mode">Показать индикатор, перечитать тихо, обновить свайпом или повторить.</param>
    /// <param name="cancellationToken">Токен экрана или цикла.</param>
    /// <returns>Вид сбоя: по нему решает цикл автоповтора.</returns>
    private async Task<ApiFailureKind> LoadAsync(
        LoadMode mode,
        CancellationToken cancellationToken)
    {
        var generation = ++_generation;
        var cts = StartRequest(cancellationToken);

        if (mode == LoadMode.Initial)
        {
            IsFirstLoading = true;
            ErrorMessage = null;
        }

        var kind = ApiFailureKind.None;

        try
        {
            var read = await ReadStatisticsAsync(cts.Token);

            // Поздний ответ прошлого периода не применяется: иначе он вернул бы числа
            // периода, который человек уже сменил.
            if (generation != _generation)
            {
                return ApiFailureKind.None;
            }

            Apply(read.Value);

            // Пометка показывает самый старый момент среди показанных сохранённых данных;
            // данных за период один ответ, поэтому берётся его момент. Свежий ответ,
            // заменивший сохранённый, пометку снимает.
            SetOfflineSavedAt(read.FromCache ? read.SavedAt : null);

            _failureKind = ApiFailureKind.None;
            IsForbidden = false;
            IsSignInRequired = false;
            ErrorMessage = null;
            RefreshError = null;
            CustomPeriodError = null;
            IsReady = true;
        }
        catch (Exception exception)
        {
            if (generation != _generation)
            {
                return ApiFailureKind.None;
            }

            kind = ApiFailureClassifier.Classify(exception, cts.Token);

            if (kind == ApiFailureKind.None)
            {
                return ApiFailureKind.None;
            }

            _failureKind = kind;

            await HandleFailureAsync(exception, kind, mode);
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
            }

            if (generation == _generation)
            {
                IsFirstLoading = false;
            }

            cts.Dispose();
        }

        if (kind.IsRetryable() && mode != LoadMode.Pull)
        {
            TryStartAutoRetry();
        }

        return kind;
    }

    /// <summary>
    /// Читает статистику за применённый период: через офлайн-ридер или напрямую у API.
    /// </summary>
    /// <remarks>
    /// Период и сравнение запоминаются до чтения: ключ кэша и запрос должны говорить об
    /// одном и том же окне, даже если человек сменит период, пока чтение ещё идёт.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены текущего чтения.</param>
    /// <returns>Ответ статистики и признак, взят ли он из кэша.</returns>
    private async Task<OfflineResult<BarberStatisticsResponse>> ReadStatisticsAsync(
        CancellationToken cancellationToken)
    {
        var from = _from;
        var to = _to;
        var compare = Compare;

        if (_offline is null)
        {
            var response = await _api.GetAsync(from, to, compare, cancellationToken);

            return new OfflineResult<BarberStatisticsResponse>(response, false, null);
        }

        return await _offline.ReadAsync(
            StatisticsCacheKey(from, to, compare),
            ct => _api.GetAsync(from, to, compare, ct),
            CacheDurations.UserData,
            cancellationToken);
    }

    /// <summary>
    /// Ключ кэша ответа статистики за период.
    /// </summary>
    /// <remarks>
    /// В ключ входят обе границы периода и режим сравнения: ответ с прошлым периодом и
    /// без него — разные числа, и один ключ отдал бы их за другие.
    /// </remarks>
    /// <param name="from">Первый день периода включительно.</param>
    /// <param name="to">Последний день периода включительно.</param>
    /// <param name="compare">Считался ли прошлый период.</param>
    /// <returns>Ключ вида <c>user:barber-statistics:2026-10-17:2026-11-15:True</c>.</returns>
    private static string StatisticsCacheKey(DateOnly from, DateOnly to, bool compare) =>
        CacheKeys.User(FormattableString.Invariant(
            $"barber-statistics:{from:yyyy-MM-dd}:{to:yyyy-MM-dd}:{compare}"));

    /// <summary>
    /// Ставит или снимает пометку о сохранённых данных и уведомляет привязки.
    /// </summary>
    /// <param name="savedAt">Момент сохранения показанных данных; <c>null</c> — данные свежие.</param>
    private void SetOfflineSavedAt(DateTimeOffset? savedAt)
    {
        if (_offlineSavedAt == savedAt)
        {
            return;
        }

        _offlineSavedAt = savedAt;

        OnPropertyChanged(nameof(OfflineNotice));
        OnPropertyChanged(nameof(HasOfflineNotice));
    }

    /// <summary>
    /// Выбирает состояние экрана и текст по сбою чтения.
    /// </summary>
    /// <param name="exception">Исключение запроса.</param>
    /// <param name="kind">Вид сбоя из классификатора.</param>
    /// <param name="mode">Режим чтения: от него зависит, куда писать причину.</param>
    /// <returns>Задача обработки, когда нужен <c>ClearAsync</c>.</returns>
    private async Task HandleFailureAsync(
        Exception exception,
        ApiFailureKind kind,
        LoadMode mode)
    {
        if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Unauthorized })
        {
            // Пара мертва: экран показывает карточку входа, повтор не запускается.
            await EndSessionAsync();

            return;
        }

        if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Forbidden })
        {
            // Роль не появится от повтора: данные скрываются, цикл не нужен.
            ApplyForbiddenState();

            return;
        }

        if (IsPeriodRejected(exception))
        {
            CustomPeriodError = PeriodErrorText;
            SetFailureMessage(PeriodErrorText, mode);

            return;
        }

        SetFailureMessage(BarberStatisticsText.Error(exception, kind, LoadFailedText), mode);
    }

    /// <summary>
    /// Показывает причину сбоя в том месте экрана, где её ждут.
    /// </summary>
    /// <remarks>
    /// Пока данные показаны, причина уходит в строку обновления, а карточка первой
    /// ошибки остаётся пустой — иначе она перекрыла бы уже прочитанные числа.
    /// </remarks>
    /// <param name="message">Текст для человека.</param>
    /// <param name="mode">Режим чтения.</param>
    private void SetFailureMessage(string message, LoadMode mode)
    {
        if (mode == LoadMode.Pull || (IsReady && mode != LoadMode.Initial))
        {
            RefreshError = message;
        }
        else
        {
            ErrorMessage = message;
        }
    }

    /// <summary>
    /// Перезагружает текущий период с индикатором первого чтения.
    /// </summary>
    /// <returns>Задача чтения.</returns>
    private async Task ReloadAsync()
    {
        IsReady = false;

        ClearData();

        ErrorMessage = null;
        RefreshError = null;

        await LoadAsync(LoadMode.Initial, CancellationToken.None);
    }

    /// <summary>
    /// Запоминает применённый период и обновляет его подпись.
    /// </summary>
    /// <param name="from">Первый день включительно.</param>
    /// <param name="to">Последний день включительно.</param>
    private void SetPeriod(DateOnly from, DateOnly to)
    {
        _from = from;
        _to = to;

        PeriodLabel = BarberStatisticsText.PeriodLabel(from, to);
        FromDate = from.ToDateTime(TimeOnly.MinValue);
        ToDate = to.ToDateTime(TimeOnly.MinValue);
    }

    /// <summary>
    /// Раскладывает ответ API по плиткам, строкам и подписям.
    /// </summary>
    /// <remarks>
    /// <c>series</c> не читается: мобильный экран показывает ритм семью полосами по дням
    /// недели, а линия по дням осталась вебу.
    /// </remarks>
    /// <param name="response">Статистика за период.</param>
    private void Apply(BarberStatisticsResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);

        var overview = response.Overview;
        var previous = overview.Previous;

        VisitsValue = BarberStatisticsText.Number(overview.Visits);
        VisitsDelta = previous is null
            ? null
            : NullIfDash(BarberStatisticsText.Delta(overview.Visits, previous.Visits));

        TurnoverValue = BarberStatisticsText.Money(overview.Turnover);
        TurnoverDelta = previous is null
            ? null
            : NullIfDash(BarberStatisticsText.Delta(overview.Turnover, previous.Turnover));

        AverageCheckValue = overview.AverageCheck is { } averageCheck
            ? BarberStatisticsText.Money(averageCheck)
            : Dash;
        AverageCheckDelta = previous?.AverageCheck is { } previousAverage
            && overview.AverageCheck is { } currentAverage
                ? NullIfDash(BarberStatisticsText.Delta(currentAverage, previousAverage))
                : null;

        NoShowValue = BarberStatisticsText.NoShow(
            overview.NoShow.Count,
            overview.NoShow.Sample,
            overview.NoShow.Rate);

        // На малой выборке дельты нет вовсе: процент от восьми визитов врёт, а процент
        // от процента — тем более. Доля сравнивается в пунктах, как в вебе.
        NoShowDelta = previous is not null && overview.NoShow.Sample >= SmallSampleThreshold
            ? NullIfDash(BarberStatisticsText.Delta(
                overview.NoShow.Rate,
                previous.NoShow.Rate,
                points: true))
            : null;

        SummaryText = BarberStatisticsText.Summary(overview.BookingsCreated, overview.Visits);

        _visits = overview.Visits;
        _isEmpty = overview.Visits == 0
            && overview.BookingsCreated == 0
            && overview.Cancellations == 0
            && response.Clients.WithVisit == 0;

        ApplyClients(response.Clients);
        ApplyServices(response.Services);
        ApplyWeekdays(response.Weekdays);
        ApplySalons(response.Salons);
        ApplyQuality(response.Quality);
        ApplyAttention(response.Attention, response.Period.TimeZone);

        PeriodLabel = BarberStatisticsText.PeriodLabel(response.Period.From, response.Period.To);
        TimeZoneText = Loc.T("Часовой пояс: {0}", response.Period.TimeZone);

        // Момент снимка приходит в поясе салона: переводить его в пояс телефона нельзя,
        // иначе экран сказал бы «обновлено» по чужим часам.
        UpdatedAtText = Loc.T(
            "Обновлено в {0}",
            response.GeneratedAt.ToString("HH:mm", Loc.Culture));

        NotifyDataState();
    }

    /// <summary>
    /// Заполняет строки клиентов.
    /// </summary>
    /// <param name="clients">Клиентская база периода.</param>
    private void ApplyClients(BarberStatisticsClientsResponse clients)
    {
        ArgumentNullException.ThrowIfNull(clients);

        ClientRows.Clear();
        ClientRows.Add(new BarberStatisticsClientRow(
            Loc.T("С визитом"),
            BarberStatisticsText.Number(clients.WithVisit)));
        ClientRows.Add(new BarberStatisticsClientRow(
            Loc.T("Новые"),
            BarberStatisticsText.Number(clients.New)));
        ClientRows.Add(new BarberStatisticsClientRow(
            Loc.T("Повторные"),
            BarberStatisticsText.Returning(clients.Returning, clients.ReturnRate)));
        ClientRows.Add(new BarberStatisticsClientRow(
            Loc.T("Без аккаунта"),
            BarberStatisticsText.Number(clients.GuestVisits)));

        // Пустой период уже показан своей карточкой: четыре нулевые строки клиентов рядом
        // с ней читались бы как второй ответ на тот же вопрос.
        HasClients = !_isEmpty && ClientRows.Count > 0;
    }

    /// <summary>
    /// Заполняет строки топ-услуг и остаток.
    /// </summary>
    /// <param name="services">Услуги периода.</param>
    private void ApplyServices(BarberStatisticsServicesResponse services)
    {
        ArgumentNullException.ThrowIfNull(services);

        ServiceRows.Clear();

        foreach (var row in services.Rows)
        {
            ServiceRows.Add(new BarberStatisticsServiceRow(
                row.Name,
                BarberStatisticsText.ServiceMeta(row.Visits, row.Turnover)));
        }

        HasServices = !_isEmpty && ServiceRows.Count > 0;

        // Строка «Остальные» живёт одной строкой под списком: null значит, что топ
        // покрыл все услуги, и места под пустую подпись не остаётся.
        OtherServicesText = services.Other is { } other
            ? BarberStatisticsText.ServiceMeta(other.Visits, other.Turnover)
            : null;
    }

    /// <summary>
    /// Заполняет семь полос дней недели и подпись лучшего дня.
    /// </summary>
    /// <param name="weekdays">Дни недели из ответа.</param>
    private void ApplyWeekdays(IReadOnlyList<BarberStatisticsWeekdayResponse> weekdays)
    {
        ArgumentNullException.ThrowIfNull(weekdays);

        WeekdayRows.Clear();

        var maxAverage = weekdays
            .Where(day => day.Average is > 0)
            .Select(day => day.Average!.Value)
            .DefaultIfEmpty(0m)
            .Max();

        foreach (var day in weekdays.OrderBy(day => day.Weekday))
        {
            var averageText = day.Average is { } average
                ? average.ToString("0.#", Loc.Culture)
                : Dash;

            // Полоса — доля от лучшего дня, а не абсолютное число: она отвечает на вопрос
            // «когда у меня пусто», и сравнивать дни между собой честнее, чем с нулём.
            var progress = day.Average is { } value && value > 0m && maxAverage > 0m
                ? (double)Math.Clamp(value / maxAverage, 0m, 1m)
                : 0d;

            WeekdayRows.Add(new BarberStatisticsWeekdayRow(
                BarberStatisticsText.ShortWeekday(day.Weekday),
                averageText,
                progress));
        }

        HasWeekdays = !_isEmpty && WeekdayRows.Count > 0;

        // Дни без визитов и дни с нулевым средним не участвуют: «лучший» не должен
        // доставаться дню, в который мастер не работал. При равенстве побеждает
        // более ранний день недели, как в вебе.
        var best = weekdays
            .Where(day => day.Average is > 0)
            .OrderByDescending(day => day.Average)
            .ThenBy(day => day.Weekday)
            .FirstOrDefault();

        BestWeekdayText = best is null
            ? string.Empty
            : Loc.T("Лучший день — {0}", WeekdayName(best.Weekday));
    }

    /// <summary>
    /// Заполняет строки салонов.
    /// </summary>
    /// <param name="salons">Разбивка по салонам.</param>
    private void ApplySalons(IReadOnlyList<BarberStatisticsSalonRowResponse> salons)
    {
        ArgumentNullException.ThrowIfNull(salons);

        SalonRows.Clear();

        foreach (var salon in salons)
        {
            // Та же форма, что у услуги: визиты и оборот через общий плюрал.
            SalonRows.Add(new BarberStatisticsSalonRow(
                salon.Name,
                BarberStatisticsText.ServiceMeta(salon.Visits, salon.Turnover)));
        }

        // Один салон ничего не сравнивает: блок показывается только при двух и больше.
        HasSalons = !_isEmpty && salons.Count > 1;
    }

    /// <summary>
    /// Заполняет снимок репутации.
    /// </summary>
    /// <param name="quality">Рейтинг и отзывы профиля.</param>
    private void ApplyQuality(BarberStatisticsQualityResponse quality)
    {
        ArgumentNullException.ThrowIfNull(quality);

        // Отзыв на модерации — уже отзыв: «Пока нет отзывов» при нём было бы неправдой.
        HasReviews = quality.ReviewsCount > 0
            || quality.NewReviews > 0
            || quality.PendingReviews > 0;

        RatingText = BarberProfileText.RatingText(quality.Rating);
        ReviewsText = Loc.Plural(PluralKey.Reviews, quality.ReviewsCount);
        NewReviewsText = BarberStatisticsText.Number(quality.NewReviews);
        PendingReviewsText = BarberStatisticsText.Number(quality.PendingReviews);
    }

    /// <summary>
    /// Заполняет блок «Требуют внимания»: счётчик и начало самого старого визита.
    /// </summary>
    /// <param name="attention">Снимок незакрытых визитов.</param>
    /// <param name="timeZoneId">IANA-пояс салона: момент показывается в нём.</param>
    private void ApplyAttention(
        BarberStatisticsAttentionResponse attention,
        string timeZoneId)
    {
        ArgumentNullException.ThrowIfNull(attention);

        HasAttention = attention.UnclosedVisits > 0;
        AttentionText = HasAttention
            ? BarberStatisticsText.Attention(attention.UnclosedVisits)
            : string.Empty;

        AttentionOldestText = HasAttention && attention.OldestStartAt is { } oldest
            ? OldestText(oldest, timeZoneId)
            : string.Empty;
    }

    /// <summary>
    /// Форматирует начало самого старого незакрытого визита в поясе салона.
    /// </summary>
    /// <remarks>
    /// Строка — только дата и время: блок уже назван «Требуют внимания», и повторять
    /// подпись в каждой строке незачем. Неизвестный пояс показывается как UTC, как и
    /// в остальном кабинете.
    /// </remarks>
    /// <param name="moment">Момент начала визита.</param>
    /// <param name="timeZoneId">IANA-пояс салона.</param>
    /// <returns>«27 ноября 2026, 14:00».</returns>
    private static string OldestText(DateTimeOffset moment, string timeZoneId)
    {
        var timeZone = SalonClock.TryResolve(timeZoneId);
        var local = timeZone is null ? moment.ToUniversalTime() : SalonClock.ToLocal(moment, timeZone);
        var date = DateOnly.FromDateTime(local.DateTime);

        return string.Concat(
            BarberStatisticsText.PeriodLabel(date, date),
            ", ",
            SalonClock.FormatTime(moment, timeZone));
    }

    /// <summary>
    /// Полное название дня недели: «понедельник», «Monday».
    /// </summary>
    /// <remarks>
    /// ISO-нумерация контракта: 1 — понедельник, 7 — воскресенье.
    /// <see cref="DayOfWeek"/> начинается с воскресенья, поэтому остаток от деления
    /// на семь переводит 7 в 0. В русском подпись строчная, как в макете
    /// «Лучший день — понедельник»; английская остаётся с заглавной.
    /// </remarks>
    /// <param name="weekday">День недели по ISO, 1..7.</param>
    /// <returns>Название дня для подписи лучшего дня.</returns>
    private static string WeekdayName(int weekday)
    {
        var name = BarberScheduleText.Weekday((DayOfWeek)(weekday % 7));

        if (Loc.Locale == Locale.En || name.Length == 0)
        {
            return name;
        }

        return string.Concat(
            char.ToLowerInvariant(name[0]).ToString(),
            name[1..]);
    }

    /// <summary>
    /// Сбрасывает всё, что описывает прочитанный период.
    /// </summary>
    private void ClearData()
    {
        ClientRows.Clear();
        ServiceRows.Clear();
        WeekdayRows.Clear();
        SalonRows.Clear();

        _isEmpty = true;
        _visits = 0;

        VisitsValue = Dash;
        VisitsDelta = null;
        TurnoverValue = Dash;
        TurnoverDelta = null;
        AverageCheckValue = Dash;
        AverageCheckDelta = null;
        NoShowValue = Dash;
        NoShowDelta = null;
        SummaryText = string.Empty;

        HasClients = false;
        HasServices = false;
        HasSalons = false;
        HasWeekdays = false;
        OtherServicesText = null;

        HasReviews = false;
        RatingText = Dash;
        ReviewsText = Loc.Plural(PluralKey.Reviews, 0);
        NewReviewsText = BarberStatisticsText.Number(0);
        PendingReviewsText = BarberStatisticsText.Number(0);
        BestWeekdayText = string.Empty;

        HasAttention = false;
        AttentionText = string.Empty;
        AttentionOldestText = string.Empty;

        TimeZoneText = string.Empty;
        UpdatedAtText = null;

        // Данных на экране больше нет: пометка о сохранённых данных тоже снимается.
        SetOfflineSavedAt(null);

        NotifyDataState();
    }

    /// <summary>
    /// Гасит экран: сеанс завершён, данные прошлого пользователя не остаются.
    /// </summary>
    /// <returns>Задача очистки сессии.</returns>
    private async Task EndSessionAsync()
    {
        ApplySignedOutState();

        await _session.ClearAsync(CancellationToken.None);
    }

    /// <summary>
    /// Включает карточку входа, убирая данные сеанса.
    /// </summary>
    private void ApplySignedOutState()
    {
        StopAutoRetry();

        _generation++;
        _failureKind = ApiFailureKind.None;

        IsReady = false;
        ClearData();

        IsFirstLoading = false;
        IsRefreshing = false;
        ErrorMessage = null;
        RefreshError = null;
        CustomPeriodError = null;
        IsForbidden = false;
        IsSignInRequired = true;
    }

    /// <summary>
    /// Включает отказ в доступе, убирая данные: роль не появится от повтора.
    /// </summary>
    private void ApplyForbiddenState()
    {
        StopAutoRetry();

        _generation++;
        _failureKind = ApiFailureKind.None;

        IsReady = false;
        ClearData();

        IsFirstLoading = false;
        IsRefreshing = false;
        ErrorMessage = null;
        RefreshError = null;
        CustomPeriodError = null;
        IsSignInRequired = false;
        IsForbidden = true;
    }

    /// <summary>
    /// Начинает новое чтение, отменяя предыдущее.
    /// </summary>
    /// <param name="cancellationToken">Токен экрана или цикла.</param>
    /// <returns>Источник с связанным токеном.</returns>
    private CancellationTokenSource StartRequest(CancellationToken cancellationToken)
    {
        _loadCts?.Cancel();

        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        _loadCts = cts;

        return cts;
    }

    /// <summary>
    /// Отменяет идущее чтение, не освобождая источник: это делает сам запрос.
    /// </summary>
    private void CancelLoad()
    {
        _loadCts?.Cancel();

        _loadCts = null;
    }

    /// <summary>
    /// Запускает цикл повтора, если страница видна и сбой повторяемый.
    /// </summary>
    private void TryStartAutoRetry()
    {
        if (!_isPageVisible || IsFirstLoading || IsSignInRequired || IsForbidden)
        {
            return;
        }

        if (!_failureKind.IsRetryable())
        {
            return;
        }

        _autoRetry.Start(RetryLoadAsync);
    }

    /// <summary>
    /// Одна попытка цикла: перечитывает период, не гася причину до ответа.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены цикла.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё попытка.</returns>
    private Task<ApiFailureKind> RetryLoadAsync(CancellationToken cancellationToken)
    {
        if (!_isPageVisible
            || IsFirstLoading
            || IsSignInRequired
            || IsForbidden
            || !_failureKind.IsRetryable())
        {
            return Task.FromResult(ApiFailureKind.None);
        }

        return LoadAsync(LoadMode.Retry, cancellationToken);
    }

    /// <summary>
    /// Проверяет, что <c>400</c> называет именно период.
    /// </summary>
    /// <param name="exception">Исключение запроса.</param>
    /// <returns><c>true</c>, если код ответа — <c>barber.statistics.period</c>.</returns>
    private static bool IsPeriodRejected(Exception exception) =>
        exception is BarberSearchApiException apiException
        && apiException.ErrorCodes.Contains(PeriodErrorCode, StringComparer.Ordinal);

    /// <summary>
    /// Прочерк означает «значения нет»: в дельте он становится <c>null</c>, а не текстом.
    /// </summary>
    /// <param name="value">Готовая дельта.</param>
    /// <returns>Дельта или <c>null</c>, когда сравнивать не с чем.</returns>
    private static string? NullIfDash(string value) => value == Dash ? null : value;

    /// <summary>
    /// Сегодняшняя календарная дата устройства.
    /// </summary>
    /// <remarks>
    /// Именно местное время, а не UTC: пресет и «сегодня» — дни мастера, и вечером
    /// восточнее Гринвича UTC-дата уже вчерашняя.
    /// </remarks>
    /// <returns>Дата устройства.</returns>
    private DateOnly LocalToday() => DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);

    /// <summary>
    /// Переключает строку «Пробуем снова…» вслед за состоянием цикла.
    /// </summary>
    /// <param name="sender">Цикл.</param>
    /// <param name="e">Признак изменения.</param>
    private void OnAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _autoRetry.IsRunning;

    /// <summary>
    /// Поднимает уведомления о вычисляемых состояниях экрана.
    /// </summary>
    private void NotifyDataState()
    {
        OnPropertyChanged(nameof(HasData));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(ShowFirstRun));
    }

    /// <summary>
    /// Готовность экрана изменилась: переключаются плитки, пустое состояние и first-run.
    /// </summary>
    /// <param name="value">Новое значение.</param>
    partial void OnIsReadyChanged(bool value) => NotifyDataState();

    /// <summary>
    /// Режим чтения: от него зависит, что показывать и куда писать причину сбоя.
    /// </summary>
    private enum LoadMode
    {
        /// <summary>
        /// Первое чтение или смена периода: индикатор вместо чисел.
        /// </summary>
        Initial,

        /// <summary>
        /// Возврат на экран: числа остаются, индикатор держит <c>RefreshView</c>.
        /// </summary>
        Silent,

        /// <summary>
        /// Свайп вниз: ошибка строкой, цикл автоповтора не запускается.
        /// </summary>
        Pull,

        /// <summary>
        /// Попытка цикла: причина остаётся на экране, пока не придёт ответ.
        /// </summary>
        Retry,
    }
}

/// <summary>
/// Строка блока «Клиенты»: подпись и значение.
/// </summary>
/// <param name="Label">Подпись строки: «С визитом», «Новые», «Повторные», «Без аккаунта».</param>
/// <param name="Value">Готовое значение: число или «26 (63 %)».</param>
public sealed record BarberStatisticsClientRow(string Label, string Value);

/// <summary>
/// Строка блока «Услуги»: название услуги и её визиты с оборотом.
/// </summary>
/// <param name="Name">Название услуги из прайса мастера.</param>
/// <param name="Meta">«21 визит · 26 000 ₽».</param>
public sealed record BarberStatisticsServiceRow(string Name, string Meta);

/// <summary>
/// Строка блока «Когда вы работаете»: день недели, среднее и полоса.
/// </summary>
/// <param name="Label">Короткая подпись дня: «пн» … «вс».</param>
/// <param name="AverageText">Среднее число визитов: «1,6» или прочерк.</param>
/// <param name="Progress">Доля от лучшего дня от 0 до 1; полоса декоративна.</param>
public sealed record BarberStatisticsWeekdayRow(string Label, string AverageText, double Progress);

/// <summary>
/// Строка блока «Салоны»: салон и его визиты с оборотом.
/// </summary>
/// <param name="Name">Название салона.</param>
/// <param name="Meta">«47 визитов · 58 400 ₽».</param>
public sealed record BarberStatisticsSalonRow(string Name, string Meta);
