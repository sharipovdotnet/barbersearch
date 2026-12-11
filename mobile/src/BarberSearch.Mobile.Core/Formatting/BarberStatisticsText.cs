using System.Net;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Formatting;

/// <summary>
/// Тексты экрана «Статистика» мастера: период, деньги, числа, доли, дельты и счётчики.
/// </summary>
/// <remarks>
/// <para>
/// Форматтеры чистые: ни MAUI, ни HTTP, ни состояния. Экран и ViewModel передают сюда
/// значения из ответа <c>GET api/v1/barber/statistics</c>, а строку собирает одна копия
/// кода — поэтому плитка «Визиты» и строка услуги не разойдутся в написании.
/// </para>
/// <para>
/// Правила повторяют веб (<c>frontend/src/lib/format.ts</c>: <c>formatPercent</c>,
/// <c>formatDelta</c>, <c>formatNumber</c>) и решение среза: <c>null</c> не подменяется
/// нулём, дельта от нулевой базы не считается, при малой выборке неявок процент не
/// показывается, а оборот называется оборотом, не выручкой.
/// </para>
/// <para>
/// Культура — выбранный язык приложения (<see cref="Loc.Culture"/>), а не настройки
/// телефона: иначе в чужой локали цена стала бы «26,000 ₽». Английская типографика — та же,
/// что в вебе: «63%» без пробела перед знаком, «pp» вместо «п.п.».
/// </para>
/// </remarks>
public static class BarberStatisticsText
{
    /// <summary>
    /// Код ответа «период не проходит серверную проверку»: конец раньше начала или больше
    /// 366 дней.
    /// </summary>
    private const string PeriodErrorCode = "barber.statistics.period";

    /// <summary>
    /// Порог малой выборки неявок: меньше десяти визитов — только абсолютные числа.
    /// </summary>
    private const int SmallSampleThreshold = 10;

    /// <summary>
    /// Прочерк для отсутствующего значения: <c>null</c> не показывается нулём.
    /// </summary>
    private const string Dash = "—";

    /// <summary>
    /// Знак минуса — типографский (U+2212), а не дефис: он не сливается с тире и читается
    /// как знак, а не как часть слова.
    /// </summary>
    private const string Minus = "−";

    /// <summary>
    /// Русские короткие подписи дней недели; английские приходят из каталога по той же
    /// строке, как в расписании кабинета.
    /// </summary>
    private static readonly Dictionary<int, string> ShortWeekdays = new()
    {
        [1] = "пн",
        [2] = "вт",
        [3] = "ср",
        [4] = "чт",
        [5] = "пт",
        [6] = "сб",
        [7] = "вс",
    };

    /// <summary>
    /// Подпись периода: «1–30 ноября 2026», «1 октября — 30 ноября 2026»,
    /// «1 октября 2025 — 30 ноября 2026».
    /// </summary>
    /// <remarks>
    /// <para>
    /// Месяцы и падеж даёт культура (<see cref="SalonClock.FormatDayMonth"/>), а не список
    /// названий: русский месяц склоняется по числу, и ручная таблица разошлась бы с датой
    /// в шапке кабинета.
    /// </para>
    /// <para>
    /// Год печатается один раз, если он общий, и у каждой даты, если годы разные: «1 октября
    /// — 30 ноября 2026» уже однозначно, а «1 октября — 30 ноября 2025» без второго года
    /// соврал бы про конец периода. Один и тот же день показывается одной датой, а не
    /// «15–15 ноября».
    /// </para>
    /// <para>
    /// Границы периода — календарные дни салона, обе включительно (§3.2 контракта);
    /// перевод в UTC здесь не нужен и сдвинул бы дату восточнее Гринвича.
    /// </para>
    /// </remarks>
    /// <param name="from">Первый день периода.</param>
    /// <param name="to">Последний день периода.</param>
    /// <returns>Подпись периода для строки под пресетами.</returns>
    public static string PeriodLabel(DateOnly from, DateOnly to)
    {
        var start = SalonClock.FormatDayMonth(from);
        var end = SalonClock.FormatDayMonth(to);
        var fromYear = from.Year.ToString(Loc.Culture);

        if (from == to)
        {
            return string.Concat(start, " ", fromYear);
        }

        if (from.Year != to.Year)
        {
            return string.Concat(
                start,
                " ",
                fromYear,
                " — ",
                end,
                " ",
                to.Year.ToString(Loc.Culture));
        }

        return from.Month == to.Month
            ? string.Concat(
                from.Day.ToString(Loc.Culture),
                "–",
                end,
                " ",
                fromYear)
            : string.Concat(start, " — ", end, " ", fromYear);
    }

    /// <summary>
    /// Деньги: «58 400 ₽».
    /// </summary>
    /// <remarks>
    /// Через <see cref="BarberText.Price"/>, чтобы знак рубля, неразрывные пробелы и
    /// копейки совпадали с прайсом и остальным кабинетом.
    /// </remarks>
    /// <param name="value">Сумма в рублях из ответа API.</param>
    /// <returns>Строка суммы.</returns>
    public static string Money(decimal value) => BarberText.Price(value);

