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
/// Проверки постановки правки отзыва в очередь на экране «Изменить отзыв».
/// </summary>
/// <remarks>
/// При включённой очереди экран не получает ответ сервера: операция <c>ReviewUpdate</c>
/// ставится, поднимается событие <see cref="EditReviewViewModel.Queued"/>, а
/// <see cref="EditReviewViewModel.Saved"/> не имитируется. Проверки валидации и старого
/// прямого пути остаются прежними.
/// </remarks>
public sealed class EditReviewOutboxTests
{
    private const string SaveFailedText = "Не удалось сохранить отзыв.";

    [Fact]
    public async Task SaveAsync_WithOutbox_EnqueuesUpdateAndRaisesQueued()
    {
        var harness = new Harness();
        var item = ItemOf(rating: 5, text: "Старый");
        harness.ViewModel.Initialize(item);
        harness.ViewModel.Rating = 3;
        harness.ViewModel.Text = "  Новый текст  ";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(0, harness.SavedCount);
        Assert.Equal(1, harness.QueuedCount);
        Assert.Equal("Новый текст", harness.ViewModel.NormalizedText);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.Equal(0, harness.ReviewsApi.UpdateCalls);

        var request = Assert.Single(harness.Outbox.Requests);
        var expected = OutboxOperations.UpdateReview(item.Id, 3, "Новый текст", item.UpdatedAt);
        Assert.Equal(expected.Kind, request.Kind);
        Assert.Equal(expected.EntityKey, request.EntityKey);
        Assert.Equal(expected.PayloadJson, request.PayloadJson);
    }

    [Fact]
    public async Task EnqueueAsync_UpdateReviewWithBaseVersion_PreservesVersionOnMerge()
    {
        var store = new InMemoryOutboxStore();
        var ownerId = Guid.NewGuid();
        var reviewId = Guid.NewGuid();
        var version = new DateTimeOffset(2026, 11, 15, 10, 30, 0, TimeSpan.Zero);

        var first = await store.EnqueueAsync(
            ownerId,
            OutboxOperations.UpdateReview(reviewId, 3, "первый", version)
                with { IdempotencyKey = "key-1" },
            version);
        var second = await store.EnqueueAsync(
            ownerId,
            OutboxOperations.UpdateReview(reviewId, 5, "второй", version.AddHours(1))
                with { IdempotencyKey = "key-2" },
            version.AddMinutes(1));

        Assert.Equal(first.Id, second.Id);

        var payload = JsonSerializer.Deserialize<ReviewUpdatePayload>(
            second.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal(5, payload!.Rating);
        Assert.Equal("второй", payload.Text);
        Assert.Equal(version, payload.ExpectedUpdatedAt);
        Assert.Equal("key-1", second.IdempotencyKey);
    }

    [Fact]
    public async Task SaveAsync_WithOutbox_NoRating_ShowsErrorAndDoesNotEnqueue()
    {
        var harness = new Harness();
        harness.ViewModel.Initialize(ItemOf());
        harness.ViewModel.Rating = 0;

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Оценка должна быть от 1 до 5.", harness.ViewModel.ErrorMessage);
        Assert.Empty(harness.Outbox.Requests);
        Assert.Equal(0, harness.QueuedCount);
        Assert.Equal(0, harness.SavedCount);
    }

    [Fact]
    public async Task SaveAsync_WithOutbox_TooLongText_ShowsErrorAndDoesNotEnqueue()
    {
        var harness = new Harness();
        harness.ViewModel.Initialize(ItemOf());
        harness.ViewModel.Text = new string('а', 2001);

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(
            "Слишком длинный текст: максимум 2000 символов.",
            harness.ViewModel.ErrorMessage);
        Assert.Empty(harness.Outbox.Requests);
        Assert.Equal(0, harness.QueuedCount);
    }

    [Fact]
    public async Task SaveAsync_WithOutbox_WhitespaceText_EnqueuesNullText()
    {
        var harness = new Harness();
        var item = ItemOf(rating: 5, text: "Старый");
        harness.ViewModel.Initialize(item);
        harness.ViewModel.Text = "   ";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Outbox.Requests);
        var expected = OutboxOperations.UpdateReview(item.Id, 5, null, item.UpdatedAt);
        Assert.Equal(expected.PayloadJson, request.PayloadJson);
        Assert.Null(harness.ViewModel.NormalizedText);
        Assert.Equal(1, harness.QueuedCount);
    }

    [Fact]
    public async Task SaveAsync_WithOutbox_StorageUnavailable_ShowsSaveFailureAndKeepsForm()
    {
        var harness = new Harness();
        harness.Outbox.Outcome = OutboxOperationOutcome.StorageUnavailable;
        harness.ViewModel.Initialize(ItemOf(text: "Старый"));
        harness.ViewModel.Text = "Новый";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(SaveFailedText, harness.ViewModel.ErrorMessage);
        Assert.Equal(0, harness.QueuedCount);
        Assert.Equal(0, harness.SavedCount);
        Assert.Equal("Новый", harness.ViewModel.Text);
        Assert.True(harness.ViewModel.CanSave);
    }

    [Fact]
    public async Task SaveAsync_WithOutbox_NoSessionWhileAuthenticated_EndsSession()
    {
        var harness = new Harness();
        harness.Outbox.Outcome = OutboxOperationOutcome.NoSession;
        await harness.Session.EnsureLoadedAsync();
        harness.ViewModel.Initialize(ItemOf());
        harness.ViewModel.Text = "Новый";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.Equal(0, harness.QueuedCount);
        Assert.Equal(0, harness.SavedCount);
        Assert.Equal("Новый", harness.ViewModel.Text);
    }

