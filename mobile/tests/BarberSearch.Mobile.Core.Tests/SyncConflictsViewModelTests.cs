using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Sync;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки экрана списка конфликтов: фильтр статуса, порядок строк, пустое состояние,
/// сбой хранилища и пересчёт по событиям очереди.
/// </summary>
public sealed class SyncConflictsViewModelTests
{
    private static readonly Guid OwnerId =
        Guid.Parse("9e820000-0000-4000-8000-0000000000a1");
    private static readonly Guid ReviewId =
        Guid.Parse("9e820000-0000-4000-8000-0000000000c1");
    private static readonly Guid BookingId =
        Guid.Parse("9e820000-0000-4000-8000-0000000000d1");
    private static readonly DateTimeOffset Now =
        new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InitializeAsync_NoConflictOperations_ShowsEmptyState()
    {
        var outbox = new FakeOutbox();
        outbox.Operations.Add(Operation(
            OutboxOperationKind.ReviewUpdate,
            OutboxOperationStatus.Failed));
        outbox.Operations.Add(Operation(
            OutboxOperationKind.ProfileUpdate,
            OutboxOperationStatus.Pending));
        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        Assert.Empty(viewModel.Items);
        Assert.True(viewModel.HasLoaded);
        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.ShowEmptyState);
        Assert.False(viewModel.ShowList);
        Assert.False(viewModel.ShowLoading);
        Assert.False(viewModel.HasItems);
        Assert.Equal(0, viewModel.Count);
        Assert.Equal("Нет изменений, требующих решения.", viewModel.EmptyText);
    }

    [Fact]
    public async Task InitializeAsync_ConflictOperations_ShowsOnlyConflictsOrderedByCreatedAt()
    {
        var outbox = new FakeOutbox();
        var oldest = Operation(
            OutboxOperationKind.ReviewUpdate,
            OutboxOperationStatus.Conflict,
            Now.AddMinutes(-10),
            ConflictOf(OutboxOperationKind.ReviewUpdate));
        var newest = Operation(
            OutboxOperationKind.ProfileUpdate,
            OutboxOperationStatus.Conflict,
            Now,
            ConflictOf(OutboxOperationKind.ProfileUpdate));
        var middle = Operation(
            OutboxOperationKind.BookingCancel,
            OutboxOperationStatus.Conflict,
            Now.AddMinutes(-5),
            ConflictOf(OutboxOperationKind.BookingCancel));
        outbox.Operations.Add(oldest);
        outbox.Operations.Add(newest);
        outbox.Operations.Add(middle);
        outbox.Operations.Add(Operation(
            OutboxOperationKind.ReviewCreate,
            OutboxOperationStatus.Pending));
        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        Assert.Equal(3, viewModel.Count);
        Assert.Equal(3, viewModel.Items.Count);
        Assert.True(viewModel.ShowList);
        Assert.False(viewModel.ShowEmptyState);

        Assert.Equal(
            new[] { newest.Id, middle.Id, oldest.Id },
            viewModel.Items.Select(item => item.OperationId).ToArray());

        var card = viewModel.Items[2];

        Assert.Equal(oldest.Id, card.OperationId);
        Assert.Equal(OutboxOperationKind.ReviewUpdate, card.Kind);
        Assert.Equal("Отзыв", card.KindText);
        Assert.Equal(OutboxOperationStatus.Conflict, oldest.Status);
        Assert.Equal("Нужно решить", card.StatusText);
        Assert.Equal(
            "Отзыв изменился на сервере, пока приложение было без сети.",
            card.Description);
        Assert.Equal(Now.AddMinutes(-10), card.CreatedAt);
        Assert.False(string.IsNullOrWhiteSpace(card.CreatedAtText));
    }

    [Fact]
    public async Task InitializeAsync_ConflictKinds_MapKindLabelsAndDescriptions()
    {
        var outbox = new FakeOutbox();

        foreach (var kind in new[]
                 {
                     OutboxOperationKind.ReviewUpdate,
                     OutboxOperationKind.ReviewDelete,
                     OutboxOperationKind.ProfileUpdate,
                     OutboxOperationKind.BookingCancel,
                 })
        {
            outbox.Operations.Add(Operation(
                kind,
                OutboxOperationStatus.Conflict,
                Now,
                ConflictOf(kind)));
        }

        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        var reviewUpdate = viewModel.Items.Single(
            item => item.Kind == OutboxOperationKind.ReviewUpdate);
        var reviewDelete = viewModel.Items.Single(
            item => item.Kind == OutboxOperationKind.ReviewDelete);
        var profile = viewModel.Items.Single(
            item => item.Kind == OutboxOperationKind.ProfileUpdate);
        var booking = viewModel.Items.Single(
            item => item.Kind == OutboxOperationKind.BookingCancel);

        Assert.Equal("Отзыв", reviewUpdate.KindText);
        Assert.Equal("Отзыв", reviewDelete.KindText);
        Assert.Equal("Личные данные", profile.KindText);
        Assert.Equal("Отмена записи", booking.KindText);

        Assert.Equal(
            "Профиль изменился на сервере, пока приложение было без сети.",
            profile.Description);
        Assert.Equal(
            "Запись изменилась на сервере, пока приложение было без сети.",
            booking.Description);
    }

    [Fact]
    public async Task InitializeAsync_ConflictWithoutSnapshot_StillShowsCard()
    {
        var outbox = new FakeOutbox();
        outbox.Operations.Add(Operation(
            OutboxOperationKind.ReviewUpdate,
            OutboxOperationStatus.Conflict));
        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        var card = Assert.Single(viewModel.Items);

        Assert.Equal("Отзыв", card.KindText);
        Assert.Equal(
            "Отзыв изменился на сервере, пока приложение было без сети.",
            card.Description);
    }

    [Fact]
    public async Task ResolveCommand_Item_RequestsNavigation()
    {
        var outbox = new FakeOutbox();
        var operation = Operation(
            OutboxOperationKind.ReviewUpdate,
            OutboxOperationStatus.Conflict,
            Now,
            ConflictOf(OutboxOperationKind.ReviewUpdate));
        outbox.Operations.Add(operation);
        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        SyncConflictResolveRequest? requested = null;

        viewModel.ResolveRequested += (_, request) => requested = request;

        viewModel.ResolveCommand.Execute(viewModel.Items[0]);

        Assert.NotNull(requested);
        Assert.Equal(operation.Id, requested!.OperationId);
        Assert.Equal(OutboxOperationKind.ReviewUpdate, requested.Kind);
        Assert.Equal(SyncRoutes.ConflictLocation(operation.Id), requested.Location);
    }

    [Fact]
    public void ResolveCommand_NullItem_DoesNotRequestNavigation()
    {
        var viewModel = new SyncConflictsViewModel(new FakeOutbox());
        var requested = false;

        viewModel.ResolveRequested += (_, _) => requested = true;

        viewModel.ResolveCommand.Execute(null);

        Assert.False(requested);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_ConflictAdded_RefreshesList()
    {
        var outbox = new FakeOutbox();
        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        Assert.True(viewModel.ShowEmptyState);

        var operation = Operation(
            OutboxOperationKind.ProfileUpdate,
            OutboxOperationStatus.Conflict,
            Now,
            ConflictOf(OutboxOperationKind.ProfileUpdate));
        outbox.Operations.Add(operation);

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Conflict, operation));

        var card = Assert.Single(viewModel.Items);

        Assert.Equal(operation.Id, card.OperationId);
        Assert.False(viewModel.ShowEmptyState);
        Assert.False(viewModel.ShowLoading);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_DeletedConflict_RemovesCard()
    {
        var outbox = new FakeOutbox();
        var operation = Operation(
            OutboxOperationKind.BookingCancel,
            OutboxOperationStatus.Conflict,
            Now,
            ConflictOf(OutboxOperationKind.BookingCancel));
        outbox.Operations.Add(operation);
        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        Assert.Single(viewModel.Items);

        outbox.Operations.Remove(operation);

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Deleted, operation));

        Assert.Empty(viewModel.Items);
        Assert.True(viewModel.ShowEmptyState);
        Assert.Equal(0, viewModel.Count);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedConflict_RefreshesList()
    {
        var outbox = new FakeOutbox();
        var operation = Operation(
            OutboxOperationKind.ReviewUpdate,
            OutboxOperationStatus.Conflict,
            Now,
            ConflictOf(OutboxOperationKind.ReviewUpdate));
        outbox.Operations.Add(operation);
        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        outbox.Operations.Remove(operation);

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, operation));

        Assert.Empty(viewModel.Items);
        Assert.True(viewModel.ShowEmptyState);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_RetryingConflict_RefreshesList()
    {
        var outbox = new FakeOutbox();
        var operation = Operation(
            OutboxOperationKind.ReviewUpdate,
            OutboxOperationStatus.Conflict,
            Now,
            ConflictOf(OutboxOperationKind.ReviewUpdate));
        outbox.Operations.Add(operation);
        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        outbox.Operations.Clear();
        outbox.Operations.Add(operation with
        {
            Status = OutboxOperationStatus.Pending,
            Conflict = null,
        });

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Retrying, operation));

        Assert.Empty(viewModel.Items);
        Assert.True(viewModel.ShowEmptyState);
    }

    [Fact]
    public async Task InitializeAsync_StorageFailure_ShowsEmptyStateWithoutException()
    {
        var outbox = new FakeOutbox
        {
            GetException = new OutboxStorageException("Хранилище очереди недоступно."),
        };
        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        Assert.Empty(viewModel.Items);
        Assert.True(viewModel.HasLoaded);
        Assert.True(viewModel.ShowEmptyState);
        Assert.False(viewModel.ShowLoading);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_StorageFailure_KeepsShownCards()
    {
        var outbox = new FakeOutbox();
        var operation = Operation(
            OutboxOperationKind.ProfileUpdate,
            OutboxOperationStatus.Conflict,
            Now,
            ConflictOf(OutboxOperationKind.ProfileUpdate));
        outbox.Operations.Add(operation);
        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        outbox.GetException = new OutboxStorageException("Хранилище очереди недоступно.");

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Conflict, operation));

        Assert.Single(viewModel.Items);
        Assert.False(viewModel.ShowEmptyState);
    }

    private static OutboxOperation Operation(
        OutboxOperationKind kind,
        OutboxOperationStatus status,
        DateTimeOffset? createdAt = null,
        OutboxConflict? conflict = null,
        Guid? operationId = null)
    {
        var id = operationId ?? Guid.CreateVersion7();
        var (entityKey, payload) = kind switch
        {
            OutboxOperationKind.ReviewUpdate => (
                OutboxEntityKeys.Review(ReviewId),
                OutboxOperations.UpdateReview(ReviewId, 4, "Текст").PayloadJson),
            OutboxOperationKind.ReviewDelete => (
                OutboxEntityKeys.Review(ReviewId),
                OutboxOperations.DeleteReview(ReviewId).PayloadJson),
            OutboxOperationKind.ProfileUpdate => (
                OutboxEntityKeys.Profile,
                OutboxOperations.UpdateProfile("Анна", "Клиентова", "+79000000000").PayloadJson),
            OutboxOperationKind.BookingCancel => (
                OutboxEntityKeys.Booking(BookingId),
                OutboxOperations.CancelBooking(BookingId).PayloadJson),
            _ => ("other", "{}"),
        };

        return new OutboxOperation(
            id,
            OwnerId,
            kind,
            entityKey,
            payload,
            string.Concat("key-", id.ToString("N")),
            status,
            1,
            createdAt ?? Now,
            createdAt ?? Now,
            null,
            conflict is null ? null : 409,
            conflict?.Code,
            conflict is null ? [] : [conflict.Code],
            conflict);
    }

    private static OutboxConflict ConflictOf(OutboxOperationKind kind) => new(
        kind switch
        {
            OutboxOperationKind.ReviewUpdate => "review.update.concurrencyConflict",
            OutboxOperationKind.ReviewDelete => "review.delete.concurrencyConflict",
            OutboxOperationKind.ProfileUpdate => "user.update.concurrencyConflict",
            OutboxOperationKind.BookingCancel => "booking.cancel.invalidStatus",
            _ => "conflict",
        },
        kind switch
        {
            OutboxOperationKind.ProfileUpdate => "profile",
            OutboxOperationKind.BookingCancel => "bookings",
            _ => "reviews",
        },
        kind switch
        {
            OutboxOperationKind.ProfileUpdate => OwnerId,
            OutboxOperationKind.BookingCancel => BookingId,
            _ => ReviewId,
        },
        Now,
        false,
        "{}");

    /// <summary>
    /// Очередь в памяти: экрану нужны только чтение и удаление.
    /// </summary>
    private sealed class FakeOutbox : IOutbox
    {
        public List<OutboxOperation> Operations { get; } = [];

        public Exception? GetException { get; set; }

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            CancellationToken cancellationToken = default) =>
            GetException is null
                ? Task.FromResult<IReadOnlyList<OutboxOperation>>(Operations.ToList())
                : Task.FromException<IReadOnlyList<OutboxOperation>>(GetException);

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            OutboxOperationKind kind,
            string? entityKey = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OutboxOperation>>(
                Operations
                    .Where(operation => operation.Kind == kind
                        && (entityKey is null || operation.EntityKey == entityKey))
                    .ToList());

        public Task<OutboxEnqueueResult> EnqueueAsync(
            OutboxEnqueueRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> RetryAsync(
            Guid operationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> DeleteAsync(
            Guid operationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<int> CountUnsentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Operations.Count);
    }
}
