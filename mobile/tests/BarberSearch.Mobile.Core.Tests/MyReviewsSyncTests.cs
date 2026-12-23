using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Reviews.UpdateReview;
using BarberSearch.Mobile.Core.Api.Reviews;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки delta-события на экране «Мои отзывы».
/// </summary>
/// <remarks>
/// Событие ресурса <c>reviews</c> — логическая инвалидация: экран тихо перечитывает первую
/// страницу, сохраняет загруженный хвост и pending-наложение очереди, не открывает форму и
/// не показывает успех outbox. Ошибка чтения оставляет текущие данные, чужие ресурсы
/// игнорируются.
/// </remarks>
public sealed class MyReviewsSyncTests
{
    [Fact]
    public async Task OnSyncAppliedAsync_ReviewsEvent_RereadsFirstPageWithoutOpeningForm()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, text: "Старый")], null));
        await harness.ViewModel.InitializeAsync();

        MyReviewListItem? editRequested = null;
        harness.ViewModel.EditRequested += (_, item) => editRequested = item;

        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, text: "Новый")], null));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Reviews);

        Assert.Equal(2, harness.ReviewsApi.Calls);
        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Новый", item.Text);
        Assert.Equal("Новый", item.BodyText);
        Assert.Null(editRequested);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_PendingUpdate_KeepsPendingOverlay()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        var server = ReviewOf(reviewId, rating: 5, text: "Старый");
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([server], null));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, 2, "Новый", server.UpdatedAt));
        await harness.ViewModel.InitializeAsync();

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Reviews);

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal(2, item.Rating);
        Assert.Equal("Новый", item.Text);
        Assert.True(item.HasPendingOperation);
        Assert.Equal("Ожидает отправки", item.PendingStatusText);
        Assert.False(item.HasPendingFailure);
        Assert.False(item.HasPendingConflict);
        Assert.False(item.CanModify);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_ReadFails_KeepsRowsAndOfflineNotice()
    {
        var harness = new Harness();
        var reviewId = Guid.CreateVersion7();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page([ReviewOf(reviewId, text: "Старый")], null));
        await harness.ViewModel.InitializeAsync();

        harness.ReviewsApi.GetMy = (_, _) =>
            Task.FromException<PagedResponse<MyReviewResponse>>(new HttpRequestException("refused"));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Reviews);

        Assert.Equal(2, harness.ReviewsApi.Calls);
        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Старый", item.Text);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_OtherResource_DoesNotRead()
    {
        var harness = new Harness();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf()], null));
        await harness.ViewModel.InitializeAsync();
        var calls = harness.ReviewsApi.Calls;

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings);
        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Favorites);
        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Profile);
        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        Assert.Equal(calls, harness.ReviewsApi.Calls);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_LoadedNextPage_KeepsTailAndUpdatesFirstPage()
    {
        var harness = new Harness();
        var firstPageIds = Enumerable.Range(0, MyReviewsViewModel.PageSize)
            .Select(_ => Guid.CreateVersion7())
            .ToList();
        var tailIds = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() };
        var firstPage = firstPageIds
            .Select(id => ReviewOf(id, text: "Первая страница"))
            .ToList();
        var tailPage = tailIds
            .Select(id => ReviewOf(id, text: "Хвост"))
            .ToList();

        harness.ReviewsApi.GetMy = (cursor, _) => Task.FromResult(
            cursor is null
                ? Page(firstPage, "cursor-1")
                : Page(tailPage, null));
        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(12, harness.ViewModel.Items.Count);

        var updatedFirstPage = firstPage
            .Select(review => review.Id == firstPageIds[0]
                ? review with { Text = "Обновлено" }
                : review)
            .ToList();

        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(
            Page(updatedFirstPage, "cursor-new"));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Reviews);

        Assert.Equal(12, harness.ViewModel.Items.Count);
        Assert.Equal(12, harness.ViewModel.Items.Select(item => item.Id).Distinct().Count());
        Assert.Equal("Обновлено", harness.ViewModel.Items[0].Text);
        Assert.Contains(harness.ViewModel.Items, item => item.Id == tailIds[0]);
        Assert.Contains(harness.ViewModel.Items, item => item.Id == tailIds[1]);
        Assert.Equal(3, harness.ReviewsApi.Calls);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_ConcurrentEvents_ReadsOneAtATime()
    {
        var harness = new Harness();
        var review = ReviewOf(text: "Старый");
        var gate = new TaskCompletionSource<PagedResponse<MyReviewResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        harness.ReviewsApi.GetMy = (_, _) =>
        {
            calls++;

            return calls == 1
                ? Task.FromResult(Page([review], null))
                : calls == 2
                    ? gate.Task
                    : Task.FromResult(Page([review with { Text = "Новый" }], null));
        };
        await harness.ViewModel.InitializeAsync();

        var first = harness.ViewModel.OnSyncAppliedAsync(SyncResource.Reviews);
        var second = harness.ViewModel.OnSyncAppliedAsync(SyncResource.Reviews);

        await second;

        Assert.Equal(2, calls);

        gate.SetResult(Page([review], null));
        await first;

        Assert.Equal(3, calls);
        Assert.Equal("Новый", Assert.Single(harness.ViewModel.Items).Text);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_SignedOut_DoesNotRead()
    {
        var harness = new Harness();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf()], null));
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.ApplySignedOutState();
        var calls = harness.ReviewsApi.Calls;

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Reviews);

        Assert.Equal(calls, harness.ReviewsApi.Calls);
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
    }

    /// <summary>
    /// Подменённый клиент отзывов: страницы и запоминание курсоров.
    /// </summary>
    private sealed class FakeReviewsApi : IReviewsApi
    {
        public int Calls { get; private set; }

        public List<string?> Cursors { get; } = [];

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
