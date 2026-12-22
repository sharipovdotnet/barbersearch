using System.Collections.ObjectModel;
using System.Net;
using System.Runtime.ExceptionServices;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Admin;

/// <summary>
/// Экран «Обращения»: очередь обращений в поддержку с четырьмя фильтрами, курсорной
/// догрузкой и тихим обновлением первой страницы.
/// </summary>
/// <remarks>
/// <para>
/// Повторяет веб-очередь (<c>frontend/src/components/admin/support-screen.tsx</c>,
/// <c>support-list.tsx</c>, <c>hooks/use-admin-support-list.ts</c>): те же значения
/// <c>status</c>, рабочий фильтр «Ждут ответа» по умолчанию, подписи «Сначала старые» /
/// «Сначала новые» и пустые состояния для каждого фильтра. Счётчика «всего» нет — сервер
/// отдаёт курсорную страницу, поэтому экран показывает только строки и «Сначала …».
/// </para>
/// <para>
/// Список читается при каждом появлении страницы: возврат из карточки после ответа,
/// закрытия или переоткрытия — это и есть обновление, отдельного события телефону не
/// нужно. Курсор непрозрачен и возвращается на сервер как есть.
/// </para>
/// <para>
/// Пока страница видна, ошибки чтения повторяются сами: у первой страницы и у догрузки свои
/// циклы, потому что это два разных чтения с разными снимками. Снимок догрузки — её курсор
/// на момент сбоя. Отметка прочтения, ответ, закрытие и переоткрытие живут в карточке:
/// очередь только читает и записей не делает.
/// </para>
/// <para>
/// Веб опрашивает очередь раз в 30 секунд; таймер принадлежит странице, а
/// <see cref="AutoRefreshAsync"/> — тихое чтение, которое он вызывает. Отличие от
/// <see cref="AdminRequestsViewModel"/> — именно это тихое обновление и фильтры с четырьмя
/// значениями.
/// </para>
/// <para>
/// Тихое чтение не пересобирает уже загруженные страницы заново: первая страница
/// обновляется на месте, хвост догруженных страниц сохраняется, а неизменный ответ не
/// поднимает <c>CollectionChanged</c>. Сбой тихого чтения при уже показанных строках
/// становится <see cref="RefreshError"/>, а не ошибкой первой страницы.
/// </para>
/// </remarks>
public sealed partial class AdminSupportRequestsViewModel : ObservableObject
{
    /// <summary>
    /// Размер страницы: совпадает с умолчанием сервера и вебом.
    /// </summary>
    public const int PageSize = 20;

    private static string LoadErrorText => Loc.T("Не удалось загрузить обращения.");

    private static string LoadMoreErrorText => Loc.T("Не удалось загрузить ещё обращения.");

    private readonly IAdminSupportApi _api;
    private readonly TokenSession _session;
    private readonly TimeProvider _timeProvider;
    private readonly IOfflineReader? _offline;
    private readonly AutoRetryLoop _autoRetry;
    private readonly AutoRetryLoop _loadMoreAutoRetry;

    private string? _nextCursor;
    private int _generation;

    /// <summary>
    /// Момент сохранения показанного снимка из кэша; <c>null</c>, когда данные свежие.
    /// </summary>
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Идёт чтение первой страницы: первое, тихое или попытка цикла.
    /// </summary>
    /// <remarks>
    /// Поколения недостаточно: тихое обновление не поднимает <see cref="IsFirstLoading"/>,
    /// поэтому <see cref="AutoRefreshAsync"/> по нему не узнал бы, что первая страница уже
    /// читается. Флаг снимается только хозяином поколения, чтобы запоздавший ответ
    /// прошлого чтения не открыл дорогу второму.
    /// </remarks>
    private bool _isFirstPageLoading;

    /// <summary>
    /// Вид последнего сбоя первой страницы: по нему решает цикл автоповтора.
    /// </summary>
    /// <remarks>
    /// Запоминается для каждого неуспеха, а не только для повторяемого: иначе «транспорт,
    /// потом 403» оставил бы в памяти старый <see cref="ApiFailureKind.Transport"/>, и
    /// «Повторить» снова запустил бы цикл на отказе, который не изменится.
    /// </remarks>
    private ApiFailureKind _firstPageFailureKind;

    /// <summary>
    /// Вид последнего сбоя догрузки: по нему решает второй цикл.
    /// </summary>
    private ApiFailureKind _loadMoreFailureKind;

    /// <summary>
    /// Курсор упавшей догрузки: повтор несёт его, а не текущий курсор списка.
    /// </summary>
    private string? _loadMoreRetryCursor;

    /// <summary>
    /// Страница сейчас видна: циклы автоповтора работают только пока это так.
    /// </summary>
    private bool _isPageVisible;

    /// <summary>
    /// Создаёт экран обращений.
    /// </summary>
    /// <param name="api">Страница обращений и её курсор; остальные методы интерфейса экрану не нужны.</param>
    /// <param name="session">Сессия: <c>401</c> гасит пару и возвращает состояние входа.</param>
    /// <param name="timeProvider">Часы: «Обновлено в 14:32» и ожидание строк считаются от них.</param>
    /// <param name="autoRetry">
    /// Цикл автоповтора первой страницы; <c>null</c> — собственный цикл с обычным расписанием.
    /// </param>
    /// <param name="loadMoreAutoRetry">
    /// Цикл автоповтора догрузки, отдельный от первой страницы; <c>null</c> — собственный
    /// цикл с обычным расписанием.
    /// </param>
    /// <param name="offline">
    /// Офлайн-чтение через локальный кэш; <c>null</c> — читать только сеть, как раньше.
    /// </param>
    public AdminSupportRequestsViewModel(
        IAdminSupportApi api,
        TokenSession session,
        TimeProvider? timeProvider = null,
        AutoRetryLoop? autoRetry = null,
        AutoRetryLoop? loadMoreAutoRetry = null,
        IOfflineReader? offline = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(session);

        _api = api;
        _session = session;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _offline = offline;

        _autoRetry = autoRetry ?? new AutoRetryLoop();
        _autoRetry.StateChanged += OnAutoRetryStateChanged;

        _loadMoreAutoRetry = loadMoreAutoRetry ?? new AutoRetryLoop();
        _loadMoreAutoRetry.StateChanged += OnLoadMoreAutoRetryStateChanged;
    }

