using System.Globalization;
using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Formatting;

/// <summary>
/// Время салона: перевод UTC-инстантов в пояс салона и календарные даты.
/// </summary>
/// <remarks>
/// <para>
/// Сервер присылает слоты инстантами в UTC и отдельно <c>timeZoneId</c> салона (IANA).
/// Показывать «18:30» нужно именно в поясе салона: часовой пояс телефона к записи отношения
/// не имеет — клиент может находиться в другом городе, а визит всё равно в салоне.
/// </para>
/// <para>
/// Неизвестный пояс не роняет экран: <see cref="TryResolve"/> возвращает <c>null</c>, и время
/// показывается в UTC. Это осознанное отклонение от веба (там подставляется пояс браузера):
/// у телефона нет «своего» пояса салона, из которого можно было бы взять замену.
/// </para>
/// <para>
/// Даты — календарные: <c>YYYY-MM-DD</c> из <c>DatePicker</c> и <c>DateOnly</c> из ответа
/// слотов. Переводить их в UTC нельзя, иначе восточнее UTC дата уехала бы на день назад.
/// </para>
/// </remarks>
public static class SalonClock
{
    /// <summary>
    /// Ищет пояс по IANA-идентификатору, не бросая исключений.
    /// </summary>
    /// <remarks>
    /// Исторические или чужие данные могут содержать неизвестный пояс; экран обязан
    /// показать хоть что-то, а не упасть на первом слоте.
    /// </remarks>
    /// <param name="timeZoneId">IANA-идентификатор из ответа API.</param>
    /// <returns>Пояс или <c>null</c>, если идентификатор пуст или не распознан.</returns>
    public static TimeZoneInfo? TryResolve(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            return null;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            return null;
        }
        catch (InvalidTimeZoneException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Переводит инстант в пояс салона.
    /// </summary>
    /// <param name="instant">UTC-инстант слота.</param>
    /// <param name="timeZone">Пояс салона.</param>
    /// <returns>Тот же момент со сдвигом салона.</returns>
    public static DateTimeOffset ToLocal(DateTimeOffset instant, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);

        return TimeZoneInfo.ConvertTime(instant, timeZone);
    }

    /// <summary>
    /// Время в поясе салона: «18:30».
    /// </summary>
    /// <param name="instant">UTC-инстант.</param>
    /// <param name="timeZone">Пояс салона; <c>null</c> — показываем UTC.</param>
    /// <returns>Время в круглосуточном формате.</returns>
    public static string FormatTime(DateTimeOffset instant, TimeZoneInfo? timeZone)
    {
        var local = timeZone is null ? instant.ToUniversalTime() : ToLocal(instant, timeZone);

        return local.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Интервал визита в поясе салона: «18:30–19:15».
    /// </summary>
    /// <param name="startAt">Начало в UTC.</param>
    /// <param name="endAt">Окончание в UTC.</param>
    /// <param name="timeZone">Пояс салона; <c>null</c> — UTC.</param>
    /// <returns>Время начала и конца через тире.</returns>
    public static string FormatTimeRange(
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        TimeZoneInfo? timeZone) =>
        string.Concat(FormatTime(startAt, timeZone), "–", FormatTime(endAt, timeZone));

    /// <summary>
    /// Календарная дата для показа: «воскресенье, 15 ноября».
    /// </summary>
    /// <remarks>
    /// Склонение месяца в русском зависит от числа, поэтому строка собирается форматтером
    /// культуры, а не списком названий.
    /// </remarks>
    /// <param name="date">Локальная дата салона.</param>
    /// <returns>День недели и число с месяцем.</returns>
    public static string FormatDate(DateOnly date) =>
        date.ToDateTime(TimeOnly.MinValue).ToString("dddd, d MMMM", Loc.Culture);

    /// <summary>
    /// Календарная дата с заглавной буквы: «Воскресенье, 27 декабря».
    /// </summary>
    /// <remarks>
    /// <see cref="FormatDate"/> строит дату внутри фразы, поэтому русская культура даёт
    /// строчный день недели. Заголовок дня на «Главной» — самостоятельная строка, и первая
    /// буква поднимается здесь, а не в разметке: иначе английская локаль и русская разошлись бы.
    /// </remarks>
    /// <param name="date">Календарная дата.</param>
    /// <returns>День недели с заглавной буквы, число и месяц.</returns>
    public static string FormatDateCapitalized(DateOnly date)
    {
        var text = FormatDate(date);

        return string.IsNullOrEmpty(text)
            ? text
            : char.ToUpperInvariant(text[0]) + text[1..];
    }

    /// <summary>
    /// Дата без дня недели: «15 ноября».
    /// </summary>
    /// <remarks>
    /// Нужна там, где день недели уже назван словом: «Сегодня, 15 ноября».
    /// </remarks>
    /// <param name="date">Календарная дата.</param>
    /// <returns>Число и месяц в родительном падеже.</returns>
    public static string FormatDayMonth(DateOnly date) =>
        date.ToDateTime(TimeOnly.MinValue).ToString("d MMMM", Loc.Culture);

    /// <summary>
    /// Дата с коротким днём недели: «пн, 17 ноября».
    /// </summary>
    /// <param name="date">Календарная дата.</param>
    /// <returns>Сокращённый день недели, число и месяц.</returns>
    public static string FormatWeekdayDate(DateOnly date) =>
        date.ToDateTime(TimeOnly.MinValue).ToString("ddd, d MMMM", Loc.Culture);

    /// <summary>
    /// Сегодняшняя календарная дата в поясе салона.
    /// </summary>
    /// <remarks>
    /// Граница полуночи — главная причина, почему «сегодня» нельзя брать из пояса телефона:
    /// в Москве уже 15-е, а в UTC ещё 14-е, и сервер отверг бы дату из прошлого.
    /// </remarks>
    /// <param name="timeZone">Пояс салона; <c>null</c> — UTC.</param>
    /// <param name="now">Текущий момент; передаётся, чтобы поведение было проверяемым.</param>
    /// <returns>Дата в поясе салона.</returns>
    public static DateOnly Today(TimeZoneInfo? timeZone, DateTimeOffset now)
    {
        var local = timeZone is null ? now.ToUniversalTime() : ToLocal(now, timeZone);

        return DateOnly.FromDateTime(local.DateTime);
    }
}
