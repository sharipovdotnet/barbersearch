using System.Net;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.Bookings.Barber;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки раздела «Главная»: сводка сегодняшнего дня, приветствие, напоминание о проверке
/// и жизненный цикл чтения с автоповтором.
/// </summary>
/// <remarks>
/// «Сегодня» считается по календарю устройства, поэтому моменты визитов строятся от
/// локальной даты <see cref="BarberCabinetFixtures.TodayAt"/> и локального «сейчас»: тест не
/// зависит от пояса машины. Сводка не зависит от того, прошёл ли уже визит, — важны только
/// дата начала и живой статус, — а ближайший клиент строится от зафиксированного момента.
/// </remarks>
public sealed class BarberHomeViewModelTests
{
    private const string NetworkErrorText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    private const string LoadFailedText = "Не удалось загрузить главную.";

    private const string VerificationNoticeText =
        "Профиль на проверке. Заполняйте карточку — она появится в поиске после подтверждения администратором.";

    [Fact]
    public async Task ActivateAsync_FirstLoad_BuildsTodaySummaryAndNextClient()
    {
        var harness = new Harness();
        var localNow = TimeZoneInfo.ConvertTime(BarberCabinetFixtures.Now, TimeZoneInfo.Local);
        var firstStart = localNow.AddMinutes(5);
        var secondStart = localNow.AddMinutes(10);
        var first = BarberCabinetFixtures.Booking(
            BarberCabinetFixtures.BookingId,
            startAt: firstStart,
            endAt: firstStart.AddMinutes(30),
            price: 2400m);
        var second = BarberCabinetFixtures.Booking(
            BarberCabinetFixtures.SecondBookingId,
            startAt: secondStart,
            endAt: secondStart.AddMinutes(30),
            price: 3000m);

        harness.Bookings.Page = (_, _, _, _) => Task.FromResult(Page(first, second));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        var request = Assert.Single(harness.Bookings.PageRequests);

        Assert.Equal("upcoming", request.Scope);
        Assert.Null(request.Cursor);
        Assert.Equal(20, request.PageSize);
        Assert.Equal(1, harness.Profile.OwnCalls);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.IsFirstLoading);
        Assert.False(viewModel.ShowEmpty);
        Assert.True(viewModel.HasVisits);
        Assert.False(viewModel.ShowError);
        Assert.Equal(BarberCabinetText.Summary(2, 5400m), viewModel.SummaryText);
        Assert.Equal(
            BarberCabinetText.NextClient(
                first.StartAt,
                first.EndAt,
                BarberCabinetFixtures.Now,
                SalonClock.TryResolve(first.Salon.TimeZoneId)),
            viewModel.NextClientText);
        Assert.True(viewModel.HasNextClient);
        Assert.Equal(
            SalonClock.FormatWeekdayDate(BarberCabinetFixtures.Today),
            viewModel.TodayDateText);
        Assert.Equal("Здравствуйте, Тимур Мастеров", viewModel.GreetingText);
    }

    [Fact]
    public async Task ActivateAsync_OtherDaysAndTerminalRows_AreExcludedFromToday()
    {
        var harness = new Harness();
        var today = BarberCabinetFixtures.Today;
        var pending = BarberCabinetFixtures.Booking(
            BarberCabinetFixtures.BookingId,
            BookingStatus.Pending,
            BarberCabinetFixtures.TodayAt(10));
        var confirmed = BarberCabinetFixtures.Booking(
            BarberCabinetFixtures.SecondBookingId,
            BookingStatus.Confirmed,
            BarberCabinetFixtures.TodayAt(14));
        var completed = BarberCabinetFixtures.Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000e1"),
            BookingStatus.Completed,
            BarberCabinetFixtures.TodayAt(9));
        var cancelled = BarberCabinetFixtures.Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000e2"),
            BookingStatus.Cancelled,
            BarberCabinetFixtures.TodayAt(11));
        var noShow = BarberCabinetFixtures.Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000e3"),
            BookingStatus.NoShow,
            BarberCabinetFixtures.TodayAt(12));
        var tomorrow = BarberCabinetFixtures.Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000e4"),
            startAt: BarberCabinetFixtures.At(today.AddDays(1), 10));

        harness.Bookings.Page = (_, _, _, _) =>
            Task.FromResult(Page(pending, confirmed, completed, cancelled, noShow, tomorrow));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(BarberCabinetText.Summary(2, 4800m), viewModel.SummaryText);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowEmpty);
        Assert.True(viewModel.HasVisits);
    }

    [Fact]
    public async Task ActivateAsync_EmptyDay_ShowsEmptyState()
    {
        var harness = new Harness();

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.ShowEmpty);
        Assert.False(viewModel.HasVisits);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.IsFirstLoading);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal("На сегодня записей нет.", viewModel.EmptyText);
        Assert.Equal(BarberCabinetText.Summary(0, 0m), viewModel.SummaryText);
        Assert.Null(viewModel.NextClientText);
        Assert.False(viewModel.HasNextClient);
    }

    [Fact]
    public async Task ActivateAsync_FirstLoad_ShowsFirstLoadingWhileReading()
    {
        var gate = new TaskCompletionSource<PagedResponse<BarberBookingResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness();

        harness.Bookings.Page = (_, _, _, _) => gate.Task;

        var activation = harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsFirstLoading);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.ShowEmpty);
        Assert.False(viewModel.HasVisits);
        Assert.False(viewModel.ShowError);

        gate.SetResult(Page(BarberCabinetFixtures.Booking(
            startAt: BarberCabinetFixtures.TodayAt(10))));

        await activation;

        Assert.False(viewModel.IsFirstLoading);
        Assert.True(viewModel.ShowContent);
    }

    [Fact]
    public async Task ActivateAsync_RetryableFailure_ShowsErrorAndAutoRetriesAndRetryCommandRecovers()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var harness = new Harness(BarberCabinetRetry.Gated(gate.Task));

        harness.Bookings.Page = (_, _, _, _) =>
        {
            calls++;

            return calls == 1
                ? Task.FromException<PagedResponse<BarberBookingResponse>>(
                    new HttpRequestException("offline"))
                : Task.FromResult(Page(BarberCabinetFixtures.Booking(
                    startAt: BarberCabinetFixtures.TodayAt(10))));
        };

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(NetworkErrorText, viewModel.ErrorMessage);
        Assert.True(viewModel.ShowError);
        Assert.False(viewModel.ShowContent);
        Assert.True(viewModel.IsAutoRetrying);
        Assert.True(viewModel.HomeAutoRetry.IsRunning);

        await viewModel.RetryCommand.ExecuteAsync(null);

        Assert.Equal(2, calls);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.ShowError);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.False(viewModel.HomeAutoRetry.IsRunning);
        Assert.Equal(BarberCabinetText.Summary(1, 2400m), viewModel.SummaryText);

        gate.SetResult();
    }

    [Fact]
    public async Task ActivateAsync_TerminalFailure_ShowsFallbackErrorWithoutAutoRetry()
    {
        var harness = new Harness();

        harness.Bookings.Page = (_, _, _, _) =>
            Task.FromException<PagedResponse<BarberBookingResponse>>(
                BarberCabinetApiError.Create(HttpStatusCode.BadRequest, "barberHome.failed"));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(LoadFailedText, viewModel.ErrorMessage);
        Assert.True(viewModel.ShowError);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.False(viewModel.HomeAutoRetry.IsRunning);
        Assert.True(viewModel.HomeRetryCompletion.IsCompleted);
    }

    [Fact]
    public async Task ActivateAsync_SilentRefreshFailure_KeepsSummaryWithoutError()
    {
        var harness = new Harness(BarberCabinetRetry.StopAfterFirst());
        var booking = BarberCabinetFixtures.Booking(
            startAt: BarberCabinetFixtures.TodayAt(10));

        harness.Bookings.Page = (_, _, _, _) => Task.FromResult(Page(booking));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;
        var summary = viewModel.SummaryText;

        harness.Bookings.Page = (_, _, _, _) =>
            Task.FromException<PagedResponse<BarberBookingResponse>>(
                new HttpRequestException("offline"));

        await viewModel.ActivateAsync();

        Assert.Equal(summary, viewModel.SummaryText);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.IsFirstLoading);
        Assert.True(viewModel.IsAutoRetrying);

        viewModel.Deactivate();
    }

    [Fact]
    public async Task ActivateAsync_ProfileFailure_StillBuildsSummaryWithGenericGreeting()
    {
        var harness = new Harness();

        harness.Profile.Own = _ => Task.FromException<BarberProfileResponse>(
            new HttpRequestException("offline"));
        harness.Bookings.Page = (_, _, _, _) => Task.FromResult(Page(
            BarberCabinetFixtures.Booking(startAt: BarberCabinetFixtures.TodayAt(10))));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(BarberCabinetText.Summary(1, 2400m), viewModel.SummaryText);
        Assert.Equal("Здравствуйте", viewModel.GreetingText);
        Assert.False(viewModel.ShowVerificationNotice);
    }

    [Fact]
    public async Task ActivateAsync_ProfileFailure_KeepsPreviousNameAndVerificationState()
    {
        var harness = new Harness();

        harness.Profile.Own = _ => Task.FromResult(
            BarberCabinetData.Profile(displayName: "Тимур Мастеров", isVerified: false));
        harness.Bookings.Page = (_, _, _, _) => Task.FromResult(Page(
            BarberCabinetFixtures.Booking(startAt: BarberCabinetFixtures.TodayAt(10))));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal("Здравствуйте, Тимур Мастеров", viewModel.GreetingText);
        Assert.True(viewModel.ShowVerificationNotice);

        harness.Profile.Own = _ => Task.FromException<BarberProfileResponse>(
            new HttpRequestException("offline"));

        await viewModel.ActivateAsync();

        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.Equal("Здравствуйте, Тимур Мастеров", viewModel.GreetingText);
        Assert.True(viewModel.ShowVerificationNotice);
    }

    [Fact]
    public async Task ActivateAsync_Greeting_UsesProfileNameAndFallsBackOnWhitespace()
    {
        var harness = new Harness();

        harness.Profile.Own = _ => Task.FromResult(
            BarberCabinetData.Profile(displayName: "Тимур Мастеров"));

        await harness.ViewModel.ActivateAsync();

        Assert.Equal("Здравствуйте, Тимур Мастеров", harness.ViewModel.GreetingText);

        harness.Profile.Own = _ => Task.FromResult(
            BarberCabinetData.Profile(displayName: "   "));

        await harness.ViewModel.ActivateAsync();

        Assert.Equal("Здравствуйте", harness.ViewModel.GreetingText);
    }

    [Fact]
    public async Task ActivateAsync_VerificationNotice_FollowsProfileIsVerified()
    {
        var harness = new Harness();

        Assert.False(harness.ViewModel.ShowVerificationNotice);

        harness.Profile.Own = _ => Task.FromResult(
            BarberCabinetData.Profile(isVerified: false));

        await harness.ViewModel.ActivateAsync();

        Assert.True(harness.ViewModel.ShowVerificationNotice);
        Assert.Equal(VerificationNoticeText, harness.ViewModel.VerificationNoticeText);

        harness.Profile.Own = _ => Task.FromResult(
            BarberCabinetData.Profile(isVerified: true));

        await harness.ViewModel.ActivateAsync();

        Assert.False(harness.ViewModel.ShowVerificationNotice);
    }

    [Fact]
    public async Task Initialize_NewProfile_ResetsAndIgnoresInFlightResultOfOldProfile()
    {
        var harness = new Harness();
        var gate = new TaskCompletionSource<PagedResponse<BarberBookingResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Bookings.Page = (_, _, _, _) => gate.Task;

        var activation = harness.ViewModel.ActivateAsync();
        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsFirstLoading);

        viewModel.Initialize(BarberCabinetData.CreatedProfileId);

        Assert.Equal(BarberCabinetData.CreatedProfileId, viewModel.BarberProfileId);
        Assert.False(viewModel.IsFirstLoading);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.ShowEmpty);
        Assert.False(viewModel.HasVisits);
        Assert.False(viewModel.ShowVerificationNotice);
        Assert.Equal("Здравствуйте", viewModel.GreetingText);
        Assert.Equal(BarberCabinetText.Summary(0, 0m), viewModel.SummaryText);
        Assert.Null(viewModel.NextClientText);
        Assert.False(viewModel.HomeAutoRetry.IsRunning);

        gate.SetResult(Page(BarberCabinetFixtures.Booking(
            startAt: BarberCabinetFixtures.TodayAt(10))));

        await activation;

        Assert.False(viewModel.ShowContent);
        Assert.Equal("Здравствуйте", viewModel.GreetingText);
        Assert.Equal(BarberCabinetText.Summary(0, 0m), viewModel.SummaryText);

        harness.Bookings.Page = (_, _, _, _) => Task.FromResult(Page(
            BarberCabinetFixtures.Booking(
                BarberCabinetFixtures.SecondBookingId,
                startAt: BarberCabinetFixtures.TodayAt(14))));

        await viewModel.ActivateAsync();

        Assert.True(viewModel.ShowContent);
        Assert.Equal(BarberCabinetText.Summary(1, 2400m), viewModel.SummaryText);
        Assert.Equal("Здравствуйте, Тимур Мастеров", viewModel.GreetingText);
    }

    [Fact]
    public async Task AutoRefreshAsync_UpdatesSilentlyWithoutFirstLoadingOrErrors()
    {
        var harness = new Harness();
        var first = BarberCabinetFixtures.Booking(
            BarberCabinetFixtures.BookingId,
            startAt: BarberCabinetFixtures.TodayAt(10),
            price: 2400m);
        var second = BarberCabinetFixtures.Booking(
            BarberCabinetFixtures.SecondBookingId,
            startAt: BarberCabinetFixtures.TodayAt(14),
            price: 3000m);

        harness.Bookings.Page = (_, _, _, _) => Task.FromResult(Page(first));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;
        var oldSummary = viewModel.SummaryText;
        var gate = new TaskCompletionSource<PagedResponse<BarberBookingResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Bookings.Page = (_, _, _, _) => gate.Task;

        var refresh = viewModel.AutoRefreshAsync();

        Assert.False(viewModel.IsFirstLoading);
        Assert.True(viewModel.ShowContent);
        Assert.Equal(oldSummary, viewModel.SummaryText);

        gate.SetResult(Page(first, second));

        await refresh;

        Assert.False(viewModel.IsFirstLoading);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.ShowError);
        Assert.True(viewModel.ShowContent);
        Assert.Equal(BarberCabinetText.Summary(2, 5400m), viewModel.SummaryText);
    }

    [Fact]
    public async Task AutoRefreshAsync_BeforeFirstLoad_DoesNothing()
    {
        var harness = new Harness(initialize: false);

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Empty(harness.Bookings.PageRequests);
        Assert.Equal(0, harness.Profile.OwnCalls);
        Assert.False(harness.ViewModel.IsFirstLoading);

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Empty(harness.Bookings.PageRequests);
        Assert.Equal(0, harness.Profile.OwnCalls);
        Assert.False(harness.ViewModel.IsFirstLoading);
        Assert.False(harness.ViewModel.ShowContent);
    }

    [Fact]
    public async Task Deactivate_StopsAutoRetryLoop()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(BarberCabinetRetry.Gated(gate.Task));

        harness.Bookings.Page = (_, _, _, _) =>
            Task.FromException<PagedResponse<BarberBookingResponse>>(
                new HttpRequestException("offline"));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsAutoRetrying);
        Assert.True(viewModel.HomeAutoRetry.IsRunning);

        viewModel.Deactivate();

        Assert.False(viewModel.IsAutoRetrying);
        Assert.False(viewModel.HomeAutoRetry.IsRunning);
        Assert.True(viewModel.HomeRetryCompletion.IsCompleted);

        gate.SetResult();
    }

    private static PagedResponse<BarberBookingResponse> Page(
        params BarberBookingResponse[] items) => new(items, null);

    /// <summary>
    /// Собранный раздел: подменённые клиенты записей и профиля, фиксированные часы и цикл
    /// повтора.
    /// </summary>
    private sealed class Harness
    {
        public Harness(AutoRetryLoop? homeRetry = null, bool initialize = true)
        {
            ViewModel = new BarberHomeViewModel(
                Bookings,
                Profile,
                new FixedTimeProvider(BarberCabinetFixtures.Now),
                homeRetry);

            if (initialize)
            {
                ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
            }
        }

        public FakeBarberBookingsApi Bookings { get; } = new();

        public FakeBarberProfileApi Profile { get; } = new();

        public BarberHomeViewModel ViewModel { get; }
    }
}
