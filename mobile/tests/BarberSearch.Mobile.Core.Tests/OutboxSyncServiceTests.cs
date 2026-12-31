using System.Net;
using System.Text.Json;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.Bookings.CreateBooking;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Reviews.UpdateReview;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Bookings;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Api.Reviews;
using BarberSearch.Mobile.Core.Api.Support;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Движок синхронизации: FIFO, single-flight, backoff, классификация ошибок, 401, профиль.
/// </summary>
/// <remarks>
/// Хранилище в памяти, HTTP-клиенты подменены, часы фиксированы: тесты проверяют решения
/// движка без сети и без ожидания реальных пауз. События собираются подписчиком.
/// </remarks>
public sealed class OutboxSyncServiceTests
{
    private static readonly Guid OwnerId = Guid.Parse("9ea00000-0000-4000-8000-000000000001");
    private static readonly Guid OtherOwnerId = Guid.Parse("9ea00000-0000-4000-8000-000000000002");
    private static readonly Guid BarberId = Guid.Parse("9ea00000-0000-4000-8000-0000000000b1");
    private static readonly Guid BookingId = Guid.Parse("9ea00000-0000-4000-8000-0000000000d1");
    private static readonly Guid ReviewId = Guid.Parse("9ea00000-0000-4000-8000-0000000000c1");
    private static readonly Guid SupportRequestId = Guid.Parse("9ea00000-0000-4000-8000-0000000000e1");
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SyncAsync_FavoriteSuccess_DeletesRowAndNotifiesCompleted()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var enqueued = await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.False(result.Offline);
        Assert.False(result.PausedForSession);
        Assert.Equal(1, result.CompletedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(0, result.PendingCount);
        Assert.Equal(new[] { (OwnerId, BarberId) }, harness.Favorites.AddCalls);
        Assert.Empty(harness.Favorites.RemoveCalls);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));

        var change = Assert.Single(harness.Changes);

        Assert.Equal(OutboxChangeKind.Completed, change.Kind);
        Assert.Equal(enqueued.Id, change.Operation.Id);
    }

    [Fact]
    public async Task SyncAsync_TwoMessagesSameEntity_SendsStrictFifo()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Support.Send = (_, _, _) => Task.FromResult(MessageResponse());

        await EnqueueAsync(
            harness,
            OutboxOperations.SendSupportMessage(SupportRequestId, "первое"),
            "key-1");
        await EnqueueAsync(
            harness,
            OutboxOperations.SendSupportMessage(SupportRequestId, "второе"),
            "key-2");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(2, result.CompletedCount);
        Assert.Collection(
            harness.Support.SendCalls,
            call =>
            {
                Assert.Equal("первое", call.Body);
                Assert.Equal("key-1", call.ClientMessageId);
            },
            call =>
            {
                Assert.Equal("второе", call.Body);
                Assert.Equal("key-2", call.ClientMessageId);
            });
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task SyncAsync_RetryableFailureInOneEntity_OtherEntitiesContinue()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Favorites.Add = (_, _, _) =>
            Task.FromException(new HttpRequestException("offline"));

        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");
        await EnqueueAsync(
            harness,
            OutboxOperations.CancelBooking(BookingId),
            "key-2");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(1, result.PendingCount);
        Assert.Single(harness.Favorites.AddCalls);
        Assert.Single(harness.Bookings.CancelCalls);

        var remaining = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationKind.FavoriteSet, remaining.Kind);
        Assert.Equal(OutboxOperationStatus.Pending, remaining.Status);
        Assert.Equal(1, remaining.Attempts);
        Assert.Equal("transport", remaining.LastErrorCode);
        Assert.Equal(Start.AddSeconds(5), remaining.NextAttemptAt);
    }

    [Fact]
    public async Task SyncAsync_FailedHead_BlocksLaterRowsOfSameEntity()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var calls = 0;

        harness.Support.Send = (_, _, _) =>
            Interlocked.Increment(ref calls) == 1
                ? Task.FromException<SupportMessageResponse>(
                    ApiError(HttpStatusCode.NotFound, "support.request.notFound"))
                : Task.FromResult(MessageResponse());

        await EnqueueAsync(
            harness,
            OutboxOperations.SendSupportMessage(SupportRequestId, "первое"),
            "key-1");
        await EnqueueAsync(
            harness,
            OutboxOperations.SendSupportMessage(SupportRequestId, "второе"),
            "key-2");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, calls);
        Assert.Equal(0, result.CompletedCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Equal(2, result.PendingCount);

        var operations = await harness.Store.GetOperationsAsync(OwnerId);

        Assert.Equal(2, operations.Count);
        Assert.Equal(OutboxOperationStatus.Failed, operations[0].Status);
        Assert.Equal("support.request.notFound", operations[0].LastErrorCode);
        Assert.Equal(OutboxOperationStatus.Pending, operations[1].Status);
        Assert.Contains(harness.Changes, change => change.Kind == OutboxChangeKind.Failed);
    }

    [Fact]
    public async Task SyncAsync_RepeatedRetryableFailures_FollowBackoffSchedule()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var now = Start;

        harness.Favorites.Add = (_, _, _) =>
            Task.FromException(new HttpRequestException("offline"));

        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");

        TimeSpan[] schedule =
        [
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(15),
            TimeSpan.FromSeconds(60),
            TimeSpan.FromMinutes(5),
            TimeSpan.FromMinutes(15),
            TimeSpan.FromHours(1),
        ];

        for (var attempt = 1; attempt <= schedule.Length; attempt++)
        {
            harness.Clock.Now = now;

            await harness.Sync.SyncAsync(OutboxSyncTrigger.ManualRetry);

            var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

            Assert.Equal(attempt, operation.Attempts);
            Assert.Equal(now + schedule[attempt - 1], operation.NextAttemptAt);

            now = operation.NextAttemptAt!.Value;
        }
    }

    [Fact]
    public async Task SyncAsync_ScreenTimer_RespectsBackoffAndPullToRefreshForces()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);

        harness.Favorites.Add = (_, _, _) =>
            Task.FromException(new HttpRequestException("offline"));

        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");

        await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Single(harness.Favorites.AddCalls);

        await harness.Sync.SyncAsync(OutboxSyncTrigger.ScreenTimer);

        Assert.Single(harness.Favorites.AddCalls);

        await harness.Sync.SyncAsync(OutboxSyncTrigger.PullToRefresh);

        Assert.Equal(2, harness.Favorites.AddCalls.Count);
    }

    [Fact]
    public async Task SyncAsync_BookingCancelInvalidStatus_MarksFailed()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);

        harness.Bookings.Cancel = (_, _, _) =>
            Task.FromException(ApiError(HttpStatusCode.Conflict, "booking.cancel.invalidStatus"));

        await EnqueueAsync(
            harness,
            OutboxOperations.CancelBooking(BookingId),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.FailedCount);
        Assert.Equal(1, result.PendingCount);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Failed, operation.Status);
        Assert.Equal(409, operation.LastHttpStatus);
        Assert.Equal("booking.cancel.invalidStatus", operation.LastErrorCode);
        Assert.Null(operation.NextAttemptAt);
        Assert.Contains(harness.Changes, change => change.Kind == OutboxChangeKind.Failed);
    }

    [Fact]
    public async Task SyncAsync_ReviewDeleteNotFound_TreatedAsSuccess()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);

        harness.Reviews.Delete = (_, _) =>
            Task.FromException(ApiError(HttpStatusCode.NotFound, "review.notFound"));

        await EnqueueAsync(
            harness,
            OutboxOperations.DeleteReview(ReviewId),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Single(harness.Reviews.DeleteCalls);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task SyncAsync_ReviewDeleteNotFoundWithoutCode_TreatedAsSuccess()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);

        harness.Reviews.Delete = (_, _) =>
            Task.FromException(ApiError(HttpStatusCode.NotFound));

        await EnqueueAsync(
            harness,
            OutboxOperations.DeleteReview(ReviewId),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task SyncAsync_FavoriteAddDuplicate_TreatedAsSuccess()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);

        harness.Favorites.Add = (_, _, _) =>
            Task.FromException(ApiError(HttpStatusCode.Conflict, "user.addFavorite.duplicate"));

        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task SyncAsync_FavoriteRemoveNotFound_TreatedAsSuccess()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);

        harness.Favorites.Remove = (_, _, _) =>
            Task.FromException(ApiError(HttpStatusCode.NotFound, "user.removeFavorite.notFound"));

        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, false),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task SyncAsync_FavoriteSelf_MarksFailed()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);

        harness.Favorites.Add = (_, _, _) =>
            Task.FromException(ApiError(HttpStatusCode.BadRequest, "user.addFavorite.self"));

        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.FailedCount);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Failed, operation.Status);
        Assert.Equal(400, operation.LastHttpStatus);
        Assert.Equal("user.addFavorite.self", operation.LastErrorCode);
    }

    [Fact]
    public async Task SyncAsync_UnauthorizedWithEndedSession_PausesWithoutFailed()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        await harness.Session.AdoptAsync(new StoredTokens("access", "refresh"));
        harness.Favorites.Add = async (_, _, cancellationToken) =>
        {
            await harness.Session.ClearAsync(cancellationToken);

            throw ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized");
        };

        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.True(result.PausedForSession);
        Assert.False(result.Offline);
        Assert.Equal(0, result.FailedCount);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Equal(401, operation.LastHttpStatus);
        Assert.Equal("auth.401", operation.LastErrorCode);
        Assert.Null(operation.NextAttemptAt);
        Assert.Equal(1, operation.Attempts);
        Assert.DoesNotContain(harness.Changes, change => change.Kind == OutboxChangeKind.Failed);
    }

    [Fact]
    public async Task SyncAsync_UnauthorizedWithLiveSession_RetriesWithBackoff()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        await harness.Session.AdoptAsync(new StoredTokens("access", "refresh"));
        harness.Favorites.Add = (_, _, _) =>
            Task.FromException(ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.False(result.PausedForSession);
        Assert.Equal(0, result.FailedCount);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Equal(401, operation.LastHttpStatus);
        Assert.Equal("auth.401", operation.LastErrorCode);
        Assert.Equal(Start.AddSeconds(5), operation.NextAttemptAt);
        Assert.Equal(1, operation.Attempts);
    }

    [Fact]
    public async Task SyncAsync_Offline_DoesNotTouchHttp()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Connectivity.IsOnline = false;

        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.True(result.Offline);
        Assert.Equal(0, result.CompletedCount);
        Assert.Equal(1, result.PendingCount);
        Assert.Empty(harness.Favorites.AddCalls);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
    }

    [Fact]
    public async Task SyncAsync_NoOwner_PausesWithoutHttp()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Owner.Owner = null;

        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.True(result.PausedForSession);
        Assert.Empty(harness.Favorites.AddCalls);
        Assert.Equal(1, await harness.Store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task SyncAsync_OtherOwnerRows_AreNotVisibleOrSent()
    {
        var harness = new OutboxSyncHarness(OtherOwnerId, Start);

        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1",
            OwnerId);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(0, result.CompletedCount);
        Assert.Empty(harness.Favorites.AddCalls);
        Assert.Equal(1, await harness.Store.CountUnsentAsync(OwnerId));
        Assert.Equal(0, await harness.Store.CountUnsentAsync(OtherOwnerId));
    }

    [Fact]
    public async Task SyncAsync_ProfilePreflight_PassesServerAvatarToPut()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Account.Profile = _ => Task.FromResult(Profile(OwnerId, "https://cdn/avatar.jpg"));

        await EnqueueAsync(
            harness,
            OutboxOperations.UpdateProfile("Имя", "Фамилия", "+7 900 000-00-00"),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);

        var update = Assert.Single(harness.Account.UpdateCalls);

        Assert.Equal(OwnerId, update.UserId);
        Assert.Equal("Имя", update.FirstName);
        Assert.Equal("Фамилия", update.LastName);
        Assert.Equal("+7 900 000-00-00", update.PhoneNumber);
        Assert.Equal("https://cdn/avatar.jpg", update.AvatarUrl);
        Assert.Null(update.TelegramUsername);
        Assert.Null(update.MaxUsername);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task SyncAsync_ProfileUpdate_PassesUsernamesToPut()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Account.Profile = _ => Task.FromResult(Profile(OwnerId, null));

        await EnqueueAsync(
            harness,
            OutboxOperations.UpdateProfile(
                "Имя",
                "Фамилия",
                null,
                telegramUsername: "new_tg",
                maxUsername: string.Empty),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);

        var update = Assert.Single(harness.Account.UpdateCalls);

        Assert.Equal("new_tg", update.TelegramUsername);
        Assert.Equal(string.Empty, update.MaxUsername);
    }

    [Fact]
    public async Task SyncAsync_ProfilePreflightFailure_DoesNotSendPut()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Account.Profile = _ =>
            Task.FromException<MyProfileResponse>(new HttpRequestException("offline"));

        await EnqueueAsync(
            harness,
            OutboxOperations.UpdateProfile("Имя", "Фамилия", null),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(0, result.CompletedCount);
        Assert.Empty(harness.Account.UpdateCalls);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Equal("transport", operation.LastErrorCode);
        Assert.Equal(Start.AddSeconds(5), operation.NextAttemptAt);
    }

    [Fact]
    public async Task SyncAsync_ProfilePreflightOtherOwner_PausesWithoutPut()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Account.Profile = _ => Task.FromResult(Profile(OtherOwnerId, null));

        await EnqueueAsync(
            harness,
            OutboxOperations.UpdateProfile("Имя", "Фамилия", null),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.True(result.PausedForSession);
        Assert.Empty(harness.Account.UpdateCalls);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Null(operation.LastErrorCode);
        Assert.Null(operation.NextAttemptAt);
    }

    [Fact]
    public async Task SyncAsync_ReviewCreate_RetryKeepsIdempotencyKey()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var calls = 0;

        harness.Reviews.Create = (_, _, _, _, _) =>
            Interlocked.Increment(ref calls) == 1
                ? Task.FromException<Guid>(new HttpRequestException("offline"))
                : Task.FromResult(Guid.NewGuid());

        await EnqueueAsync(
            harness,
            OutboxOperations.CreateReview(BookingId, 5, "Отлично"),
            "key-1");

        await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        harness.Clock.Now = Start.AddSeconds(5);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.PullToRefresh);

        Assert.Equal(1, result.CompletedCount);
        Assert.Equal(2, harness.Reviews.CreateCalls.Count);
        Assert.All(
            harness.Reviews.CreateCalls,
            call => Assert.Equal("key-1", call.IdempotencyKey));
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task SyncAsync_RecoveredInFlight_IsSentWithSameKeyAndAttempts()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var enqueued = await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");

        await harness.Store.ClaimAsync(OwnerId, enqueued.Id, Start);
        var recovered = await harness.Store.RecoverInFlightAsync(Start.AddMinutes(1));

        Assert.Equal(1, recovered);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));
        Assert.Equal(new[] { (OwnerId, BarberId) }, harness.Favorites.AddCalls);
    }

    [Fact]
    public async Task SyncAsync_Cancellation_ReturnsInFlightToPendingWithoutError()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Favorites.Add = async (_, _, cancellationToken) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        };

        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");

        using var source = new CancellationTokenSource();
        var sync = harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart, source.Token);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        source.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sync);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Equal(1, operation.Attempts);
        Assert.Null(operation.LastErrorCode);
        Assert.Null(operation.NextAttemptAt);
    }

    [Fact]
    public async Task SyncAsync_TimeoutWithLiveToken_IsRetryableTransport()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);

        harness.Favorites.Add = (_, _, _) =>
            Task.FromException(new OperationCanceledException("timeout"));

        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(0, result.FailedCount);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Equal("transport", operation.LastErrorCode);
        Assert.Equal(Start.AddSeconds(5), operation.NextAttemptAt);
    }

    [Fact]
    public async Task SyncAsync_ConcurrentCalls_RunSingleFlight()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var maxActive = 0;

        harness.Favorites.Add = async (_, _, _) =>
        {
            var current = Interlocked.Increment(ref active);
            Interlocked.Exchange(ref maxActive, Math.Max(Volatile.Read(ref maxActive), current));
            started.TrySetResult(true);

            try
            {
                await release.Task;
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        };

        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");

        var first = harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var second = harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        await Task.Delay(50);

        Assert.False(second.IsCompleted);

        release.SetResult(true);
        await Task.WhenAll(first, second);

        Assert.Equal(1, Volatile.Read(ref maxActive));
        Assert.Single(harness.Favorites.AddCalls);
    }

    [Fact]
    public async Task SyncAsync_InFlightRow_IsRecoveredAtStartOfRun()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var enqueued = await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-1");

        await harness.Store.ClaimAsync(OwnerId, enqueued.Id, Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));
        Assert.Single(harness.Favorites.AddCalls);
    }

    [Theory]
    [InlineData(BookingStatus.Completed)]
    [InlineData(BookingStatus.NoShow)]
    public async Task SyncAsync_BookingCancelWithCurrentFinalStatus_CreatesConflict(BookingStatus status)
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Cancel = (_, _, _) => Task.FromException(
            CurrentError(
                HttpStatusCode.Conflict,
                "booking.cancel.invalidStatus",
                BookingSnapshot(status)));

        await EnqueueAsync(
            harness,
            OutboxOperations.CancelBooking(BookingId),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.ConflictCount);
        Assert.Equal(0, result.CompletedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(1, result.PendingCount);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Conflict, operation.Status);
        Assert.NotNull(operation.Conflict);
        Assert.Equal("booking.cancel.invalidStatus", operation.Conflict!.Code);
        Assert.Equal("bookings", operation.Conflict.Resource);
        Assert.Equal(BookingId, operation.Conflict.EntityId);
        Assert.Equal(Start, operation.Conflict.CurrentUpdatedAt);
        Assert.NotNull(operation.Conflict.CurrentJson);
        Assert.Equal(409, operation.LastHttpStatus);
        Assert.Equal("booking.cancel.invalidStatus", operation.LastErrorCode);
        Assert.Null(operation.NextAttemptAt);
        Assert.Contains(
            harness.Changes,
            change => change.Kind == OutboxChangeKind.Conflict
                && change.Operation.Id == operation.Id);
        Assert.DoesNotContain(
            harness.Changes,
            change => change.Kind is OutboxChangeKind.Failed or OutboxChangeKind.Completed);
    }

    [Fact]
    public async Task SyncAsync_BookingCancelWithCurrentCancelled_CompletesRow()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Cancel = (_, _, _) => Task.FromException(
            CurrentError(
                HttpStatusCode.Conflict,
                "booking.cancel.invalidStatus",
                BookingSnapshot(BookingStatus.Cancelled)));

        await EnqueueAsync(
            harness,
            OutboxOperations.CancelBooking(BookingId),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Equal(0, result.ConflictCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));

        var change = Assert.Single(harness.Changes);

        Assert.Equal(OutboxChangeKind.Completed, change.Kind);
    }

    [Fact]
    public async Task SyncAsync_BookingCancelConcurrencyWithCurrentPending_RemainsRetryable()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Cancel = (_, _, _) => Task.FromException(
            CurrentError(
                HttpStatusCode.Conflict,
                "booking.update.concurrencyConflict",
                BookingSnapshot(BookingStatus.Pending)));

        await EnqueueAsync(
            harness,
            OutboxOperations.CancelBooking(BookingId),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(0, result.FailedCount);
        Assert.Equal(0, result.ConflictCount);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Null(operation.Conflict);
        Assert.Equal("booking.update.concurrencyConflict", operation.LastErrorCode);
        Assert.Equal(Start.AddSeconds(5), operation.NextAttemptAt);
    }

    [Fact]
    public async Task SyncAsync_ReviewUpdateConflictWithSameData_CompletesAndPassesVersion()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var version = Start.AddHours(-1);
        harness.Reviews.Update = (_, _, _, _, _) => Task.FromException<UpdateReviewResponse>(
            CurrentError(
                HttpStatusCode.Conflict,
                "review.update.concurrencyConflict",
                ReviewSnapshot(5, "Отлично")));

        await EnqueueAsync(
            harness,
            OutboxOperations.UpdateReview(ReviewId, 5, "Отлично", version),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Equal(0, result.ConflictCount);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));

        var call = Assert.Single(harness.Reviews.UpdateCalls);

        Assert.Equal(version, call.ExpectedUpdatedAt);
    }

    [Fact]
    public async Task SyncAsync_ReviewUpdateConflictWithDifferentData_CreatesConflict()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var version = Start.AddHours(-1);
        harness.Reviews.Update = (_, _, _, _, _) => Task.FromException<UpdateReviewResponse>(
            CurrentError(
                HttpStatusCode.Conflict,
                "review.update.concurrencyConflict",
                ReviewSnapshot(4, "Серверный")));

        await EnqueueAsync(
            harness,
            OutboxOperations.UpdateReview(ReviewId, 5, "Моё", version),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(0, result.FailedCount);
        Assert.Equal(0, result.CompletedCount);
        Assert.Equal(1, result.ConflictCount);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Conflict, operation.Status);
        Assert.NotNull(operation.Conflict);
        Assert.Equal("review.update.concurrencyConflict", operation.Conflict!.Code);
        Assert.Equal("reviews", operation.Conflict.Resource);
        Assert.Equal(ReviewId, operation.Conflict.EntityId);
        Assert.Equal(Start, operation.Conflict.CurrentUpdatedAt);
        using var current = JsonDocument.Parse(operation.Conflict.CurrentJson!);

        Assert.Equal(
            "Серверный",
            current.RootElement.GetProperty("text").GetString());
        Assert.Equal(version, Assert.Single(harness.Reviews.UpdateCalls).ExpectedUpdatedAt);

        var second = await harness.Sync.SyncAsync(OutboxSyncTrigger.PullToRefresh);

        Assert.Equal(0, second.CompletedCount);
        Assert.Equal(0, second.ConflictCount);
        Assert.Equal(1, second.PendingCount);
        Assert.Single(harness.Reviews.UpdateCalls);

        var unchanged = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Conflict, unchanged.Status);
        Assert.NotNull(unchanged.Conflict);
    }

    [Fact]
    public async Task SyncAsync_ReviewUpdateConflictWithoutCurrent_MarksFailed()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Reviews.Update = (_, _, _, _, _) =>
            Task.FromException<UpdateReviewResponse>(
                ApiError(HttpStatusCode.Conflict, "review.update.concurrencyConflict"));

        await EnqueueAsync(
            harness,
            OutboxOperations.UpdateReview(ReviewId, 5, "Моё", Start.AddHours(-1)),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.FailedCount);
        Assert.Equal(0, result.ConflictCount);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Failed, operation.Status);
        Assert.Null(operation.Conflict);
        Assert.Equal("review.update.concurrencyConflict", operation.LastErrorCode);
    }

    [Fact]
    public async Task SyncAsync_ReviewDeleteConflictWithCurrent_CreatesConflict()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var version = Start.AddHours(-1);
        harness.Reviews.Delete = (_, _) => Task.FromException(
            CurrentError(
                HttpStatusCode.Conflict,
                "review.delete.concurrencyConflict",
                ReviewSnapshot(5, "Отлично")));

        await EnqueueAsync(
            harness,
            OutboxOperations.DeleteReview(ReviewId, version),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.ConflictCount);
        Assert.Equal(0, result.FailedCount);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Conflict, operation.Status);
        Assert.Equal("review.delete.concurrencyConflict", operation.Conflict!.Code);
        Assert.Equal("reviews", operation.Conflict.Resource);
        Assert.Equal(ReviewId, operation.Conflict.EntityId);
        Assert.Equal(version, Assert.Single(harness.Reviews.DeleteVersions));
    }

    [Fact]
    public async Task SyncAsync_ProfileUpdateConflictWithSameData_CompletesAndPassesVersion()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var version = Start.AddHours(-1);
        harness.Account.Profile = _ =>
            Task.FromResult(Profile(OwnerId, "https://cdn/avatar.jpg"));
        harness.Account.Update = (_, _, _, _, _, _, _, _) => Task.FromException(
            CurrentError(
                HttpStatusCode.Conflict,
                "user.update.concurrencyConflict",
                ProfileSnapshot("Имя", "Фамилия", "+79000000000")));

        await EnqueueAsync(
            harness,
            OutboxOperations.UpdateProfile("Имя", "Фамилия", "+79000000000", version),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Equal(0, result.ConflictCount);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));

        var update = Assert.Single(harness.Account.UpdateCalls);

        Assert.Equal(version, update.ExpectedUpdatedAt);
        Assert.Equal("https://cdn/avatar.jpg", update.AvatarUrl);
    }

    [Fact]
    public async Task SyncAsync_ProfileUpdateConflictWithSameUsernames_Completes()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var version = Start.AddHours(-1);
        harness.Account.Profile = _ => Task.FromResult(Profile(OwnerId, null));
        harness.Account.Update = (_, _, _, _, _, _, _, _) => Task.FromException(
            CurrentError(
                HttpStatusCode.Conflict,
                "user.update.concurrencyConflict",
                ProfileSnapshot(
                    "Имя",
                    "Фамилия",
                    null,
                    telegramUsername: "new_tg",
                    maxUsername: "new_max")));

        await EnqueueAsync(
            harness,
            OutboxOperations.UpdateProfile(
                "Имя",
                "Фамилия",
                null,
                version,
                "new_tg",
                "new_max"),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Equal(0, result.ConflictCount);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task SyncAsync_ProfileUpdateConflictWithDifferentUsername_CreatesConflict()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var version = Start.AddHours(-1);
        harness.Account.Profile = _ => Task.FromResult(Profile(OwnerId, null));
        harness.Account.Update = (_, _, _, _, _, _, _, _) => Task.FromException(
            CurrentError(
                HttpStatusCode.Conflict,
                "user.update.concurrencyConflict",
                ProfileSnapshot(
                    "Имя",
                    "Фамилия",
                    null,
                    telegramUsername: "server_tg",
                    maxUsername: "new_max")));

        await EnqueueAsync(
            harness,
            OutboxOperations.UpdateProfile(
                "Имя",
                "Фамилия",
                null,
                version,
                "new_tg",
                "new_max"),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.ConflictCount);
        Assert.Equal(0, result.CompletedCount);
        Assert.Equal(
            OutboxOperationStatus.Conflict,
            Assert.Single(await harness.Store.GetOperationsAsync(OwnerId)).Status);
    }

    [Fact]
    public async Task SyncAsync_ProfileUpdateConflictWithDifferentData_CreatesConflict()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var version = Start.AddHours(-1);
        harness.Account.Profile = _ => Task.FromResult(Profile(OwnerId, null));
        harness.Account.Update = (_, _, _, _, _, _, _, _) => Task.FromException(
            CurrentError(
                HttpStatusCode.Conflict,
                "user.update.concurrencyConflict",
                ProfileSnapshot("Другое", "Имя", null)));

        await EnqueueAsync(
            harness,
            OutboxOperations.UpdateProfile("Имя", "Фамилия", null, version),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.ConflictCount);
        Assert.Equal(0, result.FailedCount);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Conflict, operation.Status);
        Assert.Equal("user.update.concurrencyConflict", operation.Conflict!.Code);
        Assert.Equal("profile", operation.Conflict.Resource);
        Assert.Equal(OwnerId, operation.Conflict.EntityId);
        Assert.Equal(version, Assert.Single(harness.Account.UpdateCalls).ExpectedUpdatedAt);
    }

    [Fact]
    public async Task SyncAsync_ProfileUpdateConflictWithoutCurrent_MarksFailed()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Account.Profile = _ => Task.FromResult(Profile(OwnerId, null));
        harness.Account.Update = (_, _, _, _, _, _, _, _) => Task.FromException(
            ApiError(HttpStatusCode.Conflict, "user.update.concurrencyConflict"));

        await EnqueueAsync(
            harness,
            OutboxOperations.UpdateProfile("Имя", "Фамилия", null, Start.AddHours(-1)),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.FailedCount);
        Assert.Equal(0, result.ConflictCount);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Failed, operation.Status);
        Assert.Null(operation.Conflict);
    }

    [Fact]
    public async Task SyncAsync_ReviewUpdateWithoutExpectedVersion_PassesNull()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);

        await EnqueueAsync(
            harness,
            OutboxOperations.UpdateReview(ReviewId, 4, "старое"),
            "key-1");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Null(Assert.Single(harness.Reviews.UpdateCalls).ExpectedUpdatedAt);
    }

    [Fact]
    public async Task SyncAsync_Conflict_BlocksSameEntityButNotOthers()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var version = Start.AddHours(-1);
        harness.Reviews.Update = (_, _, _, _, _) => Task.FromException<UpdateReviewResponse>(
            CurrentError(
                HttpStatusCode.Conflict,
                "review.update.concurrencyConflict",
                ReviewSnapshot(4, "Серверный")));

        var first = await EnqueueAsync(
            harness,
            OutboxOperations.UpdateReview(ReviewId, 5, "первое", version),
            "key-1");

        await harness.Store.ClaimAsync(OwnerId, first.Id, Start);

        var second = await EnqueueAsync(
            harness,
            OutboxOperations.UpdateReview(ReviewId, 3, "второе", version),
            "key-2");
        await EnqueueAsync(
            harness,
            OutboxOperations.SetFavorite(BarberId, true),
            "key-3");

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Equal(1, result.ConflictCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(2, result.PendingCount);
        Assert.Single(harness.Reviews.UpdateCalls);
        Assert.Single(harness.Favorites.AddCalls);

        var operations = await harness.Store.GetOperationsAsync(OwnerId);

        Assert.Equal(2, operations.Count);
        Assert.Equal(first.Id, operations[0].Id);
        Assert.Equal(OutboxOperationStatus.Conflict, operations[0].Status);
        Assert.Equal(second.Id, operations[1].Id);
        Assert.Equal(OutboxOperationStatus.Pending, operations[1].Status);
        Assert.Equal(OutboxOperationKind.ReviewUpdate, operations[1].Kind);
    }

    private static Task<OutboxOperation> EnqueueAsync(
        OutboxSyncHarness harness,
        OutboxEnqueueRequest request,
        string key,
        Guid? ownerId = null) =>
        harness.Store.EnqueueAsync(
            ownerId ?? harness.OwnerId,
            request with { IdempotencyKey = key },
            harness.Clock.Now);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, params string[] codes) =>
        new(statusCode, "Request failed.", codes, new Dictionary<string, string[]>());

    private static MyProfileResponse Profile(Guid id, string? avatarUrl) =>
        new(
            id,
            "user@example.com",
            "Имя",
            "Фамилия",
            null,
            avatarUrl,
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

    private static SupportMessageResponse MessageResponse() =>
        new(Guid.NewGuid(), SupportMessageSender.Customer, "текст", Start);

    private static BarberSearchApiException CurrentError(
        HttpStatusCode statusCode,
        string code,
        object current) =>
        new(
            statusCode,
            "Request failed.",
            [code],
            new Dictionary<string, string[]>(),
            current: JsonSerializer.SerializeToElement(current, ApiJson.Options));

    private static object ReviewSnapshot(int rating, string? text) =>
        new
        {
            resource = "reviews",
            id = ReviewId,
            updatedAt = Start,
            data = new
            {
                id = ReviewId,
                rating,
                text,
            },
        };

    private static object ProfileSnapshot(
        string firstName,
        string lastName,
        string? phoneNumber,
        string? telegramUsername = null,
        string? maxUsername = null) =>
        new
        {
            resource = "profile",
            id = OwnerId,
            updatedAt = Start,
            data = new
            {
                id = OwnerId,
                firstName,
                lastName,
                phoneNumber,
                telegramUsername,
                maxUsername,
            },
        };

    private static object BookingSnapshot(BookingStatus status) =>
        new
        {
            resource = "bookings",
            id = BookingId,
            updatedAt = Start,
            data = new
            {
                id = BookingId,
                status,
            },
        };
}

