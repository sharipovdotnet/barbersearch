using System.Net;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Auth.Register;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Auth;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Push;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Хаб «Профиля» и явный выход в этапе офлайн-синхронизации: строка конфликтов,
/// delta-обновление профиля и очистка канонического слоя владельца.
/// </summary>
/// <remarks>
/// <para>
/// Страница в Core не существует, поэтому подписка на события проверяется через методы
/// ViewModel, которые страница вызывает на UI-потоке. Строка конфликтов считается по
/// <see cref="IOutbox.GetOperationsAsync"/> и обновляется по событию очереди.
/// </para>
/// <para>
/// Выход проверяется двумя путями: подменёнными портами (порядок «очередь → sync → токен»)
/// и настоящим <see cref="OutboxService"/> над хранилищем в памяти — чтобы число
/// неотправленного действительно включало конфликт, а не зависело от фальшивого счётчика.
/// </para>
/// </remarks>
public sealed class ProfileSyncTests
{
    private static readonly Guid OwnerId = Guid.Parse("9ec60000-0000-4000-8000-000000000001");
    private static readonly Guid UserId = Guid.Parse("9ec60000-0000-4000-8000-000000000002");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private static readonly string[] LogoutOrder = new[] { "outbox", "sync", "token" };
    private const string UserEmail = "mobile-test@barbersearch.test";

    [Fact]
    public async Task RefreshConflictCountAsync_NoConflicts_HidesRow()
    {
        using var session = new TokenSession(new FakeTokenStore());
        var outbox = new FakeOutbox();
        outbox.Operations.Add(Operation(OutboxOperationStatus.Pending));
        outbox.Operations.Add(Operation(OutboxOperationStatus.Failed));
        var viewModel = CreateViewModel(session, outbox);

        await viewModel.RefreshConflictCountAsync();

        Assert.Equal(0, viewModel.ConflictCount);
        Assert.False(viewModel.HasConflicts);
    }

    [Fact]
    public async Task RefreshConflictCountAsync_ConflictOperations_ShowsCount()
    {
        using var session = new TokenSession(new FakeTokenStore());
        var outbox = new FakeOutbox();
        outbox.Operations.Add(Operation(OutboxOperationStatus.Conflict));
        outbox.Operations.Add(Operation(OutboxOperationStatus.Conflict));
        outbox.Operations.Add(Operation(OutboxOperationStatus.Pending));
        var viewModel = CreateViewModel(session, outbox);
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        await viewModel.RefreshConflictCountAsync();

        Assert.Equal(2, viewModel.ConflictCount);
        Assert.True(viewModel.HasConflicts);
        Assert.Equal(
            Loc.T("Есть изменения, которые требуют решения ({0})", 2),
            viewModel.ConflictHubText);
        Assert.Contains(nameof(ProfileViewModel.ConflictCount), changed);
        Assert.Contains(nameof(ProfileViewModel.HasConflicts), changed);
        Assert.Contains(nameof(ProfileViewModel.ConflictHubText), changed);
    }

    [Fact]
    public async Task InitializeAsync_ConflictOperations_ShowsRow()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var outbox = new FakeOutbox();
        outbox.Operations.Add(Operation(OutboxOperationStatus.Conflict));
        var viewModel = CreateViewModel(session, outbox);

        await viewModel.InitializeAsync();

