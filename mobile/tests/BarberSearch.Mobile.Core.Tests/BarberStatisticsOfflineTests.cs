using System.Net;
using BarberSearch.Contracts.BarberStatistics;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Barber;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Офлайн-чтение «Статистики» мастера: сохранённый период с пометкой, разные ключи периодов
/// и режимов сравнения, ошибка при смене периода без кэша, терминальные ответы и
/// отключённый ридер.
/// </summary>
/// <remarks>
/// Ридер настоящий, кэш в памяти и подменённый API: проверяется связка экрана с
/// фундаментом, а не замена ридера. Часы фиксированы в поясе +05, поэтому период по
/// умолчанию не зависит от пояса машины, на которой идут тесты. Запросов к сети в офлайне
/// быть не должно, поэтому фейковый API в этих тестах падает, если его всё-таки позвали.
/// </remarks>
public sealed class BarberStatisticsOfflineTests
{
    /// <summary>
    /// Локальное «сейчас» теста: 00:30 15 ноября 2026 в поясе +05.
    /// </summary>
    private static readonly DateTimeOffset LocalNow =
        new(2026, 11, 15, 0, 30, 0, TimeSpan.FromHours(5));

    /// <summary>
    /// Профиль мастера для инициализации экрана.
    /// </summary>
    private static readonly Guid BarberProfileId =
        Guid.Parse("9e100000-0000-4000-8000-000000000001");

    /// <summary>
    /// Начало периода по умолчанию: последние 30 дней по местному календарю.
    /// </summary>
    private static readonly DateOnly DefaultFrom = new(2026, 10, 17);

    /// <summary>
    /// Конец периода по умолчанию: сегодня по местному календарю.
    /// </summary>
    private static readonly DateOnly DefaultTo = new(2026, 11, 15);

    /// <summary>
    /// Начало периода в 7 дней: пресет «7 дней» от того же сегодня.
    /// </summary>
    private static readonly DateOnly WeekFrom = new(2026, 11, 9);

    /// <summary>
    /// Пояс салона в ответах: IANA, как в контракте.
    /// </summary>
    private const string SalonTimeZone = "Asia/Yekaterinburg";

    [Fact]
    public async Task ActivateAsync_OnlineResponse_WritesPeriodToCacheWithoutNotice()
    {
        var harness = new Harness();

        harness.Api.Get = (from, to, _, _) => Task.FromResult(Sample(from, to, visits: 47));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;
        var entry = await harness.Cache.ReadAsync<BarberStatisticsResponse>(
            CacheKey(DefaultFrom, DefaultTo));

        Assert.True(viewModel.IsReady);
        Assert.Equal("47", viewModel.VisitsValue);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.NotNull(entry);
        Assert.Equal(47, entry!.Value.Overview.Visits);
        Assert.Equal(harness.Clock.UtcNow, entry.SavedAt);
    }

