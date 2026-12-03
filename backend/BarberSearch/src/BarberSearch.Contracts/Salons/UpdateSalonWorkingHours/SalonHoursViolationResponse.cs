namespace BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;

/// <summary>
/// Мастер, чей график не помещается в часы салона после их смены.
/// </summary>
/// <remarks>
/// Сравнение с рамкой делает Application через ту же функцию, что и <c>409</c> на записи
/// графика, поэтому список дней совпадает с тем, что вернула бы попытка сохранить график.
/// </remarks>
/// <param name="BarberProfileId">Идентификатор профиля мастера.</param>
/// <param name="DisplayName">Отображаемое имя мастера.</param>
/// <param name="Days">
/// Дни недели, в которые график выходит за рамку, — в порядке Monday..Sunday.
/// День, когда салон не работает, тоже попадает сюда, если мастер в этот день работает.
/// </param>
public record SalonHoursViolationResponse(
    Guid BarberProfileId,
    string DisplayName,
    IReadOnlyList<DayOfWeek> Days);
