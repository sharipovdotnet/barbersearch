using System.Collections.ObjectModel;
using System.Net;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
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
/// </remarks>
public sealed partial class FavoritesViewModel : ObservableObject
{
    private static string LoadErrorText => Loc.T("Не удалось загрузить избранное.");

    private readonly IFavoritesApi _favoritesApi;
    private readonly TokenSession _session;
    private readonly IOfflineReader? _offline;

    private readonly AutoRetryLoop _autoRetry;

    private int _generation;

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
    /// Параметр последний и необязательный: существующие вызовы остаются прежними.
    /// </param>
    /// <exception cref="ArgumentNullException">Зависимость не передана.</exception>
    public FavoritesViewModel(
        IFavoritesApi favoritesApi,
        TokenSession session,
        AutoRetryLoop? autoRetry = null,
        IOfflineReader? offline = null)
    {
        ArgumentNullException.ThrowIfNull(favoritesApi);
        ArgumentNullException.ThrowIfNull(session);

        _favoritesApi = favoritesApi;
        _session = session;
        _offline = offline;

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

            return;
        }

        if (!IsAuthenticated)
        {
            return;
        }

        await LoadAsync(FirstPageMode.Silent, cancellationToken);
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
    /// <param name="mode">Показать индикатор, обновить молча или повторить в фоне.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadAsync(
        FirstPageMode mode,
        CancellationToken cancellationToken)
    {
        _generation++;
        var generation = _generation;

        if (mode != FirstPageMode.Retry)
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

            Items.Clear();

            foreach (var favorite in favorites.Value.Items)
            {
                Items.Add(new FavoriteBarberItem(favorite));
            }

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
    /// Режим загрузки первой страницы: показать индикатор, обновить молча или повторить в фоне.
    /// </summary>
    private enum FirstPageMode
    {
        Initial,

        Silent,

        /// <summary>
        /// Попытка цикла автоповтора: как <see cref="Silent"/>, но ошибка не стирается до ответа.
        /// </summary>
        Retry,
    }
}
