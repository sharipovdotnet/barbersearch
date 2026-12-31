using System.Text.Json;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Переключатель «в избранном» с очередью: постановка, наложение неподтверждённого состояния,
/// повторы, удаление и события завершения.
/// </summary>
/// <remarks>
/// Очередь настоящая (<see cref="OutboxService"/> поверх <see cref="InMemoryOutboxStore"/>),
/// чтобы проверить правила слияния и ключа; сеть и сессия подменены. Без очереди переключатель
/// по-прежнему ходит в API напрямую — это тоже закреплено отдельной проверкой.
/// </remarks>
public sealed class BarberFavoriteToggleOutboxTests
{
    private static readonly Guid UserId = Guid.Parse("9f500000-0000-4000-8000-000000000001");
    private static readonly Guid BarberProfileId = Guid.Parse("9f500000-0000-4000-8000-000000000002");
    private static readonly Guid OtherBarberProfileId = Guid.Parse("9f500000-0000-4000-8000-000000000003");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private const string UpdateFailedText = "Не удалось изменить избранное.";
    private const string SessionExpiredText = "Сессия истекла — войдите снова.";
    private const string WaitingText = "Ожидает отправки";
    private const string SendingText = "Отправляется…";
    private const string NotSentText = "Не отправлено";
    private const string BarberUnavailableText = "Мастер больше недоступен.";

    [Fact]
    public async Task ToggleCommand_OutboxAdd_EnqueuesFavoriteSetAndShowsPending()
    {
        using var harness = new Harness();
        await harness.Toggle.InitializeAsync(BarberProfileId);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var payload = Deserialize(operation);

        Assert.Equal(OutboxOperationKind.FavoriteSet, operation.Kind);
        Assert.Equal(OutboxEntityKeys.Barber(BarberProfileId), operation.EntityKey);
        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.True(payload.IsFavorite);
        Assert.Empty(harness.Favorites.AddCalls);
        Assert.Empty(harness.Favorites.RemoveCalls);
        Assert.True(harness.Toggle.IsFavorite);
        Assert.True(harness.Toggle.HasPendingOperation);
        Assert.Equal(WaitingText, harness.Toggle.PendingStatusText);
        Assert.False(harness.Toggle.HasFailedOperation);
        Assert.False(harness.Toggle.HasError);
        Assert.False(harness.Toggle.IsBusy);
        Assert.Contains(OutboxSyncTrigger.Enqueue, harness.Sync.Triggers);
        Assert.Equal("Убрать из избранного", harness.Toggle.AccessibilityLabel);
    }

