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
/// Проверки экрана правки отзыва: базовая версия и режим «Изменить» из конфликта.
/// </summary>
/// <remarks>
/// Обычная правка несёт версию отзыва, которую видел человек, и по-прежнему ставится в
/// очередь или уходит в API. В режиме конфликта форма заполняется из payload операции,
/// валидируется по обычным правилам и сохраняется через
/// <see cref="IOutboxConflictResolver.EditAndRetryAsync"/>, не создавая вторую операцию.
/// </remarks>
public sealed class EditReviewConflictTests
{
    private const string ConflictUnavailableText = "Изменение не отправлено из-за конфликта.";
    private const string ConflictSaveFailedText = "Изменение не отправлено. Повторите попытку.";

    private static readonly DateTimeOffset BaseVersion =
        new(2026, 11, 15, 10, 30, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ServerVersion =
        new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SaveAsync_WithOutbox_EnqueuesViewedVersion()
    {
        var harness = new Harness();
        var item = ItemOf(updatedAt: BaseVersion);
        harness.ViewModel.Initialize(item);
        harness.ViewModel.Rating = 3;
        harness.ViewModel.Text = "  Новый текст  ";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Outbox.Requests);
        var payload = JsonSerializer.Deserialize<ReviewUpdatePayload>(
            request.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal(item.Id, payload!.ReviewId);
        Assert.Equal(3, payload.Rating);
        Assert.Equal("Новый текст", payload.Text);
        Assert.Equal(BaseVersion, payload.ExpectedUpdatedAt);
        Assert.Equal(1, harness.QueuedCount);
        Assert.Equal(0, harness.ResolvedCount);
    }

    [Fact]
    public async Task SaveAsync_WithOutbox_DefaultUpdatedAt_EnqueuesNullVersion()
    {
        var harness = new Harness();
        harness.ViewModel.Initialize(ItemOf(updatedAt: default(DateTimeOffset)));
        harness.ViewModel.Text = "Новый";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Outbox.Requests);
        var payload = JsonSerializer.Deserialize<ReviewUpdatePayload>(
            request.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Null(payload!.ExpectedUpdatedAt);
    }

    [Fact]
    public async Task SaveAsync_DirectApi_PassesViewedVersion()
    {
        var harness = new Harness(withOutbox: false);
        harness.ViewModel.Initialize(ItemOf(updatedAt: BaseVersion));
        harness.ViewModel.Text = "Новый";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.ReviewsApi.UpdateRequests);
        Assert.Equal(BaseVersion, request.ExpectedUpdatedAt);
        Assert.Equal(1, harness.SavedCount);
    }

    [Fact]
    public async Task SaveAsync_WithOutboxAndResolver_NormalModeStillEnqueues()
    {
        var harness = new Harness();
        harness.ViewModel.Initialize(ItemOf(updatedAt: BaseVersion));
        harness.ViewModel.Text = "Новый";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Single(harness.Outbox.Requests);
        Assert.Empty(harness.Resolver.Calls);
        Assert.Equal(1, harness.QueuedCount);
        Assert.Equal(0, harness.SavedCount);
    }

    [Fact]
    public async Task InitializeConflictAsync_UpdateConflict_FillsPayloadAndServerSnapshot()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.Outbox.Operations.Add(ConflictOperationOf(reviewId, 2, "Мой текст"));

        var initialized = await harness.ViewModel.InitializeConflictAsync(
            harness.Outbox.Operations[0].Id);

