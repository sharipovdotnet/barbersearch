using System.Net;
using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Bookings.CreateBooking;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.HairServices.GetHairServices;
using BarberSearch.Contracts.Reviews.GetReviews;
using BarberSearch.Contracts.Specializations.GetSpecializations;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.HairServices;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Bookings;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Офлайн-чтение карточки мастера: профиль и первая страница отзывов из кэша, пометка и
/// сохранение прежнего поведения без кэша.
/// </summary>
/// <remarks>
/// Сеть — настоящий <see cref="OfflineReader"/> поверх <see cref="InMemoryLocalCache"/> с
/// подменёнными сетью и часами: проверяется именно то, что экран получает из кэша, а что
/// продолжает спрашивать у API. Слоты, бронь и действия с избранным в кэш не пишутся, поэтому
/// их отказы оставляют сохранённые профиль и отзывы на экране.
/// </remarks>
public sealed class BarberCardOfflineTests
{
    private static readonly Guid ProfileId = Guid.Parse("9e400000-0000-4000-8000-000000000001");
    private static readonly Guid MoscowSalonId = Guid.Parse("9e400000-0000-4000-8000-000000000002");
    private static readonly Guid HairServiceId = Guid.Parse("9e400000-0000-4000-8000-000000000003");
    private static readonly Guid BarberServiceId = Guid.Parse("9e400000-0000-4000-8000-000000000004");
    private static readonly Guid ServiceSpecializationId = Guid.Parse("9e400000-0000-4000-8000-000000000005");
    private static readonly Guid UserId = Guid.Parse("9e400000-0000-4000-8000-000000000006");

    private static readonly DateTimeOffset Now = new(2026, 11, 14, 22, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ReviewInstant = new(2026, 11, 14, 22, 30, 0, TimeSpan.Zero);

    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string ProfileLoadFailedText = "Не удалось загрузить профиль мастера.";

    [Fact]
    public async Task InitializeAsync_OfflineCachedProfile_ShowsProfileAndNotice()
    {
        var online = new Harness();
        await online.ViewModel.InitializeAsync(ProfileId);

        Assert.False(online.ViewModel.HasOfflineNotice);

        using var offline = new Harness(online.Cache, online.Time, online.Connectivity);
        offline.GoOffline();

        await offline.ViewModel.InitializeAsync(ProfileId);

        Assert.True(offline.ViewModel.HasProfile);
        Assert.Equal("Тимур Мастеров", offline.ViewModel.DisplayName);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), offline.ViewModel.OfflineNotice);
        Assert.False(offline.ViewModel.HasLoadError);
        Assert.Equal(0, offline.Api.ProfileCalls);
        Assert.Single(offline.ViewModel.Reviews.Items);
        Assert.False(offline.ViewModel.Reviews.HasFirstError);
        Assert.True(offline.ViewModel.Favorite.IsAvailable);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCache_ShowsExistingNetworkError()
    {
        using var harness = new Harness(online: false);
        harness.GoOffline();

        await harness.ViewModel.InitializeAsync(ProfileId);

        Assert.False(harness.ViewModel.HasProfile);
        Assert.False(harness.ViewModel.IsNotFound);
        Assert.Equal(NetworkText, harness.ViewModel.LoadErrorText);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(0, harness.Api.ProfileCalls);
        Assert.Empty(harness.Api.SlotsCalls);
    }