    /// <summary>
    /// Целое число с разрядами: «58 400».
    /// </summary>
    /// <remarks>
    /// Плитки и счётчики читаются глазом, поэтому разряды разделяются: «58400» в узкой
    /// плитке не сосчитать. Дробных счётчиков в контракте нет.
    /// </remarks>
    /// <param name="value">Значение из ответа API.</param>
    /// <returns>Число в типографике языка.</returns>
    public static string Number(int value) => value.ToString("N0", Loc.Culture);

    /// <summary>
    /// Доля <c>0..1</c> в процентах: «63 %»; <c>null</c> — «—».
    /// </summary>
    /// <remarks>
    /// <para>
    /// Проценты целые: плитка показывает направление, а не десятые доли процента, и макет
    /// среза рисует «63 %» и «6 %». Округление — от нуля, как у <c>Intl.NumberFormat</c> веба.
    /// </para>
    /// <para>
    /// <c>null</c> — это «доля неизвестна», а не ноль: на маленькой выборке и без данных
    /// процент подменять нулём нельзя, на ноль смотрит мастер.
    /// </para>
    /// </remarks>
    /// <param name="rate">Доля от 0 до 1; <c>null</c> — значения нет.</param>
    /// <returns>Проценты либо прочерк.</returns>
    public static string Percent(decimal? rate) => rate is null
        ? Dash
        : string.Concat(
            Math.Round(rate.Value * 100m, 0, MidpointRounding.AwayFromZero)
                .ToString("0", Loc.Culture),
            PercentSuffix);

    /// <summary>
    /// Дельта к прошлому периоду: «+12 %», «−8 %», «−2 п.п.», «±0 %», «—».
    /// </summary>
    /// <remarks>
    /// <para>
    /// Для счётчиков и денег — проценты от прошлого значения, для долей (<paramref name="points"/>)
    /// — процентные пункты: процент от процента путал бы читателя.
    /// </para>
    /// <para>
    /// <c>null</c> с любой стороны и нулевая база дают «—»: процент от нуля не определён,
    /// и «+100 %» на прошлом нуле было бы выдумкой. Дельта ровно ноль — «±0 %»: «—» здесь
    /// значило бы «сравнивать не с чем».
    /// </para>
    /// <para>
    /// Знак — единственный носитель направления, поэтому он всегда виден текстом: цвет
    /// плитки не должен быть обязательным условием чтения. Дробная часть гибкая: «−8 %» и
    /// «+0,8 п.п.», без лишнего нуля.
    /// </para>
    /// </remarks>
    /// <param name="current">Значение текущего периода; <c>null</c> — неизвестно.</param>
    /// <param name="previous">Значение прошлого периода; <c>null</c> или ноль — базы нет.</param>
    /// <param name="points">Доли сравниваются в процентных пунктах, а не в процентах.</param>
    /// <returns>Знак, значение и единица либо прочерк.</returns>
    public static string Delta(decimal? current, decimal? previous, bool points = false)
    {
        if (current is null || previous is null)
        {
            return Dash;
        }

        var delta = points
            ? (current.Value - previous.Value) * 100m
            : previous.Value == 0m
                ? (decimal?)null
                : (current.Value - previous.Value) / Math.Abs(previous.Value) * 100m;

        if (delta is null)
        {
            return Dash;
        }

        // Погрешность округления: 0,04 % — это ноль, а не «+0 %» и уж точно не минус.
        var rounded = Math.Abs(delta.Value) < 0.05m ? 0m : delta.Value;
        var sign = rounded > 0m ? "+" : rounded < 0m ? Minus : "±";
        var value = Math.Abs(rounded).ToString("0.#", Loc.Culture);

        return points
            ? string.Concat(sign, value, " ", Loc.T("п.п."))
            : string.Concat(sign, value, PercentSuffix);
    }

    /// <summary>
    /// Неявки: «3 из 8» на малой выборке, иначе «3 · 6 %».
    /// </summary>
    /// <remarks>
    /// Процент на восьми визитах врёт: одна неявка — это сразу «13 %». Поэтому при
    /// <paramref name="sample"/> меньше десяти показываются честные абсолютные числа, а
    /// процент и дельта не печатаются вовсе (§4.3 среза). «Из» — существующий ключ
    /// каталога, он же переводит счётчик портфолио.
    /// </remarks>
    /// <param name="count">Число неявок в периоде.</param>
    /// <param name="sample">Размер выборки: завершённые визиты плюс неявки.</param>
    /// <param name="rate">Доля неявок <c>0..1</c>; <c>null</c> — сервер не посчитал.</param>
    /// <returns>Значение плитки «Неявки».</returns>
    public static string NoShow(int count, int sample, decimal? rate) =>
        sample < SmallSampleThreshold
            ? Loc.T(
                "{0} из {1}",
                count.ToString(Loc.Culture),
                sample.ToString(Loc.Culture))
            : string.Concat(Number(count), " · ", Percent(rate));

