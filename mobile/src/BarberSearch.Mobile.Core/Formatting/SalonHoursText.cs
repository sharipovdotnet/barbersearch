using System.Net;
using BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Formatting;

/// <summary>
/// Тексты секции «Часы работы» на правке салона: дни недели, объявление о мастерах за рамкой
/// и причины отказов.
/// </summary>
/// <remarks>
/// <para>
/// Формулировки повторяют веб (<c>frontend/src/components/salon/salon-hours-dialog.tsx</c>,
/// <c>frontend/src/lib/salon-hours.ts</c>), но живут в Core: страница не собирает строки
/// сама, а тест проверяет их без разметки и без MAUI.
/// </para>
/// <para>
/// Короткие подписи дней — из каталога, как и полные: «вт» на русском и «Tue» на английском.
/// Список дней печатается в недельном порядке и без повторов, даже если сервер прислал день
/// дважды: повтор в ответе — дефект, а не повод показать «вт, вт».
/// </para>
/// <para>
/// Причины отказа разбираются по коду состояния, а серверный <c>detail</c> человеку не
/// показывается: он английский и написан для разработчика.
/// </para>
/// </remarks>
public static class SalonHoursText
{
    /// <summary>
    /// Порядок дней в форме и в объявлении: неделя начинается с понедельника, как на сервере.
    /// </summary>
    private static readonly DayOfWeek[] WeekOrder =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday,
    ];

    /// <summary>
    /// Русские короткие подписи дней; английские берутся из каталога по той же строке.
    /// </summary>
    private static readonly Dictionary<DayOfWeek, string> ShortWeekdays = new()
    {
        [DayOfWeek.Monday] = "пн",
        [DayOfWeek.Tuesday] = "вт",
        [DayOfWeek.Wednesday] = "ср",
        [DayOfWeek.Thursday] = "чт",
        [DayOfWeek.Friday] = "пт",
        [DayOfWeek.Saturday] = "сб",
        [DayOfWeek.Sunday] = "вс",
    };

    /// <summary>
    /// Часы работы сохранены, и все графики мастеров внутри новой рамки.
    /// </summary>
    public static string Saved => Loc.T("Часы работы сохранены.");

    /// <summary>
    /// Часы работы сняты: ограничений для мастеров снова нет.
    /// </summary>
    public static string Cleared => Loc.T("Часы работы сброшены.");

    /// <summary>
    /// Запасной отказ чтения часов: ответ не назвал причину.
    /// </summary>
    public static string LoadFailed => Loc.T("Не удалось загрузить часы работы.");

    /// <summary>
    /// Запасной отказ сохранения часов: ответ не назвал причину.
    /// </summary>
    public static string SaveFailed => Loc.T("Не удалось сохранить часы работы.");

    /// <summary>
    /// Запасной отказ снятия часов: ответ не назвал причину.
    /// </summary>
    public static string ClearFailed => Loc.T("Не удалось сбросить часы работы.");

    /// <summary>
    /// Короткая подпись дня: «пн»… «вс».
    /// </summary>
    /// <param name="dayOfWeek">День недели.</param>
    /// <returns>Подпись из каталога; неизвестное значение показывается как есть.</returns>
    public static string DayShort(DayOfWeek dayOfWeek) =>
        Loc.T(ShortWeekdays.TryGetValue(dayOfWeek, out var text) ? text : dayOfWeek.ToString());

    /// <summary>
    /// Дни списком для объявления: «вт, пт».
    /// </summary>
    /// <remarks>
    /// Повторы убираются, порядок — недельный, а не серверный: объявление должно читаться
    /// одинаково, даже если сервер переставил дни.
    /// </remarks>
    /// <param name="days">Дни недели из ответа.</param>
    /// <returns>Подписи через запятую; пустая строка, если дней нет.</returns>
    public static string DayList(IEnumerable<DayOfWeek> days)
    {
        ArgumentNullException.ThrowIfNull(days);

        var selected = new HashSet<DayOfWeek>(days);

        return string.Join(", ", WeekOrder.Where(selected.Contains).Select(DayShort));
    }

    /// <summary>
    /// Объявление после сохранения часов: имена и дни мастеров, вышедших за новую рамку.
    /// </summary>
    /// <remarks>
    /// Пустой список — это не «ничего не произошло», а «все графики внутри рамки», поэтому
    /// текст остаётся коротким: «Часы работы сохранены.». Имена и дни показываются текстом на
    /// странице, а не тостом: владелец должен успеть прочитать, кого просить поправить график.
    /// </remarks>
    /// <param name="affected">Затронутые мастера из ответа <c>PUT</c>.</param>
    /// <returns>Готовое объявление для баннера раздела.</returns>
    public static string AffectedMessage(IReadOnlyList<SalonHoursViolationResponse> affected)
    {
        ArgumentNullException.ThrowIfNull(affected);

        if (affected.Count == 0)
        {
            return Saved;
        }

        var barbers = string.Join(
            ", ",
            affected.Select(row => Loc.T("{0} ({1})", row.DisplayName, DayList(row.Days))));

        return Loc.T(
            "Часы сохранены. За новую рамку вышли: {0}. Попросите их поправить график.",
            barbers);
    }

    /// <summary>
    /// Причина отказа чтения, сохранения или снятия часов.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>403</c> здесь значит «чужой салон»: часы задаёт только владелец. Транспортный сбой и
    /// таймаут (<see cref="OperationCanceledException"/> при живом токене) — это «нет связи»;
    /// отмену страницей сюда не пускает вызывающий.
    /// </para>
    /// <para>
    /// Запасной текст приходит от вызывающего: чтение, запись и снятие называют своё действие,
    /// и одна общая строка «не удалось сохранить» сбивала бы с толку при снятии часов.
    /// </para>
    /// </remarks>
    /// <param name="exception">Исключение запроса.</param>
    /// <param name="fallback">Подпись действия, если ответ незнаком.</param>
    /// <returns>Причина для человека.</returns>
    public static string Error(Exception exception, string fallback)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(fallback);

        if (exception is BarberSearchApiException apiException)
        {
            return apiException.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => Loc.T(
                    "Слишком много запросов. Подождите минуту и повторите."),
                HttpStatusCode.Unauthorized => Loc.T("Сессия истекла — войдите снова."),
                HttpStatusCode.Forbidden => Loc.T("Нет доступа к салону."),
                HttpStatusCode.NotFound => Loc.T("Салон больше не доступен."),
                _ => fallback,
            };
        }

        return exception is HttpRequestException or OperationCanceledException
            ? Loc.T("Нет связи с сервером. Проверьте подключение и повторите попытку.")
            : fallback;
    }
}