    [Fact]
    public async Task InitializeAsync_ExpiredProfileCache_ShowsExistingNetworkError()
    {
        var online = new Harness();
        await online.ViewModel.InitializeAsync(ProfileId);

        online.Time.Now = Now.AddDays(7).AddMinutes(1);

        using var offline = new Harness(online.Cache, online.Time, online.Connectivity);
        offline.GoOffline();

        await offline.ViewModel.InitializeAsync(ProfileId);

        Assert.False(offline.ViewModel.HasProfile);
        Assert.Equal(NetworkText, offline.ViewModel.LoadErrorText);
        Assert.False(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(0, offline.Api.ProfileCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineCachedProfile_SlotsFailureKeepsProfileAndNotice()
    {
        var online = new Harness();
        await online.ViewModel.InitializeAsync(ProfileId);

        using var offline = new Harness(online.Cache, online.Time, online.Connectivity);
        offline.GoOffline();

        await offline.ViewModel.InitializeAsync(ProfileId);

        Assert.True(offline.ViewModel.HasProfile);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), offline.ViewModel.OfflineNotice);
        Assert.True(offline.ViewModel.HasSlotsError);
        Assert.Equal(NetworkText, offline.ViewModel.SlotsErrorText);
        Assert.Empty(offline.ViewModel.Slots);
        Assert.Single(offline.Api.SlotsCalls);
        Assert.Single(offline.ViewModel.Reviews.Items);
        Assert.False(offline.ViewModel.Reviews.HasFirstError);
    }

    [Fact]
    public async Task InitializeAsync_OnlineReviewsFailureWithCache_ShowsCachedReviewsWithNotice()
    {
        using var harness = new Harness();
        var reviewsAt = Now.AddHours(-2);

        await WriteAtAsync(
            harness,
            reviewsAt,
            CacheKeys.Public(CacheKeys.BarberReviews(ProfileId)),
            new PagedResponse<ReviewResponse>([Review()], NextCursor: null));

        harness.Time.Now = Now;
        harness.Api.Reviews = (_, _, _) => Task.FromException<PagedResponse<ReviewResponse>>(
            new HttpRequestException("server down"));

        await harness.ViewModel.InitializeAsync(ProfileId);

        Assert.True(harness.ViewModel.HasProfile);
        Assert.Equal(1, harness.Api.ProfileCalls);
        Assert.Single(harness.ViewModel.Reviews.Items);
        Assert.False(harness.ViewModel.Reviews.HasFirstError);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(reviewsAt), harness.ViewModel.OfflineNotice);
        Assert.Single(harness.Api.ReviewCalls);
    }

    [Fact]
    public async Task InitializeAsync_OnlineFavoritesFailureWithCache_ShowsHeartAndNotice()
    {
        using var harness = new Harness();
        var favoritesAt = Now.AddHours(-3);

        await WriteAtAsync(
            harness,
            favoritesAt,
            CacheKeys.User(CacheKeys.Favorites),
            new MyFavoritesResponse([FavoriteOf()]));

        harness.Time.Now = Now;
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            new HttpRequestException("server down"));

        await harness.ViewModel.InitializeAsync(ProfileId);

        Assert.True(harness.ViewModel.Favorite.IsAvailable);
        Assert.True(harness.ViewModel.Favorite.IsFavorite);
        Assert.Equal(favoritesAt, harness.ViewModel.Favorite.OfflineSavedAt);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(favoritesAt), harness.ViewModel.OfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_CachedParts_NoticeUsesOldestShownSavedAt()
    {
        using var harness = new Harness(online: false);
        harness.GoOffline();

        var authAt = new DateTimeOffset(2026, 11, 14, 10, 0, 0, TimeSpan.Zero);
        var profileAt = new DateTimeOffset(2026, 11, 14, 11, 0, 0, TimeSpan.Zero);
        var reviewsAt = new DateTimeOffset(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
        var favoritesAt = new DateTimeOffset(2026, 11, 14, 13, 0, 0, TimeSpan.Zero);

        await WriteAtAsync(harness, authAt, CacheKeys.User(CacheKeys.AuthMe), MeResponse());
        await WriteAtAsync(
            harness,
            profileAt,
            CacheKeys.Public(CacheKeys.BarberProfile(ProfileId)),
            ProfileResponse());
        await WriteAtAsync(
            harness,
            reviewsAt,
            CacheKeys.Public(CacheKeys.BarberReviews(ProfileId)),
            new PagedResponse<ReviewResponse>([Review()], NextCursor: null));
        await WriteAtAsync(
            harness,
            favoritesAt,
            CacheKeys.User(CacheKeys.Favorites),
            new MyFavoritesResponse([FavoriteOf()]));

        harness.Time.Now = new DateTimeOffset(2026, 11, 14, 14, 0, 0, TimeSpan.Zero);

        await harness.ViewModel.InitializeAsync(ProfileId);

        // Вспомогательное /me старше всего остального, но пометку оно не включает: самая ранняя
        // дата считается только по показанным данным — профилю, отзывам и избранному.
        Assert.True(harness.ViewModel.Favorite.IsAvailable);
        Assert.True(harness.ViewModel.Favorite.IsFavorite);
        Assert.Single(harness.ViewModel.Reviews.Items);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(profileAt), harness.ViewModel.OfflineNotice);
    }

