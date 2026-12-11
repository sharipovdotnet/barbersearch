using System.Net;
using System.Text;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки текстов экрана «Статистика»: период, деньги, числа, доли, дельты и счётчики.
/// </summary>
/// <remarks>
/// <para>
/// Строки сверяются дословно с вебом (<c>frontend/src/lib/format.ts</c>): одна копия текста
/// на два клиента. Русская типографика ставит неразрывный пробел (U+00A0) между разрядами и
/// перед знаком рубля, а английская — нет пробела перед процентом, поэтому ожидания записаны
/// с явным экранированием, а не «похожей» строкой.
/// </para>
/// <para>
/// Дельта проверяется на границах: рост, падение, ноль, отсутствующая база и процентные
/// пункты. Ошибка в знаке или в базе видна мастеру сразу, а тест ловит её без разметки.
/// </para>
/// </remarks>
public sealed class BarberStatisticsTextTests
{
    [Fact]
    public void PeriodLabel_SameMonth_ReturnsDayRangeWithMonthAndYear() =>
        Assert.Equal(
            "1–30 ноября 2026",
            BarberStatisticsText.PeriodLabel(
                new DateOnly(2026, 11, 1),
                new DateOnly(2026, 11, 30)));

    [Fact]
    public void PeriodLabel_DifferentMonths_ReturnsBothDatesAndOneYear()
    {
        // Год общий, поэтому печатается один раз: «1 октября — 30 ноября 2026».
        Assert.Equal(
            "1 октября — 30 ноября 2026",
            BarberStatisticsText.PeriodLabel(
                new DateOnly(2026, 10, 1),
                new DateOnly(2026, 11, 30)));
    }

    [Fact]
    public void PeriodLabel_DifferentYears_ReturnsYearOfEachDate()
    {
        // Без года у начала «1 октября — 30 ноября 2026» прочиталось бы как один год.
        Assert.Equal(
            "1 октября 2025 — 30 ноября 2026",
            BarberStatisticsText.PeriodLabel(
                new DateOnly(2025, 10, 1),
                new DateOnly(2026, 11, 30)));
    }

    [Fact]
    public void PeriodLabel_SingleDay_ReturnsOneDate()
    {
        // Свой период из одного дня — не «15–15 ноября».
        Assert.Equal(
            "15 ноября 2026",
            BarberStatisticsText.PeriodLabel(
                new DateOnly(2026, 11, 15),
                new DateOnly(2026, 11, 15)));
    }

    [Fact]
    public void Money_Turnover_ReturnsPriceWithRubleSign()
    {
        // Неразрывные пробелы — те же, что у прайса и плиток кабинета.
        Assert.Equal("58\u00A0400\u00A0₽", BarberStatisticsText.Money(58400m));
        Assert.Equal("1\u00A0243\u00A0₽", BarberStatisticsText.Money(1243m));
    }

    [Fact]
    public void Number_Thousands_ReturnsGroupedDigits()
    {
        Assert.Equal("58\u00A0400", BarberStatisticsText.Number(58400));
        Assert.Equal("47", BarberStatisticsText.Number(47));
    }

    [Theory]
    [InlineData(0.634, "63 %")]
    [InlineData(0.06, "6 %")]
    [InlineData(1, "100 %")]
    [InlineData(0, "0 %")]
    public void Percent_Rate_ReturnsWholePercent(decimal rate, string expected) =>
        Assert.Equal(expected, BarberStatisticsText.Percent(rate));

    [Fact]
    public void Percent_Null_ReturnsDash()
    {
        // Ноль здесь был бы враньём: доля не посчитана.
        Assert.Equal("—", BarberStatisticsText.Percent(null));
    }

    [Fact]
    public void Delta_PercentChange_ReturnsSignedPercent()
    {
        Assert.Equal("+12 %", BarberStatisticsText.Delta(112m, 100m));
        Assert.Equal("−8 %", BarberStatisticsText.Delta(92m, 100m));
    }

    [Fact]
    public void Delta_PointsChange_ReturnsSignedPercentagePoints()
    {
        // Доли сравниваются в п.п.: процент от процента путал бы направление.
        Assert.Equal("−2 п.п.", BarberStatisticsText.Delta(0.06m, 0.08m, points: true));
        Assert.Equal("+0,8 п.п.", BarberStatisticsText.Delta(0.055m, 0.047m, points: true));
    }

