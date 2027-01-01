using System.Text.Json;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Delta профиля на экране «Личные данные»: тихое перечитывание, сохранение pending и
/// обновление базовой версии только по серверному ответу.
/// </summary>
public sealed class AccountProfileSyncTests
{
    private const string AvatarUrl = "https://cdn.example.test/avatar.jpg";
    private const string UserEmail = "mobile-test@barbersearch.test";

    private static readonly Guid OwnerId = Guid.Parse("9f000000-0000-4000-8000-0000000000b3");
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Version = new(2026, 11, 18, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task OnSyncAppliedAsync_Profile_RereadsProfileAndUpdatesDisplayedValues()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        var callsBefore = harness.AccountApi.ProfileCalls;

        harness.AccountApi.Profile = () => Task.FromResult(
            ProfileOf(firstName: "Новое", updatedAt: Version.AddHours(1)));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Profile);

        Assert.Equal(callsBefore + 1, harness.AccountApi.ProfileCalls);
        Assert.Equal("Новое", harness.ViewModel.FirstName);
        Assert.False(harness.ViewModel.IsDirty);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_Profile_KeepsPendingOperationAndItsBaseVersion()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";
        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var pending = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        harness.AccountApi.Profile = () => Task.FromResult(
            ProfileOf(firstName: "Сервер", updatedAt: Version.AddHours(2)));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Profile);

        // Ожидающая правка и её базовая версия не сбрасываются событием delta.
        Assert.True(harness.ViewModel.HasPendingOperation);
        Assert.Equal("Анна", harness.ViewModel.FirstName);
        var stored = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        Assert.Equal(pending.Id, stored.Id);
        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(stored.PayloadJson, ApiJson.Options);
        Assert.NotNull(payload);
        Assert.Equal(Version, payload!.ExpectedUpdatedAt);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_Profile_KeepsPendingUsernameChanges()
    {
        var harness = new Harness();
        var enqueued = await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateProfile(
                "Ева",
                "Клиентова",
                "+79000000003",
                telegramUsername: "pending_tg",
                maxUsername: "pending_max"));
        Assert.Equal(OutboxOperationOutcome.Enqueued, enqueued.Outcome);

        await harness.ViewModel.InitializeAsync();
        harness.AccountApi.Profile = () => Task.FromResult(
            ProfileOf(
                firstName: "Сервер",
                updatedAt: Version.AddHours(2),
                telegramUsername: "server_tg",
                maxUsername: "server_max"));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Profile);

        // Событие delta не затирает неподтверждённое намерение формы.
        Assert.Equal("pending_tg", harness.ViewModel.TelegramUsername);
        Assert.Equal("pending_max", harness.ViewModel.MaxUsername);

        var stored = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(stored.PayloadJson, ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal("pending_tg", payload!.TelegramUsername);
        Assert.Equal("pending_max", payload.MaxUsername);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_Profile_UpdatesBaseVersionOnlyFromServerResponse()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        var newVersion = Version.AddHours(3);

        harness.AccountApi.Profile = () => Task.FromResult(
            ProfileOf(firstName: "Ева", updatedAt: newVersion));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Profile);

        harness.ViewModel.FirstName = "Анна";
        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(operation.PayloadJson, ApiJson.Options);
        Assert.NotNull(payload);
        Assert.Equal(newVersion, payload!.ExpectedUpdatedAt);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_Profile_WithDirtyForm_KeepsBaselineVersion()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Черновик";

        harness.AccountApi.Profile = () => Task.FromResult(
            ProfileOf(firstName: "Сервер", updatedAt: Version.AddHours(5)));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Profile);

        // Правка человека не затирается, а база остаётся той, которую он видел: иначе
        // сохранение прошло бы поверх невидимого серверного изменения без конфликта.
        Assert.Equal("Черновик", harness.ViewModel.FirstName);
        Assert.True(harness.ViewModel.IsDirty);

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(operation.PayloadJson, ApiJson.Options);
        Assert.NotNull(payload);
        Assert.Equal(Version, payload!.ExpectedUpdatedAt);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_Profile_ReadFailure_KeepsCurrentData()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        var callsBefore = harness.AccountApi.ProfileCalls;

        harness.AccountApi.Profile = () => Task.FromException<MyProfileResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Profile);

        Assert.Equal(callsBefore + 1, harness.AccountApi.ProfileCalls);
        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal("Ева", harness.ViewModel.FirstName);
        Assert.Null(harness.ViewModel.ProfileError);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_Profile_CachedFallback_DoesNotReplaceServerData()
    {
        var harness = new Harness(withOfflineReader: true);
        await harness.ViewModel.InitializeAsync();

        // В кэше лежит другой снимок этапа 1: событие delta не должно подменять им
        // показанный серверный ответ и его версию.
        await harness.Cache.WriteAsync(
            CacheKeys.User(CacheKeys.Me),
            ProfileOf(firstName: "Кэш", updatedAt: Version.AddHours(4)));
        harness.AccountApi.Profile = () => Task.FromException<MyProfileResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Profile);

        Assert.Equal("Ева", harness.ViewModel.FirstName);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.False(harness.ViewModel.ShowError);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_OtherResource_DoesNotReadProfile()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        var callsBefore = harness.AccountApi.ProfileCalls;

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings);
        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Favorites);
        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Reviews);
        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        Assert.Equal(callsBefore, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_ProfileWhileReadRunning_UsesOneDeferredPass()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        var callsBefore = harness.AccountApi.ProfileCalls;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<MyProfileResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        harness.AccountApi.Profile = () =>
        {
            entered.TrySetResult();

            return release.Task;
        };

        var first = harness.ViewModel.OnSyncAppliedAsync(SyncResource.Profile);
        await entered.Task;

        var second = harness.ViewModel.OnSyncAppliedAsync(SyncResource.Profile);
        await second;

        // Второе событие не запускает параллельное чтение: оно только ставит отложенный проход.
        Assert.Equal(callsBefore + 1, harness.AccountApi.ProfileCalls);

        release.SetResult(ProfileOf(firstName: "Ева", updatedAt: Version.AddHours(1)));
        await first;

        Assert.Equal(callsBefore + 2, harness.AccountApi.ProfileCalls);
        Assert.False(harness.ViewModel.IsDirty);
    }

    [Fact]
    public async Task SaveAsync_WithOutbox_SendsVersionFromServerProfile()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(operation.PayloadJson, ApiJson.Options);
        Assert.NotNull(payload);
        Assert.Equal(Version, payload!.ExpectedUpdatedAt);
    }

    [Fact]
    public async Task SaveAsync_OldSnapshotWithoutUpdatedAt_UsesNullVersion()
    {
        var harness = new Harness();
        harness.AccountApi.Profile = () => Task.FromResult(ProfileOf(updatedAt: default(DateTimeOffset)));
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(operation.PayloadJson, ApiJson.Options);
        Assert.NotNull(payload);
        Assert.Null(payload!.ExpectedUpdatedAt);
        Assert.DoesNotContain("0001-01-01", operation.PayloadJson, StringComparison.Ordinal);
    }

    private static MyProfileResponse ProfileOf(
        string firstName = "Ева",
        DateTimeOffset? updatedAt = null,
        string? telegramUsername = "saved_tg",
        string? maxUsername = null) =>
        new(
            OwnerId,
            UserEmail,
            firstName,
            "Клиентова",
            "+79000000003",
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
            updatedAt ?? Version,
            TelegramUsername: telegramUsername,
            IsTelegramUsernameVerified: false,
            MaxUsername: maxUsername);

    /// <summary>
    /// Собранный экран: сессия с парой, настоящий outbox в памяти и фальшивый API.
    /// </summary>
    private sealed class Harness
    {
        public Harness(bool withOfflineReader = false)
        {
            Clock = new FixedTimeProvider(Now);
            Cache = new InMemoryLocalCache(Clock);
            Connectivity = new FakeConnectivity();
            Store = new InMemoryOutboxStore();
            Events = new OutboxEvents();
            Sync = new FakeSync();
            Outbox = new OutboxService(
                Store,
                new FixedOwnerProvider(OwnerId),
                Events,
                Sync,
                Clock);

            TokenStore = new FakeTokenStore
            {
                Tokens = new StoredTokens("access-1", "refresh-1"),
            };
            Session = new TokenSession(TokenStore);

            var reader = withOfflineReader
                ? new OfflineReader(Cache, Connectivity, Clock)
                : null;

            ViewModel = new AccountProfileViewModel(
                AccountApi,
                Session,
                Clock,
                offline: reader,
                outbox: Outbox,
                outboxSync: Sync);
        }

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public FakeConnectivity Connectivity { get; }

        public InMemoryOutboxStore Store { get; }

        public OutboxEvents Events { get; }

        public FakeSync Sync { get; }

        public OutboxService Outbox { get; }

        public FakeTokenStore TokenStore { get; }

        public TokenSession Session { get; }

        public FakeAccountApi AccountApi { get; } = new();

        public AccountProfileViewModel ViewModel { get; }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FixedOwnerProvider(Guid? ownerId) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ownerId);
    }

    private sealed class FakeSync : IOutboxSync
    {
        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));

        public void RequestSync(OutboxSyncTrigger trigger)
        {
        }
    }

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

    private sealed class FakeAccountApi : IAccountApi
    {
        public int ProfileCalls { get; private set; }

        public Func<Task<MyProfileResponse>> Profile { get; set; } =
            () => Task.FromResult(ProfileOf());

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
             string? maxUsername = null) =>
            Task.CompletedTask;

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран личных данных не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран личных данных не отправляет письмо подтверждения.");
    }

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