    /// <summary>
    /// Строка под плитками: «Создано 52 · завершено 47».
    /// </summary>
    /// <remarks>
    /// Обе цифры — из ответа: «создано» считает все брони по <c>created_at</c>, включая
    /// будущие и отменённые, и не совпадает с числом визитов (§3.2).
    /// </remarks>
    /// <param name="created">Сколько записей создано в периоде.</param>
    /// <param name="completed">Сколько визитов завершено в периоде.</param>
    /// <returns>Готовая строка.</returns>
    public static string Summary(int created, int completed) => Loc.T(
        "Создано {0} · завершено {1}",
        Number(created),
        Number(completed));

    /// <summary>
    /// Короткая подпись дня недели: «пн»… «вс».
    /// </summary>
    /// <remarks>
    /// ISO-нумерация контракта: 1 — понедельник, 7 — воскресенье. Подписи строчные, как в
    /// расписании кабинета, и берутся из каталога: на английском это «Mon»… «Sun».
    /// </remarks>
    /// <param name="iso">День недели по ISO, 1..7.</param>
    /// <returns>Короткая подпись либо прочерк для значения вне диапазона.</returns>
    public static string ShortWeekday(int iso) =>
        ShortWeekdays.TryGetValue(iso, out var text) ? Loc.T(text) : Dash;

    /// <summary>
    /// Строка услуги: «21 визит · 26 000 ₽».
    /// </summary>
    /// <remarks>
    /// Форма слова — из общего плюрала <see cref="PluralKey.Visits"/>: «21 визит», «22 визита»,
    /// «25 визитов». Число не склеивается со словом вручную, иначе формы разошлись бы с
    /// счётчиком визитов в шапке.
    /// </remarks>
    /// <param name="visits">Визиты по услуге в периоде.</param>
    /// <param name="turnover">Оборот услуги в рублях.</param>
    /// <returns>Подпись строки услуги.</returns>
    public static string ServiceMeta(int visits, decimal turnover) => string.Concat(
        Loc.Plural(PluralKey.Visits, visits),
        " · ",
        Money(turnover));

    /// <summary>
    /// Повторные клиенты и их доля: «26 (63 %)»; без доли — «26 (—)».
    /// </summary>
    /// <param name="count">Сколько клиентов вернулись в периоде.</param>
    /// <param name="rate">Доля повторных <c>0..1</c>; <c>null</c> — не посчитана.</param>
    /// <returns>Число и доля в скобках.</returns>
    public static string Returning(int count, decimal? rate) =>
        string.Concat(Number(count), " (", Percent(rate), ")");

    /// <summary>
    /// Строка «Требуют внимания»: «3 визита не закрыты».
    /// </summary>
    /// <remarks>
    /// Это снимок, а не период: прошедшие, но не закрытые брони за последние 90 дней
    /// (§3.2). Формы — новый <see cref="PluralKey.UnclosedVisits"/>; «не закрыты» во
    /// множественном числе звучит как факт, а не как ошибка мастера.
    /// </remarks>
    /// <param name="count">Число незакрытых визитов.</param>
    /// <returns>Готовая строка блока.</returns>
    public static string Attention(int count) =>
        Loc.Plural(PluralKey.UnclosedVisits, count);

    /// <summary>
    /// Текст сбоя чтения статистики по коду ответа, виду отказа и запасной строке экрана.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Код <c>barber.statistics.period</c> важнее статуса <c>400</c>: он называет причину —
    /// период длиннее 366 дней или конец раньше начала, — и человек может её исправить.
    /// <c>403</c> на этом экране значит «вход не мастера», а не «чужой салон».
    /// </para>
    /// <para>
    /// Всё остальное отдаётся <see cref="BarberProfileText.ReadError"/>: он уже различает
    /// транспорт, <c>401</c> и <c>429</c> и не показывает английский <c>detail</c> сервера.
    /// </para>
    /// </remarks>
    /// <param name="exception">Исключение, пришедшее из API.</param>
    /// <param name="kind">Вид сбоя из <see cref="ApiFailureClassifier"/>.</param>
    /// <param name="fallback">Строка экрана, если ответ не назвал причину.</param>
    /// <returns>Текст для человека.</returns>
    public static string Error(Exception exception, ApiFailureKind kind, string fallback)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception is BarberSearchApiException apiException)
        {
            if (apiException.ErrorCodes.Contains(PeriodErrorCode, StringComparer.Ordinal))
            {
                return Loc.T("Проверьте период: максимум — 366 дней.");
            }

            if (apiException.StatusCode == HttpStatusCode.Forbidden)
            {
                return Loc.T("Раздел доступен только мастеру.");
            }
        }

        return BarberProfileText.ReadError(exception, kind, fallback);
    }

    /// <summary>
    /// Пробел перед знаком процента: в русском он есть, в английском — нет, как в вебе.
    /// </summary>
    private static string PercentSuffix => Loc.Locale == Locale.En ? "%" : " %";
}
