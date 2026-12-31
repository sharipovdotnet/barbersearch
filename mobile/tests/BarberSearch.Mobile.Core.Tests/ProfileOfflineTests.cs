using System.Net;
using BarberSearch.Contracts.Admin;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Auth.Register;
using BarberSearch.Contracts.BarberRequests;
using BarberSearch.Contracts.BarberRequests.CreateBarberRequest;
using BarberSearch.Contracts.BarberRequests.GetMyBarberRequest;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.BarberRequests;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Api.Auth;
using BarberSearch.Mobile.Core.Api.BarberRequests;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Push;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-режима вкладки «Профиль»: профиль, строка заявки и сводка для бейджа
/// читаются через локальный кэш, а пометка честно показывает возраст сохранённых данных.
/// </summary>
/// <remarks>
/// Читатель — настоящий <see cref="OfflineReader"/> над <see cref="InMemoryLocalCache"/>:
/// тест проверяет не только состояния ViewModel, но и то, что в кэш ложатся нужные ключи,
/// типы и срок жизни. Фейки API только отвечают заданным результатом или ошибкой.
/// </remarks>
public sealed class ProfileOfflineTests
{
    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string SessionExpiredText = "Сессия истекла — войдите снова.";
    private const string ProfileLoadFailedText = "Не удалось загрузить профиль.";
    private const string UserEmail = "mobile-test@barbersearch.test";

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedProfileAndRequest_ShowsCachedHubAndNotice()
    {
        using var rig = new Rig();
        rig.AccountApi.Profile = () => Task.FromResult(ProfileOf());
        rig.BarberRequests.Mine = () =>
            Task.FromResult(new MyBarberRequestResponse(RequestOf(BarberRequestStatus.Pending)));

        var online = rig.CreateViewModel(rig.Reader);
        await online.InitializeAsync();

        Assert.False(online.HasOfflineNotice);

        var profileCalls = rig.AccountApi.ProfileCalls;
        var requestCalls = rig.BarberRequests.MineCalls;

        rig.Connectivity.IsOnline = false;

        var offline = rig.CreateViewModel(rig.Reader);
        await offline.InitializeAsync();

        Assert.Equal("Ева Клиентова", offline.DisplayName);
        Assert.Equal("Клиент", offline.RoleText);
        Assert.True(offline.IsProfileVisible);
        Assert.Equal("Заявка на рассмотрении", offline.BarberRequestTitle);
        Assert.True(offline.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), offline.OfflineNotice);
        Assert.Equal(profileCalls, rig.AccountApi.ProfileCalls);
        Assert.Equal(requestCalls, rig.BarberRequests.MineCalls);
        Assert.NotNull(await rig.Cache.ReadAsync<MyProfileResponse>(CacheKeys.User(CacheKeys.Me)));
        Assert.NotNull(await rig.Cache.ReadAsync<MyBarberRequestResponse>(CacheKeys.User(CacheKeys.BarberRequestMine)));
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCache_ShowsPreviousErrorAndDoesNotCallNetwork()
    {
        using var rig = new Rig(online: false);
        rig.AccountApi.Profile = () => Task.FromResult(ProfileOf());
        rig.BarberRequests.Mine = () =>
            Task.FromResult(new MyBarberRequestResponse(RequestOf(BarberRequestStatus.Pending)));

        var viewModel = rig.CreateViewModel(rig.Reader);
        await viewModel.InitializeAsync();

        Assert.Equal(NetworkText, viewModel.ProfileError);
        Assert.True(viewModel.ShowProfileError);
        Assert.False(viewModel.IsProfileVisible);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(0, rig.AccountApi.ProfileCalls);
        Assert.Equal(0, rig.BarberRequests.MineCalls);
    }