    [Fact]
    public void Delta_ZeroChange_ReturnsPlusMinusZero()
    {
        // «—» здесь значило бы «сравнивать не с чем», а база есть.
        Assert.Equal("±0 %", BarberStatisticsText.Delta(100m, 100m));
    }

    [Fact]
    public void Delta_MissingOrZeroBase_ReturnsDash()
    {
        // Процент от нулевой базы не определён, поэтому сравнение не печатается:
        // отсутствующая сторона и ноль в прошлом периоде дают один и тот же прочерк.
        Assert.Equal("—", BarberStatisticsText.Delta(10m, null));
        Assert.Equal("—", BarberStatisticsText.Delta(null, 10m));
        Assert.Equal("—", BarberStatisticsText.Delta(10m, 0m));
    }

    [Fact]
    public void NoShow_SmallSample_ReturnsAbsoluteCounts()
    {
        // Восемь визитов: «3 из 8» честнее, чем «38 %».
        Assert.Equal("3 из 8", BarberStatisticsText.NoShow(3, 8, 0.375m));
    }

    [Fact]
    public void NoShow_EnoughVisits_ReturnsCountAndPercent()
    {
        Assert.Equal("3 · 6 %", BarberStatisticsText.NoShow(3, 50, 0.06m));
    }

    [Fact]
    public void Summary_CreatedAndCompleted_ReturnsOneLine()
    {
        Assert.Equal("Создано 52 · завершено 47", BarberStatisticsText.Summary(52, 47));
    }

    [Theory]
    [InlineData(21, 26000, "21 визит · 26\u00A0000\u00A0₽")]
    [InlineData(14, 18200, "14 визитов · 18\u00A0200\u00A0₽")]
    public void ServiceMeta_VisitsAndTurnover_ReturnsPluralAndMoney(
        int visits,
        decimal turnover,
        string expected)
    {
        // Форма слова — общий плюрал визитов, поэтому 21 — «визит», а 14 — «визитов».
        Assert.Equal(expected, BarberStatisticsText.ServiceMeta(visits, turnover));
    }

    [Fact]
    public void Returning_CountAndRate_ReturnsShareInParentheses()
    {
        Assert.Equal("26 (63 %)", BarberStatisticsText.Returning(26, 0.634m));
        Assert.Equal("26 (—)", BarberStatisticsText.Returning(26, null));
    }

    [Theory]
    [InlineData(1, "1 визит не закрыт")]
    [InlineData(2, "2 визита не закрыты")]
    [InlineData(5, "5 визитов не закрыты")]
    [InlineData(11, "11 визитов не закрыты")]
    [InlineData(21, "21 визит не закрыт")]
    public void Attention_Count_ReturnsRussianPluralForm(int count, string expected) =>
        Assert.Equal(expected, BarberStatisticsText.Attention(count));

    [Theory]
    [InlineData(1, "пн")]
    [InlineData(2, "вт")]
    [InlineData(3, "ср")]
    [InlineData(4, "чт")]
    [InlineData(5, "пт")]
    [InlineData(6, "сб")]
    [InlineData(7, "вс")]
    public void ShortWeekday_IsoDay_ReturnsLowercaseCaption(int iso, string expected) =>
        Assert.Equal(expected, BarberStatisticsText.ShortWeekday(iso));

    [Fact]
    public void ShortWeekday_OutOfRange_ReturnsDash() =>
        Assert.Equal("—", BarberStatisticsText.ShortWeekday(0));

