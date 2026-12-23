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
using BarberSearch.Mobile.Core.Media;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Push;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Этап 4 на вкладке «Профиль»: строка «Офлайн-режим», предупреждение о недоступных локальных
/// данных, конфликты брони в общем счётчике и очистка новых данных при явном выходе.
/// </summary>
/// <remarks>
/// <para>
/// Проверяется поведение ViewModel'и без MAUI: навигация — событием, поэтому страница не нужна.
/// Диалог подтверждения выхода и сброса живёт на странице; здесь проверяется то, что от него
/// зависит, — очистка не запускается сама по себе, а 401 её не вызывает.
/// </para>
/// <para>
/// Очередь и квитанции проверяются то фейками, то настоящим <see cref="OutboxService"/> над
/// хранилищем в памяти: так «чистится только текущий владелец» доказывается поведением, а
/// не счётчиком вызовов фальшивого порта. Ключ и публичные слоты при выходе не трогаются.
/// </para>
/// </remarks>
public sealed class ProfileStage4OfflineTests
{
    private static readonly string[] ExpectedLogoutOrder =
        ["outbox", "sync", "usercache", "media", "background", "token"];

    private static readonly Guid OwnerId = Guid.Parse("9eb40000-0000-4000-8000-000000000001");
    private static readonly Guid OtherOwnerId = Guid.Parse("9eb40000-0000-4000-8000-000000000002");
    private static readonly Guid BarberId = Guid.Parse("9eb40000-0000-4000-8000-0000000000b1");
    private static readonly Guid SalonId = Guid.Parse("9eb40000-0000-4000-8000-0000000000a1");
    private static readonly Guid ServiceId = Guid.Parse("9eb40000-0000-4000-8000-0000000000c1");
    private static readonly Guid BookingId = Guid.Parse("9eb40000-0000-4000-8000-0000000000d1");
    private static readonly DateOnly SlotDate = new(2026, 12, 24);
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private const string UserEmail = "mobile-test@barbersearch.test";
    private const string LocalDataWarning = "Локальные данные недоступны. Офлайн-режим отключён.";
    private const string Key = "offline-key";

    [Fact]
    public async Task OpenOfflineStatusCommand_SignedIn_RaisesNavigationRequest()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var viewModel = CreateViewModel(session);
        var raised = 0;
        viewModel.OfflineStatusRequested += (_, _) => raised++;

        Assert.False(viewModel.IsOfflineModeAvailable);

        await viewModel.InitializeAsync();

        Assert.True(viewModel.IsOfflineModeAvailable);

        viewModel.OpenOfflineStatusCommand.Execute(null);

        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task InitializeAsync_LocalDataUnavailable_ShowsWarning()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var initializer = new FakeLocalDataInitializer { State = LocalDataState.KeyMissing };
        var viewModel = CreateViewModel(session, localData: initializer);
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        await viewModel.InitializeAsync();

        Assert.True(viewModel.IsOfflineModeAvailable);
        Assert.True(viewModel.IsLocalDataUnavailable);
        Assert.Equal(Loc.T(LocalDataWarning), viewModel.LocalDataWarningText);
        Assert.Contains(nameof(ProfileViewModel.IsLocalDataUnavailable), changed);

        initializer.State = LocalDataState.Ready;
        viewModel.RefreshLocalDataState();

