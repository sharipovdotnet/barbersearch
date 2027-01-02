using System.Collections.ObjectModel;
using System.Net;
using BarberSearch.Contracts.Notifications;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Barber;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Инбокс уведомлений мастера: keyset-страницы, непрочитанные, «Прочитать все» и чтение строки.
/// </summary>
/// <remarks>
/// <para>
/// Раздел открывается колокольчиком в шапке кабинета и живёт отдельной страницей, но данных
/// у него столько же, сколько у любого раздела: первая страница, «Дальше», счётчик
/// непрочитанных и две записи (отметить одну, отметить все). Поэтому он оформлен как
/// <see cref="IBarberCabinetSection"/>: страница кабинета может показать его и как панель,
/// и как дочерний экран, не меняя контракт.
/// </para>
/// <para>
/// Список курсорный: сервер отдаёт непрозрачный курсор следующей страницы, «Дальше»
/// дописывает строки в конец, а не заменяет их. Повторное чтение первой страницы
/// сбрасывает курсор — иначе после обновления «Дальше» вернуло бы уже показанное.
/// </para>
/// <para>
/// Чтение повторяется само (<see cref="AutoRetryLoop"/>), пока раздел виден: первая
/// страница и следующая — двумя независимыми циклами, потому что упавшая пачка не должна
/// перечитывать уже показанное. Записи не повторяются: после «Прочитать все» исход
/// известен, и тихий повтор только гонялся бы с локальной отметкой, поэтому у кнопки
/// остаётся обычное «Повторить» нажатием.
/// </para>
/// <para>
/// <c>404</c> и пустая страница — не ошибка: удалённый инбокс или отсутствие строк
/// показываются пустым состоянием, а не красной карточкой. Счётчик непрочитанных
/// обновляется тихо: сбой бейджа не должен превращать рабочий экран в ошибку.
/// </para>
/// </remarks>
public sealed partial class BarberNotificationsViewModel : ObservableObject, IBarberCabinetSection
{
    /// <summary>
    /// Размер страницы: совпадает с умолчанием сервера и веба.
    /// </summary>
    public const int PageSize = 20;

    private static string LoadFailedText => Loc.T("Не удалось загрузить уведомления.");
    private static string LoadMoreFailedText => Loc.T("Не удалось загрузить ещё уведомления.");
    private static string MarkAllFailedText => Loc.T("Не удалось прочитать уведомления.");
    private static string MarkAllDoneText => Loc.T("Все уведомления прочитаны.");

    /// <summary>
    /// Ключ снимка инбокса: все загруженные строки и курсор следующей страницы.
    /// </summary>
    private static readonly string NotificationsCacheKey =
        CacheKeys.User("barber-notifications");

    /// <summary>
    /// Ключ счётчика непрочитанных: общий с шапкой кабинета мастера.
    /// </summary>
    private static readonly string UnreadCacheKey =
        CacheKeys.User(CacheKeys.BarberNotificationsUnread);

    private readonly IBarberNotificationsApi _api;
    private readonly TimeProvider _timeProvider;
    private readonly IOfflineReader? _offline;
    private readonly AutoRetryLoop _firstPageAutoRetry;
    private readonly AutoRetryLoop _nextPageAutoRetry;
    private readonly List<BarberNotificationResponse> _loadedNotifications = [];

    private Guid _profileId = Guid.Empty;
    private bool _isActive;
    private bool _isActivating;
    private bool _hasLoaded;
    private bool _hasUnreadCount;
    private string? _nextCursor;
    private CancellationTokenSource? _loadCts;
    private int _generation;
    private int _nextPageGeneration;
    private ApiFailureKind _firstPageFailureKind;
    private ApiFailureKind _nextPageFailureKind;
    private DateTimeOffset? _itemsSavedAt;
    private DateTimeOffset? _unreadSavedAt;
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Создаёт инбокс уведомлений.
    /// </summary>
    /// <param name="api">Чтение инбокса, счётчик и отметки прочтения.</param>
    /// <param name="timeProvider">Часы: «Сегодня» и «Вчера» в поясе салона.</param>
    /// <param name="firstPageAutoRetry">
    /// Цикл повтора первой страницы; <c>null</c> — собственный цикл с обычным расписанием.
    /// </param>
    /// <param name="nextPageAutoRetry">
    /// Цикл повтора следующей страницы; <c>null</c> — собственный цикл.
    /// </param>
    /// <param name="offline">
    /// Чтение с переходом на локальный кэш; <c>null</c> — прежнее прямое чтение API.
    /// </param>
    public BarberNotificationsViewModel(
        IBarberNotificationsApi api,
        TimeProvider timeProvider,
        AutoRetryLoop? firstPageAutoRetry = null,
        AutoRetryLoop? nextPageAutoRetry = null,
        IOfflineReader? offline = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _api = api;
        _timeProvider = timeProvider;
        _offline = offline;

        _firstPageAutoRetry = firstPageAutoRetry ?? new AutoRetryLoop();
        _nextPageAutoRetry = nextPageAutoRetry ?? new AutoRetryLoop();
        _firstPageAutoRetry.StateChanged += OnFirstPageAutoRetryStateChanged;
        _nextPageAutoRetry.StateChanged += OnNextPageAutoRetryStateChanged;

        // Привязка Telegram живёт в том же API мастера: отдельных запросов у карточки нет,
        // а её состояние читается из уже существующих настроек напоминаний.
        Telegram = new TelegramLinkViewModel(api, timeProvider);
    }

