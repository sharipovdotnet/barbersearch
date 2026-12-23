using System.Collections.ObjectModel;
using System.Net;
using System.Text.Json;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Экран «Избранное»: список мастеров, которых человек сохранил.
/// </summary>
/// <remarks>
/// <para>
/// Первое появление читает список: <c>GET api/users/me/favorites</c> отдаёт его целиком,
/// без пагинации, свежими сверху. Возврат с карточки мастера обновляет его молча — убрать
/// мастера можно только там, и строка не должна оставаться после возврата. Обновить можно
/// и свайпом; фонового опроса нет, потому что закладки сами не меняются.
/// </para>
/// <para>
/// Ошибка чтения, пока страница видна, повторяется сама по общему правилу продукта: под
/// причиной видна строка «Пробуем снова…», а «Повторить» значит «повторить сейчас».
/// Записей на этом экране нет — добавление и удаление живут на карточке мастера, поэтому
/// повторять здесь нечего.
/// </para>
/// <para>
/// Без сессии экран не ходит в сеть и показывает карточку входа: список принадлежит
/// аккаунту, и анонимный <c>GET</c> всё равно ответил бы <c>401</c>. Возврат на вкладку
/// «Профиль» — нажатие, а не автоматический переход: страница остаётся на месте, как
/// кабинет мастера при истёкшей сессии.
/// </para>
/// <para>
/// Офлайн экран показывает последний сохранённый список — тот же ключ, что читает карточка
/// мастера, — и помечает его датой сохранения. Без сохранённой копии остаётся обычная ошибка
/// связи с прежним повтором.
/// </para>
/// <para>
/// Неподтверждённое снятие из очереди outbox не убирает строку: она остаётся с пометкой
/// «Ожидает отправки»/«Отправляется…», а при окончательном отказе — с причиной и ручными
/// «Повторить»/«Удалить». Добавление в список не попадает до подтверждения сервером:
/// серверных данных для новой строки ещё нет.
/// </para>
/// </remarks>
public sealed partial class FavoritesViewModel : ObservableObject
{
    private static string LoadErrorText => Loc.T("Не удалось загрузить избранное.");

    private readonly IFavoritesApi _favoritesApi;
    private readonly TokenSession _session;
    private readonly IOfflineReader? _offline;
    private readonly IOutbox? _outbox;
    private readonly IOutboxSync? _outboxSync;

    private readonly AutoRetryLoop _autoRetry;

    private int _generation;

    /// <summary>
    /// Идёт тихое перечитывание после подтверждения операции или delta-события избранного;
    /// второе одновременно не запускается, чтобы события не устраивали гонку чтений.
    /// Пришедшее во время чтения событие лишь просит повторить чтение после ответа.
    /// </summary>
    private int _silentReloadActive;

    /// <summary>
    /// Во время идущего тихого чтения пришло ещё одно событие: после ответа нужно перечитать
    /// список ещё раз, иначе строка, снятая вторым событием, осталась бы на экране.
    /// </summary>
    private int _silentReloadRequested;

    /// <summary>
    /// Сколько чтений списка выполняется сейчас. По счётчику delta-событие не запускает
    /// второе чтение поверх первой загрузки, свайпа, автоповтора или чужого перечитывания.
    /// </summary>
    private int _loadsInProgress;

    /// <summary>
    /// Момент сохранения данных из кэша, которые сейчас показаны; <c>null</c> — данные свежие
    /// или списка на экране нет.
    /// </summary>
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Вид последнего сбоя чтения: по нему решает цикл автоповтора.
    /// </summary>
    private ApiFailureKind _failureKind;

    /// <summary>
    /// Страница сейчас видна: цикл автоповтора работает только пока это так.
    /// </summary>
    private bool _isPageVisible;

