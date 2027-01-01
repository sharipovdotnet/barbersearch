using BarberSearch.Application.Bookings.CancelBooking;
using BarberSearch.Application.Push.BookingStatus;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging.Abstractions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Идемпотентная отмена брони по необязательному ключу: повтор с тем же ключом — успех без
/// сохранения и уведомлений, другой или пустой ключ у отменённой брони — прежний 409.
/// </summary>
public class CancelBookingIdempotencyTests
{
    [Fact]
    public async Task Cancel_WithKey_SucceedsAndNotifiesOnce()
    {
        var clientId = Guid.CreateVersion7();
        var booking = CreateBooking(clientId);
        var (handler, bookings, push, barberPush, email) = CreateHandler(booking, clientId);

        var result = await handler.Handle(
            new CancelBookingCommand(booking.Id, null, "cancel-key"),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(BookingStatus.Cancelled, booking.Status);
        Assert.Equal("cancel-key", booking.CancellationIdempotencyKey);
        Assert.Equal(1, bookings.UpdateCalls);
        Assert.Equal(1, push.Calls);
        Assert.Equal(1, barberPush.Calls);
        Assert.Equal(1, email.CancelledCalls);
    }

    [Fact]
    public async Task Cancel_ReplayWithSameKey_DoesNotSaveOrNotifyAgain()
    {
        var clientId = Guid.CreateVersion7();
        var booking = CreateBooking(clientId);
        var (handler, bookings, push, barberPush, email) = CreateHandler(booking, clientId);

        var first = await handler.Handle(
            new CancelBookingCommand(booking.Id, null, "cancel-key"),
            CancellationToken.None);
        var second = await handler.Handle(
            new CancelBookingCommand(booking.Id, null, " cancel-key "),
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(BookingStatus.Cancelled, booking.Status);
        Assert.Equal(1, bookings.UpdateCalls);
        Assert.Equal(1, push.Calls);
        Assert.Equal(1, barberPush.Calls);
        Assert.Equal(1, email.CancelledCalls);
    }

    [Fact]
    public async Task Cancel_WithOtherKeyOnCancelled_ReturnsInvalidStatus()
    {
        var clientId = Guid.CreateVersion7();
        var booking = CreateBooking(clientId);
        var (handler, bookings, push, barberPush, email) = CreateHandler(booking, clientId);
        Assert.True((await handler.Handle(
            new CancelBookingCommand(booking.Id, null, "cancel-key"),
            CancellationToken.None)).IsSuccess);

        var result = await handler.Handle(
            new CancelBookingCommand(booking.Id, null, "other-key"),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.CONFLICT, result.Error.Errors[0].Type);
        Assert.Equal("booking.cancel.invalidStatus", result.Error.Errors[0].Code);
        Assert.Equal(1, bookings.UpdateCalls);
        Assert.Equal(1, push.Calls);
        Assert.Equal(1, barberPush.Calls);
        Assert.Equal(1, email.CancelledCalls);
    }

    [Fact]
    public async Task Cancel_WithoutKeyOnCancelled_ReturnsInvalidStatus()
    {
        var clientId = Guid.CreateVersion7();
        var booking = CreateBooking(clientId);
        var (handler, _, _, _, _) = CreateHandler(booking, clientId);
        Assert.True((await handler.Handle(
            new CancelBookingCommand(booking.Id, null, "cancel-key"),
            CancellationToken.None)).IsSuccess);

        var result = await handler.Handle(
            new CancelBookingCommand(booking.Id),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("booking.cancel.invalidStatus", result.Error.Errors[0].Code);
    }

    [Fact]
    public async Task Cancel_WhenSaveLosesRace_RereadsSameKeyAndReturnsSuccessWithoutNotifications()
    {
        var clientId = Guid.CreateVersion7();
        var booking = CreateBooking(clientId);
        var (handler, bookings, push, barberPush, email) = CreateHandler(booking, clientId);
        bookings.OnUpdate = current =>
        {
            current.Cancel(null, "race-key");

            return UnitResult.Failure<Failure>(new Failure(Error.Conflict(
                ApiErrorCodes.Booking.UpdateConcurrencyConflict,
                "race")));
        };

        var result = await handler.Handle(
            new CancelBookingCommand(booking.Id, null, "race-key"),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(BookingStatus.Cancelled, booking.Status);
        Assert.Equal(1, bookings.UpdateCalls);
        Assert.Equal(0, push.Calls);
        Assert.Equal(0, barberPush.Calls);
        Assert.Equal(0, email.CancelledCalls);
    }

    private static (
        CancelBookingHandler Handler,
        FakeBookingRepository Bookings,
        FakeBookingStatusPushNotifier Push,
        FakeBarberBookingPushNotifier BarberPush,
        FakeBookingChangeEmailNotifier Email) CreateHandler(
        Booking booking,
        Guid clientId)
    {
        var bookings = new FakeBookingRepository();
        bookings.Add(booking);
        var push = new FakeBookingStatusPushNotifier();
        var barberPush = new FakeBarberBookingPushNotifier();
        var email = new FakeBookingChangeEmailNotifier();
        var handler = new CancelBookingHandler(
            bookings,
            new FakeBarberProfileRepository(),
            new FakeCurrentUser(clientId),
            push,
            barberPush,
            email,
            new FakeBookingTelegramNotifier(),
            NullLogger<CancelBookingHandler>.Instance);

        return (handler, bookings, push, barberPush, email);
    }

    private static Booking CreateBooking(Guid clientId)
    {
        var startAt = DateTimeOffset.UtcNow.AddHours(2);

        return Booking.Create(
            clientId,
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            startAt,
            startAt.AddMinutes(45),
            1500m,
            $"key-{Guid.NewGuid()}").Value;
    }
}
