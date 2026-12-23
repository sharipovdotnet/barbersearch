using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Reviews.UpdateReview;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Reviews;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Экран «Отзыв о визите» с очередью: создание отзыва ставится в outbox, экран закрывается
/// событием <c>Queued</c>, а <c>Submitted</c> и «Отзыв отправлен» не появляются до ответа
/// сервера.
/// </summary>
/// <remarks>
/// Очередь настоящая — <see cref="OutboxService"/> над <see cref="InMemoryOutboxStore"/>; API
/// отзывов подменён. События очереди ViewModel получает напрямую методом
/// <see cref="ReviewBookingViewModel.OnOutboxChangedAsync"/>.
/// </remarks>
public sealed class ReviewBookingOutboxTests
{
    private static readonly Guid UserId = Guid.Parse("9e500000-0000-4000-8000-000000000001");
    private static readonly Guid BookingId = Guid.Parse("9e500000-0000-4000-8000-000000000011");
    private static readonly Guid ProfileId = Guid.Parse("9e500000-0000-4000-8000-000000000002");
    private static readonly Guid BarberServiceId = Guid.Parse("9e500000-0000-4000-8000-000000000003");
    private static readonly Guid SalonId = Guid.Parse("9e500000-0000-4000-8000-000000000004");

    private static readonly DateTimeOffset Now = new(2026, 11, 15, 18, 30, 0, TimeSpan.Zero);

    private const string SessionExpiredText = "Сессия истекла — войдите снова.";
    private const string SubmitFailedText = "Не удалось отправить отзыв.";
    private const string AlreadyReviewedText = "По этой записи уже есть отзыв — второй оставить нельзя.";

    [Fact]
    public async Task SubmitAsync_WithOutbox_EnqueuesReviewAndRaisesQueuedNotSubmitted()
    {
        var harness = new Harness();
        harness.ViewModel.SelectRatingCommand.Execute(4);
        harness.ViewModel.Text = "  Отличная стрижка  ";

        var submitted = 0;
        var queued = 0;
        harness.ViewModel.Submitted += (_, _) => submitted++;
        harness.ViewModel.Queued += (_, _) => queued++;

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Empty(harness.Api.Requests);
        Assert.Equal(0, submitted);
        Assert.Equal(1, queued);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.IsSubmitting);
        Assert.False(harness.Item.HasReview);
        Assert.False(harness.Item.ShowReviewSent);

