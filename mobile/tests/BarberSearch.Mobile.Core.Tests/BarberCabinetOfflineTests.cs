using System.Net;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Notifications;
using BarberSearch.Contracts.Notifications.CreateTelegramLink;
using BarberSearch.Contracts.Notifications.UpdateNotificationSettings;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Barber;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-режима кабинета мастера: гейт <c>/me</c> и счётчик непрочитанных читаются
/// через локальный кэш, а пометка честно показывает, что показанное состояние взято из кэша.
/// </summary>
/// <remarks>
/// Читатель — настоящий <see cref="OfflineReader"/> над <see cref="InMemoryLocalCache"/>:
/// тест проверяет и состояния ViewModel, и то, что в кэш ложатся нужные ключи. Фейки API
/// только отвечают заданным результатом или ошибкой.
/// </remarks>
public sealed class BarberCabinetOfflineTests
{
    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string MasterEmail = "master@example.com";

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid BarberProfileId = Guid.Parse("9e100000-0000-4000-8000-000000000101");
    private static readonly Guid UserId = Guid.Parse("9e100000-0000-4000-8000-000000000102");

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedGate_OpensCabinetAndShowsNotice()
    {
        using var rig = new Rig();
        rig.Notifications.Unread = _ => Task.FromResult(4);

        var online = rig.CreateViewModel(rig.Reader);
        await online.InitializeAsync();

        Assert.True(online.IsReady);
        Assert.False(online.HasOfflineNotice);

        var meCalls = rig.Account.MeCalls;
        var unreadCalls = rig.Notifications.UnreadCalls;

        rig.Time.Now = Now.AddHours(1);
        rig.Connectivity.IsOnline = false;

        var offline = rig.CreateViewModel(rig.Reader);
        await offline.InitializeAsync();

        Assert.True(offline.IsReady);
        Assert.Equal(BarberProfileId, offline.BarberProfileId);
        Assert.Equal(MasterEmail, offline.DisplayName);
        Assert.Equal(4, offline.UnreadCount);
        Assert.True(offline.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), offline.OfflineNotice);
        Assert.Equal(meCalls, rig.Account.MeCalls);
        Assert.Equal(unreadCalls, rig.Notifications.UnreadCalls);
        Assert.NotNull(await rig.Cache.ReadAsync<MeResponse>(CacheKeys.User(CacheKeys.AuthMe)));
        Assert.NotNull(await rig.Cache.ReadAsync<int>(CacheKeys.User(CacheKeys.BarberNotificationsUnread)));
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCache_ShowsPreviousErrorAndDoesNotCallNetwork()
    {
        using var rig = new Rig(online: false);

        var viewModel = rig.CreateViewModel(rig.Reader);
        await viewModel.InitializeAsync();

        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.False(viewModel.IsReady);
        Assert.False(viewModel.IsSignInRequired);
        Assert.Null(viewModel.BarberProfileId);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(0, rig.Account.MeCalls);
        Assert.Equal(0, rig.Notifications.UnreadCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineGateCachedWithoutCounterCache_KeepsCounterSilentAndShowsGateNotice()
    {
        using var rig = new Rig(online: false);

        await rig.Cache.WriteAsync(CacheKeys.User(CacheKeys.AuthMe), MeOf());

        var viewModel = rig.CreateViewModel(rig.Reader);
        await viewModel.InitializeAsync();

        Assert.True(viewModel.IsReady);
        Assert.Equal(0, viewModel.UnreadCount);
        Assert.False(viewModel.HasUnread);
        Assert.Null(viewModel.ErrorMessage);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Equal(0, rig.Account.MeCalls);
        Assert.Equal(0, rig.Notifications.UnreadCalls);
    }

    [Fact]
    public async Task RefreshUnreadAsync_TransportFailureWithCachedCount_AppliesSavedCountAndNotice()
    {
        using var rig = new Rig();
        rig.Notifications.Unread = _ => Task.FromResult(5);

        var viewModel = rig.CreateViewModel(rig.Reader);
        await viewModel.InitializeAsync();

        rig.Time.Now = Now.AddMinutes(1);
        rig.Notifications.Unread = _ => Task.FromException<int>(new HttpRequestException("offline"));

        await viewModel.RefreshUnreadAsync();

        Assert.True(viewModel.IsReady);
        Assert.Equal(5, viewModel.UnreadCount);
        Assert.True(viewModel.HasUnread);
        Assert.Null(viewModel.ErrorMessage);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);

        rig.Notifications.Unread = _ => Task.FromResult(9);

        await viewModel.RefreshUnreadAsync();

        Assert.Equal(9, viewModel.UnreadCount);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_UnauthorizedWithCache_ClearsSessionAndShowsSignInWithoutNotice()
    {
        using var rig = new Rig();

        var online = rig.CreateViewModel(rig.Reader);
        await online.InitializeAsync();

        rig.Account.Me = _ => Task.FromException<MeResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.session.expired"));

        var second = rig.CreateViewModel(rig.Reader);
        await second.InitializeAsync();

        Assert.False(rig.Session.IsAuthenticated);
        Assert.Null(rig.Store.Tokens);
        Assert.True(second.IsSignInRequired);
        Assert.False(second.IsReady);
        Assert.Null(second.ErrorMessage);
        Assert.False(second.HasOfflineNotice);
        Assert.Null(second.OfflineNotice);
        Assert.Equal(2, rig.Account.MeCalls);
    }

    [Fact]
    public async Task InitializeAsync_ForbiddenWithCachedGate_ShowsForbiddenWithoutNotice()
    {
        using var rig = new Rig();

        var online = rig.CreateViewModel(rig.Reader);
        await online.InitializeAsync();

        rig.Account.Me = _ => Task.FromException<MeResponse>(
            ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        var second = rig.CreateViewModel(rig.Reader);
        await second.InitializeAsync();

        Assert.True(rig.Session.IsAuthenticated);
        Assert.True(second.IsForbidden);
        Assert.False(second.IsReady);
        Assert.Null(second.ErrorMessage);
        Assert.False(second.HasOfflineNotice);
        Assert.Null(second.OfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedCustomerGate_ShowsForbiddenWithNotice()
    {
        using var rig = new Rig(online: false);

        await rig.Cache.WriteAsync(
            CacheKeys.User(CacheKeys.AuthMe),
            MeOf(role: "Customer", email: "client@example.com", hasProfile: false));

        var viewModel = rig.CreateViewModel(rig.Reader);
        await viewModel.InitializeAsync();

        Assert.True(viewModel.IsForbidden);
        Assert.False(viewModel.IsReady);
        Assert.Equal("client@example.com", viewModel.DisplayName);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Equal(0, rig.Account.MeCalls);
        Assert.Equal(0, rig.Notifications.UnreadCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedProfilelessBarber_ShowsOnboardingWithNotice()
    {
        using var rig = new Rig(online: false);

        await rig.Cache.WriteAsync(CacheKeys.User(CacheKeys.AuthMe), MeOf(hasProfile: false));

        var viewModel = rig.CreateViewModel(rig.Reader);
        await viewModel.InitializeAsync();

        Assert.True(viewModel.IsNoProfile);
        Assert.False(viewModel.IsReady);
        Assert.Null(viewModel.BarberProfileId);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Equal(0, rig.Account.MeCalls);
        Assert.Equal(0, rig.Notifications.UnreadCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineGateAndCounterCached_UsesEarliestSavedAt()
    {
        using var rig = new Rig(online: false);

        await rig.Cache.WriteAsync(CacheKeys.User(CacheKeys.AuthMe), MeOf());
        rig.Time.Now = Now.AddHours(2);
        await rig.Cache.WriteAsync(CacheKeys.User(CacheKeys.BarberNotificationsUnread), 7);

        var viewModel = rig.CreateViewModel(rig.Reader);
        await viewModel.InitializeAsync();

        Assert.True(viewModel.IsReady);
        Assert.Equal(7, viewModel.UnreadCount);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_AfterFreshGateRead_ClearsNotice()
    {
        using var rig = new Rig(online: false);

        await rig.Cache.WriteAsync(CacheKeys.User(CacheKeys.AuthMe), MeOf());

        var viewModel = rig.CreateViewModel(rig.Reader);
        await viewModel.InitializeAsync();

        Assert.True(viewModel.HasOfflineNotice);

        rig.Connectivity.IsOnline = true;
        rig.Account.Me = _ => Task.FromResult(MeOf(email: "fresh@example.com"));
        rig.Notifications.Unread = _ => Task.FromResult(0);

        await viewModel.InitializeAsync();

        Assert.True(viewModel.IsReady);
        Assert.Equal("fresh@example.com", viewModel.DisplayName);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_OfflineExpiredGateCache_ShowsPreviousError()
    {
        using var rig = new Rig();

        var online = rig.CreateViewModel(rig.Reader);
        await online.InitializeAsync();

        rig.Time.Now = Now.AddDays(31);
        rig.Connectivity.IsOnline = false;

        var second = rig.CreateViewModel(rig.Reader);
        await second.InitializeAsync();

        Assert.False(second.IsReady);
        Assert.Equal(NetworkText, second.ErrorMessage);
        Assert.False(second.HasOfflineNotice);
        Assert.Null(second.OfflineNotice);
        Assert.Equal(1, rig.Account.MeCalls);
        Assert.Equal(1, rig.Notifications.UnreadCalls);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_CallsApiDirectlyAndSetsNoNotice()
    {
        using var rig = new Rig(online: false);

        var viewModel = rig.CreateViewModel(offline: null);
        await viewModel.InitializeAsync();

        Assert.True(viewModel.IsReady);
        Assert.Equal(BarberProfileId, viewModel.BarberProfileId);
        Assert.Equal(1, rig.Account.MeCalls);
        Assert.Equal(1, rig.Notifications.UnreadCalls);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Null(await rig.Cache.ReadAsync<MeResponse>(CacheKeys.User(CacheKeys.AuthMe)));
    }

    private static MeResponse MeOf(
        string role = "Barber",
        string email = MasterEmail,
        Guid? barberProfileId = null,
        bool hasProfile = true) =>
        new(
            UserId,
            email,
            role,
            hasProfile ? barberProfileId ?? BarberProfileId : null,
            true);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(
            statusCode,
            "Request failed.",
            [errorCode],
            new Dictionary<string, string[]>());

    /// <summary>
    /// Стенд кабинета: сессия, кэш в памяти, настоящий ридер и подменённые клиенты API.
    /// </summary>
    private sealed class Rig : IDisposable
    {
        public Rig(bool online = true)
        {
            Time = new MutableTimeProvider(Now);
            Connectivity = new ToggleConnectivity { IsOnline = online };
            Cache = new InMemoryLocalCache(Time);
            Reader = new OfflineReader(Cache, Connectivity, Time);
            Store.Tokens = new StoredTokens("access-1", "refresh-1");
            Session = new TokenSession(Store);
        }

        public MutableTimeProvider Time { get; }

        public ToggleConnectivity Connectivity { get; }

        public InMemoryLocalCache Cache { get; }

        public OfflineReader Reader { get; }

        public FakeTokenStore Store { get; } = new();

        public TokenSession Session { get; }

        public FakeAccountApi Account { get; } = new();

        public FakeBarberNotificationsApi Notifications { get; } = new();

        /// <summary>
        /// Создаёт кабинет на том же кэше; <paramref name="offline"/> <c>null</c> — без кэша.
        /// </summary>
        /// <param name="offline">Ридер либо <c>null</c> для прежнего прямого пути.</param>
        /// <returns>Собранный кабинет.</returns>
        public BarberCabinetViewModel CreateViewModel(IOfflineReader? offline) =>
            new(Account, Notifications, Session, offline: offline);

        public void Dispose() => Session.Dispose();
    }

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
    private sealed class ToggleConnectivity : IConnectivity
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

    /// <summary>
    /// Подменённый клиент аккаунта: кабинету нужен только <c>/me</c>.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public Func<CancellationToken, Task<MeResponse>> Me { get; set; } =
            static _ => Task.FromResult(BarberCabinetOfflineTests.MeOf());

        public int MeCalls { get; private set; }

        public async Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default)
        {
            MeCalls++;

            return await Me(cancellationToken);
        }

        public Task<MyProfileResponse> GetMyProfileAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Кабинет не читает профиль аккаунта.");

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
            throw new NotSupportedException("Кабинет не правит профиль аккаунта.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Кабинет не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Кабинет не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Кабинет не отправляет письмо подтверждения.");
    }

    /// <summary>
    /// Подменённый счётчик уведомлений: кабинет читает только его.
    /// </summary>
    private sealed class FakeBarberNotificationsApi : IBarberNotificationsApi
    {
        public Func<CancellationToken, Task<int>> Unread { get; set; } = static _ => Task.FromResult(0);

        public int UnreadCalls { get; private set; }

        public async Task<int> GetUnreadCountAsync(CancellationToken cancellationToken = default)
        {
            UnreadCalls++;

            return await Unread(cancellationToken);
        }

        public Task<PagedResponse<BarberNotificationResponse>> GetAsync(
            string? cursor = null,
            int? pageSize = 20,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Кабинет не читает инбокс.");

        public Task MarkReadAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Кабинет не отмечает уведомления.");

        public Task MarkAllReadAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Кабинет не отмечает уведомления.");

        public Task<NotificationSettingsResponse> GetSettingsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Кабинет не читает настройки напоминаний.");

        public Task<NotificationSettingsResponse> UpdateSettingsAsync(
            UpdateNotificationSettingsRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Кабинет не меняет настройки напоминаний.");

        public Task<TelegramLinkResponse> CreateTelegramLinkAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Кабинет не привязывает Telegram.");

        public Task UnlinkTelegramAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Кабинет не отвязывает Telegram.");
    }
}