    /// <summary>
    /// Строки списка в порядке ответа сервера.
    /// </summary>
    public ObservableCollection<AdminSupportItem> Items { get; } = [];

    /// <summary>
    /// Какой фильтр показан: рабочая очередь по умолчанию.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAwaitingFilter))]
    [NotifyPropertyChangedFor(nameof(IsWaitingFilter))]
    [NotifyPropertyChangedFor(nameof(IsClosedFilter))]
    [NotifyPropertyChangedFor(nameof(IsAllFilter))]
    [NotifyPropertyChangedFor(nameof(SortHint))]
    [NotifyPropertyChangedFor(nameof(EmptyStateTitle))]
    [NotifyPropertyChangedFor(nameof(EmptyStateDescription))]
    private AdminSupportFilter _filter = AdminSupportFilter.Awaiting;

    /// <summary>
    /// Идёт первая загрузка: индикатор вместо списка.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _isFirstLoading = true;

    /// <summary>
    /// Идёт обновление свайпом: индикатор держит <c>RefreshView</c>.
    /// </summary>
    [ObservableProperty]
    private bool _isRefreshing;

    /// <summary>
    /// Первая страница хотя бы раз читалась: до этого пустой список не показывается.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _hasLoaded;

    /// <summary>
    /// Ошибка первой страницы; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private string? _errorMessage;

    /// <summary>
    /// Сбой тихого обновления при уже показанных строках: список остаётся на месте.
    /// </summary>
    /// <remarks>
    /// Это не ошибка первой страницы: <see cref="ErrorMessage"/> остаётся пустым, строки
    /// не стираются, а повтор первой страницы не запускается. Следующее успешное чтение
    /// первой страницы (в том числе по таймеру и свайпом) очищает строку.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRefreshError))]
    private string? _refreshError;

    /// <summary>
    /// Цикл сам повторяет первую страницу: под причиной ошибки видна строка «Пробуем снова…».
    /// </summary>
    [ObservableProperty]
    private bool _isAutoRetrying;

    /// <summary>
    /// Цикл сам повторяет догрузку: в футере видна строка «Пробуем снова…».
    /// </summary>
    [ObservableProperty]
    private bool _isLoadMoreAutoRetrying;

    /// <summary>
    /// Ошибка догрузки: уже загруженные строки остаются.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoadMoreError))]
    private string? _loadMoreError;

    /// <summary>
    /// Идёт догрузка следующей страницы.
    /// </summary>
    [ObservableProperty]
    private bool _isLoadingMore;

    /// <summary>
    /// Сервер ответил <c>403</c>: роль не администратор, данные не показываются.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    [NotifyPropertyChangedFor(nameof(ShowForbidden))]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _isForbidden;

    /// <summary>
    /// Сервер ответил <c>401</c>: пары токенов больше нет, нужен вход.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    [NotifyPropertyChangedFor(nameof(ShowForbidden))]
    [NotifyPropertyChangedFor(nameof(ShowSignInRequired))]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _isSignInRequired;

    /// <summary>
    /// Время снимка: «Обновлено в 14:32»; <c>null</c>, пока снимка нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdatedAt))]
    private string? _updatedAtText;

    /// <summary>
    /// Показана рабочая очередь: обращения, ждущие ответа поддержки.
    /// </summary>
    public bool IsAwaitingFilter => Filter == AdminSupportFilter.Awaiting;

    /// <summary>
    /// Показаны обращения, ждущие клиента.
    /// </summary>
    public bool IsWaitingFilter => Filter == AdminSupportFilter.Waiting;

    /// <summary>
    /// Показаны закрытые обращения.
    /// </summary>
    public bool IsClosedFilter => Filter == AdminSupportFilter.Closed;

    /// <summary>
    /// Показаны все обращения.
    /// </summary>
    public bool IsAllFilter => Filter == AdminSupportFilter.All;

    /// <summary>
    /// Сбой первой страницы виден: причина и «Повторить».
    /// </summary>
    public bool ShowError => ErrorMessage is not null && !IsForbidden && !IsSignInRequired;

    /// <summary>
    /// Сбой тихого обновления виден: список продолжает показывать строки.
    /// </summary>
    public bool HasRefreshError => !string.IsNullOrEmpty(RefreshError);

    /// <summary>
    /// Отказ в доступе виден.
    /// </summary>
    public bool ShowForbidden => IsForbidden && !IsSignInRequired;

    /// <summary>
    /// Просьба войти снова видна.
    /// </summary>
    public bool ShowSignInRequired => IsSignInRequired;

    /// <summary>
    /// Список или пустое состояние видны: загрузка закончилась без отказа.
    /// </summary>
    public bool ShowContent =>
        !IsFirstLoading && ErrorMessage is null && !IsForbidden && !IsSignInRequired;

    /// <summary>
    /// Список виден: обновление свайпом и прокрутка доступны.
    /// </summary>
    public bool ShowList => ShowContent;

    /// <summary>
    /// Пустое состояние видно: загрузка закончилась, строк нет.
    /// </summary>
    public bool ShowEmptyState => ShowContent && HasLoaded && Items.Count == 0;

    /// <summary>
    /// Ошибка догрузки видна в футере.
    /// </summary>
    public bool ShowLoadMoreError => LoadMoreError is not null;

    /// <summary>
    /// Есть следующая страница.
    /// </summary>
    public bool CanLoadMore => _nextCursor is not null;

    /// <summary>
    /// Есть время снимка.
    /// </summary>
    public bool HasUpdatedAt => UpdatedAtText is not null;

    /// <summary>
    /// Пометка о сохранённых данных; <c>null</c>, пока на экране только свежий ответ.
    /// </summary>
    public string? OfflineNotice => _offlineSavedAt is { } savedAt
        ? OfflineText.Notice(savedAt)
        : null;

