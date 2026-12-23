using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки delta-обновления «Избранного»: событие ресурса <c>favorites</c> тихо перечитывает
/// список, сохраняет неподтверждённые операции, глотает ошибку чтения и не запускает
/// параллельных перечитываний.
/// </summary>
/// <remarks>
/// Метод <see cref="FavoritesViewModel.OnSyncAppliedAsync"/> — публичная точка входа, которую
/// страница зовёт из обработчика <see cref="ISyncEvents.Changed"/> на UI-потоке. Очередь
/// настоящая (сервис поверх хранилища в памяти), сеть и часы подменены: тест не ждёт ни сети,
/// ни пауз автоповтора.
/// </remarks>
public sealed class FavoritesSyncTests
{
    private static readonly Guid OwnerId = Guid.Parse("9e200000-0000-4000-8000-0000000000f1");
    private static readonly Guid BarberProfileId = Guid.Parse("9e200000-0000-4000-8000-0000000000a1");
    private static readonly Guid SecondBarberProfileId = Guid.Parse("9e200000-0000-4000-8000-0000000000a2");
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AddedAt = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    private const string WaitingText = "Ожидает отправки";

    [Fact]
    public async Task OnSyncAppliedAsync_FavoritesResource_ReloadsList()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();

        Assert.Single(harness.ViewModel.Items);

