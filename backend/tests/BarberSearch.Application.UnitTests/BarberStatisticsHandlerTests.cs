using System.Globalization;
using BarberSearch.Application.BarberStatistics;
using BarberSearch.Application.BarberStatistics.GetBarberStatistics;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.BarberStatistics;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.BarberProfiles;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Обработчик статистики мастера: проверка периода и салона, предыдущий период, честные
/// <c>null</c> при нулевых знаменателях, плотный ряд, ISO-недели, дни недели, хвост
/// «Остальные», округления и переходы на летнее время.
/// </summary>
/// <remarks>
/// SQL-агрегаты проверяются интеграционным тестом: здесь репозиторий подменён сырыми
/// числами, поэтому тест видит только решения обработчика и не зависит от базы.
/// Профиль мастера с салоном кладётся в существующий
/// <see cref="FakeBarberProfileRepository"/>: его <c>HasSalonAsync</c> идёт по загруженному
/// агрегату, поэтому без привязки салона проверка <c>salonId</c> не прошла бы.
/// </remarks>
public class BarberStatisticsHandlerTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 11, 8, 9, 30, 0, TimeSpan.Zero);

    private static readonly Guid OwnerId = Guid.CreateVersion7();
    private static readonly Guid SalonId = Guid.CreateVersion7();
    private static readonly BarberProfile StoredProfile = CreateProfile();
    private static readonly Guid BarberProfileId = StoredProfile.Id;

    private static readonly int[] ExpectedServiceVisits = [3, 5, 1, 4, 2];

    private static readonly decimal[] ExpectedServiceTurnovers =
        [300m, 500m, 100m, 400m, 200m];

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "2026-11-08")]
    [InlineData("2026-13-01", "2026-11-08")]
    [InlineData("01.11.2026", "2026-11-08")]
    [InlineData("2026-11-08", "2026-11-01")]
    [InlineData("2026-01-01", "2027-01-02")]
    public async Task Handle_RejectsMissingMalformedReversedOrTooLongPeriod(
        string? from,
        string? to)
    {
        var repository = new FakeBarberStatisticsRepository();
        var profiles = CreateProfiles();

        var result = await HandleAsync(repository, from, to, profiles: profiles);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.BarberStatistics.PeriodInvalid, error.Code);
        Assert.Equal("from", error.InvalidField);
        Assert.Null(repository.LastFilters);
    }

    [Fact]
    public async Task Handle_AcceptsPeriodOfExactlyMaximumLength()
    {
        var repository = new FakeBarberStatisticsRepository();

        var result = await HandleAsync(repository, "2026-01-01", "2027-01-01");

        Assert.True(result.IsSuccess);
        var filters = Assert.IsType<BarberStatisticsFilters>(repository.LastFilters);
        Assert.Equal(366, filters.Days);
        Assert.Equal(366, result.Value.Period.Days);
    }

    [Fact]
    public async Task Handle_WithoutBarberProfileClaim_ReturnsForbidden()
    {
        var repository = new FakeBarberStatisticsRepository();
        var profiles = CreateProfiles();

        // Роль Barber есть, но claim'а barber_profile_id нет: 403 auth.forbidden.
        var result = await HandleAsync(
            repository,
            "2026-10-10",
            "2026-11-08",
            profiles: profiles,
            currentUser: new FakeCurrentUser(OwnerId, barberProfileId: null));

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Auth.Forbidden, result.Error.Errors[0].Code);
        Assert.Null(repository.LastFilters);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-4000-8000-000000000001")]
    public async Task Handle_RejectsMalformedOrForeignSalon(string salonId)
    {
        var repository = new FakeBarberStatisticsRepository();
        var profiles = CreateProfiles();

        var result = await HandleAsync(
            repository,
            "2026-10-10",
            "2026-11-08",
            salonId: salonId,
            profiles: profiles);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.BarberStatistics.SalonInvalid, error.Code);
        Assert.Equal("salonId", error.InvalidField);
        Assert.Null(repository.LastFilters);
    }

    [Fact]
    public async Task Handle_WithInvalidPeriodAndSalon_ReportsPeriodFirst()
    {
        var repository = new FakeBarberStatisticsRepository();
        var profiles = CreateProfiles();

        var result = await HandleAsync(
            repository,
            "2026-13-01",
            "2026-11-08",
            salonId: "not-a-guid",
            profiles: profiles);

        Assert.True(result.IsFailure);
        Assert.Equal(
            ApiErrorCodes.BarberStatistics.PeriodInvalid,
            result.Error.Errors[0].Code);
        Assert.Null(repository.LastFilters);
    }

    [Fact]
    public async Task Handle_PassesTheLinkedSalonAndProfileToTheRepository()
    {
        var repository = new FakeBarberStatisticsRepository();

        var result = await HandleAsync(
            repository,
            "2026-10-10",
            "2026-11-08",
            salonId: SalonId.ToString());

        Assert.True(result.IsSuccess);
        var filters = Assert.IsType<BarberStatisticsFilters>(repository.LastFilters);
        Assert.Equal(BarberProfileId, filters.BarberProfileId);
        Assert.Equal<Guid?>(SalonId, filters.SalonId);
    }

    [Fact]
    public async Task Handle_PassesDaysPreviousPeriodAndNowToTheRepository()
    {
        var repository = new FakeBarberStatisticsRepository();

        var result = await HandleAsync(
            repository,
            "2026-10-10",
            "2026-11-08",
            compare: true);

        Assert.True(result.IsSuccess);

        var filters = Assert.IsType<BarberStatisticsFilters>(repository.LastFilters);
        Assert.Equal(new DateOnly(2026, 10, 10), filters.From);
        Assert.Equal(new DateOnly(2026, 11, 8), filters.To);
        Assert.Equal(30, filters.Days);
        Assert.Equal(new DateOnly(2026, 9, 10), filters.PreviousFrom);
        Assert.Equal(new DateOnly(2026, 10, 9), filters.PreviousTo);
        Assert.Equal(Now, filters.Now);
        Assert.True(filters.Compare);

        Assert.Equal(30, result.Value.Period.Days);
        Assert.Equal("UTC", result.Value.Period.TimeZone);
        Assert.Equal(
            new BarberStatisticsPeriodRangeResponse(
                new DateOnly(2026, 9, 10),
                new DateOnly(2026, 10, 9)),
            result.Value.Period.Previous);
        Assert.Equal(Now, result.Value.GeneratedAt);
        Assert.NotNull(result.Value.Overview.Previous);
        Assert.NotNull(result.Value.Clients.Previous);
    }

    [Fact]
    public async Task Handle_WithoutCompare_HidesAllThreePreviousSections()
    {
        var repository = new FakeBarberStatisticsRepository
        {
            Snapshot = Snapshot() with
            {
                Counters = Counters(
                    visits: 10,
                    turnover: 1000m,
                    bookingsCreated: 12,
                    cancellations: 1,
                    noShowCount: 1,
                    noShowSample: 11,
                    previousVisits: 8,
                    previousTurnover: 800m,
                    previousBookingsCreated: 9,
                    previousCancellations: 2,
                    previousNoShowCount: 2,
                    previousNoShowSample: 10),
                Clients = Clients(5, 2, 3, 1, 4, 1, 3, 1)
            }
        };

        var result = await HandleAsync(repository, "2026-10-10", "2026-11-08");

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Period.Previous);
        Assert.Null(result.Value.Overview.Previous);
        Assert.Null(result.Value.Clients.Previous);
        Assert.Equal(10, result.Value.Overview.Visits);
        Assert.Equal(1000m, result.Value.Overview.Turnover);
        Assert.Equal(5, result.Value.Clients.WithVisit);
    }

    [Fact]
    public async Task Handle_EmptyPeriod_ReturnsNullsAndDenseZeroSeries()
    {
        var repository = new FakeBarberStatisticsRepository();

        var result = await HandleAsync(repository, "2026-10-10", "2026-11-08");

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Overview.Visits);
        Assert.Equal(0m, result.Value.Overview.Turnover);
        Assert.Null(result.Value.Overview.AverageCheck);
        Assert.Equal(0, result.Value.Overview.NoShow.Count);
        Assert.Equal(0, result.Value.Overview.NoShow.Sample);
        Assert.Null(result.Value.Overview.NoShow.Rate);
        Assert.Null(result.Value.Clients.ReturnRate);
        Assert.Null(result.Value.Quality.Rating);

        Assert.Equal("day", result.Value.Series.Granularity);
        Assert.Equal(30, result.Value.Series.Points.Count);
        Assert.Equal(new DateOnly(2026, 10, 10), result.Value.Series.Points[0].Date);
        Assert.Equal(new DateOnly(2026, 11, 8), result.Value.Series.Points[^1].Date);
        Assert.All(result.Value.Series.Points, point =>
        {
            Assert.Equal(0, point.Created);
            Assert.Equal(0, point.Completed);
        });

        Assert.Empty(result.Value.Services.Rows);
        Assert.Null(result.Value.Services.Other);
        Assert.Empty(result.Value.Salons);
        Assert.Equal(7, result.Value.Weekdays.Count);
        Assert.All(result.Value.Weekdays, weekday => Assert.Equal(0, weekday.Visits));
        Assert.Equal(0, result.Value.Attention.UnclosedVisits);
        Assert.Null(result.Value.Attention.OldestStartAt);
    }

    [Fact]
    public async Task Handle_SingleDayPeriod_CountsOccurrencesOnlyForThatWeekday()
    {
        var repository = new FakeBarberStatisticsRepository
        {
            Snapshot = Snapshot() with
            {
                Counters = Counters(visits: 3, turnover: 300m),
                Weekdays = [new BarberStatisticsWeekdayBucket(1, 3)]
            }
        };

        var result = await HandleAsync(repository, "2026-11-02", "2026-11-02");

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Period.Days);
        Assert.Equal("day", result.Value.Series.Granularity);
        Assert.Single(result.Value.Series.Points);
        Assert.Equal(7, result.Value.Weekdays.Count);

        var monday = result.Value.Weekdays[0];
        Assert.Equal(1, monday.Weekday);
        Assert.Equal(3, monday.Visits);
        Assert.Equal(1, monday.Occurrences);
        Assert.Equal(3m, monday.Average);

        // Остальные шесть дней недели в период не попали: occurrences = 0, average = null.
        var otherDays = result.Value.Weekdays.Skip(1).ToList();
        Assert.Equal(6, otherDays.Count);
        Assert.All(otherDays, weekday =>
        {
            Assert.Equal(0, weekday.Occurrences);
            Assert.Equal(0, weekday.Visits);
            Assert.Null(weekday.Average);
        });
    }

    [Fact]
    public async Task Handle_RoundsAverageCheckRatesAndWeekdayAverages()
    {
        var repository = new FakeBarberStatisticsRepository
        {
            Snapshot = Snapshot() with
            {
                // 8697.885 / 7 = 1242.555; 211 / 2000 = 0.1055; 7 / 3 = 2.3333…
                Counters = Counters(
                    visits: 7,
                    turnover: 8697.885m,
                    noShowCount: 211,
                    noShowSample: 2000),
                Clients = Clients(2000, 1789, 211, 0),
                Weekdays = [new BarberStatisticsWeekdayBucket(1, 7)],
                Quality = new BarberStatisticsQuality(4.7234m, 3, 2, 1)
            }
        };

        // 21 день — ровно три понедельника, поэтому average понедельника 7 / 3.
        var result = await HandleAsync(repository, "2026-10-10", "2026-10-30");

        Assert.True(result.IsSuccess);
        Assert.Equal(1242.56m, result.Value.Overview.AverageCheck);
        Assert.Equal(0.106m, result.Value.Overview.NoShow.Rate);
        Assert.Equal(0.106m, result.Value.Clients.ReturnRate);
        Assert.Equal(2.33m, result.Value.Weekdays[0].Average);
        Assert.Equal(4.72m, result.Value.Quality.Rating);
    }

    [Fact]
    public async Task Handle_KeepsDailySeriesForNinetyTwoDays()
    {
        var repository = new FakeBarberStatisticsRepository();
        var from = new DateOnly(2026, 1, 1);
        var to = new DateOnly(2026, 4, 2);

        var result = await HandleAsync(repository, "2026-01-01", "2026-04-02");

        Assert.True(result.IsSuccess);
        Assert.Equal("day", result.Value.Series.Granularity);
        Assert.Equal(92, result.Value.Series.Points.Count);
        Assert.Equal(from, result.Value.Series.Points[0].Date);
        Assert.Equal(to, result.Value.Series.Points[^1].Date);
    }

    [Fact]
    public async Task Handle_SwitchesToIsoWeeksAfterNinetyTwoDays()
    {
        var repository = new FakeBarberStatisticsRepository
        {
            Snapshot = Snapshot() with
            {
                Series =
                [
                    new BarberStatisticsSeriesBucket(new DateOnly(2026, 1, 1), 2, 1),
                    new BarberStatisticsSeriesBucket(new DateOnly(2026, 1, 2), 3, 4)
                ]
            }
        };
        var from = new DateOnly(2026, 1, 1);
        var to = new DateOnly(2026, 4, 3);

        var result = await HandleAsync(repository, "2026-01-01", "2026-04-03");

        Assert.True(result.IsSuccess);
        Assert.Equal("week", result.Value.Series.Granularity);

        // Длину задаёт только формула §5.5: перебираем понедельники DateOnly-циклом,
        // а не хардкодим 53/54.
        var expectedWeeks = new List<DateOnly>();

        for (var week = StartOfIsoWeek(from); week <= to; week = week.AddDays(7))
        {
            expectedWeeks.Add(week);
        }

        var points = result.Value.Series.Points;
        Assert.Equal(expectedWeeks, points.Select(point => point.Date));
        Assert.Equal(StartOfIsoWeek(from), points[0].Date);
        Assert.True(points[0].Date <= from);
        Assert.Equal(StartOfIsoWeek(to), points[^1].Date);
        Assert.True(points[^1].Date <= to);
        Assert.All(points, point => Assert.Equal(DayOfWeek.Monday, point.Date.DayOfWeek));

        // Неполная первая неделя складывает только дни периода: оба бакета попали в неё.
        Assert.Equal(5, points[0].Created);
        Assert.Equal(5, points[0].Completed);
        Assert.All(points.Skip(1), point =>
        {
            Assert.Equal(0, point.Created);
            Assert.Equal(0, point.Completed);
        });
    }

    [Fact]
    public async Task Handle_Services_PreservesSqlOrderAndComputesOther()
    {
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.CreateVersion7()).ToList();
        var repository = new FakeBarberStatisticsRepository
        {
            Snapshot = Snapshot() with
            {
                Counters = Counters(visits: 20, turnover: 2000m),
                Services =
                [
                    new BarberStatisticsServiceRow(ids[0], "Третья", 3, 300m),
                    new BarberStatisticsServiceRow(ids[1], "Пятая", 5, 500m),
                    new BarberStatisticsServiceRow(ids[2], "Первая", 1, 100m),
                    new BarberStatisticsServiceRow(ids[3], "Четвёртая", 4, 400m),
                    new BarberStatisticsServiceRow(ids[4], "Вторая", 2, 200m)
                ]
            }
        };

        var result = await HandleAsync(repository, "2026-10-10", "2026-11-08");

        Assert.True(result.IsSuccess);

        var rows = result.Value.Services.Rows;
        Assert.Equal(5, rows.Count);
        Assert.Equal(ids, rows.Select(row => row.BarberServiceId));
        Assert.Equal(ExpectedServiceVisits, rows.Select(row => row.Visits));
        Assert.Equal(ExpectedServiceTurnovers, rows.Select(row => row.Turnover));

        var other = Assert.IsType<BarberStatisticsServiceOtherResponse>(
            result.Value.Services.Other);
        Assert.Equal(5, other.Visits);
        Assert.Equal(500m, other.Turnover);
    }

    [Fact]
    public async Task Handle_Services_WithFullCoverage_ReturnsNullOther()
    {
        var serviceId = Guid.CreateVersion7();
        var repository = new FakeBarberStatisticsRepository
        {
            Snapshot = Snapshot() with
            {
                Counters = Counters(visits: 5, turnover: 500m),
                Services = [new BarberStatisticsServiceRow(serviceId, "Стрижка", 5, 500m)]
            }
        };

        var result = await HandleAsync(repository, "2026-10-10", "2026-11-08");

        Assert.True(result.IsSuccess);
        var row = Assert.Single(result.Value.Services.Rows);
        Assert.Equal(serviceId, row.BarberServiceId);
        Assert.Null(result.Value.Services.Other);
    }

    [Theory]
    [InlineData(2026, 3, 29)]
    [InlineData(2026, 10, 25)]
    public async Task Handle_DstDays_KeepOneLocalDay(int year, int month, int day)
    {
        var date = new DateOnly(year, month, day);
        var repository = new FakeBarberStatisticsRepository
        {
            Snapshot = Snapshot() with
            {
                TimeZoneId = "Europe/Berlin",
                Counters = Counters(visits: 1, turnover: 100m),
                Series = [new BarberStatisticsSeriesBucket(date, 1, 1)],
                Weekdays = [new BarberStatisticsWeekdayBucket(7, 1)]
            }
        };
        var dayText = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var result = await HandleAsync(repository, dayText, dayText);

        Assert.True(result.IsSuccess);
        Assert.Equal("Europe/Berlin", result.Value.Period.TimeZone);
        Assert.Equal(date, result.Value.Period.From);
        Assert.Equal(date, result.Value.Period.To);
        Assert.Equal(1, result.Value.Period.Days);

        // Переход на летнее время не превращает календарный день в 23/25-часовое окно.
        Assert.Equal("day", result.Value.Series.Granularity);
        var point = Assert.Single(result.Value.Series.Points);
        Assert.Equal(date, point.Date);
        Assert.Equal(1, point.Created);
        Assert.Equal(1, point.Completed);

        Assert.Equal(7, result.Value.Weekdays.Count);
        var sunday = Assert.Single(
            result.Value.Weekdays,
            weekday => weekday.Occurrences == 1);
        Assert.Equal(7, sunday.Weekday);
        Assert.Equal(1, sunday.Visits);
        Assert.Equal(1m, sunday.Average);
        Assert.All(
            result.Value.Weekdays.Where(weekday => weekday.Occurrences == 0),
            weekday =>
            {
                Assert.Equal(0, weekday.Visits);
                Assert.Null(weekday.Average);
            });
    }

    private static Task<Result<BarberStatisticsResponse, Failure>> HandleAsync(
        FakeBarberStatisticsRepository repository,
        string? from,
        string? to,
        bool compare = false,
        string? salonId = null,
        FakeBarberProfileRepository? profiles = null,
        FakeCurrentUser? currentUser = null)
    {
        var handler = new GetBarberStatisticsHandler(
            repository,
            profiles ?? CreateProfiles(),
            currentUser ?? new FakeCurrentUser(OwnerId, barberProfileId: BarberProfileId),
            new FakeTimeProvider(Now));

        return handler.Handle(
            new GetBarberStatisticsQuery(from, to, compare, salonId),
            CancellationToken.None);
    }

    /// <summary>
    /// Профиль мастера с привязанным салоном: <c>HasSalonAsync</c> фейка проверяет
    /// загруженный агрегат, поэтому успешная проверка <c>salonId</c> требует привязки.
    /// Идентификатор профиля генерирует домен, поэтому claim берётся из него же.
    /// </summary>
    private static BarberProfile CreateProfile()
    {
        var profile = BarberProfile.Create(
            OwnerId,
            "Master Barber",
            5,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null).Value;

        profile.AddSalon(SalonId, isPrimary: true);

        return profile;
    }

    private static FakeBarberProfileRepository CreateProfiles()
    {
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(StoredProfile);

        return profiles;
    }

    private static BarberStatisticsSnapshot Snapshot()
        => new(
            "UTC",
            Counters(),
            [],
            Clients(),
            [],
            [],
            [],
            new BarberStatisticsQuality(null, 0, 0, 0),
            new BarberStatisticsAttention(0, null));

    private static BarberStatisticsCounters Counters(
        int visits = 0,
        decimal turnover = 0m,
        int bookingsCreated = 0,
        int cancellations = 0,
        int noShowCount = 0,
        int noShowSample = 0,
        int previousVisits = 0,
        decimal previousTurnover = 0m,
        int previousBookingsCreated = 0,
        int previousCancellations = 0,
        int previousNoShowCount = 0,
        int previousNoShowSample = 0)
        => new(
            visits,
            turnover,
            bookingsCreated,
            cancellations,
            noShowCount,
            noShowSample,
            previousVisits,
            previousTurnover,
            previousBookingsCreated,
            previousCancellations,
            previousNoShowCount,
            previousNoShowSample);

    private static BarberStatisticsClients Clients(
        int withVisit = 0,
        int newClients = 0,
        int returning = 0,
        int guestVisits = 0,
        int previousWithVisit = 0,
        int previousNew = 0,
        int previousReturning = 0,
        int previousGuestVisits = 0)
        => new(
            withVisit,
            newClients,
            returning,
            guestVisits,
            previousWithVisit,
            previousNew,
            previousReturning,
            previousGuestVisits);

    private static DateOnly StartOfIsoWeek(DateOnly date)
        => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    private sealed class FakeBarberStatisticsRepository : IBarberStatisticsRepository
    {
        public BarberStatisticsSnapshot Snapshot { get; set; } =
            BarberStatisticsHandlerTests.Snapshot();

        public BarberStatisticsFilters? LastFilters { get; private set; }

        public Task<BarberStatisticsSnapshot> ReadAsync(
            BarberStatisticsFilters filters,
            CancellationToken cancellationToken)
        {
            LastFilters = filters;

            return Task.FromResult(Snapshot);
        }
    }
}
