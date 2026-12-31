using System.Net;
using System.Text.Json;
using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Bookings.CreateBooking;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.HairServices.GetHairServices;
using BarberSearch.Contracts.Reviews.GetReviews;
using BarberSearch.Contracts.Salons.GetSalonDirectory;
using BarberSearch.Contracts.Specializations.GetSpecializations;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.HairServices;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Bookings;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Экран решения конфликта офлайн-брони: создание, перенос, сеть, снимок и решение.
/// </summary>
/// <remarks>
/// Проверки идут через тот же <see cref="OutboxConflictResolver"/> и
/// <see cref="OutboxService"/>, что и приложение: ключ идемпотентности и строка очереди не
/// должны меняться при выборе нового времени или цены. Серверные данные подменяются
/// поддельными API, сеть — подсказкой <see cref="IConnectivity"/>.
/// </remarks>
public sealed class BookingConflictViewModelTests
{
    private static readonly Guid OwnerId = Guid.Parse("8a400000-0000-4000-8000-000000000001");
    private static readonly Guid BarberId = Guid.Parse("8a400000-0000-4000-8000-0000000000b1");
    private static readonly Guid ServiceId = Guid.Parse("8a400000-0000-4000-8000-0000000000b2");
    private static readonly Guid HairServiceId = Guid.Parse("8a400000-0000-4000-8000-0000000000b3");
    private static readonly Guid SalonId = Guid.Parse("8a400000-0000-4000-8000-0000000000c1");
    private static readonly Guid BookingId = Guid.Parse("8a400000-0000-4000-8000-0000000000d1");
    private static readonly DateOnly SlotDate = new(2026, 12, 20);
    private static readonly DateTimeOffset SlotStart = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InitializeAsync_MissingOperation_ShowsMissingState()
    {
        var harness = new Harness();

        await harness.ViewModel.InitializeAsync(Guid.CreateVersion7());

        Assert.True(harness.ViewModel.ShowMissing);
        Assert.False(harness.ViewModel.ShowConflict);
        Assert.Equal("Нет изменений, требующих решения.", harness.ViewModel.MissingText);
        Assert.False(harness.ViewModel.CanKeepServer);
        Assert.False(harness.ViewModel.CanChooseAnotherTime);
    }

    [Fact]
    public async Task InitializeAsync_StorageFailure_ShowsMissingWithoutThrowing()
    {
        var harness = new Harness();
        harness.Outbox.ThrowOnRead = true;

        await harness.ViewModel.InitializeAsync(Guid.CreateVersion7());

        Assert.True(harness.ViewModel.ShowMissing);
        Assert.Equal("Нет изменений, требующих решения.", harness.ViewModel.MissingText);
        Assert.Empty(harness.SearchApi.ProfileCalls);
    }

