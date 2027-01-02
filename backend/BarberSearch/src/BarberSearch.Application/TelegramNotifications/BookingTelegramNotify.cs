using BarberSearch.Application.Push.BookingStatus;
using BarberSearch.Domain.Bookings;
using Microsoft.Extensions.Logging;

namespace BarberSearch.Application.TelegramNotifications;

/// <summary>
/// Толерантный вызов <see cref="IBookingTelegramNotifier"/> из обработчиков брони.
/// </summary>
/// <remarks>
/// <para>
/// Один контракт у создания, подтверждения, отмены и переноса: уведомление ставится после
/// успешного сохранения, а его сбой не меняет результат команды. Дублировать обработку
/// ошибок четырежды значило бы дать путям разойтись в том, что попадает в журнал.
/// </para>
/// <para>
/// В журнал попадают только идентификатор брони, смена статуса и коды ошибок (или тип
/// исключения): ни имени, ни телефона, ни заметки клиента, ни текста сообщения (152-ФЗ).
/// Отмена запроса пробрасывается — отменённый запрос не должен выглядеть успешным, — а
/// исключение транспорта/базы не выходит наружу: бронь к этому моменту уже сохранена.
/// </para>
/// </remarks>
internal static class BookingTelegramNotify
{
    /// <summary>
    /// Ставит Telegram-событие о создании брони, не роняя саму команду.
    /// </summary>
    internal static async Task NotifyCreatedAsync(
        IBookingTelegramNotifier notifier,
        ILogger logger,
        Booking booking,
        bool createdByBarber,
        CancellationToken cancellationToken)
    {
        try
        {
            var notified = await notifier.NotifyCreatedAsync(
                booking,
                createdByBarber,
                cancellationToken);
            if (notified.IsFailure)
            {
                logger.LogWarning(
                    "Booking {BookingId} was created, but its Telegram notifications were not enqueued: {Codes}.",
                    booking.Id,
                    Codes(notified));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Сбой Telegram не должен откатывать уже сохранённую бронь.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            // Тип, а не текст исключения: сообщение может содержать параметры SQL-запроса.
            logger.LogWarning(
                "Booking {BookingId} was created, but its Telegram notifications failed: {ErrorType}.",
                booking.Id,
                exception.GetType().Name);
        }
    }

    /// <summary>
    /// Ставит Telegram-событие о смене статуса брони, не роняя саму команду.
    /// </summary>
    internal static async Task NotifyStatusAsync(
        IBookingTelegramNotifier notifier,
        ILogger logger,
        Booking booking,
        BookingStatusChange change,
        bool cancelledByBarber,
        CancellationToken cancellationToken)
    {
        try
        {
            var notified = await notifier.NotifyStatusAsync(
                booking,
                change,
                cancelledByBarber,
                cancellationToken);
            if (notified.IsFailure)
            {
                logger.LogWarning(
                    "Booking {BookingId} changed to {Change}, but its Telegram notifications were not enqueued: {Codes}.",
                    booking.Id,
                    change,
                    Codes(notified));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Сбой Telegram не должен откатывать уже сохранённую бронь.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            logger.LogWarning(
                "Booking {BookingId} changed to {Change}, but its Telegram notifications failed: {ErrorType}.",
                booking.Id,
                change,
                exception.GetType().Name);
        }
    }

    private static string Codes(CSharpFunctionalExtensions.UnitResult<Shared.Failure> result)
        => string.Join(", ", result.Error.Errors.Select(error => error.Code));
}
