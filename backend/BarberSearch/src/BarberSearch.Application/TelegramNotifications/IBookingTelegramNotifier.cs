using BarberSearch.Application.Push.BookingStatus;
using BarberSearch.Domain.Bookings;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.TelegramNotifications;

/// <summary>
/// Постановка в очередь Telegram-событий о брони для клиента и мастера.
/// </summary>
/// <remarks>
/// Один порт на все точки вызова обработчиков брони: создание, подтверждение, отмена и
/// перенос. Гейты канала, чата, поверхности и автора живут в реализации; обработчики лишь
/// вызывают порт в толерантной обёртке <see cref="BookingTelegramNotify"/>.
/// </remarks>
public interface IBookingTelegramNotifier
{
    /// <summary>
    /// Ставит события создания брони: клиенту (если запись сделана не в приложении или
    /// её внёс мастер) и мастеру (если клиент записался сам).
    /// </summary>
    /// <param name="booking">Сохранённая бронь.</param>
    /// <param name="createdByBarber">Бронь внёс мастер или администратор.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<UnitResult<Failure>> NotifyCreatedAsync(
        Booking booking,
        bool createdByBarber,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Ставит события смены статуса брони: клиенту и (для отмены клиентом или
    /// администратором) мастеру.
    /// </summary>
    /// <param name="booking">Сохранённая бронь.</param>
    /// <param name="change">Смена статуса или времени.</param>
    /// <param name="cancelledByBarber">
    /// Отмену сделал сам мастер профиля (а не клиент и не администратор). Собственную отмену
    /// мастер не получает.
    /// </param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<UnitResult<Failure>> NotifyStatusAsync(
        Booking booking,
        BookingStatusChange change,
        bool cancelledByBarber,
        CancellationToken cancellationToken = default);
}
