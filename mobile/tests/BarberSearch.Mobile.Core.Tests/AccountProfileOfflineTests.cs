using System.Net;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Офлайн-чтение экрана «Личные данные»: профиль из кэша, пометка и неизменность записей.
/// </summary>
/// <remarks>
/// Кэш настоящий — <see cref="InMemoryLocalCache"/> под настоящим <see cref="OfflineReader"/>:
/// проверяется связка экрана с ридером, ключ и срок жизни, а не подделка чтения. Офлайн-запись
/// (сохранение и заявка на смену email) остаётся сетевой: при ошибке она не меняет ни кэш, ни
/// показанную форму, ни пометку.
/// </remarks>
public sealed class AccountProfileOfflineTests
{
    private const string AvatarUrl = "https://cdn.example.test/avatar.jpg";
    private const string UserEmail = "mobile-test@barbersearch.test";
    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string LoadFailedText = "Не удалось загрузить профиль.";
    private const string UsernamesRequiredText =
        "Укажите ровно одно из полей: Telegram или Max.";

    /// <summary>
    /// «Сейчас» экрана: срок жизни кэша и год служебных моментов проверяются без ожидания.
    /// </summary>
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Общий ключ профиля текущего пользователя.
    /// </summary>
    private static string ProfileKey => CacheKeys.User(CacheKeys.Me);

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedProfile_ShowsSavedFormWithNotice()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(
            ProfileKey,
            ProfileOf(telegramUsername: "cached_tg", maxUsername: "cached_max"));

        await harness.ViewModel.InitializeAsync();

        // Офлайн с кэшем — обычная форма с последними сохранёнными значениями и пометкой.
        Assert.True(harness.ViewModel.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal("Ева", harness.ViewModel.FirstName);
        Assert.Equal("Клиентова", harness.ViewModel.LastName);
        Assert.Equal("+79000000003", harness.ViewModel.PhoneNumber);
        Assert.Equal("cached_tg", harness.ViewModel.TelegramUsername);
        Assert.Equal("cached_max", harness.ViewModel.MaxUsername);
        Assert.Equal(UserEmail, harness.ViewModel.Email);
        Assert.False(harness.ViewModel.IsDirty);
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
    public async Task InitializeAsync_TransportFailureWithCache_ShowsCachedProfileWithNotice()
    {
        var harness = new Harness();
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf());
        harness.AccountApi.Profile = () => Task.FromException<MyProfileResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync();

        // Платформа считает сеть живой, но запрос не дошёл — ридер отдаёт кэш с пометкой.
        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal("Ева", harness.ViewModel.FirstName);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task InitializeAsync_FreshProfileAfterCachedOne_ClearsNoticeAndUpdatesCache()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf());
        await harness.ViewModel.InitializeAsync();
        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.AccountApi.Profile = () => Task.FromResult(ProfileOf(firstName: "Анна"));

        await harness.ViewModel.InitializeAsync();

        // Свежее чтение заменяет показанное: пометка снимается, а кэш получает новый профиль.
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal("Анна", harness.ViewModel.FirstName);