        var operation = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));

        Assert.Equal(OutboxOperationKind.ReviewCreate, operation.Kind);
        Assert.Equal(OutboxEntityKeys.Booking(BookingId), operation.EntityKey);
        Assert.False(string.IsNullOrWhiteSpace(operation.IdempotencyKey));

        var payload = System.Text.Json.JsonSerializer.Deserialize<ReviewCreatePayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal(BookingId, payload!.BookingId);
        Assert.Equal(4, payload.Rating);
        Assert.Equal("Отличная стрижка", payload.Text);
        Assert.Contains(OutboxSyncTrigger.Enqueue, harness.Sync.Triggers);
    }

    [Fact]
    public async Task SubmitAsync_WithoutOutbox_UsesDirectApiAndRaisesSubmitted()
    {
        var harness = new Harness(withOutbox: false);
        harness.ViewModel.SelectRatingCommand.Execute(5);
        harness.ViewModel.Text = "Отлично";

        var submitted = 0;
        var queued = 0;
        harness.ViewModel.Submitted += (_, _) => submitted++;
        harness.ViewModel.Queued += (_, _) => queued++;

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(1, submitted);
        Assert.Equal(0, queued);
        Assert.Null(harness.ViewModel.ErrorMessage);

        var request = Assert.Single(harness.Api.Requests);

        Assert.Equal(BookingId, request.BookingId);
        Assert.Equal(5, request.Rating);
        Assert.Equal("Отлично", request.Text);
        Assert.Null(request.IdempotencyKey);
    }

    [Fact]
    public async Task SubmitAsync_NoRating_MakesNoOutboxRequest()
    {
        var harness = new Harness();

        var queued = 0;
        harness.ViewModel.Queued += (_, _) => queued++;

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal("Поставьте оценку от 1 до 5.", harness.ViewModel.ErrorMessage);
        Assert.Equal(0, queued);
        Assert.Empty(await harness.OutboxStore.GetOperationsAsync(UserId));
        Assert.Empty(harness.Api.Requests);
    }

    [Fact]
    public async Task SubmitAsync_NoSession_ShowsSessionExpiredAndKeepsForm()
    {
        var stub = new StubOutbox(new OutboxEnqueueResult(OutboxOperationOutcome.NoSession, null));
        var harness = new Harness(viewModelOutbox: stub);
        harness.ViewModel.SelectRatingCommand.Execute(4);
        harness.ViewModel.Text = "Хорошо";

        var queued = 0;
        var submitted = 0;
        harness.ViewModel.Queued += (_, _) => queued++;
        harness.ViewModel.Submitted += (_, _) => submitted++;

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(SessionExpiredText, harness.ViewModel.ErrorMessage);
        Assert.Equal(0, queued);
        Assert.Equal(0, submitted);
        Assert.Equal(4, harness.ViewModel.Rating);
        Assert.Equal("Хорошо", harness.ViewModel.Text);
        Assert.False(harness.ViewModel.IsSubmitting);
        Assert.Single(stub.Requests);
        Assert.Empty(harness.Api.Requests);
    }

    [Fact]
    public async Task SubmitAsync_StorageUnavailable_ShowsSaveErrorAndKeepsForm()
    {
        var stub = new StubOutbox(
            new OutboxEnqueueResult(OutboxOperationOutcome.StorageUnavailable, null));
        var harness = new Harness(viewModelOutbox: stub);
        harness.ViewModel.SelectRatingCommand.Execute(5);
        harness.ViewModel.Text = "Отлично";

        var queued = 0;
        harness.ViewModel.Queued += (_, _) => queued++;

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(SubmitFailedText, harness.ViewModel.ErrorMessage);
        Assert.Equal(0, queued);
        Assert.Equal(5, harness.ViewModel.Rating);
        Assert.Equal("Отлично", harness.ViewModel.Text);
        Assert.False(harness.ViewModel.IsSubmitting);
        Assert.Empty(harness.Api.Requests);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_PendingReview_DisablesSubmitAndShowsStatus()
    {
        var harness = new Harness();

        await harness.Outbox.EnqueueAsync(
            OutboxOperations.CreateReview(BookingId, 4, "Хорошо"));

        var operation = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Enqueued, operation));

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.HasPendingOperation);
        Assert.Equal("Ожидает отправки", viewModel.PendingStatusText);
        Assert.Equal(OutboxOperationKind.ReviewCreate, viewModel.PendingOperationKind);
        Assert.False(viewModel.HasPendingFailure);
        Assert.False(viewModel.CanSubmit);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_FailedReview_ShowsReasonAndRetryDelete()
    {
        var harness = new Harness();

        await harness.Outbox.EnqueueAsync(
            OutboxOperations.CreateReview(BookingId, 5, null));

        var operation = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));
        var failed = await harness.OutboxStore.MarkAsync(
            UserId,
            operation.Id,
            OutboxOperationStatus.Failed,
            409,
            "review.add.uniqueViolation",
            ["review.add.uniqueViolation"],
            null,
            Now);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.HasPendingOperation);
        Assert.True(viewModel.HasPendingFailure);
        Assert.Equal("Не отправлено", viewModel.PendingStatusText);
        Assert.Equal(AlreadyReviewedText, viewModel.PendingFailureText);
        Assert.False(viewModel.CanSubmit);

        await viewModel.RetryPendingAsync();

        var retried = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));

        Assert.Equal(OutboxOperationStatus.Pending, retried.Status);
        Assert.Equal(operation.IdempotencyKey, retried.IdempotencyKey);
        Assert.Equal("Ожидает отправки", viewModel.PendingStatusText);
        Assert.False(viewModel.HasPendingFailure);
        Assert.Contains(OutboxSyncTrigger.ManualRetry, harness.Sync.Triggers);

        await viewModel.DeletePendingAsync();

        Assert.Empty(await harness.OutboxStore.GetOperationsAsync(UserId));
        Assert.False(viewModel.HasPendingOperation);
        Assert.False(viewModel.HasPendingFailure);
        Assert.Equal(string.Empty, viewModel.PendingStatusText);
        Assert.True(viewModel.CanSubmit);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedReview_ClearsPendingWithoutConfirmingForm()
    {
        var harness = new Harness();

        await harness.Outbox.EnqueueAsync(
            OutboxOperations.CreateReview(BookingId, 5, null));

        var operation = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Enqueued, operation));

        Assert.True(harness.ViewModel.HasPendingOperation);

        var submitted = 0;
        harness.ViewModel.Submitted += (_, _) => submitted++;

        await harness.OutboxStore.CompleteAsync(UserId, operation.Id);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, operation));

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.HasPendingOperation);
        Assert.Equal(string.Empty, viewModel.PendingStatusText);
        Assert.True(viewModel.CanSubmit);
        Assert.Equal(0, submitted);
        Assert.False(harness.Item.HasReview);
        Assert.False(harness.Item.ShowReviewSent);
    }

    private static BookingListItem CreateItem() =>
        new(
            new BookingResponse(
                BookingId,
                UserId,
                ProfileId,
                BarberServiceId,
                SalonId,
                Now.AddHours(-1),
                Now,
                2400m,
                BookingStatus.Completed,
                "idempotency-key-1",
                null,
                null,
                null,
                Now.AddDays(-1),
                false),
            Now);

    /// <summary>
    /// Собранный экран: настоящая очередь в памяти, подменённый клиент отзывов и управляемые часы.
    /// </summary>
    private sealed class Harness
    {
        public Harness(bool withOutbox = true, IOutbox? viewModelOutbox = null)
        {
            Owner = new FixedOwnerProvider(UserId);
            Outbox = new OutboxService(OutboxStore, Owner, Events, Sync, Time);

            ViewModel = new ReviewBookingViewModel(
                Api,
                withOutbox ? viewModelOutbox ?? Outbox : null,
                withOutbox ? Sync : null);

            Item = CreateItem();
            ViewModel.Initialize(Item);
        }

        public FakeReviewsApi Api { get; } = new();

        public FixedTimeProvider Time { get; } = new(Now);

        public OutboxEvents Events { get; } = new();

        public RecordingSync Sync { get; } = new();

        public InMemoryOutboxStore OutboxStore { get; } = new();

        public FixedOwnerProvider Owner { get; }

        public OutboxService Outbox { get; }

        public BookingListItem Item { get; }

        public ReviewBookingViewModel ViewModel { get; }
    }

    private sealed class FixedOwnerProvider(Guid? owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(owner);
    }

    private sealed class RecordingSync : IOutboxSync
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

    private sealed class StubOutbox(OutboxEnqueueResult enqueueResult) : IOutbox
    {
        public List<OutboxEnqueueRequest> Requests { get; } = [];

        public Task<OutboxEnqueueResult> EnqueueAsync(
            OutboxEnqueueRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);

            return Task.FromResult(enqueueResult);
        }

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OutboxOperation>>([]);

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            OutboxOperationKind kind,
            string? entityKey = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OutboxOperation>>([]);

        public Task<bool> RetryAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> DeleteAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<int> CountUnsentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }

    private sealed class FakeReviewsApi : IReviewsApi
    {
        public List<ReviewRequest> Requests { get; } = [];

        public Task<Guid> CreateReviewAsync(
            Guid bookingId,
            int rating,
            string? text,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null)
        {
            Requests.Add(new ReviewRequest(bookingId, rating, text, idempotencyKey));

            return Task.FromResult(Guid.NewGuid());
        }

        public Task<PagedResponse<MyReviewResponse>> GetMyReviewsAsync(
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран отзыва не читает список отзывов.");

        public Task<UpdateReviewResponse> UpdateReviewAsync(
            Guid reviewId,
            int rating,
            string? text,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException("Экран отзыва не правит отзывы.");

        public Task DeleteReviewAsync(Guid reviewId, CancellationToken cancellationToken = default, DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException("Экран отзыва не удаляет отзывы.");
    }

    private sealed record ReviewRequest(
        Guid BookingId,
        int Rating,
        string? Text,
        string? IdempotencyKey);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private readonly DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
