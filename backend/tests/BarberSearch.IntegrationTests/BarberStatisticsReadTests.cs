using System.Globalization;
using System.Net;
using System.Text.Json;
using BarberSearch.Contracts.BarberStatistics;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Статистика мастера (<c>GET api/v1/barber/statistics</c>) на реальной PostgreSQL: доступ,
/// разбор периода и салона, контракт JSON, границы локальных дней салона, плотность ряда,
/// клиенты, услуги, салоны, «требуют внимания» и пустой период.
/// </summary>
/// <remarks>
/// <para>
/// Часы фиксируются <see cref="MutableTimeProvider"/> на момент старта прогона, как в
/// <see cref="AdminStatisticsReadTests"/>: «сейчас» нужно снимку «Требуют внимания» и
/// <c>generatedAt</c>, а момент берётся настоящий (с точностью до секунды), потому что
/// <see cref="BarberSearch.Web.Auth.JwtTokenIssuer"/> выдаёт access-токен от
/// <see cref="TimeProvider"/>, а проверяет его системными часами: замороженное прошлое делало
/// бы каждый аутентифицированный запрос <c>401</c>.
/// </para>
/// <para>
/// Период почти везде — ноябрь 2026: салон <c>Europe/Berlin</c> в ноябре живёт в UTC+1,
/// поэтому локальные 23:59 последнего дня — это 22:59 UTC, а полночь следующего дня — 23:00 UTC
/// того же дня. Недельный ряд проверяется на 93 днях, чтобы формула §5.5 не была захардкожена.
/// </para>
/// </remarks>
[Collection(IntegrationCollection.Name)]
public sealed class BarberStatisticsReadTests
{
    private const string ENDPOINT = "api/v1/barber/statistics";
    private const string PERIOD = "?from=2026-11-01&to=2026-11-30";

    /// <summary>
    /// «Сейчас» прогона: настоящий момент, усечённый до секунды, чтобы значения в PostgreSQL
    /// (<c>timestamptz</c> с микросекундной точностью) читались обратно без потери долей.
    /// </summary>
    private static readonly DateTimeOffset Now =
        DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private static readonly string[] ResponseNames =
    [
        "period", "generatedAt", "currency", "overview", "series", "weekdays",
        "clients", "services", "salons", "quality", "attention"
    ];

    private readonly PostgresFixture _database;