    /// <summary>
    /// Карточка привязки Telegram мастера.
    /// </summary>
    public TelegramLinkViewModel Telegram { get; }

    /// <summary>
    /// Строка просит открыть «Записи»: deep link в конкретный визит невозможен.
    /// </summary>
    /// <remarks>
    /// <c>GET api/bookings/{id}</c> в API нет, а список записей уже содержит визит. Поэтому
    /// нажатие открывает раздел целиком; отметка прочитанным — фон и на навигацию не влияет.
    /// </remarks>
    public event EventHandler? OpenRequested;

    /// <inheritdoc />
    public Guid? BarberProfileId => _profileId == Guid.Empty ? null : _profileId;

    /// <summary>
    /// Строки инбокса в порядке сервера: свежие сверху.
    /// </summary>
    public ObservableCollection<BarberNotificationItem> Items { get; } = [];

    /// <summary>
    /// Идёт первое чтение: на экране индикатор, а не пустое состояние.
    /// </summary>
    [ObservableProperty]
    private bool _isFirstLoading;

    /// <summary>
    /// Идёт обновление свайпом: индикатор держит <c>RefreshView</c>.
    /// </summary>
    [ObservableProperty]
    private bool _isRefreshing;

    /// <summary>
    /// Причина неудачи первой страницы; <c>null</c>, когда читать удалось.
    /// </summary>
    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>
    /// Цикл сам повторяет упавшую первую страницу: видна строка «Пробуем снова…».
    /// </summary>
    [ObservableProperty]
    private bool _isAutoRetrying;

    /// <summary>
    /// Идёт чтение следующей страницы: «Дальше» не нажимается второй раз.
    /// </summary>
    [ObservableProperty]
    private bool _isLoadingMore;

    /// <summary>
    /// Причина неудачи следующей страницы: показанные строки остаются на месте.
    /// </summary>
    [ObservableProperty]
    private string? _loadMoreError;

    /// <summary>
    /// Цикл сам повторяет упавшую следующую страницу.
    /// </summary>
    [ObservableProperty]
    private bool _isLoadMoreAutoRetrying;

    /// <summary>
    /// Число непрочитанных для бейджа колокольчика и кнопки «Прочитать все».
    /// </summary>
    [ObservableProperty]
    private int _unreadCount;

    /// <summary>
    /// Идёт «Прочитать все»: кнопка показывает индикатор и не нажимается дважды.
    /// </summary>
    [ObservableProperty]
    private bool _isMarkingAllRead;

    /// <summary>
    /// Причина неудачи «Прочитать все»; <c>null</c>, когда отметка удалась.
    /// </summary>
    [ObservableProperty]
    private string? _markAllError;

    /// <summary>
    /// Объявление после успешной отметки; <c>null</c>, когда баннера нет.
    /// </summary>
    [ObservableProperty]
    private string? _announcement;

    /// <summary>
    /// Строки уже читались: первое чтение закончилось успешно хотя бы раз.
    /// </summary>
    public bool HasLoaded => _hasLoaded;

    /// <summary>
    /// В инбоксе есть строки.
    /// </summary>
    public bool HasItems => Items.Count > 0;

    /// <summary>
    /// Показывать список: первое чтение закончилось и строки есть.
    /// </summary>
    public bool ShowContent => !IsFirstLoading && Items.Count > 0;

    /// <summary>
    /// Показывать пустое состояние: читать удалось, но строк нет.
    /// </summary>
    public bool ShowEmpty => !IsFirstLoading && _hasLoaded && ErrorMessage is null && Items.Count == 0;