/// <summary>
/// Сборка движка синхронизации с подменёнными API, хранилищем в памяти и фиксированными часами.
/// </summary>
internal sealed class OutboxSyncHarness
{
    public OutboxSyncHarness(Guid ownerId, DateTimeOffset now)
    {
        OwnerId = ownerId;
        Clock = new OutboxFakeTimeProvider(now);
        Session = new TokenSession(new FakeTokenStore());
        Owner = new OutboxFixedOwnerProvider(ownerId);
        Events.Changed += (_, args) => Changes.Add(args);
        Sync = new OutboxSyncService(
            Store,
            Owner,
            Connectivity,
            Session,
            Favorites,
            Bookings,
            Reviews,
            Support,
            Account,
            Events,
            Clock);
    }

    public Guid OwnerId { get; }

    public InMemoryOutboxStore Store { get; } = new();

    public OutboxEvents Events { get; } = new();

    public List<OutboxChangedEventArgs> Changes { get; } = [];

    public OutboxFakeConnectivity Connectivity { get; } = new();

    public OutboxFakeFavoritesApi Favorites { get; } = new();

    public OutboxFakeBookingsApi Bookings { get; } = new();

    public OutboxFakeReviewsApi Reviews { get; } = new();

    public OutboxFakeSupportApi Support { get; } = new();

