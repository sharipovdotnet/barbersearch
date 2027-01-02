using BarberSearch.Application.Abstractions;
using BarberSearch.Application.BarberProfiles;
using BarberSearch.Application.Bookings.BookingChangeEmail;
using BarberSearch.Application.Common;
using BarberSearch.Application.Push.BarberBooking;
using BarberSearch.Application.Push.BookingStatus;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.Bookings.CancelBooking;

/// <summary>
/// Обработчик команды <see cref="CancelBookingCommand"/>.
/// </summary>
/// <remarks>
/// <para>
/// Уведомление выбирается по <b>поверхности</b>, а не по автору. Отмена клиентом в мобильном
/// приложении push не создаёт — экран уже подтвердил действие, — но ставит письмо на
/// подтверждённый адрес. Отмена клиентом с веба и отмена барбером или администратором
/// создают push всегда; молчание здесь означало бы, что клиент не узнает об отмене
/// (AGENT.md §20.11).
/// </para>
/// <para>
/// Вид уведомления выбирается по <c>isClientOwner</c>: хендлер вызывает уведомитель всегда,
/// а гейт поверхности живёт в нём. Сбой постановки в очередь или письма логируется
/// предупреждением и не меняет результат команды.
/// </para>
/// </remarks>
public class CancelBookingHandler : ICommandHandler<CancelBookingCommand>
{
    private readonly IBookingRepository _repository;
    private readonly IBarberProfileRepository _barberProfiles;
    private readonly ICurrentUser _currentUser;
    private readonly IBookingStatusPushNotifier _pushNotifier;
    private readonly IBarberBookingPushNotifier _barberPushNotifier;
    private readonly IBookingChangeEmailNotifier _emailNotifier;
    private readonly IBookingTelegramNotifier _telegramNotifier;
    private readonly ILogger<CancelBookingHandler> _logger;

    public CancelBookingHandler(
        IBookingRepository repository,
        IBarberProfileRepository barberProfiles,
        ICurrentUser currentUser,
        IBookingStatusPushNotifier pushNotifier,
        IBarberBookingPushNotifier barberPushNotifier,
        IBookingChangeEmailNotifier emailNotifier,
        IBookingTelegramNotifier telegramNotifier,
        ILogger<CancelBookingHandler> logger)
    {
        _repository = repository;
        _barberProfiles = barberProfiles;
        _currentUser = currentUser;
        _pushNotifier = pushNotifier;
        _barberPushNotifier = barberPushNotifier;
        _emailNotifier = emailNotifier;
        _telegramNotifier = telegramNotifier;
        _logger = logger;
    }