    /// <summary>
    /// Пометка видна: на экране есть строки из локального кэша.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// Подсказка порядка: рабочая очередь старые сверху, остальные — новые.
    /// </summary>
    public string SortHint => Filter == AdminSupportFilter.Awaiting
        ? Loc.T("Сначала старые")
        : Loc.T("Сначала новые");

    /// <summary>
    /// Заголовок пустого состояния: у каждого фильтра своя причина.
    /// </summary>
    public string EmptyStateTitle => Filter switch
    {
        AdminSupportFilter.Waiting => Loc.T("Нет обращений, ждущих клиента"),
        AdminSupportFilter.Closed => Loc.T("Закрытых обращений нет"),
        AdminSupportFilter.All => Loc.T("Обращений нет"),
        _ => Loc.T("Нет обращений, ждущих ответа"),
    };

    /// <summary>
    /// Объяснение пустого состояния: у каждого фильтра своя причина.
    /// </summary>
    public string EmptyStateDescription => Filter switch
    {
        AdminSupportFilter.Waiting => Loc.T(
            "Здесь появятся обращения, на которые поддержка уже ответила и ждёт клиента."),
        AdminSupportFilter.Closed => Loc.T(
            "Закрытые обращения остаются в истории раздела."),
        AdminSupportFilter.All => Loc.T("Обращения клиентов появятся здесь."),
        _ => Loc.T("Новые обращения появятся здесь, как только клиенты их напишут."),
    };

    /// <summary>
    /// Завершается, когда цикл автоповтора останавливается: тесты ждут его вместо пауз.
    /// </summary>
    internal Task AutoRetryCompletion => _autoRetry.Completion;

    /// <summary>
    /// Цикл автоповтора первой страницы: тестам нужен счётчик попыток.
    /// </summary>
    internal AutoRetryLoop AutoRetry => _autoRetry;

    /// <summary>
    /// Завершается, когда цикл повтора догрузки останавливается: тесты ждут его вместо пауз.
    /// </summary>
    internal Task LoadMoreAutoRetryCompletion => _loadMoreAutoRetry.Completion;

    /// <summary>
    /// Цикл повтора догрузки: тестам нужен счётчик попыток.
    /// </summary>
    internal AutoRetryLoop LoadMoreAutoRetry => _loadMoreAutoRetry;

    /// <summary>
    /// Читает первую страницу: первый раз с индикатором, при возврате на страницу — тихо.
    /// </summary>
    /// <remarks>
    /// Вызывается при каждом появлении страницы. Возврат из карточки после ответа,
    /// закрытия или переоткрытия — это и есть обновление: строка статуса и превью приходят
    /// с сервера без отдельного события «очередь изменилась».
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача чтения.</returns>
    public Task InitializeAsync(CancellationToken cancellationToken = default) =>
        LoadFirstPageAsync(
            HasLoaded ? FirstPageMode.Silent : FirstPageMode.Initial,
            cancellationToken);

