using System.Globalization;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Search;

/// <summary>
/// Контекст записи, перенесённый из выполненного поиска в карточку мастера.
/// </summary>
/// <remarks>
/// <para>
/// Переносятся ровно три значения: день, время и услуга справочника. Город, специализация,
/// дополнительная услуга и тип заведения на карточке не имеют смысла: салон выбирается из
/// салонов мастера, а услуга — из его прайса, поэтому эти фильтры остаются на «Поиске».
/// </para>
/// <para>
/// Формат маршрута — одна компактная строка <c>день~время~услуга</c> в инвариантной культуре:
/// <c>2026-11-15~14:30~&lt;guid&gt;</c>. Пустые части допустимы (перенос бывает частичным), а
/// битая часть читается как отсутствие значения, а не как ошибка экрана. JSON снимка поиска
/// (<see cref="SearchStateCodec"/>) для маршрута не подходит: он несёт все фильтры, координаты
/// и момент отправки, то есть в том числе то, что карточке переносить запрещено.
/// </para>
/// </remarks>
public sealed record BookingPrefill
{
    /// <summary>
    /// Разделитель частей в строке маршрута; <c>~</c> не требует экранирования в URL.
    /// </summary>
    private const string Separator = "~";

    /// <summary>
    /// Пустой контекст: у карточки нет переноса, и она открывается обычным путём.
    /// </summary>
    public static BookingPrefill Empty { get; } = new();

    /// <summary>
    /// День поиска; <c>null</c> — дата не переносится.
    /// </summary>
    public DateOnly? Date { get; init; }

    /// <summary>
    /// Время поиска в поясе салона; <c>null</c> — время не переносится.
    /// </summary>
    public TimeOnly? Time { get; init; }

    /// <summary>
    /// Услуга справочника; <c>null</c> — услуга не переносится.
    /// </summary>
    public Guid? ServiceId { get; init; }

    /// <summary>
    /// Переносить нечего: все три значения пусты.
    /// </summary>
    public bool IsEmpty => Date is null && Time is null && ServiceId is null;

    /// <summary>
    /// Берёт день, время и услугу из отправленных фильтров поиска.
    /// </summary>
    /// <remarks>
    /// Остальные фильтры намеренно отбрасываются: карточка не должна наследовать город,
    /// специализацию, дополнительную услугу или тип заведения. Пустой снимок (поиск ещё не
    /// выполнялся) даёт <see cref="Empty"/>.
    /// </remarks>
    /// <param name="filters">Фильтры выполненного запроса; <c>null</c> — запроса не было.</param>
    /// <returns>Контекст записи для карточки.</returns>
    public static BookingPrefill FromFilters(BarberSearchFilters? filters) =>
        filters is null
            ? Empty
            : new BookingPrefill
            {
                Date = filters.Date,
                Time = filters.Time,
                ServiceId = filters.HairServiceId,
            };

    /// <summary>
    /// Выбирает показанную дату: перенесённый день, если он ещё в горизонте записи, иначе
    /// сегодняшний день салона.
    /// </summary>
    /// <remarks>
    /// Дата в прошлом или за горизонтом не переносится: сервер отвергнет такую сетку, а
    /// календарь карточки её не показывает. «Сегодня» — календарная дата салона, а не телефона:
    /// в другом поясе день уже мог смениться.
    /// </remarks>
    /// <param name="salonToday">Сегодняшняя дата в поясе салона.</param>
    /// <param name="horizonDays">Горизонт записи в днях.</param>
    /// <returns>Дата для календаря карточки.</returns>
    public DateOnly ResolveDate(DateOnly salonToday, int horizonDays)
    {
        var lastDay = salonToday.AddDays(horizonDays);

        return Date is { } date && date >= salonToday && date <= lastDay
            ? date
            : salonToday;
    }

    /// <summary>
    /// Записывает контекст в строку маршрута.
    /// </summary>
    /// <remarks>
    /// Пустой контекст даёт пустую строку: страница поиска в этом случае не добавляет параметр
    /// вовсе. Частичный контекст сохраняет позиции разделителей, чтобы декодер не путал
    /// отсутствующее время с отсутствующей датой.
    /// </remarks>
    /// <returns>Строка <c>день~время~услуга</c>.</returns>
    public string Encode()
    {
        if (IsEmpty)
        {
            return string.Empty;
        }

        return string.Join(
            Separator,
            Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
            Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty,
            ServiceId?.ToString("D", CultureInfo.InvariantCulture) ?? string.Empty);
    }

