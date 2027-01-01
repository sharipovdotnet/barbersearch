using BarberSearch.Application.Abstractions;
using BarberSearch.Application.BarberProfiles;
using BarberSearch.Application.Notifications;
using BarberSearch.Application.Push.BookingStatus;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.TelegramNotifications;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.TelegramNotifications;

/// <summary>
/// Реализация <see cref="IBookingTelegramNotifier"/>: гейты канала, поверхности и автора,
/// выбор вида и получателя для клиентских и мастерских событий.
/// </summary>
/// <remarks>
/// <para>
/// Молчание — свойство поверхности, а не автора: клиентские создание, отмена и перенос в
/// приложении Telegram не создают (экран уже подтвердил результат), а с веба и других
/// поверхностей создают. События сотрудника уходят всегда, даже с заголовком <c>app</c>:
/// иначе отмена администратором молча исчезла бы. Для создания событие мастеру создаётся
/// только при самозаписи клиента; ручную запись мастер внёс сам (как и в push).
/// </para>
/// <para>
/// Получатель клиентских видов — <c>booking.UserId</c>, мастерских — владелец профиля
/// <c>barber_profiles.user_id</c>. Если владелец профиля и клиент — один и тот же человек,
/// мастерское событие не создаётся (как в push). Мастер отменяет запись сам — событие 10
/// ему не нужно.
/// </para>
/// </remarks>
public sealed class BookingTelegramNotifier : IBookingTelegramNotifier
{
    private readonly TelegramNotificationEnqueuer _queue;
    private readonly TelegramNotificationsOptions _options;
    private readonly ITelegramBot _telegramBot;
    private readonly IBarberProfileRepository _profiles;
    private readonly IClientSurface _clientSurface;

    public BookingTelegramNotifier(
        TelegramNotificationEnqueuer queue,
        TelegramNotificationsOptions options,
        ITelegramBot telegramBot,
        IBarberProfileRepository profiles,
        IClientSurface clientSurface)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(telegramBot);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(clientSurface);

        _queue = queue;
        _options = options;
        _telegramBot = telegramBot;
        _profiles = profiles;
        _clientSurface = clientSurface;
    }

    /// <inheritdoc />
    public async Task<UnitResult<Failure>> NotifyCreatedAsync(
        Booking booking,
        bool createdByBarber,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(booking);

        if (!IsChannelEnabled)
        {
            return UnitResult.Success<Failure>();
        }

        var failures = new List<Error>();

        // Клиентское событие: действие в приложении не уведомляет только самозапись клиента;
        // ручная запись мастера не гейтится. Гостю уведомлять некого.
        if (!(!createdByBarber && _clientSurface.IsMobileApp)
            && booking.UserId is { } customerId)
        {
            var kind = createdByBarber
                ? TelegramNotificationKind.BookingCreatedByBarber
                : TelegramNotificationKind.BookingCreatedByCustomer;

            Collect(
                await _queue.EnqueueAsync(booking, kind, customerId, cancellationToken),
                failures);
        }

        // Мастеру — только когда клиент записался сам: ручную запись мастер внёс сам.
        if (!createdByBarber)
        {
            var ownerResult = await _profiles.GetOwnerIdAsync(
                booking.BarberProfileId,
                cancellationToken);
            if (ownerResult.IsFailure)
            {
                failures.AddRange(ownerResult.Error.Errors);
            }
            else if (ownerResult.Value != booking.UserId)
            {
                Collect(
                    await _queue.EnqueueAsync(
                        booking,
                        TelegramNotificationKind.BarberBookingCreated,
                        ownerResult.Value,
                        cancellationToken),
                    failures);
            }
        }

        return ResultOf(failures);
    }

    /// <inheritdoc />
    public async Task<UnitResult<Failure>> NotifyStatusAsync(
        Booking booking,
        BookingStatusChange change,
        bool cancelledByBarber,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(booking);

        if (!IsChannelEnabled)
        {
            return UnitResult.Success<Failure>();
        }

        var failures = new List<Error>();
        var isCustomerAction = change is BookingStatusChange.CancelledByCustomer
            or BookingStatusChange.RescheduledByCustomer;

        // Клиентское событие. Молчание — свойство поверхности: отмена и перенос клиентом
        // в приложении событий не создают, события сотрудника уходят всегда.
        if (!(isCustomerAction && _clientSurface.IsMobileApp)
            && booking.UserId is { } customerId)
        {
            Collect(
                await _queue.EnqueueAsync(booking, ClientKindOf(change), customerId, cancellationToken),
                failures);
        }

        // Мастеру — только отмена. Собственную отмену он не получает, а запись клиентом и
        // администратором (cancelledByBarber = false) должна до него дойти. Если мастер и
        // клиент — один человек, событие «клиент отменил» было бы ложью.
        if (change is BookingStatusChange.CancelledByCustomer
                or BookingStatusChange.CancelledByBarber
            && !cancelledByBarber)
        {
            var ownerResult = await _profiles.GetOwnerIdAsync(
                booking.BarberProfileId,
                cancellationToken);
            if (ownerResult.IsFailure)
            {
                failures.AddRange(ownerResult.Error.Errors);
            }
            else if (ownerResult.Value != booking.UserId)
            {
                Collect(
                    await _queue.EnqueueAsync(
                        booking,
                        TelegramNotificationKind.BarberBookingCancelled,
                        ownerResult.Value,
                        cancellationToken),
                    failures);
            }
        }

        return ResultOf(failures);
    }

    private bool IsChannelEnabled => _options.Enabled && _telegramBot.IsConfigured;

    /// <summary>
    /// Отображает смену статуса в клиентский вид Telegram-уведомления.
    /// </summary>
    private static TelegramNotificationKind ClientKindOf(BookingStatusChange change)
        => change switch
        {
            BookingStatusChange.Confirmed => TelegramNotificationKind.BookingConfirmed,
            BookingStatusChange.CancelledByBarber => TelegramNotificationKind.BookingCancelledByBarber,
            BookingStatusChange.RescheduledByBarber =>
                TelegramNotificationKind.BookingRescheduledByBarber,
            BookingStatusChange.CancelledByCustomer =>
                TelegramNotificationKind.BookingCancelledByCustomer,
            BookingStatusChange.RescheduledByCustomer =>
                TelegramNotificationKind.BookingRescheduledByCustomer,
            _ => throw new ArgumentOutOfRangeException(
                nameof(change),
                change,
                "Unsupported booking status change.")
        };

    private static void Collect(UnitResult<Failure> result, List<Error> failures)
    {
        if (result.IsFailure)
        {
            failures.AddRange(result.Error.Errors);
        }
    }

    private static UnitResult<Failure> ResultOf(List<Error> failures)
        => failures.Count == 0
            ? UnitResult.Success<Failure>()
            : new Failure(failures);
}
