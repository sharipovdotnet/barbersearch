namespace BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;

/// <summary>
/// Ответ на замену часов работы салона: мастера, чьи графики вылезли за новую рамку.
/// </summary>
/// <remarks>
/// Смена часов салона не блокируется и уже сохранённые графики мастеров не отменяет:
/// чтение слотов подрезает их по новой рамке, а этот список нужен кабинету, чтобы показать
/// владельцу, кого затронула правка. Уведомления мастерам — следующая фаза.
/// </remarks>
/// <param name="Affected">
/// Затронутые мастера; пустой список — все графики внутри новой рамки.
/// </param>
public record SalonWorkingHoursUpdateResponse(
    IReadOnlyList<SalonHoursViolationResponse> Affected);