    [Fact]
    public void StatisticsTexts_English_UseWebWording()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Mon", BarberStatisticsText.ShortWeekday(1));
        Assert.Equal("63%", BarberStatisticsText.Percent(0.634m));
        Assert.Equal("+12%", BarberStatisticsText.Delta(112m, 100m));
        Assert.Equal("−0.8 pp", BarberStatisticsText.Delta(0.047m, 0.055m, points: true));
        Assert.Equal("3 of 8", BarberStatisticsText.NoShow(3, 8, 0.375m));
        Assert.Equal("Created 52 · completed 47", BarberStatisticsText.Summary(52, 47));
        Assert.Equal(
            "3 visits are not closed",
            BarberStatisticsText.Attention(3));
        Assert.Equal(
            "1 October — 30 November 2026",
            BarberStatisticsText.PeriodLabel(
                new DateOnly(2026, 10, 1),
                new DateOnly(2026, 11, 30)));
    }

    [Fact]
    public void StatisticsCatalog_English_ContainsPageStrings()
    {
        using var _ = UseLocale(Locale.En);

        // Каталог — встроенный ресурс: строка, забытая в en.json, осталась бы русской на
        // английском интерфейсе, и заметить это можно было бы только на телефоне.
        Assert.Equal("Statistics", Loc.T("Статистика"));
        Assert.Equal("Turnover", Loc.T("Оборот"));
        Assert.Equal("No-shows", Loc.T("Неявки"));
        Assert.Equal("Needs attention", Loc.T("Требуют внимания"));
        Assert.Equal("How we count", Loc.T("Как считаем"));
        Assert.Equal("pp", Loc.T("п.п."));
    }

    [Fact]
    public async Task Error_PeriodCode_ReturnsPeriodHint()
    {
        using var _ = UseLocale(Locale.Ru);

        var exception = await ProblemAsync(
            HttpStatusCode.BadRequest,
            """{ "status": 400, "errorCodes": ["barber.statistics.period"] }""");

        Assert.Equal(
            "Проверьте период: максимум — 366 дней.",
            BarberStatisticsText.Error(exception, ApiFailureKind.Terminal, "Не удалось загрузить статистику."));
    }

    [Fact]
    public async Task Error_Forbidden_ReturnsBarberOnlyHint()
    {
        using var _ = UseLocale(Locale.Ru);

        var exception = await ProblemAsync(HttpStatusCode.Forbidden, """{ "status": 403 }""");

        Assert.Equal(
            "Раздел доступен только мастеру.",
            BarberStatisticsText.Error(exception, ApiFailureKind.Terminal, "Не удалось загрузить статистику."));
    }

    [Fact]
    public async Task Error_Unauthorized_ReturnsSessionExpired()
    {
        using var _ = UseLocale(Locale.Ru);

        var exception = await ProblemAsync(HttpStatusCode.Unauthorized, """{ "status": 401 }""");

        // 401 разбирает общий ReadError кабинета: текст общий для всех экранов.
        Assert.Equal(
            "Сеанс истёк. Войдите заново.",
            BarberStatisticsText.Error(exception, ApiFailureKind.Terminal, "Не удалось загрузить статистику."));
    }

    [Fact]
    public void Error_Transport_ReturnsNetworkHint()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            BarberStatisticsText.Error(
                new HttpRequestException("no network"),
                ApiFailureKind.Transport,
                "Не удалось загрузить статистику."));
    }

    [Fact]
    public async Task Error_UnknownAnswer_ReturnsFallback()
    {
        using var _ = UseLocale(Locale.Ru);

        var exception = await ProblemAsync(HttpStatusCode.BadRequest, """{ "status": 400 }""");

        Assert.Equal(
            "Не удалось загрузить статистику.",
            BarberStatisticsText.Error(exception, ApiFailureKind.Terminal, "Не удалось загрузить статистику."));
    }

    /// <summary>
    /// Собирает настоящее исключение API из ответа <c>ProblemDetails</c>: тесты не
    /// подменяют разбор ответа своим конструктором.
    /// </summary>
    /// <param name="statusCode">Код ответа.</param>
    /// <param name="problemJson">Тело <c>application/problem+json</c>.</param>
    /// <returns>Исключение с разобранными кодами.</returns>
    private static async Task<BarberSearchApiException> ProblemAsync(
        HttpStatusCode statusCode,
        string problemJson)
    {
        using var response = new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(
                problemJson,
                Encoding.UTF8,
                "application/problem+json"),
        };

        return await BarberSearchApiException.FromResponseAsync(
            response,
            CancellationToken.None);
    }

    /// <summary>
    /// Включает язык на время теста и возвращает прежний: <see cref="Loc"/> — модульный.
    /// </summary>
    /// <param name="locale">Язык теста.</param>
    /// <returns>Восстановление прежнего языка.</returns>
    private static RestoreLocale UseLocale(Locale locale)
    {
        var previous = Loc.Current;

        var localization = new CoreLocalization(
            new InMemoryLocaleStore(locale),
            initialLocale: locale);

        localization.Initialize();
        Loc.Current = localization;

        return new RestoreLocale(previous);
    }

    /// <summary>
    /// Возвращает прежний модульный перевод после теста.
    /// </summary>
    /// <param name="previous">Сервис перевода, который был до теста.</param>
    private sealed class RestoreLocale(ILocalization previous) : IDisposable
    {
        public void Dispose() => Loc.Current = previous;
    }
}