    /// <summary>
    /// Показывать карточку ошибки: строк нет и читать не удалось.
    /// </summary>
    public bool ShowError => !IsFirstLoading && ErrorMessage is not null && Items.Count == 0;

    /// <summary>
    /// Текст пустого состояния.
    /// </summary>
    public string EmptyText => ShowEmpty ? Loc.T("Уведомлений пока нет.") : string.Empty;

    /// <summary>
    /// Пометка о показанных сохранённых данных; <c>null</c>, когда показано только свежее.
    /// </summary>
    public string? OfflineNotice =>
        _offlineSavedAt is { } savedAt ? OfflineText.Notice(savedAt) : null;

    /// <summary>
    /// На экране есть сохранённые данные: пометка над содержимым видна.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// У сервера есть следующая страница.
    /// </summary>
    public bool HasMore => _nextCursor is not null;

    /// <summary>
    /// «Дальше» доступна: страница есть и сейчас ничего не читается.
    /// </summary>
    public bool CanLoadMore =>
        _nextCursor is not null
        && !IsLoadingMore
        && !IsFirstLoading
        && _profileId != Guid.Empty;

    /// <summary>
    /// У следующей страницы есть причина неудачи: её показывают над «Дальше».
    /// </summary>
    public bool HasLoadMoreError => LoadMoreError is not null;

    /// <summary>
    /// Есть непрочитанные: бейдж и кнопка «Прочитать все» активны.
    /// </summary>
    public bool HasUnread => UnreadCount > 0;

    /// <summary>
    /// Подпись бейджа: до 99 цифрами, дальше «99+».
    /// </summary>
    public string UnreadBadgeText => BarberProfileText.BadgeCount(UnreadCount);

    /// <summary>
    /// «Прочитать все» доступна, когда есть что отмечать.
    /// </summary>
    public bool CanMarkAllRead => UnreadCount > 0 && !IsMarkingAllRead;

    /// <summary>
    /// Есть баннер о результате.
    /// </summary>
    public bool HasAnnouncement => !string.IsNullOrEmpty(Announcement);

    /// <summary>
    /// Есть ошибка «Прочитать все».
    /// </summary>
    public bool HasMarkAllError => MarkAllError is not null;

    /// <summary>
    /// Цикл повтора первой страницы: тестам нужен счётчик попыток и завершение.
    /// </summary>
    internal AutoRetryLoop FirstPageAutoRetry => _firstPageAutoRetry;

    /// <summary>
    /// Цикл повтора следующей страницы: тестам нужен счётчик попыток и завершение.
    /// </summary>
    internal AutoRetryLoop NextPageAutoRetry => _nextPageAutoRetry;

    /// <summary>
    /// Завершается, когда цикл первой страницы останавливается.
    /// </summary>
    internal Task FirstPageRetryCompletion => _firstPageAutoRetry.Completion;

    /// <summary>
    /// Завершается, когда цикл следующей страницы останавливается.
    /// </summary>
    internal Task NextPageRetryCompletion => _nextPageAutoRetry.Completion;

    /// <inheritdoc />
    public void Initialize(Guid barberProfileId)
    {
        if (_profileId == barberProfileId)
        {
            OnPropertyChanged(nameof(BarberProfileId));

            return;
        }

        _profileId = barberProfileId;

        _firstPageAutoRetry.Stop();
        _nextPageAutoRetry.Stop();

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

        _generation++;
        _nextPageGeneration++;

        Items.Clear();
        _loadedNotifications.Clear();
        _nextCursor = null;
        _hasLoaded = false;
        _hasUnreadCount = false;
        _itemsSavedAt = null;
        _unreadSavedAt = null;

        IsFirstLoading = false;
        IsRefreshing = false;
        ErrorMessage = null;
        IsAutoRetrying = false;
        IsLoadingMore = false;
        LoadMoreError = null;
        IsLoadMoreAutoRetrying = false;
        UnreadCount = 0;
        IsMarkingAllRead = false;
        MarkAllError = null;
        Announcement = null;

        _firstPageFailureKind = ApiFailureKind.None;
        _nextPageFailureKind = ApiFailureKind.None;

        NotifyListState();
        NotifyUnreadState();
        NotifyOfflineState();
        OnPropertyChanged(nameof(BarberProfileId));
    }

    /// <inheritdoc />
    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        if (_profileId == Guid.Empty)
        {
            return;
        }

        _isActive = true;

        if (_isActivating)
        {
            return;
        }

        _isActivating = true;

        var silent = _hasLoaded;

        if (silent)
        {
            IsRefreshing = true;
        }