    /// <summary>
    /// Создаёт экран избранного.
    /// </summary>
    /// <param name="favoritesApi">Список избранных мастеров.</param>
    /// <param name="session">Сессия — источник правды о входе.</param>
    /// <param name="autoRetry">
    /// Цикл автоповтора чтения; <c>null</c> — собственный цикл с обычным расписанием.
    /// Параметр необязательный, чтобы существующие позиционные вызовы (DI и тесты) не менялись.
    /// </param>
    /// <param name="offline">
    /// Ридер офлайн-чтения; <c>null</c> — чтение идёт прямо в API, как до появления кэша.
    /// Параметр необязательный: существующие вызовы остаются прежними.
    /// </param>
    /// <param name="outbox">
    /// Очередь исходящих операций; <c>null</c> — экран работает по-прежнему и не знает про
    /// неподтверждённые снятия избранного.
    /// </param>
    /// <param name="outboxSync">
    /// Движок отправки очереди; <c>null</c> — экран не просит прогон при появлении и
    /// обновлении списка. Параметры добавлены последними, чтобы существующие вызовы не менялись.
    /// </param>
    /// <exception cref="ArgumentNullException">Зависимость не передана.</exception>
    public FavoritesViewModel(
        IFavoritesApi favoritesApi,
        TokenSession session,
        AutoRetryLoop? autoRetry = null,
        IOfflineReader? offline = null,
        IOutbox? outbox = null,
        IOutboxSync? outboxSync = null)
    {
        ArgumentNullException.ThrowIfNull(favoritesApi);
        ArgumentNullException.ThrowIfNull(session);

        _favoritesApi = favoritesApi;
        _session = session;
        _offline = offline;
        _outbox = outbox;
        _outboxSync = outboxSync;

        _autoRetry = autoRetry ?? new AutoRetryLoop();
        _autoRetry.StateChanged += OnAutoRetryStateChanged;
    }

    /// <summary>
    /// Строки списка в порядке сервера.
    /// </summary>
    public ObservableCollection<FavoriteBarberItem> Items { get; } = [];

    /// <summary>
    /// Заголовок пустого состояния.
    /// </summary>
    public string EmptyStateTitle { get; } = Loc.T("Пока нет избранных мастеров.");

    /// <summary>
    /// Объяснение пустого состояния.
    /// </summary>
    public string EmptyStateDescription { get; } =
        Loc.T("Добавляйте мастеров в избранное с их карточки.");

    /// <summary>
    /// Пользователь вошёл.
    /// </summary>
    [ObservableProperty]
    private bool _isAuthenticated;

    /// <summary>
    /// Идёт первая загрузка списка.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _isFirstLoading;

    /// <summary>
    /// Идёт обновление свайпом: индикатор держит <see cref="RefreshView"/>.
    /// </summary>
    [ObservableProperty]
    private bool _isRefreshing;

    /// <summary>
    /// Цикл сам повторяет чтение: под причиной видна строка «Пробуем снова…».
    /// </summary>
    [ObservableProperty]
    private bool _isAutoRetrying;

    /// <summary>
    /// Ошибка чтения; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private string? _errorMessage;

    /// <summary>
    /// Проверка сессии и первое чтение уже были.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowSignedOut))]
    private bool _hasLoaded;

    /// <summary>
    /// Показывать индикатор первой загрузки.
    /// </summary>
    public bool ShowLoading => IsAuthenticated && IsFirstLoading;

    /// <summary>
    /// Показывать ошибку чтения с «Повторить».
    /// </summary>
    public bool ShowError => IsAuthenticated && !IsFirstLoading && ErrorMessage is not null;

    /// <summary>
    /// Показывать список.
    /// </summary>
    public bool ShowList => IsAuthenticated && !ShowError && !IsFirstLoading;

    /// <summary>
    /// Показывать пустое состояние: только когда загрузка закончилась и строк нет.
    /// </summary>
    public bool ShowEmptyState => IsAuthenticated && HasLoaded && !IsFirstLoading && Items.Count == 0;

    /// <summary>
    /// Показывать карточку входа: сессии нет, а проверка уже прошла.
    /// </summary>
    public bool ShowSignedOut => !IsAuthenticated && HasLoaded;

    /// <summary>
    /// Завершается, когда цикл автоповтора останавливается: тесты ждут его вместо пауз.
    /// </summary>
    internal Task AutoRetryCompletion => _autoRetry.Completion;

    /// <summary>
    /// Цикл автоповтора: тестам нужен счётчик попыток, приложению — нет.
    /// </summary>
    internal AutoRetryLoop AutoRetry => _autoRetry;

    /// <summary>
    /// Пометка «показаны сохранённые данные» с датой сохранения; <c>null</c>, когда показаны
    /// свежие данные или списка нет.
    /// </summary>
    public string? OfflineNotice => _offlineSavedAt is { } at ? OfflineText.Notice(at) : null;

