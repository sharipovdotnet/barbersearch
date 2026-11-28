using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Bookings;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Domain.Common;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.BarberProfiles.GetBarberSlots;

/// <summary>
/// Обработчик запроса свободных слотов.
/// </summary>
/// <remarks>
/// Границы дня и рабочего интервала считаются в часовом поясе салона
/// (<c>Salon.TimeZoneId</c>) и только затем переводятся в UTC — неявного UTC-сдвига нет.
/// Сама сетка строится <see cref="SlotGrid"/>: переход на летнее время, дедупликация
/// повторного часа, отпуска и занятость активными бронями живут там, чтобы перенос визита
/// считал слоты тем же кодом. Здесь остаётся только фильтр, зависящий от сценария:
/// прошедшие слоты (отменённые и завершённые слот не занимают — см. <see cref="BusyInterval"/>).
/// Если услуга задана, в ответ попадают <c>barberServiceId</c> и <c>hairServiceId</c>
/// той пары, по которой посчитана длительность: именно <c>barberServiceId</c> нужен
/// для создания брони (R-20).
/// </remarks>
public sealed class GetBarberSlotsHandler
    : IQueryHandler<BarberSlotsResponse, GetBarberSlotsQuery>
{
    private readonly IBarberProfileRepository _profileRepository;
    private readonly IBookingRepository _bookingRepository;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<GetBarberSlotsHandler> _logger;

    public GetBarberSlotsHandler(
        IBarberProfileRepository profileRepository,
        IBookingRepository bookingRepository,
        TimeProvider timeProvider,
        ILogger<GetBarberSlotsHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(bookingRepository);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _profileRepository = profileRepository;
        _bookingRepository = bookingRepository;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Возвращает свободные слоты или 404, если профиль/салон/услуга не найдены.
    /// </summary>
    public async Task<Result<BarberSlotsResponse, Failure>> Handle(
        GetBarberSlotsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.BarberProfileId == Guid.Empty)
        {
            return new Failure(Error.Validation(
                "barberSlots.barberProfileId",
                DomainMessages.BARBER_PROFILE_ID_REQUIRED,
                nameof(query.BarberProfileId)));
        }

        if (query.Date is not { } date)
        {
            return new Failure(Error.Validation(
                "barberSlots.date",
                "The date is required.",
                nameof(query.Date)));
        }

        var salonId = query.SalonId == Guid.Empty ? null : query.SalonId;
        var hairServiceId = query.HairServiceId == Guid.Empty ? null : query.HairServiceId;

        var contextResult = query.RequireVisibleProfile
            ? await _profileRepository.GetSlotContextAsync(
                query.BarberProfileId,
                salonId,
                hairServiceId,
                date,
                cancellationToken)
            : await _profileRepository.GetOwnSlotContextAsync(
                query.BarberProfileId,
                salonId,
                hairServiceId,
                date,
                cancellationToken);
        if (contextResult.IsFailure)
        {
            return contextResult.Error;
        }

        var context = contextResult.Value;

        if (context.DurationMinutes <= 0)
        {
            return new Failure(Error.Failure(
                "barberSlots.duration.invalid",
                "The slot duration must be positive."));
        }

        // Пояс проверяется при записи салона (Salon.Create / UpdateLocation), поэтому сюда
        // попадает только историческая или повреждённая запись. Это не ошибка клиента,
        // но и не 500: отвечаем 409, а в лог пишем алерт с идентификаторами, чтобы данные
        // можно было найти и починить.
        if (string.IsNullOrWhiteSpace(context.TimeZoneId))
        {
            _logger.LogError(
                "Salon {SalonId} of barber profile {BarberProfileId} has an empty time zone; slots cannot be calculated.",
                context.SalonId,
                context.BarberProfileId);

            return new Failure(Error.Conflict(
                "barberSlots.timeZone.missing",
                $"Salon '{context.SalonId}' has no time zone configured."));
        }

        if (!TryResolveTimeZone(context.TimeZoneId, out var timeZone))
        {
            _logger.LogError(
                "Salon {SalonId} of barber profile {BarberProfileId} has an unresolvable time zone '{TimeZoneId}'; slots cannot be calculated.",
                context.SalonId,
                context.BarberProfileId,
                context.TimeZoneId);

            return new Failure(Error.Conflict(
                "barberSlots.timeZone.unknown",
                $"Salon time zone '{context.TimeZoneId}' cannot be resolved."));
        }

        var dayStart = ToUtc(date.ToDateTime(TimeOnly.MinValue), timeZone);
        var dayEnd = ToUtc(date.AddDays(1).ToDateTime(TimeOnly.MinValue), timeZone);

        if (dayStart is null || dayEnd is null)
        {
            return new Failure(Error.Failure(
                "barberSlots.day.invalid",
                $"Local day boundaries for '{date}' cannot be converted to UTC in time zone '{context.TimeZoneId}'."));
        }

        var response = new BarberSlotsResponse(
            context.BarberProfileId,
            context.SalonId,
            context.BarberServiceId,
            context.HairServiceId,
            date,
            context.TimeZoneId,
            dayStart.Value,
            dayEnd.Value,
            context.DurationMinutes,
            context.IsWorkingDay,
            []);

        if (!context.IsWorkingDay)
        {
            return response;
        }

        var bookingsResult = await _bookingRepository.GetActiveByBarberAsync(
            context.BarberProfileId,
            dayStart.Value,
            dayEnd.Value,
            cancellationToken);
        if (bookingsResult.IsFailure)
        {
            return bookingsResult.Error;
        }

        var now = _timeProvider.GetUtcNow();

        // Занятость передаётся в сетку, а не вычитается после: сетка строит свободные окна
        // дня и ставит слоты от их краёв, поэтому чужая бронь не просто скрывает один старт,
        // а сдвигает шаг так, чтобы следующий визит начинался сразу после неё. Конец чужой
        // брони расширен на буфер профиля: перерыв — тоже занятое время.
        var busy = bookingsResult.Value
            .Select(booking => new BusyInterval(
                booking.StartAt,
                booking.EndAt.AddMinutes(context.BufferMinutes)))
            .ToList();

        // Сама сетка — чистая функция SlotGrid: тот же расчёт нужен переносу визита,
        // у которого длительность берётся из брони, а не из текущего прайса.
        var slots = SlotGrid
            .Legal(
                date,
                context.TimeZoneId,
                context.StartTime,
                context.EndTime,
                context.DurationMinutes,
                context.TimeOffs,
                busy,
                context.BufferMinutes)
            .Where(slot => slot.StartAt > now)
            .ToList();

        return response with { Slots = slots };
    }

    /// <summary>
    /// Переводит локальное время салона в UTC. Несуществующее время (дыра перехода
    /// на летнее время) возвращает <c>null</c>.
    /// </summary>
    /// <remarks>
    /// Общий разбор пояса и перевода времени живёт в <see cref="SalonTimeZone"/>:
    /// те же правила нужны напоминаниям барберу, и второй копии быть не должно.
    /// </remarks>
    private static DateTimeOffset? ToUtc(DateTime local, TimeZoneInfo timeZone)
        => SalonTimeZone.ToUtc(local, timeZone);

    /// <summary>
    /// Разрешает часовой пояс салона: сначала как системный идентификатор (IANA на Linux,
    /// IANA/Windows на Windows), затем — исторический Windows-идентификатор через
    /// конвертацию в IANA. Неразрешимый пояс возвращает <c>false</c>, а не исключение.
    /// </summary>
    private static bool TryResolveTimeZone(string timeZoneId, out TimeZoneInfo timeZone)
        => SalonTimeZone.TryResolve(timeZoneId, out timeZone);
}