    [Fact]
    public async Task ToggleCommand_OutboxRemove_EnqueuesDesiredFalseAndShowsPending()
    {
        using var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse([FavoriteOf()]));
        await harness.Toggle.InitializeAsync(BarberProfileId);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));

        Assert.False(Deserialize(operation).IsFavorite);
        Assert.Empty(harness.Favorites.RemoveCalls);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.True(harness.Toggle.HasPendingOperation);
        Assert.Equal(WaitingText, harness.Toggle.PendingStatusText);
        Assert.Equal("В избранное", harness.Toggle.ActionText);
    }

    [Fact]
    public async Task ToggleCommand_OutboxSecondTap_CoalescesIntoOnePendingOperation()
    {
        using var harness = new Harness();
        await harness.Toggle.InitializeAsync(BarberProfileId);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var first = Assert.Single(await harness.Store.GetOperationsAsync(UserId));

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));

        Assert.Equal(first.Id, operation.Id);
        Assert.Equal(first.IdempotencyKey, operation.IdempotencyKey);
        Assert.False(Deserialize(operation).IsFavorite);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.True(harness.Toggle.HasPendingOperation);
        Assert.Equal(1, await harness.Store.CountUnsentAsync(UserId));
    }

    [Fact]
    public async Task ToggleCommand_OutboxEnqueueInProgress_AllowsSecondTapWithoutBusy()
    {
        using var harness = new Harness();
        await harness.Toggle.InitializeAsync(BarberProfileId);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Gate.EnqueueGate = gate.Task;

        var first = harness.Toggle.ToggleCommand.ExecuteAsync(null);
        var second = harness.Toggle.ToggleCommand.ExecuteAsync(null);

        Assert.False(harness.Toggle.IsBusy);
        Assert.False(harness.Toggle.IsFavorite);

        gate.SetResult();
        await Task.WhenAll(first, second);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));

        Assert.False(Deserialize(operation).IsFavorite);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.True(harness.Toggle.HasPendingOperation);
        Assert.False(harness.Toggle.IsBusy);
    }

    [Fact]
    public async Task InitializeAsync_PendingFavorite_ShowsDesiredStateAndWaitingStatus()
    {
        using var harness = new Harness();
        await harness.Service.EnqueueAsync(OutboxOperations.SetFavorite(BarberProfileId, true));

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.True(harness.Toggle.IsAvailable);
        Assert.True(harness.Toggle.IsFavorite);
        Assert.True(harness.Toggle.HasPendingOperation);
        Assert.Equal(WaitingText, harness.Toggle.PendingStatusText);
        Assert.False(harness.Toggle.HasFailedOperation);
        Assert.Equal(1, harness.Favorites.ListCalls);
        Assert.Contains(OutboxSyncTrigger.ScreenTimer, harness.Sync.Triggers);
    }

    [Fact]
    public async Task InitializeAsync_FailedFavorite_ShowsConfirmedStateAndReason()
    {
        using var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse([FavoriteOf()]));
        var enqueued = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberProfileId, false));
        await FailAsync(harness, enqueued.Operation!, 404, "user.addFavorite.barberProfileNotFound");

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.True(harness.Toggle.IsAvailable);
        Assert.True(harness.Toggle.IsFavorite);
        Assert.True(harness.Toggle.HasPendingOperation);
        Assert.True(harness.Toggle.HasFailedOperation);
        Assert.Equal(NotSentText, harness.Toggle.PendingStatusText);
        Assert.Equal(BarberUnavailableText, harness.Toggle.ErrorText);
    }

    [Fact]
    public async Task RetryFailedCommand_FailedFavorite_ReturnsToPendingWithSameKey()
    {
        using var harness = new Harness();
        var enqueued = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberProfileId, true));
        var failed = await FailAsync(harness, enqueued.Operation!, 404, "user.addFavorite.barberProfileNotFound");
        await harness.Toggle.InitializeAsync(BarberProfileId);
        harness.Sync.Triggers.Clear();

        await harness.Toggle.RetryFailedCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Equal(failed.IdempotencyKey, operation.IdempotencyKey);
        Assert.Null(operation.LastErrorCode);
        Assert.False(harness.Toggle.HasFailedOperation);
        Assert.True(harness.Toggle.HasPendingOperation);
        Assert.Equal(WaitingText, harness.Toggle.PendingStatusText);
        Assert.True(harness.Toggle.IsFavorite);
        Assert.False(harness.Toggle.HasError);
        Assert.Contains(OutboxSyncTrigger.ManualRetry, harness.Sync.Triggers);
    }

    [Fact]
    public async Task DeleteFailedCommand_FailedFavorite_RemovesOperationAndRestoresConfirmed()
    {
        using var harness = new Harness();
        var enqueued = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberProfileId, true));
        await FailAsync(harness, enqueued.Operation!, 404, "user.addFavorite.barberProfileNotFound");
        await harness.Toggle.InitializeAsync(BarberProfileId);

        await harness.Toggle.DeleteFailedCommand.ExecuteAsync(null);

        Assert.Empty(await harness.Store.GetOperationsAsync(UserId));
        Assert.False(harness.Toggle.HasPendingOperation);
        Assert.False(harness.Toggle.HasFailedOperation);
        Assert.False(harness.Toggle.HasError);
        Assert.Equal(string.Empty, harness.Toggle.PendingStatusText);
        Assert.False(harness.Toggle.IsFavorite);
    }

    [Fact]
    public async Task ToggleCommand_OutboxStorageUnavailable_KeepsConfirmedStateAndShowsUpdateFailed()
    {
        using var harness = new Harness();
        await harness.Toggle.InitializeAsync(BarberProfileId);
        harness.Gate.ThrowOnEnqueue = true;

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        Assert.False(harness.Toggle.IsFavorite);
        Assert.True(harness.Toggle.HasError);
        Assert.Equal(UpdateFailedText, harness.Toggle.ErrorText);
        Assert.False(harness.Toggle.HasPendingOperation);
        Assert.True(harness.Toggle.IsAvailable);
        Assert.True(harness.Session.IsAuthenticated);
        Assert.Empty(await harness.Store.GetOperationsAsync(UserId));
    }

    [Fact]
    public async Task ToggleCommand_OutboxNoSession_RevertsAndEndsSession()
    {
        using var harness = new Harness();
        await harness.Toggle.InitializeAsync(BarberProfileId);
        harness.Owner.Owner = null;

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        Assert.False(harness.Session.IsAuthenticated);
        Assert.False(harness.Toggle.IsAuthenticated);
        Assert.False(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.Equal(SessionExpiredText, harness.Toggle.ErrorText);
        Assert.False(harness.Toggle.HasPendingOperation);
        Assert.Empty(await harness.Store.GetOperationsAsync(UserId));
    }

    [Fact]
    public async Task ToggleCommand_WithoutOutbox_KeepsDirectApiPath()
    {
        using var harness = new Harness(withOutbox: false);
        await harness.Toggle.InitializeAsync(BarberProfileId);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var call = Assert.Single(harness.Favorites.AddCalls);

        Assert.Equal(UserId, call.UserId);
        Assert.Equal(BarberProfileId, call.BarberProfileId);
        Assert.True(harness.Toggle.IsFavorite);
        Assert.False(harness.Toggle.HasPendingOperation);
        Assert.False(harness.Toggle.HasFailedOperation);
    }

    [Fact]
    public async Task ToggleCommand_TapAfterFailed_ReplacesFailedWithNewPendingKey()
    {
        using var harness = new Harness();
        var enqueued = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberProfileId, true));
        var failed = await FailAsync(harness, enqueued.Operation!, 404, "user.addFavorite.barberProfileNotFound");
        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.True(harness.Toggle.HasFailedOperation);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));

        Assert.NotEqual(failed.IdempotencyKey, operation.IdempotencyKey);
        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.True(Deserialize(operation).IsFavorite);
        Assert.True(harness.Toggle.IsFavorite);
        Assert.False(harness.Toggle.HasFailedOperation);
        Assert.False(harness.Toggle.HasError);
        Assert.Equal(WaitingText, harness.Toggle.PendingStatusText);
    }

    [Fact]
    public async Task ToggleCommand_WhileFirstOperationInFlight_AddsSecondAndShowsSending()
    {
        using var harness = new Harness();
        await harness.Toggle.InitializeAsync(BarberProfileId);
        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var first = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var claimed = await harness.Store.ClaimAsync(UserId, first.Id, Now);

        Assert.NotNull(claimed);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var operations = await harness.Store.GetOperationsAsync(UserId);

        Assert.Collection(
            operations,
            head => Assert.Equal(OutboxOperationStatus.InFlight, head.Status),
            next =>
            {
                Assert.Equal(OutboxOperationStatus.Pending, next.Status);
                Assert.False(Deserialize(next).IsFavorite);
            });
        Assert.NotEqual(operations[0].IdempotencyKey, operations[1].IdempotencyKey);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.True(harness.Toggle.HasPendingOperation);
        Assert.Equal(SendingText, harness.Toggle.PendingStatusText);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_FailedFavorite_ShowsConfirmedStateAndReason()
    {
        using var harness = new Harness();
        await harness.Toggle.InitializeAsync(BarberProfileId);
        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var failed = await FailAsync(harness, operation, 404, "user.addFavorite.barberProfileNotFound");

        await harness.Toggle.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed));

        Assert.False(harness.Toggle.IsFavorite);
        Assert.True(harness.Toggle.HasPendingOperation);
        Assert.True(harness.Toggle.HasFailedOperation);
        Assert.Equal(NotSentText, harness.Toggle.PendingStatusText);
        Assert.Equal(BarberUnavailableText, harness.Toggle.ErrorText);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedFavorite_ConfirmsAndReloadsFavorites()
    {
        using var harness = new Harness();
        await harness.Toggle.InitializeAsync(BarberProfileId);
        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var snapshot = await harness.Store.CompleteAsync(UserId, operation.Id);

        Assert.NotNull(snapshot);

        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse([FavoriteOf()]));
        var listCalls = harness.Favorites.ListCalls;

        await harness.Toggle.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, snapshot!));

        Assert.True(harness.Toggle.IsFavorite);
        Assert.False(harness.Toggle.HasPendingOperation);
        Assert.False(harness.Toggle.HasFailedOperation);
        Assert.False(harness.Toggle.HasError);
        Assert.Equal(string.Empty, harness.Toggle.PendingStatusText);
        Assert.Equal(listCalls + 1, harness.Favorites.ListCalls);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedReloadFails_KeepsConfirmedEffect()
    {
        using var harness = new Harness();
        await harness.Toggle.InitializeAsync(BarberProfileId);
        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var snapshot = await harness.Store.CompleteAsync(UserId, operation.Id);

        Assert.NotNull(snapshot);

        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            new HttpRequestException("offline"));

        await harness.Toggle.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, snapshot!));

        Assert.True(harness.Toggle.IsFavorite);
        Assert.False(harness.Toggle.HasPendingOperation);
        Assert.False(harness.Toggle.HasError);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_OtherBarber_IgnoresEvent()
    {
        using var harness = new Harness();
        await harness.Toggle.InitializeAsync(BarberProfileId);
        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var other = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(OtherBarberProfileId, true));
        var failed = await FailAsync(harness, other.Operation!, 404, "user.addFavorite.barberProfileNotFound");
        var listCalls = harness.Favorites.ListCalls;

        await harness.Toggle.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed));

        Assert.True(harness.Toggle.IsFavorite);
        Assert.True(harness.Toggle.HasPendingOperation);
        Assert.False(harness.Toggle.HasFailedOperation);
        Assert.False(harness.Toggle.HasError);
        Assert.Equal(listCalls, harness.Favorites.ListCalls);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedTwice_ReloadsOneAtATime()
    {
        using var harness = new Harness();
        await harness.Toggle.InitializeAsync(BarberProfileId);
        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var snapshot = await harness.Store.CompleteAsync(UserId, operation.Id);

        Assert.NotNull(snapshot);

        var gate = new TaskCompletionSource<MyFavoritesResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var listCalls = 0;

        harness.Favorites.List = () =>
        {
            listCalls++;

            return gate.Task;
        };

        var args = new OutboxChangedEventArgs(OutboxChangeKind.Completed, snapshot!);
        var first = harness.Toggle.OnOutboxChangedAsync(args);
        var second = harness.Toggle.OnOutboxChangedAsync(args);

        await second;
        Assert.Equal(1, listCalls);

        gate.SetResult(new MyFavoritesResponse([FavoriteOf()]));
        await first;

        Assert.Equal(1, listCalls);
        Assert.True(harness.Toggle.IsFavorite);
        Assert.False(harness.Toggle.HasPendingOperation);
    }

    [Fact]
    public async Task ReconcileAsync_CompletedWhileAway_ClearsPendingAndConfirms()
    {
        using var harness = new Harness();
        await harness.Toggle.InitializeAsync(BarberProfileId);
        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));

        await harness.Store.CompleteAsync(UserId, operation.Id);
        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse([FavoriteOf()]));

        await harness.Toggle.ReconcileAsync();

        Assert.True(harness.Toggle.IsFavorite);
        Assert.False(harness.Toggle.HasPendingOperation);
        Assert.False(harness.Toggle.HasFailedOperation);
        Assert.False(harness.Toggle.HasError);
        Assert.Equal(string.Empty, harness.Toggle.PendingStatusText);
    }

    private static FavoriteSetPayload Deserialize(OutboxOperation operation) =>
        JsonSerializer.Deserialize<FavoriteSetPayload>(operation.PayloadJson, ApiJson.Options)
        ?? throw new InvalidOperationException("Payload избранного не прочитан.");

    private static async Task<OutboxOperation> FailAsync(
        Harness harness,
        OutboxOperation operation,
        int httpStatus,
        string errorCode)
    {
        var claimed = await harness.Store.ClaimAsync(UserId, operation.Id, Now);

        Assert.NotNull(claimed);

        var failed = await harness.Store.MarkAsync(
            UserId,
            operation.Id,
            OutboxOperationStatus.Failed,
            httpStatus,
            errorCode,
            [errorCode],
            null,
            Now);

        Assert.NotNull(failed);

        return failed!;
    }

    private static FavoriteBarberResponse FavoriteOf() =>
        new(
            BarberProfileId,
            "Тимур Мастеров",
            null,
            Grade.SeniorBarber,
            4.8m,
            12,
            true,
            true,
            "E2E Studio",
            "Москва",
            PlaceKind.Salon,
            Now);

    private sealed class Harness : IDisposable
    {
        public Harness(bool withOutbox = true)
        {
            Owner = new FakeOwnerProvider(UserId);
            Store = new InMemoryOutboxStore();
            Gate = new GatedOutboxStore(Store);
            Service = new OutboxService(Gate, Owner, Events, Sync, Clock);
            TokenStore.Tokens = new StoredTokens("access-1", "refresh-1");
            Session = new TokenSession(TokenStore);
            Toggle = new BarberFavoriteToggle(
                Favorites,
                Account,
                Session,
                offline: null,
                outbox: withOutbox ? Service : null,
                outboxSync: withOutbox ? Sync : null);
        }

        public FakeOwnerProvider Owner { get; }

        public InMemoryOutboxStore Store { get; }

        public GatedOutboxStore Gate { get; }

        public OutboxService Service { get; }

        public OutboxEvents Events { get; } = new();

        public FakeSync Sync { get; } = new();

        public FakeAccountApi Account { get; } = new();

        public FakeFavoritesApi Favorites { get; } = new();

        public FakeTokenStore TokenStore { get; } = new();

        public TokenSession Session { get; }

        public BarberFavoriteToggle Toggle { get; }

        public TimeProvider Clock { get; } = new FixedTimeProvider(Now);

        public void Dispose() => Session.Dispose();
    }

    private sealed class FakeOwnerProvider(Guid? owner) : IOutboxOwnerProvider
    {
        public Guid? Owner { get; set; } = owner;

        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Owner);
    }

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

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>
    /// Хранилище с управляемой задержкой записи: так видно, что второй тап не ждёт сеть
    /// и не блокируется занятостью, а также что сбой записи не считается постановкой.
    /// </summary>
    private sealed class GatedOutboxStore(InMemoryOutboxStore inner) : IOutboxStore
    {
        public Task? EnqueueGate { get; set; }

        public bool ThrowOnEnqueue { get; set; }

        public async Task<OutboxOperation> EnqueueAsync(
            Guid ownerId,
            OutboxEnqueueRequest request,
            DateTimeOffset now,
            CancellationToken cancellationToken = default)
        {
            if (EnqueueGate is { } gate)
            {
                await gate;
            }

            if (ThrowOnEnqueue)
            {
                throw new OutboxStorageException("Хранилище недоступно.");
            }

            return await inner.EnqueueAsync(ownerId, request, now, cancellationToken);
        }

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            Guid ownerId,
            CancellationToken cancellationToken = default) =>
            inner.GetOperationsAsync(ownerId, cancellationToken);

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            Guid ownerId,
            OutboxOperationKind kind,
            string? entityKey = null,
            CancellationToken cancellationToken = default) =>
            inner.GetOperationsAsync(ownerId, kind, entityKey, cancellationToken);

        public Task<OutboxOperation?> GetOperationAsync(
            Guid ownerId,
            Guid operationId,
            CancellationToken cancellationToken = default) =>
            inner.GetOperationAsync(ownerId, operationId, cancellationToken);

        public Task<OutboxOperation?> RetryAsync(
            Guid ownerId,
            Guid operationId,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            inner.RetryAsync(ownerId, operationId, now, cancellationToken);

        public Task<OutboxOperation?> DeleteAsync(
            Guid ownerId,
            Guid operationId,
            CancellationToken cancellationToken = default) =>
            inner.DeleteAsync(ownerId, operationId, cancellationToken);

        public Task<IReadOnlyList<OutboxOperation>> ClearOwnerAsync(
            Guid ownerId,
            CancellationToken cancellationToken = default) =>
            inner.ClearOwnerAsync(ownerId, cancellationToken);

        public Task<int> CountUnsentAsync(
            Guid ownerId,
            CancellationToken cancellationToken = default) =>
            inner.CountUnsentAsync(ownerId, cancellationToken);

        public Task<int> RecoverInFlightAsync(
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            inner.RecoverInFlightAsync(now, cancellationToken);

        public Task<int> DeleteExpiredFailedAsync(
            DateTimeOffset olderThan,
            CancellationToken cancellationToken = default) =>
            inner.DeleteExpiredFailedAsync(olderThan, cancellationToken);

        public Task<OutboxOperation?> ClaimAsync(
            Guid ownerId,
            Guid operationId,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            inner.ClaimAsync(ownerId, operationId, now, cancellationToken);

        public Task<OutboxOperation?> CompleteAsync(
            Guid ownerId,
            Guid operationId,
            CancellationToken cancellationToken = default) =>
            inner.CompleteAsync(ownerId, operationId, cancellationToken);

        public Task<OutboxOperation?> MarkAsync(
            Guid ownerId,
            Guid operationId,
            OutboxOperationStatus status,
            int? httpStatus,
            string? errorCode,
            IReadOnlyList<string> errorCodes,
            DateTimeOffset? nextAttemptAt,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            inner.MarkAsync(
                ownerId,
                operationId,
                status,
                httpStatus,
                errorCode,
                errorCodes,
                nextAttemptAt,
                now,
                cancellationToken);

        public Task<OutboxOperation?> MarkConflictAsync(
            Guid ownerId,
            Guid operationId,
            OutboxConflict conflict,
            int? httpStatus,
            string? errorCode,
            IReadOnlyList<string> errorCodes,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            inner.MarkConflictAsync(
                ownerId,
                operationId,
                conflict,
                httpStatus,
                errorCode,
                errorCodes,
                now,
                cancellationToken);

        public Task<OutboxOperation?> ResolveConflictAsync(
            Guid ownerId,
            Guid operationId,
            string payloadJson,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            inner.ResolveConflictAsync(ownerId, operationId, payloadJson, now, cancellationToken);

        public Task<OutboxOperation?> CompleteWithReceiptAsync(
            Guid ownerId,
            Guid operationId,
            OutboxOperationKind kind,
            string entityKey,
            Guid? bookingId,
            DateTimeOffset completedAt,
            CancellationToken cancellationToken = default) =>
            inner.CompleteWithReceiptAsync(
                ownerId,
                operationId,
                kind,
                entityKey,
                bookingId,
                completedAt,
                cancellationToken);

        public Task<int> DeleteExpiredReceiptsAsync(
            Guid ownerId,
            DateTimeOffset seenCutoff,
            DateTimeOffset anyCutoff,
            CancellationToken cancellationToken = default) =>
            inner.DeleteExpiredReceiptsAsync(ownerId, seenCutoff, anyCutoff, cancellationToken);

        public Task<IReadOnlyList<OutboxReceipt>> GetReceiptsAsync(
            Guid ownerId,
            CancellationToken cancellationToken = default) =>
            inner.GetReceiptsAsync(ownerId, cancellationToken);

        public Task<bool> MarkReceiptSeenAsync(
            Guid ownerId,
            Guid operationId,
            DateTimeOffset seenAt,
            CancellationToken cancellationToken = default) =>
            inner.MarkReceiptSeenAsync(ownerId, operationId, seenAt, cancellationToken);

        public Task<int> ClearReceiptsAsync(
            Guid ownerId,
            CancellationToken cancellationToken = default) =>
            inner.ClearReceiptsAsync(ownerId, cancellationToken);

        public Task SetMetaAsync(
            string key,
            string value,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            inner.SetMetaAsync(key, value, now, cancellationToken);

        public Task<string?> GetMetaAsync(
            string key,
            CancellationToken cancellationToken = default) =>
            inner.GetMetaAsync(key, cancellationToken);
    }

    private sealed class FakeAccountApi : IAccountApi
    {
        public Func<Task<MeResponse>> Me { get; set; } = () => Task.FromResult(
            new MeResponse(UserId, "client@example.com", "Customer", null, true));

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default) => Me();

        public Task<BarberSearch.Contracts.Users.Me.MyProfileResponse> GetMyProfileAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Переключатель не читает профиль аккаунта.");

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
            throw new NotSupportedException("Переключатель не правит профиль аккаунта.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Переключатель не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Переключатель не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Переключатель не подтверждает email.");
    }

    private sealed class FakeFavoritesApi : IFavoritesApi
    {
        public Func<Task<MyFavoritesResponse>> List { get; set; } =
            () => Task.FromResult(new MyFavoritesResponse([]));

        public Func<Guid, Guid, Task> Add { get; set; } = (_, _) => Task.CompletedTask;

        public Func<Guid, Guid, Task> Remove { get; set; } = (_, _) => Task.CompletedTask;

        public int ListCalls { get; private set; }

        public List<(Guid UserId, Guid BarberProfileId)> AddCalls { get; } = [];

        public List<(Guid UserId, Guid BarberProfileId)> RemoveCalls { get; } = [];

        public Task<MyFavoritesResponse> GetFavoritesAsync(CancellationToken cancellationToken = default)
        {
            ListCalls++;

            return List();
        }

        public Task AddFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default)
        {
            AddCalls.Add((userId, barberProfileId));

            return Add(userId, barberProfileId);
        }

        public Task RemoveFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default)
        {
            RemoveCalls.Add((userId, barberProfileId));

            return Remove(userId, barberProfileId);
        }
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
