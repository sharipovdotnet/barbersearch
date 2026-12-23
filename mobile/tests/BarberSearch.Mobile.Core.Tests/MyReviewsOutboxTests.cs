using System.Text.Json;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Reviews.UpdateReview;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Reviews;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки pending-состояния и очереди на экране «Мои отзывы».
/// </summary>
/// <remarks>
/// Экран показывает неподтверждённые операции наложением, не трогая кэш этапа 1: ожидающая
/// правка не меняет статус публикации, удаление не убирает строку до подтверждения, а отказ
/// сервера возвращает подтверждённые значения и даёт повторить или удалить операцию.
/// </remarks>
public sealed class MyReviewsOutboxTests
{
    private const string ConflictText = "Отзыв изменился в другой вкладке — обновите список.";
    private const string NotFoundText = "Отзыв больше не существует.";
    private const string DeleteForbiddenText = "Удалить отзыв может только его автор.";

    [Fact]
    public async Task InitializeAsync_PendingCreate_ShowsCardWithoutServerRow()
    {
        var harness = new Harness();
        var bookingId = Guid.CreateVersion7();
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.CreateReview(bookingId, 4, "Отличный мастер"));

        await harness.ViewModel.InitializeAsync();

        var card = Assert.Single(harness.ViewModel.PendingCreates);
        Assert.Equal(4, card.Rating);
        Assert.Equal("Отличный мастер", card.Text);
        Assert.Equal("★★★★☆", card.Stars);
        Assert.Equal("4 / 5", card.RatingText);
        Assert.Equal("Отличный мастер", card.BodyText);
        Assert.Equal("Ожидает отправки", card.PendingStatusText);
        Assert.True(card.HasPendingOperation);
        Assert.False(card.HasPendingFailure);
        Assert.Null(card.PendingFailureText);
        Assert.True(harness.ViewModel.HasPendingCreates);
        Assert.Empty(harness.ViewModel.Items);
        Assert.False(harness.ViewModel.ShowEmptyState);
    }

    [Fact]
    public async Task EnqueueAsync_DeleteReviewWithBaseVersion_PayloadContainsVersion()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        var version = new DateTimeOffset(2026, 11, 15, 10, 30, 0, TimeSpan.Zero);

        var enqueued = await harness.Outbox.EnqueueAsync(
            OutboxOperations.DeleteReview(reviewId, version));

        Assert.Equal(OutboxOperationOutcome.Enqueued, enqueued.Outcome);

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        var payload = JsonSerializer.Deserialize<ReviewDeletePayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal(reviewId, payload!.ReviewId);
        Assert.Equal(version, payload.ExpectedUpdatedAt);
    }

    [Fact]
    public async Task InitializeAsync_PendingCreateWithoutText_ShowsNoComment()
    {
        var harness = new Harness();
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.CreateReview(Guid.CreateVersion7(), 5, null));

        await harness.ViewModel.InitializeAsync();

        var card = Assert.Single(harness.ViewModel.PendingCreates);
        Assert.Equal("Без комментария.", card.BodyText);
        Assert.Null(card.Text);
    }

    [Fact]
    public async Task InitializeAsync_PendingUpdate_ShowsNewValuesWithServerStatus()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, rating: 5, text: "Старый", isPublished: true)], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый"));

        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal(2, item.Rating);
        Assert.Equal("Новый", item.Text);
        Assert.Equal("Новый", item.BodyText);
        Assert.Equal("★★☆☆☆", item.Stars);
        Assert.Equal("Опубликован", item.StatusText);
        Assert.True(item.IsPublished);
        Assert.True(item.HasPendingOperation);
        Assert.Equal("Ожидает отправки", item.PendingStatusText);
        Assert.False(item.HasPendingFailure);
        Assert.False(item.CanModify);
        Assert.NotNull(item.PendingOperationId);
    }

    [Fact]
    public async Task InitializeAsync_PendingUpdateWithoutText_ShowsNoComment()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, rating: 5, text: "Старый", isPublished: true)], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 3, null));

        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal(3, item.Rating);
        Assert.Null(item.Text);
        Assert.Equal("Без комментария.", item.BodyText);
        Assert.Equal("Опубликован", item.StatusText);
    }

    [Fact]
    public async Task DeleteAsync_Pending_KeepsRowAndShowsNoBanner()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf(reviewId)], null));
        await harness.ViewModel.InitializeAsync();

        var error = await harness.ViewModel.DeleteAsync(harness.ViewModel.Items[0]);

        Assert.Null(error);
        Assert.Single(harness.ViewModel.Items);
        Assert.Null(harness.ViewModel.Announcement);
        Assert.Equal(0, harness.ReviewsApi.DeleteCalls);

        var item = harness.ViewModel.Items[0];
        Assert.True(item.HasPendingOperation);
        Assert.Equal("Ожидает отправки", item.PendingStatusText);
        Assert.False(item.CanModify);

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        Assert.Equal(OutboxOperationKind.ReviewDelete, operation.Kind);
        Assert.Equal(OutboxEntityKeys.Review(reviewId), operation.EntityKey);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_DeleteCompleted_RemovesRowAndShowsBanner()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf(reviewId)], null));
        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.DeleteAsync(harness.ViewModel.Items[0]);

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        var snapshot = await harness.CompleteAsync(operation.Id);
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([], null));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, snapshot));

        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal("Отзыв удалён.", harness.ViewModel.Announcement);
        Assert.Equal(2, harness.ReviewsApi.Calls);
        Assert.True(harness.ViewModel.ShowEmptyState);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_DeleteNotFoundCompleted_RemovesRow()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf(reviewId)], null));
        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.DeleteAsync(harness.ViewModel.Items[0]);

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        var snapshot = await harness.MarkCompletedAsync(operation.Id, 404, "review.notFound");
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([], null));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, snapshot));

        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal("Отзыв удалён.", harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_UpdateCompleted_RereadsServerPublicationStatus()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, rating: 5, text: "Старый", isPublished: true)], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый"));
        await harness.ViewModel.InitializeAsync();

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        var snapshot = await harness.CompleteAsync(operation.Id);
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, rating: 2, text: "Новый", isPublished: false)], null));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, snapshot));

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal(2, item.Rating);
        Assert.Equal("Новый", item.Text);
        Assert.False(item.IsPublished);
        Assert.Equal("На модерации", item.StatusText);
        Assert.False(item.HasPendingOperation);
        Assert.True(item.CanModify);
        Assert.Equal("Отзыв обновлён.", harness.ViewModel.Announcement);
        Assert.Equal(2, harness.ReviewsApi.Calls);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_UpdateCompletedRereadFails_KeepsConfirmedValues()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, rating: 5, text: "Старый", isPublished: true)], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый"));
        await harness.ViewModel.InitializeAsync();

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        var snapshot = await harness.CompleteAsync(operation.Id);
        harness.ReviewsApi.GetMy = (_, _) =>
            Task.FromException<PagedResponse<MyReviewResponse>>(
                new HttpRequestException("refused"));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, snapshot));

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal(2, item.Rating);
        Assert.Equal("Новый", item.Text);
        Assert.False(item.HasPendingOperation);
        Assert.True(item.CanModify);
        Assert.Equal("Отзыв обновлён.", harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CreateCompleted_ReplacesCardWithServerRow()
    {
        var harness = new Harness();
        var bookingId = Guid.CreateVersion7();
        await harness.Outbox.EnqueueAsync(OutboxOperations.CreateReview(bookingId, 4, "Отлично"));
        await harness.ViewModel.InitializeAsync();
        Assert.Single(harness.ViewModel.PendingCreates);

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        var snapshot = await harness.CompleteAsync(operation.Id);
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf()], null));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, snapshot));

        Assert.Empty(harness.ViewModel.PendingCreates);
        Assert.Single(harness.ViewModel.Items);
        Assert.False(harness.ViewModel.HasPendingCreates);
        Assert.Equal(2, harness.ReviewsApi.Calls);
    }

    [Fact]
    public async Task RefreshPendingAsync_FailedUpdate_ShowsServerValuesAndConflictReason()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, rating: 5, text: "Старый", isPublished: true)], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый"));
        await harness.ViewModel.InitializeAsync();
        Assert.True(harness.ViewModel.Items[0].HasPendingOperation);

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        var failed = await harness.FailAsync(
            operation.Id,
            OutboxOperationStatus.Failed,
            409,
            "review.update.concurrencyConflict");
        await harness.ViewModel.RefreshPendingAsync();

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal(5, item.Rating);
        Assert.Equal("Старый", item.Text);
        Assert.Equal("Старый", item.BodyText);
        Assert.Equal("Опубликован", item.StatusText);
        Assert.True(item.HasPendingOperation);
        Assert.True(item.HasPendingFailure);
        Assert.Equal("Не отправлено", item.PendingStatusText);
        Assert.Equal(ConflictText, item.PendingFailureText);
        Assert.Equal(failed.Id, item.PendingOperationId);
        Assert.False(item.CanModify);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_UpdateConflictFailed_RereadsServerValues()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, rating: 5, text: "Старый", isPublished: true)], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый"));
        await harness.ViewModel.InitializeAsync();

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        var failed = await harness.FailAsync(
            operation.Id,
            OutboxOperationStatus.Failed,
            409,
            "review.update.concurrencyConflict");
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, rating: 4, text: "Изменено в другой вкладке", isPublished: true)], null));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed));

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal(4, item.Rating);
        Assert.Equal("Изменено в другой вкладке", item.Text);
        Assert.Equal(2, harness.ReviewsApi.Calls);
        Assert.True(item.HasPendingFailure);
        Assert.Equal(ConflictText, item.PendingFailureText);
    }

    [Fact]
    public async Task RefreshPendingAsync_FailedUpdateNotFound_ShowsNotFoundText()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, rating: 5, text: "Старый")], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый"));
        await harness.ViewModel.InitializeAsync();

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        var failed = await harness.FailAsync(
            operation.Id,
            OutboxOperationStatus.Failed,
            404,
            "review.notFound");
        await harness.ViewModel.RefreshPendingAsync();

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Старый", item.Text);
        Assert.True(item.HasPendingFailure);
        Assert.Equal(NotFoundText, item.PendingFailureText);
        Assert.False(item.CanModify);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed));

        // 404 правки не перечитывает список: строка остаётся с причиной и действиями.
        Assert.Equal(1, harness.ReviewsApi.Calls);
        Assert.Single(harness.ViewModel.Items);
    }

    [Fact]
    public async Task RefreshPendingAsync_FailedUpdateForbidden_ShowsExistingAuthorText()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf(reviewId)], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый"));
        await harness.ViewModel.InitializeAsync();

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        await harness.FailAsync(
            operation.Id,
            OutboxOperationStatus.Failed,
            403,
            "auth.forbidden");
        await harness.ViewModel.RefreshPendingAsync();

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Править отзыв может только его автор.", item.PendingFailureText);
    }

    [Fact]
    public async Task RefreshPendingAsync_FailedDeleteForbidden_KeepsRowAndShowsAuthorText()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf(reviewId)], null));
        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.DeleteAsync(harness.ViewModel.Items[0]);

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        await harness.FailAsync(
            operation.Id,
            OutboxOperationStatus.Failed,
            403,
            "auth.forbidden");
        await harness.ViewModel.RefreshPendingAsync();

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.True(item.HasPendingFailure);
        Assert.Equal(DeleteForbiddenText, item.PendingFailureText);
        Assert.Equal("Не отправлено", item.PendingStatusText);
        Assert.False(item.CanModify);
    }

    [Fact]
    public async Task RefreshPendingAsync_FailedCreate_ShowsFailureOnCard()
    {
        var harness = new Harness();
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.CreateReview(Guid.CreateVersion7(), 5, "Отлично"));
        await harness.ViewModel.InitializeAsync();

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        await harness.FailAsync(
            operation.Id,
            OutboxOperationStatus.Failed,
            409,
            "review.add.uniqueViolation");
        await harness.ViewModel.RefreshPendingAsync();

        var card = Assert.Single(harness.ViewModel.PendingCreates);
        Assert.True(card.HasPendingFailure);
        Assert.Equal("Не отправлено", card.PendingStatusText);
        Assert.Equal(
            "По этой записи уже есть отзыв — второй оставить нельзя.",
            card.PendingFailureText);
        Assert.Equal(5, card.Rating);
        Assert.Equal("Отлично", card.BodyText);
    }

    [Fact]
    public async Task RetryOperationAsync_FailedUpdate_ReturnsPendingState()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf(reviewId)], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый"));
        await harness.ViewModel.InitializeAsync();

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        await harness.FailAsync(
            operation.Id,
            OutboxOperationStatus.Failed,
            500,
            "internal.database");
        await harness.ViewModel.RefreshPendingAsync();
        Assert.True(harness.ViewModel.Items[0].HasPendingFailure);

        await harness.ViewModel.RetryOperationAsync(operation.Id);

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.False(item.HasPendingFailure);
        Assert.Equal("Ожидает отправки", item.PendingStatusText);
        Assert.Equal(2, item.Rating);
        Assert.Contains(OutboxSyncTrigger.ManualRetry, harness.Sync.Triggers);
    }

    [Fact]
    public async Task DeleteOperationAsync_FailedUpdate_RestoresServerValuesAndActions()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, rating: 5, text: "Старый")], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый"));
        await harness.ViewModel.InitializeAsync();

        var operation = Assert.Single(await harness.Outbox.GetOperationsAsync());
        await harness.FailAsync(
            operation.Id,
            OutboxOperationStatus.Failed,
            403,
            "auth.forbidden");
        await harness.ViewModel.RefreshPendingAsync();

        await harness.ViewModel.DeleteOperationAsync(operation.Id);

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.False(item.HasPendingOperation);
        Assert.False(item.HasPendingFailure);
        Assert.Equal("Старый", item.Text);
        Assert.True(item.CanModify);
        Assert.Empty(await harness.Outbox.GetOperationsAsync());
    }

    [Fact]
    public async Task EditCommand_WithPendingOperation_DoesNotRaiseEditRequested()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf(reviewId)], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый"));
        await harness.ViewModel.InitializeAsync();

        MyReviewListItem? requested = null;
        harness.ViewModel.EditRequested += (_, item) => requested = item;

        harness.ViewModel.EditCommand.Execute(harness.ViewModel.Items[0]);

        Assert.Null(requested);
    }

    [Fact]
    public async Task RefreshAsync_WithOutbox_RequestsPullToRefreshSync()
    {
        var harness = new Harness();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([], null));
        await harness.ViewModel.InitializeAsync();

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Contains(OutboxSyncTrigger.PullToRefresh, harness.Sync.Triggers);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_ConcurrentCompletions_ReadsOneAtATime()
    {
        var harness = new Harness();
        var firstReviewId = Guid.CreateVersion7();
        var secondReviewId = Guid.CreateVersion7();
        var firstReview = ReviewOf(firstReviewId, text: "Первый");
        var secondReview = ReviewOf(secondReviewId, text: "Второй");
        var gate = new TaskCompletionSource<PagedResponse<MyReviewResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        harness.ReviewsApi.GetMy = (_, _) =>
        {
            calls++;

            return calls == 1
                ? Task.FromResult(Page([firstReview, secondReview], null))
                : calls == 2
                    ? gate.Task
                    : Task.FromResult(Page([firstReview, secondReview], null));
        };

        await harness.Outbox.EnqueueAsync(OutboxOperations.UpdateReview(firstReviewId, 4, "Первый"));
        await harness.Outbox.EnqueueAsync(OutboxOperations.UpdateReview(secondReviewId, 4, "Второй"));
        await harness.ViewModel.InitializeAsync();

        var operations = await harness.Outbox.GetOperationsAsync();
        var first = await harness.CompleteAsync(
            operations.Single(op => op.EntityKey == OutboxEntityKeys.Review(firstReviewId)).Id);
        var second = await harness.CompleteAsync(
            operations.Single(op => op.EntityKey == OutboxEntityKeys.Review(secondReviewId)).Id);

        var firstRead = harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, first));
        var secondRead = harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, second));

        await secondRead;

        // Второе событие во время чтения не запускает параллельный запрос.
        Assert.Equal(2, calls);

        gate.SetResult(Page([firstReview, secondReview], null));
        await firstRead;

        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task DeleteAsync_OutboxNull_RemovesRowDirectly()
    {
        var harness = new Harness(withOutbox: false);
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf()], null));
        await harness.ViewModel.InitializeAsync();

        var error = await harness.ViewModel.DeleteAsync(harness.ViewModel.Items[0]);

        Assert.Null(error);
        Assert.Equal(1, harness.ReviewsApi.DeleteCalls);
        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal("Отзыв удалён.", harness.ViewModel.Announcement);
    }

    private static PagedResponse<MyReviewResponse> Page(
        IReadOnlyList<MyReviewResponse> items,
        string? nextCursor) =>
        new(items, nextCursor);

    private static MyReviewResponse ReviewOf(
        Guid? id = null,
        int rating = 5,
        string? text = "Отлично",
        bool isPublished = true) =>
        new(
            id ?? Guid.CreateVersion7(),
            rating,
            text,
            isPublished,
            new DateTimeOffset(2026, 11, 15, 10, 30, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 15, 10, 30, 0, TimeSpan.Zero),
            new MyReviewBarberResponse(Guid.CreateVersion7(), "Игорь Мастер"),
            new MyReviewVisitResponse(
                Guid.CreateVersion7(),
                new DateTimeOffset(2026, 11, 15, 10, 30, 0, TimeSpan.Zero),
                "UTC",
                2400m,
                "Стрижка",
                "Барбершоп «Тест»"));

    /// <summary>
    /// Собранный экран с настоящей очередью поверх хранилища в памяти.
    /// </summary>
    private sealed class Harness
    {
        public Harness(bool withOutbox = true)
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

            ViewModel = withOutbox
                ? new MyReviewsViewModel(ReviewsApi, Session, outbox: Outbox, outboxSync: Sync)
                : new MyReviewsViewModel(ReviewsApi, Session);
        }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public Guid OwnerId { get; }

        public InMemoryOutboxStore OutboxStore { get; }

        public RecordingOutboxSync Sync { get; }

        public OutboxService Outbox { get; }

        public FakeReviewsApi ReviewsApi { get; } = new();

        public MyReviewsViewModel ViewModel { get; }

        public async Task<OutboxOperation> FailAsync(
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

            return (await Outbox.GetOperationsAsync()).Single(operation => operation.Id == operationId);
        }

        public async Task<OutboxOperation> CompleteAsync(Guid operationId) =>
            await OutboxStore.CompleteAsync(OwnerId, operationId)
            ?? throw new InvalidOperationException("Операция не найдена.");

        public async Task<OutboxOperation> MarkCompletedAsync(
            Guid operationId,
            int httpStatus,
            string errorCode)
        {
            var now = DateTimeOffset.UtcNow;

            await OutboxStore.ClaimAsync(OwnerId, operationId, now);
            await OutboxStore.MarkAsync(
                OwnerId,
                operationId,
                OutboxOperationStatus.Pending,
                httpStatus,
                errorCode,
                [errorCode],
                null,
                now);

            return await CompleteAsync(operationId);
        }
    }

    /// <summary>
    /// Подменённый клиент отзывов: страницы и прямое удаление для старого пути.
    /// </summary>
    private sealed class FakeReviewsApi : IReviewsApi
    {
        public int Calls { get; private set; }

        public int DeleteCalls { get; private set; }

        public List<string?> Cursors { get; } = [];

        public Func<string?, int, Task<PagedResponse<MyReviewResponse>>> GetMy { get; set; } =
            (_, _) => Task.FromResult(Page([], null));

        public Func<Guid, Task> Delete { get; set; } = _ => Task.CompletedTask;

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
            Cursors.Add(cursor);

            return GetMy(cursor, pageSize);
        }

        public Task<UpdateReviewResponse> UpdateReviewAsync(
            Guid reviewId,
            int rating,
            string? text,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException("Экран «Мои отзывы» не правит отзывы.");

        public Task DeleteReviewAsync(Guid reviewId, CancellationToken cancellationToken = default, DateTimeOffset? expectedUpdatedAt = null)
        {
            DeleteCalls++;

            return Delete(reviewId);
        }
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
