using System.Net;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Auth.Register;
using BarberSearch.Contracts.Notifications.CreateTelegramLink;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Auth;
using BarberSearch.Mobile.Core.Api.Telegram;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Офлайн-чтение экрана «Безопасность»: email и статус подтверждения из кэша и пометка.
/// </summary>
/// <remarks>
/// Кэш настоящий — <see cref="InMemoryLocalCache"/> под настоящим <see cref="OfflineReader"/>:
/// проверяется связка экрана с ридером, ключ и срок жизни, а не подделка чтения. Смена пароля,
/// письмо подтверждения, код и биометрия остаются сетевыми или локальными, как прежде: при
/// ошибке записи они не меняют ни кэш, ни показанное состояние, ни пометку.
/// </remarks>
public sealed class SecurityOfflineTests
{
    private const string UserEmail = "mobile-test@barbersearch.test";
    private const string CurrentPassword = "Mobile-test-1!";
    private const string NewPassword = "Mobile-test-2!";
    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string LoadFailedText = "Не удалось загрузить профиль.";

    /// <summary>
    /// «Сейчас» экрана: срок жизни кэша проверяется без ожидания реальных часов.
    /// </summary>
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Общий ключ профиля текущего пользователя.
    /// </summary>
    private static string ProfileKey => CacheKeys.User(CacheKeys.Me);

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedProfile_ShowsSavedEmailStatusAndNotice()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf(isEmailVerified: false));

        await harness.ViewModel.InitializeAsync();

        // Офлайн с кэшем — обычные карточки с сохранёнными email и статусом и пометкой.
        Assert.True(harness.ViewModel.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal(UserEmail, harness.ViewModel.Email);
        Assert.False(harness.ViewModel.IsEmailVerified);
        Assert.Equal("Адрес не подтверждён.", harness.ViewModel.IsEmailVerifiedText);
        Assert.True(harness.ViewModel.ShowResendButton);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);

        // Сеть не трогалась: ридер отдал сохранённую копию сам.
        Assert.Equal(0, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCachedProfile_ShowsNetworkErrorWithoutRequest()
    {
        var harness = new Harness(online: false);

        await harness.ViewModel.InitializeAsync();

        // Без кэша — сегодняшняя ошибка и сегодняшний повтор, без пометки.
        Assert.True(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(0, harness.AccountApi.ProfileCalls);
        Assert.True(harness.Session.IsAuthenticated);
    }

    [Fact]
    public async Task InitializeAsync_CachedProfileOlderThanTtl_ShowsNetworkError()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf());

        // Личные данные живут месяц: запись старше этого срока — промах.
        harness.Clock.Now = Now.AddDays(31);

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(0, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task InitializeAsync_OnlineUnauthorized_WithCachedProfile_ClearsSession()
    {
        var harness = new Harness();
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf());
        harness.AccountApi.Profile = () => Task.FromException<MyProfileResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.InitializeAsync();

        // 401 кэшем не подменяется: сессия гаснет, как и без кэша.
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);
        Assert.False(harness.ViewModel.IsAuthenticated);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task InitializeAsync_OnlineNotFound_WithCachedProfile_ShowsLoadError()
    {
        var harness = new Harness();
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf());
        harness.AccountApi.Profile = () => Task.FromException<MyProfileResponse>(
            ApiError(HttpStatusCode.NotFound, "user.notFound"));

        await harness.ViewModel.InitializeAsync();

        // Терминальный отказ не заменяется сохранённой копией и показывает прежний текст.
        Assert.True(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.Equal(LoadFailedText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.True(harness.Session.IsAuthenticated);
        Assert.Equal(1, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedProfile_TelegramShowsNetworkError()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf());

        harness.TelegramApi.State = _ =>
            Task.FromException<TelegramLinkState>(new HttpRequestException("offline"));

        await harness.ViewModel.InitializeAsync();

        // Профиль из кэша показывает карточки, а состояние Telegram без сети — свою ошибку:
        // кэша у канала нет, и выдумывать «не подключён» нельзя.
        Assert.True(harness.ViewModel.ShowContent);
        Assert.NotNull(harness.ViewModel.Telegram);
        Assert.True(harness.ViewModel.Telegram!.ShowLoadError);
        Assert.Equal(NetworkText, harness.ViewModel.Telegram.LoadError);
        Assert.False(harness.ViewModel.Telegram.HasLoaded);
    }

    [Fact]
    public async Task InitializeAsync_TransportFailureWithCache_ShowsCachedProfileWithNotice()
    {
        var harness = new Harness();
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf(isEmailVerified: false));
        harness.AccountApi.Profile = () => Task.FromException<MyProfileResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync();

        // Платформа считает сеть живой, но запрос не дошёл — ридер отдаёт кэш с пометкой.
        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal(UserEmail, harness.ViewModel.Email);
        Assert.False(harness.ViewModel.IsEmailVerified);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task InitializeAsync_FreshProfileAfterCachedOne_ClearsNoticeAndUpdatesCache()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf(isEmailVerified: false));
        await harness.ViewModel.InitializeAsync();
        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.AccountApi.Profile = () => Task.FromResult(
            ProfileOf(isEmailVerified: true, email: "new@barbersearch.test"));

        await harness.ViewModel.InitializeAsync();

        // Свежее чтение заменяет показанное: пометка снимается, а кэш получает новый профиль.
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal("new@barbersearch.test", harness.ViewModel.Email);
        Assert.True(harness.ViewModel.IsEmailVerified);

        var entry = await harness.Cache.ReadAsync<MyProfileResponse>(ProfileKey);
        Assert.NotNull(entry);
        Assert.Equal("new@barbersearch.test", entry!.Value.Email);
        Assert.True(entry.Value.IsEmailVerified);
    }

    [Fact]
    public async Task InitializeAsync_OnlineSuccess_WritesProfileForOfflineAppearance()
    {
        var first = new Harness();
        first.AccountApi.Profile = () => Task.FromResult(ProfileOf(isEmailVerified: false));

        await first.ViewModel.InitializeAsync();

        var entry = await first.Cache.ReadAsync<MyProfileResponse>(ProfileKey);
        Assert.NotNull(entry);
        Assert.Equal(UserEmail, entry!.Value.Email);
        Assert.False(entry.Value.IsEmailVerified);

        // Следующее появление экрана без сети — новый ViewModel на том же кэше.
        var second = new Harness(online: false, cache: first.Cache, clock: first.Clock);

        await second.ViewModel.InitializeAsync();

        Assert.Equal(UserEmail, second.ViewModel.Email);
        Assert.False(second.ViewModel.IsEmailVerified);
        Assert.True(second.ViewModel.ShowResendButton);
        Assert.True(second.ViewModel.HasOfflineNotice);
        Assert.Equal(0, second.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_ReadsApiDirectlyWithoutNotice()
    {
        var harness = new Harness(online: false, useOfflineReader: false);

        await harness.ViewModel.InitializeAsync();

        // Без ридера поведение прежнее: экран идёт в API и ничего не пишет в кэш.
        Assert.True(harness.ViewModel.ShowContent);
        Assert.Equal(UserEmail, harness.ViewModel.Email);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.AccountApi.ProfileCalls);
        Assert.Null(await harness.Cache.ReadAsync<MyProfileResponse>(ProfileKey));
    }

    [Fact]
    public async Task ChangePasswordAsync_NetworkFailure_KeepsProfileCacheAndNotice()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf());
        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.OpenPasswordFormCommand.Execute(null);
        harness.ViewModel.CurrentPassword = CurrentPassword;
        harness.ViewModel.NewPassword = NewPassword;
        harness.ViewModel.ConfirmPassword = NewPassword;
        harness.AccountApi.ChangePassword = () => Task.FromException(new HttpRequestException("refused"));

        var outcome = await harness.ViewModel.ChangePasswordAsync();

        // Смена пароля офлайн не ставится в очередь: сегодняшняя ошибка, кэш и показанное те же.
        Assert.Equal(PasswordChangeOutcome.Failed, outcome);
        Assert.Equal(NetworkText, harness.ViewModel.PasswordFormError);
        Assert.Null(harness.ViewModel.PasswordAnnouncement);
        Assert.Equal(NewPassword, harness.ViewModel.NewPassword);
        Assert.Equal(1, harness.AccountApi.ChangePasswordCalls);
        Assert.Equal(0, harness.AuthApi.LoginCalls);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(UserEmail, harness.ViewModel.Email);

        var entry = await harness.Cache.ReadAsync<MyProfileResponse>(ProfileKey);
        Assert.NotNull(entry);
        Assert.Equal(Now, entry!.SavedAt);
        Assert.Equal(UserEmail, entry.Value.Email);
    }

    [Fact]
    public async Task ChangePasswordAsync_Success_ReloginsAndKeepsProfileCache()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf());
        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.OpenPasswordFormCommand.Execute(null);
        harness.ViewModel.CurrentPassword = CurrentPassword;
        harness.ViewModel.NewPassword = NewPassword;
        harness.ViewModel.ConfirmPassword = NewPassword;

        var outcome = await harness.ViewModel.ChangePasswordAsync();

        // Действие осталось прежним: пара заменена повторным входом, профиль экрана не переписан.
        Assert.Equal(PasswordChangeOutcome.Changed, outcome);
        Assert.Equal(UserEmail, harness.AuthApi.LastEmail);
        Assert.Equal(NewPassword, harness.AuthApi.LastPassword);
        Assert.Equal("new-access-token", harness.Session.AccessToken);
        Assert.True(harness.ViewModel.HasOfflineNotice);

        var entry = await harness.Cache.ReadAsync<MyProfileResponse>(ProfileKey);
        Assert.NotNull(entry);
        Assert.Equal(Now, entry!.SavedAt);
        Assert.Equal(UserEmail, entry.Value.Email);
    }

    [Fact]
    public async Task ResendVerificationCommand_NetworkFailure_KeepsProfileCacheAndNotice()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf(isEmailVerified: false));
        await harness.ViewModel.InitializeAsync();
        Assert.True(harness.ViewModel.CanResend);
        harness.AccountApi.Verification = () => Task.FromException(new HttpRequestException("refused"));

        await harness.ViewModel.ResendVerificationCommand.ExecuteAsync(null);

        // Письмо подтверждения — сетевая заявка: при сбое текст прежний, кэш не тронут.
        Assert.Equal(NetworkText, harness.ViewModel.VerificationError);
        Assert.False(harness.ViewModel.HasVerificationNotice);
        Assert.Equal(1, harness.AccountApi.VerificationCalls);
        Assert.False(harness.ViewModel.IsEmailVerified);
        Assert.True(harness.ViewModel.HasOfflineNotice);

        var entry = await harness.Cache.ReadAsync<MyProfileResponse>(ProfileKey);
        Assert.NotNull(entry);
        Assert.Equal(Now, entry!.SavedAt);
        Assert.False(entry.Value.IsEmailVerified);
    }

    [Fact]
    public async Task ApplySignedOutState_AfterCachedProfile_ClearsOfflineNotice()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf());
        await harness.ViewModel.InitializeAsync();
        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.ViewModel.ApplySignedOutState();

        // Вышедший экран не держит пометку о чужих данных.
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
    }

    private static MyProfileResponse ProfileOf(
        bool isEmailVerified = true,
        string email = UserEmail) =>
        new(
            Guid.CreateVersion7(),
            email,
            "Ева",
            "Клиентова",
            "+70000000003",
            null,
            UserRole.Customer,
            null,
            isEmailVerified,
            false,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            null,
            false,
            PhotoModerationStatus.Approved,
            null,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            TelegramUsername: null,
            IsTelegramUsernameVerified: false,
            MaxUsername: null);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Собранный экран: настоящий ридер поверх кэша в памяти, фальшивые клиенты и своя сессия.
    /// </summary>
    private sealed class Harness
    {
        public Harness(
            bool online = true,
            bool useOfflineReader = true,
            bool isEmailVerified = true,
            InMemoryLocalCache? cache = null,
            FixedTimeProvider? clock = null)
        {
            Clock = clock ?? new FixedTimeProvider(Now);
            Cache = cache ?? new InMemoryLocalCache(Clock);
            Connectivity = new FakeConnectivity { IsOnline = online };

            var reader = new OfflineReader(Cache, Connectivity, Clock);

            Store = new FakeTokenStore
            {
                Tokens = new StoredTokens("access-1", "refresh-1"),
            };
            Session = new TokenSession(Store);

            var quickSignInSettings = new FakeQuickSignInSettingsStore();
            var quickSignIn = new QuickSignInService(
                new FakeSealedTokenStore(quickSignInSettings),
                quickSignInSettings,
                Session,
                new FakeSessionKeyProvider());

            AccountApi.Profile = () => Task.FromResult(ProfileOf(isEmailVerified));

            ViewModel = new SecurityViewModel(
                AccountApi,
                AuthApi,
                Session,
                quickSignIn,
                offline: useOfflineReader ? reader : null,
                telegramApi: TelegramApi);
        }

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public FakeConnectivity Connectivity { get; }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FakeAccountApi AccountApi { get; } = new();

        public FakeAuthApi AuthApi { get; } = new();

        public FakeClientTelegramApi TelegramApi { get; } = new();

        public SecurityViewModel ViewModel { get; }
    }

    /// <summary>
    /// Подменённый клиент привязки Telegram: экран только читает состояние.
    /// </summary>
    private sealed class FakeClientTelegramApi : IClientTelegramApi
    {
        public Func<CancellationToken, Task<TelegramLinkState>> State { get; set; } =
            static _ => Task.FromResult(new TelegramLinkState(false, null, true, true));

        public Task<TelegramLinkState> GetStateAsync(CancellationToken cancellationToken = default) =>
            State(cancellationToken);

        public Task<TelegramLinkResponse> CreateLinkAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не проверяет выдачу кода Telegram.");

        public Task UnlinkAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не проверяет отвязку Telegram.");
    }

    /// <summary>
    /// «Сейчас» экрана с возможностью сдвинуть время: срок кэша проверяется без ожидания.
    /// </summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// Сетевая подсказка, которой управляет тест.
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
    /// Подменённый клиент аккаунта: профиль, смена пароля и письмо подтверждения.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public int ProfileCalls { get; private set; }

        public int ChangePasswordCalls { get; private set; }

        public int VerificationCalls { get; private set; }

        public Func<Task<MyProfileResponse>> Profile { get; set; } = () => Task.FromResult(ProfileOf());

        public Func<Task> ChangePassword { get; set; } = () => Task.CompletedTask;

        public Func<Task> Verification { get; set; } = () => Task.CompletedTask;

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не проверяет сессию через /auth/me.");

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
            throw new NotSupportedException("Экран безопасности не сохраняет личные данные.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default)
        {
            ChangePasswordCalls++;

            return ChangePassword();
        }

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default)
        {
            VerificationCalls++;

            return Verification();
        }
    }

    /// <summary>
    /// Подменённый клиент входа: запоминает email и пароль повторного входа.
    /// </summary>
    private sealed class FakeAuthApi : IAuthApi
    {
        public int LoginCalls { get; private set; }

        public string? LastEmail { get; private set; }

        public string? LastPassword { get; private set; }

        public Func<Task<TokenResponse>> Login { get; set; } =
            () => Task.FromResult(new TokenResponse("new-access-token", "Bearer", 900, "new-refresh-token", 1209600));

        public Task<Guid> RegisterAsync(
            RegisterRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не регистрирует.");

        public Task RequestPasswordResetAsync(
            string email,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не просит ссылку сброса.");

        public Task<TokenResponse> LoginAsync(
            string email,
            string password,
            CancellationToken cancellationToken = default)
        {
            LoginCalls++;
            LastEmail = email;
            LastPassword = password;

            return Login();
        }

        public Task<TokenResponse> RefreshAsync(
            string refreshToken,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не продлевает пару.");

        public Task LogoutAsync(string? refreshToken, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не выходит через /auth/logout.");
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
}