    /// <summary>
    /// Тихо перечитывает первую страницу по таймеру страницы.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Индикатор не показывается: строки остаются на экране до ответа, а сбой тихого
    /// обновления их не стирает. Повторяет веб-опрос раз в 30 секунд; сам таймер живёт на
    /// странице, потому что Core не знает о её видимости.
    /// </para>
    /// <para>
    /// Обновление пропускается, когда страница занята другим: первая загрузка или тихое
    /// чтение уже идёт, пользователь тянет список вниз, догружается следующая страница,
    /// виден отказ доступа, требуется вход или на экране ошибка первой страницы, которую
    /// человек должен увидеть и повторить. Пока работает цикл повтора, тик тоже
    /// пропускается: цикл уже читает тот же список, а второе чтение сдвинуло бы поколение и
    /// отбросило его ответ.
    /// </para>
    /// <para>
    /// Успешный ответ обновляет только изменившиеся строки и сохраняет хвост догруженных
    /// страниц; сбой при уже показанных строках оставляет их на экране и выставляет
    /// <see cref="RefreshError"/>.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача тихого чтения.</returns>
    public async Task AutoRefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!HasLoaded
            || IsFirstLoading
            || _isFirstPageLoading
            || IsRefreshing
            || IsLoadingMore
            || IsForbidden
            || IsSignInRequired
            || ErrorMessage is not null
            || _autoRetry.IsRunning
            || _loadMoreAutoRetry.IsRunning)
        {
            return;
        }

        await LoadFirstPageAsync(FirstPageMode.Silent, cancellationToken);
    }

    /// <summary>
    /// Включает автоповтор: страница видна.
    /// </summary>
    public void StartAutoRetry()
    {
        _isPageVisible = true;

        TryStartAutoRetry();
        TryStartLoadMoreAutoRetry();
    }

    /// <summary>
    /// Выключает автоповтор: страница скрыта или открыта карточка.
    /// </summary>
    public void StopAutoRetry()
    {
        _isPageVisible = false;

        StopAutoRetryLoop();
        StopLoadMoreAutoRetryLoop();
    }

    /// <summary>
    /// Сбрасывает экран после завершения сессии.
    /// </summary>
    /// <remarks>
    /// Поколение сдвигается: ответ, который ещё летит, не вернёт обращения прошлого
    /// пользователя. Фильтр остаётся выбранным — это выбор человека, а не данные аккаунта.
    /// </remarks>
    public void ApplySignedOutState()
    {
        StopAutoRetryLoop();
        StopLoadMoreAutoRetryLoop();

        _generation++;
        _nextCursor = null;
        _isFirstPageLoading = false;
        _firstPageFailureKind = ApiFailureKind.None;
        _loadMoreFailureKind = ApiFailureKind.None;
        _loadMoreRetryCursor = null;

        Items.Clear();

        IsFirstLoading = false;
        IsRefreshing = false;
        IsLoadingMore = false;
        HasLoaded = false;
        ErrorMessage = null;
        RefreshError = null;
        LoadMoreError = null;
        UpdatedAtText = null;
        SetOfflineSavedAt(null);
        IsForbidden = false;
        IsSignInRequired = true;

        NotifyViewState();
    }

    /// <summary>
    /// Меняет фильтр и читает его первую страницу.
    /// </summary>
    /// <remarks>
    /// Фильтр — часть выборки, поэтому строки прошлой выборки стираются сразу: держать их
    /// под новым заголовком значило бы показывать чужие обращения. Поколение сдвигается, и
    /// запоздавший ответ прошлого фильтра не попадёт в список.
    /// </remarks>
    /// <param name="filter">Какую очередь показать.</param>
    /// <returns>Задача чтения.</returns>
    [RelayCommand]
    private async Task SelectFilterAsync(AdminSupportFilter filter)
    {
        if (Filter == filter)
        {
            return;
        }

        StopAutoRetryLoop();
        StopLoadMoreAutoRetryLoop();

        Filter = filter;

        _generation++;
        _nextCursor = null;
        _firstPageFailureKind = ApiFailureKind.None;
        _loadMoreFailureKind = ApiFailureKind.None;
        _loadMoreRetryCursor = null;

        Items.Clear();
        ErrorMessage = null;
        RefreshError = null;
        LoadMoreError = null;
        IsForbidden = false;
        IsSignInRequired = false;
        IsRefreshing = false;
        IsLoadingMore = false;
        SetOfflineSavedAt(null);

        NotifyViewState();

        await LoadFirstPageAsync(FirstPageMode.Initial, CancellationToken.None);
    }

    /// <summary>
    /// Обновляет первую страницу свайпом.
    /// </summary>
    /// <remarks>
    /// Строки остаются на экране до ответа; сбой с уже показанными строками их не стирает,
    /// как и у тихого чтения, а показывает <see cref="RefreshError"/>.
    /// </remarks>
    /// <returns>Задача чтения.</returns>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsFirstLoading)
        {
            return;
        }

        IsRefreshing = true;

        try
        {
            await LoadFirstPageAsync(FirstPageMode.Silent, CancellationToken.None);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>
    /// Догружает следующую страницу.
    /// </summary>
    /// <remarks>
    /// Обычная догрузка: показывает индикатор и стирает старую ошибку, потому что её запустил
    /// человек прокруткой. Само чтение живёт в <see cref="LoadMorePageAsync"/>: тем же путём
    /// ходят тихая попытка цикла и кнопка «Повторить».
    /// </remarks>
    /// <returns>Задача чтения.</returns>
    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        var cursor = _nextCursor;

        if (IsFirstLoading
            || IsLoadingMore
            || IsForbidden
            || IsSignInRequired
            || ErrorMessage is not null
            || cursor is null)
        {
            return;
        }

        await LoadMorePageAsync(cursor, LoadMoreMode.Normal, CancellationToken.None);
    }

    /// <summary>
    /// Повторяет первую загрузку после ошибки — сразу, по кнопке.
    /// </summary>
    /// <remarks>
    /// «Повторить» значит «повторить сейчас»: цикл останавливается, страница читается без
    /// паузы, а цикл возвращается к жизни только при новом повторяемом сбое.
    /// </remarks>
    /// <returns>Задача чтения.</returns>
    [RelayCommand]
    private async Task RetryAsync()
    {
        StopAutoRetryLoop();

        ErrorMessage = null;
        NotifyViewState();

        await LoadFirstPageAsync(FirstPageMode.Initial, CancellationToken.None);

        TryStartAutoRetry();
    }

    /// <summary>
    /// Повторяет догрузку после ошибки, не трогая загруженные строки.
    /// </summary>
    /// <remarks>
    /// Курсор берётся из снимка упавшей догрузки: повтор обязан просить ту же страницу,
    /// даже если список успели перечитать.
    /// </remarks>
    /// <returns>Задача чтения.</returns>
    [RelayCommand]
    private async Task RetryLoadMoreAsync()
    {
        StopLoadMoreAutoRetryLoop();

        var cursor = _loadMoreRetryCursor ?? _nextCursor;

        if (!IsAuthenticatedForLoadMore() || IsLoadingMore || ErrorMessage is not null || cursor is null)
        {
            return;
        }

        await LoadMorePageAsync(cursor, LoadMoreMode.Normal, CancellationToken.None);
    }

    /// <summary>
    /// Читает первую страницу и заменяет список.
    /// </summary>
    /// <remarks>
    /// Поколение сдвигается на старте: ответ, пришедший после смены фильтра или завершения
    /// сессии, отбрасывается. Ошибка тихого обновления при уже показанных строках не стирает
    /// их, а становится <see cref="RefreshError"/>; без строк остаётся <see cref="ErrorMessage"/>.
    /// Успешное тихое чтение сохраняет хвост догруженных страниц и меняет только
    /// изменившиеся строки.
    /// </remarks>
    /// <param name="mode">Показать индикатор, обновить молча или повторить в фоне.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadFirstPageAsync(
        FirstPageMode mode,
        CancellationToken cancellationToken)
    {
        _generation++;
        var generation = _generation;
        _isFirstPageLoading = true;
        var filter = Filter;

        if (mode != FirstPageMode.Retry)
        {
            ErrorMessage = null;
            LoadMoreError = null;
            _firstPageFailureKind = ApiFailureKind.None;
        }

        if (mode == FirstPageMode.Initial)
        {
            IsFirstLoading = true;
            RefreshError = null;
        }

        HasLoaded = true;

        NotifyViewState();

        var kind = ApiFailureKind.None;

        try
        {
            var read = await ReadFirstPageAsync(filter, cancellationToken);

            if (generation != _generation)
            {
                return ApiFailureKind.None;
            }

            var snapshot = read.Value;
            var now = _timeProvider.GetUtcNow();

            ApplyFirstPage(mode, snapshot.Items, snapshot.NextCursor, now);

            _nextCursor = snapshot.NextCursor;
            ErrorMessage = null;
            RefreshError = null;
            LoadMoreError = null;
            _firstPageFailureKind = ApiFailureKind.None;
            _loadMoreFailureKind = ApiFailureKind.None;
            _loadMoreRetryCursor = null;
            IsForbidden = false;
            IsSignInRequired = false;
            UpdatedAtText = AdminText.UpdatedAt(
                read.FromCache && read.SavedAt is { } savedAt ? savedAt : now);
            SetOfflineSavedAt(read.FromCache ? read.SavedAt : null);

            if (!read.FromCache)
            {
                await PersistSnapshotAsync(filter, cancellationToken);
            }

            NotifyViewState();
        }
        catch (Exception exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind != ApiFailureKind.None)
            {
                if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Unauthorized })
                {
                    await EndSessionAsync();
                }
                else if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Forbidden })
                {
                    if (generation == _generation)
                    {
                        SetForbidden();
                    }
                }
                else
                {
                    SetPageFailure(
                        generation,
                        AdminSupportErrors.ReadList(exception, kind, LoadErrorText),
                        kind);
                }
            }
        }
        finally
        {
            if (generation == _generation)
            {
                _isFirstPageLoading = false;
                IsFirstLoading = false;
                NotifyViewState();
            }
        }

        return kind;
    }

    /// <summary>
    /// Читает первую страницу через офлайн-ридер и возвращает снимок первой страницы.
    /// </summary>
    /// <remarks>
    /// Без ридера (<c>null</c>) запрос идёт в API напрямую: экран ведёт себя ровно как раньше.
    /// С ридером онлайн-успех обновляет кэш, а офлайн или сетевой сбой отдают сохранённый снимок.
    /// </remarks>
    /// <param name="filter">Фильтр очереди, часть ключа кэша.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Снимок первой страницы и признак, взят ли он из кэша.</returns>
    private async Task<OfflineResult<AdminSupportRequestsSnapshot>> ReadFirstPageAsync(
        AdminSupportFilter filter,
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            var page = await _api.GetRequestsAsync(
                filter,
                cursor: null,
                PageSize,
                cancellationToken);

            return new OfflineResult<AdminSupportRequestsSnapshot>(
                new AdminSupportRequestsSnapshot(page.Items, page.NextCursor),
                FromCache: false,
                SavedAt: null);
        }

        return await _offline.ReadAsync(
            CacheKey(filter),
            async token =>
            {
                var page = await _api.GetRequestsAsync(
                    filter,
                    cursor: null,
                    PageSize,
                    token);

                return new AdminSupportRequestsSnapshot(page.Items, page.NextCursor);
            },
            CacheDurations.UserData,
            cancellationToken);
    }

    /// <summary>
    /// Перезаписывает снимок уже показанного списка: все загруженные строки и текущий курсор.
    /// </summary>
    /// <remarks>
    /// Ридер сам сохраняет только первую страницу очередного чтения. После тихого обновления
    /// на экране остаются и ранее догруженные страницы, поэтому снимок собирается из
    /// <see cref="Items"/>; запись идёт тем же ридером, без прямого доступа к хранилищу.
    /// </remarks>
    /// <param name="filter">Фильтр очереди, часть ключа кэша.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача записи; сбои кэша проглатываются.</returns>
    private async Task PersistSnapshotAsync(
        AdminSupportFilter filter,
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            return;
        }

        var snapshot = new AdminSupportRequestsSnapshot(
            Items.Select(item => item.Summary).ToList(),
            _nextCursor);

        try
        {
            await _offline.ReadAsync(
                CacheKey(filter),
                _ => Task.FromResult(snapshot),
                CacheDurations.UserData,
                cancellationToken);
        }
        catch (Exception)
        {
            // Кэш — вспомогательная копия: сбой записи не превращает успешное чтение в ошибку.
        }
    }

    /// <summary>
    /// Одна попытка цикла: перечитать первую страницу, не гася ошибку.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private Task<ApiFailureKind> RetryFirstPageAsync(CancellationToken cancellationToken)
    {
        if (ErrorMessage is null || !_firstPageFailureKind.IsRetryable())
        {
            return Task.FromResult(ApiFailureKind.None);
        }

        return LoadFirstPageAsync(FirstPageMode.Retry, cancellationToken);
    }

    /// <summary>
    /// Показывает ошибку страницы, но не стирает уже загруженные строки.
    /// </summary>
    /// <param name="generation">Поколение ответов, к которому относится сбой.</param>
    /// <param name="message">Текст для человека.</param>
    /// <param name="kind">Вид сбоя: по нему решает цикл автоповтора.</param>
    private void SetPageFailure(int generation, string message, ApiFailureKind kind)
    {
        if (generation != _generation)
        {
            return;
        }

        IsFirstLoading = false;
        _firstPageFailureKind = kind;

        if (Items.Count == 0)
        {
            ErrorMessage = message;
            RefreshError = null;
            SetOfflineSavedAt(null);
        }
        else
        {
            ErrorMessage = null;
            RefreshError = message;
        }

        NotifyViewState();
        TryStartAutoRetry();
    }

    /// <summary>
    /// Показывает отказ в доступе: роль не администратор, повторять нечего.
    /// </summary>
    private void SetForbidden()
    {
        StopAutoRetryLoop();
        StopLoadMoreAutoRetryLoop();

        Items.Clear();

        _nextCursor = null;
        _firstPageFailureKind = ApiFailureKind.None;
        _loadMoreFailureKind = ApiFailureKind.None;
        _loadMoreRetryCursor = null;
        ErrorMessage = null;
        RefreshError = null;
        LoadMoreError = null;
        UpdatedAtText = null;
        SetOfflineSavedAt(null);
        IsForbidden = true;
        IsSignInRequired = false;

        NotifyViewState();
    }

    /// <summary>
    /// Запускает цикл первой страницы, если страница видна и сбой повторяемый.
    /// </summary>
    private void TryStartAutoRetry()
    {
        if (!_isPageVisible || IsFirstLoading || IsForbidden || IsSignInRequired)
        {
            return;
        }

        if (ErrorMessage is null || !_firstPageFailureKind.IsRetryable())
        {
            return;
        }

        _autoRetry.Start(RetryFirstPageAsync);
    }

    /// <summary>
    /// Останавливает цикл первой страницы, не трогая признак «страница видна».
    /// </summary>
    private void StopAutoRetryLoop() => _autoRetry.Stop();

    /// <summary>
    /// Переключает строку «Пробуем снова…» вслед за состоянием цикла.
    /// </summary>
    /// <param name="sender">Цикл.</param>
    /// <param name="e">Признак изменения.</param>
    private void OnAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _autoRetry.IsRunning;

    /// <summary>
    /// Читает следующую страницу — обычной догрузкой или тихой попыткой цикла.
    /// </summary>
    /// <remarks>
    /// Курсор приходит аргументом: тихая попытка обязана повторить упавший запрос, даже если
    /// список успели обновить. Успех очищает ошибку; неудача оставляет строки, причину и
    /// курсор как были.
    /// </remarks>
    /// <param name="cursor">Курсор запрашиваемой страницы.</param>
    /// <param name="mode">Обычная догрузка или тихая попытка цикла.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему второй цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadMorePageAsync(
        string cursor,
        LoadMoreMode mode,
        CancellationToken cancellationToken)
    {
        IsLoadingMore = true;

        if (mode == LoadMoreMode.Normal)
        {
            LoadMoreError = null;
            _loadMoreFailureKind = ApiFailureKind.None;
        }

        NotifyViewState();

        var generation = _generation;
        var filter = Filter;
        var kind = ApiFailureKind.None;

        try
        {
            var page = await ReadLoadMorePageAsync(filter, cursor, cancellationToken);

            if (generation != _generation || _nextCursor != cursor)
            {
                // Пока читали, список перечитали первой страницей или страницу уже догрузила
                // обычная догрузка: ответ устарел. Курсор, снятый на старте, и есть защита от
                // второго добавления той же страницы.
                return ApiFailureKind.None;
            }

            AppendItems(page.Items);
            _nextCursor = page.NextCursor;
            LoadMoreError = null;
            _loadMoreFailureKind = ApiFailureKind.None;
            _loadMoreRetryCursor = null;

            NotifyViewState();
        }
        catch (Exception exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind != ApiFailureKind.None)
            {
                if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Unauthorized })
                {
                    await EndSessionAsync();
                }
                else if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Forbidden })
                {
                    if (generation == _generation)
                    {
                        SetForbidden();
                    }
                }
                else if (generation == _generation && _nextCursor == cursor)
                {
                    SetLoadMoreFailure(
                        cursor,
                        AdminSupportErrors.ReadList(exception, kind, LoadMoreErrorText),
                        kind);
                }
            }
        }
        finally
        {
            // Флаг снимается всегда: первая страница, перечитанная поверх догрузки, поколение
            // сдвигает, но флаг не трогает — иначе он остался бы поднятым навсегда.
            IsLoadingMore = false;
            NotifyViewState();
        }

        return kind;
    }

    /// <summary>
    /// Читает следующую страницу; офлайн догрузка не подменяется снимком.
    /// </summary>
    /// <remarks>
    /// Снимок для кэша дополняется уже показанными строками, поэтому после успешной догрузки
    /// в кэше лежит весь загруженный список с новым курсором. Если ридер вернул кэш вместо
    /// сети, догрузка остаётся ошибкой: строки на экране не меняются, а «Дальше» работает
    /// только онлайн. Исходный сбой запроса пробрасывается, чтобы текст ошибки был прежним.
    /// </remarks>
    /// <param name="filter">Фильтр очереди, часть ключа кэша.</param>
    /// <param name="cursor">Курсор запрашиваемой страницы.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Свежая страница из сети.</returns>
    private async Task<PagedResponse<AdminSupportRequestSummaryResponse>> ReadLoadMorePageAsync(
        AdminSupportFilter filter,
        string cursor,
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            return await _api.GetRequestsAsync(filter, cursor, PageSize, cancellationToken);
        }

        var loaded = Items.Select(item => item.Summary).ToList();
        Exception? failure = null;
        PagedResponse<AdminSupportRequestSummaryResponse>? page = null;

        var result = await _offline.ReadAsync(
            CacheKey(filter),
            async token =>
            {
                try
                {
                    var fetched = await _api.GetRequestsAsync(
                        filter,
                        cursor,
                        PageSize,
                        token);

                    page = fetched;

                    return new AdminSupportRequestsSnapshot(
                        AppendSummaries(loaded, fetched.Items),
                        fetched.NextCursor);
                }
                catch (Exception exception)
                {
                    failure = exception;
                    throw;
                }
            },
            CacheDurations.UserData,
            cancellationToken);

        if (result.FromCache)
        {
            if (failure is not null)
            {
                ExceptionDispatchInfo.Capture(failure).Throw();
            }

            // Сеть не трогали: снимок уже показан первой страницей, а догрузка — только онлайн.
            throw new HttpRequestException("Сеть недоступна: следующая страница не загружена.");
        }

        return page ?? throw new InvalidOperationException(
            "The offline reader returned a fresh result without a fetched page.");
    }

    /// <summary>
    /// Дополняет снимок страницей так же, как список на экране: без повторного добавления Id.
    /// </summary>
    /// <param name="loaded">Уже загруженные строки.</param>
    /// <param name="page">Строки новой страницы.</param>
    /// <returns>Строки всего загруженного списка в порядке показа.</returns>
    private static List<AdminSupportRequestSummaryResponse> AppendSummaries(
        IReadOnlyList<AdminSupportRequestSummaryResponse> loaded,
        IReadOnlyList<AdminSupportRequestSummaryResponse> page)
    {
        var seen = new HashSet<Guid>(loaded.Select(item => item.Id));
        var result = new List<AdminSupportRequestSummaryResponse>(loaded);

        foreach (var request in page)
        {
            if (seen.Add(request.Id))
            {
                result.Add(request);
            }
        }

        return result;
    }

    /// <summary>
    /// Одна попытка цикла: повторить упавшую догрузку тем же курсором.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private Task<ApiFailureKind> RetryLoadMoreAttemptAsync(CancellationToken cancellationToken)
    {
        if (_loadMoreRetryCursor is not { } cursor
            || LoadMoreError is null
            || !_loadMoreFailureKind.IsRetryable()
            || _nextCursor != cursor
            || IsLoadingMore)
        {
            return Task.FromResult(ApiFailureKind.None);
        }

        return LoadMorePageAsync(cursor, LoadMoreMode.Retry, cancellationToken);
    }

    /// <summary>
    /// Показывает ошибку догрузки и запоминает снимок упавшего запроса.
    /// </summary>
    /// <param name="cursor">Курсор упавшей страницы.</param>
    /// <param name="message">Текст для человека.</param>
    /// <param name="kind">Вид сбоя: по нему решает цикл автоповтора.</param>
    private void SetLoadMoreFailure(string cursor, string message, ApiFailureKind kind)
    {
        IsLoadingMore = false;
        LoadMoreError = message;
        _loadMoreFailureKind = kind;
        _loadMoreRetryCursor = cursor;

        NotifyViewState();
        TryStartLoadMoreAutoRetry();
    }

    /// <summary>
    /// Запускает цикл догрузки, если страница видна, сбой повторяемый и есть снимок курсора.
    /// </summary>
    private void TryStartLoadMoreAutoRetry()
    {
        if (!_isPageVisible || IsForbidden || IsSignInRequired)
        {
            return;
        }

        if (_loadMoreRetryCursor is null
            || LoadMoreError is null
            || !_loadMoreFailureKind.IsRetryable()
            || IsFirstLoading)
        {
            return;
        }

        _loadMoreAutoRetry.Start(RetryLoadMoreAttemptAsync);
    }

    /// <summary>
    /// Останавливает цикл догрузки, не трогая признак «страница видна».
    /// </summary>
    private void StopLoadMoreAutoRetryLoop() => _loadMoreAutoRetry.Stop();

    /// <summary>
    /// Переключает строку «Пробуем снова…» в футере вслед за состоянием цикла догрузки.
    /// </summary>
    /// <param name="sender">Цикл.</param>
    /// <param name="e">Признак изменения.</param>
    private void OnLoadMoreAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsLoadMoreAutoRetrying = _loadMoreAutoRetry.IsRunning;

    /// <summary>
    /// Применяет прочитанную первую страницу: первое чтение заменяет список, тихое
    /// обновление сохраняет уже догруженные страницы и не дёргает коллекцию без изменений.
    /// </summary>
    /// <remarks>
    /// <para>
    /// В тихом режиме и в повторе первой страницы хвост уже загруженных страниц (строки с
    /// индексом от <see cref="PageSize"/>) сохраняется, только если новая первая страница
    /// полная и у неё есть следующий курсор. Иначе список заменяется только новой первой
    /// страницей: короткая последняя страница или отсутствие курсора означают, что старый
    /// хвост больше не принадлежит этому снимку. Строки нового первого листа не
    /// дублируются, а строки старого первого листа, которых в новом нет, не возвращаются.
    /// </para>
    /// <para>
    /// Сама синхронизация сравнивает последовательность <c>Id</c>: при той же
    /// последовательности заменяются только строки с отличающимися отображаемыми
    /// значениями (например, время ожидания или статус), поэтому неизменный опрос не
    /// поднимает <c>CollectionChanged</c> и не сбрасывает прокрутку. При другой
    /// последовательности список очищается и заполняется заново.
    /// </para>
    /// </remarks>
    /// <param name="mode">Показать индикатор, обновить молча или повторить в фоне.</param>
    /// <param name="requests">Строки новой первой страницы.</param>
    /// <param name="nextCursor">Курсор следующей страницы из ответа.</param>
    /// <param name="now">Текущий момент для строк и подписи ожидания.</param>
    private void ApplyFirstPage(
        FirstPageMode mode,
        IReadOnlyList<AdminSupportRequestSummaryResponse> requests,
        string? nextCursor,
        DateTimeOffset now)
    {
        var fresh = new List<AdminSupportItem>(requests.Count);

        foreach (var request in requests)
        {
            // Обращение без салона читается в поясе устройства, как и на вебе.
            fresh.Add(new AdminSupportItem(request, now));
        }

        if (mode == FirstPageMode.Initial)
        {
            Items.Clear();

            foreach (var item in fresh)
            {
                Items.Add(item);
            }

            return;
        }

        IReadOnlyList<AdminSupportItem> target = fresh;

        if (Items.Count > PageSize
            && requests.Count == PageSize
            && nextCursor is not null)
        {
            target = MergeWithLoadedTail(fresh);
        }

        SyncItems(target);
    }

    /// <summary>
    /// Собирает новую первую страницу с сохранённым хвостом уже догруженных страниц.
    /// </summary>
    /// <remarks>
    /// Хвост — это строки текущего списка с индексом от <see cref="PageSize"/>; строки
    /// старого первого листа в него не входят и, если их нет в новой первой странице,
    /// исчезают. Строки, чей <c>Id</c> уже есть в новой первой странице, не дублируются.
    /// </remarks>
    /// <param name="fresh">Новая первая страница.</param>
    /// <returns>Список для синхронизации коллекции.</returns>
    private List<AdminSupportItem> MergeWithLoadedTail(List<AdminSupportItem> fresh)
    {
        var freshIds = new HashSet<Guid>(fresh.Select(item => item.Id));
        var droppedOldFirstPageIds = new HashSet<Guid>();

        for (var index = 0; index < PageSize && index < Items.Count; index++)
        {
            var old = Items[index];

            if (!freshIds.Contains(old.Id))
            {
                droppedOldFirstPageIds.Add(old.Id);
            }
        }

        var merged = new List<AdminSupportItem>(fresh.Count + Items.Count - PageSize);
        merged.AddRange(fresh);

        for (var index = PageSize; index < Items.Count; index++)
        {
            var tail = Items[index];

            if (freshIds.Contains(tail.Id) || droppedOldFirstPageIds.Contains(tail.Id))
            {
                continue;
            }

            merged.Add(tail);
        }

        return merged;
    }

    /// <summary>
    /// Приводит коллекцию к целевому списку с минимальным числом изменений.
    /// </summary>
    /// <param name="target">Новый порядок строк.</param>
    private void SyncItems(IReadOnlyList<AdminSupportItem> target)
    {
        var sameSequence = Items.Count == target.Count;

        if (sameSequence)
        {
            for (var index = 0; index < target.Count; index++)
            {
                if (Items[index].Id != target[index].Id)
                {
                    sameSequence = false;
                    break;
                }
            }
        }

        if (!sameSequence)
        {
            Items.Clear();

            foreach (var item in target)
            {
                Items.Add(item);
            }

            return;
        }

        for (var index = 0; index < target.Count; index++)
        {
            if (!HasSameDisplayedValues(Items[index], target[index]))
            {
                Items[index] = target[index];
            }
        }
    }

    /// <summary>
    /// Сравнивает отображаемые значения двух строк одного обращения.
    /// </summary>
    /// <param name="left">Строка, уже показанная на экране.</param>
    /// <param name="right">Свежая строка из ответа.</param>
    /// <returns><c>true</c>, если строка выглядит одинаково и её не нужно менять.</returns>
    private static bool HasSameDisplayedValues(AdminSupportItem left, AdminSupportItem right) =>
        left.Id == right.Id
        && string.Equals(left.CustomerName, right.CustomerName, StringComparison.Ordinal)
        && string.Equals(left.CustomerEmail, right.CustomerEmail, StringComparison.Ordinal)
        && string.Equals(left.Initials, right.Initials, StringComparison.Ordinal)
        && string.Equals(left.TopicLabel, right.TopicLabel, StringComparison.Ordinal)
        && string.Equals(left.StatusLabel, right.StatusLabel, StringComparison.Ordinal)
        && left.IsAwaitingSupport == right.IsAwaitingSupport
        && left.IsAwaitingCustomer == right.IsAwaitingCustomer
        && left.IsClosed == right.IsClosed
        && left.HasUnread == right.HasUnread
        && string.Equals(left.PreviewText, right.PreviewText, StringComparison.Ordinal)
        && string.Equals(left.TimeText, right.TimeText, StringComparison.Ordinal)
        && string.Equals(left.AccessibilityLabel, right.AccessibilityLabel, StringComparison.Ordinal);

    /// <summary>
    /// Дополняет список следующей страницей.
    /// </summary>
    /// <remarks>
    /// Обращение, которое уже есть в списке, не добавляется второй раз: повтор упавшей
    /// догрузки идёт тем же курсором, и сервер может вернуть ту же строку.
    /// </remarks>
    /// <param name="requests">Строки следующей страницы.</param>
    private void AppendItems(IReadOnlyList<AdminSupportRequestSummaryResponse> requests)
    {
        var now = _timeProvider.GetUtcNow();

        foreach (var request in requests)
        {
            if (Items.Any(item => item.Id == request.Id))
            {
                continue;
            }

            Items.Add(new AdminSupportItem(request, now));
        }
    }

    /// <summary>
    /// Проверяет, можно ли догружать: сессия не кончилась и доступа не отняли.
    /// </summary>
    /// <returns><c>true</c>, если догрузка имеет смысл.</returns>
    private bool IsAuthenticatedForLoadMore() => !IsForbidden && !IsSignInRequired;

    /// <summary>
    /// Гасит сессию: пара мертва, страница показывает состояние входа.
    /// </summary>
    /// <returns>Задача очистки.</returns>
    private async Task EndSessionAsync()
    {
        ApplySignedOutState();

        await _session.ClearAsync(CancellationToken.None);
    }

    /// <summary>
    /// Поднимает уведомления обо всех вычисляемых свойствах экрана.
    /// </summary>
    private void NotifyViewState()
    {
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(ShowForbidden));
        OnPropertyChanged(nameof(ShowSignInRequired));
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowLoadMoreError));
        OnPropertyChanged(nameof(HasRefreshError));
        OnPropertyChanged(nameof(CanLoadMore));
    }

    /// <summary>
    /// Ключ кэша очереди для фильтра: фильтр входит в ключ, курсор — нет.
    /// </summary>
    /// <param name="filter">Фильтр очереди.</param>
    /// <returns>Ключ пользовательского пространства кэша.</returns>
    private static string CacheKey(AdminSupportFilter filter) =>
        CacheKeys.User(string.Concat("admin:support:", FilterKey(filter)));

    /// <summary>
    /// Значение фильтра в ключе: совпадает с параметром <c>status</c> API.
    /// </summary>
    /// <param name="filter">Фильтр очереди.</param>
    /// <returns>Строковое значение фильтра.</returns>
    private static string FilterKey(AdminSupportFilter filter) => filter switch
    {
        AdminSupportFilter.Waiting => "waiting",
        AdminSupportFilter.Closed => "closed",
        AdminSupportFilter.All => "all",
        _ => "awaiting",
    };

    /// <summary>
    /// Запоминает момент сохранения показанных данных из кэша и поднимает уведомления пометки.
    /// </summary>
    /// <param name="savedAt">Момент сохранения; <c>null</c> — данные свежие или не показаны.</param>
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
    /// Режим загрузки первой страницы: показать индикатор, обновить молча или повторить в фоне.
    /// </summary>
    private enum FirstPageMode
    {
        /// <summary>
        /// Первое чтение: экран показывает индикатор вместо содержимого.
        /// </summary>
        Initial,

        /// <summary>
        /// Тихое обновление при возврате на страницу, свайпом и по таймеру.
        /// </summary>
        Silent,

        /// <summary>
        /// Попытка цикла автоповтора: как <see cref="Silent"/>, но ошибка не стирается до ответа.
        /// </summary>
        Retry,
    }

    /// <summary>
    /// Режим догрузки: обычная по прокрутке или тихая попытка цикла.
    /// </summary>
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
}

/// <summary>
/// Снимок загруженной очереди обращений для локального кэша.
/// </summary>
/// <remarks>
/// Ключ кэша не содержит курсор: в снимке лежат все строки, уже показанные на экране, и
/// курсор следующей страницы. Так офлайн восстанавливает и список, и «Дальше».
/// </remarks>
/// <param name="Items">Строки загруженных страниц в порядке ответа сервера.</param>
/// <param name="NextCursor">Курсор следующей страницы либо <c>null</c>, если страниц больше нет.</param>
public sealed record AdminSupportRequestsSnapshot(
    IReadOnlyList<AdminSupportRequestSummaryResponse> Items,
    string? NextCursor);
