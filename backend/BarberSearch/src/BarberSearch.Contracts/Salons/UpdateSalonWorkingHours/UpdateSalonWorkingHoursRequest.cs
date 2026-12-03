namespace BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;

/// <summary>
/// Данные запроса на замену часов работы салона.
/// </summary>
/// <remarks>
/// Часы салона — рамка для графиков мастеров: жёсткая для барбершопа и студии аренды кресел
/// (<c>409 barberSchedule.outsideSalonHours</c>), мягкая для кабинета, дома и выезда.
/// В запросе обязаны быть ровно семь дней — по одному на каждый день недели; другое
/// количество домен отклоняет как <c>400</c>. Невалидный набор не заменяет текущие часы.
/// </remarks>
/// <param name="Days">
/// Семь дней недельного шаблона. Время — локальное время салона, а не UTC.
/// </param>
public record UpdateSalonWorkingHoursRequest(
    IReadOnlyList<SalonWorkingHoursDayRequest> Days);
