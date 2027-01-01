using BarberSearch.Application.Push.BookingStatus;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Domain.Bookings;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.UnitTests.Fakes;

/// <summary>
/// In-memory <see cref="IBookingTelegramNotifier"/> для тестов обработчиков брони.
/// </summary>
/// <remarks>
/// Запоминает вызовы создания и смены статуса: тесты обработчиков проверяют, что
/// уведомитель вызывается с правильными признаками, а сбой/исключение не откатывает бронь.
/// </remarks>
public sealed class FakeBookingTelegramNotifier : IBookingTelegramNotifier
{
    public int Calls { get; private set; }

    public int CreatedCalls { get; private set; }

    public int StatusCalls { get; private set; }

    public Booking? LastBooking { get; private set; }

    public bool? LastCreatedByBarber { get; private set; }

    public BookingStatusChange? LastChange { get; private set; }

    public bool? LastCancelledByBarber { get; private set; }

    /// <summary>Результат, который вернёт уведомитель; по умолчанию успех.</summary>
    public Failure? Failure { get; set; }

    /// <summary>Исключение, которое уведомитель бросит вместо возврата результата.</summary>
    public Exception? Exception { get; set; }

    public Task<UnitResult<Failure>> NotifyCreatedAsync(
        Booking booking,
        bool createdByBarber,
        CancellationToken cancellationToken = default)
    {
        Calls++;
        CreatedCalls++;
        LastBooking = booking;
        LastCreatedByBarber = createdByBarber;

        return Respond();
    }

    public Task<UnitResult<Failure>> NotifyStatusAsync(
        Booking booking,
        BookingStatusChange change,
        bool cancelledByBarber,
        CancellationToken cancellationToken = default)
    {
        Calls++;
        StatusCalls++;
        LastBooking = booking;
        LastChange = change;
        LastCancelledByBarber = cancelledByBarber;

        return Respond();
    }

    private Task<UnitResult<Failure>> Respond()
    {
        if (Exception is not null)
        {
            throw Exception;
        }

        return Task.FromResult(Failure is null
            ? UnitResult.Success<Failure>()
            : UnitResult.Failure(Failure));
    }
}
