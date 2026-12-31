using System.Net;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.Sync;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Sync;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Движок delta-синхронизации: полный старт, инкремент, пагинация, сброс курсора, ошибки,
/// одиночный прогон, события и отсутствие побочных записей.
/// </summary>
/// <remarks>
/// Хранилище — <see cref="InMemorySyncStore"/> из F1, обёрнутое записывающим декоратором,
/// API и владелец подменены, часы фиксированы. Сеть и таймеры не нужны.
/// </remarks>
public sealed class DeltaSyncServiceTests
{
    private static readonly Guid OwnerId = Guid.Parse("f2000000-0000-4000-8000-000000000001");
    private static readonly Guid OtherOwnerId = Guid.Parse("f2000000-0000-4000-8000-000000000002");
    private static readonly Guid BookingId = Guid.Parse("f2000000-0000-4000-8000-0000000000b1");
    private static readonly Guid BookingId2 = Guid.Parse("f2000000-0000-4000-8000-0000000000b2");
    private static readonly Guid ProfileId = Guid.Parse("f2000000-0000-4000-8000-0000000000c1");
    private static readonly Guid FavoriteId = Guid.Parse("f2000000-0000-4000-8000-0000000000f1");
    private static readonly Guid ReviewId = Guid.Parse("f2000000-0000-4000-8000-0000000000e1");
    private static readonly Guid ReviewId2 = Guid.Parse("f2000000-0000-4000-8000-0000000000e2");
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SyncAsync_NoCursor_StartsFullSyncForEveryResourceInFixedOrder()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);
        using var cancellation = new CancellationTokenSource();

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart, cancellation.Token);

        Assert.False(result.Offline);
        Assert.False(result.PausedForSession);
        Assert.False(result.DeltaUnavailable);
        Assert.Equal(5, result.CompletedResources);
        Assert.Equal(0, result.FailedResources);
        Assert.Equal(0, result.AppliedChanges);
        Assert.Equal(0, result.ResetCount);
        Assert.False(cancellation.Token.IsCancellationRequested);

        Assert.Equal(
            ["profile", "bookings", "favorites", "reviews", "support"],
            harness.Api.Calls.Select(call => call.Resource));
        Assert.All(harness.Api.Calls, call =>
        {
            Assert.Null(call.Cursor);
            Assert.Equal(100, call.Limit);
        });

        foreach (var resource in AllResources())
        {
            var state = await harness.Store.GetStateAsync(OwnerId, resource);

            Assert.Null(state.Cursor);
            Assert.NotNull(state.Generation);
            Assert.Null(state.FullGeneration);
            Assert.Null(state.FullCursor);
        }

        Assert.Equal(5, harness.Events.Changes.Count);
        Assert.Equal(
            AllResources(),
            harness.Events.Changes.Select(args => args.Resource));

        foreach (var args in harness.Events.Changes)
        {
            Assert.True(args.IsFullSync);
            Assert.Empty(args.ChangedEntityIds);
            Assert.False(args.ResetOccurred);
        }
    }

    [Fact]
    public async Task SyncAsync_ExistingCursor_RequestsIncrementalAndMovesCursor()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await SeedIncrementalAsync(harness.Store, SyncResource.Profile, "cursor-old");
        harness.Api.Profile = (_, _) => Task.FromResult(SinglePage(
            ProfileId,
            Profile(ProfileId),
            "cursor-new"));

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(5, result.CompletedResources);
        Assert.Equal(1, result.AppliedChanges);
        Assert.Equal(0, result.ResetCount);

        var profileCall = Assert.Single(harness.Api.Calls, call => call.Resource == "profile");

        Assert.Equal("cursor-old", profileCall.Cursor);

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Profile);

        Assert.Equal("cursor-new", state.Cursor);
        Assert.Null(state.FullGeneration);

        var page = Assert.Single(harness.Recorder.IncrementalPages, p => p.Resource == SyncResource.Profile);

        Assert.Equal("cursor-new", page.NextCursor);

        var change = Assert.Single(page.Changes);

        Assert.Equal(ProfileId, change.Id);
        Assert.False(change.IsDeleted);
        Assert.Null(change.DeletedAt);
        Assert.Equal(Start, change.UpdatedAt);
        Assert.NotNull(change.PayloadJson);
        Assert.Contains(ProfileId.ToString("D"), change.PayloadJson, StringComparison.Ordinal);

        var applied = Assert.Single(harness.Events.Changes, args => args.Resource == SyncResource.Profile);

        Assert.False(applied.IsFullSync);
        Assert.Equal([ProfileId], applied.ChangedEntityIds);
    }

    [Fact]
    public async Task SyncAsync_TwoPages_AppliesEachPageAndStoresLastCursor()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);
        var calls = 0;

        harness.Api.Bookings = (_, _) =>
        {
            calls++;

            return Task.FromResult(calls == 1
                ? new SyncPageResponse<BookingResponse>(
                    [new SyncChangeResponse<BookingResponse>(BookingId, Start, null, Booking(BookingId))],
                    "page-2",
                    true)
                : new SyncPageResponse<BookingResponse>(
                    [new SyncChangeResponse<BookingResponse>(BookingId2, Start.AddMinutes(1), null, Booking(BookingId2))],
                    "page-3",
                    false));
        };

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(5, result.CompletedResources);
        Assert.Equal(2, result.AppliedChanges);

        Assert.Equal(
            [null, "page-2"],
            harness.Api.Calls
                .Where(call => call.Resource == "bookings")
                .Select(call => call.Cursor));

        var pages = harness.Recorder.FullPages
            .Where(page => page.Resource == SyncResource.Bookings)
            .ToList();

        Assert.Equal(2, pages.Count);
        Assert.Equal("page-2", pages[0].NextCursor);
        Assert.Equal("page-3", pages[1].NextCursor);

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Bookings);

        Assert.Equal("page-3", state.Cursor);
        Assert.Null(state.FullGeneration);
        Assert.Null(state.FullCursor);

        var applied = Assert.Single(harness.Events.Changes, args => args.Resource == SyncResource.Bookings);

        Assert.True(applied.IsFullSync);
        Assert.Empty(applied.ChangedEntityIds);
    }

    [Fact]
    public async Task SyncAsync_TombstoneInIncrementalPage_IsWrittenWithoutPayload()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await SeedIncrementalAsync(harness.Store, SyncResource.Reviews, "reviews-old");
        harness.Api.Reviews = (_, _) => Task.FromResult(new SyncPageResponse<MyReviewResponse>(
            [
                new SyncChangeResponse<MyReviewResponse>(ReviewId, Start, null, Review(ReviewId)),
                new SyncChangeResponse<MyReviewResponse>(ReviewId2, null, Start.AddMinutes(5), null),
            ],
            "reviews-new",
            false));

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(5, result.CompletedResources);
        Assert.Equal(2, result.AppliedChanges);

        var page = Assert.Single(harness.Recorder.IncrementalPages, p => p.Resource == SyncResource.Reviews);

        Assert.Equal("reviews-new", page.NextCursor);
        Assert.Equal(2, page.Changes.Count);

        var live = page.Changes[0];

        Assert.False(live.IsDeleted);
        Assert.Equal(Start, live.UpdatedAt);
        Assert.Null(live.DeletedAt);
        Assert.NotNull(live.PayloadJson);

        var tombstone = page.Changes[1];

        Assert.True(tombstone.IsDeleted);
        Assert.Null(tombstone.UpdatedAt);
        Assert.Equal(Start.AddMinutes(5), tombstone.DeletedAt);
        Assert.Null(tombstone.PayloadJson);

        var applied = Assert.Single(harness.Events.Changes, args => args.Resource == SyncResource.Reviews);

        Assert.False(applied.IsFullSync);
        Assert.Equal([ReviewId, ReviewId2], applied.ChangedEntityIds);
    }

    [Fact]
    public async Task SyncAsync_CursorReset_StartsNewFullGenerationAndRetriesOnce()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await SeedIncrementalAsync(harness.Store, SyncResource.Profile, "cursor-old");

        var calls = 0;

        harness.Api.Profile = (_, _) =>
        {
            calls++;

            if (calls == 1)
            {
                return Task.FromException<SyncPageResponse<MyProfileResponse>>(
                    ApiError(HttpStatusCode.Conflict, "sync.cursor.reset"));
            }

            return Task.FromResult(SinglePage(ProfileId, Profile(ProfileId), "cursor-reset"));
        };

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(5, result.CompletedResources);
        Assert.Equal(0, result.FailedResources);
        Assert.Equal(1, result.ResetCount);

        Assert.Equal(
            ["cursor-old", null],
            harness.Api.Calls
                .Where(call => call.Resource == "profile")
                .Select(call => call.Cursor));

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Profile);

        Assert.Equal("cursor-reset", state.Cursor);
        Assert.Null(state.FullGeneration);

        var applied = Assert.Single(harness.Events.Changes, args => args.Resource == SyncResource.Profile);

        Assert.True(applied.IsFullSync);
        Assert.True(applied.ResetOccurred);
        Assert.Empty(applied.ChangedEntityIds);
    }

    [Fact]
    public async Task SyncAsync_RepeatedCursorReset_StopsResourceWithoutLooping()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await SeedIncrementalAsync(harness.Store, SyncResource.Profile, "cursor-old");
        harness.Api.Profile = (_, _) => Task.FromException<SyncPageResponse<MyProfileResponse>>(
            ApiError(HttpStatusCode.Conflict, "sync.cursor.reset"));

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(4, result.CompletedResources);
        Assert.Equal(1, result.FailedResources);
        Assert.Equal(1, result.ResetCount);
        Assert.False(result.PausedForSession);

        // Ровно две попытки: инкремент и один повтор полной; третьего запроса нет.
        Assert.Equal(2, harness.Api.Calls.Count(call => call.Resource == "profile"));
        Assert.DoesNotContain(harness.Events.Changes, args => args.Resource == SyncResource.Profile);

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Profile);

        Assert.Equal("cursor-old", state.Cursor);
        Assert.NotNull(state.FullGeneration);
        Assert.Null(state.FullCursor);
    }

    [Fact]
    public async Task SyncAsync_InvalidCursor400_StartsNewFullGenerationAndRetriesOnce()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await SeedIncrementalAsync(harness.Store, SyncResource.Favorites, "cursor-bad");

        var calls = 0;

        harness.Api.Favorites = (_, _) =>
        {
            calls++;

            if (calls == 1)
            {
                return Task.FromException<SyncPageResponse<FavoriteBarberResponse>>(
                    ApiError(HttpStatusCode.BadRequest, "sync.cursor.invalid"));
            }

            return Task.FromResult(SinglePage(FavoriteId, Favorite(FavoriteId), "cursor-good"));
        };

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(5, result.CompletedResources);
        Assert.Equal(0, result.FailedResources);
        Assert.Equal(1, result.ResetCount);

        Assert.Equal(
            ["cursor-bad", null],
            harness.Api.Calls
                .Where(call => call.Resource == "favorites")
                .Select(call => call.Cursor));

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Favorites);

        Assert.Equal("cursor-good", state.Cursor);

        var applied = Assert.Single(harness.Events.Changes, args => args.Resource == SyncResource.Favorites);

        Assert.True(applied.IsFullSync);
        Assert.True(applied.ResetOccurred);
    }

    [Fact]
    public async Task SyncAsync_UnauthorizedWithEndedSession_PausesAllResourcesAndKeepsData()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await harness.SignInAsync();
        await SeedIncrementalAsync(harness.Store, SyncResource.Profile, "cursor-keep");

        harness.Api.Profile = async (_, _) =>
        {
            await harness.Session.ClearAsync(CancellationToken.None);

            throw ApiError(HttpStatusCode.Unauthorized, "auth.401");
        };

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.True(result.PausedForSession);
        Assert.False(result.Offline);
        Assert.Equal(0, result.CompletedResources);
        Assert.Equal(1, result.FailedResources);
        var call = Assert.Single(harness.Api.Calls);

        Assert.Equal("profile", call.Resource);
        Assert.Empty(harness.Events.Changes);

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Profile);

        Assert.Equal("cursor-keep", state.Cursor);
    }

    [Fact]
    public async Task SyncAsync_UnauthorizedWithLiveSession_IsRetryableAndStopsTheRun()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await harness.SignInAsync();
        await SeedIncrementalAsync(harness.Store, SyncResource.Profile, "cursor-keep");

        var calls = 0;

        harness.Api.Profile = (_, _) =>
        {
            calls++;

            return calls == 1
                ? Task.FromException<SyncPageResponse<MyProfileResponse>>(
                    ApiError(HttpStatusCode.Unauthorized, "auth.401"))
                : Task.FromResult(EmptyPage<MyProfileResponse>());
        };

        var first = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        // Сессия жива, значит 401 — временный сбой токена, а не её завершение.
        Assert.False(first.PausedForSession);
        Assert.Equal(1, first.FailedResources);
        Assert.Equal(0, first.CompletedResources);
        Assert.Single(harness.Api.Calls);
        Assert.True(harness.Session.IsAuthenticated);

        // Пауза: без ожидания ресурс не запрашивается, остальные в этом прогоне не трогаются.
        var immediate = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(1, immediate.FailedResources);
        Assert.Equal(4, immediate.CompletedResources);
        Assert.Equal(1, calls);

        harness.Clock.Now += TimeSpan.FromSeconds(5);

        var retried = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(5, retried.CompletedResources);
        Assert.Equal(0, retried.FailedResources);
        Assert.Equal(2, calls);

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Profile);

        Assert.Equal("cursor-keep", state.Cursor);
    }

    [Fact]
    public async Task SyncAsync_Forbidden_StopsRunAndKeepsCursorForNextSession()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await harness.SignInAsync();
        await SeedIncrementalAsync(harness.Store, SyncResource.Profile, "cursor-keep");
        harness.Api.Profile = (_, _) => Task.FromException<SyncPageResponse<MyProfileResponse>>(
            ApiError(HttpStatusCode.Forbidden, "sync.forbidden"));

        var first = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.False(first.PausedForSession);
        Assert.Equal(1, first.FailedResources);
        Assert.Equal(0, first.CompletedResources);
        Assert.Single(harness.Api.Calls);
        Assert.DoesNotContain(harness.Events.Changes, args => args.Resource == SyncResource.Profile);

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Profile);

        Assert.Equal("cursor-keep", state.Cursor);

        // 403 не даёт постоянной паузы: следующий триггер (например, после смены сессии)
        // попробует снова.
        var second = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(1, second.FailedResources);
        Assert.Equal(2, harness.Api.Calls.Count);
    }

    [Theory]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task SyncAsync_RetryableStatus_KeepsCursorAndContinuesOtherResources(int status)
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await SeedIncrementalAsync(harness.Store, SyncResource.Profile, "cursor-keep");
        harness.Api.Profile = (_, _) => Task.FromException<SyncPageResponse<MyProfileResponse>>(
            ApiError((HttpStatusCode)status, "sync.temporary"));

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.False(result.PausedForSession);
        Assert.Equal(1, result.FailedResources);
        Assert.Equal(4, result.CompletedResources);
        Assert.Equal(4, harness.Events.Changes.Count);
        Assert.DoesNotContain(harness.Events.Changes, args => args.Resource == SyncResource.Profile);

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Profile);

        Assert.Equal("cursor-keep", state.Cursor);
    }

    [Fact]
    public async Task SyncAsync_TransportFailure_KeepsCursorAndContinuesOtherResources()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await SeedIncrementalAsync(harness.Store, SyncResource.Profile, "cursor-keep");
        harness.Api.Profile = (_, _) => Task.FromException<SyncPageResponse<MyProfileResponse>>(
            new HttpRequestException("transport"));

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(1, result.FailedResources);
        Assert.Equal(4, result.CompletedResources);

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Profile);

        Assert.Equal("cursor-keep", state.Cursor);
    }

    [Fact]
    public async Task SyncAsync_TimeoutFailure_KeepsCursorAndContinuesOtherResources()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await SeedIncrementalAsync(harness.Store, SyncResource.Profile, "cursor-keep");
        harness.Api.Profile = (_, _) => Task.FromException<SyncPageResponse<MyProfileResponse>>(
            new TaskCanceledException("timeout"));

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(1, result.FailedResources);
        Assert.Equal(4, result.CompletedResources);

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Profile);

        Assert.Equal("cursor-keep", state.Cursor);
    }

    [Fact]
    public async Task SyncAsync_RateLimited_FollowsBackoffScheduleWithoutMovingCursor()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await SeedIncrementalAsync(harness.Store, SyncResource.Profile, "cursor-keep");

        var calls = 0;

        harness.Api.Profile = (_, _) =>
        {
            calls++;

            if (calls == 1)
            {
                return Task.FromException<SyncPageResponse<MyProfileResponse>>(
                    ApiError(HttpStatusCode.TooManyRequests, "rate.limited"));
            }

            return Task.FromResult(EmptyPage<MyProfileResponse>());
        };

        var first = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(1, first.FailedResources);
        Assert.Equal(4, first.CompletedResources);
        Assert.Equal(1, calls);

        // Раньше 5 секунд ресурс не запрашивается.
        harness.Clock.Now += TimeSpan.FromSeconds(4);
        await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(1, calls);

        harness.Clock.Now += TimeSpan.FromSeconds(1);

        var retried = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(5, retried.CompletedResources);
        Assert.Equal(0, retried.FailedResources);
        Assert.Equal(2, calls);

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Profile);

        Assert.Equal("cursor-keep", state.Cursor);
    }

    [Fact]
    public async Task SyncAsync_ServerErrorInProfile_ContinuesRemainingResourcesAndRaisesTheirEvents()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await SeedIncrementalAsync(harness.Store, SyncResource.Profile, "cursor-keep");
        harness.Api.Profile = (_, _) => Task.FromException<SyncPageResponse<MyProfileResponse>>(
            ApiError(HttpStatusCode.InternalServerError, "server.error"));

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(4, result.CompletedResources);
        Assert.Equal(1, result.FailedResources);
        Assert.Equal(
            ["bookings", "favorites", "reviews", "support"],
            harness.Events.Changes.Select(args => ResourceName(args.Resource)));
    }

    [Fact]
    public async Task SyncAsync_EventAfterResource_IsRaisedEvenWhenNextResourceFails()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        harness.Api.Bookings = (_, _) => Task.FromException<SyncPageResponse<BookingResponse>>(
            ApiError(HttpStatusCode.InternalServerError, "server.error"));

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(4, result.CompletedResources);
        Assert.Equal(1, result.FailedResources);
        Assert.Equal(
            ["profile", "favorites", "reviews", "support"],
            harness.Events.Changes.Select(args => ResourceName(args.Resource)));
        Assert.DoesNotContain(harness.Events.Changes, args => args.Resource == SyncResource.Bookings);
    }

    [Fact]
    public async Task SyncAsync_InvalidPartialPage_IsNotAppliedAndDoesNotMoveCursor()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await SeedIncrementalAsync(harness.Store, SyncResource.Profile, "cursor-keep");

        // Живая строка без data — частичное тело: страницу применять нельзя.
        harness.Api.Profile = (_, _) => Task.FromResult(new SyncPageResponse<MyProfileResponse>(
            [new SyncChangeResponse<MyProfileResponse>(ProfileId, Start, null, null)],
            "cursor-new",
            false));

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(4, result.CompletedResources);
        Assert.Equal(1, result.FailedResources);
        Assert.DoesNotContain(
            harness.Recorder.IncrementalPages,
            page => page.Resource == SyncResource.Profile);
        Assert.DoesNotContain(harness.Events.Changes, args => args.Resource == SyncResource.Profile);

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Profile);

        Assert.Equal("cursor-keep", state.Cursor);
    }

    [Fact]
    public async Task SyncAsync_PageWithHasMoreButNoCursor_IsRejected()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        harness.Api.Profile = (_, _) => Task.FromResult(new SyncPageResponse<MyProfileResponse>(
            [new SyncChangeResponse<MyProfileResponse>(ProfileId, Start, null, Profile(ProfileId))],
            null,
            true));

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(4, result.CompletedResources);
        Assert.Equal(1, result.FailedResources);
        Assert.DoesNotContain(
            harness.Recorder.FullPages,
            page => page.Resource == SyncResource.Profile);
        Assert.DoesNotContain(harness.Events.Changes, args => args.Resource == SyncResource.Profile);
    }

    [Fact]
    public async Task SyncAsync_CallerCancellationMidPage_PropagatesWithoutApplyingPage()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);
        using var cancellation = new CancellationTokenSource();

        harness.Api.Profile = async (_, _) =>
        {
            cancellation.Cancel();
            await Task.Delay(Timeout.Infinite, cancellation.Token);

            return EmptyPage<MyProfileResponse>();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => harness.Service.SyncAsync(DeltaSyncTrigger.AppStart, cancellation.Token));

        Assert.Single(harness.Api.Calls);
        Assert.Empty(harness.Recorder.FullPages);
        Assert.Empty(harness.Events.Changes);
    }

    [Fact]
    public async Task SyncAsync_ConcurrentCalls_AreSingleFlight()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var maxActive = 0;
        var calls = 0;

        harness.Api.Profile = async (_, _) =>
        {
            var current = Interlocked.Increment(ref active);
            Interlocked.Exchange(ref maxActive, Math.Max(Volatile.Read(ref maxActive), current));
            Interlocked.Increment(ref calls);

            try
            {
                started.TrySetResult(true);
                await release.Task;

                return EmptyPage<MyProfileResponse>();
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        };

        var first = harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var second = harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        await Task.Delay(50);

        Assert.False(second.IsCompleted);

        release.SetResult(true);
        await Task.WhenAll(first, second);

        Assert.Equal(1, Volatile.Read(ref maxActive));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RequestSync_WhileRunInProgress_RunsOneMorePass()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        harness.Api.Profile = async (_, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                started.TrySetResult(true);
                await release.Task;
            }

            return EmptyPage<MyProfileResponse>();
        };

        var first = harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        harness.Service.RequestSync(DeltaSyncTrigger.Manual);
        release.SetResult(true);
        await first;

        Assert.Equal(2, calls);
        Assert.Equal(10, harness.Api.Calls.Count);
    }

    [Fact]
    public async Task SyncAsync_NoOwner_ReturnsPausedForSessionWithoutHttp()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);
        harness.Owner.Owner = null;

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.True(result.PausedForSession);
        Assert.False(result.Offline);
        Assert.Equal(0, result.CompletedResources);
        Assert.Equal(0, result.FailedResources);
        Assert.Empty(harness.Api.Calls);
        Assert.Empty(harness.Events.Changes);
    }

    [Fact]
    public async Task SyncAsync_Offline_ReturnsOfflineWithoutHttp()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);
        harness.Connectivity.IsOnline = false;

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.True(result.Offline);
        Assert.False(result.PausedForSession);
        Assert.Equal(0, result.CompletedResources);
        Assert.Empty(harness.Api.Calls);
    }

    [Fact]
    public async Task SyncAsync_OldServer404_PausesDeltaUntilNextSessionAndKeepsData()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await SeedIncrementalAsync(harness.Store, SyncResource.Profile, "cursor-keep");
        harness.Api.Profile = (_, _) => Task.FromException<SyncPageResponse<MyProfileResponse>>(
            ApiError(HttpStatusCode.NotFound, "sync.notFound"));

        var first = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.True(first.DeltaUnavailable);
        Assert.False(first.PausedForSession);
        Assert.Equal(1, first.FailedResources);
        Assert.Equal(0, first.CompletedResources);
        Assert.Single(harness.Api.Calls);
        Assert.DoesNotContain(harness.Events.Changes, args => args.Resource == SyncResource.Profile);

        var unchanged = await harness.Store.GetStateAsync(OwnerId, SyncResource.Profile);

        Assert.Equal("cursor-keep", unchanged.Cursor);

        // Та же сессия: ни одного нового HTTP-запроса.
        var second = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.True(second.DeltaUnavailable);
        Assert.Single(harness.Api.Calls);

        // Новая сессия снова пробует маршрут; данные не очищены.
        harness.Api.Profile = (_, _) => Task.FromResult(EmptyPage<MyProfileResponse>());
        await harness.Session.AdoptAsync(new StoredTokens("access-2", "refresh-2"));

        var third = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.False(third.DeltaUnavailable);
        Assert.Equal(5, third.CompletedResources);
        Assert.Equal(2, harness.Api.Calls.Count(call => call.Resource == "profile"));

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Profile);

        Assert.Equal("cursor-keep", state.Cursor);
    }

    [Fact]
    public async Task SyncAsync_InterruptedFullSync_ContinuesFromFullCursorInSameGeneration()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);
        var generation = await harness.Store.BeginFullSyncAsync(OwnerId, SyncResource.Favorites);

        await harness.Store.ApplyFullPageAsync(OwnerId, SyncResource.Favorites, generation, "full-cursor", []);
        harness.Api.Favorites = (_, _) => Task.FromResult(SinglePage(
            FavoriteId,
            Favorite(FavoriteId),
            "full-final"));

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(5, result.CompletedResources);

        var favoritesCall = Assert.Single(harness.Api.Calls, call => call.Resource == "favorites");

        Assert.Equal("full-cursor", favoritesCall.Cursor);
        Assert.DoesNotContain(SyncResource.Favorites, harness.Recorder.BegunFull);

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Favorites);

        Assert.Equal("full-final", state.Cursor);
        Assert.Null(state.FullGeneration);
        Assert.Null(state.FullCursor);

        var applied = Assert.Single(harness.Events.Changes, args => args.Resource == SyncResource.Favorites);

        Assert.True(applied.IsFullSync);
        Assert.False(applied.ResetOccurred);
    }

    [Fact]
    public async Task SyncAsync_OwnerChangesMidRun_StopsResourceWithoutApplyingPage()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);

        await SeedIncrementalAsync(harness.Store, SyncResource.Profile, "cursor-keep");
        harness.Api.Profile = (_, _) =>
        {
            harness.Owner.Owner = OtherOwnerId;

            return Task.FromResult(SinglePage(ProfileId, Profile(ProfileId), "cursor-new"));
        };

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.True(result.PausedForSession);
        Assert.Equal(1, result.FailedResources);
        Assert.Equal(0, result.CompletedResources);
        Assert.Single(harness.Api.Calls);
        Assert.Empty(harness.Recorder.IncrementalPages);
        Assert.Empty(harness.Events.Changes);

        var state = await harness.Store.GetStateAsync(OwnerId, SyncResource.Profile);

        Assert.Equal("cursor-keep", state.Cursor);
    }

    [Fact]
    public async Task SyncAsync_ExistingLocalCacheAndPendingOutbox_AreUntouched()
    {
        var harness = new DeltaSyncHarness(OwnerId, Start);
        var cache = new InMemoryLocalCache(harness.Clock);

        await cache.WriteAsync(CacheKeys.User("probe"), "keep");
        var before = await cache.ReadAsync<string>(CacheKeys.User("probe"));

        var outbox = new InMemoryOutboxStore();
        var enqueued = await outbox.EnqueueAsync(
            OwnerId,
            OutboxOperations.SetFavorite(FavoriteId, true) with { IdempotencyKey = "outbox-key" },
            Start);

        var result = await harness.Service.SyncAsync(DeltaSyncTrigger.AppStart);

        Assert.Equal(5, result.CompletedResources);

        var after = await cache.ReadAsync<string>(CacheKeys.User("probe"));

        Assert.NotNull(before);
        Assert.NotNull(after);
        Assert.Equal("keep", after.Value);
        Assert.Equal(before.SavedAt, after.SavedAt);

        var operation = Assert.Single(await outbox.GetOperationsAsync(OwnerId));

        Assert.Equal(enqueued.Id, operation.Id);
        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Equal("outbox-key", operation.IdempotencyKey);
        Assert.Equal(1, await outbox.CountUnsentAsync(OwnerId));
    }

    private static SyncResource[] AllResources() =>
    [
        SyncResource.Profile,
        SyncResource.Bookings,
        SyncResource.Favorites,
        SyncResource.Reviews,
        SyncResource.Support,
    ];

    private static string ResourceName(SyncResource resource) => SyncResourceNames.Name(resource);

    private static async Task SeedIncrementalAsync(
        InMemorySyncStore store,
        SyncResource resource,
        string cursor)
    {
        var generation = await store.BeginFullSyncAsync(OwnerId, resource);

        await store.ApplyFullPageAsync(OwnerId, resource, generation, null, []);
        await store.CompleteFullSyncAsync(OwnerId, resource, generation, cursor);
    }

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, params string[] codes) =>
        new(statusCode, "Request failed.", codes, new Dictionary<string, string[]>());

    private static SyncPageResponse<T> EmptyPage<T>()
        where T : class =>
        new([], null, false);

    private static SyncPageResponse<MyProfileResponse> SinglePage(
        Guid id,
        MyProfileResponse data,
        string? nextCursor) =>
        new([new SyncChangeResponse<MyProfileResponse>(id, Start, null, data)], nextCursor, false);

    private static SyncPageResponse<FavoriteBarberResponse> SinglePage(
        Guid id,
        FavoriteBarberResponse data,
        string nextCursor) =>
        new([new SyncChangeResponse<FavoriteBarberResponse>(id, Start, null, data)], nextCursor, false);

    private static MyProfileResponse Profile(Guid id) =>
        new(
            id,
            "user@example.com",
            "Имя",
            "Фамилия",
            null,
            null,
            UserRole.Customer,
            null,
            true,
            false,
            Start,
            null,
            false,
            PhotoModerationStatus.Approved,
            null,
            Start,
            TelegramUsername: null,
            IsTelegramUsernameVerified: false,
            MaxUsername: null);

    private static BookingResponse Booking(Guid id) =>
        new(
            id,
            OwnerId,
            OtherOwnerId,
            id,
            id,
            Start,
            Start.AddHours(1),
            100m,
            BookingStatus.Confirmed,
            "booking-key",
            null,
            null,
            null,
            Start,
            false);

    private static FavoriteBarberResponse Favorite(Guid id) =>
        new(
            id,
            "Мастер",
            null,
            Grade.None,
            null,
            0,
            true,
            true,
            null,
            null,
            null,
            Start);

    private static MyReviewResponse Review(Guid id) =>
        new(
            id,
            5,
            null,
            true,
            Start,
            Start,
            new MyReviewBarberResponse(OtherOwnerId, "Мастер"),
            new MyReviewVisitResponse(BookingId, Start, "Europe/Moscow", 100m, "Услуга", "Салон"));

    /// <summary>
    /// Сборка движка с хранилищем в памяти, подменёнными API и владельцем и фиксированными часами.
    /// </summary>
    private sealed class DeltaSyncHarness
    {
        public DeltaSyncHarness(Guid ownerId, DateTimeOffset now)
        {
            Owner = new DeltaOwnerProvider(ownerId);
            Tokens = new DeltaTokenStore();
            Session = new TokenSession(Tokens);
            Recorder = new RecordingSyncStore(Store);
            Clock = new DeltaTestClock(now);
            Events = new DeltaEvents();
            Diagnostics = new CapturingDiagnostics();

            Service = new DeltaSyncService(
                Recorder,
                Owner,
                Connectivity,
                Session,
                Api,
                Events.Events,
                Clock,
                Diagnostics);
        }

        public InMemorySyncStore Store { get; } = new();

        public RecordingSyncStore Recorder { get; }

        public DeltaOwnerProvider Owner { get; }

        public DeltaConnectivity Connectivity { get; } = new();

        public DeltaTokenStore Tokens { get; }

        public TokenSession Session { get; }

        public FakeSyncApi Api { get; } = new();

        public DeltaEvents Events { get; }

        public CapturingDiagnostics Diagnostics { get; }

        public DeltaTestClock Clock { get; }

        public DeltaSyncService Service { get; }

        public Task SignInAsync() =>
            Session.AdoptAsync(new StoredTokens("access-1", "refresh-1"));
    }

    private sealed class DeltaOwnerProvider(Guid? owner) : IOutboxOwnerProvider
    {
        public Guid? Owner { get; set; } = owner;

        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Owner);
    }

    private sealed class DeltaConnectivity : IConnectivity
    {
        public bool IsOnline { get; set; } = true;

        public event EventHandler? Changed;

        public void Raise(bool isOnline)
        {
            IsOnline = isOnline;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class DeltaTokenStore : ITokenStore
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

    private sealed class DeltaTestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class DeltaEvents
    {
        public SyncEvents Events { get; } = new();

        public List<SyncAppliedEventArgs> Changes { get; } = [];

        public DeltaEvents() => Events.Changed += (_, args) => Changes.Add(args);
    }

    private sealed class CapturingDiagnostics : ISyncDiagnostics
    {
        public List<SyncDiagnostic> Events { get; } = [];

        public void Record(SyncDiagnostic diagnostic) => Events.Add(diagnostic);
    }

    private sealed class FakeSyncApi : ISyncApi
    {
        private readonly object _gate = new();
        private readonly List<ApiCall> _calls = [];

        public Func<string?, CancellationToken, Task<SyncPageResponse<BookingResponse>>> Bookings { get; set; } =
            (_, _) => Task.FromResult(Empty<BookingResponse>());

        public Func<string?, CancellationToken, Task<SyncPageResponse<FavoriteBarberResponse>>> Favorites { get; set; } =
            (_, _) => Task.FromResult(Empty<FavoriteBarberResponse>());

        public Func<string?, CancellationToken, Task<SyncPageResponse<MyReviewResponse>>> Reviews { get; set; } =
            (_, _) => Task.FromResult(Empty<MyReviewResponse>());

        public Func<string?, CancellationToken, Task<SyncPageResponse<MyProfileResponse>>> Profile { get; set; } =
            (_, _) => Task.FromResult(Empty<MyProfileResponse>());

        public Func<string?, CancellationToken, Task<SyncPageResponse<SupportRequestDetailResponse>>> Support { get; set; } =
            (_, _) => Task.FromResult(Empty<SupportRequestDetailResponse>());

        public IReadOnlyList<ApiCall> Calls
        {
            get
            {
                lock (_gate)
                {
                    return [.. _calls];
                }
            }
        }

        public Task<SyncPageResponse<BookingResponse>> GetBookingsAsync(
            string? cursor,
            int limit,
            CancellationToken cancellationToken = default)
        {
            Record("bookings", cursor, limit);

            return Bookings(cursor, cancellationToken);
        }

        public Task<SyncPageResponse<FavoriteBarberResponse>> GetFavoritesAsync(
            string? cursor,
            int limit,
            CancellationToken cancellationToken = default)
        {
            Record("favorites", cursor, limit);

            return Favorites(cursor, cancellationToken);
        }

        public Task<SyncPageResponse<MyReviewResponse>> GetReviewsAsync(
            string? cursor,
            int limit,
            CancellationToken cancellationToken = default)
        {
            Record("reviews", cursor, limit);

            return Reviews(cursor, cancellationToken);
        }

        public Task<SyncPageResponse<MyProfileResponse>> GetProfileAsync(
            string? cursor,
            int limit,
            CancellationToken cancellationToken = default)
        {
            Record("profile", cursor, limit);

            return Profile(cursor, cancellationToken);
        }

        public Task<SyncPageResponse<SupportRequestDetailResponse>> GetSupportAsync(
            string? cursor,
            int limit,
            CancellationToken cancellationToken = default)
        {
            Record("support", cursor, limit);

            return Support(cursor, cancellationToken);
        }

        private static SyncPageResponse<T> Empty<T>()
            where T : class =>
            new([], null, false);

        private void Record(string resource, string? cursor, int limit)
        {
            lock (_gate)
            {
                _calls.Add(new ApiCall(resource, cursor, limit));
            }
        }
    }

    private sealed record ApiCall(string Resource, string? Cursor, int Limit);

    /// <summary>
    /// Декоратор хранилища: запоминает применённые страницы и вызовы полной синхронизации,
    /// не меняя поведения <see cref="InMemorySyncStore"/>.
    /// </summary>
    private sealed class RecordingSyncStore : ISyncStore
    {
        private readonly InMemorySyncStore _inner;
        private readonly object _gate = new();
        private readonly List<RecordedPage> _incrementalPages = [];
        private readonly List<RecordedPage> _fullPages = [];
        private readonly List<SyncResource> _begunFull = [];

        public RecordingSyncStore(InMemorySyncStore inner) => _inner = inner;

        public IReadOnlyList<RecordedPage> IncrementalPages
        {
            get
            {
                lock (_gate)
                {
                    return [.. _incrementalPages];
                }
            }
        }

        public IReadOnlyList<RecordedPage> FullPages
        {
            get
            {
                lock (_gate)
                {
                    return [.. _fullPages];
                }
            }
        }

        public IReadOnlyList<SyncResource> BegunFull
        {
            get
            {
                lock (_gate)
                {
                    return [.. _begunFull];
                }
            }
        }

        public Task<SyncState> GetStateAsync(
            Guid ownerId,
            SyncResource resource,
            CancellationToken ct = default) =>
            _inner.GetStateAsync(ownerId, resource, ct);

        public async Task ApplyIncrementalPageAsync(
            Guid ownerId,
            SyncResource resource,
            string? cursor,
            IReadOnlyList<SyncEntityChange> changes,
            CancellationToken ct = default)
        {
            await _inner.ApplyIncrementalPageAsync(ownerId, resource, cursor, changes, ct).ConfigureAwait(false);

            lock (_gate)
            {
                _incrementalPages.Add(new RecordedPage(resource, cursor, [.. changes], null));
            }
        }

        public async Task<string> BeginFullSyncAsync(
            Guid ownerId,
            SyncResource resource,
            CancellationToken ct = default)
        {
            var generation = await _inner.BeginFullSyncAsync(ownerId, resource, ct).ConfigureAwait(false);

            lock (_gate)
            {
                _begunFull.Add(resource);
            }

            return generation;
        }

        public async Task ApplyFullPageAsync(
            Guid ownerId,
            SyncResource resource,
            string generation,
            string? nextCursor,
            IReadOnlyList<SyncEntityChange> changes,
            CancellationToken ct = default)
        {
            await _inner
                .ApplyFullPageAsync(ownerId, resource, generation, nextCursor, changes, ct)
                .ConfigureAwait(false);

            lock (_gate)
            {
                _fullPages.Add(new RecordedPage(resource, nextCursor, [.. changes], generation));
            }
        }

        public Task CompleteFullSyncAsync(
            Guid ownerId,
            SyncResource resource,
            string generation,
            string? cursor,
            CancellationToken ct = default) =>
            _inner.CompleteFullSyncAsync(ownerId, resource, generation, cursor, ct);

        public Task ClearOwnerAsync(Guid ownerId, CancellationToken ct = default) =>
            _inner.ClearOwnerAsync(ownerId, ct);
    }

    private sealed record RecordedPage(
        SyncResource Resource,
        string? NextCursor,
        IReadOnlyList<SyncEntityChange> Changes,
        string? CursorOrGeneration);
}
