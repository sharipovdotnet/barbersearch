using System.Text.Json;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Reviews.UpdateReview;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Reviews;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки статуса <c>Conflict</c> на экране «Мои отзывы».
/// </summary>
/// <remarks>
/// Конфликт правки или удаления показывает «Нужно решить» и «Решить», серверные значения
/// строки и не объявляет успех до ответа сервера. Старые строки <c>Failed</c> сохраняют
/// свои кнопки этапа 2 и не смешиваются с конфликтом.
/// </remarks>
public sealed class MyReviewsConflictTests
{
    private const string UpdateConflictDescription =
        "Отзыв изменился на сервере, пока приложение было без сети.";

    [Fact]
    public async Task RefreshPendingAsync_UpdateConflict_ShowsNeedsDecisionAndServerValues()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        var server = ReviewOf(reviewId, rating: 5, text: "Старый");
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([server], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый", server.UpdatedAt));
        await harness.ViewModel.InitializeAsync();

        var operation = await harness.MarkConflictAsync(
            reviewId,
            "review.update.concurrencyConflict",
            server.UpdatedAt);
        await harness.ViewModel.RefreshPendingAsync();

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal(5, item.Rating);
        Assert.Equal("Старый", item.Text);
        Assert.True(item.HasPendingOperation);
        Assert.True(item.HasPendingConflict);
        Assert.False(item.HasPendingFailure);
        Assert.Equal("Нужно решить", item.PendingStatusText);
        Assert.Equal(UpdateConflictDescription, item.PendingConflictText);
        Assert.Null(item.PendingFailureText);
        Assert.Equal(operation.Id, item.PendingOperationId);
        Assert.False(item.CanModify);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task RefreshPendingAsync_DeleteConflict_KeepsRowAndShowsNeedsDecision()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        var server = ReviewOf(reviewId, text: "Старый");
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([server], null));
        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.DeleteAsync(harness.ViewModel.Items[0]);