    public OutboxFakeAccountApi Account { get; } = new();

    public FakeTokenStore TokenStore { get; } = new();

    public TokenSession Session { get; }

    public OutboxFixedOwnerProvider Owner { get; }

    public OutboxFakeTimeProvider Clock { get; }

    public OutboxSyncService Sync { get; }
}

internal sealed class OutboxFakeTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class OutboxFakeConnectivity : IConnectivity
{
    public bool IsOnline { get; set; } = true;

    public event EventHandler? Changed;

    public void Raise(bool isOnline)
    {
        IsOnline = isOnline;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class OutboxFixedOwnerProvider(Guid? owner) : IOutboxOwnerProvider
{
    public Guid? Owner { get; set; } = owner;

    public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Owner);
}

internal sealed class OutboxFakeFavoritesApi : IFavoritesApi
{
    public List<(Guid UserId, Guid BarberProfileId)> AddCalls { get; } = [];

    public List<(Guid UserId, Guid BarberProfileId)> RemoveCalls { get; } = [];

    public Func<Guid, Guid, CancellationToken, Task> Add { get; set; } =
        (_, _, _) => Task.CompletedTask;

    public Func<Guid, Guid, CancellationToken, Task> Remove { get; set; } =
        (_, _, _) => Task.CompletedTask;

