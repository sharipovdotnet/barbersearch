using System.Text.Json;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Sync;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки экрана сравнения конфликта: разбор серверного снимка и payload, доступность
/// действий по виду операции, решения, ошибки резолвера и пересчёт по событиям очереди.
/// </summary>
public sealed class SyncConflictViewModelTests
{
    private static readonly Guid OwnerId =
        Guid.Parse("9e830000-0000-4000-8000-0000000000a1");
    private static readonly Guid ReviewId =
        Guid.Parse("9e830000-0000-4000-8000-0000000000c1");
    private static readonly Guid BookingId =
        Guid.Parse("9e830000-0000-4000-8000-0000000000d1");
    private static readonly Guid BarberId =
        Guid.Parse("9e830000-0000-4000-8000-0000000000b1");
    private static readonly Guid ServiceId =
        Guid.Parse("9e830000-0000-4000-8000-0000000000e1");
    private static readonly Guid SalonId =
        Guid.Parse("9e830000-0000-4000-8000-0000000000f1");
    private static readonly DateTimeOffset Now =
        new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset BaseVersion =
        new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ServerVersion =
        new(2026, 12, 1, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task InitializeAsync_ReviewUpdate_LoadsServerAndLocalComparison()
    {
        var operation = Operation(
            OutboxOperationKind.ReviewUpdate,
            serverJson: ReviewJson(5, "Серверный текст"),
            payloadJson: OutboxOperations.UpdateReview(ReviewId, 3, "Мой текст").PayloadJson);
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.IsMissing);
        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.ShowConflict);
        Assert.False(viewModel.ShowMissing);
        Assert.True(viewModel.HasConflict);
        Assert.Equal("Отзыв", viewModel.KindText);
        Assert.Equal(
            "Отзыв изменился на сервере, пока приложение было без сети.",
            viewModel.Description);
        Assert.Equal("5 / 5", Field(viewModel.ServerFields, "Оценка"));
        Assert.Equal("Серверный текст", viewModel.ServerBody);
        Assert.True(viewModel.HasServerBody);
        Assert.Equal("3 / 5", Field(viewModel.LocalFields, "Оценка"));
        Assert.Equal("Мой текст", viewModel.LocalBody);
        Assert.True(viewModel.HasLocalBody);
        Assert.True(viewModel.CanKeepServer);
        Assert.True(viewModel.CanRetryMine);
        Assert.True(viewModel.CanEdit);
        Assert.False(viewModel.CanDeleteAnyway);
        Assert.True(viewModel.KeepServerCommand.CanExecute(null));
        Assert.True(viewModel.RetryMineCommand.CanExecute(null));
        Assert.True(viewModel.EditCommand.CanExecute(null));
        Assert.False(viewModel.DeleteAnywayCommand.CanExecute(null));
    }

    [Fact]
    public async Task InitializeAsync_ProfileUpdate_LoadsServerAndLocalFields()
    {
        var operation = Operation(
            OutboxOperationKind.ProfileUpdate,
            serverJson: ProfileJson(
                avatarUrl: "https://example.test/avatar.jpg",
                telegramUsername: "server_tg",
                maxUsername: "server_max"),
            payloadJson: OutboxOperations.UpdateProfile(
                "Анна",
                "Клиентова",
                "+79000000000",
                telegramUsername: "local_tg",
                maxUsername: "local_max").PayloadJson);
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        var viewModel = harness.ViewModel;

        Assert.Equal("Личные данные", viewModel.KindText);
        Assert.Equal(
            "Профиль изменился на сервере, пока приложение было без сети.",
            viewModel.Description);
        Assert.Equal(6, viewModel.ServerFields.Count);
        Assert.Equal("Анна", Field(viewModel.ServerFields, "Имя"));
        Assert.Equal("Клиентова", Field(viewModel.ServerFields, "Фамилия"));
        Assert.Equal("+79000000000", Field(viewModel.ServerFields, "Телефон"));
        Assert.Equal(
            "https://example.test/avatar.jpg",
            Field(viewModel.ServerFields, "Аватар"));
        Assert.Equal("server_tg", Field(viewModel.ServerFields, "Telegram"));
        Assert.Equal("server_max", Field(viewModel.ServerFields, "Max"));
        Assert.Equal(5, viewModel.LocalFields.Count);
        Assert.Equal("Анна", Field(viewModel.LocalFields, "Имя"));
        Assert.Equal("Клиентова", Field(viewModel.LocalFields, "Фамилия"));
        Assert.Equal("+79000000000", Field(viewModel.LocalFields, "Телефон"));
        Assert.Equal("local_tg", Field(viewModel.LocalFields, "Telegram"));
        Assert.Equal("local_max", Field(viewModel.LocalFields, "Max"));
        Assert.True(viewModel.CanRetryMine);
        Assert.True(viewModel.CanEdit);
        Assert.False(viewModel.CanDeleteAnyway);
    }

    [Fact]
    public async Task InitializeAsync_ProfileUpdateWithoutAvatar_ShowsNotSpecified()
    {
        var operation = Operation(
            OutboxOperationKind.ProfileUpdate,
            serverJson: ProfileJson(phoneNumber: null, avatarUrl: null));
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.Equal("Не указан", Field(harness.ViewModel.ServerFields, "Телефон"));
        Assert.Equal("Не указан", Field(harness.ViewModel.ServerFields, "Аватар"));
        Assert.Equal("Не указан", Field(harness.ViewModel.ServerFields, "Telegram"));
        Assert.Equal("Не указан", Field(harness.ViewModel.ServerFields, "Max"));
    }

    [Fact]
    public async Task InitializeAsync_ReviewDelete_OffersDeleteAnywayWithoutRetryOrEdit()
    {
        var operation = Operation(
            OutboxOperationKind.ReviewDelete,
            serverJson: ReviewJson(2, "Серверный текст"),
            payloadJson: OutboxOperations.DeleteReview(ReviewId).PayloadJson);
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.CanKeepServer);
        Assert.False(viewModel.CanRetryMine);
        Assert.False(viewModel.CanEdit);
        Assert.True(viewModel.CanDeleteAnyway);
        Assert.Equal("Удалить отзыв", viewModel.LocalSummary);
        Assert.True(viewModel.HasLocalSummary);
        Assert.Empty(viewModel.LocalFields);
        Assert.Equal("2 / 5", Field(viewModel.ServerFields, "Оценка"));
        Assert.True(viewModel.KeepServerCommand.CanExecute(null));
        Assert.False(viewModel.RetryMineCommand.CanExecute(null));
        Assert.False(viewModel.EditCommand.CanExecute(null));
        Assert.True(viewModel.DeleteAnywayCommand.CanExecute(null));
    }

    [Fact]
    public async Task InitializeAsync_BookingCancelCompleted_HidesRetryEditAndDeleteAnyway()
    {
        var operation = Operation(
            OutboxOperationKind.BookingCancel,
            serverJson: BookingJson(BookingStatus.Completed));
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.HasConflict);
        Assert.Equal("Отмена записи", viewModel.KindText);
        Assert.Equal(
            "Запись изменилась на сервере, пока приложение было без сети.",
            viewModel.Description);
        Assert.False(viewModel.CanRetryMine);
        Assert.False(viewModel.CanEdit);
        Assert.False(viewModel.CanDeleteAnyway);
        Assert.True(viewModel.CanKeepServer);
        Assert.Equal("Отмена записи", viewModel.LocalSummary);
        Assert.Equal("Завершена", Field(viewModel.ServerFields, "Запись"));
        Assert.Contains(
            viewModel.ServerFields,
            field => field.Label == "Дата" && !string.IsNullOrWhiteSpace(field.Value));
        Assert.False(viewModel.RetryMineCommand.CanExecute(null));
        Assert.False(viewModel.EditCommand.CanExecute(null));
        Assert.False(viewModel.DeleteAnywayCommand.CanExecute(null));
    }

    [Fact]
    public async Task InitializeAsync_BookingCancelNoShow_ShowsNoShowStatus()
    {
        var operation = Operation(
            OutboxOperationKind.BookingCancel,
            serverJson: BookingJson(BookingStatus.NoShow));
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.Equal("Неявка", Field(harness.ViewModel.ServerFields, "Запись"));
    }

    [Fact]
    public async Task InitializeAsync_MissingOperation_ShowsMissingState()
    {
        var viewModel = new Harness().ViewModel;

        await viewModel.InitializeAsync(Guid.NewGuid());

        Assert.True(viewModel.IsMissing);
        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.ShowMissing);
        Assert.False(viewModel.ShowConflict);
        Assert.False(viewModel.HasConflict);
        Assert.Equal("Нет изменений, требующих решения.", viewModel.MissingText);
        Assert.False(viewModel.CanKeepServer);
        Assert.False(viewModel.CanRetryMine);
        Assert.False(viewModel.CanEdit);
        Assert.False(viewModel.CanDeleteAnyway);
        Assert.False(viewModel.KeepServerCommand.CanExecute(null));
        Assert.False(viewModel.RetryMineCommand.CanExecute(null));
        Assert.False(viewModel.EditCommand.CanExecute(null));
        Assert.False(viewModel.DeleteAnywayCommand.CanExecute(null));
    }

    [Fact]
    public async Task InitializeAsync_ResolvedOperation_ShowsMissingState()
    {
        var operation = Operation(OutboxOperationKind.ReviewUpdate);
        var resolved = operation with
        {
            Status = OutboxOperationStatus.Pending,
            Conflict = null,
        };
        var harness = new Harness(resolved);

        await harness.ViewModel.InitializeAsync(resolved.Id);

        Assert.True(harness.ViewModel.IsMissing);
        Assert.True(harness.ViewModel.ShowMissing);
    }

    [Fact]
    public async Task InitializeAsync_StorageFailure_ShowsMissingState()
    {
        var harness = new Harness();
        harness.Outbox.GetException = new OutboxStorageException(
            "Хранилище очереди недоступно.");

        await harness.ViewModel.InitializeAsync(Guid.NewGuid());

        Assert.True(harness.ViewModel.IsMissing);
        Assert.True(harness.ViewModel.ShowMissing);
        Assert.False(harness.ViewModel.IsLoading);
    }

    [Fact]
    public async Task InitializeAsync_ReviewUpdateWithoutVersion_HidesRetryAndEdit()
    {
        var operation = Operation(
            OutboxOperationKind.ReviewUpdate,
            includeVersion: false);
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.CanKeepServer);
        Assert.False(viewModel.CanRetryMine);
        Assert.False(viewModel.CanEdit);
        Assert.False(viewModel.CanDeleteAnyway);
    }

    [Fact]
    public async Task InitializeAsync_ReviewDeleteWithoutVersion_HidesDeleteAnyway()
    {
        var operation = Operation(
            OutboxOperationKind.ReviewDelete,
            includeVersion: false);
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.CanKeepServer);
        Assert.False(harness.ViewModel.CanDeleteAnyway);
    }

    [Fact]
    public async Task InitializeAsync_CurrentDeleted_ShowsServerMissingData()
    {
        var operation = Operation(
            OutboxOperationKind.ReviewUpdate,
            serverJson: string.Empty,
            currentDeleted: true);
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        var viewModel = harness.ViewModel;

        Assert.Equal("Отзыв больше не существует.", viewModel.ServerSummary);
        Assert.True(viewModel.HasServerSummary);
        Assert.Empty(viewModel.ServerFields);
        Assert.Null(viewModel.ServerBody);
        Assert.False(string.IsNullOrWhiteSpace(viewModel.LocalBody));
    }

    [Fact]
    public async Task InitializeAsync_MalformedServerJson_DoesNotThrow()
    {
        var operation = Operation(
            OutboxOperationKind.ReviewUpdate,
            serverJson: "{not json");
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.False(harness.ViewModel.IsMissing);
        Assert.Equal(
            "Есть изменения, которые требуют решения.",
            harness.ViewModel.ServerSummary);
        Assert.Empty(harness.ViewModel.ServerFields);
        Assert.NotNull(harness.ViewModel.LocalBody);
    }

    [Fact]
    public async Task InitializeAsync_MalformedPayload_ShowsLocalFallback()
    {
        var operation = Operation(
            OutboxOperationKind.ProfileUpdate,
            payloadJson: "{not json");
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.Equal(
            "Есть изменения, которые требуют решения.",
            harness.ViewModel.LocalSummary);
        Assert.Empty(harness.ViewModel.LocalFields);
    }

    [Fact]
    public async Task KeepServerCommand_Success_DeletesOperationAndRequestsClose()
    {
        var operation = Operation(OutboxOperationKind.ReviewUpdate);
        var harness = new Harness(operation);
        var closes = 0;

        await harness.ViewModel.InitializeAsync(operation.Id);

        harness.ViewModel.CloseRequested += (_, _) => closes++;

        await harness.ViewModel.KeepServerCommand.ExecuteAsync(null);

        Assert.Equal(operation.Id, harness.Outbox.DeletedId);
        Assert.Equal(1, closes);
        Assert.True(harness.ViewModel.IsMissing);
        Assert.Null(harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task KeepServerCommand_DeleteReturnsFalse_ShowsErrorWithoutClose()
    {
        var operation = Operation(OutboxOperationKind.ReviewUpdate);
        var harness = new Harness(operation);
        var closes = 0;

        harness.Outbox.DeleteResult = false;

        await harness.ViewModel.InitializeAsync(operation.Id);

        harness.ViewModel.CloseRequested += (_, _) => closes++;

        await harness.ViewModel.KeepServerCommand.ExecuteAsync(null);

        Assert.Equal(
            "Изменение не отправлено. Повторите попытку.",
            harness.ViewModel.ErrorMessage);
        Assert.True(harness.ViewModel.HasError);
        Assert.Equal(0, closes);
        Assert.False(harness.ViewModel.IsMissing);
    }

    [Fact]
    public async Task KeepServerCommand_DeleteThrows_ShowsErrorWithoutClose()
    {
        var operation = Operation(OutboxOperationKind.ReviewUpdate);
        var harness = new Harness(operation);
        var closes = 0;

        harness.Outbox.DeleteException = new OutboxStorageException(
            "Хранилище очереди недоступно.");

        await harness.ViewModel.InitializeAsync(operation.Id);

        harness.ViewModel.CloseRequested += (_, _) => closes++;

        await harness.ViewModel.KeepServerCommand.ExecuteAsync(null);

        Assert.Equal(
            "Изменение не отправлено. Повторите попытку.",
            harness.ViewModel.ErrorMessage);
        Assert.Equal(0, closes);
    }

    [Fact]
    public async Task RetryMineCommand_Success_RetriesAndRequestsClose()
    {
        var operation = Operation(OutboxOperationKind.ReviewUpdate);
        var harness = new Harness(operation);
        var closes = 0;

        await harness.ViewModel.InitializeAsync(operation.Id);

        harness.ViewModel.CloseRequested += (_, _) => closes++;

        await harness.ViewModel.RetryMineCommand.ExecuteAsync(null);

        Assert.Equal(operation.Id, harness.Resolver.RetriedId);
        Assert.Equal(1, closes);
        Assert.True(harness.ViewModel.IsMissing);
    }

    [Fact]
    public async Task RetryMineCommand_ResolverReturnsFalse_ShowsConflictErrorWithoutClose()
    {
        var operation = Operation(OutboxOperationKind.ReviewUpdate);
        var harness = new Harness(operation);
        var closes = 0;

        harness.Resolver.Result = false;

        await harness.ViewModel.InitializeAsync(operation.Id);

        harness.ViewModel.CloseRequested += (_, _) => closes++;

        await harness.ViewModel.RetryMineCommand.ExecuteAsync(null);

        Assert.Equal(
            "Изменение не отправлено из-за конфликта.",
            harness.ViewModel.ErrorMessage);
        Assert.Equal(0, closes);
        Assert.False(harness.ViewModel.IsMissing);
    }

    [Fact]
    public async Task RetryMineCommand_ResolverThrows_ShowsConflictErrorWithoutClose()
    {
        var operation = Operation(OutboxOperationKind.ReviewUpdate);
        var harness = new Harness(operation);
        var closes = 0;

        harness.Resolver.Exception = new OutboxStorageException(
            "Хранилище очереди недоступно.");

        await harness.ViewModel.InitializeAsync(operation.Id);

        harness.ViewModel.CloseRequested += (_, _) => closes++;

        await harness.ViewModel.RetryMineCommand.ExecuteAsync(null);

        Assert.Equal(
            "Изменение не отправлено из-за конфликта.",
            harness.ViewModel.ErrorMessage);
        Assert.Equal(0, closes);
    }

    [Fact]
    public async Task DeleteAnywayCommand_ReviewDelete_RetriesAndRequestsClose()
    {
        var operation = Operation(OutboxOperationKind.ReviewDelete);
        var harness = new Harness(operation);
        var closes = 0;

        await harness.ViewModel.InitializeAsync(operation.Id);

        harness.ViewModel.CloseRequested += (_, _) => closes++;

        await harness.ViewModel.DeleteAnywayCommand.ExecuteAsync(null);

        Assert.Equal(operation.Id, harness.Resolver.RetriedId);
        Assert.Equal(1, closes);
    }

    [Fact]
    public async Task DeleteAnywayCommand_ResolverReturnsFalse_ShowsConflictError()
    {
        var operation = Operation(OutboxOperationKind.ReviewDelete);
        var harness = new Harness(operation);

        harness.Resolver.Result = false;

        await harness.ViewModel.InitializeAsync(operation.Id);

        await harness.ViewModel.DeleteAnywayCommand.ExecuteAsync(null);

        Assert.Equal(
            "Изменение не отправлено из-за конфликта.",
            harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.IsMissing);
    }

    [Fact]
    public async Task EditCommand_ReviewUpdate_RaisesEditRequested()
    {
        var operation = Operation(OutboxOperationKind.ReviewUpdate);
        var harness = new Harness(operation);
        SyncConflictEditRequest? request = null;

        await harness.ViewModel.InitializeAsync(operation.Id);

        harness.ViewModel.EditRequested += (_, edit) => request = edit;

        harness.ViewModel.EditCommand.Execute(null);

        Assert.NotNull(request);
        Assert.Equal(operation.Id, request!.OperationId);
        Assert.Equal(OutboxOperationKind.ReviewUpdate, request.Kind);
    }

    [Fact]
    public async Task EditCommand_ProfileUpdate_RaisesEditRequested()
    {
        var operation = Operation(OutboxOperationKind.ProfileUpdate);
        var harness = new Harness(operation);
        SyncConflictEditRequest? request = null;

        await harness.ViewModel.InitializeAsync(operation.Id);

        harness.ViewModel.EditRequested += (_, edit) => request = edit;

        harness.ViewModel.EditCommand.Execute(null);

        Assert.NotNull(request);
        Assert.Equal(operation.Id, request!.OperationId);
        Assert.Equal(OutboxOperationKind.ProfileUpdate, request.Kind);
    }

    [Fact]
    public async Task EditCommand_BookingCancel_IsNotExecutable()
    {
        var operation = Operation(OutboxOperationKind.BookingCancel);
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.False(harness.ViewModel.EditCommand.CanExecute(null));
    }

    [Fact]
    public async Task OnOutboxChangedAsync_ConflictForCurrentOperation_UpdatesComparison()
    {
        var operation = Operation(
            OutboxOperationKind.ReviewUpdate,
            serverJson: ReviewJson(5, "Старый серверный"));
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        var updated = operation with
        {
            Conflict = operation.Conflict! with
            {
                CurrentUpdatedAt = ServerVersion.AddMinutes(1),
                CurrentJson = ReviewJson(4, "Новый серверный"),
            },
        };

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Conflict, updated));

        Assert.False(harness.ViewModel.IsMissing);
        Assert.Equal("4 / 5", Field(harness.ViewModel.ServerFields, "Оценка"));
        Assert.Equal("Новый серверный", harness.ViewModel.ServerBody);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_DeletedForCurrentOperation_ShowsMissingState()
    {
        var operation = Operation(OutboxOperationKind.ReviewUpdate);
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Deleted, operation));

        Assert.True(harness.ViewModel.IsMissing);
        Assert.True(harness.ViewModel.ShowMissing);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_RetryingForCurrentOperation_ShowsMissingState()
    {
        var operation = Operation(OutboxOperationKind.ReviewUpdate);
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(
                OutboxChangeKind.Retrying,
                operation with
                {
                    Status = OutboxOperationStatus.Pending,
                    Conflict = null,
                }));

        Assert.True(harness.ViewModel.IsMissing);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_OtherOperation_DoesNotChangeComparison()
    {
        var operation = Operation(OutboxOperationKind.ReviewUpdate);
        var harness = new Harness(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        var other = Operation(OutboxOperationKind.ProfileUpdate);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Deleted, other));

        Assert.False(harness.ViewModel.IsMissing);
        Assert.NotNull(harness.ViewModel.LocalBody);
        Assert.Equal("Мой текст", harness.ViewModel.LocalBody);
    }

    [Fact]
    public void InitializeAsync_InitialState_ShowsLoading()
    {
        var viewModel = new Harness().ViewModel;

        Assert.True(viewModel.IsLoading);
        Assert.True(viewModel.ShowLoading);
        Assert.False(viewModel.ShowMissing);
        Assert.False(viewModel.ShowConflict);
    }

    private static string Field(IEnumerable<SyncConflictField> fields, string label) =>
        Assert.Single(fields, field => field.Label == label).Value;

    private static OutboxOperation Operation(
        OutboxOperationKind kind,
        Guid? operationId = null,
        string? serverJson = null,
        string? payloadJson = null,
        DateTimeOffset? currentUpdatedAt = null,
        bool includeVersion = true,
        bool currentDeleted = false)
    {
        var id = operationId ?? Guid.CreateVersion7();
        var (entityId, entityKey, code, resource, payload) = kind switch
        {
            OutboxOperationKind.ReviewUpdate => (
                ReviewId,
                OutboxEntityKeys.Review(ReviewId),
                "review.update.concurrencyConflict",
                "reviews",
                payloadJson ?? OutboxOperations.UpdateReview(ReviewId, 3, "Мой текст").PayloadJson),
            OutboxOperationKind.ReviewDelete => (
                ReviewId,
                OutboxEntityKeys.Review(ReviewId),
                "review.delete.concurrencyConflict",
                "reviews",
                payloadJson ?? OutboxOperations.DeleteReview(ReviewId).PayloadJson),
            OutboxOperationKind.ProfileUpdate => (
                OwnerId,
                OutboxEntityKeys.Profile,
                "user.update.concurrencyConflict",
                "profile",
                payloadJson ?? OutboxOperations.UpdateProfile(
                    "Анна",
                    "Клиентова",
                    "+79000000000").PayloadJson),
            OutboxOperationKind.BookingCancel => (
                BookingId,
                OutboxEntityKeys.Booking(BookingId),
                "booking.cancel.invalidStatus",
                "bookings",
                payloadJson ?? OutboxOperations.CancelBooking(BookingId).PayloadJson),
            _ => (Guid.Empty, "other", "conflict", "other", payloadJson ?? "{}"),
        };
        var json = serverJson ?? DefaultServerJson(kind);
        var conflict = new OutboxConflict(
            code,
            resource,
            entityId,
            includeVersion ? currentUpdatedAt ?? ServerVersion : null,
            currentDeleted,
            json);

        return new OutboxOperation(
            id,
            OwnerId,
            kind,
            entityKey,
            payload,
            string.Concat("key-", id.ToString("N")),
            OutboxOperationStatus.Conflict,
            1,
            Now,
            Now,
            null,
            409,
            code,
            [code],
            conflict);
    }

    private static string? DefaultServerJson(OutboxOperationKind kind) => kind switch
    {
        OutboxOperationKind.ReviewUpdate or OutboxOperationKind.ReviewDelete =>
            ReviewJson(5, "Серверный текст"),
        OutboxOperationKind.ProfileUpdate => ProfileJson(),
        OutboxOperationKind.BookingCancel => BookingJson(BookingStatus.Completed),
        _ => null,
    };

    private static string ReviewJson(int rating = 5, string? text = "Серверный текст") =>
        JsonSerializer.Serialize(
            new MyReviewResponse(
                ReviewId,
                rating,
                text,
                true,
                Now,
                ServerVersion,
                new MyReviewBarberResponse(BarberId, "Мастер"),
                new MyReviewVisitResponse(
                    BookingId,
                    Now,
                    "Europe/Moscow",
                    2400m,
                    "Стрижка",
                    "Салон")),
            ApiJson.Options);

    private static string ProfileJson(
        string? phoneNumber = "+79000000000",
        string? avatarUrl = null,
        string? telegramUsername = null,
        string? maxUsername = null) =>
        JsonSerializer.Serialize(
            new MyProfileResponse(
                OwnerId,
                "user@example.test",
                "Анна",
                "Клиентова",
                phoneNumber,
                avatarUrl,
                UserRole.Customer,
                null,
                true,
                true,
                Now,
                null,
                false,
                PhotoModerationStatus.Approved,
                null,
                ServerVersion,
                TelegramUsername: telegramUsername,
                IsTelegramUsernameVerified: false,
                MaxUsername: maxUsername),
            ApiJson.Options);

    private static string BookingJson(
        BookingStatus status,
        DateTimeOffset? startAt = null) =>
        JsonSerializer.Serialize(
            new BookingResponse(
                BookingId,
                OwnerId,
                BarberId,
                ServiceId,
                SalonId,
                startAt ?? Now,
                (startAt ?? Now).AddHours(1),
                2400m,
                status,
                "key",
                null,
                null,
                null,
                Now,
                false),
            ApiJson.Options);

    /// <summary>
    /// Собранный экран с очередью и резолвером-двойником.
    /// </summary>
    private sealed class Harness
    {
        public Harness(params OutboxOperation[] operations)
        {
            Outbox.Operations.AddRange(operations);
            ViewModel = new SyncConflictViewModel(Outbox, Resolver);
        }

        public FakeOutbox Outbox { get; } = new();

        public FakeResolver Resolver { get; } = new();

        public SyncConflictViewModel ViewModel { get; }
    }

    /// <summary>
    /// Очередь в памяти: экрану нужны чтение и удаление.
    /// </summary>
    private sealed class FakeOutbox : IOutbox
    {
        public List<OutboxOperation> Operations { get; } = [];

        public Exception? GetException { get; set; }

        public Exception? DeleteException { get; set; }

        public bool DeleteResult { get; set; } = true;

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

            return DeleteException is null
                ? Task.FromResult(DeleteResult)
                : Task.FromException<bool>(DeleteException);
        }

        public Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<int> CountUnsentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Operations.Count);
    }

    /// <summary>
    /// Резолвер-двойник: возвращает заданный результат или падает заданной ошибкой.
    /// </summary>
    private sealed class FakeResolver : IOutboxConflictResolver
    {
        public bool Result { get; set; } = true;

        public Exception? Exception { get; set; }

        public Guid? RetriedId { get; private set; }

        public Task<bool> RetryMineAsync(
            Guid operationId,
            CancellationToken cancellationToken = default)
        {
            RetriedId = operationId;

            return Exception is null
                ? Task.FromResult(Result)
                : Task.FromException<bool>(Exception);
        }

        public Task<bool> EditAndRetryAsync(
            Guid operationId,
            string payloadJson,
            CancellationToken cancellationToken = default) =>
            Task.FromException<bool>(new NotSupportedException());
    }
}
