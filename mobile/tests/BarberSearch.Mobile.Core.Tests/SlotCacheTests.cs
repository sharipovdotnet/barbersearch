using System.Net;
using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Bookings.CreateBooking;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.HairServices.GetHairServices;
using BarberSearch.Contracts.Reviews.GetReviews;
using BarberSearch.Contracts.Salons.GetSalonDirectory;
using BarberSearch.Contracts.Specializations.GetSpecializations;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Bookings;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Кэш слотов: свежесть, откат при сбое, жёсткий предел, ключи и инвалидация.
/// </summary>
public sealed class SlotCacheTests
{
    private static readonly Guid BarberId = Guid.Parse("9f100000-0000-4000-8000-000000000001");
    private static readonly Guid SalonId = Guid.Parse("9f100000-0000-4000-8000-000000000002");
    private static readonly Guid HairServiceId = Guid.Parse("9f100000-0000-4000-8000-000000000003");
    private static readonly Guid BookingId = Guid.Parse("9f100000-0000-4000-8000-000000000004");
    private static readonly DateOnly Date = new(2026, 12, 20);
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetBarberSlotsAsync_OnlineSuccess_ReturnsFreshFiltersPastAndWritesPublicKey()
    {
        var harness = new SlotHarness(Now);
        harness.BarberApi.Slots = _ => Task.FromResult(Response(
            Date,
            Slot(10, 0),
            Slot(10, 6),
            Slot(11, 0)));

        var result = await harness.Cache.GetBarberSlotsAsync(
            BarberId, Date, HairServiceId, SalonId);

        Assert.Equal(SlotCacheFreshness.Fresh, result.Freshness);
        Assert.Null(result.SavedAt);
        Assert.NotNull(result.Response);
        Assert.Equal([Slot(10, 6).StartAt, Slot(11, 0).StartAt],
            result.Response!.Slots.Select(slot => slot.StartAt));

        var key = CacheKeys.Public(
            CacheKeys.BarberSlots(BarberId, SalonId, HairServiceId, Date));
        var entry = await harness.Storage.ReadAsync<BarberSlotsResponse>(key);

        Assert.NotNull(entry);
        Assert.Equal(1, harness.BarberApi.GetSlotsCalls);
    }

    [Fact]
    public async Task GetBarberSlotsAsync_PastDate_ReturnsEmptySlots()
    {
        var pastDate = Date.AddDays(-1);
        var harness = new SlotHarness(Now);
        harness.BarberApi.Slots = _ => Task.FromResult(Response(
            pastDate,
            new BarberSlotResponse(
                new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 12, 19, 10, 30, 0, TimeSpan.Zero))));

        var result = await harness.Cache.GetBarberSlotsAsync(
            BarberId, pastDate, null, SalonId);