        Assert.Equal(1, viewModel.ConflictCount);
        Assert.True(viewModel.HasConflicts);
        Assert.Equal(
            Loc.T("Есть изменения, которые требуют решения ({0})", 1),
            viewModel.ConflictHubText);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_ConflictAppears_RecalculatesCount()
    {
        using var session = new TokenSession(new FakeTokenStore());
        var outbox = new FakeOutbox();
        var viewModel = CreateViewModel(session, outbox);
        await viewModel.RefreshConflictCountAsync();
        Assert.False(viewModel.HasConflicts);

        var conflict = Operation(OutboxOperationStatus.Conflict);
        outbox.Operations.Add(conflict);

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Conflict, conflict));

        Assert.Equal(1, viewModel.ConflictCount);
        Assert.True(viewModel.HasConflicts);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_ConflictResolved_RecalculatesCount()
    {
        using var session = new TokenSession(new FakeTokenStore());
        var outbox = new FakeOutbox();
        var conflict = Operation(OutboxOperationStatus.Conflict);
        outbox.Operations.Add(conflict);
        var viewModel = CreateViewModel(session, outbox);
        await viewModel.RefreshConflictCountAsync();
        Assert.True(viewModel.HasConflicts);

        outbox.Operations.Remove(conflict);

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Deleted, conflict));

        Assert.Equal(0, viewModel.ConflictCount);
        Assert.False(viewModel.HasConflicts);
    }

    [Fact]
    public void OpenConflictsCommand_Execute_RaisesConflictsRequested()
    {
        using var session = new TokenSession(new FakeTokenStore());
        var viewModel = CreateViewModel(session);
        var raised = 0;
        viewModel.ConflictsRequested += (_, _) => raised++;

        viewModel.OpenConflictsCommand.Execute(null);

        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_ProfileChanged_RefreshesHubWithoutDroppingPending()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var accountApi = new FakeAccountApi();
        var outbox = new FakeOutbox { UnsentCountOverride = 2 };
        var viewModel = CreateViewModel(session, outbox, accountApi: accountApi);
        await viewModel.InitializeAsync();
        await viewModel.RefreshUnsentAsync();
        Assert.Equal("Ева Клиентова", viewModel.DisplayName);
        Assert.Equal(2, viewModel.UnsentCount);

        accountApi.Profile = () => Task.FromResult(ProfileOf("Анна"));

        await viewModel.OnSyncAppliedAsync(SyncResource.Profile);

        Assert.Equal("Анна Клиентова", viewModel.DisplayName);
        Assert.Equal("АК", viewModel.Initials);
        Assert.True(viewModel.IsAuthenticated);
        Assert.Equal(2, viewModel.UnsentCount);
        Assert.True(viewModel.HasUnsentChanges);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_OtherResource_DoesNotReloadProfile()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var accountApi = new FakeAccountApi();
        var viewModel = CreateViewModel(session, accountApi: accountApi);
        await viewModel.InitializeAsync();
        var callsBefore = accountApi.ProfileCalls;

        await viewModel.OnSyncAppliedAsync(SyncResource.Bookings);

        Assert.Equal(callsBefore, accountApi.ProfileCalls);
        Assert.Equal("Ева Клиентова", viewModel.DisplayName);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_ProfileReadFails_KeepsDataAndDoesNotThrow()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var accountApi = new FakeAccountApi();
        var viewModel = CreateViewModel(session, accountApi: accountApi);
        await viewModel.InitializeAsync();
        accountApi.Profile = () => Task.FromException<MyProfileResponse>(
            new HttpRequestException("Нет связи."));

        await viewModel.OnSyncAppliedAsync(SyncResource.Profile);

        Assert.True(viewModel.IsAuthenticated);
        Assert.Equal("Ева Клиентова", viewModel.DisplayName);
    }

    [Fact]
    public async Task LogoutAsync_ExplicitLogout_ClearsOutboxThenSyncThenSession()
    {
        var order = new List<string>();
        var store = new FakeTokenStore
        {
            Tokens = new StoredTokens("access-1", "refresh-1"),
            Order = order,
        };
        using var session = new TokenSession(store);
        var outbox = new FakeOutbox { Order = order };
        var cleaner = new FakeSyncCleaner { Order = order };
        var viewModel = CreateViewModel(session, outbox, cleaner: cleaner);
        await session.EnsureLoadedAsync();

        await viewModel.LogoutCommand.ExecuteAsync(null);

        Assert.Equal(LogoutOrder, order);
        Assert.Equal(1, outbox.ClearCalls);
        Assert.Equal(1, cleaner.Calls);
        Assert.False(session.IsAuthenticated);
        Assert.Null(store.Tokens);
    }

    [Fact]
    public async Task LogoutAsync_SyncCleanerFails_StillClearsSession()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var outbox = new FakeOutbox();
        var cleaner = new FakeSyncCleaner { Throws = true };
        var viewModel = CreateViewModel(session, outbox, cleaner: cleaner);
        await session.EnsureLoadedAsync();

        await viewModel.LogoutCommand.ExecuteAsync(null);

        Assert.Equal(1, cleaner.Calls);
        Assert.Equal(1, outbox.ClearCalls);
        Assert.False(session.IsAuthenticated);
        Assert.Null(store.Tokens);
        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task InitializeAsync_UnauthorizedProfile_DoesNotInvokeSyncCleaner()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var outbox = new FakeOutbox();
        var cleaner = new FakeSyncCleaner();
        var accountApi = new FakeAccountApi
        {
            Profile = () => Task.FromException<MyProfileResponse>(
                new BarberSearchApiException(
                    HttpStatusCode.Unauthorized,
                    "Request failed.",
                    ["auth.invalidToken"],
                    new Dictionary<string, string[]>())),
        };
        var viewModel = CreateViewModel(session, outbox, cleaner, accountApi);

        await viewModel.InitializeAsync();
        viewModel.ApplySessionEndedState(isExpired: true);

        Assert.False(session.IsAuthenticated);
        Assert.Equal(0, cleaner.Calls);
        Assert.Equal(0, outbox.ClearCalls);
        Assert.False(viewModel.HasConflicts);
    }

    [Fact]
    public async Task RefreshUnsentAsync_ConflictOperation_CountsAsUnsent()
    {
        var store = new InMemoryOutboxStore();
        var enqueued = await store.EnqueueAsync(
            OwnerId,
            OutboxOperations.UpdateProfile("Анна", "Клиентова", null)
                with { IdempotencyKey = "conflict-key-1" },
            Now);
        await store.ClaimAsync(OwnerId, enqueued.Id, Now);
        var marked = await store.MarkConflictAsync(
            OwnerId,
            enqueued.Id,
            new OutboxConflict(
                "user.update.concurrencyConflict",
                "profile",
                UserId,
                Now,
                false,
                "{}"),
            409,
            "user.update.concurrencyConflict",
            ["user.update.concurrencyConflict"],
            Now);
        Assert.NotNull(marked);

        var outbox = new OutboxService(
            store,
            new FixedOwnerProvider(OwnerId),
            new OutboxEvents(),
            new FakeOutboxSync(),
            TimeProvider.System);
        using var session = new TokenSession(new FakeTokenStore());
        var viewModel = CreateViewModel(session, outbox);

        await viewModel.RefreshUnsentAsync();

        Assert.Equal(1, viewModel.UnsentCount);
        Assert.True(viewModel.HasUnsentChanges);

        await viewModel.RefreshConflictCountAsync();

        Assert.Equal(1, viewModel.ConflictCount);
        Assert.True(viewModel.HasConflicts);
    }

    private static ProfileViewModel CreateViewModel(
        TokenSession session,
        IOutbox? outbox = null,
        ISyncSessionCleaner? cleaner = null,
        IAccountApi? accountApi = null) =>
        new(
            new FakeAuthApi(),
            accountApi ?? new FakeAccountApi(),
            session,
            new FakePushRegistrar(),
            outbox: outbox,
            syncCleaner: cleaner);

    private static OutboxOperation Operation(
        OutboxOperationStatus status,
        OutboxOperationKind kind = OutboxOperationKind.ReviewUpdate) =>
        new(
            Guid.NewGuid(),
            OwnerId,
            kind,
            OutboxEntityKeys.Review(Guid.NewGuid()),
            "{}",
            "key-" + Guid.NewGuid().ToString("N"),
            status,
            0,
            Now,
            Now,
            null,
            null,
            null,
            Array.Empty<string>());

    private static MyProfileResponse ProfileOf(string firstName) =>
        new(
            UserId,
            UserEmail,
            firstName,
            "Клиентова",
            "+70000000003",
            null,
            UserRole.Customer,
            null,
            IsEmailVerified: true,
            IsPhoneVerified: false,
            CreatedAt: Now,
            LastLoginAt: null,
            IsAvatarBlocked: false,
            AvatarModerationStatus: PhotoModerationStatus.Approved,
            AvatarRejectionReason: null,
            UpdatedAt: Now,
            TelegramUsername: null,
            IsTelegramUsernameVerified: false,
            MaxUsername: null);

    /// <summary>
    /// Подменённая очередь: хранит заданные строки и умеет падать на очистке.
    /// </summary>
    private sealed class FakeOutbox : IOutbox
    {
        public List<OutboxOperation> Operations { get; } = [];

        public int? UnsentCountOverride { get; init; }

        public List<string>? Order { get; init; }

        public int ClearCalls { get; private set; }

        public Task<OutboxEnqueueResult> EnqueueAsync(
            OutboxEnqueueRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест хаба не ставит операции.");

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OutboxOperation>>([.. Operations]);

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            OutboxOperationKind kind,
            string? entityKey = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OutboxOperation>>(
                Operations.Where(operation => operation.Kind == kind).ToList());

        public Task<bool> RetryAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест хаба не повторяет операции.");

        public Task<bool> DeleteAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест хаба не удаляет операции.");

        public Task<int> CountUnsentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(UnsentCountOverride ?? Operations.Count);

        public Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default)
        {
            ClearCalls++;
            Order?.Add("outbox");
            Operations.Clear();

            return Task.FromResult(0);
        }
    }

    /// <summary>
    /// Подменённая очистка канонического слоя: считает вызовы и умеет падать.
    /// </summary>
    private sealed class FakeSyncCleaner : ISyncSessionCleaner
    {
        public int Calls { get; private set; }

        public bool Throws { get; init; }

        public List<string>? Order { get; init; }

        public Task ClearCurrentOwnerAsync(CancellationToken ct = default)
        {
            Calls++;
            Order?.Add("sync");

            if (Throws)
            {
                throw new InvalidOperationException("Сбой очистки синхронизации.");
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Владелец очереди, заданный тестом.
    /// </summary>
    private sealed class FixedOwnerProvider(Guid owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<Guid?>(owner);
    }

    /// <summary>
    /// Движок синхронизации, который тесту не нужен: очередь только читается.
    /// </summary>
    private sealed class FakeOutboxSync : IOutboxSync
    {
        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));

        public void RequestSync(OutboxSyncTrigger trigger)
        {
        }
    }

    /// <summary>
    /// Подменённый клиент входа: тест выхода и delta не входит по паролю.
    /// </summary>
    private sealed class FakeAuthApi : IAuthApi
    {
        public Task<Guid> RegisterAsync(
            RegisterRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест не регистрирует.");

        public Task RequestPasswordResetAsync(
            string email,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест не просит ссылку сброса.");

        public Task<TokenResponse> LoginAsync(
            string email,
            string password,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест не входит по паролю.");

        public Task<TokenResponse> RefreshAsync(
            string refreshToken,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест не продлевает пару.");

        public Task LogoutAsync(string? refreshToken, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    /// <summary>
    /// Подменённый клиент аккаунта: профиль отвечает заданным делегатом.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public Func<Task<MyProfileResponse>> Profile { get; set; } =
            () => Task.FromResult(ProfileOf("Ева"));

        public int ProfileCalls { get; private set; }

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест не читает claims.");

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
            throw new NotSupportedException("Тест не сохраняет профиль.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест не подтверждает email.");
    }

    /// <summary>
    /// Подменённый регистратор push: тесту достаточно, что выход не падает.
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

    /// <summary>
    /// Подменённое хранилище пары: записывает очистку токена в общий журнал порядка.
    /// </summary>
    private sealed class FakeTokenStore : ITokenStore
    {
        public StoredTokens? Tokens { get; set; }

        public List<string>? Order { get; init; }

        public Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Tokens);

        public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
        {
            Tokens = tokens;

            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Order?.Add("token");
            Tokens = null;

            return Task.CompletedTask;
        }
    }
}