    [Fact]
    public async Task ActivateAsync_OfflineWithCachedPeriod_ShowsSavedPeriodAndNotice()
    {
        var harness = new Harness();

        await harness.Cache.WriteAsync(
            CacheKey(DefaultFrom, DefaultTo),
            Sample(DefaultFrom, DefaultTo, visits: 47));
        var savedAt = harness.Clock.UtcNow;
        harness.Connectivity.IsOnline = false;
        harness.Api.Get = (_, _, _, _) => Task.FromException<BarberStatisticsResponse>(
            new InvalidOperationException("В офлайне сеть трогать нельзя."));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsReady);
        Assert.Equal("47", viewModel.VisitsValue);
        Assert.Equal("17 октября — 15 ноября 2026", viewModel.PeriodLabel);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(savedAt), viewModel.OfflineNotice);
        Assert.Empty(harness.Api.Requests);
    }

    [Fact]
    public async Task SelectPresetAsync_DifferentPeriod_WritesDistinctCacheKeys()
    {
        var harness = new Harness();

        harness.Api.Get = (from, to, _, _) => Task.FromResult(Sample(from, to, visits: from.Day));

        await harness.ViewModel.ActivateAsync();
        await harness.ViewModel.SelectPresetAsync(7);

        var month = await harness.Cache.ReadAsync<BarberStatisticsResponse>(
            CacheKey(DefaultFrom, DefaultTo));
        var week = await harness.Cache.ReadAsync<BarberStatisticsResponse>(
            CacheKey(WeekFrom, DefaultTo));

        Assert.NotNull(month);
        Assert.NotNull(week);
        Assert.NotEqual(
            CacheKey(DefaultFrom, DefaultTo),
            CacheKey(WeekFrom, DefaultTo));
        Assert.Equal(17, month!.Value.Overview.Visits);
        Assert.Equal(9, week!.Value.Overview.Visits);

        // Возврат к 30 дням в офлайне берёт сохранённый ответ за свой период, не трогая сеть.
        harness.Connectivity.IsOnline = false;

        await harness.ViewModel.SelectPresetAsync(30);

        Assert.Equal("17", harness.ViewModel.VisitsValue);
        Assert.Equal("17 октября — 15 ноября 2026", harness.ViewModel.PeriodLabel);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(2, harness.Api.Requests.Count);
    }

    [Fact]
    public async Task SelectPresetAsync_OfflinePeriodWithoutCache_ShowsOriginalError()
    {
        var harness = new Harness();

        harness.Api.Get = (from, to, _, _) => Task.FromResult(Sample(from, to, visits: 47));

        await harness.ViewModel.ActivateAsync();

        harness.Connectivity.IsOnline = false;

        await harness.ViewModel.SelectPresetAsync(7);

        var viewModel = harness.ViewModel;

        Assert.Equal(BarberProfileText.Network, viewModel.ErrorMessage);
        Assert.False(viewModel.IsReady);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Equal("—", viewModel.VisitsValue);
        Assert.Single(harness.Api.Requests);

        // Ответ прошлого периода остаётся в кэше: неудачная смена периода его не портит.
        Assert.NotNull(await harness.Cache.ReadAsync<BarberStatisticsResponse>(
            CacheKey(DefaultFrom, DefaultTo)));
    }

    [Fact]
    public async Task ActivateAsync_OfflineWithoutCache_ShowsOriginalErrorWithoutCallingApi()
    {
        var harness = new Harness();

        harness.Connectivity.IsOnline = false;

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(BarberProfileText.Network, viewModel.ErrorMessage);
        Assert.False(viewModel.IsReady);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Empty(harness.Api.Requests);
    }

    [Fact]
    public async Task ActivateAsync_UnauthorizedWithCachedPeriod_EndsSessionInsteadOfShowingCache()
    {
        var harness = new Harness();

        await harness.Cache.WriteAsync(
            CacheKey(DefaultFrom, DefaultTo),
            Sample(DefaultFrom, DefaultTo, visits: 47));
        harness.Store.Tokens = new StoredTokens("access-1", "refresh-1");
        await harness.Session.EnsureLoadedAsync();
        harness.Api.Get = (_, _, _, _) => Task.FromException<BarberStatisticsResponse>(
            ApiFailure(HttpStatusCode.Unauthorized));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsSignInRequired);
        Assert.False(viewModel.IsReady);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal("—", viewModel.VisitsValue);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);
    }

    [Fact]
    public async Task ActivateAsync_NotFoundWithCachedPeriod_ShowsErrorInsteadOfCache()
    {
        var harness = new Harness();

        await harness.Cache.WriteAsync(
            CacheKey(DefaultFrom, DefaultTo),
            Sample(DefaultFrom, DefaultTo, visits: 47));
        harness.Api.Get = (_, _, _, _) => Task.FromException<BarberStatisticsResponse>(
            ApiFailure(HttpStatusCode.NotFound));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.IsReady);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Equal("—", viewModel.VisitsValue);
        Assert.NotNull(viewModel.ErrorMessage);
        Assert.Single(harness.Api.Requests);
    }

    [Fact]
    public async Task ActivateAsync_FreshResponseAfterCachedPeriod_ClearsNoticeAndUpdatesCache()
    {
        var harness = new Harness();

        await harness.Cache.WriteAsync(
            CacheKey(DefaultFrom, DefaultTo),
            Sample(DefaultFrom, DefaultTo, visits: 47));
        harness.Connectivity.IsOnline = false;

        await harness.ViewModel.ActivateAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Api.Get = (from, to, _, _) => Task.FromResult(Sample(from, to, visits: 52));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;
        var entry = await harness.Cache.ReadAsync<BarberStatisticsResponse>(
            CacheKey(DefaultFrom, DefaultTo));

        Assert.True(viewModel.IsReady);
        Assert.Equal("52", viewModel.VisitsValue);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.NotNull(entry);
        Assert.Equal(52, entry!.Value.Overview.Visits);
    }

    [Fact]
    public async Task SetCompareAsync_OfflineWithoutThatModeInCache_ShowsOriginalError()
    {
        var harness = new Harness();

        harness.Api.Get = (from, to, _, _) => Task.FromResult(Sample(from, to, visits: 47));

        await harness.ViewModel.ActivateAsync();

        // Ответ сохранён только для режима со сравнением: без сравнения это другой ключ.
        Assert.NotNull(await harness.Cache.ReadAsync<BarberStatisticsResponse>(
            CacheKey(DefaultFrom, DefaultTo, compare: true)));

        harness.Connectivity.IsOnline = false;

        await harness.ViewModel.SetCompareAsync(false);

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.Compare);
        Assert.Equal(BarberProfileText.Network, viewModel.ErrorMessage);
        Assert.False(viewModel.IsReady);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Single(harness.Api.Requests);
        Assert.Null(await harness.Cache.ReadAsync<BarberStatisticsResponse>(
            CacheKey(DefaultFrom, DefaultTo, compare: false)));
    }

    [Fact]
    public async Task ActivateAsync_ExpiredCachedPeriod_DoesNotShowExpiredNumbers()
    {
        var harness = new Harness();

        harness.Api.Get = (from, to, _, _) => Task.FromResult(Sample(from, to, visits: 47));

        await harness.ViewModel.ActivateAsync();

        harness.Connectivity.IsOnline = false;
        harness.Clock.UtcNow += CacheDurations.UserData + TimeSpan.FromMinutes(1);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(BarberProfileText.Network, viewModel.RefreshError);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Single(harness.Api.Requests);
    }

    [Fact]
    public async Task ActivateAsync_NullOffline_ReadsApiDirectlyWithoutCache()
    {
        var harness = new Harness(withOffline: false);

        harness.Connectivity.IsOnline = false;
        harness.Api.Get = (from, to, _, _) => Task.FromResult(Sample(from, to, visits: 47));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsReady);
        Assert.Equal("47", viewModel.VisitsValue);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Single(harness.Api.Requests);
        Assert.Null(await harness.Cache.ReadAsync<BarberStatisticsResponse>(
            CacheKey(DefaultFrom, DefaultTo)));
    }

    [Fact]
    public async Task ActivateAsync_NullOffline_TransportFailure_ShowsOriginalError()
    {
        var harness = new Harness(withOffline: false);

        harness.Api.Get = (_, _, _, _) => Task.FromException<BarberStatisticsResponse>(
            new HttpRequestException("offline"));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(BarberProfileText.Network, viewModel.ErrorMessage);
        Assert.False(viewModel.IsReady);
        Assert.False(viewModel.HasOfflineNotice);
    }

    /// <summary>
    /// Ключ кэша ответа за период так, как его определяет блок C7.
    /// </summary>
    /// <param name="from">Первый день периода.</param>
    /// <param name="to">Последний день периода.</param>
    /// <param name="compare">Считался ли прошлый период.</param>
    /// <returns>Полный ключ с пользовательским префиксом.</returns>
    private static string CacheKey(DateOnly from, DateOnly to, bool compare = true) =>
        CacheKeys.User(FormattableString.Invariant(
            $"barber-statistics:{from:yyyy-MM-dd}:{to:yyyy-MM-dd}:{compare}"));

    /// <summary>
    /// Ошибка API с кодом ответа — так её строит настоящий клиент из ProblemDetails.
    /// </summary>
    /// <param name="statusCode">Код ответа.</param>
    /// <returns>Исключение для фейкового API.</returns>
    private static BarberSearchApiException ApiFailure(HttpStatusCode statusCode) =>
        new(statusCode, "Request failed.", [], new Dictionary<string, string[]>());

    /// <summary>
    /// Собирает ответ статистики за период: обзор с числом визитов, остальные секции пусты.
    /// </summary>
    /// <param name="from">Первый день периода.</param>
    /// <param name="to">Последний день периода.</param>
    /// <param name="visits">Завершённые визиты.</param>
    /// <returns>Ответ статистики.</returns>
    private static BarberStatisticsResponse Sample(DateOnly from, DateOnly to, int visits) =>
        new(
            new BarberStatisticsPeriodResponse(
                from,
                to,
                to.DayNumber - from.DayNumber + 1,
                SalonTimeZone,
                null),
            new DateTimeOffset(2026, 12, 1, 9, 15, 0, TimeSpan.FromHours(5)),
            "RUB",
            new BarberStatisticsOverviewResponse(
                visits,
                visits * 1000m,
                visits == 0 ? null : 1000m,
                visits,
                0,
                new BarberStatisticsNoShowResponse(0, visits, null),
                null),
            new BarberStatisticsSeriesResponse("day", []),
            EmptyWeekdays(),
            new BarberStatisticsClientsResponse(0, 0, 0, 0, null, null),
            new BarberStatisticsServicesResponse([], null),
            [],
            new BarberStatisticsQualityResponse(null, 0, 0, 0),
            new BarberStatisticsAttentionResponse(0, null));

    /// <summary>
    /// Семь дней недели без визитов: так выглядит пустой период.
    /// </summary>
    /// <returns>Дни по ISO от понедельника.</returns>
    private static BarberStatisticsWeekdayResponse[] EmptyWeekdays() =>
        Enumerable
            .Range(1, 7)
            .Select(weekday => new BarberStatisticsWeekdayResponse(weekday, 0, 4, null))
            .ToArray();

    /// <summary>
    /// Собранный экран: настоящий ридер поверх кэша в памяти, подменённый API и местные часы.
    /// </summary>
    private sealed class Harness
    {
        public Harness(bool withOffline = true)
        {
            Clock = new FixedLocalTimeProvider(LocalNow);
            Cache = new InMemoryLocalCache(Clock);
            Connectivity = new FakeConnectivity();
            Session = new TokenSession(Store);

            var offline = withOffline
                ? new OfflineReader(Cache, Connectivity, Clock)
                : null;

            ViewModel = new BarberStatisticsViewModel(
                Api,
                Session,
                Clock,
                offline: offline);

            ViewModel.Initialize(BarberProfileId);
        }

        public FixedLocalTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public FakeConnectivity Connectivity { get; }

        public FakeBarberStatisticsApi Api { get; } = new();

        public FakeTokenStore Store { get; } = new();

        public TokenSession Session { get; }

        public BarberStatisticsViewModel ViewModel { get; }
    }

    /// <summary>
    /// Подменённый клиент статистики: запоминает период каждого чтения.
    /// </summary>
    private sealed class FakeBarberStatisticsApi : IBarberStatisticsApi
    {
        public Func<DateOnly, DateOnly, bool, CancellationToken, Task<BarberStatisticsResponse>> Get
        {
            get;
            set;
        } = static (_, _, _, _) => Task.FromException<BarberStatisticsResponse>(
            new InvalidOperationException("Чтение статистики не настроено."));

        public List<StatisticsRequest> Requests { get; } = [];

        public async Task<BarberStatisticsResponse> GetAsync(
            DateOnly from,
            DateOnly toDate,
            bool compare,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(new StatisticsRequest(from, toDate, compare));

            return await Get(from, toDate, compare, cancellationToken);
        }
    }

    /// <summary>
    /// Параметры чтения: период и режим сравнения, чтобы проверять, что ушло на сервер.
    /// </summary>
    /// <param name="From">Первый день периода.</param>
    /// <param name="To">Последний день периода.</param>
    /// <param name="Compare">Считался ли прошлый период.</param>
    private sealed record StatisticsRequest(DateOnly From, DateOnly To, bool Compare);

    /// <summary>
    /// Хранилище пары токенов в памяти: проверяется завершение сессии на <c>401</c>.
    /// </summary>
    private sealed class FakeTokenStore : ITokenStore
    {
        public StoredTokens? Tokens { get; set; }

        public Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Tokens);

        public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
        {
            Tokens = tokens;

            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Tokens = null;

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Подсказка о сети, которой управляет тест.
    /// </summary>
    private sealed class FakeConnectivity : IConnectivity
    {
        private bool _isOnline = true;

        public bool IsOnline
        {
            get => _isOnline;
            set
            {
                if (_isOnline == value)
                {
                    return;
                }

                _isOnline = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public event EventHandler? Changed;
    }

    /// <summary>
    /// Часы теста: UTC фиксирован, пояс — +05 без перехода на летнее время.
    /// </summary>
    /// <remarks>
    /// Общий <c>FixedTimeProvider</c> тестов переопределяет только UTC, а период статистики
    /// считается по местному дню устройства. Пояс +05 нужен, чтобы UTC-дата ещё была 14 ноября,
    /// а местная — уже 15-е: так тест видит, что окно строится по местному календарю.
    /// </remarks>
    private sealed class FixedLocalTimeProvider : TimeProvider
    {
        /// <summary>
        /// Пояс +05 без перехода: местное «сейчас» теста всегда на пять часов впереди UTC.
        /// </summary>
        private static readonly TimeZoneInfo FixedZone = TimeZoneInfo.CreateCustomTimeZone(
            "Test/Fixed+05",
            TimeSpan.FromHours(5),
            "Test +05",
            "Test +05");

        public FixedLocalTimeProvider(DateTimeOffset localNow) =>
            UtcNow = localNow.ToUniversalTime();

        /// <summary>
        /// Текущий момент в UTC; тест двигает его, чтобы проверить срок жизни кэша.
        /// </summary>
        public DateTimeOffset UtcNow { get; set; }

        public override TimeZoneInfo LocalTimeZone => FixedZone;

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