    /// <summary>
    /// Загружает бронь, отменяет её и сохраняет агрегат.
    /// </summary>
    public async Task<UnitResult<Failure>> Handle(
        CancelBookingCommand command,
        CancellationToken cancellationToken)
    {
        var userIdResult = _currentUser.RequireUserId();
        if (userIdResult.IsFailure)
        {
            return userIdResult.Error;
        }

        var currentUserId = userIdResult.Value;

        var bookingResult = await _repository.GetByIdAsync(command.BookingId, cancellationToken);
        if (bookingResult.IsFailure)
        {
            return bookingResult.Error;
        }

        var booking = bookingResult.Value;

        // У гостевой брони (walk-in) клиента-владельца нет: UserId = null, поэтому отменить
        // её может только барбер профиля или администратор — как и раньше.
        var isClientOwner = booking.UserId is { } ownerUserId && ownerUserId == currentUserId;
        var isBarberCancellation = false;

        if (!isClientOwner)
        {
            var allowed = await _currentUser.EnsureIsBarberOfAsync(
                _barberProfiles,
                booking.BarberProfileId,
                cancellationToken);
            if (allowed.IsFailure)
            {
                return allowed.Error;
            }

            // Администратор отменяет со своего стола поддержки и причину не пишет:
            // обязательность относится именно к барберу, который отменяет свою запись.
            isBarberCancellation = !_currentUser.IsAdmin;
        }

        // Повтор отмены с тем же ключом — успех без сохранения и без уведомлений: сама
        // отмена уже выполнена победителем. Проверка стоит до требования причины: повтор
        // не является новой отменой.
        var normalizedKey = Booking.NormalizeCancellationIdempotencyKey(command.IdempotencyKey);
        if (booking.Status == BookingStatus.Cancelled
            && normalizedKey is not null
            && string.Equals(
                booking.CancellationIdempotencyKey,
                normalizedKey,
                StringComparison.Ordinal))
        {
            _logger.LogInformation(
                "Booking {BookingId} has been returned by cancellation idempotency key.",
                booking.Id);

            return UnitResult.Success<Failure>();
        }

        if (isBarberCancellation && string.IsNullOrWhiteSpace(command.CancellationReason))
        {
            return new Failure(Error.Validation(
                ApiErrorCodes.Booking.CancelReasonRequired,
                "A barber must provide a cancellation reason.",
                nameof(command.CancellationReason)));
        }

        var cancelled = booking.Cancel(command.CancellationReason, normalizedKey);
        if (cancelled.IsFailure)
        {
            return cancelled.Error;
        }

        var saved = await _repository.UpdateAsync(booking, cancellationToken);
        if (saved.IsFailure)
        {
            // Гонка: пока мы отменяли, тот же запрос с тем же ключом уже сохранил отмену.
            // Перечитываем бронь и, если повтор с тем же ключом уже применён, отвечаем
            // успехом без повторных уведомлений.
            if (normalizedKey is not null)
            {
                var reloaded = await _repository.GetByIdAsync(command.BookingId, cancellationToken);
                if (reloaded.IsSuccess
                    && reloaded.Value.Status == BookingStatus.Cancelled
                    && string.Equals(
                        reloaded.Value.CancellationIdempotencyKey,
                        normalizedKey,
                        StringComparison.Ordinal))
                {
                    _logger.LogInformation(
                        "Booking {BookingId} has been returned by cancellation idempotency key after a conflicting save.",
                        reloaded.Value.Id);

                    return UnitResult.Success<Failure>();
                }
            }

            return saved.Error;
        }

        _logger.LogInformation(
            "Booking {BookingId} has been cancelled by barber: {IsBarberCancellation}.",
            booking.Id,
            isBarberCancellation);

        // Уведомитель вызывается всегда: молчание — свойство поверхности, а не автора.
        // Клиентская отмена из приложения гаснет в уведомителе, а с веба — уходит push'ем.
        // Гостевой брони и адресата может не быть: оба уведомителя вернут успешный no-op.
        var change = isClientOwner
            ? BookingStatusChange.CancelledByCustomer
            : BookingStatusChange.CancelledByBarber;

        await BookingStatusPush.NotifyAsync(
            _pushNotifier,
            _logger,
            booking,
            change,
            cancellationToken);

        // Мастеру — отдельное событие: клиент отменил запись или её снял администратор.
        // Собственную отмену мастер не получает: он и есть автор действия. Гостевая бронь
        // клиента-пользователя не имеет, но получатель здесь — владелец профиля.
        await BarberBookingPush.NotifyCancelledAsync(
            _barberPushNotifier,
            _logger,
            booking,
            cancelledByBarber: isBarberCancellation,
            cancellationToken);

        // Telegram-события: клиенту — по поверхности, мастеру — если отменил не он сам.
        // Гейты поверхности и автора живут в уведомителе, здесь передаются оба признака.
        await BookingTelegramNotify.NotifyStatusAsync(
            _telegramNotifier,
            _logger,
            booking,
            change,
            isBarberCancellation,
            cancellationToken);

        // Письмо заменяет push тогда и только тогда, когда клиент отменил запись в том же
        // приложении; решение целиком живёт в уведомителе (isClientOwner + IsMobileApp).
        await _emailNotifier.NotifyCancelledAsync(booking, isClientOwner, cancellationToken);

        return UnitResult.Success<Failure>();
    }
}