        var entry = await harness.Cache.ReadAsync<MyProfileResponse>(ProfileKey);
        Assert.NotNull(entry);
        Assert.Equal("Анна", entry!.Value.FirstName);
    }

    [Fact]
    public async Task InitializeAsync_OnlineSuccess_WritesProfileForOfflineAppearance()
    {
        var first = new Harness();
        first.AccountApi.Profile = () => Task.FromResult(ProfileOf(firstName: "Анна"));

        await first.ViewModel.InitializeAsync();

        var entry = await first.Cache.ReadAsync<MyProfileResponse>(ProfileKey);
        Assert.NotNull(entry);
        Assert.Equal("Анна", entry!.Value.FirstName);

        // Следующее появление экрана без сети — новый ViewModel на том же кэше.
        var second = new Harness(online: false, cache: first.Cache, clock: first.Clock);

        await second.ViewModel.InitializeAsync();

        Assert.Equal("Анна", second.ViewModel.FirstName);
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
        Assert.Equal("Ева", harness.ViewModel.FirstName);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.AccountApi.ProfileCalls);
        Assert.Null(await harness.Cache.ReadAsync<MyProfileResponse>(ProfileKey));
    }

    [Fact]
    public async Task SaveAsync_OfflineFailure_KeepsCacheFormAndNotice()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf());
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";
        harness.AccountApi.Update = () => Task.FromException(new HttpRequestException("refused"));

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        // Запись офлайн не ставится в очередь: сегодняшняя ошибка, форма остаётся правкой человека.
        Assert.Equal(NetworkText, harness.ViewModel.FormError);
        Assert.Equal("Анна", harness.ViewModel.FirstName);
        Assert.True(harness.ViewModel.IsDirty);
        Assert.Null(harness.ViewModel.Announcement);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal("Анна", Assert.Single(harness.AccountApi.UpdateRequests).FirstName);

        var entry = await harness.Cache.ReadAsync<MyProfileResponse>(ProfileKey);
        Assert.NotNull(entry);
        Assert.Equal("Ева", entry!.Value.FirstName);
        Assert.Equal("+79000000003", entry.Value.PhoneNumber);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task SaveAsync_OfflineCachedBothUsernames_BlocksBeforeApiCall()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(
            ProfileKey,
            ProfileOf(telegramUsername: "cached_tg", maxUsername: "cached_max"));
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        // Устаревшая пара из кэша не уходит на сервер: форма требует оставить ровно одно имя.
        Assert.Equal(UsernamesRequiredText, harness.ViewModel.UsernamesError);
        Assert.True(harness.ViewModel.HasUsernamesError);
        Assert.Empty(harness.AccountApi.UpdateRequests);
    }

    [Fact]
    public async Task SendEmailChangeAsync_NetworkFailure_KeepsProfileCacheAndNotice()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf());
        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.StartEmailChangeCommand.Execute(null);
        harness.ViewModel.NewEmail = "new@barbersearch.test";
        harness.ViewModel.EmailCurrentPassword = "secret";
        harness.AccountApi.EmailChange = () => Task.FromException(new HttpRequestException("refused"));

        await harness.ViewModel.SendEmailChangeCommand.ExecuteAsync(null);

        // Смена email — сетевая заявка: при сбое текст прежний, форма и кэш не тронуты.
        Assert.Equal(NetworkText, harness.ViewModel.EmailFormError);
        Assert.Equal(UserEmail, harness.ViewModel.Email);
        Assert.Null(harness.ViewModel.EmailAnnouncement);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Single(harness.AccountApi.EmailChangeRequests);

        var entry = await harness.Cache.ReadAsync<MyProfileResponse>(ProfileKey);
        Assert.NotNull(entry);
        Assert.Equal(UserEmail, entry!.Value.Email);
        Assert.Equal(Now, entry.SavedAt);
    }

    private static MyProfileResponse ProfileOf(
        string firstName = "Ева",
        string? phoneNumber = "+79000000003",
        string? telegramUsername = "saved_tg",
        string? maxUsername = null) =>
        new(
            Guid.CreateVersion7(),
            UserEmail,
            firstName,
            "Клиентова",
            phoneNumber,
            AvatarUrl,
            UserRole.Customer,
            null,
            true,
            false,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            null,
            false,
            PhotoModerationStatus.Approved,
            null,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            TelegramUsername: telegramUsername,
            IsTelegramUsernameVerified: false,
            MaxUsername: maxUsername);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Тело сохранения профиля.
    /// </summary>
    private sealed record UpdateRequest(
        Guid UserId,
        string FirstName,
        string LastName,
        string? PhoneNumber,
        string? AvatarUrl,
        string? TelegramUsername,
        string? MaxUsername);

    /// <summary>
    /// Тело заявки на смену email.
    /// </summary>
    private sealed record EmailChangeRequest(string NewEmail, string CurrentPassword);

    /// <summary>
    /// Собранный экран: настоящий ридер поверх кэша в памяти, фальшивый API и своя сессия.
    /// </summary>
    private sealed class Harness
    {
        public Harness(
            bool online = true,
            bool withTokens = true,
            bool useOfflineReader = true,
            InMemoryLocalCache? cache = null,
            FixedTimeProvider? clock = null)
        {
            Clock = clock ?? new FixedTimeProvider(Now);
            Cache = cache ?? new InMemoryLocalCache(Clock);
            Connectivity = new FakeConnectivity { IsOnline = online };

            var reader = new OfflineReader(Cache, Connectivity, Clock);

            Store = new FakeTokenStore
            {
                Tokens = withTokens ? new StoredTokens("access-1", "refresh-1") : null,
            };
            Session = new TokenSession(Store);

            ViewModel = new AccountProfileViewModel(
                AccountApi,
                Session,
                Clock,
                offline: useOfflineReader ? reader : null);
        }

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public FakeConnectivity Connectivity { get; }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FakeAccountApi AccountApi { get; } = new();

        public AccountProfileViewModel ViewModel { get; }
    }

    /// <summary>
    /// «Сейчас» экрана с возможностью сдвинуть время: и срок кэша, и год служебных моментов
    /// проверяются без ожидания реальных часов.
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
    /// Подменённый клиент аккаунта: запоминает тела запросов и позволяет задать отказ.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public int ProfileCalls { get; private set; }

        public Func<Task<MyProfileResponse>> Profile { get; set; } = () => Task.FromResult(ProfileOf());

        public Func<Task> Update { get; set; } = () => Task.CompletedTask;

        public Func<Task> EmailChange { get; set; } = () => Task.CompletedTask;

        public List<UpdateRequest> UpdateRequests { get; } = [];

        public List<EmailChangeRequest> EmailChangeRequests { get; } = [];

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран личных данных не проверяет сессию через /auth/me.");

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
            string? maxUsername = null)
        {
            UpdateRequests.Add(new UpdateRequest(
                userId,
                firstName,
                lastName,
                phoneNumber,
                avatarUrl,
                telegramUsername,
                maxUsername));

            return Update();
        }

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран личных данных не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default)
        {
            EmailChangeRequests.Add(new EmailChangeRequest(newEmail, currentPassword));

            return EmailChange();
        }

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран личных данных не отправляет письмо подтверждения.");
    }

    /// <summary>
    /// Подменённое хранилище пары токенов.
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
