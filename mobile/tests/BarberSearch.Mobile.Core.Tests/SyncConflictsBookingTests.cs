using System.Text.Json;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Sync;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки этапа 4 для экранов конфликтов: новые виды брони в списке, выбор маршрута,
/// счётчики, пустое и ошибочное состояние, а также безопасное поведение общего экрана
/// сравнения, если на него попал конфликт брони.
/// </summary>
public sealed class SyncConflictsBookingTests
{
    private static readonly Guid OwnerId =
        Guid.Parse("9e840000-0000-4000-8000-0000000000a1");
    private static readonly Guid ReviewId =
        Guid.Parse("9e840000-0000-4000-8000-0000000000c1");
    private static readonly Guid BookingId =
        Guid.Parse("9e840000-0000-4000-8000-0000000000d1");
    private static readonly Guid BarberId =
        Guid.Parse("9e840000-0000-4000-8000-0000000000b1");
    private static readonly Guid ServiceId =
        Guid.Parse("9e840000-0000-4000-8000-0000000000e1");
    private static readonly Guid SalonId =
        Guid.Parse("9e840000-0000-4000-8000-0000000000f1");
    private static readonly DateTimeOffset Now =
        new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SlotStart =
        new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly SlotDate = new(2026, 12, 5);

    [Fact]
    public async Task InitializeAsync_NewBookingKinds_ShowKindStatusReasonAndEntity()
    {
        using var _ = UseLocale(Locale.Ru);
        var outbox = new FakeOutbox();
        var create = CreateBookingOperation(
            OutboxOperationStatus.Conflict,
            "booking.create.priceChanged",
            serviceName: "Стрижка",
            salonName: "Салон");
        var reschedule = RescheduleBookingOperation(
            OutboxOperationStatus.Conflict,
            "booking.reschedule.overlap",
            currentUpdatedAt: Now,
            currentJson: BookingJson(BookingStatus.Pending));
        outbox.Operations.Add(create);
        outbox.Operations.Add(reschedule);
        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        Assert.Equal(2, viewModel.Count);
        Assert.True(viewModel.ShowList);
        Assert.False(viewModel.ShowEmptyState);

        var createItem = viewModel.Items.Single(
            item => item.Kind == OutboxOperationKind.CreateBooking);

        Assert.Equal("Создание записи", createItem.KindText);
        Assert.Equal("Нужно решить", createItem.StatusText);
        Assert.Equal(
            "Цена изменилась. Проверьте новую цену.",
            createItem.Description);
        Assert.Equal("Стрижка · Салон", createItem.EntityText);
        Assert.True(createItem.IsBookingKind);
        Assert.True(createItem.HasEntityText);
        Assert.NotNull(createItem.Location);
        Assert.Equal(ExpectedBookingLocation(create.Id), createItem.Location);

        var rescheduleItem = viewModel.Items.Single(
            item => item.Kind == OutboxOperationKind.RescheduleBooking);

        Assert.Equal("Перенос записи", rescheduleItem.KindText);
        Assert.Equal("Нужно решить", rescheduleItem.StatusText);
        Assert.Equal(
            "Слот уже занят. Выберите другое время.",
            rescheduleItem.Description);
        Assert.True(rescheduleItem.IsBookingKind);
        Assert.True(rescheduleItem.HasEntityText);
        Assert.DoesNotContain(
            BookingId.ToString("D"),
            rescheduleItem.EntityText,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ExpectedBookingLocation(reschedule.Id), rescheduleItem.Location);
    }