        Assert.NotNull(result.Response);
        Assert.Empty(result.Response!.Slots);
    }

    [Fact]
    public async Task GetBarberSlotsAsync_Offline_CachedFreshThenStaleThenUnavailable()
    {
        var harness = new SlotHarness(Now);
        harness.BarberApi.Slots = _ => Task.FromResult(Response(
            Date,
            Slot(10, 0),
            Slot(10, 6),
            Slot(11, 0)));
        var online = await harness.Cache.GetBarberSlotsAsync(
            BarberId, Date, HairServiceId, SalonId);

        Assert.NotNull(online.Response);
        harness.Connectivity.IsOnline = false;
        harness.Clock.Now = Now.AddMinutes(5);

        var fresh = await harness.Cache.GetBarberSlotsAsync(
            BarberId, Date, HairServiceId, SalonId);

        Assert.Equal(SlotCacheFreshness.CachedFresh, fresh.Freshness);
        Assert.Equal(Now, fresh.SavedAt);
        Assert.Equal([Slot(11, 0).StartAt],
            fresh.Response!.Slots.Select(slot => slot.StartAt));

        harness.Clock.Now = Now.AddMinutes(11);
        var stale = await harness.Cache.GetBarberSlotsAsync(
            BarberId, Date, HairServiceId, SalonId);

        Assert.Equal(SlotCacheFreshness.CachedStale, stale.Freshness);
        Assert.NotNull(stale.Response);

        harness.Clock.Now = Now.AddHours(25);
        var expired = await harness.Cache.GetBarberSlotsAsync(
            BarberId, Date, HairServiceId, SalonId);

        Assert.Equal(SlotCacheFreshness.Unavailable, expired.Freshness);
        Assert.Null(expired.Response);
        Assert.Null(await harness.Storage.ReadAsync<BarberSlotsResponse>(
            CacheKeys.Public(CacheKeys.BarberSlots(BarberId, SalonId, HairServiceId, Date))));
        Assert.Equal(1, harness.BarberApi.GetSlotsCalls);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    public async Task GetBarberSlotsAsync_TerminalError_PropagatesWithoutCache(int status)
    {
        var harness = new SlotHarness(Now);
        harness.BarberApi.Slots = _ => Task.FromResult(Response(Date, Slot(11, 0)));
        await harness.Cache.GetBarberSlotsAsync(BarberId, Date, null, SalonId);
        harness.Connectivity.IsOnline = true;
        harness.BarberApi.Slots = _ => Task.FromException<BarberSlotsResponse>(
            new BarberSearchApiException(
                (HttpStatusCode)status,
                "Request failed.",
                ["booking.create.startAt.inPast"],
                new Dictionary<string, string[]>()));

        await Assert.ThrowsAsync<BarberSearchApiException>(() =>
            harness.Cache.GetBarberSlotsAsync(BarberId, Date, null, SalonId));

        Assert.Equal(2, harness.BarberApi.GetSlotsCalls);
        Assert.NotNull(await harness.Storage.ReadAsync<BarberSlotsResponse>(
            CacheKeys.Public(CacheKeys.BarberSlots(BarberId, SalonId, null, Date))));
    }

    [Fact]
    public async Task GetBarberSlotsAsync_ServerError_UsesCache()
    {
        var harness = new SlotHarness(Now);
        harness.BarberApi.Slots = _ => Task.FromResult(Response(Date, Slot(11, 0)));
        await harness.Cache.GetBarberSlotsAsync(BarberId, Date, null, SalonId);
        harness.BarberApi.Slots = _ => Task.FromException<BarberSlotsResponse>(
            new BarberSearchApiException(
                HttpStatusCode.InternalServerError,
                "Request failed.",
                ["internal.error"],
                new Dictionary<string, string[]>()));

        var result = await harness.Cache.GetBarberSlotsAsync(BarberId, Date, null, SalonId);

        Assert.Equal(SlotCacheFreshness.CachedFresh, result.Freshness);
        Assert.NotNull(result.Response);
        Assert.Equal(2, harness.BarberApi.GetSlotsCalls);
    }

    [Fact]
    public async Task GetBarberSlotsAsync_TransportFailure_UsesCache()
    {
        var harness = new SlotHarness(Now);
        harness.BarberApi.Slots = _ => Task.FromResult(Response(Date, Slot(11, 0)));
        await harness.Cache.GetBarberSlotsAsync(BarberId, Date, null, SalonId);
        harness.BarberApi.Slots = _ => Task.FromException<BarberSlotsResponse>(
            new HttpRequestException("offline"));

        var result = await harness.Cache.GetBarberSlotsAsync(BarberId, Date, null, SalonId);

        Assert.Equal(SlotCacheFreshness.CachedFresh, result.Freshness);
        Assert.NotNull(result.Response);
    }

    [Fact]
    public async Task GetBarberSlotsAsync_Timeout_UsesCache()
    {
        var harness = new SlotHarness(Now);
        harness.BarberApi.Slots = _ => Task.FromResult(Response(Date, Slot(11, 0)));
        await harness.Cache.GetBarberSlotsAsync(BarberId, Date, null, SalonId);
        harness.BarberApi.Slots = _ => Task.FromException<BarberSlotsResponse>(
            new OperationCanceledException("timeout"));

        var result = await harness.Cache.GetBarberSlotsAsync(BarberId, Date, null, SalonId);

        Assert.Equal(SlotCacheFreshness.CachedFresh, result.Freshness);
        Assert.NotNull(result.Response);
    }

    [Fact]
    public async Task GetBarberSlotsAsync_CacheWriteFailure_StillReturnsFresh()
    {
        var clock = new TestClock(Now);
        var cache = new ThrowingCache { ThrowOnWrite = true };
        var harness = new SlotHarness(clock, cache);
        harness.BarberApi.Slots = _ => Task.FromResult(Response(Date, Slot(11, 0)));

        var result = await harness.Cache.GetBarberSlotsAsync(BarberId, Date, null, SalonId);

        Assert.Equal(SlotCacheFreshness.Fresh, result.Freshness);
        Assert.NotNull(result.Response);
    }

    [Fact]
    public async Task GetBarberSlotsAsync_CacheReadFailure_ReturnsUnavailable()
    {
        var clock = new TestClock(Now);
        var cache = new ThrowingCache { ThrowOnRead = true };
        var harness = new SlotHarness(clock, cache);
        harness.Connectivity.IsOnline = false;

        var result = await harness.Cache.GetBarberSlotsAsync(BarberId, Date, null, SalonId);

        Assert.Equal(SlotCacheFreshness.Unavailable, result.Freshness);
        Assert.Null(result.Response);
    }

    [Fact]
    public async Task GetRescheduleSlotsAsync_UsesUserKeyAndInvalidates()
    {
        var harness = new SlotHarness(Now);
        harness.BookingsApi.RescheduleSlots = _ => Task.FromResult(Response(Date, Slot(11, 0)));

        var result = await harness.Cache.GetRescheduleSlotsAsync(BookingId, Date);

        Assert.Equal(SlotCacheFreshness.Fresh, result.Freshness);
        var key = CacheKeys.User(CacheKeys.RescheduleSlots(BookingId, Date));

        Assert.NotNull(await harness.Storage.ReadAsync<BarberSlotsResponse>(key));

        await harness.Cache.InvalidateRescheduleAsync(BookingId, Date);

        Assert.Null(await harness.Storage.ReadAsync<BarberSlotsResponse>(key));
    }

    [Fact]
    public async Task InvalidateBarberDayAsync_RemovesOnlyExactKey()
    {
        var harness = new SlotHarness(Now);
        harness.BarberApi.Slots = _ => Task.FromResult(Response(Date, Slot(11, 0)));
        await harness.Cache.GetBarberSlotsAsync(BarberId, Date, HairServiceId, SalonId);
        await harness.Cache.GetBarberSlotsAsync(BarberId, Date.AddDays(1), HairServiceId, SalonId);

        await harness.Cache.InvalidateBarberDayAsync(BarberId, SalonId, HairServiceId, Date);

        Assert.Null(await harness.Storage.ReadAsync<BarberSlotsResponse>(
            CacheKeys.Public(CacheKeys.BarberSlots(BarberId, SalonId, HairServiceId, Date))));
        Assert.NotNull(await harness.Storage.ReadAsync<BarberSlotsResponse>(
            CacheKeys.Public(
                CacheKeys.BarberSlots(BarberId, SalonId, HairServiceId, Date.AddDays(1)))));
    }

    private static BarberSlotsResponse Response(DateOnly date, params BarberSlotResponse[] slots) =>
        new(
            BarberId,
            SalonId,
            null,
            HairServiceId,
            date,
            "UTC",
            new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
            new DateTimeOffset(date.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
            30,
            true,
            slots);

    private static BarberSlotResponse Slot(int hour, int minute)
    {
        var start = new DateTimeOffset(
            Date.ToDateTime(new TimeOnly(hour, minute)),
            TimeSpan.Zero);

        return new BarberSlotResponse(start, start.AddMinutes(30));
    }

    private sealed class SlotHarness
    {
        public SlotHarness(DateTimeOffset now)
            : this(new TestClock(now))
        {
        }

        public SlotHarness(TestClock clock)
            : this(clock, new InMemoryLocalCache(clock))
        {
        }

        public SlotHarness(TestClock clock, ILocalCache cache)
        {
            Clock = clock;
            Storage = cache;
            Cache = new SlotCache(BarberApi, BookingsApi, Storage, Connectivity, Clock);
        }

        public TestClock Clock { get; }

        public ILocalCache Storage { get; }

        public FakeBarberApi BarberApi { get; } = new();

        public FakeBookingsApi BookingsApi { get; } = new();

        public FakeConnectivity Connectivity { get; } = new();

        public SlotCache Cache { get; }
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeConnectivity : IConnectivity
    {
        public bool IsOnline { get; set; } = true;

        public event EventHandler? Changed;

        public void Raise(bool isOnline)
        {
            IsOnline = isOnline;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class FakeBarberApi : IBarberSearchApi
    {
        public int GetSlotsCalls { get; private set; }

        public Func<SlotRequest, Task<BarberSlotsResponse>> Slots { get; set; } =
            _ => Task.FromException<BarberSlotsResponse>(
                new NotSupportedException("Слоты не заданы."));

        public Task<BarberSlotsResponse> GetSlotsAsync(
            Guid barberProfileId,
            DateOnly slotDate,
            Guid? hairServiceId,
            Guid? salonId,
            CancellationToken cancellationToken = default)
        {
            GetSlotsCalls++;

            return Slots(new SlotRequest(barberProfileId, slotDate, hairServiceId, salonId));
        }

        public Task<BarberProfileResponse> GetBarberProfileAsync(
            Guid id,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PagedResponse<BarberSearchItemResponse>> SearchBarbersAsync(
            BarberSearchFilters filters,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SpecializationResponse>> GetSpecializationsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<HairServiceResponse>> GetHairServicesAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CitySuggestionResponse>> GetCitySuggestionsAsync(
            string query,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PagedResponse<ReviewResponse>> GetReviewsAsync(
            Guid barberProfileId,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SalonDirectoryItemResponse>> SearchSalonsAsync(
            string? city,
            string? search,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeBookingsApi : IBookingsApi
    {
        public Func<SlotRequest, Task<BarberSlotsResponse>> RescheduleSlots { get; set; } =
            _ => Task.FromException<BarberSlotsResponse>(
                new NotSupportedException("Слоты переноса не заданы."));

        public Task<BarberSlotsResponse> GetRescheduleSlotsAsync(
            Guid bookingId,
            DateOnly slotDate,
            CancellationToken cancellationToken = default) =>
            RescheduleSlots(new SlotRequest(bookingId, slotDate, null, null));

        public Task<Guid> CreateBookingAsync(
            CreateBookingRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PagedResponse<BookingResponse>> GetBookingsAsync(
            BookingScope scope,
            Guid userId,
            string? cursor = null,
            int pageSize = 20,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task CancelBookingAsync(
            Guid bookingId,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null) =>
            throw new NotSupportedException();

        public Task RescheduleBookingAsync(
            Guid bookingId,
            DateTimeOffset startAt,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null,
            DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException();
    }

    private sealed record SlotRequest(
        Guid Id,
        DateOnly Date,
        Guid? HairServiceId,
        Guid? SalonId);

    private sealed class ThrowingCache : ILocalCache
    {
        public bool ThrowOnRead { get; set; }

        public bool ThrowOnWrite { get; set; }

        public Task<CacheEntry<T>?> ReadAsync<T>(
            string key,
            CancellationToken cancellationToken = default) =>
            ThrowOnRead
                ? Task.FromException<CacheEntry<T>?>(new InvalidOperationException("storage"))
                : Task.FromResult<CacheEntry<T>?>(null);

        public Task WriteAsync<T>(
            string key,
            T value,
            CancellationToken cancellationToken = default) =>
            ThrowOnWrite
                ? Task.FromException(new InvalidOperationException("storage"))
                : Task.CompletedTask;

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ClearUserDataAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<int> RemoveOlderThanAsync(
            string? keyPrefix,
            TimeSpan maxAge,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }
}