    [Fact]
    public async Task SaveAsync_WithOutbox_NoSessionWhenSignedOut_EndsSession()
    {
        var harness = new Harness(withTokens: false);
        harness.Outbox.Outcome = OutboxOperationOutcome.NoSession;
        harness.ViewModel.Initialize(ItemOf());

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.False(harness.Session.IsAuthenticated);
        Assert.Equal(0, harness.QueuedCount);
        Assert.Equal(0, harness.SavedCount);
        Assert.Null(harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task SaveAsync_WithOutbox_DoubleTap_EnqueuesOnce()
    {
        var harness = new Harness();
        harness.ViewModel.Initialize(ItemOf());
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Outbox.EnqueueGate = gate;

        var first = harness.ViewModel.SaveCommand.ExecuteAsync(null);
        var second = harness.ViewModel.SaveCommand.ExecuteAsync(null);

        gate.SetResult();
        await Task.WhenAll(first, second);

        Assert.Single(harness.Outbox.Requests);
        Assert.Equal(1, harness.QueuedCount);
    }

    [Fact]
    public async Task SaveAsync_OutboxNull_UsesDirectApiAndRaisesSaved()
    {
        var harness = new Harness(withOutbox: false);
        var item = ItemOf(rating: 5, text: "Старый");
        harness.ViewModel.Initialize(item);
        harness.ViewModel.Rating = 4;
        harness.ViewModel.Text = "Новый";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(1, harness.ReviewsApi.UpdateCalls);
        Assert.Equal(1, harness.SavedCount);
        Assert.Equal(0, harness.QueuedCount);
        Assert.NotNull(harness.ViewModel.NormalizedText);
        Assert.Equal("Новый", harness.ViewModel.NormalizedText);
    }

    private static MyReviewListItem ItemOf(
        int rating = 5,
        string? text = "Отлично",
        bool isPublished = true) =>
        new(new MyReviewResponse(
            Guid.CreateVersion7(),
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
                "Барбершоп «Тест»")));

    /// <summary>
    /// Собранный экран: сессия, фальшивый клиент и очередь с настраиваемым исходом.
    /// </summary>
    private sealed class Harness
    {
        public Harness(bool withTokens = true, bool withOutbox = true)
        {
            Store = new FakeTokenStore
            {
                Tokens = withTokens ? new StoredTokens("access-1", "refresh-1") : null,
            };
            Session = new TokenSession(Store);

            ViewModel = withOutbox
                ? new EditReviewViewModel(ReviewsApi, Session, outbox: Outbox)
                : new EditReviewViewModel(ReviewsApi, Session);

            ViewModel.Saved += (_, _) => SavedCount++;
            ViewModel.Queued += (_, _) => QueuedCount++;
        }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FakeOutbox Outbox { get; } = new();

        public FakeReviewsApi ReviewsApi { get; } = new();

        public EditReviewViewModel ViewModel { get; }

        public int SavedCount { get; private set; }

        public int QueuedCount { get; private set; }
    }

    /// <summary>
    /// Очередь, которая только запоминает запросы и возвращает заданный исход.
    /// </summary>
    private sealed class FakeOutbox : IOutbox
    {
        public List<OutboxEnqueueRequest> Requests { get; } = [];

        public List<OutboxOperation> Operations { get; } = [];

        public OutboxOperationOutcome Outcome { get; set; } = OutboxOperationOutcome.Enqueued;

        public TaskCompletionSource? EnqueueGate { get; set; }

        public async Task<OutboxEnqueueResult> EnqueueAsync(
            OutboxEnqueueRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            Requests.Add(request);

            if (EnqueueGate is not null)
            {
                await EnqueueGate.Task;
            }

            if (Outcome != OutboxOperationOutcome.Enqueued)
            {
                return new OutboxEnqueueResult(Outcome, null);
            }

            var now = DateTimeOffset.UtcNow;
            var operation = new OutboxOperation(
                Guid.NewGuid(),
                Guid.NewGuid(),
                request.Kind,
                request.EntityKey,
                request.PayloadJson,
                request.IdempotencyKey ?? Guid.NewGuid().ToString("N"),
                OutboxOperationStatus.Pending,
                0,
                now,
                now,
                null,
                null,
                null,
                []);

            Operations.Add(operation);

            return new OutboxEnqueueResult(OutboxOperationOutcome.Enqueued, operation);
        }

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OutboxOperation>>(Operations);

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
            Task.FromResult(false);

        public Task<bool> DeleteAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<int> CountUnsentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Operations.Count);
    }

    /// <summary>
    /// Подменённый клиент отзывов: правка с запоминанием вызовов.
    /// </summary>
    private sealed class FakeReviewsApi : IReviewsApi
    {
        public int UpdateCalls { get; private set; }

        public Func<Guid, int, string?, Task<UpdateReviewResponse>> Update { get; set; } =
            (_, _, _) => Task.FromResult(new UpdateReviewResponse(false, DateTimeOffset.UtcNow));

        public Task<Guid> CreateReviewAsync(
            Guid bookingId,
            int rating,
            string? text,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null) =>
            throw new NotSupportedException("Экран правки не создаёт отзывы.");

        public Task<PagedResponse<MyReviewResponse>> GetMyReviewsAsync(
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран правки не читает список отзывов.");

        public Task<UpdateReviewResponse> UpdateReviewAsync(
            Guid reviewId,
            int rating,
            string? text,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null)
        {
            UpdateCalls++;

            return Update(reviewId, rating, text);
        }

        public Task DeleteReviewAsync(Guid reviewId, CancellationToken cancellationToken = default, DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException("Экран правки не удаляет отзыв.");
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
