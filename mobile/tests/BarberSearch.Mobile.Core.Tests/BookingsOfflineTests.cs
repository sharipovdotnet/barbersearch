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
using BarberSearch.Contracts.Specializations.GetSpecializations;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.HairServices;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Bookings;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-чтения экрана «Записи»: снимок вкладки с курсором, карточки мастеров,
/// <c>/me</c>, пометка о сохранённых данных, поведение догрузки, отмены и ошибок сервера.
/// </summary>
/// <remarks>
/// Ридер настоящий — с <see cref="InMemoryLocalCache"/> и управляемой связью, — а API подменён
/// приватными фейками: так проверяется именно связка ViewModel'и с кэшем, а не фейковый ридер.
/// Время заморожено: сохранённые записи пишутся с заданным моментом, поэтому пометка и
/// истёкший TTL проверяются без ожидания.
/// </remarks>
public sealed class BookingsOfflineTests
{
    private static readonly Guid UserId = Guid.Parse("9e200000-0000-4000-8000-000000000001");
    private static readonly Guid BarberProfileId = Guid.Parse("9e200000-0000-4000-8000-000000000003");
    private static readonly Guid BarberServiceId = Guid.Parse("9e200000-0000-4000-8000-000000000004");
    private static readonly Guid HairServiceId = Guid.Parse("9e200000-0000-4000-8000-000000000005");
    private static readonly Guid SalonId = Guid.Parse("9e200000-0000-4000-8000-000000000006");
    private static readonly Guid SpecializationId = Guid.Parse("9e200000-0000-4000-8000-000000000007");
    private static readonly Guid FirstBookingId = Guid.Parse("9e200000-0000-4000-8000-000000000011");
    private static readonly Guid SecondBookingId = Guid.Parse("9e200000-0000-4000-8000-000000000012");
    private static readonly Guid HistoryBookingId = Guid.Parse("9e200000-0000-4000-8000-000000000014");
    private static readonly Guid RefreshedBookingId = Guid.Parse("9e200000-0000-4000-8000-000000000015");