    [Fact]
    public async Task InitializeAsync_CreateBookingWithoutNames_UsesNeutralEntityFallback()
    {
        using var _ = UseLocale(Locale.Ru);
        var outbox = new FakeOutbox();
        var operation = CreateBookingOperation(
            OutboxOperationStatus.Conflict,
            "booking.add.overlap");
        outbox.Operations.Add(operation);
        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        var item = Assert.Single(viewModel.Items);

        Assert.Equal("Создание записи", item.KindText);
        Assert.Equal("Услуга · Салон", item.EntityText);
        Assert.DoesNotContain(
            item.OperationId.ToString("D"),
            string.Concat(item.KindText, item.Description, item.EntityText, item.StatusText),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InitializeAsync_MixedOldAndNewConflicts_CountsAllAndKeepsOldLabels()
    {
        using var _ = UseLocale(Locale.Ru);
        var outbox = new FakeOutbox();
        var create = CreateBookingOperation(
            OutboxOperationStatus.Conflict,
            "booking.create.priceChanged");
        var reschedule = RescheduleBookingOperation(
            OutboxOperationStatus.Conflict,
            "booking.reschedule.overlap");
        var review = OldOperation(
            OutboxOperations.UpdateReview(ReviewId, 3, "Мой текст"),
            "review.update.concurrencyConflict",
            "reviews");
        var profile = OldOperation(
            OutboxOperations.UpdateProfile("Анна", "Клиентова", "+79000000000"),
            "user.update.concurrencyConflict",
            "profile");
        var cancel = OldOperation(
            OutboxOperations.CancelBooking(BookingId),
            "booking.cancel.invalidStatus",
            "bookings");
        outbox.Operations.AddRange([create, reschedule, review, profile, cancel]);
        outbox.Operations.Add(CreateBookingOperation(OutboxOperationStatus.Pending));
        outbox.Operations.Add(RescheduleBookingOperation(OutboxOperationStatus.Failed));
        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        Assert.Equal(5, viewModel.Count);
        Assert.True(viewModel.HasItems);
        Assert.True(viewModel.ShowList);
        Assert.False(viewModel.ShowEmptyState);

        var reviewItem = viewModel.Items.Single(
            item => item.Kind == OutboxOperationKind.ReviewUpdate);
        Assert.Equal("Отзыв", reviewItem.KindText);
        Assert.Equal(
            "Отзыв изменился на сервере, пока приложение было без сети.",
            reviewItem.Description);
        Assert.Equal(SyncRoutes.ConflictLocation(review.Id), reviewItem.Location);
        Assert.False(reviewItem.IsBookingKind);
        Assert.False(reviewItem.HasEntityText);

        var profileItem = viewModel.Items.Single(
            item => item.Kind == OutboxOperationKind.ProfileUpdate);
        Assert.Equal("Личные данные", profileItem.KindText);
        Assert.Equal(
            "Профиль изменился на сервере, пока приложение было без сети.",
            profileItem.Description);
        Assert.Equal(SyncRoutes.ConflictLocation(profile.Id), profileItem.Location);

        var cancelItem = viewModel.Items.Single(
            item => item.Kind == OutboxOperationKind.BookingCancel);
        Assert.Equal("Отмена записи", cancelItem.KindText);
        Assert.Equal(
            "Запись изменилась на сервере, пока приложение было без сети.",
            cancelItem.Description);
        Assert.Equal(SyncRoutes.ConflictLocation(cancel.Id), cancelItem.Location);

        Assert.Contains(viewModel.Items, item => item.Kind == OutboxOperationKind.CreateBooking);
        Assert.Contains(viewModel.Items, item => item.Kind == OutboxOperationKind.RescheduleBooking);
    }

    [Fact]
    public async Task ResolveCommand_NewBookingKinds_RequestsBookingConflictRoute()
    {
        using var _ = UseLocale(Locale.Ru);
        var outbox = new FakeOutbox();
        var create = CreateBookingOperation(
            OutboxOperationStatus.Conflict,
            "booking.add.overlap");
        var reschedule = RescheduleBookingOperation(
            OutboxOperationStatus.Conflict,
            "booking.reschedule.overlap");
        outbox.Operations.Add(create);
        outbox.Operations.Add(reschedule);
        var viewModel = new SyncConflictsViewModel(outbox);
        var requests = new List<SyncConflictResolveRequest>();

        await viewModel.InitializeAsync();

        viewModel.ResolveRequested += (_, request) => requests.Add(request);

        viewModel.ResolveCommand.Execute(viewModel.Items.Single(
            item => item.Kind == OutboxOperationKind.CreateBooking));
        viewModel.ResolveCommand.Execute(viewModel.Items.Single(
            item => item.Kind == OutboxOperationKind.RescheduleBooking));

        Assert.Equal(2, requests.Count);

        var createRequest = requests.Single(request => request.OperationId == create.Id);
        Assert.Equal(OutboxOperationKind.CreateBooking, createRequest.Kind);
        Assert.Equal(ExpectedBookingLocation(create.Id), createRequest.Location);

        var rescheduleRequest = requests.Single(request => request.OperationId == reschedule.Id);
        Assert.Equal(OutboxOperationKind.RescheduleBooking, rescheduleRequest.Kind);
        Assert.Equal(ExpectedBookingLocation(reschedule.Id), rescheduleRequest.Location);
        Assert.All(
            requests,
            request => Assert.StartsWith(
                string.Concat(
                    OfflineRoutes.BookingConflict,
                    "?",
                    OfflineRoutes.BookingConflictQuery,
                    "="),
                request.Location,
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task ResolveCommand_OldKinds_RequestSyncConflictRoute()
    {
        using var _ = UseLocale(Locale.Ru);
        var outbox = new FakeOutbox();
        outbox.Operations.Add(OldOperation(
            OutboxOperations.UpdateReview(ReviewId, 3, "Мой текст"),
            "review.update.concurrencyConflict",
            "reviews"));
        outbox.Operations.Add(OldOperation(
            OutboxOperations.UpdateProfile("Анна", "Клиентова", "+79000000000"),
            "user.update.concurrencyConflict",
            "profile"));
        outbox.Operations.Add(OldOperation(
            OutboxOperations.CancelBooking(BookingId),
            "booking.cancel.invalidStatus",
            "bookings"));
        var viewModel = new SyncConflictsViewModel(outbox);
        var requests = new List<SyncConflictResolveRequest>();

        await viewModel.InitializeAsync();

        viewModel.ResolveRequested += (_, request) => requests.Add(request);

        foreach (var item in viewModel.Items)
        {
            viewModel.ResolveCommand.Execute(item);
        }

        Assert.Equal(3, requests.Count);
        Assert.All(
            requests,
            request => Assert.Equal(
                SyncRoutes.ConflictLocation(request.OperationId),
                request.Location));
        Assert.All(
            requests,
            request => Assert.Equal(
                request.Location,
                SyncRoutes.ConflictLocation(request.OperationId)));
    }

    [Fact]
    public async Task InitializeAsync_OnlyPendingAndFailedBookingOperations_ShowsEmptyState()
    {
        using var _ = UseLocale(Locale.Ru);
        var outbox = new FakeOutbox();
        outbox.Operations.Add(CreateBookingOperation(OutboxOperationStatus.Pending));
        outbox.Operations.Add(RescheduleBookingOperation(OutboxOperationStatus.Failed));
        var viewModel = new SyncConflictsViewModel(outbox);

        await viewModel.InitializeAsync();

        Assert.Empty(viewModel.Items);
        Assert.Equal(0, viewModel.Count);
        Assert.False(viewModel.HasItems);
        Assert.True(viewModel.HasLoaded);
        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.ShowEmptyState);
        Assert.False(viewModel.ShowList);
        Assert.False(viewModel.ShowLoading);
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
        Assert.Equal(0, viewModel.Count);
        Assert.True(viewModel.HasLoaded);
        Assert.True(viewModel.ShowEmptyState);
        Assert.False(viewModel.ShowLoading);
        Assert.False(viewModel.ShowList);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_DeletedBookingConflict_RemovesRow()
    {
        using var _ = UseLocale(Locale.Ru);
        var outbox = new FakeOutbox();
        var operation = CreateBookingOperation(
            OutboxOperationStatus.Conflict,
            "booking.add.overlap");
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
    public async Task InitializeAsync_CreateBookingConflict_ShowsRedirectWithoutGenericActions()
    {
        using var _ = UseLocale(Locale.Ru);
        var operation = CreateBookingOperation(
            OutboxOperationStatus.Conflict,
            "booking.add.overlap");
        var outbox = new FakeOutbox();
        outbox.Operations.Add(operation);
        var resolver = new FakeResolver();
        var viewModel = new SyncConflictViewModel(outbox, resolver);

        await viewModel.InitializeAsync(operation.Id);

        Assert.False(viewModel.IsMissing);
        Assert.True(viewModel.IsBookingConflict);
        Assert.True(viewModel.ShowBookingRedirect);
        Assert.False(viewModel.ShowConflict);
        Assert.Equal("Создание записи", viewModel.KindText);
        Assert.Equal(
            "Слот уже занят. Выберите другое время.",
            viewModel.Description);
        Assert.Equal(ExpectedBookingLocation(operation.Id), viewModel.BookingConflictLocation);
        Assert.False(viewModel.CanKeepServer);
        Assert.False(viewModel.CanRetryMine);
        Assert.False(viewModel.CanEdit);
        Assert.False(viewModel.CanDeleteAnyway);
        Assert.True(viewModel.CanOpenBookingConflict);
        Assert.False(viewModel.KeepServerCommand.CanExecute(null));
        Assert.False(viewModel.RetryMineCommand.CanExecute(null));
        Assert.False(viewModel.EditCommand.CanExecute(null));
        Assert.False(viewModel.DeleteAnywayCommand.CanExecute(null));
        Assert.True(viewModel.OpenBookingConflictCommand.CanExecute(null));
        Assert.Empty(viewModel.ServerFields);
        Assert.Empty(viewModel.LocalFields);
        Assert.Null(viewModel.ServerSummary);
        Assert.Null(viewModel.LocalSummary);

        await viewModel.KeepServerCommand.ExecuteAsync(null);
        await viewModel.RetryMineCommand.ExecuteAsync(null);
        await viewModel.DeleteAnywayCommand.ExecuteAsync(null);
        viewModel.EditCommand.Execute(null);

        Assert.Null(outbox.DeletedId);
        Assert.Null(resolver.RetriedId);
        Assert.Null(resolver.EditedId);

        var stored = Assert.Single(outbox.Operations);
        Assert.Equal(OutboxOperationStatus.Conflict, stored.Status);
        Assert.Equal(operation.PayloadJson, stored.PayloadJson);
    }

    [Fact]
    public async Task OpenBookingConflictCommand_BookingConflict_RaisesLocationRequest()
    {
        using var _ = UseLocale(Locale.Ru);
        var operation = CreateBookingOperation(
            OutboxOperationStatus.Conflict,
            "booking.add.overlap");
        var outbox = new FakeOutbox();
        outbox.Operations.Add(operation);
        var viewModel = new SyncConflictViewModel(outbox, new FakeResolver());
        SyncConflictResolveRequest? request = null;

        await viewModel.InitializeAsync(operation.Id);

        viewModel.BookingConflictRequested += (_, value) => request = value;

        viewModel.OpenBookingConflictCommand.Execute(null);

        Assert.NotNull(request);
        Assert.Equal(operation.Id, request!.OperationId);
        Assert.Equal(OutboxOperationKind.CreateBooking, request.Kind);
        Assert.Equal(ExpectedBookingLocation(operation.Id), request.Location);
        Assert.Null(outbox.DeletedId);
    }

    [Fact]
    public async Task InitializeAsync_RescheduleBookingConflict_DoesNotRenderServerComparison()
    {
        using var _ = UseLocale(Locale.Ru);
        var operation = RescheduleBookingOperation(
            OutboxOperationStatus.Conflict,
            "booking.reschedule.overlap",
            currentUpdatedAt: Now,
            currentJson: BookingJson(BookingStatus.Pending));
        var outbox = new FakeOutbox();
        outbox.Operations.Add(operation);
        var viewModel = new SyncConflictViewModel(outbox, new FakeResolver());

        await viewModel.InitializeAsync(operation.Id);

        Assert.True(viewModel.IsBookingConflict);
        Assert.True(viewModel.ShowBookingRedirect);
        Assert.False(viewModel.ShowConflict);
        Assert.Equal("Перенос записи", viewModel.KindText);
        Assert.Equal(
            "Слот уже занят. Выберите другое время.",
            viewModel.Description);
        Assert.Equal(ExpectedBookingLocation(operation.Id), viewModel.BookingConflictLocation);
        Assert.False(viewModel.CanKeepServer);
        Assert.False(viewModel.CanRetryMine);
        Assert.False(viewModel.CanEdit);
        Assert.False(viewModel.CanDeleteAnyway);
        Assert.Empty(viewModel.ServerFields);
        Assert.Empty(viewModel.LocalFields);
        Assert.Null(viewModel.ServerSummary);
        Assert.Null(viewModel.LocalSummary);
    }

    [Fact]
    public async Task InitializeAsync_ResolvedBookingConflict_ShowsMissingWithoutRedirect()
    {
        using var _ = UseLocale(Locale.Ru);
        var resolved = CreateBookingOperation(
            OutboxOperationStatus.Conflict,
            "booking.add.overlap") with
        {
            Status = OutboxOperationStatus.Pending,
            Conflict = null,
        };
        var outbox = new FakeOutbox();
        outbox.Operations.Add(resolved);
        var viewModel = new SyncConflictViewModel(outbox, new FakeResolver());

        await viewModel.InitializeAsync(resolved.Id);

        Assert.True(viewModel.IsMissing);
        Assert.True(viewModel.ShowMissing);
        Assert.False(viewModel.IsBookingConflict);
        Assert.False(viewModel.ShowBookingRedirect);
        Assert.Null(viewModel.BookingConflictLocation);
        Assert.False(viewModel.OpenBookingConflictCommand.CanExecute(null));
    }

    [Fact]
    public async Task OnOutboxChangedAsync_DeletedBookingConflict_ShowsMissingWithoutRedirect()
    {
        using var _ = UseLocale(Locale.Ru);
        var operation = CreateBookingOperation(
            OutboxOperationStatus.Conflict,
            "booking.add.overlap");
        var outbox = new FakeOutbox();
        outbox.Operations.Add(operation);
        var viewModel = new SyncConflictViewModel(outbox, new FakeResolver());

        await viewModel.InitializeAsync(operation.Id);
        Assert.True(viewModel.ShowBookingRedirect);

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Deleted, operation));

        Assert.True(viewModel.IsMissing);
        Assert.True(viewModel.ShowMissing);
        Assert.False(viewModel.ShowBookingRedirect);
        Assert.Null(viewModel.BookingConflictLocation);
        Assert.Null(outbox.DeletedId);
    }

    [Fact]
    public async Task InitializeAsync_OldBookingCancelConflict_KeepsStageThreeComparison()
    {
        using var _ = UseLocale(Locale.Ru);
        var operation = OldOperation(
            OutboxOperations.CancelBooking(BookingId),
            "booking.cancel.invalidStatus",
            "bookings",
            BookingJson(BookingStatus.Completed),
            Now);
        var outbox = new FakeOutbox();
        outbox.Operations.Add(operation);
        var viewModel = new SyncConflictViewModel(outbox, new FakeResolver());

        await viewModel.InitializeAsync(operation.Id);

        Assert.False(viewModel.IsBookingConflict);
        Assert.True(viewModel.ShowConflict);
        Assert.False(viewModel.ShowBookingRedirect);
        Assert.True(viewModel.CanKeepServer);
        Assert.False(viewModel.CanRetryMine);
        Assert.False(viewModel.CanEdit);
        Assert.False(viewModel.CanDeleteAnyway);
        Assert.Null(viewModel.BookingConflictLocation);
        Assert.False(viewModel.OpenBookingConflictCommand.CanExecute(null));
        Assert.Equal("Отмена записи", viewModel.KindText);
        Assert.Equal("Отмена записи", viewModel.LocalSummary);
        Assert.Equal(
            "Завершена",
            viewModel.ServerFields.Single(field => field.Label == "Запись").Value);
    }

    private static string ExpectedBookingLocation(Guid operationId) =>
        string.Concat(
            OfflineRoutes.BookingConflict,
            "?",
            OfflineRoutes.BookingConflictQuery,
            "=",
            operationId.ToString("D"));

    private static OutboxOperation CreateBookingOperation(
        OutboxOperationStatus status,
        string? code = null,
        string? barberName = null,
        string? serviceName = null,
        string? salonName = null,
        Guid? operationId = null)
    {
        var request = OutboxOperations.CreateBooking(
            BarberId,
            ServiceId,
            null,
            SalonId,
            SlotDate,
            SlotStart,
            null,
            2400m,
            barberName,
            serviceName,
            salonName);

        return Operation(request, status, code, "bookings", operationId);
    }

    private static OutboxOperation RescheduleBookingOperation(
        OutboxOperationStatus status,
        string? code = null,
        Guid? operationId = null,
        DateTimeOffset? currentUpdatedAt = null,
        string? currentJson = null)
    {
        var request = OutboxOperations.RescheduleBooking(
            BookingId,
            SlotDate,
            SlotStart,
            null);

        return Operation(
            request,
            status,
            code,
            "bookings",
            operationId,
            currentUpdatedAt,
            currentJson);
    }

    private static OutboxOperation OldOperation(
        OutboxEnqueueRequest request,
        string code,
        string resource,
        string? currentJson = null,
        DateTimeOffset? currentUpdatedAt = null) =>
        Operation(
            request,
            OutboxOperationStatus.Conflict,
            code,
            resource,
            null,
            currentUpdatedAt,
            currentJson);

    private static OutboxOperation Operation(
        OutboxEnqueueRequest request,
        OutboxOperationStatus status,
        string? code = null,
        string resource = "bookings",
        Guid? operationId = null,
        DateTimeOffset? currentUpdatedAt = null,
        string? currentJson = null)
    {
        var id = operationId ?? Guid.CreateVersion7();
        var conflict = status == OutboxOperationStatus.Conflict
            ? new OutboxConflict(
                code ?? "conflict",
                resource,
                BookingId,
                currentUpdatedAt,
                false,
                currentJson)
            : null;

        return new OutboxOperation(
            id,
            OwnerId,
            request.Kind,
            request.EntityKey,
            request.PayloadJson,
            string.Concat("key-", id.ToString("N")),
            status,
            1,
            Now,
            Now,
            null,
            conflict is null ? null : 409,
            conflict?.Code,
            conflict is null ? [] : [conflict.Code],
            conflict);
    }

    private static string BookingJson(BookingStatus status) =>
        JsonSerializer.Serialize(
            new BookingResponse(
                BookingId,
                OwnerId,
                BarberId,
                ServiceId,
                SalonId,
                SlotStart,
                SlotStart.AddHours(1),
                2400m,
                status,
                "key",
                null,
                null,
                null,
                Now,
                false,
                UpdatedAt: Now),
            ApiJson.Options);

    private static RestoreLocale UseLocale(Locale locale)
    {
        var previous = Loc.Current;
        var localization = new CoreLocalization(
            new InMemoryLocaleStore(locale),
            initialLocale: locale);

        localization.Initialize();
        Loc.Current = localization;

        return new RestoreLocale(previous);
    }

    private sealed class RestoreLocale(ILocalization previous) : IDisposable
    {
        public void Dispose() => Loc.Current = previous;
    }

    /// <summary>
    /// Очередь в памяти: экрану нужны только чтение и удаление. Возвращает строки текущего
    /// владельца, как это делает настоящий <see cref="IOutbox"/>.
    /// </summary>
    private sealed class FakeOutbox : IOutbox
    {
        public List<OutboxOperation> Operations { get; } = [];

        public Exception? GetException { get; set; }

        public Guid? DeletedId { get; private set; }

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
            CancellationToken cancellationToken = default)
        {
            DeletedId = operationId;
            return Task.FromResult(true);
        }

        public Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<int> CountUnsentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Operations.Count);
    }

    /// <summary>
    /// Резолвер-двойник: фиксирует вызов, чтобы проверить отсутствие решения из общего
    /// экрана для конфликта брони.
    /// </summary>
    private sealed class FakeResolver : IOutboxConflictResolver
    {
        public Guid? RetriedId { get; private set; }

        public Guid? EditedId { get; private set; }

        public Task<bool> RetryMineAsync(
            Guid operationId,
            CancellationToken cancellationToken = default)
        {
            RetriedId = operationId;
            return Task.FromResult(true);
        }

        public Task<bool> EditAndRetryAsync(
            Guid operationId,
            string payloadJson,
            CancellationToken cancellationToken = default)
        {
            EditedId = operationId;
            return Task.FromResult(true);
        }
    }
}
