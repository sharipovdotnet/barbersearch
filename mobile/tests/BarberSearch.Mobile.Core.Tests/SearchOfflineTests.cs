using System.Net;
using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.HairServices.GetHairServices;
using BarberSearch.Contracts.Reviews.GetReviews;
using BarberSearch.Contracts.Salons.GetSalonDirectory;
using BarberSearch.Contracts.Specializations.GetSpecializations;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.HairServices;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Location;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Офлайн-чтение экрана поиска: справочники фильтров, выдача по ключу и пометка о сохранённых
/// данных.
/// </summary>
/// <remarks>
/// Используется настоящий <see cref="OfflineReader"/> над кэшем в памяти с управляемыми часами:
/// так проверяется связка экрана с ридером, а не подменённый результат. Фейки API и аккаунта
/// приватные — общие тестовые хелперы и чужие фейки не меняются.
/// </remarks>
public sealed class SearchOfflineTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid SpecializationId = Guid.Parse("b1000000-0000-4000-8000-000000000001");
    private static readonly Guid HairServiceId = Guid.Parse("b1000000-0000-4000-8000-000000000002");
    private static readonly Guid BarberProfileId = Guid.Parse("b1000000-0000-4000-8000-000000000011");
    private static readonly Guid OtherBarberProfileId = Guid.Parse("b1000000-0000-4000-8000-000000000012");
    private static readonly Guid AccountUserId = Guid.Parse("b1000000-0000-4000-8000-000000000021");

    [Fact]
    public async Task SearchAsync_OfflineWithCachedPage_ShowsResultsAndNotice()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);
        var api = new FakeBarberSearchApi();

        await cache.WriteAsync(
            SearchViewModel.SearchResultsCacheKey(BarberSearchFilters.Empty),
            Page(Barber("Алиса")));

        var viewModel = Create(
            api,
            new OfflineReader(cache, new FakeConnectivity { IsOnline = false }, clock));

        await viewModel.SearchCommand.ExecuteAsync(null);

        var barber = Assert.Single(viewModel.Barbers);
        Assert.Equal("Алиса", barber.DisplayName);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Empty(api.SearchCalls);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
    }

    [Fact]
    public async Task SearchAsync_OfflineWithoutCache_ShowsExistingNetworkErrorWithoutNetwork()
    {
        var clock = new FixedTimeProvider(Now);
        var api = new FakeBarberSearchApi();
        var viewModel = Create(
            api,
            new OfflineReader(
                new InMemoryLocalCache(clock),
                new FakeConnectivity { IsOnline = false },
                clock));

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasError);
        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            viewModel.ErrorMessage);
        Assert.Empty(viewModel.Barbers);
        Assert.Empty(api.SearchCalls);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
    }

    [Fact]
    public async Task SearchAsync_TransportFailureWithCachedPage_ShowsCachedResultsAndNotice()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);
        var api = new FakeBarberSearchApi
        {
            Search = _ => Task.FromException<PagedResponse<BarberSearchItemResponse>>(
                new HttpRequestException("refused")),
        };

        await cache.WriteAsync(
            SearchViewModel.SearchResultsCacheKey(BarberSearchFilters.Empty),
            Page(Barber("Алиса")));

        var viewModel = Create(api, new OfflineReader(cache, new FakeConnectivity(), clock));

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal("Алиса", Assert.Single(viewModel.Barbers).DisplayName);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Single(api.SearchCalls);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
    }

    [Fact]
    public async Task SearchAsync_FreshOnlineResultAfterCachedOne_ClearsNotice()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);
        var key = SearchViewModel.SearchResultsCacheKey(BarberSearchFilters.Empty);

        await cache.WriteAsync(key, Page(Barber("Алиса")));

        var api = new FakeBarberSearchApi
        {
            Search = _ => Task.FromResult(Page(Barber("Борис"))),
        };
        var connectivity = new FakeConnectivity { IsOnline = false };
        var viewModel = Create(api, new OfflineReader(cache, connectivity, clock));

        await viewModel.SearchCommand.ExecuteAsync(null);
        Assert.True(viewModel.HasOfflineNotice);

        connectivity.IsOnline = true;

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal("Борис", Assert.Single(viewModel.Barbers).DisplayName);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Single(api.SearchCalls);

        var entry = await cache.ReadAsync<PagedResponse<BarberSearchItemResponse>>(key);

        Assert.NotNull(entry);
        Assert.Equal("Борис", Assert.Single(entry!.Value.Items).DisplayName);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task SearchAsync_TerminalFailureWithCachedPage_ShowsErrorWithoutNotice(
        HttpStatusCode status)
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);
        var api = new FakeBarberSearchApi
        {
            Search = _ => Task.FromException<PagedResponse<BarberSearchItemResponse>>(
                new BarberSearchApiException(status, "failure", [], new Dictionary<string, string[]>())),
        };

        await cache.WriteAsync(
            SearchViewModel.SearchResultsCacheKey(BarberSearchFilters.Empty),
            Page(Barber("Алиса")));

        var viewModel = Create(api, new OfflineReader(cache, new FakeConnectivity(), clock));

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Single(api.SearchCalls);
        Assert.Empty(viewModel.Barbers);
        Assert.True(viewModel.HasError);
        Assert.Equal("Не удалось загрузить мастеров.", viewModel.ErrorMessage);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
    }

    [Fact]
    public async Task SearchAsync_CachedPageExpired_ShowsNetworkError()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);
        var api = new FakeBarberSearchApi();

        await cache.WriteAsync(
            SearchViewModel.SearchResultsCacheKey(BarberSearchFilters.Empty),
            Page(Barber("Алиса")));

        clock.Now = Now + CacheDurations.SearchResults + TimeSpan.FromSeconds(1);

        var viewModel = Create(
            api,
            new OfflineReader(cache, new FakeConnectivity { IsOnline = false }, clock),
            timeProvider: clock);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasError);
        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            viewModel.ErrorMessage);
        Assert.Empty(viewModel.Barbers);
        Assert.Empty(api.SearchCalls);
        Assert.False(viewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedCatalogs_BuildsFiltersAndShowsEarliestSavedAt()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);

        var specializationsSavedAt = Now - TimeSpan.FromHours(2);
        clock.Now = specializationsSavedAt;

        IReadOnlyList<SpecializationResponse> specializations =
            [new SpecializationResponse(SpecializationId, "Классика", null)];
        await cache.WriteAsync(CacheKeys.Public(CacheKeys.Specializations), specializations);

        clock.Now = Now - TimeSpan.FromMinutes(30);

        IReadOnlyList<HairServiceResponse> hairServices =
            [new HairServiceResponse(HairServiceId, "Стрижка", ServiceCategory.Haircut, 40, null, SpecializationId)];
        await cache.WriteAsync(CacheKeys.Public(CacheKeys.HairServices), hairServices);

        clock.Now = Now;

        var api = new FakeBarberSearchApi();
        var viewModel = Create(
            api,
            new OfflineReader(cache, new FakeConnectivity { IsOnline = false }, clock),
            timeProvider: clock);

        await viewModel.InitializeAsync();

        Assert.Equal(
            "Классика",
            Assert.Single(viewModel.SpecializationGroups.SelectMany(group => group)).DisplayText);
        Assert.Equal(
            "Стрижка",
            Assert.Single(viewModel.HairServiceGroups.SelectMany(group => group)).DisplayText);
        Assert.Equal(0, api.SpecializationCalls);
        Assert.Equal(0, api.HairServiceCalls);
        Assert.False(viewModel.HasCatalogsError);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(specializationsSavedAt), viewModel.OfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCachedCatalogs_ShowsExistingErrorWithoutNetwork()
    {
        var clock = new FixedTimeProvider(Now);
        var api = new FakeBarberSearchApi();
        var viewModel = Create(
            api,
            new OfflineReader(new InMemoryLocalCache(clock), new FakeConnectivity { IsOnline = false }, clock),
            timeProvider: clock);

        await viewModel.InitializeAsync();

        Assert.True(viewModel.HasCatalogsError);
        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            viewModel.CatalogsErrorText);
        Assert.Equal(0, api.SpecializationCalls);
        Assert.Equal(0, api.HairServiceCalls);
        Assert.Empty(viewModel.SpecializationGroups);
        Assert.Empty(viewModel.HairServiceGroups);
        Assert.False(viewModel.IsCatalogsLoading);
        Assert.False(viewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task SearchAsync_OfflineWithCachedCatalogsOnly_KeepsCatalogNoticeAndShowsNetworkError()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);
        var catalogSavedAt = Now - TimeSpan.FromHours(1);
        clock.Now = catalogSavedAt;

        IReadOnlyList<SpecializationResponse> specializations =
            [new SpecializationResponse(SpecializationId, "Классика", null)];
        IReadOnlyList<HairServiceResponse> hairServices =
            [new HairServiceResponse(HairServiceId, "Стрижка", ServiceCategory.Haircut, 40, null, SpecializationId)];
        await cache.WriteAsync(CacheKeys.Public(CacheKeys.Specializations), specializations);
        await cache.WriteAsync(CacheKeys.Public(CacheKeys.HairServices), hairServices);

        clock.Now = Now;

        var api = new FakeBarberSearchApi();
        var viewModel = Create(
            api,
            new OfflineReader(cache, new FakeConnectivity { IsOnline = false }, clock),
            timeProvider: clock);

        await viewModel.InitializeAsync();
        Assert.True(viewModel.HasOfflineNotice);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasError);
        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            viewModel.ErrorMessage);
        Assert.Empty(viewModel.Barbers);
        Assert.Empty(api.SearchCalls);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(catalogSavedAt), viewModel.OfflineNotice);
    }

    [Fact]
    public async Task SearchAsync_WithoutOfflineReader_UsesApiAsBefore()
    {
        var api = new FakeBarberSearchApi
        {
            Specializations = [new SpecializationResponse(SpecializationId, "Классика", null)],
            HairServices =
            [
                new HairServiceResponse(
                    HairServiceId,
                    "Стрижка",
                    ServiceCategory.Haircut,
                    40,
                    null,
                    SpecializationId),
            ],
            Search = _ => Task.FromResult(Page(Barber("Алиса"))),
        };
        var viewModel = Create(api);

        await viewModel.InitializeAsync();
        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(1, api.SpecializationCalls);
        Assert.Equal(1, api.HairServiceCalls);
        Assert.Single(api.SearchCalls);
        Assert.Equal("Алиса", Assert.Single(viewModel.Barbers).DisplayName);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
    }

    [Fact]
    public async Task SearchAsync_OfflineOwnProfileCached_ExcludesOwnCardAndUsesSearchNotice()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);

        clock.Now = Now - TimeSpan.FromHours(3);
        await cache.WriteAsync(
            CacheKeys.User(CacheKeys.AuthMe),
            new MeResponse(AccountUserId, "barber@example.com", "Barber", BarberProfileId, true));

        clock.Now = Now - TimeSpan.FromHours(1);
        await cache.WriteAsync(
            SearchViewModel.SearchResultsCacheKey(BarberSearchFilters.Empty),
            Page(Barber("Я", BarberProfileId), Barber("Алиса", OtherBarberProfileId)));

        clock.Now = Now;

        var account = new FakeAccountApi
        {
            Me = () => Task.FromException<MeResponse>(new InvalidOperationException("Сеть недоступна.")),
        };
        var session = new TokenSession(new FakeTokenStore
        {
            Tokens = new StoredTokens("access-1", "refresh-1"),
        });

        var viewModel = Create(
            new FakeBarberSearchApi(),
            new OfflineReader(cache, new FakeConnectivity { IsOnline = false }, clock),
            account,
            session,
            clock);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(0, account.Calls);
        Assert.Equal("Алиса", Assert.Single(viewModel.Barbers).DisplayName);
        Assert.DoesNotContain(viewModel.Barbers, barber => barber.Id == BarberProfileId);
        Assert.False(viewModel.HasError);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now - TimeSpan.FromHours(1)), viewModel.OfflineNotice);
    }

    [Fact]
    public async Task SearchAsync_OnlineOwnProfileCached_DoesNotAddNoticeByItself()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);

        clock.Now = Now - TimeSpan.FromHours(2);
        await cache.WriteAsync(
            CacheKeys.User(CacheKeys.AuthMe),
            new MeResponse(AccountUserId, "barber@example.com", "Barber", BarberProfileId, true));
        clock.Now = Now;

        var account = new FakeAccountApi
        {
            Me = () => Task.FromException<MeResponse>(new HttpRequestException("refused")),
        };
        var api = new FakeBarberSearchApi
        {
            Search = _ => Task.FromResult(
                Page(Barber("Я", BarberProfileId), Barber("Алиса", OtherBarberProfileId))),
        };
        var session = new TokenSession(new FakeTokenStore
        {
            Tokens = new StoredTokens("access-1", "refresh-1"),
        });

        var viewModel = Create(
            api,
            new OfflineReader(cache, new FakeConnectivity(), clock),
            account,
            session,
            clock);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Single(api.SearchCalls);
        Assert.Equal(1, account.Calls);
        Assert.Equal("Алиса", Assert.Single(viewModel.Barbers).DisplayName);
        Assert.False(viewModel.HasError);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
    }

    [Fact]
    public void SearchResultsCacheKey_SameFilters_ReturnsSameKey()
    {
        var key = SearchViewModel.SearchResultsCacheKey(AllFilters());
        var sameKey = SearchViewModel.SearchResultsCacheKey(AllFilters());

        Assert.Equal(key, sameKey);
        Assert.StartsWith(CacheKeys.Public("search:"), key, StringComparison.Ordinal);
        Assert.Contains("date=2026-12-05", key, StringComparison.Ordinal);
        Assert.Contains("time=14:30", key, StringComparison.Ordinal);
        Assert.Contains("latitude=56.8389", key, StringComparison.Ordinal);
        Assert.Contains("longitude=60.6057", key, StringComparison.Ordinal);
        Assert.Contains("salonType=Barbershop", key, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchResultsCacheKey_DifferentFilters_ReturnsDifferentKey()
    {
        var filters = AllFilters();
        var key = SearchViewModel.SearchResultsCacheKey(filters);

        var variants = new[]
        {
            filters with { City = "Екатеринбург" },
            filters with { Date = filters.Date!.Value.AddDays(1) },
            filters with { Time = new TimeOnly(15, 0) },
            filters with { SpecializationId = Guid.Parse("b1000000-0000-4000-8000-0000000000f1") },
            filters with { HairServiceId = Guid.Parse("b1000000-0000-4000-8000-0000000000f2") },
            filters with { AdditionalService = "усы" },
            filters with { SalonType = SalonType.BeautySalon },
            filters with { Latitude = 55.1 },
            filters with { Longitude = 61.1 },
        };

        foreach (var variant in variants)
        {
            Assert.NotEqual(key, SearchViewModel.SearchResultsCacheKey(variant));
        }

        Assert.NotEqual(key, SearchViewModel.SearchResultsCacheKey(filters, pageSize: 10));
    }

    private static BarberSearchFilters AllFilters() => new()
    {
        City = "Тюмень",
        Date = new DateOnly(2026, 12, 5),
        Time = new TimeOnly(14, 30),
        SpecializationId = SpecializationId,
        HairServiceId = HairServiceId,
        AdditionalService = "борода",
        SalonType = SalonType.Barbershop,
        Latitude = 56.8389,
        Longitude = 60.6057,
    };

    private static SearchViewModel Create(
        FakeBarberSearchApi api,
        IOfflineReader? offline = null,
        IAccountApi? accountApi = null,
        TokenSession? session = null,
        TimeProvider? timeProvider = null) =>
        new(
            api,
            new FakeLocationService(),
            timeProvider ?? new FixedTimeProvider(Now),
            new CitySuggestions(api, static (_, _) => Task.CompletedTask),
            new FakeCityLocator(),
            accountApi: accountApi,
            session: session,
            offline: offline);

    private static PagedResponse<BarberSearchItemResponse> Page(params BarberSearchItemResponse[] items) =>
        new(items, NextCursor: null);

    private static BarberSearchItemResponse Barber(string displayName, Guid? id = null) => new(
        id ?? Guid.CreateVersion7(),
        displayName,
        Grade.SeniorBarber,
        7,
        [Language.Ru],
        4.5m,
        12,
        IsVerified: true,
        Guid.CreateVersion7(),
        "Барбершоп на Ленина",
        "Тюмень",
        PlaceKind.Salon,
        ["борода"],
        null,
        null);

    /// <summary>
    /// Часы, которые тест переводит вручную: срок жизни кэша проверяется без ожидания.
    /// </summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => Now;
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
    /// Геопозиция недоступна: поиск идёт без координат, как у большинства прежних тестов.
    /// </summary>
    private sealed class FakeLocationService : ILocationService
    {
        public Task<LocationResult> GetPositionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(LocationResult.Unavailable());
    }

    /// <summary>
    /// Геокодер город не знает: автоподстановка даёт «Москву» по умолчанию.
    /// </summary>
    private sealed class FakeCityLocator : ICityLocator
    {
        public Task<string?> GetCityAsync(
            GeoPosition position,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
    }

    /// <summary>
    /// Подменённое API поиска: отдаёт заданные ответы и запоминает, ходил ли экран в сеть.
    /// </summary>
    private sealed class FakeBarberSearchApi : IBarberSearchApi
    {
        public Func<CancellationToken, Task<PagedResponse<BarberSearchItemResponse>>> Search { get; set; } =
            _ => Task.FromResult(Page());

        public IReadOnlyList<SpecializationResponse> Specializations { get; set; } = [];

        public IReadOnlyList<HairServiceResponse> HairServices { get; set; } = [];

        public Exception? CatalogFailure { get; set; }

        public List<BarberSearchFilters> SearchCalls { get; } = [];

        public int SpecializationCalls { get; private set; }

        public int HairServiceCalls { get; private set; }

        public Task<PagedResponse<BarberSearchItemResponse>> SearchBarbersAsync(
            BarberSearchFilters filters,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default)
        {
            SearchCalls.Add(filters);

            return Search(cancellationToken);
        }

        public Task<IReadOnlyList<SpecializationResponse>> GetSpecializationsAsync(
            CancellationToken cancellationToken = default)
        {
            SpecializationCalls++;

            return CatalogFailure is null
                ? Task.FromResult(Specializations)
                : Task.FromException<IReadOnlyList<SpecializationResponse>>(CatalogFailure);
        }

        public Task<IReadOnlyList<HairServiceResponse>> GetHairServicesAsync(
            CancellationToken cancellationToken = default)
        {
            HairServiceCalls++;

            return CatalogFailure is null
                ? Task.FromResult(HairServices)
                : Task.FromException<IReadOnlyList<HairServiceResponse>>(CatalogFailure);
        }

        public Task<IReadOnlyList<CitySuggestionResponse>> GetCitySuggestionsAsync(
            string query,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CitySuggestionResponse>>([]);

        public Task<BarberProfileResponse> GetBarberProfileAsync(
            Guid id,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не читает карточку мастера.");

        public Task<BarberSlotsResponse> GetSlotsAsync(
            Guid barberProfileId,
            DateOnly slotDate,
            Guid? hairServiceId,
            Guid? salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не читает свободное время.");

        public Task<PagedResponse<ReviewResponse>> GetReviewsAsync(
            Guid barberProfileId,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не читает отзывы.");

        public Task<IReadOnlyList<SalonDirectoryItemResponse>> SearchSalonsAsync(
            string? city,
            string? search,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не читает каталог салонов.");
    }

    /// <summary>
    /// Подменённый аккаунт: <c>/me</c> отвечает заданно или падает; число вызовов видно тесту.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public Func<Task<MeResponse>> Me { get; set; } = () => Task.FromResult(
            new MeResponse(AccountUserId, "client@example.com", "Customer", null, true));

        public int Calls { get; private set; }

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default)
        {
            Calls++;

            return Me();
        }

        public Task<BarberSearch.Contracts.Users.Me.MyProfileResponse> GetMyProfileAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не читает профиль аккаунта.");

        public Task UpdateProfileAsync(
            Guid userId,
            string firstName,
            string lastName,
            string? phoneNumber,
            string? avatarUrl,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null,
            string? telegramUsername = null,
             string? maxUsername = null) =>
            throw new NotSupportedException("Поиск не правит профиль аккаунта.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не подтверждает email.");
    }

    /// <summary>
    /// Подменённое хранилище пары: вход задаётся тестом.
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
}
