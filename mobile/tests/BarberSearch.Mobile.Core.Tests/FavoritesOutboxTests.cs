using System.Net;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки pending-состояния «Избранного»: снятие ждёт подтверждения сервера, добавление
/// не появляется в списке без серверных данных, а события очереди пересчитывают пометки.
/// </summary>
/// <remarks>
/// Очередь настоящая — сервис поверх хранилища в памяти: проверяется именно наложение
/// операций на строки, а не правила слияния, которые уже покрыты тестами фундамента.
/// Синхронизация подменена: она должна получить правильный триггер, а не сходить в сеть.
/// </remarks>
public sealed class FavoritesOutboxTests
{
    private static readonly Guid OwnerId = Guid.Parse("9e100000-0000-4000-8000-0000000000f1");
    private static readonly Guid BarberProfileId = Guid.Parse("9e100000-0000-4000-8000-0000000000a1");
    private static readonly Guid SecondBarberProfileId = Guid.Parse("9e100000-0000-4000-8000-0000000000a2");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AddedAt = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    private const string WaitingText = "Ожидает отправки";
    private const string SendingText = "Отправляется…";
    private const string NotSentText = "Не отправлено";
    private const string FavoriteErrorText = "Не удалось изменить избранное.";

    [Fact]
    public async Task InitializeAsync_PendingRemoval_KeepsRowWithWaitingStatus()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(
            Favorite(),
            Favorite(SecondBarberProfileId, "Александр Второй")));
        await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);

        await harness.ViewModel.InitializeAsync();

        Assert.Equal(2, harness.ViewModel.Items.Count);

        var item = harness.ViewModel.Items[0];

        Assert.Equal(BarberProfileId, item.BarberProfileId);
        Assert.Equal("Тимур Мастеров", item.DisplayName);
        Assert.True(item.HasPendingOperation);
        Assert.Equal(WaitingText, item.PendingStatusText);
        Assert.False(item.HasPendingFailure);
        Assert.False(item.ShowPendingActions);
        Assert.False(harness.ViewModel.Items[1].HasPendingOperation);
    }

    [Fact]
    public async Task InitializeAsync_InFlightRemoval_ShowsSendingStatus()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        var operation = await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);
        await harness.Rows.ClaimAsync(OwnerId, operation.Id, Now);

        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.True(item.HasPendingOperation);
        Assert.Equal(SendingText, item.PendingStatusText);
        Assert.False(item.HasPendingFailure);
        Assert.False(item.ShowPendingActions);
    }

    [Fact]
    public async Task InitializeAsync_FailedRemoval_ShowsFailureRetryAndDelete()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        var operation = await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);
        await harness.MarkFailedAsync(operation.Id, "unexpected.error");

        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.Equal(BarberProfileId, item.BarberProfileId);
        Assert.True(item.HasPendingOperation);
        Assert.Equal(NotSentText, item.PendingStatusText);
        Assert.True(item.HasPendingFailure);
        Assert.Equal(FavoriteErrorText, item.PendingFailureText);
        Assert.True(item.ShowPendingActions);
        Assert.True(item.RetryPendingCommand.CanExecute(null));
        Assert.True(item.DeletePendingCommand.CanExecute(null));
    }

    [Fact]
    public async Task InitializeAsync_PendingAddition_DoesNotAddRow()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        await EnqueueFavoriteAsync(harness, SecondBarberProfileId, isFavorite: true);

        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.Equal(BarberProfileId, item.BarberProfileId);
        Assert.False(item.HasPendingOperation);
        Assert.DoesNotContain(
            harness.ViewModel.Items,
            row => row.BarberProfileId == SecondBarberProfileId);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_EnqueuedRemoval_MarksRowWithoutRemovingIt()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();

        var operation = await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);
        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Enqueued, operation));

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.True(item.HasPendingOperation);
        Assert.Equal(WaitingText, item.PendingStatusText);
        Assert.Equal(1, harness.Favorites.Calls);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedRemoval_ClearsPendingAndReloads()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(
            Favorite(),
            Favorite(SecondBarberProfileId, "Александр Второй")));
        await harness.ViewModel.InitializeAsync();

        var operation = await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);
        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Enqueued, operation));

        Assert.True(harness.ViewModel.Items[0].HasPendingOperation);

        var completed = await harness.Rows.CompleteAsync(OwnerId, operation.Id);

        Assert.NotNull(completed);

        harness.Favorites.List = () => Task.FromResult(
            Response(Favorite(SecondBarberProfileId, "Александр Второй")));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, completed!));

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.Equal(SecondBarberProfileId, item.BarberProfileId);
        Assert.False(item.HasPendingOperation);
        Assert.Equal(2, harness.Favorites.Calls);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedReloadFails_ClearsPendingAndKeepsRow()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        var operation = await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);
        await harness.ViewModel.InitializeAsync();

        Assert.True(Assert.Single(harness.ViewModel.Items).HasPendingOperation);

        var completed = await harness.Rows.CompleteAsync(OwnerId, operation.Id);

        Assert.NotNull(completed);

        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, completed!));

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.Equal(BarberProfileId, item.BarberProfileId);
        Assert.False(item.HasPendingOperation);
        Assert.False(item.HasPendingFailure);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal(2, harness.Favorites.Calls);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_UnrelatedOperation_DoesNotReload()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();

        var result = await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(Guid.NewGuid(), 4, "Текст"));
        var completed = await harness.Rows.CompleteAsync(OwnerId, result.Operation!.Id);

        Assert.NotNull(completed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, completed!));

        Assert.Equal(1, harness.Favorites.Calls);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_SecondCompletedDuringReload_SerializesReloads()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();

        var operation = await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);
        var completed = await harness.Rows.CompleteAsync(OwnerId, operation.Id);

        Assert.NotNull(completed);

        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new object();
        var reloads = 0;
        var active = 0;
        var maxActive = 0;
        var callsBeforeReload = harness.Favorites.Calls;

        harness.Favorites.List = async () =>
        {
            int call;

            lock (gate)
            {
                call = ++reloads;
                active++;
                maxActive = Math.Max(maxActive, active);
            }

            if (call == 1)
            {
                entered.TrySetResult(true);
                await release.Task;
            }

            lock (gate)
            {
                active--;
            }

            return Response();
        };

        var args = new OutboxChangedEventArgs(OutboxChangeKind.Completed, completed!);
        var first = harness.ViewModel.OnOutboxChangedAsync(args);

        await entered.Task;

        var second = harness.ViewModel.OnOutboxChangedAsync(args);

        await second;
        release.TrySetResult(true);
        await first;

        Assert.Equal(2, reloads);
        Assert.Equal(1, maxActive);
        Assert.Equal(callsBeforeReload + 2, harness.Favorites.Calls);
    }

    [Fact]
    public async Task RefreshAsync_PendingRemoval_KeepsRowAndRequestsSync()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();

        var operation = await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);
        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Enqueued, operation));
        harness.Sync.Triggers.Clear();

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Contains(OutboxSyncTrigger.PullToRefresh, harness.Sync.Triggers);

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.True(item.HasPendingOperation);
        Assert.Equal(WaitingText, item.PendingStatusText);
        Assert.False(harness.ViewModel.IsRefreshing);
    }

    [Fact]
    public async Task AppearAsync_WithOutbox_RequestsSyncAndReloads()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();
        harness.Sync.Triggers.Clear();

        await harness.ViewModel.AppearAsync();

        Assert.Contains(OutboxSyncTrigger.PullToRefresh, harness.Sync.Triggers);
        Assert.Equal(2, harness.Favorites.Calls);
    }

    [Fact]
    public async Task RefreshAsync_PendingRemovalMissingFromResponse_KeepsRowUntilConfirmed()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();

        var operation = await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);
        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Enqueued, operation));

        harness.Favorites.List = () => Task.FromResult(Response());

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.Equal(BarberProfileId, item.BarberProfileId);
        Assert.True(item.HasPendingOperation);
        Assert.Equal(WaitingText, item.PendingStatusText);
    }

    [Fact]
    public async Task RetryPendingCommand_FailedRemoval_ReturnsToPending()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        var operation = await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);
        await harness.MarkFailedAsync(operation.Id, "unexpected.error");
        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.True(item.ShowPendingActions);

        harness.Sync.Triggers.Clear();

        await item.RetryPendingCommand.ExecuteAsync(null);

        var retried = Assert.Single(await harness.Outbox.GetOperationsAsync(
            OutboxOperationKind.FavoriteSet));

        Assert.Equal(OutboxOperationStatus.Pending, retried.Status);
        Assert.Contains(OutboxSyncTrigger.ManualRetry, harness.Sync.Triggers);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Retrying, retried));

        item = Assert.Single(harness.ViewModel.Items);

        Assert.Equal(WaitingText, item.PendingStatusText);
        Assert.False(item.HasPendingFailure);
        Assert.False(item.ShowPendingActions);
    }

    [Fact]
    public async Task DeletePendingCommand_FailedRemoval_RemovesOperationAndKeepsConfirmedRow()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));
        var operation = await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);
        var failed = await harness.MarkFailedAsync(operation.Id, "unexpected.error");
        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(harness.ViewModel.Items);
        var callsBeforeDelete = harness.Favorites.Calls;

        await item.DeletePendingCommand.ExecuteAsync(null);

        Assert.Empty(await harness.Outbox.GetOperationsAsync(OutboxOperationKind.FavoriteSet));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Deleted, failed));

        item = Assert.Single(harness.ViewModel.Items);

        Assert.Equal(BarberProfileId, item.BarberProfileId);
        Assert.False(item.HasPendingOperation);
        Assert.False(item.HasPendingFailure);
        Assert.Equal(callsBeforeDelete, harness.Favorites.Calls);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOutbox_IgnoresQueueAndKeepsConfirmedRow()
    {
        var harness = new Harness(withOutbox: false);
        await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));

        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.Equal(BarberProfileId, item.BarberProfileId);
        Assert.False(item.HasPendingOperation);
        Assert.Equal(1, harness.Favorites.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineCacheWithPendingRemoval_ShowsRowNoticeAndStatus()
    {
        var harness = new Harness(withOffline: true);
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Response(Favorite()));
        await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);

        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(harness.ViewModel.Items);

        Assert.True(item.HasPendingOperation);
        Assert.Equal(WaitingText, item.PendingStatusText);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.Equal(0, harness.Favorites.Calls);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_KeepsOutboxQueue()
    {
        var harness = new Harness();
        await EnqueueFavoriteAsync(harness, BarberProfileId, isFavorite: false);
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            new BarberSearchApiException(
                HttpStatusCode.Unauthorized,
                "Request failed.",
                ["auth.unauthorized"],
                new Dictionary<string, string[]>()));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.Session.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowSignedOut);
        Assert.Single(await harness.Outbox.GetOperationsAsync());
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
        public Harness(bool withTokens = true, bool withOutbox = true, bool withOffline = false)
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
            Sync = new FakeSync();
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

        public FakeSync Sync { get; }

        public OutboxService Outbox { get; }

        public FavoritesViewModel ViewModel { get; }

        public Task WriteCacheAsync(MyFavoritesResponse response) =>
            Cache.WriteAsync(CacheKeys.User(CacheKeys.Favorites), response, CancellationToken.None);

        public async Task<OutboxOperation> MarkFailedAsync(Guid operationId, string errorCode)
        {
            var claimed = await Rows.ClaimAsync(OwnerId, operationId, Now);

            Assert.NotNull(claimed);

            var failed = await Rows.MarkAsync(
                OwnerId,
                operationId,
                OutboxOperationStatus.Failed,
                httpStatus: 500,
                errorCode,
                [errorCode],
                nextAttemptAt: null,
                Now);

            Assert.NotNull(failed);

            return failed!;
        }
    }

    /// <summary>
    /// Подменённый клиент избранного: список задаётся тестом.
    /// </summary>
    private sealed class FakeFavoritesApi : IFavoritesApi
    {
        public Func<Task<MyFavoritesResponse>> List { get; set; } =
            () => Task.FromResult(new MyFavoritesResponse([]));

        public int Calls { get; private set; }

        public Task<MyFavoritesResponse> GetFavoritesAsync(
            CancellationToken cancellationToken = default)
        {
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
    /// Синхронизация, которая только записывает триггеры: сеть в этих тестах не нужна.
    /// </summary>
    private sealed class FakeSync : IOutboxSync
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
    /// Часы, которые тест не переводит: кэш и очередь живут в одном времени.
    /// </summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