        Assert.True(initialized);
        Assert.Equal(2, harness.ViewModel.Rating);
        Assert.Equal("Мой текст", harness.ViewModel.Text);
        Assert.Equal("Серверный мастер", harness.ViewModel.BarberName);
        Assert.NotEmpty(harness.ViewModel.MomentText);
        Assert.Null(harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task SaveAsync_ConflictMode_ResolvesInsteadOfEnqueue()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        var operation = ConflictOperationOf(reviewId, 2, "Мой текст");
        harness.Outbox.Operations.Add(operation);
        Assert.True(await harness.ViewModel.InitializeConflictAsync(operation.Id));

        harness.ViewModel.Rating = 4;
        harness.ViewModel.Text = "  Исправлено  ";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var call = Assert.Single(harness.Resolver.Calls);
        Assert.Equal(operation.Id, call.OperationId);

        var payload = JsonSerializer.Deserialize<ReviewUpdatePayload>(
            call.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal(reviewId, payload!.ReviewId);
        Assert.Equal(4, payload.Rating);
        Assert.Equal("Исправлено", payload.Text);
        Assert.Equal(ServerVersion, payload.ExpectedUpdatedAt);
        Assert.Empty(harness.Outbox.Requests);
        Assert.Equal(1, harness.QueuedCount);
        Assert.Equal(0, harness.SavedCount);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.Equal("Исправлено", harness.ViewModel.NormalizedText);
    }

    [Fact]
    public async Task SaveAsync_ConflictMode_NoRating_ShowsErrorAndDoesNotResolve()
    {
        var harness = new Harness();
        var operation = ConflictOperationOf(Guid.CreateVersion7(), 2, "Мой текст");
        harness.Outbox.Operations.Add(operation);
        Assert.True(await harness.ViewModel.InitializeConflictAsync(operation.Id));
        harness.ViewModel.Rating = 0;

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Оценка должна быть от 1 до 5.", harness.ViewModel.ErrorMessage);
        Assert.Empty(harness.Resolver.Calls);
        Assert.Equal(0, harness.QueuedCount);
    }

    [Fact]
    public async Task SaveAsync_ConflictMode_TooLongText_ShowsErrorAndDoesNotResolve()
    {
        var harness = new Harness();
        var operation = ConflictOperationOf(Guid.CreateVersion7(), 2, "Мой текст");
        harness.Outbox.Operations.Add(operation);
        Assert.True(await harness.ViewModel.InitializeConflictAsync(operation.Id));
        harness.ViewModel.Text = new string('а', 2001);

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(
            "Слишком длинный текст: максимум 2000 символов.",
            harness.ViewModel.ErrorMessage);
        Assert.Empty(harness.Resolver.Calls);
        Assert.Equal(0, harness.QueuedCount);
    }

    [Fact]
    public async Task InitializeConflictAsync_MissingOperation_ReturnsFalseAndShowsError()
    {
        var harness = new Harness();

        var initialized = await harness.ViewModel.InitializeConflictAsync(Guid.CreateVersion7());

        Assert.False(initialized);
        Assert.Equal(ConflictUnavailableText, harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task InitializeConflictAsync_NotConflict_ReturnsFalseAndShowsError()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        var operation = OperationOf(
            reviewId,
            OutboxOperationKind.ReviewUpdate,
            OutboxOperations.UpdateReview(reviewId, 2, "Мой текст", BaseVersion).PayloadJson,
            OutboxOperationStatus.Pending,
            conflict: null);
        harness.Outbox.Operations.Add(operation);

        var initialized = await harness.ViewModel.InitializeConflictAsync(operation.Id);

        Assert.False(initialized);
        Assert.Equal(ConflictUnavailableText, harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task InitializeConflictAsync_NotUpdateKind_ReturnsFalseAndShowsError()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        var operation = OperationOf(
            reviewId,
            OutboxOperationKind.ReviewDelete,
            OutboxOperations.DeleteReview(reviewId, BaseVersion).PayloadJson,
            OutboxOperationStatus.Conflict,
            new OutboxConflict(
                "review.delete.concurrencyConflict",
                "reviews",
                reviewId,
                ServerVersion,
                false,
                null));
        harness.Outbox.Operations.Add(operation);

        var initialized = await harness.ViewModel.InitializeConflictAsync(operation.Id);

        Assert.False(initialized);
        Assert.Equal(ConflictUnavailableText, harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task InitializeConflictAsync_WithoutOutbox_ReturnsFalseAndShowsError()
    {
        var harness = new Harness(withOutbox: false);

        var initialized = await harness.ViewModel.InitializeConflictAsync(Guid.CreateVersion7());

        Assert.False(initialized);
        Assert.Equal(ConflictUnavailableText, harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task InitializeConflictAsync_OutboxReadFails_ReturnsFalseAndShowsError()
    {
        var harness = new Harness();
        harness.Outbox.ThrowOnRead = true;

        var initialized = await harness.ViewModel.InitializeConflictAsync(Guid.CreateVersion7());

        Assert.False(initialized);
        Assert.Equal(ConflictSaveFailedText, harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task SaveAsync_ConflictMode_ResolverReturnsFalse_ShowsErrorAndDoesNotQueue()
    {
        var harness = new Harness();
        var operation = ConflictOperationOf(Guid.CreateVersion7(), 2, "Мой текст");
        harness.Outbox.Operations.Add(operation);
        Assert.True(await harness.ViewModel.InitializeConflictAsync(operation.Id));
        harness.Resolver.Result = false;
        harness.ViewModel.Text = "Исправлено";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(ConflictSaveFailedText, harness.ViewModel.ErrorMessage);
        Assert.Equal(0, harness.QueuedCount);
        Assert.Equal(0, harness.SavedCount);
        Assert.Equal("Исправлено", harness.ViewModel.Text);
    }

    [Fact]
    public async Task SaveAsync_ConflictMode_ResolverThrows_ShowsErrorAndDoesNotCrash()
    {
        var harness = new Harness();
        var operation = ConflictOperationOf(Guid.CreateVersion7(), 2, "Мой текст");
        harness.Outbox.Operations.Add(operation);
        Assert.True(await harness.ViewModel.InitializeConflictAsync(operation.Id));
        harness.Resolver.Throw = new InvalidOperationException("storage down");
        harness.ViewModel.Text = "Исправлено";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(ConflictSaveFailedText, harness.ViewModel.ErrorMessage);
        Assert.Equal(0, harness.QueuedCount);
        Assert.True(harness.ViewModel.CanSave);
        Assert.Equal("Исправлено", harness.ViewModel.Text);
    }

    [Fact]
    public async Task SaveAsync_ConflictMode_WithoutResolver_ShowsErrorAndDoesNotQueue()
    {
        var harness = new Harness(withResolver: false);
        var operation = ConflictOperationOf(Guid.CreateVersion7(), 2, "Мой текст");
        harness.Outbox.Operations.Add(operation);
        Assert.True(await harness.ViewModel.InitializeConflictAsync(operation.Id));
        harness.ViewModel.Text = "Исправлено";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(ConflictSaveFailedText, harness.ViewModel.ErrorMessage);
        Assert.Equal(0, harness.QueuedCount);
    }

    private static MyReviewListItem ItemOf(
        int rating = 5,
        string? text = "Отлично",
        bool isPublished = true,
        DateTimeOffset? updatedAt = null) =>
        new(new MyReviewResponse(
            Guid.CreateVersion7(),
            rating,
            text,
            isPublished,
            new DateTimeOffset(2026, 11, 15, 9, 0, 0, TimeSpan.Zero),
            updatedAt ?? BaseVersion,
            new MyReviewBarberResponse(Guid.CreateVersion7(), "Игорь Мастер"),
            new MyReviewVisitResponse(
                Guid.CreateVersion7(),
                new DateTimeOffset(2026, 11, 15, 10, 30, 0, TimeSpan.Zero),
                "UTC",
                2400m,
                "Стрижка",
                "Барбершоп «Тест»")));

    private static MyReviewResponse ServerReviewOf(Guid reviewId) =>
        new(
            reviewId,
            5,
            "Серверный текст",
            true,
            new DateTimeOffset(2026, 11, 15, 9, 0, 0, TimeSpan.Zero),
            ServerVersion,
            new MyReviewBarberResponse(Guid.CreateVersion7(), "Серверный мастер"),
            new MyReviewVisitResponse(
                Guid.CreateVersion7(),
                new DateTimeOffset(2026, 11, 15, 10, 30, 0, TimeSpan.Zero),
                "UTC",
                2400m,
                "Стрижка",
                "Барбершоп «Тест»"));

    private static OutboxOperation ConflictOperationOf(
        Guid reviewId,
        int rating,
        string? text)
    {
        var payloadJson = OutboxOperations
            .UpdateReview(reviewId, rating, text, BaseVersion)
            .PayloadJson;

        return OperationOf(
            reviewId,
            OutboxOperationKind.ReviewUpdate,
            payloadJson,
            OutboxOperationStatus.Conflict,
            new OutboxConflict(
                "review.update.concurrencyConflict",
                "reviews",
                reviewId,
                ServerVersion,
                false,
                JsonSerializer.Serialize(ServerReviewOf(reviewId), ApiJson.Options)));
    }

    private static OutboxOperation OperationOf(
        Guid reviewId,
        OutboxOperationKind kind,
        string payloadJson,
        OutboxOperationStatus status,
        OutboxConflict? conflict)
    {
        var now = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

        return new OutboxOperation(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            kind,
            OutboxEntityKeys.Review(reviewId),
            payloadJson,
            "key-1",
            status,
            1,
            now,
            now,
            null,
            status == OutboxOperationStatus.Conflict ? 409 : null,
            conflict?.Code,
            conflict is null ? [] : [conflict.Code],
            conflict);
    }

    /// <summary>
    /// Собранный экран: сессия, фальшивые клиент, очередь и резолвер.
    /// </summary>
    private sealed class Harness
    {
        public Harness(bool withOutbox = true, bool withResolver = true)
        {
            Store = new FakeTokenStore
            {
                Tokens = new StoredTokens("access-1", "refresh-1"),
            };
            Session = new TokenSession(Store);

            ViewModel = new EditReviewViewModel(
                ReviewsApi,
                Session,
                outbox: withOutbox ? Outbox : null,
                resolver: withResolver ? Resolver : null);

            ViewModel.Saved += (_, _) => SavedCount++;
            ViewModel.Queued += (_, _) => QueuedCount++;
            Resolver.Resolved += (_, _) => ResolvedCount++;
        }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FakeOutbox Outbox { get; } = new();

        public FakeResolver Resolver { get; } = new();

        public FakeReviewsApi ReviewsApi { get; } = new();

        public EditReviewViewModel ViewModel { get; }

        public int SavedCount { get; private set; }

        public int QueuedCount { get; private set; }

        public int ResolvedCount { get; private set; }
    }

    /// <summary>
    /// Очередь, которая запоминает запросы и отдаёт заданные операции.
    /// </summary>
    private sealed class FakeOutbox : IOutbox
    {
        public List<OutboxEnqueueRequest> Requests { get; } = [];

        public List<OutboxOperation> Operations { get; } = [];

        public bool ThrowOnRead { get; set; }

        public Task<OutboxEnqueueResult> EnqueueAsync(
            OutboxEnqueueRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            Requests.Add(request);

            var now = DateTimeOffset.UtcNow;
            var operation = new OutboxOperation(
                Guid.CreateVersion7(),
                Guid.CreateVersion7(),
                request.Kind,
                request.EntityKey,
                request.PayloadJson,
                request.IdempotencyKey ?? Guid.CreateVersion7().ToString("N"),
                OutboxOperationStatus.Pending,
                0,
                now,
                now,
                null,
                null,
                null,
                []);

            Operations.Add(operation);

            return Task.FromResult(
                new OutboxEnqueueResult(OutboxOperationOutcome.Enqueued, operation));
        }

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            CancellationToken cancellationToken = default) =>
            ThrowOnRead
                ? Task.FromException<IReadOnlyList<OutboxOperation>>(
                    new InvalidOperationException("storage down"))
                : Task.FromResult<IReadOnlyList<OutboxOperation>>(Operations);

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
    /// Резолвер конфликтов, который запоминает вызовы и возвращает заданный результат.
    /// </summary>
    private sealed class FakeResolver : IOutboxConflictResolver
    {
        public List<ResolverCall> Calls { get; } = [];

        public bool Result { get; set; } = true;

        public Exception? Throw { get; set; }

        public event EventHandler? Resolved;

        public Task<bool> RetryMineAsync(
            Guid operationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> EditAndRetryAsync(
            Guid operationId,
            string payloadJson,
            CancellationToken cancellationToken = default)
        {
            Calls.Add(new ResolverCall(operationId, payloadJson));

            if (Throw is not null)
            {
                throw Throw;
            }

            if (Result)
            {
                Resolved?.Invoke(this, EventArgs.Empty);
            }

            return Task.FromResult(Result);
        }
    }

    /// <summary>
    /// Вызов резолвера: операция и payload.
    /// </summary>
    private sealed record ResolverCall(Guid OperationId, string PayloadJson);

    /// <summary>
    /// Подменённый клиент отзывов: правка с запоминанием версии.
    /// </summary>
    private sealed class FakeReviewsApi : IReviewsApi
    {
        public List<UpdateRequest> UpdateRequests { get; } = [];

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
            UpdateRequests.Add(new UpdateRequest(reviewId, rating, text, expectedUpdatedAt));

            return Task.FromResult(new UpdateReviewResponse(false, ServerVersion));
        }

        public Task DeleteReviewAsync(
            Guid reviewId,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException("Экран правки не удаляет отзыв.");
    }

    /// <summary>
    /// Тело правки отзыва с переданной версией.
    /// </summary>
    private sealed record UpdateRequest(
        Guid ReviewId,
        int Rating,
        string? Text,
        DateTimeOffset? ExpectedUpdatedAt);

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