    [Fact]
    public async Task RetryLoadCommand_AfterOfflineCachedLoad_FreshSuccessClearsNotice()
    {
        var online = new Harness();
        await online.ViewModel.InitializeAsync(ProfileId);

        using var offline = new Harness(online.Cache, online.Time, online.Connectivity);
        offline.GoOffline();

        await offline.ViewModel.InitializeAsync(ProfileId);

        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal("Тимур Мастеров", offline.ViewModel.DisplayName);

        offline.GoOnline();
        offline.Api.Profile = _ => Task.FromResult(ProfileResponse(displayName: "Свежий Мастер"));

        await offline.ViewModel.RetryLoadCommand.ExecuteAsync(null);

        Assert.True(offline.ViewModel.HasProfile);
        Assert.Equal("Свежий Мастер", offline.ViewModel.DisplayName);
        Assert.False(offline.ViewModel.HasOfflineNotice);
        Assert.Null(offline.ViewModel.OfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_ProfileNotFoundWithCache_DoesNotUseCache()
    {
        using var harness = new Harness();
        await WriteAtAsync(
            harness,
            Now.AddHours(-1),
            CacheKeys.Public(CacheKeys.BarberProfile(ProfileId)),
            ProfileResponse());

        harness.Time.Now = Now;
        harness.Api.Profile = _ => Task.FromException<BarberProfileResponse>(
            ApiError(HttpStatusCode.NotFound, ApiErrorCodes.BarberProfile.NotFound));

        await harness.ViewModel.InitializeAsync(ProfileId);

        Assert.True(harness.ViewModel.IsNotFound);
        Assert.False(harness.ViewModel.HasProfile);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.ProfileCalls);
    }

    [Fact]
    public async Task InitializeAsync_ProfileUnauthorizedWithCache_DoesNotUseCache()
    {
        using var harness = new Harness();
        await WriteAtAsync(
            harness,
            Now.AddHours(-1),
            CacheKeys.Public(CacheKeys.BarberProfile(ProfileId)),
            ProfileResponse());

        harness.Time.Now = Now;
        harness.Api.Profile = _ => Task.FromException<BarberProfileResponse>(
            ApiError(HttpStatusCode.Unauthorized, ApiErrorCodes.Auth.Unauthorized));

        await harness.ViewModel.InitializeAsync(ProfileId);

        Assert.False(harness.ViewModel.IsNotFound);
        Assert.False(harness.ViewModel.HasProfile);
        Assert.True(harness.ViewModel.HasLoadError);
        Assert.Equal(ProfileLoadFailedText, harness.ViewModel.LoadErrorText);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.ProfileCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineNull_KeepsNetworkFailureBehavior()
    {
        using var harness = new Harness(online: false, withReader: false);
        harness.GoOffline();

        await harness.ViewModel.InitializeAsync(ProfileId);

        Assert.False(harness.ViewModel.HasProfile);
        Assert.Equal(NetworkText, harness.ViewModel.LoadErrorText);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.ProfileCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineNull_OnlineSuccess_DoesNotWriteCache()
    {
        using var harness = new Harness(withReader: false);

        await harness.ViewModel.InitializeAsync(ProfileId);

        Assert.True(harness.ViewModel.HasProfile);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.ProfileCalls);
        Assert.Null(await harness.Cache.ReadAsync<BarberProfileResponse>(
            CacheKeys.Public(CacheKeys.BarberProfile(ProfileId))));
        Assert.Null(await harness.Cache.ReadAsync<PagedResponse<ReviewResponse>>(
            CacheKeys.Public(CacheKeys.BarberReviews(ProfileId))));
        Assert.Null(await harness.Cache.ReadAsync<MeResponse>(
            CacheKeys.User(CacheKeys.AuthMe)));
        Assert.Null(await harness.Cache.ReadAsync<MyFavoritesResponse>(
            CacheKeys.User(CacheKeys.Favorites)));
    }

    [Fact]
    public async Task NextPageCommand_OfflineBeyondCachedFirstPage_ShowsExistingErrorAndKeepsRows()
    {
        var online = new Harness();
        online.Api.Reviews = (_, _, _) => Task.FromResult(
            new PagedResponse<ReviewResponse>([Review()], NextCursor: "c1"));
        await online.ViewModel.InitializeAsync(ProfileId);

        using var offline = new Harness(online.Cache, online.Time, online.Connectivity);
        offline.GoOffline();

        await offline.ViewModel.InitializeAsync(ProfileId);

        Assert.Single(offline.ViewModel.Reviews.Items);
        Assert.True(offline.ViewModel.Reviews.CanGoNext);
        Assert.Empty(offline.Api.ReviewCalls);

        await offline.ViewModel.Reviews.NextPageCommand.ExecuteAsync(null);

        // Кэшируется только первая страница: «Дальше» без сети упирается в прежнюю ошибку
        // догрузки, а строки и пометка остаются на экране.
        Assert.Single(offline.ViewModel.Reviews.Items);
        Assert.True(offline.ViewModel.Reviews.HasPageError);
        Assert.Equal(NetworkText, offline.ViewModel.Reviews.PageErrorText);
        var request = Assert.Single(offline.Api.ReviewCalls);
        Assert.Equal("c1", request.Cursor);
        Assert.True(offline.ViewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task ToggleFavoriteCommand_Offline_KeepsCachedStateCacheAndNotice()
    {
        var online = new Harness();
        online.Favorites.List = () => Task.FromResult(new MyFavoritesResponse([FavoriteOf()]));
        await online.ViewModel.InitializeAsync(ProfileId);

        using var offline = new Harness(online.Cache, online.Time, online.Connectivity);
        offline.GoOffline();

        await offline.ViewModel.InitializeAsync(ProfileId);

        Assert.True(offline.ViewModel.Favorite.IsFavorite);
        Assert.True(offline.ViewModel.HasOfflineNotice);

        await offline.ViewModel.Favorite.ToggleCommand.ExecuteAsync(null);

        Assert.True(offline.ViewModel.Favorite.IsFavorite);
        Assert.Equal(NetworkText, offline.ViewModel.Favorite.ErrorText);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Single(offline.Favorites.RemoveCalls);

        var entry = await offline.Cache.ReadAsync<MyFavoritesResponse>(
            CacheKeys.User(CacheKeys.Favorites));

        Assert.NotNull(entry);
        Assert.Single(entry!.Value.Items);
        Assert.Equal(Now, entry.SavedAt);
    }

    /// <summary>
    /// Кладёт значение в кэш в заданный момент: сохранённые даты показывают, какую из них
    /// видит пометка.
    /// </summary>
    private static async Task WriteAtAsync<T>(
        Harness harness,
        DateTimeOffset at,
        string key,
        T value)
    {
        harness.Time.Now = at;

        await harness.Cache.WriteAsync(key, value);
    }

    private static BarberProfileResponse ProfileResponse(
        Guid? id = null,
        string displayName = "Тимур Мастеров",
        int reviewsCount = 1) =>
        new(
            id ?? ProfileId,
            Guid.CreateVersion7(),
            null,
            displayName,
            Grade.SeniorBarber,
            null,
            5,
            [],
            [],
            4.8m,
            reviewsCount,
            [],
            [],
            [],
            [],
            string.Empty,
            true,
            true,
            [Service()],
            [Salon()],
            [],
            [],
            [],
            0,
            null,
            TelegramUsername: null,
            IsTelegramUsernameVerified: false,
            MaxUsername: null);

    private static BarberProfileServiceResponse Service() =>
        new(
            BarberServiceId,
            HairServiceId,
            "Стрижка",
            ServiceCategory.Haircut,
            40,
            2400m,
            40,
            true,
            ServiceSpecializationId,
            "Фейд");

    private static BarberProfileSalonResponse Salon() =>
        new(
            Guid.CreateVersion7(),
            MoscowSalonId,
            "E2E Studio",
            "ул. Ленина, 1",
            "Москва",
            "Россия",
            "Europe/Moscow",
            PlaceKind.Salon,
            true,
            []);

    private static BarberSlotsResponse SlotsResponse(DateOnly date, Guid salonId) =>
        new(
            ProfileId,
            salonId,
            null,
            null,
            date,
            "Europe/Moscow",
            new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(3)),
            new DateTimeOffset(date.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(3)),
            30,
            true,
            []);

    private static ReviewResponse Review() =>
        new(
            Guid.CreateVersion7(),
            ProfileId,
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Rating: 5,
            "Текст",
            IsPublished: true,
            ReviewInstant,
            ReviewInstant);

    private static FavoriteBarberResponse FavoriteOf() =>
        new(
            ProfileId,
            "Тимур Мастеров",
            null,
            Grade.SeniorBarber,
            4.8m,
            1,
            true,
            true,
            "E2E Studio",
            "Москва",
            PlaceKind.Salon,
            Now);

    private static MeResponse MeResponse() =>
        new(UserId, "client@example.com", "Customer", null, true);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, params string[] codes) =>
        new(statusCode, "Request failed.", codes, new Dictionary<string, string[]>());

    /// <summary>
    /// Часы для расчёта срока жизни кэша: тест переставляет «сейчас» сам.
    /// </summary>
    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// Подсказка о сети: офлайн-тест переключает её вручную.
    /// </summary>
    private sealed class FakeConnectivity : IConnectivity
    {
        public bool IsOnline { get; set; }

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }

    /// <summary>
    /// Подменённый клиент публичных чтений: профиль, слоты и отзывы задаются тестом.
    /// </summary>
    private sealed class FakeBarberApi : IBarberSearchApi
    {
        public Func<Guid, Task<BarberProfileResponse>> Profile { get; set; } =
            _ => Task.FromResult(ProfileResponse());

        public Func<DateOnly, Guid?, Guid?, Task<BarberSlotsResponse>> Slots { get; set; } =
            (date, _, salonId) => Task.FromResult(SlotsResponse(date, salonId ?? MoscowSalonId));

        public Func<Guid, string?, int?, Task<PagedResponse<ReviewResponse>>> Reviews { get; set; } =
            (_, _, _) => Task.FromResult(
                new PagedResponse<ReviewResponse>([Review()], NextCursor: null));

        public int ProfileCalls { get; private set; }

        public List<SlotsRequest> SlotsCalls { get; } = [];

        public List<ReviewsRequest> ReviewCalls { get; } = [];

        public Task<BarberProfileResponse> GetBarberProfileAsync(
            Guid id,
            CancellationToken cancellationToken = default)
        {
            ProfileCalls++;

            return Profile(id);
        }

        public Task<BarberSlotsResponse> GetSlotsAsync(
            Guid barberProfileId,
            DateOnly slotDate,
            Guid? hairServiceId,
            Guid? salonId,
            CancellationToken cancellationToken = default)
        {
            SlotsCalls.Add(new SlotsRequest(slotDate, hairServiceId, salonId));

            return Slots(slotDate, hairServiceId, salonId);
        }

        public Task<PagedResponse<ReviewResponse>> GetReviewsAsync(
            Guid barberProfileId,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default)
        {
            ReviewCalls.Add(new ReviewsRequest(barberProfileId, cursor, pageSize));

            return Reviews(barberProfileId, cursor, pageSize);
        }

        public Task<PagedResponse<BarberSearchItemResponse>> SearchBarbersAsync(
            BarberSearchFilters filters,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не ищет мастеров.");

        public Task<IReadOnlyList<SpecializationResponse>> GetSpecializationsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает справочник специализаций.");

        public Task<IReadOnlyList<HairServiceResponse>> GetHairServicesAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает справочник услуг.");

        public Task<IReadOnlyList<CitySuggestionResponse>> GetCitySuggestionsAsync(
            string query,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает подсказки города.");

        public Task<IReadOnlyList<BarberSearch.Contracts.Salons.GetSalonDirectory.SalonDirectoryItemResponse>>
            SearchSalonsAsync(
                string? city,
                string? search,
                CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает каталог салонов.");
    }

    /// <summary>
    /// Подменённый клиент брони: карточка только создаёт бронь, остальное ей не нужно.
    /// </summary>
    private sealed class FakeBookingsApi : IBookingsApi
    {
        public Task<Guid> CreateBookingAsync(
            CreateBookingRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Офлайн-тесты карточки не создают бронь.");

        public Task<PagedResponse<BookingResponse>> GetBookingsAsync(
            BookingScope scope,
            Guid userId,
            string? cursor = null,
            int pageSize = 20,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает список записей.");

        public Task CancelBookingAsync(
            Guid bookingId,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null) =>
            throw new NotSupportedException("Карточка не отменяет записи.");

        public Task<BarberSlotsResponse> GetRescheduleSlotsAsync(
            Guid bookingId,
            DateOnly slotDate,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не переносит записи.");

        public Task RescheduleBookingAsync(
            Guid bookingId,
            DateTimeOffset startAt,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null,
            DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException("Карточка не переносит записи.");
    }

    /// <summary>
    /// Подменённый аккаунт: <c>/me</c> для кнопки избранного, остальное карточке не нужно.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public Func<Task<MeResponse>> Me { get; set; } = () => Task.FromResult(MeResponse());

        public int Calls { get; private set; }

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default)
        {
            Calls++;

            return Me();
        }

        public Task<MyProfileResponse> GetMyProfileAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает профиль аккаунта.");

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
            throw new NotSupportedException("Карточка не правит профиль аккаунта.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не подтверждает email.");
    }

    /// <summary>
    /// Подменённое избранное: список, добавление и удаление задаются тестом.
    /// </summary>
    private sealed class FakeFavoritesApi : IFavoritesApi
    {
        public Func<Task<MyFavoritesResponse>> List { get; set; } =
            () => Task.FromResult(new MyFavoritesResponse([]));

        public Func<Guid, Guid, Task> Add { get; set; } = (_, _) => Task.CompletedTask;

        public Func<Guid, Guid, Task> Remove { get; set; } = (_, _) => Task.CompletedTask;

        public int ListCalls { get; private set; }

        public List<(Guid UserId, Guid BarberProfileId)> AddCalls { get; } = [];

        public List<(Guid UserId, Guid BarberProfileId)> RemoveCalls { get; } = [];

        public Task<MyFavoritesResponse> GetFavoritesAsync(
            CancellationToken cancellationToken = default)
        {
            ListCalls++;

            return List();
        }

        public Task AddFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default)
        {
            AddCalls.Add((userId, barberProfileId));

            return Add(userId, barberProfileId);
        }

        public Task RemoveFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default)
        {
            RemoveCalls.Add((userId, barberProfileId));

            return Remove(userId, barberProfileId);
        }
    }

    /// <summary>
    /// Подменённое хранилище пары токенов.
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
    /// Параметры запроса сетки слотов: по ним видно, что сетка по-прежнему идёт в сеть.
    /// </summary>
    private sealed record SlotsRequest(DateOnly Date, Guid? HairServiceId, Guid? SalonId);

    /// <summary>
    /// Параметры запроса отзывов: профиль, курсор и размер страницы.
    /// </summary>
    private sealed record ReviewsRequest(Guid BarberProfileId, string? Cursor, int? PageSize);

    /// <summary>
    /// Собранный экран: сессия, кэш, ридер и подменённые клиенты.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(
            InMemoryLocalCache? cache = null,
            FakeClock? clock = null,
            FakeConnectivity? connectivity = null,
            bool authenticated = true,
            bool online = true,
            bool withReader = true)
        {
            Time = clock ?? new FakeClock(Now);
            Connectivity = connectivity ?? new FakeConnectivity { IsOnline = online };
            Cache = cache ?? new InMemoryLocalCache(Time);

            if (authenticated)
            {
                Store.Tokens = new StoredTokens("access-1", "refresh-1");
            }

            Session = new TokenSession(Store);
            Reader = new OfflineReader(Cache, Connectivity, Time);
            ViewModel = new BarberCardViewModel(
                Api,
                BarberSearchApiOptions.FromBaseAddress("http://localhost:5243"),
                Bookings,
                Session,
                Time,
                Account,
                Favorites,
                offline: withReader ? Reader : null);
        }

        public FakeClock Time { get; }

        public FakeConnectivity Connectivity { get; }

        public InMemoryLocalCache Cache { get; }

        public FakeBarberApi Api { get; } = new();

        public FakeBookingsApi Bookings { get; } = new();

        public FakeAccountApi Account { get; } = new();

        public FakeFavoritesApi Favorites { get; } = new();

        public FakeTokenStore Store { get; } = new();

        public TokenSession Session { get; }

        public OfflineReader Reader { get; }

        public BarberCardViewModel ViewModel { get; }

        /// <summary>
        /// Выключает сеть и заставляет подменённые API падать транспортом: так видно, что
        /// карточка не трогает сеть там, где ждёт кэш.
        /// </summary>
        public void GoOffline()
        {
            Connectivity.IsOnline = false;
            Api.Profile = _ => Task.FromException<BarberProfileResponse>(
                new HttpRequestException("offline"));
            Api.Slots = (_, _, _) => Task.FromException<BarberSlotsResponse>(
                new HttpRequestException("offline"));
            Api.Reviews = (_, _, _) => Task.FromException<PagedResponse<ReviewResponse>>(
                new HttpRequestException("offline"));
            Account.Me = () => Task.FromException<MeResponse>(new HttpRequestException("offline"));
            Favorites.List = () => Task.FromException<MyFavoritesResponse>(
                new HttpRequestException("offline"));
            Favorites.Add = (_, _) => Task.FromException(new HttpRequestException("offline"));
            Favorites.Remove = (_, _) => Task.FromException(new HttpRequestException("offline"));
        }

        /// <summary>
        /// Включает сеть и возвращает свежие ответы: пометка обязана погаснуть.
        /// </summary>
        public void GoOnline()
        {
            Connectivity.IsOnline = true;
            Api.Profile = _ => Task.FromResult(ProfileResponse());
            Api.Slots = (date, _, salonId) => Task.FromResult(SlotsResponse(date, salonId ?? MoscowSalonId));
            Api.Reviews = (_, _, _) => Task.FromResult(
                new PagedResponse<ReviewResponse>([Review()], NextCursor: null));
            Account.Me = () => Task.FromResult(MeResponse());
            Favorites.List = () => Task.FromResult(new MyFavoritesResponse([]));
            Favorites.Add = (_, _) => Task.CompletedTask;
            Favorites.Remove = (_, _) => Task.CompletedTask;
        }

        public void Dispose() => Session.Dispose();
    }
}