    public BarberStatisticsReadTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 120_000)]
    public async Task Anonymous_gets_401_and_non_barber_roles_get_403()
    {
        await using var app = await StartAsync();

        using (var anonymous = await app.Client.GetAsync(ENDPOINT + PERIOD))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }

        var customer = await app.CreateUserAsync(
            $"stats-access-customer-{Guid.NewGuid():N}@barbersearch.test");
        await app.AuthenticateAsync(customer.Email.Value);

        using (var asCustomer = await app.Client.GetAsync(ENDPOINT + PERIOD))
        {
            Assert.Equal(HttpStatusCode.Forbidden, asCustomer.StatusCode);
        }

        var admin = await app.CreateUserAsync(
            $"stats-access-admin-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Admin);
        await app.AuthenticateAsync(admin.Email.Value);

        using (var asAdmin = await app.Client.GetAsync(ENDPOINT + PERIOD))
        {
            Assert.Equal(HttpStatusCode.Forbidden, asAdmin.StatusCode);
        }

        // Роль Barber без привязанного профиля: политика пропускает, обработчик отвечает
        // 403 auth.forbidden, потому что claim'а barber_profile_id нет.
        var unlinked = await app.CreateUserAsync(
            $"stats-access-unlinked-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Barber);
        await app.AuthenticateAsync(unlinked.Email.Value);

        using var asUnlinked = await app.Client.GetAsync(ENDPOINT + PERIOD);
        Assert.Equal(HttpStatusCode.Forbidden, asUnlinked.StatusCode);
        Assert.Contains(
            ApiErrorCodes.Auth.Forbidden,
            await asUnlinked.Content.ReadAsStringAsync());
    }

    [Theory(Timeout = 120_000)]
    [InlineData("")]
    [InlineData("?from=2026-11-01")]
    [InlineData("?from=2020-13-01&to=2020-12-01")]
    [InlineData("?from=2026-11-30&to=2026-11-01")]
    [InlineData("?from=2026-01-01&to=2027-01-02")]
    public async Task Invalid_period_returns_400_with_the_public_code(string query)
    {
        await using var app = await StartAsync();
        var barber = await SeedLinkedBarberAsync(app, "Statistics Period Barber");
        await app.AuthenticateAsync(barber.User.Email.Value);

        using var response = await app.Client.GetAsync($"{ENDPOINT}{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        AssertNoStore(response);

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        Assert.Contains(
            ApiErrorCodes.BarberStatistics.PeriodInvalid,
            ReadErrorCodes(root));

        // FailureProblemDetails отдаёт ValidationProblemDetails: ошибка лежит под ключом
        // InvalidField ("from"), а публичный код — в errorCodes.
        var errors = root.GetProperty("errors");
        Assert.Equal(JsonValueKind.Object, errors.ValueKind);
        Assert.True(errors.TryGetProperty("from", out _));
    }

    [Fact(Timeout = 120_000)]
    public async Task Foreign_or_malformed_salon_returns_the_same_400()
    {
        await using var app = await StartAsync();
        var barber = await SeedLinkedBarberAsync(app, "Statistics Own Salon Barber");
        var foreignBarber = await SeedLinkedBarberAsync(app, "Statistics Foreign Salon Barber");
        await app.AuthenticateAsync(barber.User.Email.Value);

        using var foreign = await app.Client.GetAsync(
            $"{ENDPOINT}{PERIOD}&salonId={foreignBarber.Salon.Id}");
        using var malformed = await app.Client.GetAsync(
            $"{ENDPOINT}{PERIOD}&salonId=not-a-guid");

        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        AssertNoStore(foreign);
        AssertNoStore(malformed);

        using var foreignDocument = JsonDocument.Parse(
            await foreign.Content.ReadAsStringAsync());
        using var malformedDocument = JsonDocument.Parse(
            await malformed.Content.ReadAsStringAsync());

        var foreignRoot = foreignDocument.RootElement;
        var malformedRoot = malformedDocument.RootElement;

        Assert.Contains(
            ApiErrorCodes.BarberStatistics.SalonInvalid,
            ReadErrorCodes(foreignRoot));
        Assert.Contains(
            ApiErrorCodes.BarberStatistics.SalonInvalid,
            ReadErrorCodes(malformedRoot));
        Assert.True(foreignRoot.GetProperty("errors").TryGetProperty("salonId", out _));

        // Ответ не должен работать oracle'ом: «чужой» и «кривой» салон неразличимы.
        Assert.Equal(ProblemSignature(foreignRoot), ProblemSignature(malformedRoot));
    }

    [Fact(Timeout = 120_000)]
    public async Task Response_follows_the_contract_and_is_not_cached()
    {
        await using var app = await StartAsync();
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Statistics Contract Barber");
        await LinkBarberProfileAsync(app, barber);
        await app.AuthenticateAsync(barber.User.Email.Value);

        var customer = await app.CreateUserAsync(
            $"stats-contract-client-{Guid.NewGuid():N}@barbersearch.test");

        // Шесть услуг с одним визитом каждая: топ-5 строк и непустой хвост services.other,
        // иначе вложенные имена other негде проверить.
        var serviceIds = new List<Guid> { barber.Service.Id };

        for (var index = 2; index <= 6; index++)
        {
            var hairService = await data.CreateHairServiceAsync(
                $"Statistics Contract Service {index}");
            await data.AttachHairServiceAsync(barber.Profile.Id, hairService.Id);
            serviceIds.Add(await FindBarberServiceIdAsync(
                app,
                barber.Profile.Id,
                hairService.Id));
        }

        for (var index = 0; index < serviceIds.Count; index++)
        {
            await CreateBookingAsync(
                app,
                barber,
                customer.Id,
                AtUtc(2026, 11, 2 + index, 10, 0),
                BookingStatus.Completed,
                price: 45m,
                barberServiceId: serviceIds[index]);
        }

        using var response = await app.Client.GetAsync(
            $"{ENDPOINT}{PERIOD}&compare=true");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertNoStore(response);

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        AssertJsonNames(root, ResponseNames);

        var period = root.GetProperty("period");
        AssertJsonNames(period, "from", "to", "days", "timeZone", "previous");
        AssertIsoDay(period.GetProperty("from"));
        AssertIsoDay(period.GetProperty("to"));
        Assert.Equal(30, period.GetProperty("days").GetInt32());

        var timeZone = period.GetProperty("timeZone").GetString();
        Assert.Equal("Europe/Berlin", timeZone);
        Assert.DoesNotContain(" ", timeZone);

        var previousPeriod = period.GetProperty("previous");
        AssertJsonNames(previousPeriod, "from", "to");
        AssertIsoDay(previousPeriod.GetProperty("from"));
        AssertIsoDay(previousPeriod.GetProperty("to"));

        Assert.Equal("RUB", root.GetProperty("currency").GetString());
        AssertGeneratedAt(root.GetProperty("generatedAt"));

        var overview = root.GetProperty("overview");
        AssertJsonNames(
            overview,
            "visits", "turnover", "averageCheck", "bookingsCreated",
            "cancellations", "noShow", "previous");
        AssertJsonNames(overview.GetProperty("noShow"), "count", "sample", "rate");

        var previousOverview = overview.GetProperty("previous");
        AssertJsonNames(
            previousOverview,
            "visits", "turnover", "averageCheck", "bookingsCreated",
            "cancellations", "noShow");
        AssertJsonNames(previousOverview.GetProperty("noShow"), "count", "sample", "rate");

        var series = root.GetProperty("series");
        AssertJsonNames(series, "granularity", "points");
        Assert.Equal("day", series.GetProperty("granularity").GetString());

        var points = series.GetProperty("points");
        Assert.True(points.GetArrayLength() > 0);
        AssertJsonNames(points[0], "date", "created", "completed");
        AssertIsoDay(points[0].GetProperty("date"));

        var weekdays = root.GetProperty("weekdays");
        Assert.Equal(7, weekdays.GetArrayLength());
        AssertJsonNames(weekdays[0], "weekday", "visits", "occurrences", "average");

        var clients = root.GetProperty("clients");
        AssertJsonNames(
            clients,
            "withVisit", "new", "returning", "guestVisits", "returnRate", "previous");
        AssertJsonNames(
            clients.GetProperty("previous"),
            "withVisit", "new", "returning", "guestVisits", "returnRate");

        var services = root.GetProperty("services");
        AssertJsonNames(services, "rows", "other");

        var rows = services.GetProperty("rows");
        Assert.True(rows.GetArrayLength() > 0);
        AssertJsonNames(rows[0], "barberServiceId", "name", "visits", "turnover");

        var other = services.GetProperty("other");
        Assert.NotEqual(JsonValueKind.Null, other.ValueKind);
        AssertJsonNames(other, "visits", "turnover");

        var salons = root.GetProperty("salons");
        Assert.True(salons.GetArrayLength() > 0);
        AssertJsonNames(salons[0], "salonId", "name", "visits", "turnover");

        AssertJsonNames(
            root.GetProperty("quality"),
            "rating", "reviewsCount", "newReviews", "pendingReviews");
        AssertJsonNames(
            root.GetProperty("attention"),
            "unclosedVisits", "oldestStartAt");

        // Контрактный 400 отдаёт сам обработчик, и no-store на нём выставляет то же действие.
        using var invalid = await app.Client.GetAsync(
            $"{ENDPOINT}?from=2026-11-30&to=2026-11-01");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        AssertNoStore(invalid);

        using var invalidDocument = JsonDocument.Parse(
            await invalid.Content.ReadAsStringAsync());
        Assert.Contains(
            ApiErrorCodes.BarberStatistics.PeriodInvalid,
            ReadErrorCodes(invalidDocument.RootElement));
    }

    [Fact(Timeout = 120_000)]
    public async Task Overview_counts_completed_visits_and_the_previous_period()
    {
        await using var app = await StartAsync();
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Statistics Happy Barber");
        await LinkBarberProfileAsync(app, barber);
        await app.AuthenticateAsync(barber.User.Email.Value);

        var newCustomer = await app.CreateUserAsync(
            $"stats-happy-new-{Guid.NewGuid():N}@barbersearch.test");
        var returningCustomer = await app.CreateUserAsync(
            $"stats-happy-returning-{Guid.NewGuid():N}@barbersearch.test");

        // Предыдущий период: один завершённый визит, чтобы compare=true дал другие числа.
        await CreateBookingAsync(
            app, barber, returningCustomer.Id,
            AtUtc(2026, 10, 15, 9, 0), BookingStatus.Completed, price: 77m);

        var firstVisit = await CreateBookingAsync(
            app, barber, newCustomer.Id,
            AtUtc(2026, 11, 2, 9, 0), BookingStatus.Completed, price: 100m);
        var secondVisit = await CreateBookingAsync(
            app, barber, returningCustomer.Id,
            AtUtc(2026, 11, 3, 9, 0), BookingStatus.Completed, price: 200m);
        await CreateBookingAsync(
            app, barber, newCustomer.Id,
            AtUtc(2026, 11, 4, 9, 0), BookingStatus.Completed, price: 300m);
        var guestVisit = await CreateBookingAsync(
            app, barber, customerId: null,
            AtUtc(2026, 11, 5, 9, 0), BookingStatus.Completed, price: 50m);

        await CreateBookingAsync(
            app, barber, newCustomer.Id,
            AtUtc(2026, 11, 6, 9, 0), BookingStatus.Confirmed);
        await CreateBookingAsync(
            app, barber, newCustomer.Id,
            AtUtc(2026, 11, 7, 9, 0), BookingStatus.NoShow);
        await CreateBookingAsync(
            app, barber, newCustomer.Id,
            AtUtc(2026, 11, 8, 9, 0), BookingStatus.Cancelled);
        await CreateBookingAsync(
            app, barber, newCustomer.Id,
            AtUtc(2026, 11, 9, 9, 0), BookingStatus.Pending);

        // «Создано записей» считается по created_at, а не по началу визита.
        await data.SetBookingCreatedAtAsync(firstVisit.Id, AtUtc(2026, 11, 10, 8, 0));
        await data.SetBookingCreatedAtAsync(secondVisit.Id, AtUtc(2026, 11, 11, 8, 0));
        await data.SetBookingCreatedAtAsync(guestVisit.Id, AtUtc(2026, 11, 12, 8, 0));

        await data.SetRatingAsync(barber.Profile.Id, 4.8m, reviewsCount: 3);
        var reviewId = await data.CreateReviewForBookingAsync(
            firstVisit.Id,
            newCustomer.Id,
            rating: 5,
            published: false);
        await data.SetReviewCreatedAtAsync(reviewId, AtUtc(2026, 11, 13, 9, 0));

        using var response = await app.Client.GetAsync(
            $"{ENDPOINT}{PERIOD}&compare=true");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var statistics = await ReadAsync(response);

        Assert.Equal("RUB", statistics.Currency);
        Assert.Equal(new DateOnly(2026, 11, 1), statistics.Period.From);
        Assert.Equal(new DateOnly(2026, 11, 30), statistics.Period.To);
        Assert.Equal(30, statistics.Period.Days);
        Assert.Equal("Europe/Berlin", statistics.Period.TimeZone);
        Assert.Equal(
            new BarberStatisticsPeriodRangeResponse(
                new DateOnly(2026, 10, 2),
                new DateOnly(2026, 10, 31)),
            statistics.Period.Previous);

        // Обзор: четыре завершённых визита, 650 ₽, средний чек 162.50.
        var overview = statistics.Overview;
        Assert.Equal(4, overview.Visits);
        Assert.Equal(650m, overview.Turnover);
        Assert.Equal(162.5m, overview.AverageCheck);
        Assert.Equal(3, overview.BookingsCreated);
        Assert.Equal(1, overview.Cancellations);
        Assert.Equal(1, overview.NoShow.Count);
        Assert.Equal(5, overview.NoShow.Sample);
        Assert.Equal(0.2m, overview.NoShow.Rate);

        // Предыдущий период той же длины и с другими числами.
        Assert.NotNull(overview.Previous);
        Assert.Equal(1, overview.Previous.Visits);
        Assert.Equal(77m, overview.Previous.Turnover);
        Assert.Equal(77m, overview.Previous.AverageCheck);
        Assert.NotEqual(overview.Visits, overview.Previous.Visits);
        Assert.NotEqual(overview.Turnover, overview.Previous.Turnover);

        // Клиенты: два аккаунта и гость; new + returning = withVisit.
        var clients = statistics.Clients;
        Assert.Equal(3, clients.WithVisit);
        Assert.Equal(2, clients.New);
        Assert.Equal(1, clients.Returning);
        Assert.Equal(1, clients.GuestVisits);
        Assert.Equal(0.333m, clients.ReturnRate);
        Assert.Equal(clients.WithVisit, clients.New + clients.Returning);
        Assert.NotNull(clients.Previous);

        // Качество: снимок профиля и отзыв, созданный в периоде.
        Assert.Equal(4.8m, statistics.Quality.Rating);
        Assert.Equal(3, statistics.Quality.ReviewsCount);
        Assert.Equal(1, statistics.Quality.NewReviews);
        Assert.Equal(1, statistics.Quality.PendingReviews);

        // Плотный ряд и дни недели: суммы сходятся с обзором.
        Assert.Equal("day", statistics.Series.Granularity);
        Assert.Equal(30, statistics.Series.Points.Count);
        Assert.Equal(4, statistics.Series.Points.Sum(point => point.Completed));
        Assert.Equal(3, statistics.Series.Points.Sum(point => point.Created));
        Assert.Equal(7, statistics.Weekdays.Count);
        Assert.Equal(overview.Visits, statistics.Weekdays.Sum(day => day.Visits));

        // Услуги и салоны покрывают все визиты: хвост «Остальные» пуст.
        var serviceRow = Assert.Single(statistics.Services.Rows);
        Assert.Equal(barber.Service.Id, serviceRow.BarberServiceId);
        Assert.Equal(4, serviceRow.Visits);
        Assert.Equal(650m, serviceRow.Turnover);
        Assert.Null(statistics.Services.Other);

        var salonRow = Assert.Single(statistics.Salons);
        Assert.Equal(barber.Salon.Id, salonRow.SalonId);
        Assert.Equal(4, salonRow.Visits);
        Assert.Equal(650m, salonRow.Turnover);

        // compare=false: три секции предыдущего периода не отдаются.
        using var plainResponse = await app.Client.GetAsync(ENDPOINT + PERIOD);
        var plain = await ReadAsync(plainResponse);

        Assert.Null(plain.Period.Previous);
        Assert.Null(plain.Overview.Previous);
        Assert.Null(plain.Clients.Previous);
    }

    [Fact(Timeout = 120_000)]
    public async Task Local_day_boundaries_include_last_minute_and_exclude_next_midnight()
    {
        await using var app = await StartAsync();
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Statistics Boundary Barber");
        await LinkBarberProfileAsync(app, barber);
        await app.AuthenticateAsync(barber.User.Email.Value);

        var customer = await app.CreateUserAsync(
            $"stats-boundary-client-{Guid.NewGuid():N}@barbersearch.test");

        // Europe/Berlin в ноябре — UTC+1: локальные 23:59 последнего дня — это 22:59 UTC,
        // а локальная полночь следующего дня — 23:00 UTC того же 30 ноября. Npgsql пишет
        // timestamptz только в UTC, поэтому момент задаётся в UTC, а не со смещением пояса.
        await CreateBookingAsync(
            app, barber, customer.Id,
            AtUtc(2026, 11, 30, 22, 59),
            BookingStatus.Completed,
            price: 100m);
        await CreateBookingAsync(
            app, barber, customer.Id,
            AtUtc(2026, 11, 30, 23, 0),
            BookingStatus.Completed,
            price: 999m);

        using var response = await app.Client.GetAsync(ENDPOINT + PERIOD);
        var statistics = await ReadAsync(response);

        Assert.Equal(1, statistics.Overview.Visits);
        Assert.Equal(100m, statistics.Overview.Turnover);

        Assert.Equal("day", statistics.Series.Granularity);
        Assert.Equal(30, statistics.Series.Points.Count);

        var lastPoint = statistics.Series.Points[^1];
        Assert.Equal(new DateOnly(2026, 11, 30), lastPoint.Date);
        Assert.Equal(1, lastPoint.Completed);
        Assert.Equal(1, statistics.Series.Points.Sum(point => point.Completed));
        Assert.Equal(1, statistics.Weekdays.Sum(day => day.Visits));
    }

    [Fact(Timeout = 120_000)]
    public async Task Salon_time_zone_shifts_the_local_day_of_a_booking()
    {
        await using var app = await StartAsync();
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Statistics Time Zone Barber");
        await LinkBarberProfileAsync(app, barber);
        await app.AuthenticateAsync(barber.User.Email.Value);

        // Пояс берётся у основного салона: привязываем екатеринбургский и делаем его основным.
        var salon = await data.CreateSalonAsync("Салон", timeZoneId: "Asia/Yekaterinburg");
        await data.AttachSalonAsync(barber.Profile.Id, salon.Id);
        await SetPrimarySalonAsync(app, barber.Profile.Id, salon.Id);

        var customer = await app.CreateUserAsync(
            $"stats-zone-client-{Guid.NewGuid():N}@barbersearch.test");

        // 18:00 UTC = 23:00 по салону (UTC+5) — последний день периода.
        await CreateBookingAsync(
            app, barber, customer.Id,
            AtUtc(2026, 11, 30, 18, 0),
            BookingStatus.Completed,
            price: 100m,
            salonId: salon.Id);

        // 20:00 UTC = 01:00 1 декабря по салону — вне периода, хотя по UTC это 30 ноября.
        await CreateBookingAsync(
            app, barber, customer.Id,
            AtUtc(2026, 11, 30, 20, 0),
            BookingStatus.Completed,
            price: 999m,
            salonId: salon.Id);

        using var response = await app.Client.GetAsync(ENDPOINT + PERIOD);
        var statistics = await ReadAsync(response);

        Assert.Equal("Asia/Yekaterinburg", statistics.Period.TimeZone);
        Assert.Equal(1, statistics.Overview.Visits);
        Assert.Equal(100m, statistics.Overview.Turnover);

        var lastPoint = statistics.Series.Points[^1];
        Assert.Equal(new DateOnly(2026, 11, 30), lastPoint.Date);
        Assert.Equal(1, lastPoint.Completed);
    }

    [Fact(Timeout = 120_000)]
    public async Task Series_is_dense_and_week_buckets_follow_iso_weeks()
    {
        await using var app = await StartAsync();
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Statistics Density Barber");
        await LinkBarberProfileAsync(app, barber);
        await app.AuthenticateAsync(barber.User.Email.Value);

        var customer = await app.CreateUserAsync(
            $"stats-density-client-{Guid.NewGuid():N}@barbersearch.test");
        await CreateBookingAsync(
            app, barber, customer.Id,
            AtUtc(2026, 10, 15, 9, 0), BookingStatus.Completed, price: 100m);
        await CreateBookingAsync(
            app, barber, customer.Id,
            AtUtc(2026, 11, 15, 9, 0), BookingStatus.Completed, price: 200m);

        using (var daily = await app.Client.GetAsync(ENDPOINT + PERIOD))
        {
            var statistics = await ReadAsync(daily);

            Assert.Equal("day", statistics.Series.Granularity);
            Assert.Equal(statistics.Period.Days, statistics.Series.Points.Count);
            Assert.Equal(30, statistics.Series.Points.Count);

            var expected = new DateOnly(2026, 11, 1);

            foreach (var point in statistics.Series.Points)
            {
                Assert.Equal(expected, point.Date);
                expected = expected.AddDays(1);
            }

            Assert.Equal(1, statistics.Overview.Visits);
            Assert.Equal(1, statistics.Weekdays.Sum(day => day.Visits));
        }

        var from = new DateOnly(2026, 9, 1);
        var to = new DateOnly(2026, 12, 2);
        var expectedDays = to.DayNumber - from.DayNumber + 1;

        // 93 дня — уже недельная гранулярность (порог 92).
        Assert.Equal(93, expectedDays);

        using var weekly = await app.Client.GetAsync(
            $"{ENDPOINT}?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");
        var weeklyStatistics = await ReadAsync(weekly);

        Assert.Equal(expectedDays, weeklyStatistics.Period.Days);
        Assert.Equal("week", weeklyStatistics.Series.Granularity);

        // Длину ряда задаёт формула §5.5, а не захардкоженные 53/54: цикл по понедельникам.
        var expectedWeeks = ExpectedWeekPointCount(from, to);
        Assert.Equal(expectedWeeks, weeklyStatistics.Series.Points.Count);
        Assert.True(expectedWeeks >= 13);

        var firstWeek = weeklyStatistics.Series.Points[0].Date;
        Assert.Equal(StartOfIsoWeek(from), firstWeek);
        Assert.Equal(DayOfWeek.Monday, firstWeek.DayOfWeek);
        Assert.True(firstWeek <= from);

        var lastWeek = weeklyStatistics.Series.Points[^1].Date;
        Assert.Equal(StartOfIsoWeek(to), lastWeek);
        Assert.True(lastWeek <= to);

        for (var index = 1; index < weeklyStatistics.Series.Points.Count; index++)
        {
            Assert.Equal(
                weeklyStatistics.Series.Points[index - 1].Date.AddDays(7),
                weeklyStatistics.Series.Points[index].Date);
        }

        Assert.Equal(7, weeklyStatistics.Weekdays.Count);

        for (var index = 0; index < weeklyStatistics.Weekdays.Count; index++)
        {
            Assert.Equal(index + 1, weeklyStatistics.Weekdays[index].Weekday);
        }

        Assert.Equal(2, weeklyStatistics.Overview.Visits);
        Assert.Equal(2, weeklyStatistics.Weekdays.Sum(day => day.Visits));
        Assert.All(
            weeklyStatistics.Weekdays,
            day => Assert.True(day.Occurrences >= 1));

        Assert.Equal(
            weeklyStatistics.Overview.Visits,
            weeklyStatistics.Series.Points.Sum(point => point.Completed));
    }

    [Fact(Timeout = 120_000)]
    public async Task Clients_count_accounts_and_guests_with_normalized_phone()
    {
        await using var app = await StartAsync();
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Statistics Clients Barber");
        await LinkBarberProfileAsync(app, barber);
        await app.AuthenticateAsync(barber.User.Email.Value);

        var newCustomer = await app.CreateUserAsync(
            $"stats-clients-new-{Guid.NewGuid():N}@barbersearch.test");
        var returningCustomer = await app.CreateUserAsync(
            $"stats-clients-returning-{Guid.NewGuid():N}@barbersearch.test");

        // Повторный клиент: завершённый визит был раньше периода.
        await CreateBookingAsync(
            app, barber, returningCustomer.Id,
            AtUtc(2026, 10, 1, 9, 0), BookingStatus.Completed);

        // Новый клиент: первый завершённый визит попал в период.
        await CreateBookingAsync(
            app, barber, newCustomer.Id,
            AtUtc(2026, 11, 10, 9, 0), BookingStatus.Completed);
        await CreateBookingAsync(
            app, barber, returningCustomer.Id,
            AtUtc(2026, 11, 11, 9, 0), BookingStatus.Completed);

        // Один гость, две формы записи одного телефона: последние 10 цифр совпадают.
        await CreateBookingAsync(
            app, barber, customerId: null,
            AtUtc(2026, 11, 12, 9, 0), BookingStatus.Completed,
            guestPhone: "+7 999 123-45-67");
        await CreateBookingAsync(
            app, barber, customerId: null,
            AtUtc(2026, 11, 13, 9, 0), BookingStatus.Completed,
            guestPhone: "8 (999) 123-45-67");

        using var response = await app.Client.GetAsync(ENDPOINT + PERIOD);
        var statistics = await ReadAsync(response);

        var clients = statistics.Clients;
        Assert.Equal(3, clients.WithVisit);
        Assert.Equal(2, clients.New);
        Assert.Equal(1, clients.Returning);
        Assert.Equal(2, clients.GuestVisits);
        Assert.Equal(0.333m, clients.ReturnRate);
        Assert.Equal(clients.WithVisit, clients.New + clients.Returning);

        // Визит повторного клиента до периода в обзор не входит: 1 новый + 1 повторный + 2 гостя.
        Assert.Equal(4, statistics.Overview.Visits);
    }

    [Fact(Timeout = 120_000)]
    public async Task Services_top_keeps_deactivated_links_and_reports_the_remainder()
    {
        await using var app = await StartAsync();
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Statistics Services Barber");
        await LinkBarberProfileAsync(app, barber);
        await app.AuthenticateAsync(barber.User.Email.Value);

        var customer = await app.CreateUserAsync(
            $"stats-services-client-{Guid.NewGuid():N}@barbersearch.test");

        var secondHairService = await data.CreateHairServiceAsync(
            "Statistics Second Service");
        await data.AttachHairServiceAsync(
            barber.Profile.Id,
            secondHairService.Id,
            price: 60m);
        var secondServiceId = await FindBarberServiceIdAsync(
            app,
            barber.Profile.Id,
            secondHairService.Id);

        await CreateBookingAsync(
            app, barber, customer.Id,
            AtUtc(2026, 11, 2, 9, 0), BookingStatus.Completed, price: 45m);
        await CreateBookingAsync(
            app, barber, customer.Id,
            AtUtc(2026, 11, 3, 9, 0), BookingStatus.Completed, price: 45m);
        await CreateBookingAsync(
            app, barber, customer.Id,
            AtUtc(2026, 11, 4, 9, 0), BookingStatus.Completed, price: 45m);
        await CreateBookingAsync(
            app, barber, customer.Id,
            AtUtc(2026, 11, 5, 9, 0), BookingStatus.Completed, price: 60m,
            barberServiceId: secondServiceId);

        // Скрытая из прайса строка остаётся в топе: на ней исторические визиты.
        await data.DeactivateServiceLinkAsync(barber.Profile.Id, secondHairService.Id);

        using var response = await app.Client.GetAsync(ENDPOINT + PERIOD);
        var statistics = await ReadAsync(response);

        Assert.Equal(4, statistics.Overview.Visits);
        Assert.Equal(2, statistics.Services.Rows.Count);

        var first = statistics.Services.Rows[0];
        Assert.Equal(barber.Service.Id, first.BarberServiceId);
        Assert.Equal(barber.HairService.Name, first.Name);
        Assert.Equal(3, first.Visits);
        Assert.Equal(135m, first.Turnover);

        var second = statistics.Services.Rows[1];
        Assert.Equal(secondServiceId, second.BarberServiceId);
        Assert.Equal("Statistics Second Service", second.Name);
        Assert.Equal(1, second.Visits);
        Assert.Equal(60m, second.Turnover);

        // Строки покрыли все визиты — остатка нет, other = null.
        Assert.Null(statistics.Services.Other);
        Assert.Equal(
            statistics.Overview.Visits,
            statistics.Services.Rows.Sum(row => row.Visits));
    }

    [Fact(Timeout = 120_000)]
    public async Task Salons_are_ordered_and_the_salon_filter_narrows_booking_aggregates()
    {
        await using var app = await StartAsync();
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Statistics Salons Barber");
        await LinkBarberProfileAsync(app, barber);
        await app.AuthenticateAsync(barber.User.Email.Value);

        var secondSalon = await data.CreateSalonAsync("Statistics Second Salon");
        await data.AttachSalonAsync(barber.Profile.Id, secondSalon.Id);

        var customer = await app.CreateUserAsync(
            $"stats-salons-client-{Guid.NewGuid():N}@barbersearch.test");

        // Три визита в основном салоне и один — во втором.
        await CreateBookingAsync(
            app, barber, customer.Id,
            AtUtc(2026, 11, 2, 9, 0), BookingStatus.Completed);
        await CreateBookingAsync(
            app, barber, customer.Id,
            AtUtc(2026, 11, 3, 9, 0), BookingStatus.Completed);
        await CreateBookingAsync(
            app, barber, customer.Id,
            AtUtc(2026, 11, 4, 9, 0), BookingStatus.Completed);
        await CreateBookingAsync(
            app, barber, customer.Id,
            AtUtc(2026, 11, 5, 9, 0), BookingStatus.Completed,
            salonId: secondSalon.Id);

        // «Требуют внимания» — снимок профиля, поэтому фильтр по салону его не меняет.
        await CreateBookingAsync(
            app, barber, customer.Id,
            Now.AddDays(-3), BookingStatus.Confirmed);

        using var allResponse = await app.Client.GetAsync(ENDPOINT + PERIOD);
        var all = await ReadAsync(allResponse);

        Assert.Equal(4, all.Overview.Visits);
        Assert.Equal(2, all.Salons.Count);
        Assert.Equal(barber.Salon.Id, all.Salons[0].SalonId);
        Assert.Equal(3, all.Salons[0].Visits);
        Assert.Equal(secondSalon.Id, all.Salons[1].SalonId);
        Assert.Equal(1, all.Salons[1].Visits);
        Assert.Equal(1, all.Attention.UnclosedVisits);

        using var filteredResponse = await app.Client.GetAsync(
            $"{ENDPOINT}{PERIOD}&salonId={secondSalon.Id}");
        var filtered = await ReadAsync(filteredResponse);

        Assert.Equal(1, filtered.Overview.Visits);
        var row = Assert.Single(filtered.Salons);
        Assert.Equal(secondSalon.Id, row.SalonId);
        Assert.Equal(1, row.Visits);

        // quality и attention — снимки профиля, salonId их не сужает.
        Assert.Equal(all.Quality.Rating, filtered.Quality.Rating);
        Assert.Equal(all.Quality.ReviewsCount, filtered.Quality.ReviewsCount);
        Assert.Equal(all.Quality.NewReviews, filtered.Quality.NewReviews);
        Assert.Equal(all.Quality.PendingReviews, filtered.Quality.PendingReviews);
        Assert.Equal(all.Attention.UnclosedVisits, filtered.Attention.UnclosedVisits);
        Assert.Equal(all.Attention.OldestStartAt, filtered.Attention.OldestStartAt);
    }

    [Fact(Timeout = 120_000)]
    public async Task Attention_counts_only_past_active_bookings()
    {
        await using var app = await StartAsync();
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Statistics Attention Barber");
        await LinkBarberProfileAsync(app, barber);
        await app.AuthenticateAsync(barber.User.Email.Value);

        var customer = await app.CreateUserAsync(
            $"stats-attention-client-{Guid.NewGuid():N}@barbersearch.test");

        var confirmed = await CreateBookingAsync(
            app, barber, customer.Id,
            Now.AddDays(-3), BookingStatus.Confirmed);
        await CreateBookingAsync(
            app, barber, customer.Id,
            Now.AddDays(2), BookingStatus.Pending);
        await CreateBookingAsync(
            app, barber, customer.Id,
            Now.AddDays(-1), BookingStatus.Completed);
        await CreateBookingAsync(
            app, barber, customer.Id,
            Now.AddDays(-2), BookingStatus.Cancelled);

        using var response = await app.Client.GetAsync(ENDPOINT + PERIOD);
        var statistics = await ReadAsync(response);

        Assert.Equal(1, statistics.Attention.UnclosedVisits);
        Assert.NotNull(statistics.Attention.OldestStartAt);
        Assert.Equal(confirmed.StartAt, statistics.Attention.OldestStartAt);
    }

    [Fact(Timeout = 120_000)]
    public async Task Empty_period_returns_honest_zeros_and_nulls()
    {
        await using var app = await StartAsync();
        var barber = await SeedLinkedBarberAsync(app, "Statistics Empty Barber");
        await app.AuthenticateAsync(barber.User.Email.Value);

        using var response = await app.Client.GetAsync(
            $"{ENDPOINT}?from=1990-01-01&to=1990-01-02");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var statistics = await ReadAsync(response);

        Assert.Equal(new DateOnly(1990, 1, 1), statistics.Period.From);
        Assert.Equal(new DateOnly(1990, 1, 2), statistics.Period.To);
        Assert.Equal(2, statistics.Period.Days);
        Assert.Equal("Europe/Berlin", statistics.Period.TimeZone);

        var overview = statistics.Overview;
        Assert.Equal(0, overview.Visits);
        Assert.Equal(0m, overview.Turnover);
        Assert.Null(overview.AverageCheck);
        Assert.Equal(0, overview.BookingsCreated);
        Assert.Equal(0, overview.Cancellations);
        Assert.Equal(0, overview.NoShow.Count);
        Assert.Equal(0, overview.NoShow.Sample);
        Assert.Null(overview.NoShow.Rate);

        var clients = statistics.Clients;
        Assert.Equal(0, clients.WithVisit);
        Assert.Equal(0, clients.New);
        Assert.Equal(0, clients.Returning);
        Assert.Equal(0, clients.GuestVisits);
        Assert.Null(clients.ReturnRate);

        // Ряд плотный даже без данных: два дня и шесть нулей.
        Assert.Equal("day", statistics.Series.Granularity);
        Assert.Equal(2, statistics.Series.Points.Count);
        Assert.All(
            statistics.Series.Points,
            point =>
            {
                Assert.Equal(0, point.Created);
                Assert.Equal(0, point.Completed);
            });

        // Два дня периода — ровно два разных дня недели, у остальных occurrences = 0.
        Assert.Equal(7, statistics.Weekdays.Count);
        Assert.All(statistics.Weekdays, day => Assert.Equal(0, day.Visits));
        Assert.Equal(5, statistics.Weekdays.Count(day => day.Occurrences == 0));
        Assert.Equal(2, statistics.Weekdays.Count(day => day.Occurrences == 1));
        Assert.All(
            statistics.Weekdays.Where(day => day.Occurrences == 0),
            day => Assert.Null(day.Average));

        Assert.Empty(statistics.Services.Rows);
        Assert.Null(statistics.Services.Other);

        var salon = Assert.Single(statistics.Salons);
        Assert.Equal(barber.Salon.Id, salon.SalonId);
        Assert.Equal(0, salon.Visits);
        Assert.Equal(0m, salon.Turnover);

        Assert.Null(statistics.Quality.Rating);
        Assert.Equal(0, statistics.Quality.ReviewsCount);
        Assert.Equal(0, statistics.Quality.NewReviews);
        Assert.Equal(0, statistics.Quality.PendingReviews);

        Assert.Equal(0, statistics.Attention.UnclosedVisits);
        Assert.Null(statistics.Attention.OldestStartAt);

        // compare=false — три секции предыдущего периода = null.
        Assert.Null(statistics.Period.Previous);
        Assert.Null(overview.Previous);
        Assert.Null(clients.Previous);

        // compare=true — предыдущий период той же длины, даже если данных в нём нет.
        using var comparedResponse = await app.Client.GetAsync(
            $"{ENDPOINT}?from=1990-01-01&to=1990-01-02&compare=true");
        var compared = await ReadAsync(comparedResponse);

        Assert.NotNull(compared.Period.Previous);
        Assert.Equal(
            new DateOnly(1989, 12, 30),
            compared.Period.Previous.From);
        Assert.Equal(
            new DateOnly(1989, 12, 31),
            compared.Period.Previous.To);
        Assert.Equal(
            compared.Period.Days,
            compared.Period.Previous.To.DayNumber
                - compared.Period.Previous.From.DayNumber
                + 1);
        Assert.NotNull(compared.Overview.Previous);
        Assert.Equal(0, compared.Overview.Previous.Visits);
        Assert.NotNull(compared.Clients.Previous);
    }

    private static DateTimeOffset AtUtc(
        int year,
        int month,
        int day,
        int hour,
        int minute,
        int second = 0)
        => new(year, month, day, hour, minute, second, TimeSpan.Zero);

    private static DateOnly StartOfIsoWeek(DateOnly date)
        => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    private static int ExpectedWeekPointCount(DateOnly from, DateOnly to)
    {
        var count = 0;

        for (var week = StartOfIsoWeek(from); week <= to; week = week.AddDays(7))
        {
            count++;
        }

        return count;
    }

    private static void AssertNoStore(HttpResponseMessage response)
    {
        var cacheControl = response.Headers.CacheControl;

        Assert.NotNull(cacheControl);
        Assert.True(cacheControl.NoStore);
    }

    private static void AssertIsoDay(JsonElement element)
    {
        var value = element.GetString();

        Assert.NotNull(value);
        Assert.True(
            DateOnly.TryParseExact(
                value,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out _),
            $"Expected an ISO calendar day (yyyy-MM-dd), got '{value}'.");
    }

    private static void AssertGeneratedAt(JsonElement element)
    {
        var value = element.GetString();

        Assert.NotNull(value);
        Assert.True(
            DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var generatedAt),
            $"Expected an ISO-8601 timestamp, got '{value}'.");
        Assert.Matches(
            @"\d{2}:\d{2}:\d{2}(\.\d+)?[+-]\d{2}:\d{2}$",
            value);
        Assert.NotEqual(TimeSpan.Zero, generatedAt.Offset);
    }

    /// <summary>
    /// Сравнивает набор имён свойств JSON-объекта с ожидаемым без учёта порядка:
    /// контракт фиксирует имена и вложенность, а порядок секций проверяется глазами в PR.
    /// </summary>
    private static void AssertJsonNames(JsonElement element, params string[] expectedNames)
    {
        var actual = element.EnumerateObject()
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var expected = expectedNames
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected.Length, actual.Length);

        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Equal(expected[index], actual[index]);
        }
    }

    private static string[] ReadErrorCodes(JsonElement root)
        => root.GetProperty("errorCodes")
            .EnumerateArray()
            .Select(code => code.GetString() ?? string.Empty)
            .ToArray();

    /// <summary>
    /// Значимая часть ответа <c>400</c>: имён полей, кодов и текста достаточно, чтобы
    /// утверждать «чужой салон и мусорная строка неразличимы» (traceId и instance не в счёт).
    /// </summary>
    private static string ProblemSignature(JsonElement root)
    {
        var errorNames = root.GetProperty("errors")
            .EnumerateObject()
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal);

        var status = root.GetProperty("status").GetRawText();
        var title = root.GetProperty("title").GetString();
        var detail = root.GetProperty("detail").GetString();

        return string.Join(
            "|",
            status,
            title,
            detail,
            string.Join(",", ReadErrorCodes(root)),
            string.Join(",", errorNames));
    }

    private static async Task<BarberStatisticsResponse> ReadAsync(
        HttpResponseMessage response)
    {
        var statistics = JsonSerializer.Deserialize<BarberStatisticsResponse>(
            await response.Content.ReadAsStringAsync(),
            JsonOptions);

        Assert.NotNull(statistics);

        return statistics;
    }

    private static async Task<SeededBarber> SeedLinkedBarberAsync(
        TestApp app,
        string displayName)
    {
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync(displayName);

        await LinkBarberProfileAsync(app, barber);

        return barber;
    }

    /// <summary>
    /// Привязывает профиль к пользователю так же, как онбординг: claim
    /// <c>barber_profile_id</c> появляется в токене при следующем входе.
    /// </summary>
    private static async Task LinkBarberProfileAsync(TestApp app, SeededBarber barber)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var user = await db.Users.SingleAsync(item => item.Id == barber.User.Id);
        Require(user.LinkBarberProfile(barber.Profile.Id));
        await db.SaveChangesAsync();
    }

    private static async Task SetPrimarySalonAsync(
        TestApp app,
        Guid barberProfileId,
        Guid salonId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var profile = await db.BarberProfiles
            .Include(candidate => candidate.Salons)
            .SingleAsync(candidate => candidate.Id == barberProfileId);

        Require(profile.SetPrimarySalon(salonId));
        await db.SaveChangesAsync();
    }

    private static async Task<Guid> FindBarberServiceIdAsync(
        TestApp app,
        Guid barberProfileId,
        Guid hairServiceId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.BarberServices
            .Where(link => link.BarberProfileId == barberProfileId
                && link.HairServiceId == hairServiceId)
            .Select(link => link.Id)
            .SingleAsync();
    }

    /// <summary>
    /// Сидирует бронь с явными салоном и услугой: <see cref="TestData.CreateBookingAsync"/>
    /// всегда пишет в основной салон и услугу по умолчанию, а сценариям нужны другие.
    /// </summary>
    private static async Task<SeededBooking> CreateBookingAsync(
        TestApp app,
        SeededBarber barber,
        Guid? customerId,
        DateTimeOffset startAt,
        BookingStatus status,
        decimal price = 45m,
        Guid? salonId = null,
        Guid? barberServiceId = null,
        string guestPhone = "+7 999 123-45-67")
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var booking = Require(Booking.Create(
            customerId,
            barber.Profile.Id,
            barberServiceId ?? barber.Service.Id,
            salonId ?? barber.Salon.Id,
            startAt,
            startAt.AddMinutes(30),
            price,
            $"barber-stats-{Guid.NewGuid():N}",
            guestFirstName: customerId is null ? "Гость" : null,
            guestPhone: customerId is null ? guestPhone : null));

        switch (status)
        {
            case BookingStatus.Pending:
                break;
            case BookingStatus.Confirmed:
                Require(booking.Confirm());
                break;
            case BookingStatus.Cancelled:
                Require(booking.Cancel());
                break;
            case BookingStatus.Completed:
                Require(booking.Confirm());
                Require(booking.Complete());
                break;
            case BookingStatus.NoShow:
                Require(booking.Confirm());
                Require(booking.MarkNoShow());
                break;
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(status),
                    status,
                    "Unsupported seeded booking status.");
        }

        db.Bookings.Add(booking);
        await db.SaveChangesAsync();

        return new SeededBooking(booking.Id, booking.StartAt, booking.Status);
    }

    private static T Require<T>(Result<T, Failure> result)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException(
                $"Seeding failed: {string.Join("; ", result.Error.Errors.Select(error => $"{error.Code}: {error.Message}"))}");
        }

        return result.Value;
    }

    private static void Require(UnitResult<Failure> result)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException(
                $"Seeding failed: {string.Join("; ", result.Error.Errors.Select(error => $"{error.Code}: {error.Message}"))}");
        }
    }

    private async Task<TestApp> StartAsync()
    {
        var time = new MutableTimeProvider();
        time.SetUtcNow(Now);

        return await TestApp.StartAsync(_database, timeProvider: time);
    }
}