    public Task<MyFavoritesResponse> GetFavoritesAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Очередь не читает избранное.");

    public Task AddFavoriteAsync(
        Guid userId,
        Guid barberProfileId,
        CancellationToken cancellationToken = default)
    {
        AddCalls.Add((userId, barberProfileId));

        return Add(userId, barberProfileId, cancellationToken);
    }

    public Task RemoveFavoriteAsync(
        Guid userId,
        Guid barberProfileId,
        CancellationToken cancellationToken = default)
    {
        RemoveCalls.Add((userId, barberProfileId));

        return Remove(userId, barberProfileId, cancellationToken);
    }
}

internal sealed class OutboxFakeBookingsApi : IBookingsApi
{
    public List<(Guid BookingId, string? IdempotencyKey)> CancelCalls { get; } = [];

    public List<CreateBookingRequest> CreateCalls { get; } = [];

    public List<OutboxRescheduleCall> RescheduleCalls { get; } = [];

    public Func<Guid, string?, CancellationToken, Task> Cancel { get; set; } =
        (_, _, _) => Task.CompletedTask;

    public Func<CreateBookingRequest, CancellationToken, Task<Guid>> Create { get; set; } =
        (_, _) => throw new NotSupportedException("Очередь не создаёт брони.");

    public Func<OutboxRescheduleCall, CancellationToken, Task> Reschedule { get; set; } =
        (_, _) => throw new NotSupportedException("Очередь не переносит записи.");