    [Fact]
    public async Task InitializeAsync_ProfileTransportFailureWithCache_ShowsCachedHubAndNotice()
    {
        using var rig = new Rig();
        var online = rig.CreateViewModel(rig.Reader);
        await online.InitializeAsync();

        rig.Time.Now = Now.AddHours(1);
        rig.AccountApi.Profile = () =>
            Task.FromException<MyProfileResponse>(new HttpRequestException("offline"));

        var second = rig.CreateViewModel(rig.Reader);
        await second.InitializeAsync();

        Assert.Equal("Ева Клиентова", second.DisplayName);
        Assert.True(second.IsProfileVisible);
        Assert.True(second.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), second.OfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_OfflineCachedProfileAndRequest_UsesEarliestSavedAt()
    {
        using var rig = new Rig(online: false);
        await rig.Cache.WriteAsync(CacheKeys.User(CacheKeys.Me), ProfileOf());
        rig.Time.Now = Now.AddHours(2);
        await rig.Cache.WriteAsync(
            CacheKeys.User(CacheKeys.BarberRequestMine),
            new MyBarberRequestResponse(RequestOf(BarberRequestStatus.Pending)));

        var viewModel = rig.CreateViewModel(rig.Reader);
        await viewModel.InitializeAsync();

        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Equal("Заявка на рассмотрении", viewModel.BarberRequestTitle);
    }

    [Fact]
    public async Task InitializeAsync_OfflineAdminProfileAndSummary_UsesEarliestSavedAt()
    {
        using var rig = new Rig(online: false);
        await rig.Cache.WriteAsync(CacheKeys.User(CacheKeys.AdminSummary), SummaryOf(reviews: 3));
        rig.Time.Now = Now.AddHours(5);
        await rig.Cache.WriteAsync(CacheKeys.User(CacheKeys.Me), ProfileOf(role: UserRole.Admin));

        var viewModel = rig.CreateViewModel(rig.Reader);
        await viewModel.InitializeAsync();

        Assert.Equal(3, viewModel.AdminPendingCount);
        Assert.True(viewModel.IsAdmin);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_AdminSummaryTransportFailureWithCache_ShowsCachedBadgeAndNotice()
    {
        using var rig = new Rig();
        rig.AccountApi.Profile = () => Task.FromResult(ProfileOf(role: UserRole.Admin));
        rig.AdminSummary.Summary = () => Task.FromResult(SummaryOf(reviews: 4));

        var online = rig.CreateViewModel(rig.Reader);
        await online.InitializeAsync();

        Assert.Equal(4, online.AdminPendingCount);
        Assert.False(online.HasOfflineNotice);
        Assert.NotNull(await rig.Cache.ReadAsync<AdminSummaryResponse>(CacheKeys.User(CacheKeys.AdminSummary)));

        rig.Time.Now = Now.AddHours(1);
        rig.AdminSummary.Summary = () =>
            Task.FromException<AdminSummaryResponse>(new HttpRequestException("offline"));

        var second = rig.CreateViewModel(rig.Reader);
        await second.InitializeAsync();

        Assert.Equal(4, second.AdminPendingCount);
        Assert.True(second.HasAdminPending);
        Assert.True(second.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), second.OfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_BarberRequestTransportFailureWithCache_ShowsCachedTitleAndNotice()
    {
        using var rig = new Rig();
        rig.BarberRequests.Mine = () =>
            Task.FromResult(new MyBarberRequestResponse(RequestOf(BarberRequestStatus.Pending)));

        var online = rig.CreateViewModel(rig.Reader);
        await online.InitializeAsync();

        rig.Time.Now = Now.AddHours(1);
        rig.BarberRequests.Mine = () =>
            Task.FromException<MyBarberRequestResponse>(new HttpRequestException("offline"));

        var second = rig.CreateViewModel(rig.Reader);
        await second.InitializeAsync();

        Assert.Equal("Заявка на рассмотрении", second.BarberRequestTitle);
        Assert.True(second.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), second.OfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_AfterFreshProfileRead_ClearsNotice()
    {
        using var rig = new Rig(online: false);
        await rig.Cache.WriteAsync(CacheKeys.User(CacheKeys.Me), ProfileOf());

        var viewModel = rig.CreateViewModel(rig.Reader);
        await viewModel.InitializeAsync();

        Assert.True(viewModel.HasOfflineNotice);

        rig.Connectivity.IsOnline = true;
        rig.AccountApi.Profile = () => Task.FromResult(ProfileOf(firstName: "Анна"));
        rig.BarberRequests.Mine = () => Task.FromResult(new MyBarberRequestResponse(null));

        await viewModel.InitializeAsync();

        Assert.Equal("Анна Клиентова", viewModel.DisplayName);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_UnauthorizedWithCache_EndsSessionInsteadOfUsingCache()
    {
        using var rig = new Rig();
        rig.BarberRequests.Mine = () =>
            Task.FromResult(new MyBarberRequestResponse(RequestOf(BarberRequestStatus.Pending)));

        var online = rig.CreateViewModel(rig.Reader);
        await online.InitializeAsync();

        rig.AccountApi.Profile = () => Task.FromException<MyProfileResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.session.expired"));

        var second = rig.CreateViewModel(rig.Reader);
        await second.InitializeAsync();

        Assert.False(rig.Session.IsAuthenticated);
        Assert.False(second.IsAuthenticated);
        Assert.True(second.IsFormVisible);
        Assert.Equal(SessionExpiredText, second.ErrorMessage);
        Assert.False(second.HasOfflineNotice);
        Assert.False(second.IsProfileVisible);
    }

    [Fact]
    public async Task InitializeAsync_NotFoundWithCache_ShowsErrorInsteadOfUsingCache()
    {
        using var rig = new Rig();
        rig.BarberRequests.Mine = () =>
            Task.FromResult(new MyBarberRequestResponse(RequestOf(BarberRequestStatus.Pending)));

        var online = rig.CreateViewModel(rig.Reader);
        await online.InitializeAsync();

        rig.AccountApi.Profile = () => Task.FromException<MyProfileResponse>(
            ApiError(HttpStatusCode.NotFound, "users.notFound"));

        var second = rig.CreateViewModel(rig.Reader);
        await second.InitializeAsync();

        Assert.Equal(ProfileLoadFailedText, second.ProfileError);
        Assert.True(second.ShowProfileError);
        Assert.False(second.HasOfflineNotice);
        Assert.False(second.IsProfileVisible);
        Assert.True(rig.Session.IsAuthenticated);
        Assert.True(second.IsAuthenticated);
    }

    [Fact]
    public async Task InitializeAsync_BarberRequestTerminalErrorWithCache_DoesNotUseCachedTitle()
    {
        using var rig = new Rig();
        rig.BarberRequests.Mine = () =>
            Task.FromResult(new MyBarberRequestResponse(RequestOf(BarberRequestStatus.Pending)));

        var online = rig.CreateViewModel(rig.Reader);
        await online.InitializeAsync();

        rig.BarberRequests.Mine = () => Task.FromException<MyBarberRequestResponse>(
            ApiError(HttpStatusCode.Forbidden, "barberRequest.forbidden"));

        var second = rig.CreateViewModel(rig.Reader);
        await second.InitializeAsync();

        Assert.Equal("Стать мастером", second.BarberRequestTitle);
        Assert.True(second.CanRequestBarberRole);
        Assert.False(second.HasOfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_AdminSummaryTerminalErrorWithCache_DoesNotUseCachedBadge()
    {
        using var rig = new Rig();
        rig.AccountApi.Profile = () => Task.FromResult(ProfileOf(role: UserRole.Admin));
        rig.AdminSummary.Summary = () => Task.FromResult(SummaryOf(reviews: 4));

        var online = rig.CreateViewModel(rig.Reader);
        await online.InitializeAsync();

        rig.AdminSummary.Summary = () => Task.FromException<AdminSummaryResponse>(
            ApiError(HttpStatusCode.Forbidden, "admin.forbidden"));

        var second = rig.CreateViewModel(rig.Reader);
        await second.InitializeAsync();

        Assert.Equal(0, second.AdminPendingCount);
        Assert.False(second.HasAdminPending);
        Assert.False(second.HasOfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_OfflineCachedNoRequest_KeepsOfferRowAndNotice()
    {
        using var rig = new Rig(online: false);
        await rig.Cache.WriteAsync(CacheKeys.User(CacheKeys.Me), ProfileOf());
        await rig.Cache.WriteAsync(
            CacheKeys.User(CacheKeys.BarberRequestMine),
            new MyBarberRequestResponse(null));

        var viewModel = rig.CreateViewModel(rig.Reader);
        await viewModel.InitializeAsync();

        Assert.Equal("Стать мастером", viewModel.BarberRequestTitle);
        Assert.True(viewModel.CanRequestBarberRole);
        Assert.True(viewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_OfflineExpiredCache_ShowsPreviousError()
    {
        using var rig = new Rig();
        var online = rig.CreateViewModel(rig.Reader);
        await online.InitializeAsync();

        rig.Time.Now = Now.AddDays(31);
        rig.Connectivity.IsOnline = false;

        var second = rig.CreateViewModel(rig.Reader);
        await second.InitializeAsync();

        Assert.Equal(NetworkText, second.ProfileError);
        Assert.True(second.ShowProfileError);
        Assert.False(second.HasOfflineNotice);
        Assert.False(second.IsProfileVisible);
    }

    [Fact]
    public async Task InitializeAsync_WithoutSession_DoesNotReadCache()
    {
        using var rig = new Rig(online: false, withTokens: false);
        await rig.Cache.WriteAsync(CacheKeys.User(CacheKeys.Me), ProfileOf());

        var viewModel = rig.CreateViewModel(rig.Reader);
        await viewModel.InitializeAsync();

        Assert.Equal(0, rig.Cache.ReadCalls);
        Assert.Equal(0, rig.AccountApi.ProfileCalls);
        Assert.Equal(0, rig.BarberRequests.MineCalls);
        Assert.True(viewModel.IsFormVisible);
        Assert.False(viewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_CallsApiDirectlyAndSetsNoNotice()
    {
        using var rig = new Rig(online: false);
        rig.AccountApi.Profile = () => Task.FromResult(ProfileOf());
        rig.BarberRequests.Mine = () =>
            Task.FromResult(new MyBarberRequestResponse(RequestOf(BarberRequestStatus.Pending)));

        var viewModel = rig.CreateViewModel(offline: null);
        await viewModel.InitializeAsync();

        Assert.Equal("Ева Клиентова", viewModel.DisplayName);
        Assert.Equal("Заявка на рассмотрении", viewModel.BarberRequestTitle);
        Assert.Equal(1, rig.AccountApi.ProfileCalls);
        Assert.Equal(1, rig.BarberRequests.MineCalls);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
    }

    [Fact]
    public async Task LogoutCommand_WithCachedProfile_ClearsNotice()
    {
        using var rig = new Rig(online: false);
        await rig.Cache.WriteAsync(CacheKeys.User(CacheKeys.Me), ProfileOf());

        var viewModel = rig.CreateViewModel(rig.Reader);
        await viewModel.InitializeAsync();

        Assert.True(viewModel.HasOfflineNotice);

        await viewModel.LogoutCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsAuthenticated);
        Assert.True(viewModel.IsFormVisible);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
    }

    private static MyProfileResponse ProfileOf(
        UserRole role = UserRole.Customer,
        string firstName = "Ева",
        string lastName = "Клиентова") =>
        new(
            Guid.CreateVersion7(),
            UserEmail,
            firstName,
            lastName,
            "+70000000003",
            "https://cdn.example.test/avatar.jpg",
            role,
            null,
            true,
            false,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 1, 12, 30, 0, TimeSpan.Zero),
            false,
            PhotoModerationStatus.Approved,
            null,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            TelegramUsername: null,
            IsTelegramUsernameVerified: false,
            MaxUsername: null);

    private static BarberRequestResponse RequestOf(BarberRequestStatus status) =>
        new(
            Guid.CreateVersion7(),
            status,
            "Ева Мастерова",
            5,
            "Екатеринбург",
            null,
            false,
            new DateTimeOffset(2026, 11, 1, 12, 30, 0, TimeSpan.Zero),
            null,
            null,
            null);

    private static AdminSummaryResponse SummaryOf(int reviews = 0) =>
        new(
            new AdminSummaryReviewsResponse(reviews, null),
            new AdminSummaryBarbersResponse(0),
            new AdminSummarySalonsResponse(0, 0),
            new AdminSummaryPhotosResponse(0, 0),
            new AdminSummaryUsersResponse(0),
            new AdminSummaryBarberRequestsResponse(0),
            new AdminSummaryBookingsResponse(0),
            new AdminSummarySupportResponse(0));

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(
            statusCode,
            "Request failed.",
            [errorCode],
            new Dictionary<string, string[]>());

    /// <summary>
    /// Стенд экрана: сессия, кэш в памяти, настоящий ридер и подменённые клиенты API.
    /// </summary>
    private sealed class Rig : IDisposable
    {
        public Rig(bool online = true, bool withTokens = true)
        {
            Time = new MutableTimeProvider(Now);
            Connectivity = new FakeConnectivity { IsOnline = online };
            Cache = new CountingLocalCache(new InMemoryLocalCache(Time));
            Reader = new OfflineReader(Cache, Connectivity, Time);
            Store.Tokens = withTokens ? new StoredTokens("access-1", "refresh-1") : null;
            Session = new TokenSession(Store);
        }

        public MutableTimeProvider Time { get; }

        public FakeConnectivity Connectivity { get; }

        public CountingLocalCache Cache { get; }

        public OfflineReader Reader { get; }

        public FakeTokenStore Store { get; } = new();

        public TokenSession Session { get; }

        public FakeAuthApi AuthApi { get; } = new();

        public FakeAccountApi AccountApi { get; } = new();

        public FakeBarberRequestsApi BarberRequests { get; } = new();

        public FakeAdminSummaryApi AdminSummary { get; } = new();

        public FakePushRegistrar Push { get; } = new();

        /// <summary>
        /// Создаёт экран с тем же кэшем; <paramref name="offline"/> <c>null</c> — без кэша.
        /// </summary>
        /// <param name="offline">Ридер либо <c>null</c> для прежнего прямого пути.</param>
        /// <returns>Собранный экран «Профиль».</returns>
        public ProfileViewModel CreateViewModel(IOfflineReader? offline) =>
            new(
                AuthApi,
                AccountApi,
                Session,
                Push,
                FastRetry(),
                BarberRequests,
                FastRetry(),
                AdminSummary,
                offline: offline);

        public void Dispose() => Session.Dispose();
    }

    private static AutoRetryLoop FastRetry() =>
        new(
            static (_, _) => Task.CompletedTask,
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Часы с переставляемым моментом: проверяет срок жизни кэша без ожидания.
    /// </summary>
    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// Подсказка о сети, значение которой тест переключает по ходу сценария.
    /// </summary>
    private sealed class FakeConnectivity : IConnectivity
    {
        private bool _isOnline = true;

        public bool IsOnline
        {
            get => _isOnline;
            set
            {
                if (_isOnline == value)
                {
                    return;
                }

                _isOnline = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public event EventHandler? Changed;
    }

    /// <summary>
    /// Прозрачная обёртка над кэшем: считает чтения, чтобы доказать «без сессии кэш не трогают».
    /// </summary>
    private sealed class CountingLocalCache : ILocalCache
    {
        private readonly ILocalCache _inner;

        public CountingLocalCache(ILocalCache inner) => _inner = inner;

        public int ReadCalls { get; private set; }

        public Task<CacheEntry<T>?> ReadAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            ReadCalls++;

            return _inner.ReadAsync<T>(key, cancellationToken);
        }

        public Task WriteAsync<T>(string key, T value, CancellationToken cancellationToken = default) =>
            _inner.WriteAsync(key, value, cancellationToken);

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) =>
            _inner.RemoveAsync(key, cancellationToken);

        public Task ClearUserDataAsync(CancellationToken cancellationToken = default) =>
            _inner.ClearUserDataAsync(cancellationToken);

        public Task<int> RemoveOlderThanAsync(
            string? keyPrefix,
            TimeSpan maxAge,
            CancellationToken cancellationToken = default) =>
            _inner.RemoveOlderThanAsync(keyPrefix, maxAge, cancellationToken);
    }

    /// <summary>
    /// Подменённое хранилище пары.
    /// </summary>
    private sealed class FakeTokenStore : ITokenStore
    {
        public StoredTokens? Tokens { get; set; }

        public Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Tokens);

        public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
        {
            Tokens = tokens;

            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Tokens = null;

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Подменённый клиент входа: экрану хаба он в этих сценариях не нужен.
    /// </summary>
    private sealed class FakeAuthApi : IAuthApi
    {
        public Task<Guid> RegisterAsync(
            RegisterRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест хаба не регистрирует.");

        public Task RequestPasswordResetAsync(
            string email,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест хаба не просит ссылку сброса.");

        public Task<TokenResponse> LoginAsync(
            string email,
            string password,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест хаба не входит по паролю.");

        public Task<TokenResponse> RefreshAsync(
            string refreshToken,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест хаба не продлевает пару.");

        public Task LogoutAsync(
            string? refreshToken,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    /// <summary>
    /// Подменённый клиент аккаунта: считает чтение профиля и отвечает заданным делегатом.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public int ProfileCalls { get; private set; }

        public Func<Task<MyProfileResponse>> Profile { get; set; } =
            () => Task.FromResult(ProfileOf());

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Хаб читает профиль, а не claims.");

        public Task<MyProfileResponse> GetMyProfileAsync(CancellationToken cancellationToken = default)
        {
            ProfileCalls++;

            return Profile();
        }

        public Task UpdateProfileAsync(
            Guid userId,
            string firstName,
            string lastName,
            string? phoneNumber,
            string? avatarUrl,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null,
            string? telegramUsername = null,
             string? maxUsername = null) =>
            throw new NotSupportedException("Хаб не сохраняет личные данные.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Хаб не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Хаб не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Хаб не отправляет письмо подтверждения.");
    }

    /// <summary>
    /// Подменённый клиент заявки: хаб только читает свою заявку.
    /// </summary>
    private sealed class FakeBarberRequestsApi : IBarberRequestsApi
    {
        public int MineCalls { get; private set; }

        public Func<Task<MyBarberRequestResponse>> Mine { get; set; } =
            () => Task.FromResult(new MyBarberRequestResponse(null));

        public Task<MyBarberRequestResponse> GetMineAsync(CancellationToken cancellationToken = default)
        {
            MineCalls++;

            return Mine();
        }

        public Task<BarberRequestResponse> CreateAsync(
            CreateBarberRequestRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Хаб не создаёт заявку.");
    }

    /// <summary>
    /// Подменённый клиент сводки: хаб читает только число для бейджа.
    /// </summary>
    private sealed class FakeAdminSummaryApi : IAdminSummaryApi
    {
        public int Calls { get; private set; }

        public Func<Task<AdminSummaryResponse>> Summary { get; set; } =
            () => Task.FromResult(SummaryOf());

        public Task<AdminSummaryResponse> GetSummaryAsync(CancellationToken cancellationToken = default)
        {
            Calls++;

            return Summary();
        }
    }

    /// <summary>
    /// Подменённый регистратор push: у хаба без настройки push-строки нет.
    /// </summary>
    private sealed class FakePushRegistrar : IPushRegistrar
    {
        public bool IsConfigured => false;

        public bool IsUserEnabled => true;

        public Task<PushTokenResult> EnsureRegisteredAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(PushTokenResult.Disabled);

        public Task UnregisterAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task HandleTokenChangedAsync(string token, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<PushTokenResult> SetEnabledAsync(
            bool enabled,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(PushTokenResult.Disabled);

        public void OpenSettings()
        {
        }
    }
}