        try
        {
            await LoadFirstPageAsync(silent, cancellationToken);
        }
        finally
        {
            _isActivating = false;
            IsRefreshing = false;
        }

        TryStartFirstPageAutoRetry();

        // Карточка привязки читается после инбокса и отдельно от него: её сбой не должен
        // задерживать ленту (автоповтор уже запущен), а инбокс — прятать настройку канала.
        await Telegram.LoadAsync(cancellationToken);
    }

    /// <inheritdoc />
    public void Deactivate()
    {
        _isActive = false;

        _firstPageAutoRetry.Stop();
        _nextPageAutoRetry.Stop();

        IsAutoRetrying = false;
        IsLoadMoreAutoRetrying = false;
    }

    /// <summary>
    /// Сообщает, что раздел виден, и запускает автоповтор упавших чтений.
    /// </summary>
    /// <remarks>
    /// Идемпотентен: без повторяемого сбоя или уже работающего цикла ничего не делает.
    /// </remarks>
    public void StartAutoRetry()
    {
        _isActive = true;

        TryStartFirstPageAutoRetry();
        TryStartNextPageAutoRetry();
    }

    /// <summary>
    /// Останавливает автоповтор, не сбрасывая показанные строки.
    /// </summary>
    public void StopAutoRetry() => Deactivate();

    /// <summary>
    /// Перечитывает первую страницу по кнопке — сразу, без паузы цикла.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RetryAsync(CancellationToken cancellationToken)
    {
        if (_profileId == Guid.Empty || IsFirstLoading)
        {
            return;
        }

        _firstPageAutoRetry.Stop();

        await LoadFirstPageAsync(Items.Count > 0, cancellationToken);

        TryStartFirstPageAutoRetry();
    }

    /// <summary>
    /// Обновляет инбокс свайпом.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (IsFirstLoading || IsRefreshing || _profileId == Guid.Empty)
        {
            IsRefreshing = false;

            return;
        }

        IsRefreshing = true;
        _firstPageAutoRetry.Stop();

        try
        {
            await LoadFirstPageAsync(silent: true, cancellationToken);
        }
        finally
        {
            IsRefreshing = false;
        }

        TryStartFirstPageAutoRetry();
    }

    /// <summary>
    /// Дописывает следующую страницу инбокса.
    /// </summary>
    /// <remarks>
    /// На ошибке курсор не сдвигается: повтор вернёт ту же страницу, а уже показанные
    /// строки останутся на месте. Повторное нажатие во время чтения игнорируется.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand(CanExecute = nameof(CanLoadMore))]
    private async Task LoadMoreAsync(CancellationToken cancellationToken)
    {
        if (_nextCursor is not { } cursor)
        {
            return;
        }

        _nextPageAutoRetry.Stop();

        await LoadNextPageAsync(cursor, silent: false, cancellationToken);

        TryStartNextPageAutoRetry();
    }

    /// <summary>
    /// Отмечает все уведомления прочитанными и гасит точки без перечитывания страницы.
    /// </summary>
    /// <remarks>
    /// Это запись: тихого повтора нет. Повторное нажатие во время запроса игнорируется,
    /// а ошибка показывается рядом с кнопкой — человек сам решает, когда повторить.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand(CanExecute = nameof(CanMarkAllRead))]
    private async Task MarkAllReadAsync(CancellationToken cancellationToken)
    {
        if (!CanMarkAllRead)
        {
            return;
        }

        IsMarkingAllRead = true;
        MarkAllError = null;

        try
        {
            await _api.MarkAllReadAsync(cancellationToken);

            foreach (var item in Items)
            {
                item.MarkRead();
            }

            _hasUnreadCount = true;
            UnreadCount = 0;
            _unreadSavedAt = null;
            NotifyOfflineState();
            Announcement = MarkAllDoneText;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран ушёл: ошибку показывать некому, строки остаются непрочитанными.
        }
        catch (Exception exception)
        {
            MarkAllError = DescribeFailure(exception, MarkAllFailedText);
        }
        finally
        {
            IsMarkingAllRead = false;
        }
    }

    /// <summary>
    /// Открывает строку: отмечает её прочитанной и просит страницу перейти в «Записи».
    /// </summary>
    /// <remarks>
    /// Отметка прочитанным — фон: строка открывается, даже если запрос не удался.
    /// <c>404</c> значит, что уведомление уже удалено; локальная точка гасится, ошибки нет.
    /// </remarks>
    /// <param name="item">Строка инбокса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task OpenAsync(
        BarberNotificationItem? item,
        CancellationToken cancellationToken)
    {
        if (item is null)
        {
            return;
        }

        if (item.IsUnread)
        {
            try
            {
                await _api.MarkReadAsync(item.Id, cancellationToken);

                item.MarkRead();
                RefreshUnreadAfterRead();
            }
            catch (BarberSearchApiException exception)
                when (exception.StatusCode == HttpStatusCode.NotFound)
            {
                item.MarkRead();
                RefreshUnreadAfterRead();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Отмена — не сбой: строка всё равно откроется ниже.
            }
            catch (Exception)
            {
                // Сбой отметки не мешает открыть раздел; строка останется непрочитанной.
            }
        }

        OpenRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Убирает баннер о результате.
    /// </summary>
    [RelayCommand]
    private void DismissAnnouncement() => Announcement = null;

    /// <summary>
    /// Читает первую страницу; тихий режим не показывает индикатор первого чтения.
    /// </summary>
    /// <param name="silent">Обновление уже показанных строк.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему решает цикл повтора.</returns>
    private async Task<ApiFailureKind> LoadFirstPageAsync(
        bool silent,
        CancellationToken cancellationToken)
    {
        var generation = ++_generation;
        var cts = StartRequest(cancellationToken);

        // Тихая попытка могла отменить ещё не закончившееся первое чтение: индикатор
        // первого чтения принадлежит отменённому запросу, и оставить его включённым значит
        // навсегда показать пустой экран со спиннером.
        if (silent)
        {
            IsFirstLoading = false;
        }

        // Обновление первой страницы делает недействительным ответ «Дальше»: он дописал бы
        // строки к списку, которого больше нет.
        _nextPageGeneration++;
        _nextPageAutoRetry.Stop();
        IsLoadingMore = false;
        LoadMoreError = null;

        if (!silent)
        {
            IsFirstLoading = true;
            ErrorMessage = null;
        }

        var kind = ApiFailureKind.None;
        var loaded = false;

        try
        {
            BarberNotificationsSnapshot snapshot;
            DateTimeOffset? cachedSavedAt = null;

            if (_offline is null)
            {
                var page = await _api.GetAsync(
                    cursor: null,
                    PageSize,
                    cancellationToken: cts.Token);

                snapshot = new BarberNotificationsSnapshot(page.Items, page.NextCursor);
            }
            else
            {
                var read = await _offline.ReadAsync(
                    NotificationsCacheKey,
                    async token =>
                    {
                        var page = await _api.GetAsync(
                            cursor: null,
                            PageSize,
                            cancellationToken: token);

                        return new BarberNotificationsSnapshot(page.Items, page.NextCursor);
                    },
                    CacheDurations.UserData,
                    cts.Token);

                snapshot = read.Value;
                cachedSavedAt = read.FromCache ? read.SavedAt : null;
            }

            if (generation != _generation)
            {
                return ApiFailureKind.None;
            }

            _itemsSavedAt = cachedSavedAt;
            NotifyOfflineState();

            Items.Clear();
            _loadedNotifications.Clear();

            var now = _timeProvider.GetUtcNow();

            foreach (var notification in snapshot.Items)
            {
                Items.Add(new BarberNotificationItem(notification, now));
                _loadedNotifications.Add(notification);
            }

            _nextCursor = snapshot.NextCursor;
            _hasLoaded = true;
            loaded = true;
            ErrorMessage = null;
            _firstPageFailureKind = ApiFailureKind.None;
        }
        catch (Exception exception)
        {
            if (generation != _generation)
            {
                return ApiFailureKind.None;
            }

            if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.NotFound })
            {
                // Удалённый или ещё не созданный инбокс — пустое состояние, а не ошибка.
                Items.Clear();
                _loadedNotifications.Clear();
                _itemsSavedAt = null;
                NotifyOfflineState();
                _nextCursor = null;
                _hasLoaded = true;
                ErrorMessage = null;
                _firstPageFailureKind = ApiFailureKind.None;
            }
            else
            {
                kind = ApiFailureClassifier.Classify(exception, cts.Token);

                if (kind != ApiFailureKind.None)
                {
                    _firstPageFailureKind = kind;

                    // Тихий повтор не стирает уже показанные строки: причина у пустого
                    // списка, у списка со строками ошибка выглядела бы поломкой данных.
                    if (Items.Count == 0)
                    {
                        ErrorMessage = BarberProfileText.ReadError(
                            exception,
                            kind,
                            LoadFailedText);
                    }
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                IsFirstLoading = false;
            }

            cts.Dispose();
            NotifyListState();
        }

        if (loaded)
        {
            // Счётчик читается после того, как список уже показан: сбой бейджа не должен
            // задерживать строки, а сам счётчик обновляется тихо.
            await RefreshUnreadAsync(cancellationToken);
        }

        if (kind.IsRetryable())
        {
            TryStartFirstPageAutoRetry();
        }

        return kind;
    }

    /// <summary>
    /// Дописывает следующую страницу.
    /// </summary>
    /// <param name="cursor">Курсор страницы, которую запрашиваем.</param>
    /// <param name="silent">Попытка цикла: не показывать индикатор и не стирать причину.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему решает цикл повтора.</returns>
    private async Task<ApiFailureKind> LoadNextPageAsync(
        string cursor,
        bool silent,
        CancellationToken cancellationToken)
    {
        var generation = ++_nextPageGeneration;

        if (!silent)
        {
            IsLoadingMore = true;
            LoadMoreError = null;
        }

        var kind = ApiFailureKind.None;

        try
        {
            List<BarberNotificationResponse> loadedItems = [];
            string? nextCursor = null;

            // Снимок дополняется новой страницей поверх строк на момент старта: запоздавший
            // ответ не должен склеить строки уже перечитанного списка с устаревшей страницей.
            var snapshotItems = _loadedNotifications.ToList();

            if (_offline is null)
            {
                var page = await _api.GetAsync(
                    cursor,
                    PageSize,
                    cancellationToken);

                loadedItems.AddRange(page.Items);
                nextCursor = page.NextCursor;
            }
            else
            {
                var read = await _offline.ReadAsync(
                    NotificationsCacheKey,
                    async token =>
                    {
                        var page = await _api.GetAsync(
                            cursor,
                            PageSize,
                            token);

                        loadedItems.AddRange(page.Items);
                        nextCursor = page.NextCursor;

                        return MergeSnapshot(snapshotItems, page.Items, page.NextCursor);
                    },
                    CacheDurations.UserData,
                    cancellationToken);

                if (read.FromCache)
                {
                    // «Дальше» офлайн не восстанавливается из снимка: человек получает
                    // обычную ошибку догрузки, а строки и курсор остаются на месте.
                    throw new HttpRequestException(
                        "Сети нет, а следующая страница уведомлений не загружена.");
                }
            }

            if (generation != _nextPageGeneration)
            {
                return ApiFailureKind.None;
            }

            var now = _timeProvider.GetUtcNow();
            var known = Items.Select(item => item.Id).ToHashSet();

            foreach (var notification in loadedItems)
            {
                // Повтор страницы не должен дописать уже показанную строку второй раз.
                if (known.Add(notification.Id))
                {
                    Items.Add(new BarberNotificationItem(notification, now));
                    _loadedNotifications.Add(notification);
                }
            }

            _nextCursor = nextCursor;
            LoadMoreError = null;
            _nextPageFailureKind = ApiFailureKind.None;
        }
        catch (Exception exception)
        {
            if (generation != _nextPageGeneration)
            {
                return ApiFailureKind.None;
            }

            kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind != ApiFailureKind.None)
            {
                _nextPageFailureKind = kind;
                LoadMoreError = BarberProfileText.ReadError(
                    exception,
                    kind,
                    LoadMoreFailedText);
            }
        }
        finally
        {
            if (generation == _nextPageGeneration)
            {
                IsLoadingMore = false;
            }

            NotifyListState();
        }

        if (kind.IsRetryable())
        {
            TryStartNextPageAutoRetry();
        }

        return kind;
    }

    /// <summary>
    /// Тихо обновляет счётчик непрочитанных.
    /// </summary>
    /// <remarks>
    /// Ошибка счётчика не показывается и не повторяется: бейдж — украшение шапки.
    /// Если счётчик ещё ни разу не приходил, нижней оценкой служат непрочитанные строки
    /// уже загруженной страницы.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RefreshUnreadAsync(CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            try
            {
                var count = await _api.GetUnreadCountAsync(cancellationToken);

                _hasUnreadCount = true;
                UnreadCount = Math.Max(count, UnreadItemsCount());
            }
            catch (Exception)
            {
                if (!_hasUnreadCount)
                {
                    UnreadCount = UnreadItemsCount();
                }
            }

            return;
        }

        try
        {
            var read = await _offline.ReadAsync(
                UnreadCacheKey,
                token => _api.GetUnreadCountAsync(token),
                CacheDurations.UserData,
                cancellationToken);

            _hasUnreadCount = true;
            UnreadCount = Math.Max(read.Value, UnreadItemsCount());
            _unreadSavedAt = read.FromCache ? read.SavedAt : null;
            NotifyOfflineState();
        }
        catch (Exception)
        {
            if (!_hasUnreadCount)
            {
                UnreadCount = UnreadItemsCount();
            }
        }
    }

    /// <summary>
    /// Уменьшает счётчик после отметки одной строки, не опускаясь ниже показанных строк.
    /// </summary>
    private void RefreshUnreadAfterRead()
    {
        _hasUnreadCount = true;
        UnreadCount = Math.Max(UnreadCount - 1, UnreadItemsCount());
    }

    /// <summary>
    /// Сколько непрочитанных в уже загруженных строках.
    /// </summary>
    /// <returns>Число непрочитанных строк.</returns>
    private int UnreadItemsCount() => Items.Count(item => item.IsUnread);

    /// <summary>
    /// Собирает снимок уже показанного инбокса вместе с новой страницей.
    /// </summary>
    /// <remarks>
    /// Ключ кэша один и не содержит курсор: снимок хранит все загруженные строки и курсор
    /// следующей страницы. Повтор строки отбрасывается, иначе повтор страницы раздул бы снимок.
    /// </remarks>
    /// <param name="loadedItems">Строки инбокса на момент старта догрузки.</param>
    /// <param name="pageItems">Строки только что загруженной страницы.</param>
    /// <param name="nextCursor">Курсор следующей страницы из ответа.</param>
    /// <returns>Снимок для записи в кэш.</returns>
    private static BarberNotificationsSnapshot MergeSnapshot(
        List<BarberNotificationResponse> loadedItems,
        IReadOnlyList<BarberNotificationResponse> pageItems,
        string? nextCursor)
    {
        var known = loadedItems.Select(notification => notification.Id).ToHashSet();
        var items = new List<BarberNotificationResponse>(loadedItems.Count + pageItems.Count);

        items.AddRange(loadedItems);

        foreach (var notification in pageItems)
        {
            if (known.Add(notification.Id))
            {
                items.Add(notification);
            }
        }

        return new BarberNotificationsSnapshot(items, nextCursor);
    }

    /// <summary>
    /// Пересчитывает пометку по самому старому из показанных сохранённых чтений.
    /// </summary>
    /// <remarks>
    /// Строки и счётчик непрочитанных приходят двумя независимыми чтениями, поэтому пометка
    /// показывает самый старый момент: более свежая дата скрыла бы, что список старше. Свежий
    /// ответ снимает вклад только своего чтения.
    /// </remarks>
    private void NotifyOfflineState()
    {
        DateTimeOffset? earliest;

        if (_itemsSavedAt is { } itemsSavedAt)
        {
            earliest = _unreadSavedAt is { } unreadSavedAt && unreadSavedAt < itemsSavedAt
                ? unreadSavedAt
                : itemsSavedAt;
        }
        else
        {
            earliest = _unreadSavedAt;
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
    /// Запускает цикл первой страницы, если раздел виден и сбой повторяемый.
    /// </summary>
    private void TryStartFirstPageAutoRetry()
    {
        if (!_isActive
            || _profileId == Guid.Empty
            || !_firstPageFailureKind.IsRetryable())
        {
            return;
        }

        _firstPageAutoRetry.Start(RetryFirstPageAsync);
    }

    /// <summary>
    /// Запускает цикл следующей страницы, если раздел виден и сбой повторяемый.
    /// </summary>
    private void TryStartNextPageAutoRetry()
    {
        if (!_isActive
            || _profileId == Guid.Empty
            || !_nextPageFailureKind.IsRetryable()
            || _nextCursor is null)
        {
            return;
        }

        _nextPageAutoRetry.Start(RetryNextPageAsync);
    }

    /// <summary>
    /// Одна попытка цикла: перечитывает первую страницу, не сбрасывая показанное и причину.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены цикла.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё попытка.</returns>
    private Task<ApiFailureKind> RetryFirstPageAsync(CancellationToken cancellationToken) =>
        LoadFirstPageAsync(silent: true, cancellationToken);

    /// <summary>
    /// Одна попытка цикла: повторяет ровно ту страницу, которая упала.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены цикла.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё попытка.</returns>
    private Task<ApiFailureKind> RetryNextPageAsync(CancellationToken cancellationToken) =>
        _nextCursor is { } cursor
            ? LoadNextPageAsync(cursor, silent: true, cancellationToken)
            : Task.FromResult(ApiFailureKind.None);

    /// <summary>
    /// Начинает новое чтение, отменяя предыдущее.
    /// </summary>
    /// <param name="cancellationToken">Токен экрана.</param>
    /// <returns>Источник с связанным токеном.</returns>
    private CancellationTokenSource StartRequest(CancellationToken cancellationToken)
    {
        _loadCts?.Cancel();

        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        _loadCts = cts;

        return cts;
    }

    /// <summary>
    /// Переводит сбой записи в текст для человека.
    /// </summary>
    /// <param name="exception">Исключение запроса.</param>
    /// <param name="fallback">Подпись действия.</param>
    /// <returns>Текст для человека.</returns>
    private static string DescribeFailure(Exception exception, string fallback) =>
        exception is BarberSearchApiException apiException
            ? apiException.StatusCode switch
            {
                HttpStatusCode.Unauthorized => BarberProfileText.SessionExpired,
                HttpStatusCode.TooManyRequests => BarberProfileText.TooManyRequests,
                _ => fallback,
            }
            : exception is HttpRequestException or OperationCanceledException
                ? BarberProfileText.Network
                : fallback;

    /// <summary>
    /// Переключает строку «Пробуем снова…» первой страницы вслед за циклом.
    /// </summary>
    private void OnFirstPageAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _firstPageAutoRetry.IsRunning;

    /// <summary>
    /// Переключает строку «Пробуем снова…» следующей страницы вслед за циклом.
    /// </summary>
    private void OnNextPageAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsLoadMoreAutoRetrying = _nextPageAutoRetry.IsRunning;

    /// <summary>
    /// Поднимает уведомления обо всём, что зависит от строк и их состояния.
    /// </summary>
    private void NotifyListState()
    {
        OnPropertyChanged(nameof(HasLoaded));
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(HasMore));
        OnPropertyChanged(nameof(CanLoadMore));
        OnPropertyChanged(nameof(HasLoadMoreError));

        LoadMoreCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Поднимает уведомления о счётчике, бейдже и доступности «Прочитать все».
    /// </summary>
    private void NotifyUnreadState()
    {
        OnPropertyChanged(nameof(HasUnread));
        OnPropertyChanged(nameof(UnreadBadgeText));
        OnPropertyChanged(nameof(CanMarkAllRead));

        MarkAllReadCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Первое чтение закончилось: переключаются «список», «пусто» и «ошибка».
    /// </summary>
    partial void OnIsFirstLoadingChanged(bool value) => NotifyListState();

    /// <summary>
    /// Чтение следующей страницы закончилось: «Дальше» снова доступна.
    /// </summary>
    partial void OnIsLoadingMoreChanged(bool value) => NotifyListState();

    /// <summary>
    /// Причина первой страницы изменилась: переключаются «список» и «ошибка».
    /// </summary>
    partial void OnErrorMessageChanged(string? value) => NotifyListState();

    /// <summary>
    /// Причина следующей страницы изменилась: переключается строка над «Дальше».
    /// </summary>
    partial void OnLoadMoreErrorChanged(string? value) => NotifyListState();

    /// <summary>
    /// Счётчик изменился: пересчитываются бейдж и доступность «Прочитать все».
    /// </summary>
    partial void OnUnreadCountChanged(int value) => NotifyUnreadState();

    /// <summary>
    /// Отметка «все прочитаны» началась или закончилась.
    /// </summary>
    partial void OnIsMarkingAllReadChanged(bool value) => NotifyUnreadState();

    /// <summary>
    /// Ошибка «Прочитать все» появилась или исчезла.
    /// </summary>
    partial void OnMarkAllErrorChanged(string? value) =>
        OnPropertyChanged(nameof(HasMarkAllError));

    /// <summary>
    /// Баннер появился или исчез.
    /// </summary>
    partial void OnAnnouncementChanged(string? value) =>
        OnPropertyChanged(nameof(HasAnnouncement));
}

/// <summary>
/// Снимок загруженных страниц инбокса для локального кэша.
/// </summary>
/// <remarks>
/// Инбокс курсорный, а ключ кэша не содержит курсор: снимок хранит и все уже загруженные
/// строки, и курсор следующей страницы. Так офлайн восстанавливается ровно показанный список,
/// а после возврата сети «Дальше» продолжает с того же места. Снимок перезаписывается после
/// успешной первой страницы и после каждой успешной догрузки.
/// </remarks>
/// <param name="Items">Загруженные уведомления в порядке сервера.</param>
/// <param name="NextCursor">Курсор следующей страницы либо <c>null</c>.</param>
public sealed record BarberNotificationsSnapshot(
    IReadOnlyList<BarberNotificationResponse> Items,
    string? NextCursor);