        await harness.MarkConflictAsync(reviewId, "review.delete.concurrencyConflict", server.UpdatedAt);
        await harness.ViewModel.RefreshPendingAsync();

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.True(item.HasPendingOperation);
        Assert.True(item.HasPendingConflict);
        Assert.False(item.HasPendingFailure);
        Assert.Equal("Нужно решить", item.PendingStatusText);
        Assert.Null(harness.ViewModel.Announcement);
        Assert.False(harness.ViewModel.ShowEmptyState);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_Conflict_RereadsServerValuesAndKeepsOverlay()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        var server = ReviewOf(reviewId, rating: 5, text: "Старый");
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([server], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый", server.UpdatedAt));
        await harness.ViewModel.InitializeAsync();

        var operation = await harness.MarkConflictAsync(
            reviewId,
            "review.update.concurrencyConflict",
            server.UpdatedAt);
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([server with { Rating = 4, Text = "Изменено в другом месте" }], null));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Conflict, operation));

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal(4, item.Rating);
        Assert.Equal("Изменено в другом месте", item.Text);
        Assert.Equal(2, harness.ReviewsApi.Calls);
        Assert.True(item.HasPendingConflict);
        Assert.Equal("Нужно решить", item.PendingStatusText);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_ConflictPending_KeepsConflictOverlay()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        var server = ReviewOf(reviewId, text: "Старый");
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([server], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый", server.UpdatedAt));
        await harness.ViewModel.InitializeAsync();
        await harness.MarkConflictAsync(
            reviewId,
            "review.update.concurrencyConflict",
            server.UpdatedAt);
        await harness.ViewModel.RefreshPendingAsync();

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Reviews);

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.True(item.HasPendingOperation);
        Assert.True(item.HasPendingConflict);
        Assert.Equal("Нужно решить", item.PendingStatusText);
        Assert.Equal("Старый", item.Text);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_DeletedConflict_RereadsServerStateAndClearsOverlay()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        var server = ReviewOf(reviewId, rating: 5, text: "Старый");
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([server], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый", server.UpdatedAt));
        await harness.ViewModel.InitializeAsync();
        var operation = await harness.MarkConflictAsync(
            reviewId,
            "review.update.concurrencyConflict",
            server.UpdatedAt);
        await harness.ViewModel.RefreshPendingAsync();
        await harness.OutboxStore.DeleteAsync(harness.OwnerId, operation.Id);
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([server with { Rating = 4, Text = "Серверное" }], null));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Deleted, operation));

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal(4, item.Rating);
        Assert.Equal("Серверное", item.Text);
        Assert.False(item.HasPendingOperation);
        Assert.False(item.HasPendingConflict);
        Assert.True(item.CanModify);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task RefreshPendingAsync_FailedUpdate_KeepsFailedActionsWithoutConflict()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        var server = ReviewOf(reviewId, text: "Старый");
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([server], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый", server.UpdatedAt));
        await harness.ViewModel.InitializeAsync();
        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());

        await harness.FailAsync(operation.Id, OutboxOperationStatus.Failed, 500, "internal.database");
        await harness.ViewModel.RefreshPendingAsync();

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.True(item.HasPendingOperation);
        Assert.True(item.HasPendingFailure);
        Assert.False(item.HasPendingConflict);
        Assert.Equal("Не отправлено", item.PendingStatusText);
        Assert.Null(item.PendingConflictText);
    }

    [Fact]
    public async Task ResolveConflictCommand_ConflictOperation_RaisesOperationId()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        var server = ReviewOf(reviewId, text: "Старый");
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([server], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый", server.UpdatedAt));
        await harness.ViewModel.InitializeAsync();
        var operation = await harness.MarkConflictAsync(
            reviewId,
            "review.update.concurrencyConflict",
            server.UpdatedAt);
        await harness.ViewModel.RefreshPendingAsync();

        Guid? requested = null;
        harness.ViewModel.ResolveConflictRequested += (_, operationId) => requested = operationId;

        harness.ViewModel.ResolveConflictCommand.Execute(harness.ViewModel.Items[0]);

        Assert.Equal(operation.Id, requested);
    }

    [Fact]
    public async Task ResolveConflictCommand_PendingOperation_DoesNotRaise()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf(reviewId)], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый"));
        await harness.ViewModel.InitializeAsync();

        Guid? requested = null;
        harness.ViewModel.ResolveConflictRequested += (_, operationId) => requested = operationId;

        harness.ViewModel.ResolveConflictCommand.Execute(harness.ViewModel.Items[0]);

        Assert.Null(requested);
    }

    [Fact]
    public async Task DeleteAsync_WithOutbox_DeletePayloadContainsItemVersion()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        var version = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, updatedAt: version)], null));
        await harness.ViewModel.InitializeAsync();

        await harness.ViewModel.DeleteAsync(harness.ViewModel.Items[0]);

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        var payload = JsonSerializer.Deserialize<ReviewDeletePayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal(reviewId, payload!.ReviewId);
        Assert.Equal(version, payload.ExpectedUpdatedAt);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task DeleteAsync_WithOutbox_DefaultUpdatedAt_DeletePayloadHasNullVersion()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, updatedAt: default(DateTimeOffset))], null));
        await harness.ViewModel.InitializeAsync();

        await harness.ViewModel.DeleteAsync(harness.ViewModel.Items[0]);

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        var payload = JsonSerializer.Deserialize<ReviewDeletePayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Null(payload!.ExpectedUpdatedAt);
    }

    private static PagedResponse<MyReviewResponse> Page(
        IReadOnlyList<MyReviewResponse> items,
        string? nextCursor) =>
        new(items, nextCursor);

    private static MyReviewResponse ReviewOf(
        Guid? id = null,
        int rating = 5,
        string? text = "Отлично",
        bool isPublished = true,
        DateTimeOffset? updatedAt = null) =>
        new(
            id ?? Guid.CreateVersion7(),
            rating,
            text,
            isPublished,
            new DateTimeOffset(2026, 11, 15, 10, 30, 0, TimeSpan.Zero),
            updatedAt ?? new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero),
            new MyReviewBarberResponse(Guid.CreateVersion7(), "Игорь Мастер"),
            new MyReviewVisitResponse(
                Guid.CreateVersion7(),
                new DateTimeOffset(2026, 11, 15, 10, 30, 0, TimeSpan.Zero),
                "UTC",
                2400m,
                "Стрижка",
                "Барбершоп «Тест»"));

    /// <summary>
    /// Экран с настоящей очередью поверх хранилища в памяти и подменённым клиентом отзывов.
    /// </summary>
    private sealed class Harness
    {
        public Harness()
        {
            Store = new FakeTokenStore
            {
                Tokens = new StoredTokens("access-1", "refresh-1"),
            };
            Session = new TokenSession(Store);
            OwnerId = Guid.CreateVersion7();
            OutboxStore = new InMemoryOutboxStore();
            Sync = new RecordingOutboxSync();
            Outbox = new OutboxService(
                OutboxStore,
                new FixedOwnerProvider(OwnerId),
                new OutboxEvents(),
                Sync,
                TimeProvider.System);

            ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([], null));

            ViewModel = new MyReviewsViewModel(
                ReviewsApi,
                Session,
                outbox: Outbox,
                outboxSync: Sync);
        }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public Guid OwnerId { get; }

        public InMemoryOutboxStore OutboxStore { get; }

        public RecordingOutboxSync Sync { get; }

        public OutboxService Outbox { get; }

        public FakeReviewsApi ReviewsApi { get; } = new();

        public MyReviewsViewModel ViewModel { get; }

        public async Task<OutboxOperation> MarkConflictAsync(
            Guid reviewId,
            string code,
            DateTimeOffset currentUpdatedAt)
        {
            var operation = Assert.Single(await Outbox.GetOperationsAsync());
            var now = DateTimeOffset.UtcNow;

            await OutboxStore.ClaimAsync(OwnerId, operation.Id, now);
            await OutboxStore.MarkConflictAsync(
                OwnerId,
                operation.Id,
                new OutboxConflict(
                    code,
                    "reviews",
                    reviewId,
                    currentUpdatedAt,
                    false,
                    null),
                409,
                code,
                [code],
                now);

            return (await Outbox.GetOperationsAsync()).Single(candidate => candidate.Id == operation.Id);
        }

        public async Task FailAsync(
            Guid operationId,
            OutboxOperationStatus status,
            int httpStatus,
            string errorCode)
        {
            var now = DateTimeOffset.UtcNow;

            await OutboxStore.ClaimAsync(OwnerId, operationId, now);
            await OutboxStore.MarkAsync(
                OwnerId,
                operationId,
                status,
                httpStatus,
                errorCode,
                [errorCode],
                null,
                now);
        }
    }

    /// <summary>
    /// Подменённый клиент отзывов: страницы и запоминание вызовов.
    /// </summary>
    private sealed class FakeReviewsApi : IReviewsApi
    {
        public int Calls { get; private set; }

        public Func<string?, int, Task<PagedResponse<MyReviewResponse>>> GetMy { get; set; } =
            (_, _) => Task.FromResult(Page([], null));

        public Task<Guid> CreateReviewAsync(
            Guid bookingId,
            int rating,
            string? text,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null) =>
            throw new NotSupportedException("Экран «Мои отзывы» не создаёт отзывы.");

        public Task<PagedResponse<MyReviewResponse>> GetMyReviewsAsync(
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            Calls++;

            return GetMy(cursor, pageSize);
        }

        public Task<UpdateReviewResponse> UpdateReviewAsync(
            Guid reviewId,
            int rating,
            string? text,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException("Экран «Мои отзывы» не правит отзывы.");

        public Task DeleteReviewAsync(
            Guid reviewId,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException("Экран «Мои отзывы» не удаляет отзывы в этом тесте.");
    }

    /// <summary>
    /// Владелец очереди, закреплённый за тестом.
    /// </summary>
    private sealed class FixedOwnerProvider(Guid ownerId) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<Guid?>(ownerId);
    }

    /// <summary>
    /// Движок синхронизации, который только запоминает запрошенные прогоны.
    /// </summary>
    private sealed class RecordingOutboxSync : IOutboxSync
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