    public Task<Guid> CreateBookingAsync(
        CreateBookingRequest request,
        CancellationToken cancellationToken = default)
    {
        CreateCalls.Add(request);

        return Create(request, cancellationToken);
    }

    public Task<PagedResponse<BookingResponse>> GetBookingsAsync(
        BookingScope scope,
        Guid userId,
        string? cursor = null,
        int pageSize = 20,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Очередь не читает записи.");

    public Task CancelBookingAsync(
        Guid bookingId,
        CancellationToken cancellationToken = default,
        string? idempotencyKey = null)
    {
        CancelCalls.Add((bookingId, idempotencyKey));

        return Cancel(bookingId, idempotencyKey, cancellationToken);
    }

    public Task<BarberSlotsResponse> GetRescheduleSlotsAsync(
        Guid bookingId,
        DateOnly slotDate,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Очередь не переносит записи.");

    public Task RescheduleBookingAsync(
        Guid bookingId,
        DateTimeOffset startAt,
        CancellationToken cancellationToken = default,
        string? idempotencyKey = null,
        DateTimeOffset? expectedUpdatedAt = null)
    {
        var call = new OutboxRescheduleCall(bookingId, startAt, idempotencyKey, expectedUpdatedAt);

        RescheduleCalls.Add(call);

        return Reschedule(call, cancellationToken);
    }
}

internal sealed record OutboxRescheduleCall(
    Guid BookingId,
    DateTimeOffset StartAt,
    string? IdempotencyKey,
    DateTimeOffset? ExpectedUpdatedAt);

internal sealed class OutboxFakeReviewsApi : IReviewsApi
{
    public List<ReviewCreateCall> CreateCalls { get; } = [];

    public List<Guid> DeleteCalls { get; } = [];

    public List<DateTimeOffset?> DeleteVersions { get; } = [];

    public List<ReviewUpdateCall> UpdateCalls { get; } = [];

    public Func<Guid, int, string?, string?, CancellationToken, Task<Guid>> Create { get; set; } =
        (_, _, _, _, _) => Task.FromResult(Guid.NewGuid());

    public Func<Guid, CancellationToken, Task> Delete { get; set; } =
        (_, _) => Task.CompletedTask;

    public Func<Guid, int, string?, DateTimeOffset?, CancellationToken, Task<UpdateReviewResponse>> Update
    { get; set; } =
        (_, _, _, _, _) => Task.FromResult(new UpdateReviewResponse(true, DateTimeOffset.UtcNow));

    public Task<Guid> CreateReviewAsync(
        Guid bookingId,
        int rating,
        string? text,
        CancellationToken cancellationToken = default,
        string? idempotencyKey = null)
    {
        CreateCalls.Add(new ReviewCreateCall(bookingId, rating, text, idempotencyKey));

        return Create(bookingId, rating, text, idempotencyKey, cancellationToken);
    }

    public Task<PagedResponse<MyReviewResponse>> GetMyReviewsAsync(
        string? cursor,
        int pageSize,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Очередь не читает отзывы.");

    public Task<UpdateReviewResponse> UpdateReviewAsync(
        Guid reviewId,
        int rating,
        string? text,
        CancellationToken cancellationToken = default,
        DateTimeOffset? expectedUpdatedAt = null)
    {
        UpdateCalls.Add(new ReviewUpdateCall(reviewId, rating, text, expectedUpdatedAt));

        return Update(reviewId, rating, text, expectedUpdatedAt, cancellationToken);
    }

    public Task DeleteReviewAsync(Guid reviewId, CancellationToken cancellationToken = default, DateTimeOffset? expectedUpdatedAt = null)
    {
        DeleteCalls.Add(reviewId);
        DeleteVersions.Add(expectedUpdatedAt);

        return Delete(reviewId, cancellationToken);
    }
}

internal sealed record ReviewCreateCall(
    Guid BookingId,
    int Rating,
    string? Text,
    string? IdempotencyKey);

internal sealed record ReviewUpdateCall(
    Guid ReviewId,
    int Rating,
    string? Text,
    DateTimeOffset? ExpectedUpdatedAt);

internal sealed class OutboxFakeSupportApi : ISupportApi
{
    public List<OutboxSupportSendCall> SendCalls { get; } = [];

    public List<CreateSupportRequestRequest> CreateCalls { get; } = [];

    public Func<Guid, SendSupportMessageRequest, CancellationToken, Task<SupportMessageResponse>> Send
    { get; set; } = (_, _, _) => Task.FromException<SupportMessageResponse>(
        new InvalidOperationException("Отправка сообщения не задана в тесте."));

    public Func<CreateSupportRequestRequest, CancellationToken, Task<SupportRequestDetailResponse>> Create
    { get; set; } = (_, _) => Task.FromException<SupportRequestDetailResponse>(
        new InvalidOperationException("Создание обращения не задано в тесте."));

    public Task<SupportRequestDetailResponse?> GetActiveRequestAsync(
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Очередь не читает активное обращение.");

    public Task<PagedResponse<SupportRequestSummaryResponse>> GetRequestsAsync(
        string? cursor = null,
        int pageSize = 10,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Очередь не читает историю обращений.");

    public Task<SupportRequestDetailResponse> CreateRequestAsync(
        CreateSupportRequestRequest request,
        CancellationToken cancellationToken = default)
    {
        CreateCalls.Add(request);

        return Create(request, cancellationToken);
    }

    public Task<SupportRequestDetailResponse> GetRequestAsync(
        Guid requestId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Очередь не читает обращение.");

    public Task<SupportMessageResponse> SendMessageAsync(
        Guid requestId,
        SendSupportMessageRequest request,
        CancellationToken cancellationToken = default)
    {
        SendCalls.Add(new OutboxSupportSendCall(requestId, request.Body, request.ClientMessageId));

        return Send(requestId, request, cancellationToken);
    }

    public Task MarkReadAsync(Guid requestId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Очередь не отмечает прочитанным.");

    public Task<int> GetUnreadCountAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Очередь не читает счётчик непрочитанных.");
}

internal sealed record OutboxSupportSendCall(
    Guid RequestId,
    string? Body,
    string? ClientMessageId);

internal sealed class OutboxFakeAccountApi : IAccountApi
{
    public List<OutboxProfileUpdateCall> UpdateCalls { get; } = [];

    public Func<CancellationToken, Task<MeResponse>> Me { get; set; } =
        _ => Task.FromException<MeResponse>(new InvalidOperationException("Me не задан."));

    public Func<CancellationToken, Task<MyProfileResponse>> Profile { get; set; } =
        _ => Task.FromException<MyProfileResponse>(new InvalidOperationException("Профиль не задан."));

    public Func<Guid, string, string, string?, string?, string?, string?, CancellationToken, Task> Update { get; set; } =
        (_, _, _, _, _, _, _, _) => Task.CompletedTask;

    public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default) =>
        Me(cancellationToken);

    public Task<MyProfileResponse> GetMyProfileAsync(CancellationToken cancellationToken = default) =>
        Profile(cancellationToken);

    public Task UpdateProfileAsync(
        Guid userId,
        string firstName,
        string lastName,
        string? phoneNumber,
        string? avatarUrl,
        CancellationToken cancellationToken = default,
        DateTimeOffset? expectedUpdatedAt = null,
        string? telegramUsername = null,
        string? maxUsername = null)
    {
        UpdateCalls.Add(
            new OutboxProfileUpdateCall(
                userId,
                firstName,
                lastName,
                phoneNumber,
                avatarUrl,
                expectedUpdatedAt,
                telegramUsername,
                maxUsername));

        return Update(
            userId,
            firstName,
            lastName,
            phoneNumber,
            avatarUrl,
            telegramUsername,
            maxUsername,
            cancellationToken);
    }

    public Task ChangePasswordAsync(
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Очередь не меняет пароль.");

    public Task RequestEmailChangeAsync(
        string newEmail,
        string currentPassword,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Очередь не меняет email.");

    public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Очередь не отправляет письмо подтверждения.");
}

internal sealed record OutboxProfileUpdateCall(
    Guid UserId,
    string FirstName,
    string LastName,
    string? PhoneNumber,
    string? AvatarUrl,
    DateTimeOffset? ExpectedUpdatedAt = null,
    string? TelegramUsername = null,
    string? MaxUsername = null);