        Assert.False(viewModel.IsLocalDataUnavailable);
    }

    [Fact]
    public async Task InitializeAsync_LocalDataReady_HidesWarning()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var viewModel = CreateViewModel(
            session,
            localData: new FakeLocalDataInitializer { State = LocalDataState.Ready });

        await viewModel.InitializeAsync();

        Assert.True(viewModel.IsOfflineModeAvailable);
        Assert.False(viewModel.IsLocalDataUnavailable);
    }

    [Fact]
    public async Task InitializeAsync_WithoutLocalDataInitializer_HidesWarning()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var viewModel = CreateViewModel(session);

        await viewModel.InitializeAsync();

        Assert.False(viewModel.IsLocalDataUnavailable);
    }

    [Fact]
    public async Task RefreshConflictCountAsync_BookingConflicts_CountsAllKinds()
    {
        using var session = new TokenSession(new FakeTokenStore());
        var outbox = new FakeOutbox();
        outbox.Operations.Add(Operation(OutboxOperationStatus.Conflict, OutboxOperationKind.CreateBooking));
        outbox.Operations.Add(Operation(OutboxOperationStatus.Conflict, OutboxOperationKind.RescheduleBooking));
        outbox.Operations.Add(Operation(OutboxOperationStatus.Pending, OutboxOperationKind.BookingCancel));
        outbox.Operations.Add(Operation(OutboxOperationStatus.Conflict, OutboxOperationKind.ReviewUpdate));
        var viewModel = CreateViewModel(session, outbox: outbox);

        await viewModel.RefreshConflictCountAsync();

        Assert.Equal(3, viewModel.ConflictCount);
        Assert.True(viewModel.HasConflicts);
        Assert.Equal(
            Loc.T("Есть изменения, которые требуют решения ({0})", 3),
            viewModel.ConflictHubText);
    }

    [Fact]
    public void OpenConflictsCommand_Invoked_RaisesConflictsRequested()
    {
        using var session = new TokenSession(new FakeTokenStore());
        var viewModel = CreateViewModel(session);
        var raised = 0;
        viewModel.ConflictsRequested += (_, _) => raised++;

        viewModel.OpenConflictsCommand.Execute(null);

        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task RefreshUnsentAsync_BookingOperations_CountsThemForLogoutGuard()
    {
        using var session = new TokenSession(new FakeTokenStore());
        var outbox = new FakeOutbox();
        outbox.Operations.Add(Operation(OutboxOperationStatus.Conflict, OutboxOperationKind.CreateBooking));
        outbox.Operations.Add(Operation(OutboxOperationStatus.Pending, OutboxOperationKind.RescheduleBooking));
        var viewModel = CreateViewModel(session, outbox: outbox);

        await viewModel.RefreshUnsentAsync();

        Assert.Equal(2, viewModel.UnsentCount);
        Assert.True(viewModel.HasUnsentChanges);
    }

    [Fact]
    public async Task LogoutAsync_ExplicitLogout_ClearsOwnerDataAndMediaBeforeSession()
    {
        var order = new List<string>();
        var store = new FakeTokenStore
        {
            Tokens = new StoredTokens("access-1", "refresh-1"),
            Order = order,
        };
        using var session = new TokenSession(store);
        var cache = new InMemoryLocalCache();
        var publicSlotKey = CacheKeys.Public(
            CacheKeys.BarberSlots(BarberId, SalonId, null, SlotDate));
        var userSlotKey = CacheKeys.User(CacheKeys.RescheduleSlots(BookingId, SlotDate));
        var userMeKey = CacheKeys.User(CacheKeys.Me);
        await cache.WriteAsync(publicSlotKey, "public-slot");
        await cache.WriteAsync(userSlotKey, "user-slot");
        await cache.WriteAsync(userMeKey, "user-me");
        var keyStore = new InMemoryLocalDataKeyStore(Key);
        var mediaCache = new FakeMediaCache { Order = order };
        var backgroundSync = new FakeBackgroundSyncScheduler { Order = order };
        var outbox = new FakeOutbox { Order = order };
        var syncCleaner = new FakeSyncCleaner { Order = order };
        var sessionCleaner = new RecordingSessionCleaner(
            new SessionCacheCleaner(cache),
            order);
        var viewModel = CreateViewModel(
            session,
            outbox: outbox,
            syncCleaner: syncCleaner,
            mediaCache: mediaCache,
            sessionCleaner: sessionCleaner,
            backgroundSync: backgroundSync);
        await session.EnsureLoadedAsync();

        await viewModel.LogoutCommand.ExecuteAsync(null);

        Assert.Equal(ExpectedLogoutOrder, order);
        Assert.Equal(1, outbox.ClearCalls);
        Assert.Equal(1, syncCleaner.Calls);
        Assert.Equal(1, mediaCache.ClearCalls);
        Assert.Equal(1, backgroundSync.CancelCalls);
        Assert.False(session.IsAuthenticated);
        Assert.Null(store.Tokens);
        Assert.Null(await cache.ReadAsync<string>(userSlotKey));
        Assert.Null(await cache.ReadAsync<string>(userMeKey));
        var publicSlot = await cache.ReadAsync<string>(publicSlotKey);
        Assert.NotNull(publicSlot);
        Assert.Equal("public-slot", publicSlot!.Value);
        Assert.Equal(Key, await keyStore.TryReadAsync());
        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task LogoutAsync_ExplicitLogout_RemovesOwnerOutboxAndReceiptsButKeepsOtherOwner()
    {
        var store = new InMemoryOutboxStore();
        var owner = new FixedOwnerProvider(OwnerId);
        var outbox = new OutboxService(
            store,
            owner,
            new OutboxEvents(),
            new NoopSync(),
            TimeProvider.System);

        var own = await store.EnqueueAsync(
            OwnerId,
            OutboxOperations.CreateBooking(
                BarberId,
                ServiceId,
                null,
                SalonId,
                SlotDate,
                Now.AddDays(1),
                null,
                1500m) with { IdempotencyKey = "owner-booking-key" },
            Now);
        Assert.NotNull(await store.CompleteWithReceiptAsync(
            OwnerId,
            own.Id,
            own.Kind,
            own.EntityKey,
            Guid.CreateVersion7(),
            Now));

        var other = await store.EnqueueAsync(
            OtherOwnerId,
            OutboxOperations.CreateBooking(
                BarberId,
                ServiceId,
                null,
                SalonId,
                SlotDate,
                Now.AddDays(1),
                null,
                1500m) with { IdempotencyKey = "other-booking-key" },
            Now);
        Assert.NotNull(await store.CompleteWithReceiptAsync(
            OtherOwnerId,
            other.Id,
            other.Kind,
            other.EntityKey,
            Guid.CreateVersion7(),
            Now));

        await store.EnqueueAsync(
            OwnerId,
            OutboxOperations.SetFavorite(BarberId, true) with { IdempotencyKey = "owner-pending-key" },
            Now);
        await store.EnqueueAsync(
            OtherOwnerId,
            OutboxOperations.SetFavorite(BarberId, true) with { IdempotencyKey = "other-pending-key" },
            Now);

        var tokenStore = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(tokenStore);
        var viewModel = CreateViewModel(session, outbox: outbox);
        await session.EnsureLoadedAsync();

        await viewModel.LogoutCommand.ExecuteAsync(null);

        Assert.Empty(await store.GetReceiptsAsync(OwnerId));
        Assert.Single(await store.GetReceiptsAsync(OtherOwnerId));
        Assert.Equal(0, await store.CountUnsentAsync(OwnerId));
        Assert.Equal(1, await store.CountUnsentAsync(OtherOwnerId));
        Assert.False(session.IsAuthenticated);
        Assert.Null(tokenStore.Tokens);
    }

    [Fact]
    public async Task LogoutAsync_CleanupFailure_StillClearsSession()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var outbox = new FakeOutbox { ClearThrows = true };
        var syncCleaner = new FakeSyncCleaner { Throws = true };
        var sessionCleaner = new FakeSessionCleaner { Throws = true };
        var mediaCache = new FakeMediaCache { Throws = true };
        var backgroundSync = new FakeBackgroundSyncScheduler { Throws = true };
        var viewModel = CreateViewModel(
            session,
            outbox: outbox,
            syncCleaner: syncCleaner,
            mediaCache: mediaCache,
            sessionCleaner: sessionCleaner,
            backgroundSync: backgroundSync);
        await session.EnsureLoadedAsync();

        await viewModel.LogoutCommand.ExecuteAsync(null);

        Assert.Equal(1, outbox.ClearCalls);
        Assert.Equal(1, syncCleaner.Calls);
        Assert.Equal(1, sessionCleaner.Calls);
        Assert.Equal(1, mediaCache.ClearCalls);
        Assert.Equal(1, backgroundSync.CancelCalls);
        Assert.False(session.IsAuthenticated);
        Assert.Null(store.Tokens);
        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_KeepsOutboxReceiptsSyncAndMedia()
    {
        var store = new InMemoryOutboxStore();
        var outbox = new OutboxService(
            store,
            new FixedOwnerProvider(OwnerId),
            new OutboxEvents(),
            new NoopSync(),
            TimeProvider.System);
        var booking = await store.EnqueueAsync(
            OwnerId,
            OutboxOperations.CreateBooking(
                BarberId,
                ServiceId,
                null,
                SalonId,
                SlotDate,
                Now.AddDays(1),
                null,
                1500m) with { IdempotencyKey = "owner-booking-key" },
            Now);
        Assert.NotNull(await store.CompleteWithReceiptAsync(
            OwnerId,
            booking.Id,
            booking.Kind,
            booking.EntityKey,
            Guid.CreateVersion7(),
            Now));
        await store.EnqueueAsync(
            OwnerId,
            OutboxOperations.SetFavorite(BarberId, true) with { IdempotencyKey = "owner-pending-key" },
            Now);

        var tokenStore = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        var cache = new InMemoryLocalCache();
        var publicSlotKey = CacheKeys.Public(
            CacheKeys.BarberSlots(BarberId, SalonId, null, SlotDate));
        var userSlotKey = CacheKeys.User(CacheKeys.RescheduleSlots(BookingId, SlotDate));
        var userMeKey = CacheKeys.User(CacheKeys.Me);
        await cache.WriteAsync(publicSlotKey, "public-slot");
        await cache.WriteAsync(userSlotKey, "user-slot");
        await cache.WriteAsync(userMeKey, "user-me");
        var keyStore = new InMemoryLocalDataKeyStore(Key);
        using var session = new TokenSession(tokenStore, new SessionCacheCleaner(cache));
        var sessionEnded = 0;
        session.SessionEnded += (_, _) => sessionEnded++;
        var mediaCache = new FakeMediaCache();
        var syncCleaner = new FakeSyncCleaner();
        var backgroundSync = new FakeBackgroundSyncScheduler();
        var accountApi = new FakeAccountApi
        {
            Profile = () => Task.FromException<MyProfileResponse>(
                new BarberSearchApiException(
                    HttpStatusCode.Unauthorized,
                    "Request failed.",
                    ["auth.invalidToken"],
                    new Dictionary<string, string[]>())),
        };
        var viewModel = CreateViewModel(
            session,
            outbox: outbox,
            syncCleaner: syncCleaner,
            accountApi: accountApi,
            mediaCache: mediaCache,
            backgroundSync: backgroundSync);

        await viewModel.InitializeAsync();

        Assert.False(session.IsAuthenticated);
        Assert.Null(tokenStore.Tokens);
        Assert.Equal(1, sessionEnded);
        Assert.Equal(1, await store.CountUnsentAsync(OwnerId));
        Assert.Single(await store.GetReceiptsAsync(OwnerId));
        Assert.Equal(0, syncCleaner.Calls);
        Assert.Equal(0, mediaCache.ClearCalls);
        Assert.Equal(0, backgroundSync.CancelCalls);
        Assert.False(viewModel.IsAuthenticated);
        Assert.Null(await cache.ReadAsync<string>(userSlotKey));
        Assert.Null(await cache.ReadAsync<string>(userMeKey));
        Assert.NotNull(await cache.ReadAsync<string>(publicSlotKey));
        Assert.Equal(Key, await keyStore.TryReadAsync());
    }

    private static ProfileViewModel CreateViewModel(
        TokenSession session,
        IOutbox? outbox = null,
        ISyncSessionCleaner? syncCleaner = null,
        IAccountApi? accountApi = null,
        ILocalDataInitializer? localData = null,
        IMediaCache? mediaCache = null,
        ISessionDataCleaner? sessionCleaner = null,
        IBackgroundSyncScheduler? backgroundSync = null) =>
        new(
            new FakeAuthApi(),
            accountApi ?? new FakeAccountApi(),
            session,
            new FakePushRegistrar(),
            FastRetry(),
            null,
            FastRetry(),
            null,
            null,
            null,
            null,
            null,
            outbox,
            syncCleaner,
            localData,
            mediaCache,
            sessionCleaner,
            backgroundSync);

    private static AutoRetryLoop FastRetry() =>
        new(
            static (_, _) => Task.CompletedTask,
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    private static OutboxOperation Operation(
        OutboxOperationStatus status,
        OutboxOperationKind kind = OutboxOperationKind.ReviewUpdate) =>
        new(
            Guid.NewGuid(),
            OwnerId,
            kind,
            kind is OutboxOperationKind.CreateBooking or OutboxOperationKind.RescheduleBooking
                ? OutboxEntityKeys.BookingDraft(Guid.NewGuid())
                : OutboxEntityKeys.Review(Guid.NewGuid()),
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

    private static MyProfileResponse ProfileOf() =>
        new(
            Guid.CreateVersion7(),
            UserEmail,
            "Ева",
            "Клиентова",
            "+70000000003",
            "https://cdn.example.test/avatar.jpg",
            UserRole.Customer,
            null,
            true,
            false,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 1, 12, 30, 0, TimeSpan.Zero),
            false,
            PhotoModerationStatus.Approved,
            null,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero));

    /// <summary>
    /// Подменённая очередь: хранит заданные строки и умеет падать на очистке.
    /// </summary>
    private sealed class FakeOutbox : IOutbox
    {
        public List<OutboxOperation> Operations { get; } = [];

        public List<string>? Order { get; init; }

        public bool ClearThrows { get; init; }

        public int ClearCalls { get; private set; }

        public Task<OutboxEnqueueResult> EnqueueAsync(
            OutboxEnqueueRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест профиля не ставит операции.");

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OutboxOperation>>([.. Operations]);

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            OutboxOperationKind kind,
            string? entityKey = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OutboxOperation>>(
                Operations
                    .Where(operation => operation.Kind == kind
                        && (entityKey is null || operation.EntityKey == entityKey))
                    .ToList());

        public Task<bool> RetryAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест профиля не повторяет операции.");

        public Task<bool> DeleteAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест профиля не удаляет операции.");

        public Task<int> CountUnsentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Operations.Count);

        public Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default)
        {
            ClearCalls++;
            Order?.Add("outbox");

            if (ClearThrows)
            {
                throw new InvalidOperationException("Сбой хранилища очереди.");
            }

            var count = Operations.Count;
            Operations.Clear();

            return Task.FromResult(count);
        }
    }

    /// <summary>
    /// Подменённая очистка sync: считает вызовы и умеет падать.
    /// </summary>
    private sealed class FakeSyncCleaner : ISyncSessionCleaner
    {
        public List<string>? Order { get; init; }

        public bool Throws { get; init; }

        public int Calls { get; private set; }

        public Task ClearCurrentOwnerAsync(CancellationToken ct = default)
        {
            Calls++;
            Order?.Add("sync");

            if (Throws)
            {
                throw new InvalidOperationException("Сбой очистки sync.");
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Подменённая очистка пользовательского кэша: считает вызовы и умеет падать.
    /// </summary>
    private sealed class FakeSessionCleaner : ISessionDataCleaner
    {
        public List<string>? Order { get; init; }

        public bool Throws { get; init; }

        public int Calls { get; private set; }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            Order?.Add("usercache");

            if (Throws)
            {
                throw new InvalidOperationException("Сбой очистки пользовательского кэша.");
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Настоящая очистка пользовательского кэша с записью порядка вызова.
    /// </summary>
    private sealed class RecordingSessionCleaner(
        ISessionDataCleaner inner,
        List<string>? order) : ISessionDataCleaner
    {
        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            order?.Add("usercache");

            return inner.ClearAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Подменённый медиа-кэш: считает очистки и умеет падать.
    /// </summary>
    private sealed class FakeMediaCache : IMediaCache
    {
        public List<string>? Order { get; init; }

        public bool Throws { get; init; }

        public int ClearCalls { get; private set; }

        public Task<MediaCacheEntry?> GetAsync(string url, CancellationToken ct = default) =>
            throw new NotSupportedException("Тест профиля не читает медиа.");

        public Task PrefetchAsync(IReadOnlyList<string> urls, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task InvalidateAsync(string url, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<MediaCacheStats> GetStatsAsync(CancellationToken ct = default) =>
            Task.FromResult(new MediaCacheStats(0, 0, 0, 0, 0, 0));

        public Task ClearAsync(CancellationToken ct = default)
        {
            ClearCalls++;
            Order?.Add("media");

            if (Throws)
            {
                throw new InvalidOperationException("Сбой очистки медиа-кэша.");
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Подменённый планировщик фоновой синхронизации: считает отмены и умеет падать.
    /// </summary>
    private sealed class FakeBackgroundSyncScheduler : IBackgroundSyncScheduler
    {
        public List<string>? Order { get; init; }

        public bool Throws { get; init; }

        public int CancelCalls { get; private set; }

        public Task EnsurePeriodicAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RequestImmediateAsync(
            BackgroundSyncReason reason,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task CancelAsync(CancellationToken cancellationToken = default)
        {
            CancelCalls++;
            Order?.Add("background");

            if (Throws)
            {
                throw new InvalidOperationException("Сбой отмены фоновой работы.");
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Подменённый инициализатор локальных баз: отдаёт заданное состояние.
    /// </summary>
    private sealed class FakeLocalDataInitializer : ILocalDataInitializer
    {
        public LocalDataState State { get; set; } = LocalDataState.Ready;

        public Task<LocalDataState> InitializeAsync(CancellationToken ct = default) =>
            Task.FromResult(State);
    }

    /// <summary>
    /// Подменённое хранилище пары с записью очистки в общий порядок.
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

    /// <summary>
    /// Подменённый клиент входа: тесту нужен только отзыв пары при выходе.
    /// </summary>
    private sealed class FakeAuthApi : IAuthApi
    {
        public Task<Guid> RegisterAsync(
            RegisterRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест профиля не регистрирует.");

        public Task RequestPasswordResetAsync(
            string email,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест профиля не просит ссылку сброса.");

        public Task<TokenResponse> LoginAsync(
            string email,
            string password,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест профиля не входит по паролю.");

        public Task<TokenResponse> RefreshAsync(
            string refreshToken,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест профиля не продлевает пару.");

        public Task LogoutAsync(string? refreshToken, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    /// <summary>
    /// Подменённый клиент аккаунта: профиль отвечает заданным делегатом.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public Func<Task<MyProfileResponse>> Profile { get; set; } =
            () => Task.FromResult(ProfileOf());

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест профиля не читает claims.");

        public Task<MyProfileResponse> GetMyProfileAsync(CancellationToken cancellationToken = default) =>
            Profile();

        public Task UpdateProfileAsync(
            Guid userId,
            string firstName,
            string lastName,
            string? phoneNumber,
            string? avatarUrl,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException("Тест профиля не сохраняет профиль.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест профиля не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест профиля не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест профиля не подтверждает email.");
    }

    /// <summary>
    /// Подменённый регистратор push: выходу достаточно, что снятие устройства не падает.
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
    /// Владелец очереди, закреплённый за тестом.
    /// </summary>
    private sealed class FixedOwnerProvider(Guid owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<Guid?>(owner);
    }

    /// <summary>
    /// Движок синхронизации, который тесту не отправляет запросы.
    /// </summary>
    private sealed class NoopSync : IOutboxSync
    {
        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));

        public void RequestSync(OutboxSyncTrigger trigger)
        {
        }
    }
}