    /// <summary>
    /// Читает контекст из строки маршрута.
    /// </summary>
    /// <remarks>
    /// Не бросает: пустая строка, отсутствующая часть, несуществующая дата, время не в
    /// <c>HH:mm</c> и не-GUID услуги читаются как отсутствие этого значения. Строка может
    /// прийти как есть или в URL-экранированном виде — Shell декодирует параметры сам, но
    /// ручная ссылка может принести <c>%3A</c>.
    /// </remarks>
    /// <param name="value">Строка маршрута; <c>null</c> — параметра нет.</param>
    /// <returns>Контекст записи; пустой, если читать нечего.</returns>
    public static BookingPrefill Decode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Empty;
        }

        var text = value.Trim();

        if (text.Contains('%'))
        {
            try
            {
                text = Uri.UnescapeDataString(text);
            }
            catch (UriFormatException)
            {
                return Empty;
            }
        }

        var parts = text.Split(Separator);

        return new BookingPrefill
        {
            Date = parts.Length > 0 ? ParseDate(parts[0]) : null,
            Time = parts.Length > 1 ? ParseTime(parts[1]) : null,
            ServiceId = parts.Length > 2 ? ParseService(parts[2]) : null,
        };
    }

    /// <summary>
    /// Читает дату строго как <c>yyyy-MM-dd</c>: несуществующий день тоже отбрасывается.
    /// </summary>
    private static DateOnly? ParseDate(string text) =>
        DateOnly.TryParseExact(
            text,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var date)
                ? date
                : null;

    /// <summary>
    /// Читает время строго как <c>HH:mm</c> в инвариантной культуре.
    /// </summary>
    private static TimeOnly? ParseTime(string text) =>
        TimeOnly.TryParseExact(
            text,
            "HH:mm",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var time)
                ? time
                : null;

    /// <summary>
    /// Читает услугу; всё, что не GUID, — «услуга не переносится».
    /// </summary>
    private static Guid? ParseService(string text) =>
        Guid.TryParse(text, out var serviceId) ? serviceId : null;
}

/// <summary>
/// Выбор слота по времени, перенесённому из поиска.
/// </summary>
/// <remarks>
/// <para>
/// Три ступени, как в постановке: точное время, если оно свободно; иначе первый свободный слот
/// позже него; иначе первый слот дня. Пустая сетка — «выбирать нечего».
/// </para>
/// <para>
/// Сравнивается время в поясе салона, а не UTC: перенесённое <c>14:30</c> — это 14:30 на
/// часах салона. Неизвестный пояс, как и везде в приложении, означает UTC.
/// </para>
/// </remarks>
public static class BookingSlotChoice
{
    /// <summary>
    /// Находит слот, который карточка выбирает сама после загрузки сетки.
    /// </summary>
    /// <param name="slots">Свободные слоты дня в порядке сервера.</param>
    /// <param name="time">Время из поиска в поясе салона.</param>
    /// <param name="timeZone">Пояс салона; <c>null</c> — UTC.</param>
    /// <returns>Выбранный слот либо <c>null</c> для пустой сетки.</returns>
    public static BarberSlotOption? Find(
        IReadOnlyList<BarberSlotOption> slots,
        TimeOnly time,
        TimeZoneInfo? timeZone)
    {
        ArgumentNullException.ThrowIfNull(slots);

        if (slots.Count == 0)
        {
            return null;
        }

        BarberSlotOption? later = null;

        foreach (var slot in slots)
        {
            var slotTime = LocalTimeOfDay(slot.StartAt, timeZone);

            if (slotTime == time)
            {
                return slot;
            }

            // Сервер отдаёт день по возрастанию, но «первый позже» не должен зависеть от
            // порядка строк: побеждает самый ранний инстант с подходящим временем.
            if (slotTime > time && (later is null || slot.StartAt < later.StartAt))
            {
                later = slot;
            }
        }

        return later ?? slots[0];
    }

    /// <summary>
    /// Время начала слота на часах салона.
    /// </summary>
    private static TimeOnly LocalTimeOfDay(DateTimeOffset instant, TimeZoneInfo? timeZone)
    {
        var local = timeZone is null
            ? instant.ToUniversalTime()
            : TimeZoneInfo.ConvertTime(instant, timeZone);

        return TimeOnly.FromDateTime(local.DateTime);
    }
}