        harness.Favorites.List = () => Task.FromResult(
            Response(Favorite(SecondBarberProfileId, "Александр Второй")));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Favorites);

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.Equal(SecondBarberProfileId, item.BarberProfileId);
        Assert.Equal("Александр Второй", item.DisplayName);
        Assert.Equal(2, harness.Favorites.Calls);
        Assert.False(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_OtherResource_DoesNotReload()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();

        harness.Favorites.List = () => Task.FromResult(
            Response(Favorite(SecondBarberProfileId, "Александр Второй")));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings);

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.Equal(BarberProfileId, item.BarberProfileId);
        Assert.Equal(1, harness.Favorites.Calls);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_PendingRemoval_KeepsRowWithPendingMark()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();
        await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);

        // Delta-снимок сервера строку уже не содержит, но операция снятия ещё не подтверждена.
        harness.Favorites.List = () => Task.FromResult(Response());

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Favorites);

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.Equal(BarberProfileId, item.BarberProfileId);
        Assert.True(item.HasPendingOperation);
        Assert.Equal(WaitingText, item.PendingStatusText);
        Assert.False(item.HasPendingFailure);
        Assert.False(item.ShowPendingActions);
        Assert.Equal(2, harness.Favorites.Calls);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_PendingAddition_DoesNotAddServerRow()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();
        await EnqueueFavoriteAsync(harness, SecondBarberProfileId, isFavorite: true);

        // Серверного мастера в списке нет: pending-добавление не выдаётся за серверную строку.
        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Favorites);

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.Equal(BarberProfileId, item.BarberProfileId);
        Assert.DoesNotContain(
            harness.ViewModel.Items,
            row => row.BarberProfileId == SecondBarberProfileId);
        Assert.Equal(2, harness.Favorites.Calls);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_ReadFailure_KeepsRowsAndOfflineNotice()
    {
        var harness = new Harness(withOffline: true);
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();

        Assert.Single(harness.ViewModel.Items);
        Assert.True(harness.ViewModel.HasOfflineNotice);

        // Снимок в кэше устарел: офлайн-чтение бросает сбой, как будто сети и кэша нет.
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromHours(1);

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Favorites);

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.Equal(BarberProfileId, item.BarberProfileId);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.Equal(0, harness.Favorites.Calls);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_ReadFailureOnEmptyList_DoesNotShowError()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response());
        await harness.ViewModel.InitializeAsync();

        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Favorites);

        Assert.Empty(harness.ViewModel.Items);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.True(harness.ViewModel.ShowEmptyState);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_SecondEventDuringReload_SerializesReloads()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new object();
        var calls = 0;
        var active = 0;
        var maxActive = 0;

        harness.Favorites.List = async () =>
        {
            lock (gate)
            {
                calls++;
                active++;
                maxActive = Math.Max(maxActive, active);
            }

            if (calls == 1)
            {
                entered.TrySetResult();
                await release.Task;
            }

            lock (gate)
            {
                active--;
            }

            return Response(Favorite());
        };

        var first = harness.ViewModel.OnSyncAppliedAsync(SyncResource.Favorites);

        await entered.Task;

        var second = harness.ViewModel.OnSyncAppliedAsync(SyncResource.Favorites);

        await second;

        Assert.Equal(1, maxActive);
        Assert.Equal(1, calls);

        release.TrySetResult();

        await first;

        // Второе событие не запустило параллельное чтение, а попросило один отложенный проход.
        Assert.Equal(1, maxActive);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_Cancelled_KeepsCurrentRows()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();

        harness.Favorites.List = () => Task.FromResult(
            Response(Favorite(SecondBarberProfileId, "Александр Второй")));

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Favorites, cts.Token);

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.Equal(BarberProfileId, item.BarberProfileId);
        Assert.Equal(1, harness.Favorites.Calls);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_Unauthenticated_DoesNotReload()
    {
        var harness = new Harness(withTokens: false);
        await harness.ViewModel.InitializeAsync();

        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Favorites);

        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal(0, harness.Favorites.Calls);
        Assert.True(harness.ViewModel.ShowSignedOut);
    }

    /// <summary>
    /// Строка избранного с разумными значениями по умолчанию.
    /// </summary>
    private static FavoriteBarberResponse Favorite(
        Guid? barberProfileId = null,
        string displayName = "Тимур Мастеров") =>
        new(
            barberProfileId ?? BarberProfileId,
            displayName,
            null,
            Grade.SeniorBarber,
            4.8m,
            12,
            IsVerified: true,
            IsActive: true,
            "E2E Studio",
            "Москва",
            PlaceKind.Salon,
            AddedAt);

    private static MyFavoritesResponse Response(params FavoriteBarberResponse[] items) =>
        new([.. items]);

    private static async Task<OutboxOperation> EnqueueFavoriteAsync(
        Harness harness,
        Guid barberProfileId,
        bool isFavorite)
    {
        var result = await harness.Outbox.EnqueueAsync(
            OutboxOperations.SetFavorite(barberProfileId, isFavorite));

        Assert.Equal(OutboxOperationOutcome.Enqueued, result.Outcome);
        Assert.NotNull(result.Operation);

        return result.Operation!;
    }

    /// <summary>
    /// Цикл с мгновенными паузами: тест не ждёт настоящих секунд.
    /// </summary>
    private static AutoRetryLoop FastRetry() =>
        new(
            static (_, _) => Task.CompletedTask,
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Собранный экран с настоящей очередью поверх хранилища в памяти и подменённой
    /// синхронизацией.
    /// </summary>
    private sealed class Harness
    {
        public Harness(
            bool withTokens = true,
            bool withOutbox = true,
            bool withOffline = false)
        {
            TokenStore = new FakeTokenStore
            {
                Tokens = withTokens ? new StoredTokens("access-1", "refresh-1") : null,
            };
            Session = new TokenSession(TokenStore);
            Clock = new FixedTimeProvider(Now);
            Cache = new InMemoryLocalCache(Clock);
            Connectivity = new FakeConnectivity { IsOnline = true };
            Offline = new OfflineReader(Cache, Connectivity, Clock);
            Rows = new InMemoryOutboxStore();
            Events = new OutboxEvents();
            Sync = new FakeOutboxSync();
            Outbox = new OutboxService(
                Rows,
                new FixedOwnerProvider(OwnerId),
                Events,
                Sync,
                Clock);
            ViewModel = new FavoritesViewModel(
                Favorites,
                Session,
                FastRetry(),
                withOffline ? Offline : null,
                withOutbox ? Outbox : null,
                withOutbox ? Sync : null);
        }

        public FakeTokenStore TokenStore { get; }

        public TokenSession Session { get; }

        public FakeFavoritesApi Favorites { get; } = new();

        public FakeConnectivity Connectivity { get; }

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public OfflineReader Offline { get; }

        public InMemoryOutboxStore Rows { get; }

        public OutboxEvents Events { get; }

        public FakeOutboxSync Sync { get; }

        public OutboxService Outbox { get; }

        public FavoritesViewModel ViewModel { get; }

        public Task WriteCacheAsync(MyFavoritesResponse response) =>
            Cache.WriteAsync(CacheKeys.User(CacheKeys.Favorites), response, CancellationToken.None);
    }

    /// <summary>
    /// Подменённый клиент избранного: список задаётся тестом, токен отмены уважается.
    /// </summary>
    private sealed class FakeFavoritesApi : IFavoritesApi
    {
        public Func<Task<MyFavoritesResponse>> List { get; set; } =
            () => Task.FromResult(new MyFavoritesResponse([]));

        public int Calls { get; private set; }

        public Task<MyFavoritesResponse> GetFavoritesAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Calls++;

            return List();
        }

        public Task AddFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Список избранного не добавляет мастеров.");

        public Task RemoveFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Список избранного не убирает мастеров.");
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
    /// Подсказка о сети, которой управляет тест.
    /// </summary>
    private sealed class FakeConnectivity : IConnectivity
    {
        private bool _isOnline;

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

    private sealed class FixedOwnerProvider(Guid? owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(owner);
    }

    /// <summary>
    /// Синхронизация очереди, которая только записывает триггеры: сеть в этих тестах не нужна.
    /// </summary>
    private sealed class FakeOutboxSync : IOutboxSync
    {
        public List<OutboxSyncTrigger> Triggers { get; } = [];

        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default)
        {
            Triggers.Add(trigger);

            return Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));
        }

        public void RequestSync(OutboxSyncTrigger trigger) => Triggers.Add(trigger);
    }

    /// <summary>
    /// Часы, которые тест может перевести вручную: срок жизни кэша проверяется без ожидания.
    /// </summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