    [Fact]
    public async Task InitializeAsync_AlreadyResolvedOperation_ShowsResolvedState()
    {
        var harness = new Harness();
        var operation = OperationWithStatus(CreateRequest(), OutboxOperationStatus.Pending);
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.ShowMissing);
        Assert.Equal("Конфликт уже решён.", harness.ViewModel.MissingText);
        Assert.False(harness.ViewModel.CanKeepServer);
        Assert.Empty(harness.Outbox.Deleted);
    }

    [Fact]
    public async Task InitializeAsync_CreateConflict_ShowsOriginalRequestAndProvisionalPrice()
    {
        var harness = new Harness();
        var operation = ConflictOperation(CreateRequest(), "booking.add.overlap");
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.ShowConflict);
        Assert.True(harness.ViewModel.IsCreate);
        Assert.False(harness.ViewModel.IsReschedule);
        Assert.Equal("Тимур", harness.ViewModel.BarberName);
        Assert.Equal("Стрижка", harness.ViewModel.ServiceName);
        Assert.Equal("Салон", harness.ViewModel.SalonName);
        Assert.Equal("Предварительная цена: " + BarberText.Price(2400m), harness.ViewModel.PriceText);
        Assert.Equal("Слот уже занят. Выберите другое время.", harness.ViewModel.Description);
        Assert.Equal("Отменить", harness.ViewModel.KeepServerText);
        Assert.Equal("Записаться", harness.ViewModel.SubmitText);
        Assert.True(harness.ViewModel.CanChooseAnotherTime);
        Assert.Single(harness.ViewModel.Slots);
        Assert.Single(harness.SearchApi.ProfileCalls);
        var call = Assert.Single(harness.SearchApi.SlotCalls);
        Assert.Equal(BarberId, call.BarberProfileId);
        Assert.Equal(HairServiceId, call.HairServiceId);
        Assert.Equal(SalonId, call.SalonId);
        Assert.Equal(SlotDate, call.SlotDate);
    }

    [Fact]
    public async Task InitializeAsync_CreateConflict_LoadsAlternativesForSelectedDate()
    {
        var harness = new Harness();
        var operation = ConflictOperation(CreateRequest(), "booking.add.overlap");
        harness.Outbox.Operations.Add(operation);
        harness.SearchApi.SlotStarts = [SlotStart.AddHours(1), SlotStart.AddHours(3)];
        var selectedDate = SlotDate.AddDays(1);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.Equal(2, harness.ViewModel.Slots.Count);
        Assert.False(harness.ViewModel.AreAlternativesVisible);

        await harness.ViewModel.ChooseAnotherTimeCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.AreAlternativesVisible);
        Assert.Single(harness.SearchApi.SlotCalls);

        await harness.ViewModel.ChangeDateAsync(selectedDate.ToDateTime(TimeOnly.MinValue));

        Assert.Equal(selectedDate, DateOnly.FromDateTime(harness.ViewModel.SelectedDate));
        Assert.Equal(2, harness.SearchApi.SlotCalls.Count);
        Assert.Equal(selectedDate, harness.SearchApi.SlotCalls[1].SlotDate);
    }

    [Fact]
    public async Task InitializeAsync_CreateConflictOffline_DisablesAlternativesAndShowsNetworkText()
    {
        var harness = new Harness(online: false);
        var operation = ConflictOperation(CreateRequest(), "booking.add.overlap");
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.ShowConflict);
        Assert.True(harness.ViewModel.ShowNetworkRequired);
        Assert.True(harness.ViewModel.ShowChooseAnotherTimeAction);
        Assert.False(harness.ViewModel.CanChooseAnotherTime);
        Assert.False(harness.ViewModel.CanSubmitChange);
        Assert.Empty(harness.ViewModel.Slots);
        Assert.Empty(harness.SearchApi.ProfileCalls);
        Assert.Empty(harness.SearchApi.SlotCalls);
        Assert.Empty(harness.Outbox.Deleted);
    }

    [Fact]
    public async Task InitializeAsync_CreatePriceChanged_ShowsNewPriceAndBookButton()
    {
        var harness = new Harness();
        var operation = ConflictOperation(CreateRequest(), "booking.create.priceChanged");
        harness.Outbox.Operations.Add(operation);
        harness.SearchApi.ProfileResponse = CreateProfile(2600m);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.ShowNewPrice);
        Assert.Equal(BarberText.Price(2600m), harness.ViewModel.NewPriceText);
        Assert.Equal("Записаться по новой цене", harness.ViewModel.SubmitText);
        Assert.True(harness.ViewModel.CanSubmitChange);
    }

    [Fact]
    public async Task InitializeAsync_CreatePriceChangedOffline_DoesNotFabricateNewPrice()
    {
        var harness = new Harness(online: false);
        var operation = ConflictOperation(CreateRequest(), "booking.create.priceChanged");
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.False(harness.ViewModel.ShowNewPrice);
        Assert.Equal(string.Empty, harness.ViewModel.NewPriceText);
        Assert.False(harness.ViewModel.CanSubmitChange);
        Assert.True(harness.ViewModel.ShowNetworkRequired);
        Assert.Empty(harness.SearchApi.ProfileCalls);
        Assert.Empty(harness.Outbox.Deleted);
    }

    [Fact]
    public async Task InitializeAsync_CreateServiceMissing_ShowsTerminalWithoutFakeSuccess()
    {
        var harness = new Harness();
        var operation = ConflictOperation(CreateRequest(), "booking.add.overlap");
        harness.Outbox.Operations.Add(operation);
        harness.SearchApi.ProfileResponse = CreateProfile(2400m, includeService: false);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.ShowTerminal);
        Assert.Equal("Эта услуга или салон больше недоступны.", harness.ViewModel.TerminalText);
        Assert.False(harness.ViewModel.CanChooseAnotherTime);
        Assert.False(harness.ViewModel.CanSubmitChange);
        Assert.True(harness.ViewModel.CanKeepServer);
        Assert.Empty(harness.ViewModel.Slots);
        Assert.Empty(harness.SearchApi.SlotCalls);
        Assert.Equal("Отменить", harness.ViewModel.KeepServerText);
    }

    [Fact]
    public async Task InitializeAsync_CreateCardNotFound_ShowsTerminalWithoutFakeSuccess()
    {
        var harness = new Harness();
        var operation = ConflictOperation(CreateRequest(), "booking.add.overlap");
        harness.Outbox.Operations.Add(operation);
        harness.SearchApi.ProfileError = new BarberSearchApiException(
            HttpStatusCode.NotFound,
            "Not found.",
            [ApiErrorCodes.BarberProfile.NotFound],
            new Dictionary<string, string[]>());

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.ShowTerminal);
        Assert.Equal("Эта услуга или салон больше недоступны.", harness.ViewModel.TerminalText);
        Assert.False(harness.ViewModel.CanChooseAnotherTime);
        Assert.Empty(harness.SearchApi.SlotCalls);
    }

    [Fact]
    public async Task InitializeAsync_CreateCardTransportFailure_ShowsNetworkRequiredAndKeepsConflict()
    {
        var harness = new Harness();
        var operation = ConflictOperation(CreateRequest(), "booking.add.overlap");
        harness.Outbox.Operations.Add(operation);
        harness.SearchApi.ProfileError = new HttpRequestException("offline");

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.ShowConflict);
        Assert.True(harness.ViewModel.ShowNetworkRequired);
        Assert.False(harness.ViewModel.CanChooseAnotherTime);
        Assert.False(harness.ViewModel.CanSubmitChange);
        Assert.Empty(harness.ViewModel.Slots);
        Assert.Empty(harness.SearchApi.SlotCalls);
        Assert.Empty(harness.Outbox.Deleted);
    }

    [Fact]
    public async Task InitializeAsync_CreateWithoutNames_ShowsNeutralNamesNotIdentifiers()
    {
        var harness = new Harness(online: false);
        var request = CreateRequest(
            expectedPrice: null,
            barberName: null,
            serviceName: null,
            salonName: null);
        var operation = ConflictOperation(request, "booking.add.overlap");
        harness.Outbox.Operations.Add(operation);
        var payload = CreatePayloadOf(request);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.Equal("Мастер", harness.ViewModel.BarberName);
        Assert.Equal("Услуга", harness.ViewModel.ServiceName);
        Assert.Equal("Салон", harness.ViewModel.SalonName);
        Assert.Equal("Цена уточняется после подтверждения.", harness.ViewModel.PriceText);
        Assert.DoesNotContain(payload.RequestId.ToString(), harness.ViewModel.PriceText, StringComparison.Ordinal);
        Assert.DoesNotContain(BarberId.ToString(), harness.ViewModel.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SubmitChangeAsync_CreateSlotConflict_RewritesSameOperationAndKeepsKey()
    {
        var harness = new RealHarness();
        var request = CreateRequest();
        var payload = CreatePayloadOf(request);
        var conflict = new OutboxConflict(
            "booking.add.overlap",
            "bookings",
            payload.RequestId,
            null,
            false,
            null);
        var operation = await harness.ConflictAsync(request, conflict);
        harness.SearchApi.SlotStarts = [SlotStart.AddHours(1)];

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.ShowConflict);
        Assert.Single(harness.ViewModel.Slots);
        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);
        Assert.True(harness.ViewModel.CanSubmitChange);

        var closed = false;
        harness.ViewModel.CloseRequested += (_, _) => closed = true;

        await harness.ViewModel.SubmitChangeCommand.ExecuteAsync(null);

        var stored = await harness.Store.GetOperationAsync(OwnerId, operation.Id);

        Assert.NotNull(stored);
        Assert.Equal(OutboxOperationStatus.Pending, stored!.Status);
        Assert.Equal(operation.Id, stored.Id);
        Assert.Equal("key-create", stored.IdempotencyKey);
        Assert.Equal(operation.EntityKey, stored.EntityKey);

        var changed = CreatePayloadOf(stored.PayloadJson);

        Assert.Equal(payload.RequestId, changed.RequestId);
        Assert.Equal(SlotStart.AddHours(1), changed.StartAt);
        Assert.Equal(SlotDate, changed.SlotDate);
        Assert.Equal(2400m, changed.ExpectedPrice);
        Assert.Equal("Тимур", changed.BarberName);
        Assert.True(closed);
        Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task SubmitChangeAsync_CreatePriceChanged_UpdatesPriceButKeepsRequestId()
    {
        var harness = new Harness();
        var request = CreateRequest();
        var payload = CreatePayloadOf(request);
        var operation = ConflictOperation(request, "booking.create.priceChanged");
        harness.Outbox.Operations.Add(operation);
        harness.SearchApi.ProfileResponse = CreateProfile(2600m);

        await harness.ViewModel.InitializeAsync(operation.Id);

        await harness.ViewModel.SubmitChangeCommand.ExecuteAsync(null);

        var call = Assert.Single(harness.Resolver.EditCalls);
        Assert.Equal(operation.Id, call.OperationId);

        var changed = CreatePayloadOf(call.PayloadJson);

        Assert.Equal(payload.RequestId, changed.RequestId);
        Assert.Equal(2600m, changed.ExpectedPrice);
        Assert.Equal(payload.StartAt, changed.StartAt);
        Assert.Equal(payload.SlotDate, changed.SlotDate);
        Assert.Equal("Тимур", changed.BarberName);
        Assert.Equal("Стрижка", changed.ServiceName);
        Assert.Equal("Салон", changed.SalonName);
        Assert.Equal("UTC", changed.SalonTimeZoneId);
        Assert.Empty(harness.Outbox.Deleted);
    }

    [Fact]
    public async Task SubmitChangeAsync_ResolverReturnsFalse_ShowsErrorAndKeepsConflict()
    {
        var harness = new Harness();
        var operation = ConflictOperation(CreateRequest(), "booking.add.overlap");
        harness.Outbox.Operations.Add(operation);
        harness.Resolver.Result = false;

        await harness.ViewModel.InitializeAsync(operation.Id);
        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);

        var closed = false;
        harness.ViewModel.CloseRequested += (_, _) => closed = true;

        await harness.ViewModel.SubmitChangeCommand.ExecuteAsync(null);

        Assert.Equal("Изменение не отправлено из-за конфликта.", harness.ViewModel.ErrorMessage);
        Assert.True(harness.ViewModel.ShowConflict);
        Assert.False(closed);
        Assert.Empty(harness.Outbox.Deleted);
    }

    [Fact]
    public async Task SubmitChangeAsync_ResolverThrows_ShowsErrorWithoutCrashing()
    {
        var harness = new Harness();
        var operation = ConflictOperation(CreateRequest(), "booking.add.overlap");
        harness.Outbox.Operations.Add(operation);
        harness.Resolver.Throw = new InvalidOperationException("storage down");

        await harness.ViewModel.InitializeAsync(operation.Id);
        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);

        await harness.ViewModel.SubmitChangeCommand.ExecuteAsync(null);

        Assert.Equal("Изменение не отправлено из-за конфликта.", harness.ViewModel.ErrorMessage);
        Assert.True(harness.ViewModel.ShowConflict);
    }

    [Fact]
    public async Task KeepServerAsync_Create_DeletesOperationAndCloses()
    {
        var harness = new Harness(online: false);
        var operation = ConflictOperation(CreateRequest(), "booking.add.overlap");
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        var closed = false;
        harness.ViewModel.CloseRequested += (_, _) => closed = true;

        await harness.ViewModel.KeepServerCommand.ExecuteAsync(null);

        Assert.Equal([operation.Id], harness.Outbox.Deleted);
        Assert.True(closed);
        Assert.Equal("Конфликт уже решён.", harness.ViewModel.MissingText);
    }

    [Fact]
    public async Task KeepServerAsync_Reschedule_DeletesOperationAndCloses()
    {
        var harness = new Harness(online: false);
        var request = RescheduleRequest(Now.AddHours(-1));
        var conflict = new OutboxConflict(
            "booking.reschedule.overlap",
            "bookings",
            BookingId,
            Now.AddMinutes(30),
            false,
            JsonSerializer.Serialize(BookingOf(BookingStatus.Confirmed), ApiJson.Options));
        var operation = ConflictOperation(request, conflict);
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.Equal("Оставить серверное", harness.ViewModel.KeepServerText);
        Assert.True(harness.ViewModel.CanKeepServer);

        var closed = false;
        harness.ViewModel.CloseRequested += (_, _) => closed = true;

        await harness.ViewModel.KeepServerCommand.ExecuteAsync(null);

        Assert.Equal([operation.Id], harness.Outbox.Deleted);
        Assert.True(closed);
    }

    [Fact]
    public async Task KeepServerAsync_DeleteFailure_ShowsErrorAndKeepsConflict()
    {
        var harness = new Harness(online: false);
        var operation = ConflictOperation(CreateRequest(), "booking.add.overlap");
        harness.Outbox.Operations.Add(operation);
        harness.Outbox.DeleteResult = false;

        await harness.ViewModel.InitializeAsync(operation.Id);

        var closed = false;
        harness.ViewModel.CloseRequested += (_, _) => closed = true;

        await harness.ViewModel.KeepServerCommand.ExecuteAsync(null);

        Assert.Equal("Изменение не отправлено. Повторите попытку.", harness.ViewModel.ErrorMessage);
        Assert.True(harness.ViewModel.ShowConflict);
        Assert.False(closed);
    }

    [Fact]
    public async Task InitializeAsync_RescheduleOverlap_ShowsServerSnapshotFromCurrentJson()
    {
        var harness = new Harness();
        var serverStart = SlotStart.AddDays(1);
        var booking = BookingOf(BookingStatus.Confirmed, serverStart);
        var request = RescheduleRequest(Now.AddHours(-2));
        var conflict = new OutboxConflict(
            "booking.reschedule.overlap",
            "bookings",
            BookingId,
            Now.AddMinutes(30),
            false,
            JsonSerializer.Serialize(booking, ApiJson.Options));
        var operation = ConflictOperation(request, conflict);
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.IsReschedule);
        Assert.True(harness.ViewModel.HasServerSnapshot);
        Assert.False(harness.ViewModel.ShowServerUnknown);
        Assert.Equal(BookingText.Status(BookingStatus.Confirmed), harness.ViewModel.ServerStatusText);
        Assert.Equal(BarberText.Price(2400m), harness.ViewModel.ServerPriceText);
        Assert.False(string.IsNullOrWhiteSpace(harness.ViewModel.ServerMomentText));
        Assert.False(string.IsNullOrWhiteSpace(harness.ViewModel.YourMomentText));
        Assert.NotEqual(harness.ViewModel.ServerMomentText, harness.ViewModel.YourMomentText);
        Assert.False(harness.ViewModel.CanRetryMine);
        Assert.True(harness.ViewModel.CanChooseAnotherTime);

        var call = Assert.Single(harness.BookingsApi.Calls);
        Assert.Equal(BookingId, call.BookingId);
        Assert.Equal(SlotDate, call.SlotDate);
        Assert.Single(harness.ViewModel.Slots);
    }

    [Fact]
    public async Task InitializeAsync_RescheduleSlotConflictWithSnapshot_OffersAlternatives()
    {
        var harness = new Harness();
        var request = RescheduleRequest(Now.AddHours(-2));
        var conflict = new OutboxConflict(
            "booking.reschedule.slot",
            "bookings",
            BookingId,
            Now.AddMinutes(30),
            false,
            JsonSerializer.Serialize(BookingOf(BookingStatus.Confirmed), ApiJson.Options));
        var operation = ConflictOperation(request, conflict);
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.ShowConflict);
        Assert.False(harness.ViewModel.ShowTerminal);
        Assert.True(harness.ViewModel.HasServerSnapshot);
        Assert.True(harness.ViewModel.CanChooseAnotherTime);
        Assert.False(harness.ViewModel.CanSubmitChange);
        Assert.Single(harness.ViewModel.Slots);

        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);

        Assert.True(harness.ViewModel.CanSubmitChange);
    }

    [Fact]
    public async Task SubmitChangeAsync_RescheduleOverlap_UsesSnapshotVersionAndKeepsBooking()
    {
        var harness = new Harness();
        var serverVersion = Now.AddMinutes(30);
        var request = RescheduleRequest(Now.AddHours(-2));
        var conflict = new OutboxConflict(
            "booking.reschedule.overlap",
            "bookings",
            BookingId,
            serverVersion,
            false,
            JsonSerializer.Serialize(BookingOf(BookingStatus.Confirmed), ApiJson.Options));
        var operation = ConflictOperation(request, conflict);
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);
        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);

        Assert.True(harness.ViewModel.CanSubmitChange);

        var closed = false;
        harness.ViewModel.CloseRequested += (_, _) => closed = true;

        await harness.ViewModel.SubmitChangeCommand.ExecuteAsync(null);

        var call = Assert.Single(harness.Resolver.EditCalls);
        Assert.Equal(operation.Id, call.OperationId);

        var changed = ReschedulePayloadOf(call.PayloadJson);

        Assert.Equal(BookingId, changed.BookingId);
        Assert.Equal(serverVersion, changed.ExpectedUpdatedAt);
        Assert.Equal(harness.ViewModel.Slots[0].StartAt, changed.StartAt);
        Assert.Equal(SlotDate, changed.SlotDate);
        Assert.True(closed);
    }

    [Fact]
    public async Task InitializeAsync_RescheduleInPastWithoutCurrent_DoesNotFabricateSnapshot()
    {
        var harness = new Harness();
        var request = RescheduleRequest(Now.AddHours(-2));
        var conflict = new OutboxConflict(
            "booking.reschedule.startAt.inPast",
            "bookings",
            BookingId,
            null,
            false,
            null);
        var operation = ConflictOperation(request, conflict);
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.ShowConflict);
        Assert.False(harness.ViewModel.HasServerSnapshot);
        Assert.True(harness.ViewModel.ShowServerUnknown);
        Assert.Equal(string.Empty, harness.ViewModel.ServerStatusText);
        Assert.Equal(string.Empty, harness.ViewModel.ServerMomentText);
        Assert.Equal(string.Empty, harness.ViewModel.ServerPriceText);
        Assert.False(harness.ViewModel.ShowTerminal);
        Assert.False(harness.ViewModel.CanRetryMine);
        Assert.True(harness.ViewModel.CanChooseAnotherTime);
        Assert.Single(harness.BookingsApi.Calls);

        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);
        await harness.ViewModel.SubmitChangeCommand.ExecuteAsync(null);

        var call = Assert.Single(harness.Resolver.EditCalls);
        var changed = ReschedulePayloadOf(call.PayloadJson);

        Assert.Equal(Now.AddHours(-2), changed.ExpectedUpdatedAt);
        Assert.Equal(harness.ViewModel.Slots[0].StartAt, changed.StartAt);
    }

    [Fact]
    public async Task InitializeAsync_RescheduleVersionConflict_AllowsRetryMineWithSnapshot()
    {
        var harness = new Harness();
        var request = RescheduleRequest(Now.AddHours(-2));
        var conflict = new OutboxConflict(
            "booking.update.concurrencyConflict",
            "bookings",
            BookingId,
            Now.AddMinutes(30),
            false,
            JsonSerializer.Serialize(BookingOf(BookingStatus.Confirmed), ApiJson.Options));
        var operation = ConflictOperation(request, conflict);
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.CanRetryMine);

        var closed = false;
        harness.ViewModel.CloseRequested += (_, _) => closed = true;

        await harness.ViewModel.RetryMineCommand.ExecuteAsync(null);

        Assert.Equal([operation.Id], harness.Resolver.RetryCalls);
        Assert.True(closed);
        Assert.Empty(harness.Outbox.Deleted);
    }

    [Fact]
    public async Task InitializeAsync_RescheduleVersionConflictWithoutVersion_DisallowsRetryMine()
    {
        var harness = new Harness();
        var request = RescheduleRequest(Now.AddHours(-2));
        var conflict = new OutboxConflict(
            "booking.update.concurrencyConflict",
            "bookings",
            BookingId,
            null,
            false,
            null);
        var operation = ConflictOperation(request, conflict);
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.False(harness.ViewModel.HasServerSnapshot);
        Assert.True(harness.ViewModel.ShowServerUnknown);
        Assert.False(harness.ViewModel.CanRetryMine);
        Assert.True(harness.ViewModel.CanChooseAnotherTime);
        Assert.True(harness.ViewModel.CanKeepServer);
    }

    [Fact]
    public async Task InitializeAsync_RescheduleStatusCancelled_ShowsCannotRescheduleAndOnlyKeepServer()
    {
        var harness = new Harness();
        var request = RescheduleRequest(Now.AddHours(-2));
        var conflict = new OutboxConflict(
            "booking.reschedule.status",
            "bookings",
            BookingId,
            Now.AddMinutes(30),
            false,
            JsonSerializer.Serialize(BookingOf(BookingStatus.Cancelled), ApiJson.Options));
        var operation = ConflictOperation(request, conflict);
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.ShowTerminal);
        Assert.Equal("Запись больше нельзя перенести.", harness.ViewModel.TerminalText);
        Assert.False(harness.ViewModel.CanChooseAnotherTime);
        Assert.False(harness.ViewModel.CanRetryMine);
        Assert.False(harness.ViewModel.CanSubmitChange);
        Assert.True(harness.ViewModel.CanKeepServer);
        Assert.Empty(harness.BookingsApi.Calls);
        Assert.Empty(harness.ViewModel.Slots);
    }

    [Fact]
    public async Task InitializeAsync_RescheduleStatusCompleted_ShowsCannotReschedule()
    {
        var harness = new Harness();
        var request = RescheduleRequest(Now.AddHours(-2));
        var conflict = new OutboxConflict(
            "booking.reschedule.slot",
            "bookings",
            BookingId,
            Now.AddMinutes(30),
            false,
            JsonSerializer.Serialize(BookingOf(BookingStatus.Completed), ApiJson.Options));
        var operation = ConflictOperation(request, conflict);
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.ShowTerminal);
        Assert.Equal("Запись больше нельзя перенести.", harness.ViewModel.TerminalText);
        Assert.False(harness.ViewModel.CanChooseAnotherTime);
        Assert.True(harness.ViewModel.CanKeepServer);
        Assert.Empty(harness.BookingsApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_RescheduleOffline_ShowsNetworkRequiredAndKeepsSnapshot()
    {
        var harness = new Harness(online: false);
        var request = RescheduleRequest(Now.AddHours(-2));
        var conflict = new OutboxConflict(
            "booking.reschedule.overlap",
            "bookings",
            BookingId,
            Now.AddMinutes(30),
            false,
            JsonSerializer.Serialize(BookingOf(BookingStatus.Confirmed), ApiJson.Options));
        var operation = ConflictOperation(request, conflict);
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.ShowNetworkRequired);
        Assert.False(harness.ViewModel.CanChooseAnotherTime);
        Assert.False(harness.ViewModel.CanSubmitChange);
        Assert.True(harness.ViewModel.HasServerSnapshot);
        Assert.Empty(harness.BookingsApi.Calls);
        Assert.Empty(harness.ViewModel.Slots);
        Assert.Empty(harness.Outbox.Deleted);
    }

    [Fact]
    public async Task InitializeAsync_RescheduleSlotsStatusError_ShowsTerminal()
    {
        var harness = new Harness();
        var request = RescheduleRequest(Now.AddHours(-2));
        var conflict = new OutboxConflict(
            "booking.reschedule.overlap",
            "bookings",
            BookingId,
            Now.AddMinutes(30),
            false,
            JsonSerializer.Serialize(BookingOf(BookingStatus.Confirmed), ApiJson.Options));
        var operation = ConflictOperation(request, conflict);
        harness.Outbox.Operations.Add(operation);
        harness.BookingsApi.SlotsError = new BarberSearchApiException(
            HttpStatusCode.Conflict,
            "Conflict.",
            [ApiErrorCodes.Booking.RescheduleStatus],
            new Dictionary<string, string[]>());

        await harness.ViewModel.InitializeAsync(operation.Id);

        Assert.True(harness.ViewModel.ShowTerminal);
        Assert.Equal("Запись больше нельзя перенести.", harness.ViewModel.TerminalText);
        Assert.False(harness.ViewModel.CanChooseAnotherTime);
        Assert.True(harness.ViewModel.CanKeepServer);
        Assert.Empty(harness.ViewModel.Slots);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_OperationResolvedElsewhere_ShowsResolvedState()
    {
        var harness = new Harness(online: false);
        var operation = ConflictOperation(CreateRequest(), "booking.add.overlap");
        harness.Outbox.Operations.Add(operation);

        await harness.ViewModel.InitializeAsync(operation.Id);
        Assert.True(harness.ViewModel.ShowConflict);

        var other = OperationWithStatus(
            CreateRequest(),
            OutboxOperationStatus.Conflict);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Conflict, other));

        Assert.True(harness.ViewModel.ShowConflict);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(
                OutboxChangeKind.Retrying,
                operation with { Status = OutboxOperationStatus.Pending, Conflict = null }));

        Assert.True(harness.ViewModel.ShowMissing);
        Assert.Equal("Конфликт уже решён.", harness.ViewModel.MissingText);
    }

    private static OutboxEnqueueRequest CreateRequest(
        decimal? expectedPrice = 2400m,
        string? barberName = "Тимур",
        string? serviceName = "Стрижка",
        string? salonName = "Салон")
    {
        var request = OutboxOperations.CreateBooking(
            BarberId,
            ServiceId,
            HairServiceId,
            SalonId,
            SlotDate,
            SlotStart,
            null,
            expectedPrice,
            barberName,
            serviceName,
            salonName,
            "UTC");

        return request with { IdempotencyKey = "key-create" };
    }

    private static OutboxEnqueueRequest RescheduleRequest(DateTimeOffset? expectedVersion) =>
        OutboxOperations.RescheduleBooking(BookingId, SlotDate, SlotStart, expectedVersion)
            with { IdempotencyKey = "key-resched" };

    private static OutboxOperation ConflictOperation(
        OutboxEnqueueRequest request,
        string code)
    {
        var payload = CreatePayloadOf(request);
        var conflict = new OutboxConflict(code, "bookings", payload.RequestId, null, false, null);

        return ConflictOperation(request, conflict);
    }

    private static OutboxOperation ConflictOperation(
        OutboxEnqueueRequest request,
        OutboxConflict conflict) =>
        new(
            Guid.CreateVersion7(),
            OwnerId,
            request.Kind,
            request.EntityKey,
            request.PayloadJson,
            request.IdempotencyKey ?? "key-1",
            OutboxOperationStatus.Conflict,
            1,
            Now,
            Now,
            null,
            409,
            conflict.Code,
            [conflict.Code],
            conflict);

    private static OutboxOperation OperationWithStatus(
        OutboxEnqueueRequest request,
        OutboxOperationStatus status) =>
        new(
            Guid.CreateVersion7(),
            OwnerId,
            request.Kind,
            request.EntityKey,
            request.PayloadJson,
            request.IdempotencyKey ?? "key-1",
            status,
            0,
            Now,
            Now,
            null,
            null,
            null,
            []);

    private static CreateBookingPayload CreatePayloadOf(OutboxEnqueueRequest request) =>
        JsonSerializer.Deserialize<CreateBookingPayload>(request.PayloadJson, ApiJson.Options)
        ?? throw new InvalidOperationException("Payload не разобран.");

    private static CreateBookingPayload CreatePayloadOf(string payloadJson) =>
        JsonSerializer.Deserialize<CreateBookingPayload>(payloadJson, ApiJson.Options)
        ?? throw new InvalidOperationException("Payload не разобран.");

    private static RescheduleBookingPayload ReschedulePayloadOf(string payloadJson) =>
        JsonSerializer.Deserialize<RescheduleBookingPayload>(payloadJson, ApiJson.Options)
        ?? throw new InvalidOperationException("Payload не разобран.");

    private static BarberProfileResponse CreateProfile(
        decimal price,
        bool includeService = true,
        bool isActive = true)
    {
        BarberProfileServiceResponse[] services;

        if (includeService)
        {
            services =
            [
                new BarberProfileServiceResponse(
                    ServiceId,
                    HairServiceId,
                    "Стрижка",
                    ServiceCategory.Haircut,
                    60,
                    price,
                    60,
                    isActive,
                    Guid.NewGuid(),
                    "Стрижка"),
            ];
        }
        else
        {
            services = [];
        }

        var salons = new[]
        {
            new BarberProfileSalonResponse(
                Guid.NewGuid(),
                SalonId,
                "Салон",
                "Адрес",
                "Город",
                "Россия",
                "UTC",
                PlaceKind.Salon,
                true,
                []),
        };

        return new BarberProfileResponse(
            BarberId,
            OwnerId,
            null,
            "Тимур Мастеров",
            Grade.MiddleBarber,
            null,
            0,
            [],
            [],
            null,
            0,
            [],
            [],
            [],
            [],
            "Без опозданий",
            true,
            true,
            services,
            salons,
            [],
            [],
            [],
            0,
            null,
            TelegramUsername: null,
            IsTelegramUsernameVerified: false,
            MaxUsername: null);
    }

    private static BookingResponse BookingOf(BookingStatus status, DateTimeOffset? startAt = null)
    {
        var start = startAt ?? SlotStart;

        return new BookingResponse(
            BookingId,
            OwnerId,
            BarberId,
            ServiceId,
            SalonId,
            start,
            start.AddMinutes(60),
            2400m,
            status,
            "booking-key",
            null,
            null,
            null,
            Now.AddDays(-2),
            false,
            null,
            Now.AddMinutes(30));
    }

    private static BarberSlotsResponse SlotsOf(DateOnly date, IReadOnlyList<DateTimeOffset> starts)
    {
        var slots = starts
            .Select(start => new BarberSlotResponse(start, start.AddMinutes(60)))
            .ToList();

        return new BarberSlotsResponse(
            BarberId,
            SalonId,
            ServiceId,
            HairServiceId,
            date,
            "UTC",
            new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
            new DateTimeOffset(date.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
            60,
            true,
            slots);
    }

    private sealed class Harness
    {
        public Harness(bool online = true)
        {
            Connectivity = new FakeConnectivity(online);
            ViewModel = new BookingConflictViewModel(
                Outbox,
                Resolver,
                SearchApi,
                BookingsApi,
                Clock,
                Connectivity);
        }

        public FakeOutbox Outbox { get; } = new();

        public FakeResolver Resolver { get; } = new();

        public FakeSearchApi SearchApi { get; } = new();

        public FakeBookingsApi BookingsApi { get; } = new();

        public FakeConnectivity Connectivity { get; }

        public FixedTimeProvider Clock { get; } = new(Now);

        public BookingConflictViewModel ViewModel { get; }
    }

    private sealed class RealHarness
    {
        public RealHarness()
        {
            Outbox = new OutboxService(Store, Owner, Events, Sync, Clock);
            Resolver = new OutboxConflictResolver(Store, Owner, Events, Sync, Clock);
            ViewModel = new BookingConflictViewModel(
                Outbox,
                Resolver,
                SearchApi,
                BookingsApi,
                Clock,
                Connectivity);
        }

        public InMemoryOutboxStore Store { get; } = new();

        public OutboxEvents Events { get; } = new();

        public FixedOwnerProvider Owner { get; } = new(OwnerId);

        public RecordingSync Sync { get; } = new();

        public FixedTimeProvider Clock { get; } = new(Now);

        public IOutbox Outbox { get; }

        public IOutboxConflictResolver Resolver { get; }

        public FakeSearchApi SearchApi { get; } = new();

        public FakeBookingsApi BookingsApi { get; } = new();

        public FakeConnectivity Connectivity { get; } = new(online: true);

        public BookingConflictViewModel ViewModel { get; }

        public async Task<OutboxOperation> ConflictAsync(
            OutboxEnqueueRequest request,
            OutboxConflict conflict)
        {
            var keyed = request with
            {
                IdempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
                    ? "key-1"
                    : request.IdempotencyKey,
            };

            var operation = await Store.EnqueueAsync(OwnerId, keyed, Now);
            await Store.ClaimAsync(OwnerId, operation.Id, Now);
            await Store.MarkConflictAsync(
                OwnerId,
                operation.Id,
                conflict,
                409,
                conflict.Code,
                [conflict.Code],
                Now);

            return operation;
        }
    }

    private sealed class FakeOutbox : IOutbox
    {
        public List<OutboxOperation> Operations { get; } = [];

        public List<Guid> Deleted { get; } = [];

        public bool DeleteResult { get; set; } = true;

        public bool ThrowOnRead { get; set; }

        public Task<OutboxEnqueueResult> EnqueueAsync(
            OutboxEnqueueRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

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

        public Task<bool> DeleteAsync(Guid operationId, CancellationToken cancellationToken = default)
        {
            Deleted.Add(operationId);

            if (!DeleteResult)
            {
                return Task.FromResult(false);
            }

            Operations.RemoveAll(operation => operation.Id == operationId);

            return Task.FromResult(true);
        }

        public Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<int> CountUnsentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Operations.Count);
    }

    private sealed class FakeResolver : IOutboxConflictResolver
    {
        public List<EditCall> EditCalls { get; } = [];

        public List<Guid> RetryCalls { get; } = [];

        public bool Result { get; set; } = true;

        public Exception? Throw { get; set; }

        public Task<bool> RetryMineAsync(
            Guid operationId,
            CancellationToken cancellationToken = default)
        {
            RetryCalls.Add(operationId);

            if (Throw is not null)
            {
                throw Throw;
            }

            return Task.FromResult(Result);
        }

        public Task<bool> EditAndRetryAsync(
            Guid operationId,
            string payloadJson,
            CancellationToken cancellationToken = default)
        {
            EditCalls.Add(new EditCall(operationId, payloadJson));

            if (Throw is not null)
            {
                throw Throw;
            }

            return Task.FromResult(Result);
        }
    }

    private sealed class FakeSearchApi : IBarberSearchApi
    {
        public FakeSearchApi()
        {
            ProfileResponse = CreateProfile(2400m);
        }

        public BarberProfileResponse ProfileResponse { get; set; }

        public Exception? ProfileError { get; set; }

        public IReadOnlyList<DateTimeOffset> SlotStarts { get; set; } = [SlotStart.AddHours(1)];

        public Exception? SlotsError { get; set; }

        public List<Guid> ProfileCalls { get; } = [];

        public List<SlotCall> SlotCalls { get; } = [];

        public Task<PagedResponse<BarberSearchItemResponse>> SearchBarbersAsync(
            BarberSearchFilters filters,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SpecializationResponse>> GetSpecializationsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<HairServiceResponse>> GetHairServicesAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CitySuggestionResponse>> GetCitySuggestionsAsync(
            string query,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BarberProfileResponse> GetBarberProfileAsync(
            Guid id,
            CancellationToken cancellationToken = default)
        {
            ProfileCalls.Add(id);

            return ProfileError is not null
                ? Task.FromException<BarberProfileResponse>(ProfileError)
                : Task.FromResult(ProfileResponse);
        }

        public Task<BarberSlotsResponse> GetSlotsAsync(
            Guid barberProfileId,
            DateOnly slotDate,
            Guid? hairServiceId,
            Guid? salonId,
            CancellationToken cancellationToken = default)
        {
            SlotCalls.Add(new SlotCall(barberProfileId, slotDate, hairServiceId, salonId));

            return SlotsError is not null
                ? Task.FromException<BarberSlotsResponse>(SlotsError)
                : Task.FromResult(SlotsOf(slotDate, SlotStarts));
        }

        public Task<PagedResponse<ReviewResponse>> GetReviewsAsync(
            Guid barberProfileId,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SalonDirectoryItemResponse>> SearchSalonsAsync(
            string? city,
            string? search,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeBookingsApi : IBookingsApi
    {
        public IReadOnlyList<DateTimeOffset> SlotStarts { get; set; } = [SlotStart.AddHours(1)];

        public Exception? SlotsError { get; set; }

        public List<SlotCall> Calls { get; } = [];

        public Task<Guid> CreateBookingAsync(
            CreateBookingRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PagedResponse<BookingResponse>> GetBookingsAsync(
            BookingScope scope,
            Guid userId,
            string? cursor = null,
            int pageSize = 20,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task CancelBookingAsync(
            Guid bookingId,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null) =>
            throw new NotSupportedException();

        public Task<BarberSlotsResponse> GetRescheduleSlotsAsync(
            Guid bookingId,
            DateOnly slotDate,
            CancellationToken cancellationToken = default)
        {
            Calls.Add(new SlotCall(bookingId, slotDate, null, null));

            return SlotsError is not null
                ? Task.FromException<BarberSlotsResponse>(SlotsError)
                : Task.FromResult(SlotsOf(slotDate, SlotStarts));
        }

        public Task RescheduleBookingAsync(
            Guid bookingId,
            DateTimeOffset startAt,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null,
            DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException();
    }

    private sealed class FakeConnectivity(bool online) : IConnectivity
    {
        public bool IsOnline { get; } = online;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FixedOwnerProvider(Guid owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<Guid?>(owner);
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

    private sealed record EditCall(Guid OperationId, string PayloadJson);

    private sealed record SlotCall(
        Guid EntityId,
        DateOnly SlotDate,
        Guid? HairServiceId,
        Guid? SalonId)
    {
        public Guid BarberProfileId => EntityId;

        public Guid BookingId => EntityId;
    }
}