    /// <summary>
    /// Показывать ли пометку о сохранённых данных.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// Проверяет сессию и читает список один раз за визит страницы.
    /// </summary>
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

        if (!_session.IsAuthenticated)
        {
            ApplySignedOutState();

            return;
        }

        IsAuthenticated = true;

        if (HasLoaded)
        {
            return;
        }

        HasLoaded = true;

        await LoadAsync(FirstPageMode.Initial, cancellationToken);
    }

    /// <summary>
    /// Зовётся страницей при каждом появлении: первый раз читает, возврат обновляет молча.
    /// </summary>
    /// <remarks>
    /// Карточка мастера открывается из строки списка и умеет убирать мастера из избранного,
    /// поэтому возврат с неё — это и есть момент, когда список мог измениться. Тихое чтение
    /// не показывает индикатор первой загрузки и не стирает строки до ответа; при пустом
    /// списке <see cref="ShowEmptyState"/> обновится сам.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task AppearAsync(CancellationToken cancellationToken = default)
    {
        if (!HasLoaded)
        {
            await InitializeAsync(cancellationToken);
            RequestOutboxSync();

            return;
        }

        if (!IsAuthenticated)
        {
            return;
        }

        RequestOutboxSync();

        await LoadAsync(FirstPageMode.Silent, cancellationToken);
    }

    /// <summary>
    /// Пересчитывает неподтверждённое состояние по событию очереди и при подтверждении
    /// операции тихо перечитывает список.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Событие приходит с того потока, где изменилась очередь; переход на UI-поток — работа
    /// страницы. Метод не бросает наружу: очередь — подсказка поверх данных, а не источник
    /// истины для списка.
    /// </para>
    /// <para>
    /// При <see cref="OutboxChangeKind.Completed"/> для избранного пометка снимается сразу,
    /// а список перечитывается тихо. Если перечитывание уже идёт, второе не запускается:
    /// подтверждённый сервером снимок всё равно придёт из текущего чтения.
    /// </para>
    /// </remarks>
    /// <param name="args">Что изменилось в очереди и с какой операцией.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnOutboxChangedAsync(
        OutboxChangedEventArgs args,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (_outbox is null
            || args.Operation.Kind != OutboxOperationKind.FavoriteSet
            || !IsAuthenticated)
        {
            return;
        }

        try
        {
            await ApplyOutboxOverlayAsync(cancellationToken);

            if (args.Kind == OutboxChangeKind.Completed)
            {
                await ReloadAfterOutboxCompletedAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Уход со страницы или отмена: следующий показ применит overlay заново.
        }
    }

    /// <summary>
    /// Тихо перечитывает список по событию delta-синхронизации избранного.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Событие delta — логическая инвалидация, а не подтверждение outbox: экран читает
    /// серверный список штатным путём, заново накладывает неподтверждённые снятия и не
    /// показывает успех операции. Другие ресурсы экран не интересуют.
    /// </para>
    /// <para>
    /// Второе чтение одновременно не запускается: если идёт тихое перечитывание, событие
    /// просит один отложенный проход; если экран занят первой загрузкой, свайпом,
    /// автоповтором или другим чтением, delta-событие пропускается. Ошибка чтения не стирает
    /// строки и пометку офлайна, а сама операция очереди при чтении не подтверждается.
    /// </para>
    /// </remarks>
    /// <param name="resource">Ресурс, изменения которого применил delta-движок.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnSyncAppliedAsync(
        SyncResource resource,
        CancellationToken cancellationToken = default)
    {
        if (resource != SyncResource.Favorites
            || !IsAuthenticated
            || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        // Уже идёт тихое перечитывание (очереди или по прошлому событию): второе не
        // запускаем, но просим один отложенный проход — два события подряд дают два
        // последовательных чтения, а не два параллельных.
        if (Volatile.Read(ref _silentReloadActive) != 0)
        {
            Interlocked.Exchange(ref _silentReloadRequested, 1);

            return;
        }

        // Экран занят другим чтением или действием: его ответ и так свежий, а параллельный
        // запрос сдвинул бы поколение и выбросил нужный результат.
        if (Volatile.Read(ref _loadsInProgress) != 0
            || IsFirstLoading
            || IsRefreshing
            || IsAutoRetrying)
        {
            return;
        }

        await ReloadSilentlySerializedAsync(FirstPageMode.Sync, cancellationToken);
    }

    /// <summary>
    /// Сообщает, что страница видна, и запускает автоповтор ошибки чтения.
    /// </summary>
    /// <remarks>
    /// Идемпотентен: без повторяемого сбоя или при уже работающем цикле ничего не делает.
    /// Запуск и остановка обязаны идти из UI-потока: <see cref="AutoRetryLoop.StateChanged"/>
    /// синхронно меняет привязанное <see cref="IsAutoRetrying"/>.
    /// </remarks>
    public void StartAutoRetry()
    {
        _isPageVisible = true;

        TryStartAutoRetry();
    }

    /// <summary>
    /// Сообщает, что страница скрыта, и останавливает автоповтор.
    /// </summary>
    public void StopAutoRetry()
    {
        _isPageVisible = false;

        StopAutoRetryLoop();
    }

    /// <summary>
    /// Сбрасывает экран после завершения сессии.
    /// </summary>
    /// <remarks>
    /// Поколение сдвигается: ответ, который ещё летит, не вернёт избранное прошлого
    /// пользователя на экран. <see cref="HasLoaded"/> остаётся <c>true</c> — это и есть
    /// признак «проверка сессии прошла», по которому показывается карточка входа.
    /// </remarks>
    public void ApplySignedOutState()
    {
        StopAutoRetryLoop();

        _generation++;
        _failureKind = ApiFailureKind.None;

        IsAuthenticated = false;
        IsFirstLoading = false;
        IsRefreshing = false;
        HasLoaded = true;
        ErrorMessage = null;

        Items.Clear();
        SetOfflineSavedAt(null);

        NotifyViewState();
    }

    /// <summary>
    /// Обновляет список свайпом.
    /// </summary>
    /// <remarks>
    /// Тихое чтение: строки остаются до ответа, а неудача не стирает ни их, ни причину.
    /// </remarks>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (!IsAuthenticated)
        {
            IsRefreshing = false;

            return;
        }

        IsRefreshing = true;

        try
        {
            RequestOutboxSync();

            await LoadAsync(FirstPageMode.Silent, CancellationToken.None);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>
    /// Повторяет чтение после ошибки.
    /// </summary>
    /// <remarks>
    /// «Повторить» значит «повторить сейчас»: цикл останавливается приватно, список читается
    /// без паузы, а цикл запускается заново только если новый сбой снова повторяемый.
    /// </remarks>
    [RelayCommand]
    private async Task RetryAsync()
    {
        if (!IsAuthenticated)
        {
            return;
        }

        StopAutoRetryLoop();

        ErrorMessage = null;
        NotifyViewState();

        await LoadAsync(FirstPageMode.Initial, CancellationToken.None);

        TryStartAutoRetry();
    }

    /// <summary>
    /// Читает список и заменяет строки.
    /// </summary>
    /// <remarks>
    /// Поколение сдвигается на старте: ответ, пришедший после завершения сессии, отбрасывается.
    /// Ошибка тихого обновления не стирает уже загруженные строки и их причину — иначе свайп
    /// на плохой сети выглядел бы как исчезновение списка.
    /// </remarks>
    /// <param name="mode">Показать индикатор, обновить молча, повторить в фоне или обновить по delta.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadAsync(
        FirstPageMode mode,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _loadsInProgress);

        try
        {
            return await LoadCoreAsync(mode, cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _loadsInProgress);
        }
    }

    /// <summary>
    /// Читает список и заменяет строки без учёта счётчика активных чтений.
    /// </summary>
    /// <param name="mode">Показать индикатор, обновить молча, повторить в фоне или обновить по delta.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadCoreAsync(
        FirstPageMode mode,
        CancellationToken cancellationToken)
    {
        _generation++;
        var generation = _generation;

        if (mode is not (FirstPageMode.Retry or FirstPageMode.Sync))
        {
            ErrorMessage = null;
            _failureKind = ApiFailureKind.None;
        }

        if (mode == FirstPageMode.Initial)
        {
            IsFirstLoading = true;
        }

        NotifyViewState();

        var kind = ApiFailureKind.None;

        try
        {
            var favorites = await ReadFavoritesAsync(cancellationToken);

            if (generation != _generation)
            {
                return ApiFailureKind.None;
            }

            cancellationToken.ThrowIfCancellationRequested();

            var operations = await ReadFavoriteOperationsAsync(cancellationToken);

            if (generation != _generation)
            {
                return ApiFailureKind.None;
            }

            cancellationToken.ThrowIfCancellationRequested();

            ReplaceItems(favorites.Value.Items, BuildFavoriteRemovals(operations));

            SetOfflineSavedAt(favorites.SavedAt);
            IsFirstLoading = false;
            ErrorMessage = null;
            _failureKind = ApiFailureKind.None;

            NotifyViewState();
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
                    // 401 окончателен по классификации и вдобавок гасит сессию: карточка
                    // входа важнее любого текста в списке.
                    await EndSessionAsync();
                }
                else if (mode == FirstPageMode.Sync)
                {
                    // Delta-событие — логическая инвалидация: сбой тихого перечитывания не
                    // показывает новую ошибку и не стирает строки/пометку офлайна. Следующий
                    // штатный повод (появление, свайп, таймер) прочитает список снова.
                    kind = ApiFailureKind.None;
                }
                else
                {
                    SetFailure(generation, DescribeFailure(exception, kind), kind);
                }
            }
        }
        finally
        {
            if (generation == _generation)
            {
                IsFirstLoading = false;
                NotifyViewState();
            }
        }

        return kind;
    }

    /// <summary>
    /// Читает список избранного: через ридер, если он подключён, иначе прямо из API.
    /// </summary>
    /// <remarks>
    /// Ключ и срок жизни общие с карточкой мастера: она читает тот же список, чтобы знать
    /// состояние сердечка, и офлайн оба экрана должны видеть одну и ту же сохранённую копию.
    /// Момент сохранения возвращается только для данных из кэша — свежий ответ пометки не
    /// требует.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Список и момент сохранения, если он взят из кэша.</returns>
    private async Task<(MyFavoritesResponse Value, DateTimeOffset? SavedAt)> ReadFavoritesAsync(
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            return (await _favoritesApi.GetFavoritesAsync(cancellationToken), null);
        }

        var result = await _offline.ReadAsync(
            CacheKeys.User(CacheKeys.Favorites),
            ct => _favoritesApi.GetFavoritesAsync(ct),
            CacheDurations.UserData,
            cancellationToken);

        return (result.Value, result.FromCache ? result.SavedAt : null);
    }

    /// <summary>
    /// Просит движок отправить очередь при появлении экрана и обновлении свайпом.
    /// </summary>
    /// <remarks>
    /// Прогон фоновый: экран не ждёт сеть. Триггер один и тот же — человек явно обновил
    /// список или вернулся на него, поэтому пауза <c>NextAttemptAt</c> не должна задерживать
    /// отправку уже готовых операций.
    /// </remarks>
    private void RequestOutboxSync()
    {
        if (!IsAuthenticated)
        {
            return;
        }

        _outboxSync?.RequestSync(OutboxSyncTrigger.PullToRefresh);
    }

    /// <summary>
    /// Читает операции избранного текущего владельца.
    /// </summary>
    /// <remarks>
    /// Сбой очереди не отменяет чтение списка: overlay — подсказка, а не источник истины.
    /// Отмена вызывающего пробрасывается, чтобы отменённое чтение не применило строки.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Операции в порядке <c>seq</c>; при сбое очереди или её отсутствии — пусто.</returns>
    private async Task<IReadOnlyList<OutboxOperation>> ReadFavoriteOperationsAsync(
        CancellationToken cancellationToken)
    {
        if (_outbox is null)
        {
            return [];
        }

        try
        {
            return await _outbox.GetOperationsAsync(
                OutboxOperationKind.FavoriteSet,
                null,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// Собирает последнюю операцию снятия по каждой строке.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Берется последнее нажатие пользователя по мастеру: добавление отменяет пометку
    /// снятия (в список оно ничего не добавляет — серверных данных для новой строки ещё нет).
    /// Снятие, ожидающее отправки, в полёте или отклонённое, оставляет подтверждённую строку
    /// на экране до ответа сервера.
    /// </para>
    /// <para>
    /// Тело операции читается из payload: ключ сущности и вид проверены при постановке, а
    /// испорченный payload не должен ронять весь список.
    /// </para>
    /// </remarks>
    /// <param name="operations">Операции вида <c>FavoriteSet</c> в порядке <c>seq</c>.</param>
    /// <returns>Операции снятия по профилям мастеров.</returns>
    private static Dictionary<Guid, OutboxOperation> BuildFavoriteRemovals(
        IReadOnlyList<OutboxOperation> operations)
    {
        var removals = new Dictionary<Guid, OutboxOperation>();

        foreach (var operation in operations)
        {
            FavoriteSetPayload? payload;

            try
            {
                payload = JsonSerializer.Deserialize<FavoriteSetPayload>(
                    operation.PayloadJson,
                    ApiJson.Options);
            }
            catch (JsonException)
            {
                continue;
            }

            if (payload is null)
            {
                continue;
            }

            if (payload.IsFavorite)
            {
                removals.Remove(payload.BarberProfileId);
                continue;
            }

            removals[payload.BarberProfileId] = operation;
        }

        return removals;
    }

    /// <summary>
    /// Заменяет строки списка подтверждённым ответом и накладывает неподтверждённые снятия.
    /// </summary>
    /// <remarks>
    /// Строка с ожидающим или отклонённым снятием не удаляется до подтверждения: если новый
    /// снимок сервера её уже не содержит, показываем прежнюю строку с пометкой. После
    /// <c>Completed</c> или ручного удаления операции пометка снимается, и следующий снимок
    /// убирает строку штатно.
    /// </remarks>
    /// <param name="favorites">Подтверждённый список мастеров.</param>
    /// <param name="removals">Операции снятия по профилям мастеров.</param>
    private void ReplaceItems(
        IReadOnlyList<FavoriteBarberResponse> favorites,
        Dictionary<Guid, OutboxOperation> removals)
    {
        var previous = new Dictionary<Guid, FavoriteBarberItem>();

        foreach (var item in Items)
        {
            previous[item.BarberProfileId] = item;
        }

        var next = new List<FavoriteBarberItem>(favorites.Count);
        var present = new HashSet<Guid>();

        foreach (var favorite in favorites)
        {
            var item = new FavoriteBarberItem(favorite, _outbox);

            if (removals.TryGetValue(item.BarberProfileId, out var operation))
            {
                item.ApplyPending(operation);
            }

            next.Add(item);
            present.Add(item.BarberProfileId);
        }

        foreach (var (barberProfileId, operation) in removals)
        {
            if (present.Contains(barberProfileId)
                || !previous.TryGetValue(barberProfileId, out var kept))
            {
                continue;
            }

            kept.ApplyPending(operation);
            next.Add(kept);
        }

        Items.Clear();

        foreach (var item in next)
        {
            Items.Add(item);
        }
    }

    /// <summary>
    /// Пересчитывает пометки строк по текущему состоянию очереди.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task ApplyOutboxOverlayAsync(CancellationToken cancellationToken)
    {
        var operations = await ReadFavoriteOperationsAsync(cancellationToken);
        var removals = BuildFavoriteRemovals(operations);

        foreach (var item in Items)
        {
            if (removals.TryGetValue(item.BarberProfileId, out var operation))
            {
                item.ApplyPending(operation);
            }
            else
            {
                item.ClearPending();
            }
        }
    }

    /// <summary>
    /// Тихо перечитывает список после подтверждения операции, не запуская параллельное чтение.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task ReloadAfterOutboxCompletedAsync(CancellationToken cancellationToken)
    {
        if (!IsAuthenticated)
        {
            return;
        }

        await ReloadSilentlySerializedAsync(FirstPageMode.Silent, cancellationToken);
    }

    /// <summary>
    /// Выполняет одно тихое перечитывание за раз и откладывает одно пришедшее во время него.
    /// </summary>
    /// <param name="mode">Режим чтения: обычный тихий или delta-режим с глотанием ошибок.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task ReloadSilentlySerializedAsync(
        FirstPageMode mode,
        CancellationToken cancellationToken)
    {
        if (!IsAuthenticated)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _silentReloadActive, 1, 0) != 0)
        {
            Interlocked.Exchange(ref _silentReloadRequested, 1);

            return;
        }

        try
        {
            do
            {
                Interlocked.Exchange(ref _silentReloadRequested, 0);

                if (!IsAuthenticated)
                {
                    return;
                }

                await LoadAsync(mode, cancellationToken);
            }
            while (Interlocked.Exchange(ref _silentReloadRequested, 0) == 1);
        }
        finally
        {
            Volatile.Write(ref _silentReloadActive, 0);
        }
    }

    /// <summary>
    /// Одна попытка цикла: перечитать список, не гася причину до ответа.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: цикл повторяет, пока он повторяемый.</returns>
    private Task<ApiFailureKind> RetryAttemptAsync(CancellationToken cancellationToken)
    {
        if (ErrorMessage is null || !_failureKind.IsRetryable())
        {
            return Task.FromResult(ApiFailureKind.None);
        }

        return LoadAsync(FirstPageMode.Retry, cancellationToken);
    }

    /// <summary>
    /// Показывает ошибку, но не стирает уже загруженные строки.
    /// </summary>
    /// <param name="generation">Поколение ответов, к которому относится сбой.</param>
    /// <param name="message">Текст для человека.</param>
    /// <param name="kind">Вид сбоя: по нему решает цикл автоповтора.</param>
    private void SetFailure(int generation, string message, ApiFailureKind kind)
    {
        if (generation != _generation)
        {
            return;
        }

        IsFirstLoading = false;
        _failureKind = kind;

        if (Items.Count == 0)
        {
            ErrorMessage = message;
        }

        NotifyViewState();

        // Сбой пришёл, пока страница видна: цикл может повторить чтение сам. Если он уже
        // работает, Start ничего не сделает — второй цикл удвоил бы запросы.
        TryStartAutoRetry();
    }

    /// <summary>
    /// Запускает цикл, если страница видна, сбой повторяемый и ничего не грузится.
    /// </summary>
    private void TryStartAutoRetry()
    {
        if (!_isPageVisible || !IsAuthenticated || IsFirstLoading)
        {
            return;
        }

        if (ErrorMessage is null || !_failureKind.IsRetryable())
        {
            return;
        }

        _autoRetry.Start(RetryAttemptAsync);
    }

    /// <summary>
    /// Останавливает цикл, не трогая признак «страница видна».
    /// </summary>
    /// <remarks>
    /// Нужен кнопке «Повторить»: она останавливает фон, но страница остаётся видимой, и после
    /// ответа цикл имеет право запуститься снова.
    /// </remarks>
    private void StopAutoRetryLoop() => _autoRetry.Stop();

    /// <summary>
    /// Переключает строку «Пробуем снова…» вслед за состоянием цикла.
    /// </summary>
    private void OnAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _autoRetry.IsRunning;

    /// <summary>
    /// Переводит сбой чтения в текст, не показывая английский <c>detail</c>.
    /// </summary>
    private static string DescribeFailure(Exception exception, ApiFailureKind kind) =>
        BarberProfileText.ReadError(exception, kind, LoadErrorText);

    /// <summary>
    /// Гасит сессию: пара мертва, экран покажет карточку входа.
    /// </summary>
    private async Task EndSessionAsync()
    {
        ApplySignedOutState();

        await _session.ClearAsync(CancellationToken.None);
    }

    /// <summary>
    /// Запоминает момент сохранения показанных данных и поднимает уведомления пометки.
    /// </summary>
    /// <param name="savedAt">
    /// Момент из кэша; <c>null</c> — показаны свежие данные, список пуст или экран закрыт входом.
    /// </param>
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
    /// Поднимает уведомления обо всех вычисляемых свойствах экрана.
    /// </summary>
    private void NotifyViewState()
    {
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowSignedOut));
    }

    /// <summary>
    /// Режим загрузки первой страницы: показать индикатор, обновить молча, повторить в фоне
    /// или обновить по delta-событию.
    /// </summary>
    private enum FirstPageMode
    {
        Initial,

        Silent,

        /// <summary>
        /// Попытка цикла автоповтора: как <see cref="Silent"/>, но ошибка не стирается до ответа.
        /// </summary>
        Retry,

        /// <summary>
        /// Тихое перечитывание по delta-событию: ошибка чтения глотается без новой ошибки,
        /// автоповтора и сброса показанных строк или пометки офлайна.
        /// </summary>
        Sync,
    }
}
