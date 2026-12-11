using System.Globalization;
using BarberSearch.Application.Abstractions;
using BarberSearch.Application.BarberProfiles;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.BarberStatistics;
using BarberSearch.Contracts.Common;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.BarberStatistics.GetBarberStatistics;

/// <summary>
/// Обработчик статистики мастера: проверка параметров, чтение агрегатов и сборка контракта.
/// </summary>
/// <remarks>
/// <para>
/// Доступ проверяет контроллер политикой <c>BarberOnly</c>: клиента и администратора
/// отсекает middleware. Здесь закрывается случай «роль есть, профиль не привязан» —
/// <c>403 auth.forbidden</c>. Профиль берётся из claim'а <c>barber_profile_id</c>, поэтому
/// параметра с идентификатором профиля нет и чужую статистику запросить нечем.
/// </para>
/// <para>
/// Период — локальные календарные дни салона, обе границы включены, максимум 366 дней.
/// Сначала проверяется период, затем <c>salonId</c>: при двух ошибках ответ несёт
/// <c>barber.statistics.period</c>.
/// </para>
/// <para>
/// Обработчик не решает, что скрыть при <c>compare=false</c>, — это делает маппинг: SQL
/// всегда считает предыдущий период, а <c>Map</c> кладёт <c>null</c> в три секции.
/// «Сейчас» берётся только из <see cref="TimeProvider"/>: от него зависят
/// <c>generatedAt</c> и снимок «Требуют внимания».
/// </para>
/// <para>
/// Нулевой знаменатель даёт <c>null</c>, а не <c>0</c>: средний чек и доли без базы
/// неизвестны. Ряд плотный — обработчик добавляет пропущенные дни и недели нулями,
/// чтобы клиент не додумывал данные.
/// </para>
/// </remarks>
public sealed class GetBarberStatisticsHandler
    : IQueryHandler<BarberStatisticsResponse, GetBarberStatisticsQuery>
{
    private const string DATE_FORMAT = "yyyy-MM-dd";
    private const string CURRENCY = "RUB";
    private const int DAY_GRANULARITY_MAX_DAYS = 92;
    private const int WEEKDAYS_COUNT = 7;

    private readonly IBarberStatisticsRepository _statistics;
    private readonly IBarberProfileRepository _profiles;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;

    public GetBarberStatisticsHandler(
        IBarberStatisticsRepository statistics,
        IBarberProfileRepository profiles,
        ICurrentUser currentUser,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _statistics = statistics;
        _profiles = profiles;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Проверяет период и салон, читает агрегаты и собирает ответ.
    /// </summary>
    public async Task<Result<BarberStatisticsResponse, Failure>> Handle(
        GetBarberStatisticsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (!_currentUser.TryGetBarberProfileId(out var barberProfileId))
        {
            return new Failure(Error.Forbidden(
                ApiErrorCodes.Auth.Forbidden,
                "The current user has no barber profile linked to the account."));
        }

        if (!TryParseDay(query.From, out var from)
            || !TryParseDay(query.To, out var to))
        {
            return PeriodInvalid();
        }

        if (from > to)
        {
            return PeriodInvalid();
        }

        var days = to.DayNumber - from.DayNumber + 1;

        if (days > BarberStatisticsFilters.MAX_DAYS)
        {
            return PeriodInvalid();
        }

        Guid? salonId = null;

        if (!string.IsNullOrWhiteSpace(query.SalonId))
        {
            if (!Guid.TryParse(query.SalonId, out var parsedSalonId))
            {
                return SalonInvalid();
            }

            var worksAtSalon = await _profiles.HasSalonAsync(
                barberProfileId,
                parsedSalonId,
                cancellationToken);
            if (worksAtSalon.IsFailure)
            {
                // Ошибку репозитория пробрасываем как есть: выдавать сбой чтения за «чужой
                // салон» нельзя — это скрыло бы 500 под 400.
                return worksAtSalon.Error;
            }

            if (!worksAtSalon.Value)
            {
                return SalonInvalid();
            }

            salonId = parsedSalonId;
        }

        var filters = new BarberStatisticsFilters(
            barberProfileId,
            salonId,
            from,
            to,
            query.Compare,
            _timeProvider.GetUtcNow());

        var snapshot = await _statistics.ReadAsync(filters, cancellationToken);

        return Map(query.Compare, filters, snapshot);
    }

    /// <summary>
    /// Собирает контракт из сырых агрегатов: доли, округления, плотный ряд, дни недели,
    /// хвост «Остальные» и пояс салона. Ничего не читает и не решает, что скрыть, кроме
    /// <c>compare=false</c>.
    /// </summary>
    private static BarberStatisticsResponse Map(
        bool compare,
        BarberStatisticsFilters filters,
        BarberStatisticsSnapshot snapshot)
    {
        var timeZone = ResolveTimeZone(snapshot.TimeZoneId);
        var counters = snapshot.Counters;
        var clients = snapshot.Clients;
        var quality = snapshot.Quality;
        var attention = snapshot.Attention;

        var overview = new BarberStatisticsOverviewResponse(
            counters.Visits,
            counters.Turnover,
            Average(counters.Turnover, counters.Visits),
            counters.BookingsCreated,
            counters.Cancellations,
            NoShow(counters.NoShowCount, counters.NoShowSample),
            compare
                ? new BarberStatisticsOverviewValuesResponse(
                    counters.PreviousVisits,
                    counters.PreviousTurnover,
                    Average(counters.PreviousTurnover, counters.PreviousVisits),
                    counters.PreviousBookingsCreated,
                    counters.PreviousCancellations,
                    NoShow(
                        counters.PreviousNoShowCount,
                        counters.PreviousNoShowSample))
                : null);

        // Хвост услуг: итоги периода минус строки топа. Math.Max — защита от гонки чтений,
        // а не источник чисел; при нулевых визитах остатка нет и объект не отдаётся.
        var otherVisits = Math.Max(
            0,
            counters.Visits - snapshot.Services.Sum(row => row.Visits));
        var otherTurnover = Math.Max(
            0m,
            counters.Turnover - snapshot.Services.Sum(row => row.Turnover));

        return new BarberStatisticsResponse(
            new BarberStatisticsPeriodResponse(
                filters.From,
                filters.To,
                filters.Days,
                snapshot.TimeZoneId,
                compare
                    ? new BarberStatisticsPeriodRangeResponse(
                        filters.PreviousFrom,
                        filters.PreviousTo)
                    : null),
            TimeZoneInfo.ConvertTime(filters.Now, timeZone),
            CURRENCY,
            overview,
            BuildSeries(filters, snapshot.Series),
            BuildWeekdays(filters, snapshot.Weekdays),
            new BarberStatisticsClientsResponse(
                clients.WithVisit,
                clients.New,
                clients.Returning,
                clients.GuestVisits,
                Ratio(clients.Returning, clients.WithVisit, 3),
                compare
                    ? new BarberStatisticsClientsValuesResponse(
                        clients.PreviousWithVisit,
                        clients.PreviousNew,
                        clients.PreviousReturning,
                        clients.PreviousGuestVisits,
                        Ratio(
                            clients.PreviousReturning,
                            clients.PreviousWithVisit,
                            3))
                    : null),
            new BarberStatisticsServicesResponse(
                snapshot.Services
                    .Select(row => new BarberStatisticsServiceRowResponse(
                        row.BarberServiceId,
                        row.Name,
                        row.Visits,
                        row.Turnover))
                    .ToList(),
                otherVisits == 0
                    ? null
                    : new BarberStatisticsServiceOtherResponse(
                        otherVisits,
                        otherTurnover)),
            snapshot.Salons
                .Select(row => new BarberStatisticsSalonRowResponse(
                    row.SalonId,
                    row.Name,
                    row.Visits,
                    row.Turnover))
                .ToList(),
            new BarberStatisticsQualityResponse(
                Round(quality.Rating, 2),
                quality.ReviewsCount,
                quality.NewReviews,
                quality.PendingReviews),
            new BarberStatisticsAttentionResponse(
                attention.UnclosedVisits,
                attention.OldestStartAt is { } oldest
                    ? TimeZoneInfo.ConvertTime(oldest, timeZone)
                    : null));
    }

    /// <summary>
    /// Плотный ряд: каждый день периода при длине до 92 дней включительно, иначе каждый
    /// понедельник ISO-недели, пересекающей период. Недельный бакет складывает разреженные
    /// дни своей недели, попавшие в период; неполная первая неделя считается только
    /// по дням периода, поэтому её точка может быть раньше <c>from</c>.
    /// </summary>
    private static BarberStatisticsSeriesResponse BuildSeries(
        BarberStatisticsFilters filters,
        IReadOnlyList<BarberStatisticsSeriesBucket> buckets)
    {
        var byDate = buckets.ToDictionary(bucket => bucket.Date);
        var points = new List<BarberStatisticsSeriesPointResponse>();

        if (filters.Days <= DAY_GRANULARITY_MAX_DAYS)
        {
            for (var date = filters.From; date <= filters.To; date = date.AddDays(1))
            {
                var bucket = Find(byDate, date);

                points.Add(new BarberStatisticsSeriesPointResponse(
                    date,
                    bucket.Created,
                    bucket.Completed));
            }

            return new BarberStatisticsSeriesResponse("day", points);
        }

        var weekStart = StartOfIsoWeek(filters.From);

        while (weekStart <= filters.To)
        {
            var firstDay = weekStart < filters.From ? filters.From : weekStart;
            var weekEnd = weekStart.AddDays(6);
            var lastDay = weekEnd > filters.To ? filters.To : weekEnd;
            var created = 0;
            var completed = 0;

            for (var date = firstDay; date <= lastDay; date = date.AddDays(1))
            {
                if (!byDate.TryGetValue(date, out var bucket))
                {
                    continue;
                }

                created += bucket.Created;
                completed += bucket.Completed;
            }

            points.Add(new BarberStatisticsSeriesPointResponse(
                weekStart,
                created,
                completed));

            weekStart = weekStart.AddDays(7);
        }

        return new BarberStatisticsSeriesResponse("week", points);
    }

    /// <summary>
    /// Ровно семь дней недели по возрастанию ISO-номера. <c>occurrences</c> считается
    /// арифметикой <see cref="DateOnly"/> по периоду, а не по данным: в периоде короче
    /// недели у части дней оно нулевое, и <c>average</c> тогда <c>null</c>.
    /// </summary>
    private static List<BarberStatisticsWeekdayResponse> BuildWeekdays(
        BarberStatisticsFilters filters,
        IReadOnlyList<BarberStatisticsWeekdayBucket> buckets)
    {
        var occurrences = new int[WEEKDAYS_COUNT];

        for (var date = filters.From; date <= filters.To; date = date.AddDays(1))
        {
            occurrences[IsoWeekday(date) - 1]++;
        }

        var visitsByWeekday = buckets.ToDictionary(
            bucket => bucket.Weekday,
            bucket => bucket.Visits);
        var weekdays = new List<BarberStatisticsWeekdayResponse>(WEEKDAYS_COUNT);

        for (var weekday = 1; weekday <= WEEKDAYS_COUNT; weekday++)
        {
            var visits = visitsByWeekday.TryGetValue(weekday, out var value) ? value : 0;
            var occurred = occurrences[weekday - 1];

            weekdays.Add(new BarberStatisticsWeekdayResponse(
                weekday,
                visits,
                occurred,
                occurred == 0 ? null : Ratio(visits, occurred, 2)));
        }

        return weekdays;
    }

    private static BarberStatisticsSeriesBucket Find(
        Dictionary<DateOnly, BarberStatisticsSeriesBucket> byDate,
        DateOnly date)
        => byDate.TryGetValue(date, out var bucket)
            ? bucket
            : new BarberStatisticsSeriesBucket(date, 0, 0);

    /// <summary>Понедельник ISO-недели, в которую попадает дата.</summary>
    private static DateOnly StartOfIsoWeek(DateOnly date)
        => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    /// <summary>Номер дня недели по ISO: <c>1</c> — понедельник, <c>7</c> — воскресенье.</summary>
    private static int IsoWeekday(DateOnly date) => ((int)date.DayOfWeek + 6) % 7 + 1;

    /// <summary>
    /// Пояс салона, разрешённый репозиторием. Неразрешимый пояс сводится к <c>UTC</c>:
    /// конвертация моментов не должна падать из-за строки в легаси-данных.
    /// </summary>
    private static TimeZoneInfo ResolveTimeZone(string timeZoneId)
        => SalonTimeZone.TryResolve(timeZoneId, out var timeZone)
            ? timeZone
            : TimeZoneInfo.Utc;

    private static BarberStatisticsNoShowResponse NoShow(int count, int sample)
        => new(count, sample, Ratio(count, sample, 3));

    /// <summary>
    /// Доля с честным <c>null</c> при нулевом знаменателе. Знаков — по величине из §5.12:
    /// три у долей, два у средних.
    /// </summary>
    private static decimal? Ratio(int numerator, int denominator, int digits)
        => denominator == 0
            ? null
            : decimal.Round(
                (decimal)numerator / denominator,
                digits,
                MidpointRounding.AwayFromZero);

    /// <summary>Средний чек: <c>null</c> при нулевом числе визитов, два знака.</summary>
    private static decimal? Average(decimal turnover, int count)
        => count == 0
            ? null
            : decimal.Round(
                turnover / count,
                2,
                MidpointRounding.AwayFromZero);

    private static decimal? Round(decimal? value, int digits)
        => value is { } number
            ? decimal.Round(number, digits, MidpointRounding.AwayFromZero)
            : null;

    /// <summary>
    /// Разбирает дату периода: пустая строка, другой формат и лишние символы — ошибка.
    /// </summary>
    private static bool TryParseDay(string? value, out DateOnly day)
    {
        day = default;

        return !string.IsNullOrWhiteSpace(value)
            && DateOnly.TryParseExact(
                value.Trim(),
                DATE_FORMAT,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out day);
    }

    private static Failure PeriodInvalid()
        => new(Error.Validation(
            ApiErrorCodes.BarberStatistics.PeriodInvalid,
            "Period must use the yyyy-MM-dd format, the start must not be after the end "
            + $"and it must not exceed {BarberStatisticsFilters.MAX_DAYS} days.",
            "from"));

    private static Failure SalonInvalid()
        => new(Error.Validation(
            ApiErrorCodes.BarberStatistics.SalonInvalid,
            "Salon must be one of the salons the current barber works in.",
            "salonId"));
}
