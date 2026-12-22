using System.Globalization;
using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Единственная строка пометки о данных из кэша.
/// </summary>
/// <remarks>
/// Текст один на все экраны и живёт в каталоге перевода, чтобы английская версия не
/// разошлась с русской. Дата показывается по местному времени устройства: человеку важно,
/// когда данные получены «у него», а не в UTC.
/// </remarks>
public static class OfflineText
{
    /// <summary>
    /// Собирает пометку «Нет доступа к серверу. Показаны сохранённые данные на …».
    /// </summary>
    /// <param name="savedAt">Момент сохранения данных в UTC.</param>
    /// <returns>Готовая строка на текущем языке интерфейса.</returns>
    public static string Notice(DateTimeOffset savedAt)
    {
        var moment = savedAt
            .ToLocalTime()
            .ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

        return Loc.T("Нет доступа к серверу. Показаны сохранённые данные на {0}.", moment);
    }
}