    private static readonly DateTimeOffset Now = new(2026, 11, 14, 22, 0, 0, TimeSpan.Zero);

    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string LoadErrorText = "Не удалось загрузить записи.";
    private const string LoadMoreErrorText = "Не удалось загрузить ещё записи.";

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedSnapshot_RestoresRowsCursorAndNotice()
    {
        using var harness = new Harness(online: false);
        var savedAt = Now.AddHours(-2);

        await SeedMeAsync(harness, savedAt);
        await SeedProfileAsync(harness, ProfileResponse(), savedAt);
        await SeedSnapshotAsync(harness, BookingScope.Upcoming, [Booking(FirstBookingId)], "c1", savedAt);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var item = Assert.Single(Assert.Single(viewModel.UpcomingGroups));

        Assert.Equal(FirstBookingId, item.Id);
        Assert.Equal("Тимур Мастеров", item.BarberName);
        Assert.True(viewModel.CanLoadMore);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(savedAt), viewModel.OfflineNotice);
        Assert.Empty(harness.Bookings.Requests);
        Assert.Equal(0, harness.Account.Calls);
        Assert.Empty(harness.Barber.ProfileCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCache_ShowsNetworkErrorWithoutRequests()
    {
        using var harness = new Harness(online: false);

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.Empty(harness.Bookings.Requests);
        Assert.Equal(0, harness.Account.Calls);
        Assert.Empty(harness.Barber.ProfileCalls);
        Assert.False(harness.ViewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithExpiredSnapshot_ShowsNetworkError()
    {
        using var harness = new Harness(online: false);

        await SeedMeAsync(harness, Now.AddHours(-1));
        await SeedSnapshotAsync(
            harness,
            BookingScope.Upcoming,
            [Booking(FirstBookingId)],
            "c1",
            Now.AddDays(-31));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.Empty(harness.ViewModel.UpcomingGroups);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Empty(harness.Bookings.Requests);
    }

    [Fact]
    public async Task InitializeAsync_Online_StoresFirstPageAuthMeAndProfileSnapshots()
    {
        using var harness = new Harness();
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            Page([Booking(FirstBookingId)], "c1"));

        await harness.ViewModel.InitializeAsync();

        var snapshot = await harness.Cache.ReadAsync<BookingsCacheSnapshot>(
            CacheKeys.User("bookings:upcoming"));
        var me = await harness.Cache.ReadAsync<MeResponse>(CacheKeys.User(CacheKeys.AuthMe));
        var profile = await harness.Cache.ReadAsync<BarberProfileResponse>(
            CacheKeys.Public(CacheKeys.BarberProfile(BarberProfileId)));

        Assert.NotNull(snapshot);
        Assert.NotNull(me);
        Assert.NotNull(profile);
        Assert.Equal(FirstBookingId, Assert.Single(snapshot!.Value.Items).Id);
        Assert.Equal("c1", snapshot.Value.NextCursor);
        Assert.Equal(UserId, me!.Value.Id);
        Assert.Equal("Тимур Мастеров", profile!.Value.DisplayName);
        Assert.Single(harness.Bookings.Requests);
        Assert.Equal(1, harness.Account.Calls);
        Assert.Single(harness.Barber.ProfileCalls);
        Assert.False(harness.ViewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task LoadMoreCommand_Online_StoresCumulativeSnapshot()
    {
        using var harness = new Harness();
        harness.Bookings.GetBookings = (_, _, cursor) => Task.FromResult(cursor is null
            ? Page([Booking(FirstBookingId, startAt: At(2026, 11, 20, 15, 30))], "c1")
            : Page([Booking(SecondBookingId, startAt: At(2026, 11, 24, 10, 0))], "c2"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var snapshot = await harness.Cache.ReadAsync<BookingsCacheSnapshot>(
            CacheKeys.User("bookings:upcoming"));

        Assert.NotNull(snapshot);
        Assert.Equal(
            new[] { FirstBookingId, SecondBookingId },
            snapshot!.Value.Items.Select(item => item.Id));
        Assert.Equal("c2", snapshot.Value.NextCursor);
        Assert.True(harness.ViewModel.CanLoadMore);
        Assert.Equal(2, harness.Bookings.Requests.Count);
    }

    [Fact]
    public async Task SelectHistoryCommand_Online_WritesPastSnapshotUnderOwnKey()
    {
        using var harness = new Harness();
        harness.Bookings.GetBookings = (scope, _, _) => Task.FromResult(
            scope == BookingScope.Past
                ? Page([HistoryBooking()], "p1")
                : Page([Booking(FirstBookingId)], "u1"));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();
        await viewModel.SelectHistoryCommand.ExecuteAsync(null);

        var upcoming = await harness.Cache.ReadAsync<BookingsCacheSnapshot>(
            CacheKeys.User("bookings:upcoming"));
        var past = await harness.Cache.ReadAsync<BookingsCacheSnapshot>(
            CacheKeys.User("bookings:past"));

        Assert.NotNull(upcoming);
        Assert.NotNull(past);
        Assert.Equal(FirstBookingId, Assert.Single(upcoming!.Value.Items).Id);
        Assert.Equal("u1", upcoming.Value.NextCursor);
        Assert.Equal(HistoryBookingId, Assert.Single(past!.Value.Items).Id);
        Assert.Equal("p1", past.Value.NextCursor);
        Assert.Equal(2, harness.Bookings.Requests.Count);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedProfile_ShowsCardAndEarliestSavedAtInNotice()
    {
        using var harness = new Harness(online: false);
        var listSavedAt = Now.AddHours(-1);
        var profileSavedAt = Now.AddHours(-5);

        await SeedMeAsync(harness, listSavedAt);
        await SeedProfileAsync(harness, ProfileResponse(), profileSavedAt);
        await SeedSnapshotAsync(harness, BookingScope.Upcoming, [Booking(FirstBookingId)], null, listSavedAt);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var item = Assert.Single(Assert.Single(viewModel.UpcomingGroups));

        Assert.Equal("Тимур Мастеров", item.BarberName);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(profileSavedAt), viewModel.OfflineNotice);
        Assert.Empty(harness.Bookings.Requests);
        Assert.Empty(harness.Barber.ProfileCalls);
    }

    [Fact]
    public async Task SelectHistoryCommand_Offline_RestoresPastSnapshotAndNotice()
    {
        using var harness = new Harness(online: false);
        var upcomingSavedAt = Now.AddHours(-1);
        var pastSavedAt = Now.AddHours(-3);
        var profileSavedAt = Now.AddMinutes(-30);

        await SeedMeAsync(harness, upcomingSavedAt);
        await SeedProfileAsync(harness, ProfileResponse(), profileSavedAt);
        await SeedSnapshotAsync(
            harness,
            BookingScope.Upcoming,
            [Booking(FirstBookingId)],
            "u1",
            upcomingSavedAt);
        await SeedSnapshotAsync(
            harness,
            BookingScope.Past,
            [HistoryBooking()],
            "p1",
            pastSavedAt);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.Equal(OfflineText.Notice(upcomingSavedAt), viewModel.OfflineNotice);

        await viewModel.SelectHistoryCommand.ExecuteAsync(null);

        var item = Assert.Single(Assert.Single(viewModel.HistoryGroups));

        Assert.Equal(HistoryBookingId, item.Id);
        Assert.True(viewModel.CanLoadMore);
        Assert.Equal(OfflineText.Notice(pastSavedAt), viewModel.OfflineNotice);
        Assert.Empty(harness.Bookings.Requests);
        Assert.Empty(harness.Barber.ProfileCalls);
    }

    [Fact]
    public async Task LoadMoreCommand_OfflineWithCachedSnapshot_KeepsRowsAndShowsLoadMoreError()
    {
        using var harness = new Harness(online: false);
        var savedAt = Now.AddHours(-1);

        await SeedMeAsync(harness, savedAt);
        await SeedProfileAsync(harness, ProfileResponse(), savedAt);
        await SeedSnapshotAsync(
            harness,
            BookingScope.Upcoming,
            [Booking(FirstBookingId)],
            "c1",
            savedAt);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();
        await viewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Empty(harness.Bookings.Requests);
        Assert.Equal(FirstBookingId, Assert.Single(Assert.Single(viewModel.UpcomingGroups)).Id);
        Assert.True(viewModel.CanLoadMore);
        Assert.True(viewModel.ShowLoadMoreError);
        Assert.Equal(NetworkText, viewModel.LoadMoreErrorMessage);
        Assert.True(viewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task AutoRefreshAsync_OfflineWithCachedSnapshot_KeepsRowsWithoutError()
    {
        using var harness = new Harness(online: false);
        var savedAt = Now.AddHours(-1);

        await SeedMeAsync(harness, savedAt);
        await SeedProfileAsync(harness, ProfileResponse(), savedAt);
        await SeedSnapshotAsync(
            harness,
            BookingScope.Upcoming,
            [Booking(FirstBookingId)],
            "c1",
            savedAt);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();
        await viewModel.AutoRefreshAsync();

        Assert.Empty(harness.Bookings.Requests);
        Assert.False(viewModel.ShowError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.ShowLoadMoreError);
        Assert.Equal(FirstBookingId, Assert.Single(Assert.Single(viewModel.UpcomingGroups)).Id);
        Assert.True(viewModel.CanLoadMore);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(savedAt), viewModel.OfflineNotice);
    }

    [Fact]
    public async Task LoadMoreCommand_ServerErrorWithCachedSnapshot_KeepsRowsAndShowsLoadMoreError()
    {
        using var harness = new Harness();
        harness.Bookings.GetBookings = (_, _, cursor) => cursor is null
            ? Task.FromResult(Page([Booking(FirstBookingId)], "c1"))
            : Task.FromException<PagedResponse<BookingResponse>>(
                ApiError(HttpStatusCode.InternalServerError));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();
        await viewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.Bookings.Requests.Count);
        Assert.Equal(FirstBookingId, Assert.Single(Assert.Single(viewModel.UpcomingGroups)).Id);
        Assert.True(viewModel.ShowLoadMoreError);
        Assert.Equal(LoadMoreErrorText, viewModel.LoadMoreErrorMessage);
        Assert.True(viewModel.CanLoadMore);
        Assert.False(viewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task AutoRefreshAsync_FreshPageAfterCachedList_RemovesOfflineNotice()
    {
        using var harness = new Harness(online: false);
        var savedAt = Now.AddHours(-1);

        await SeedMeAsync(harness, savedAt);
        await SeedSnapshotAsync(
            harness,
            BookingScope.Upcoming,
            [Booking(FirstBookingId)],
            null,
            savedAt);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.True(viewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            Page([Booking(RefreshedBookingId, startAt: At(2026, 11, 25, 12, 0))]));

        await viewModel.AutoRefreshAsync();

        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(RefreshedBookingId, Assert.Single(Assert.Single(viewModel.UpcomingGroups)).Id);
        Assert.False(viewModel.ShowError);
        Assert.Single(harness.Bookings.Requests);
    }

    [Fact]
    public async Task CancelBookingAsync_Offline_LeavesRowsAndCacheUnchanged()
    {
        using var harness = new Harness(online: false);
        var savedAt = Now.AddHours(-1);

        await SeedMeAsync(harness, savedAt);
        await SeedProfileAsync(harness, ProfileResponse(), savedAt);
        await SeedSnapshotAsync(
            harness,
            BookingScope.Upcoming,
            [Booking(FirstBookingId)],
            null,
            savedAt);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var item = Assert.Single(Assert.Single(viewModel.UpcomingGroups));
        var before = await harness.Cache.ReadAsync<BookingsCacheSnapshot>(
            CacheKeys.User("bookings:upcoming"));

        harness.Bookings.Cancel = _ => Task.FromException(new HttpRequestException("refused"));

        var error = await viewModel.CancelBookingAsync(item);

        var after = await harness.Cache.ReadAsync<BookingsCacheSnapshot>(
            CacheKeys.User("bookings:upcoming"));

        Assert.Equal(NetworkText, error);
        Assert.Equal(FirstBookingId, Assert.Single(Assert.Single(viewModel.UpcomingGroups)).Id);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Single(harness.Bookings.CancelCalls);
        Assert.Empty(harness.Bookings.Requests);
        Assert.NotNull(before);
        Assert.NotNull(after);
        Assert.Equal(before!.SavedAt, after!.SavedAt);
        Assert.Equal(FirstBookingId, Assert.Single(after.Value.Items).Id);
    }

    [Fact]
    public async Task InitializeAsync_UnauthorizedWithCachedList_EndsSessionWithoutShowingCache()
    {
        using var harness = new Harness();
        var savedAt = Now.AddHours(-1);

        await SeedSnapshotAsync(harness, BookingScope.Upcoming, [Booking(FirstBookingId)], null, savedAt);

        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromException<PagedResponse<BookingResponse>>(ApiError(HttpStatusCode.Unauthorized));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.False(viewModel.IsSignedIn);
        Assert.True(viewModel.ShowGate);
        Assert.True(viewModel.IsSessionExpired);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Empty(viewModel.UpcomingGroups);
        Assert.Single(harness.Bookings.Requests);
    }

    [Fact]
    public async Task InitializeAsync_NotFoundWithCachedList_ShowsErrorWithoutCache()
    {
        using var harness = new Harness();
        var savedAt = Now.AddHours(-1);

        await SeedSnapshotAsync(harness, BookingScope.Upcoming, [Booking(FirstBookingId)], null, savedAt);

        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromException<PagedResponse<BookingResponse>>(ApiError(HttpStatusCode.NotFound));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.True(viewModel.IsSignedIn);
        Assert.True(viewModel.ShowError);
        Assert.Equal(LoadErrorText, viewModel.ErrorMessage);
        Assert.Empty(viewModel.UpcomingGroups);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Single(harness.Bookings.Requests);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_ReadsApiAndWritesNoCache()
    {
        using var harness = new Harness(online: false, useOffline: false);
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            Page([Booking(FirstBookingId)], "c1"));

        await harness.ViewModel.InitializeAsync();

        var snapshot = await harness.Cache.ReadAsync<BookingsCacheSnapshot>(
            CacheKeys.User("bookings:upcoming"));
        var me = await harness.Cache.ReadAsync<MeResponse>(CacheKeys.User(CacheKeys.AuthMe));
        var profile = await harness.Cache.ReadAsync<BarberProfileResponse>(
            CacheKeys.Public(CacheKeys.BarberProfile(BarberProfileId)));

        Assert.Equal(FirstBookingId, Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups)).Id);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Single(harness.Bookings.Requests);
        Assert.Equal(1, harness.Account.Calls);
        Assert.Single(harness.Barber.ProfileCalls);
        Assert.Null(snapshot);
        Assert.Null(me);
        Assert.Null(profile);
    }

    [Fact]
    public async Task ApplySignedOutState_AfterCachedList_ClearsOfflineNotice()
    {
        using var harness = new Harness(online: false);
        var savedAt = Now.AddHours(-1);

        await SeedMeAsync(harness, savedAt);
        await SeedProfileAsync(harness, ProfileResponse(), savedAt);
        await SeedSnapshotAsync(harness, BookingScope.Upcoming, [Booking(FirstBookingId)], null, savedAt);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.True(viewModel.HasOfflineNotice);

        viewModel.ApplySignedOutState();

        Assert.False(viewModel.IsSignedIn);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
    }

    private static async Task SeedSnapshotAsync(
        Harness harness,
        BookingScope scope,
        IReadOnlyList<BookingResponse> items,
        string? nextCursor,
        DateTimeOffset savedAt)
    {
        harness.Time.Now = savedAt;

        await harness.Cache.WriteAsync(
            CacheKeys.User(scope == BookingScope.Upcoming ? "bookings:upcoming" : "bookings:past"),
            new BookingsCacheSnapshot(items, nextCursor));

        harness.Time.Now = Now;
    }

    private static async Task SeedProfileAsync(
        Harness harness,
        BarberProfileResponse profile,
        DateTimeOffset savedAt)
    {
        harness.Time.Now = savedAt;

        await harness.Cache.WriteAsync(CacheKeys.Public(CacheKeys.BarberProfile(profile.Id)), profile);

        harness.Time.Now = Now;
    }

    private static async Task SeedMeAsync(Harness harness, DateTimeOffset savedAt)
    {
        harness.Time.Now = savedAt;

        await harness.Cache.WriteAsync(CacheKeys.User(CacheKeys.AuthMe), MeOf(UserId));

        harness.Time.Now = Now;
    }

    private static DateTimeOffset At(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    private static BookingResponse Booking(
        Guid id,
        DateTimeOffset? startAt = null,
        int durationMinutes = 45,
        decimal price = 2400m,
        BookingStatus status = BookingStatus.Confirmed,
        bool hasReview = false) =>
        new(
            id,
            UserId,
            BarberProfileId,
            BarberServiceId,
            SalonId,
            startAt ?? At(2026, 11, 20, 15, 30),
            (startAt ?? At(2026, 11, 20, 15, 30)).AddMinutes(durationMinutes),
            price,
            status,
            $"idempotency-{id:N}",
            null,
            null,
            null,
            (startAt ?? At(2026, 11, 20, 15, 30)).AddDays(-1),
            hasReview);

    private static BookingResponse HistoryBooking() => Booking(
        HistoryBookingId,
        startAt: At(2026, 10, 1, 9, 0),
        status: BookingStatus.Completed,
        hasReview: false);

    private static PagedResponse<BookingResponse> Page(
        IReadOnlyList<BookingResponse> items,
        string? nextCursor = null) =>
        new(items, nextCursor);

    private static MeResponse MeOf(Guid id) =>
        new(id, "mobile-test@barbersearch.test", "Customer", null, IsEmailVerified: true);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, params string[] codes) =>
        new(statusCode, "Request failed.", codes, new Dictionary<string, string[]>());

    private static BarberProfileResponse ProfileResponse(
        IReadOnlyList<BarberProfileServiceResponse>? services = null,
        IReadOnlyList<BarberProfileSalonResponse>? salons = null) =>
        new(
            BarberProfileId,
            Guid.Parse("9e200000-0000-4000-8000-0000000000ff"),
            null,
            "Тимур Мастеров",
            Grade.SeniorBarber,
            null,
            11,
            [Language.Ru],
            [],
            4.8m,
            12,
            [],
            [PaymentMethod.Cash],
            [],
            [],
            string.Empty,
            true,
            true,
            services ?? [ServiceResponse()],
            salons ?? [SalonResponse()],
            [],
            [],
            [],
            0,
            null,
            TelegramUsername: null,
            IsTelegramUsernameVerified: false,
            MaxUsername: null);

    private static BarberProfileServiceResponse ServiceResponse() =>
        new(
            BarberServiceId,
            HairServiceId,
            "Стрижка",
            ServiceCategory.Haircut,
            40,
            2400m,
            45,
            IsActive: true,
            SpecializationId: SpecializationId,
            SpecializationName: "Фейд");

    private static BarberProfileSalonResponse SalonResponse() =>
        new(
            Guid.Parse("9e200000-0000-4000-8000-0000000000fe"),
            SalonId,
            "E2E Studio",
            "ул. Тверская, 1",
            "Москва",
            "Россия",
            "Europe/Moscow",
            PlaceKind.Salon,
            IsPrimary: true,
            []);

    private static AutoRetryLoop HangingRetry() =>
        new(
            (_, cancellationToken) => WaitForCancellationAsync(cancellationToken),
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    private static Task WaitForCancellationAsync(CancellationToken cancellationToken)
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() => pending.TrySetCanceled(cancellationToken));

        return pending.Task;
    }

    /// <summary>
    /// Замороженные часы: и момент сохранения записи в кэше, и TTL, и «сейчас» экрана.
    /// </summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// Подменённая связь: тест сам решает, есть ли сеть. Событие <c>Changed</c> экраны этапа
    /// не слушают, но интерфейс требует его реализации — пустые аксессоры не дают предупреждения
    /// о неиспользуемом событии.
    /// </summary>
    private sealed class FakeConnectivity : IConnectivity
    {
        public bool IsOnline { get; set; } = true;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }

    /// <summary>
    /// Подменённый клиент записей: считает чтения и отмены, ответы задаются делегатами.
    /// </summary>
    private sealed class FakeBookingsApi : IBookingsApi
    {
        public List<BookingsRequest> Requests { get; } = [];

        public List<Guid> CancelCalls { get; } = [];

        public Func<BookingScope, Guid, string?, Task<PagedResponse<BookingResponse>>> GetBookings { get; set; } =
            (_, _, _) => Task.FromResult(Page([]));

        public Func<Guid, Task> Cancel { get; set; } = _ => Task.CompletedTask;

        public Task<PagedResponse<BookingResponse>> GetBookingsAsync(
            BookingScope scope,
            Guid userId,
            string? cursor = null,
            int pageSize = 20,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(new BookingsRequest(scope, userId, cursor, pageSize));

            return GetBookings(scope, userId, cursor);
        }

        public Task CancelBookingAsync(
            Guid bookingId,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null)
        {
            CancelCalls.Add(bookingId);

            return Cancel(bookingId);
        }

        public Task<Guid> CreateBookingAsync(
            CreateBookingRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не создаёт брони.");

        public Task<BarberSlotsResponse> GetRescheduleSlotsAsync(
            Guid bookingId,
            DateOnly slotDate,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает слоты переноса.");

        public Task RescheduleBookingAsync(
            Guid bookingId,
            DateTimeOffset startAt,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null,
            DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException("Экран записей не переносит брони в этом тесте.");
    }

    /// <summary>
    /// Подменённый клиент карточки мастера: отдаёт имя, услугу, салон и пояс и считает запросы.
    /// </summary>
    private sealed class FakeBarberApi : IBarberSearchApi
    {
        public List<Guid> ProfileCalls { get; } = [];

        public Func<Guid, Task<BarberProfileResponse>> Profile { get; set; } =
            _ => Task.FromResult(ProfileResponse());

        public Task<BarberProfileResponse> GetBarberProfileAsync(
            Guid id,
            CancellationToken cancellationToken = default)
        {
            ProfileCalls.Add(id);

            return Profile(id);
        }

        public Task<PagedResponse<BarberSearchItemResponse>> SearchBarbersAsync(
            BarberSearchFilters filters,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не ищет мастеров.");

        public Task<IReadOnlyList<SpecializationResponse>> GetSpecializationsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает справочник специализаций.");

        public Task<IReadOnlyList<HairServiceResponse>> GetHairServicesAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает справочник услуг.");

        public Task<IReadOnlyList<CitySuggestionResponse>> GetCitySuggestionsAsync(
            string query,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает подсказки города.");

        public Task<BarberSlotsResponse> GetSlotsAsync(
            Guid barberProfileId,
            DateOnly slotDate,
            Guid? hairServiceId,
            Guid? salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает слоты мастера.");

        public Task<PagedResponse<BarberSearch.Contracts.Reviews.GetReviews.ReviewResponse>> GetReviewsAsync(
            Guid barberProfileId,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает отзывы мастера.");

        public Task<IReadOnlyList<BarberSearch.Contracts.Salons.GetSalonDirectory.SalonDirectoryItemResponse>>
            SearchSalonsAsync(
                string? city,
                string? search,
                CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает каталог салонов.");
    }

    /// <summary>
    /// Подменённый клиент текущего пользователя: считает чтения <c>/me</c>.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public int Calls { get; private set; }

        public Func<Task<MeResponse>> Me { get; set; } = () => Task.FromResult(MeOf(UserId));

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default)
        {
            Calls++;

            return Me();
        }

        public Task<MyProfileResponse> GetMyProfileAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает профиль кабинета.");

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
            throw new NotSupportedException("Экран записей не сохраняет профиль.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не отправляет письмо подтверждения.");
    }

    /// <summary>
    /// Подменённое хранилище пары: без токенов экран обязан показать гейт и не идти в сеть.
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
    /// Собранный экран: сессия, подменённые клиенты, кэш в памяти, настоящий ридер и часы.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(bool authenticated = true, bool online = true, bool useOffline = true)
        {
            if (authenticated)
            {
                Store.Tokens = new StoredTokens("access-1", "refresh-1");
            }

            Session = new TokenSession(Store);
            Connectivity = new FakeConnectivity { IsOnline = online };
            Cache = new InMemoryLocalCache(Time);
            Reader = new OfflineReader(Cache, Connectivity, Time);
            ViewModel = new BookingsViewModel(
                Bookings,
                Barber,
                Account,
                Session,
                Time,
                HangingRetry(),
                HangingRetry(),
                useOffline ? Reader : null);
        }

        public FakeBookingsApi Bookings { get; } = new();

        public FakeBarberApi Barber { get; } = new();

        public FakeAccountApi Account { get; } = new();

        public FakeTokenStore Store { get; } = new();

        public FixedTimeProvider Time { get; } = new(Now);

        public FakeConnectivity Connectivity { get; }

        public InMemoryLocalCache Cache { get; }

        public OfflineReader Reader { get; }

        public TokenSession Session { get; }

        public BookingsViewModel ViewModel { get; }

        public void Dispose()
        {
            ViewModel.StopAutoRetry();
            Session.Dispose();
        }
    }

    /// <summary>
    /// Параметры чтения списка, чтобы проверять, что именно ушло на сервер.
    /// </summary>
    private sealed record BookingsRequest(BookingScope Scope, Guid UserId, string? Cursor, int PageSize);
}
