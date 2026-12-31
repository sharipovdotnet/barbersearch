using System.Net;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки гейта кабинета мастера: сессия, роль, профиль и бейдж непрочитанных.
/// </summary>
/// <remarks>
/// Гейт — единственное место, которое решает, что показать вместо кабинета, поэтому ни один
/// раздел до него не должен ходить в сеть. Подменены <c>/me</c>, счётчик уведомлений, карточка
/// мастера и расписание; часы шапки фиксированы, а цикл автоповтора молчит на окончательных
/// отказах и не стартует в тестах.
/// </remarks>
public sealed class BarberCabinetViewModelTests
{
    private const string HeaderApiBase = "https://api.example.test/";
    private const string HeaderEmail = "master@example.com";

    private static readonly BarberSearchApiOptions HeaderApiOptions =
        BarberSearchApiOptions.FromBaseAddress(HeaderApiBase);

    /// <summary>
    /// Понедельник 12:00 в Москве: рабочий день недельного шаблона по умолчанию.
    /// </summary>
    private static readonly DateTimeOffset MondayNoonMoscow =
        new(2026, 11, 16, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InitializeAsync_WithoutSession_RequiresSignInAndMakesNoRequests()
    {
        using var harness = new Harness(authenticated: false);

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsSignInRequired);
        Assert.False(harness.ViewModel.IsReady);
        Assert.Equal(0, harness.Account.MeCalls);
        Assert.Equal(0, harness.Notifications.UnreadCalls);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_ClearsSessionAndRequiresSignIn()
    {
        using var harness = new Harness();
        var ended = false;

        harness.Session.SessionEnded += (_, _) => ended = true;
        harness.Account.Me = _ => Task.FromException<MeResponse>(
            BarberCabinetApiError.Create(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsSignInRequired);
        Assert.False(harness.ViewModel.IsReady);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.Null(harness.Store.Tokens);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.True(ended);
        Assert.Equal(1, harness.Account.MeCalls);
        Assert.Equal(0, harness.Notifications.UnreadCalls);
    }

    [Fact]
    public async Task InitializeAsync_CustomerRole_ForbidsCabinetAndKeepsName()
    {
        using var harness = new Harness();
        harness.Account.Me = _ => Task.FromResult(
            BarberCabinetFixtures.Me(role: "Customer", email: "client@example.com"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsForbidden);
        Assert.False(harness.ViewModel.IsReady);
        Assert.False(harness.ViewModel.IsNoProfile);
        Assert.Equal("client@example.com", harness.ViewModel.DisplayName);
        Assert.Equal(0, harness.Notifications.UnreadCalls);
    }

    [Fact]
    public async Task InitializeAsync_BarberWithoutProfile_OffersOnboarding()
    {
        using var harness = new Harness();
        var me = BarberCabinetFixtures.Me(email: "master@example.com");

        harness.Account.Me = _ => Task.FromResult(me with { BarberProfileId = null });

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsNoProfile);
        Assert.False(harness.ViewModel.IsReady);
        Assert.False(harness.ViewModel.IsForbidden);
        Assert.Equal("master@example.com", harness.ViewModel.DisplayName);
        Assert.Null(harness.ViewModel.BarberProfileId);
        Assert.Equal(0, harness.Notifications.UnreadCalls);
    }

    [Fact]
    public async Task InitializeAsync_BarberWithoutProfile_HidesErrorCard()
    {
        using var harness = new Harness();
        var me = BarberCabinetFixtures.Me(email: "master@example.com");

        harness.Account.Me = _ => Task.FromResult(me with { BarberProfileId = null });

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsNoProfile);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.ShowError);
    }

    [Fact]
    public async Task ReloadAsync_AfterNoProfileWithFailure_ShowsErrorOnly()
    {
        using var harness = new Harness();
        var me = BarberCabinetFixtures.Me(email: "master@example.com");

        harness.Account.Me = _ => Task.FromResult(me with { BarberProfileId = null });
        await harness.ViewModel.InitializeAsync();

        harness.Account.Me = _ => Task.FromException<MeResponse>(
            new HttpRequestException("offline"));
        await harness.ViewModel.ReloadAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.NotNull(harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.IsNoProfile);
        Assert.False(harness.ViewModel.IsForbidden);
        Assert.False(harness.ViewModel.IsSignInRequired);
        Assert.False(harness.ViewModel.IsReady);
        Assert.Null(harness.ViewModel.BarberProfileId);
    }

    [Fact]
    public async Task ReloadAsync_AfterNoProfileWithUnauthorized_ShowsSignInOnly()
    {
        using var harness = new Harness();
        var me = BarberCabinetFixtures.Me(email: "master@example.com");

        harness.Account.Me = _ => Task.FromResult(me with { BarberProfileId = null });
        await harness.ViewModel.InitializeAsync();

        harness.Account.Me = _ => Task.FromException<MeResponse>(
            BarberCabinetApiError.Create(HttpStatusCode.Unauthorized, "auth.session.expired"));
        await harness.ViewModel.ReloadAsync();

        Assert.True(harness.ViewModel.IsSignInRequired);
        Assert.False(harness.ViewModel.IsNoProfile);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.IsReady);
    }

    [Fact]
    public async Task ReloadAsync_AfterNoProfileWithForbidden_ShowsForbiddenOnly()
    {
        using var harness = new Harness();
        var me = BarberCabinetFixtures.Me(email: "master@example.com");

        harness.Account.Me = _ => Task.FromResult(me with { BarberProfileId = null });
        await harness.ViewModel.InitializeAsync();

        harness.Account.Me = _ => Task.FromException<MeResponse>(
            BarberCabinetApiError.Create(HttpStatusCode.Forbidden, "auth.forbidden"));
        await harness.ViewModel.ReloadAsync();

        Assert.True(harness.ViewModel.IsForbidden);
        Assert.False(harness.ViewModel.IsNoProfile);
        Assert.False(harness.ViewModel.IsSignInRequired);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.ShowError);
    }

    [Fact]
    public async Task ReloadAsync_AfterNoProfileWithoutSession_ShowsSignInOnly()
    {
        using var harness = new Harness();
        var me = BarberCabinetFixtures.Me(email: "master@example.com");

        harness.Account.Me = _ => Task.FromResult(me with { BarberProfileId = null });
        await harness.ViewModel.InitializeAsync();

        await harness.Session.ClearAsync();
        await harness.ViewModel.ReloadAsync();

        Assert.True(harness.ViewModel.IsSignInRequired);
        Assert.False(harness.ViewModel.IsNoProfile);
        Assert.False(harness.ViewModel.IsReady);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.ShowError);
    }

    [Fact]
    public async Task InitializeAsync_AfterFailure_SuccessStopsAutoRetry()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retry = BarberCabinetRetry.Gated(gate.Task);
        using var harness = new Harness(retry: retry);

        harness.Account.Me = _ => Task.FromException<MeResponse>(
            new HttpRequestException("offline"));
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.StartAutoRetry();

        Assert.True(harness.ViewModel.IsAutoRetrying);

        harness.Account.Me = _ => Task.FromResult(
            BarberCabinetFixtures.Me(email: "master@example.com") with { BarberProfileId = null });
        await harness.ViewModel.ReloadAsync();

        Assert.False(harness.ViewModel.IsAutoRetrying);
        Assert.False(retry.IsRunning);
        Assert.True(harness.ViewModel.IsNoProfile);
        gate.TrySetResult();
    }

    [Fact]
    public async Task ReloadAsync_AfterError_ProfilelessSuccessNotifiesShowError()
    {
        using var harness = new Harness();

        harness.Account.Me = _ => Task.FromException<MeResponse>(
            new HttpRequestException("offline"));
        await harness.ViewModel.InitializeAsync();
        Assert.True(harness.ViewModel.ShowError);

        var changed = new List<string?>();
        harness.ViewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        harness.Account.Me = _ => Task.FromResult(
            BarberCabinetFixtures.Me(email: "master@example.com") with { BarberProfileId = null });
        await harness.ViewModel.ReloadAsync();

        Assert.Contains(nameof(BarberCabinetViewModel.ShowError), changed);
        Assert.False(harness.ViewModel.ShowError);
        Assert.True(harness.ViewModel.IsNoProfile);
    }

    [Fact]
    public async Task InitializeAsync_AfterFailure_TerminalErrorStopsAutoRetry()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retry = BarberCabinetRetry.Gated(gate.Task);
        using var harness = new Harness(retry: retry);

        harness.Account.Me = _ => Task.FromException<MeResponse>(
            new HttpRequestException("offline"));
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.StartAutoRetry();

        Assert.True(harness.ViewModel.IsAutoRetrying);

        harness.Account.Me = _ => Task.FromException<MeResponse>(
            BarberCabinetApiError.Create(HttpStatusCode.BadRequest, "validation"));
        await harness.ViewModel.ReloadAsync();

        Assert.False(harness.ViewModel.IsAutoRetrying);
        Assert.False(retry.IsRunning);
        Assert.True(harness.ViewModel.ShowError);
        gate.TrySetResult();
    }

    [Fact]
    public async Task ReloadAsync_ReadySuccessWhileRetryRuns_StopsRetryBeforeBadge()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unreadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unreadRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thirdCall = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retry = BarberCabinetRetry.Gated(gate.Task);
        using var harness = new Harness(retry: retry);
        var calls = 0;

        harness.Account.Me = _ =>
        {
            var call = Interlocked.Increment(ref calls);

            if (call == 1)
            {
                return Task.FromException<MeResponse>(new HttpRequestException("offline"));
            }

            if (call == 2)
            {
                return Task.FromResult(BarberCabinetFixtures.Me());
            }

            thirdCall.TrySetResult();

            return Task.FromException<MeResponse>(new HttpRequestException("offline"));
        };

        harness.Notifications.UnreadCount = async _ =>
        {
            unreadStarted.TrySetResult();
            await unreadRelease.Task;

            return 5;
        };

        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.StartAutoRetry();

        var reload = harness.ViewModel.ReloadAsync();
        await unreadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        gate.TrySetResult();

        try
        {
            await thirdCall.Task.WaitAsync(TimeSpan.FromMilliseconds(500));
        }
        catch (TimeoutException)
        {
            // Третьего чтения за 500 мс не было — это и проверяет тест.
        }

        unreadRelease.TrySetResult();
        await reload;

        Assert.Equal(2, Volatile.Read(ref calls));
        Assert.False(harness.ViewModel.IsAutoRetrying);
        Assert.True(harness.ViewModel.IsReady);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal(5, harness.ViewModel.UnreadCount);
    }

    [Fact]
    public async Task InitializeAsync_BarberWithProfile_IsReadyAndShowsUnreadBadge()
    {
        using var harness = new Harness();
        harness.Notifications.UnreadCount = _ => Task.FromResult(150);

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsReady);
        Assert.Equal(BarberCabinetFixtures.BarberProfileId, harness.ViewModel.BarberProfileId);
        Assert.Equal("master@example.com", harness.ViewModel.DisplayName);
        Assert.Equal(150, harness.ViewModel.UnreadCount);
        Assert.True(harness.ViewModel.HasUnread);
        Assert.Equal("99+", harness.ViewModel.UnreadBadgeText);

        harness.ViewModel.UnreadCount = 7;

        Assert.Equal("7", harness.ViewModel.UnreadBadgeText);
        Assert.True(harness.ViewModel.HasUnread);

        harness.ViewModel.UnreadCount = 0;

        Assert.Equal(0, harness.ViewModel.UnreadCount);
        Assert.False(harness.ViewModel.HasUnread);
    }

    [Fact]
    public async Task RefreshUnreadAsync_Failure_KeepsCountAndShowsNoError()
    {
        using var harness = new Harness();
        harness.Notifications.UnreadCount = _ => Task.FromResult(5);

        await harness.ViewModel.InitializeAsync();

        harness.Notifications.UnreadCount = _ => Task.FromException<int>(
            new HttpRequestException("offline"));

        await harness.ViewModel.RefreshUnreadAsync();

        Assert.Equal(5, harness.ViewModel.UnreadCount);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.True(harness.ViewModel.IsReady);
        Assert.Equal(2, harness.Notifications.UnreadCalls);
    }

    [Fact]
    public async Task InitializeAsync_CalledTwice_ReloadsMeAndStaysReady()
    {
        using var harness = new Harness();

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsReady);
        Assert.Equal(BarberCabinetFixtures.BarberProfileId, harness.ViewModel.BarberProfileId);
        Assert.Equal(2, harness.Account.MeCalls);
        Assert.Equal(2, harness.Notifications.UnreadCalls);
        Assert.False(harness.ViewModel.IsSignInRequired);
        Assert.False(harness.ViewModel.IsForbidden);
        Assert.False(harness.ViewModel.IsNoProfile);
    }

    [Fact]
    public async Task Constructor_ArmsFirstLoadingUntilInitializeCompletes()
    {
        using var harness = new Harness();

        // Первый кадр страницы — уже загрузка: InitializeAsync приходит только из OnAppearing,
        // и до него в ячейке разделов нечего показать.
        Assert.True(harness.ViewModel.IsFirstLoading);

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.IsFirstLoading);
        Assert.True(harness.ViewModel.IsReady);
    }

    [Fact]
    public async Task InitializeAsync_WhenReady_LoadsHeaderIdentityAndScheduleWindow()
    {
        var profile = new FakeBarberProfileApi
        {
            Own = _ => Task.FromResult(BarberCabinetData.Profile(
                displayName: "Тимур Мастеров",
                avatarUrl: "/api/media/avatars/avatar.jpg")),
        };
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule()),
        };
        using var harness = new Harness(
            profileApi: profile,
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow),
            apiOptions: HeaderApiOptions);

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var request = Assert.Single(schedule.GetRequests);

        Assert.True(viewModel.IsReady);
        Assert.Equal(HeaderEmail, viewModel.DisplayName);
        Assert.Equal("Тимур Мастеров", viewModel.BarberHeaderName);
        Assert.Equal(
            "https://api.example.test/api/media/avatars/avatar.jpg?size=md",
            viewModel.BarberHeaderAvatarUrl);
        Assert.True(viewModel.HasBarberHeaderAvatar);
        Assert.Equal("ТМ", viewModel.BarberHeaderInitials);
        Assert.True(viewModel.IsWorkingDayToday);
        Assert.Equal("Сегодня рабочий день", viewModel.WorkingDayStatusText);
        Assert.Equal(
            "Тимур Мастеров, Сегодня рабочий день",
            viewModel.BarberHeaderAccessibilityText);
        Assert.Equal(BarberCabinetFixtures.BarberProfileId, request.ProfileId);
        Assert.Equal(new DateOnly(2026, 11, 15), request.From);
        Assert.Equal(new DateOnly(2026, 11, 17), request.ToDate);
    }

    [Fact]
    public async Task InitializeAsync_ProfileFailure_KeepsGateReadyAndFallsBackToEmail()
    {
        var profile = new FakeBarberProfileApi
        {
            Own = _ => Task.FromException<BarberProfileResponse>(
                new HttpRequestException("offline")),
        };
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule()),
        };
        using var harness = new Harness(
            profileApi: profile,
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow),
            apiOptions: HeaderApiOptions);

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsReady);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Equal(HeaderEmail, viewModel.BarberHeaderName);
        Assert.Equal("M", viewModel.BarberHeaderInitials);
        Assert.Null(viewModel.BarberHeaderAvatarUrl);
        Assert.False(viewModel.HasBarberHeaderAvatar);
        Assert.True(viewModel.IsWorkingDayToday);
    }

    [Fact]
    public async Task InitializeAsync_ScheduleFailure_KeepsGateReadyAndHeaderName()
    {
        var profile = new FakeBarberProfileApi
        {
            Own = _ => Task.FromResult(
                BarberCabinetData.Profile(displayName: "Тимур Мастеров")),
        };
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromException<BarberScheduleResponse>(
                new HttpRequestException("offline")),
        };
        using var harness = new Harness(
            profileApi: profile,
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow),
            apiOptions: HeaderApiOptions);

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsReady);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Equal("Тимур Мастеров", viewModel.BarberHeaderName);
        Assert.False(viewModel.IsWorkingDayToday);
        Assert.Equal("Сегодня выходной", viewModel.WorkingDayStatusText);
    }

    [Fact]
    public async Task InitializeAsync_WithoutHeaderServices_FallsBackToEmailAndGray()
    {
        using var harness = new Harness();

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsReady);
        Assert.Equal(HeaderEmail, viewModel.BarberHeaderName);
        Assert.Null(viewModel.BarberHeaderAvatarUrl);
        Assert.False(viewModel.HasBarberHeaderAvatar);
        Assert.Equal("M", viewModel.BarberHeaderInitials);
        Assert.False(viewModel.IsWorkingDayToday);
        Assert.Equal("Сегодня выходной", viewModel.WorkingDayStatusText);
        Assert.Equal(
            "master@example.com, Сегодня выходной",
            viewModel.BarberHeaderAccessibilityText);
    }

    [Fact]
    public async Task InitializeAsync_WorkingWeeklyDay_IsWorkingDayToday()
    {
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule()),
        };
        using var harness = new Harness(
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsWorkingDayToday);
        Assert.Equal("Сегодня рабочий день", harness.ViewModel.WorkingDayStatusText);
    }

    [Fact]
    public async Task InitializeAsync_WeeklyDayOff_IsGray()
    {
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(
                MondaySchedule(weekly: WeekWithout(DayOfWeek.Monday))),
        };
        using var harness = new Harness(
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.IsWorkingDayToday);
        Assert.Equal("Сегодня выходной", harness.ViewModel.WorkingDayStatusText);
    }

    [Fact]
    public async Task InitializeAsync_ExceptionDayOff_OverridesWorkingWeeklyDay()
    {
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule(
                exceptions:
                [
                    BarberCabinetData.Exception(new DateOnly(2026, 11, 16), isDayOff: true),
                ])),
        };
        using var harness = new Harness(
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.IsWorkingDayToday);
    }

    [Fact]
    public async Task InitializeAsync_ExceptionWorking_OverridesWeeklyDayOff()
    {
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule(
                weekly: WeekWithout(DayOfWeek.Monday),
                exceptions:
                [
                    BarberCabinetData.Exception(
                        new DateOnly(2026, 11, 16),
                        isDayOff: false,
                        startHour: 10,
                        endHour: 14),
                ])),
        };
        using var harness = new Harness(
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsWorkingDayToday);
    }

    [Fact]
    public async Task InitializeAsync_TimeOffCoveringNow_IsGray()
    {
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule(
                timeOffs:
                [
                    BarberCabinetData.TimeOff(
                        startAt: MondayNoonMoscow.AddHours(-1),
                        endAt: MondayNoonMoscow.AddHours(1)),
                ])),
        };
        using var harness = new Harness(
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.IsWorkingDayToday);
    }

    [Fact]
    public async Task InitializeAsync_TimeOffBoundaries_AreHalfOpen()
    {
        var endingSchedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule(
                timeOffs:
                [
                    BarberCabinetData.TimeOff(
                        startAt: MondayNoonMoscow.AddHours(-1),
                        endAt: MondayNoonMoscow),
                ])),
        };
        using var ending = new Harness(
            scheduleApi: endingSchedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow));

        await ending.ViewModel.InitializeAsync();

        Assert.True(ending.ViewModel.IsWorkingDayToday);

        var startingSchedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule(
                timeOffs:
                [
                    BarberCabinetData.TimeOff(
                        startAt: MondayNoonMoscow,
                        endAt: MondayNoonMoscow.AddHours(1)),
                ])),
        };
        using var starting = new Harness(
            scheduleApi: startingSchedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow));

        await starting.ViewModel.InitializeAsync();

        Assert.False(starting.ViewModel.IsWorkingDayToday);
    }

    [Fact]
    public async Task InitializeAsync_MultipleSalons_OneWorking_IsGreen()
    {
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(BarberCabinetData.Schedule(
            [
                BarberCabinetData.ScheduleSalon(
                    salonId: BarberCabinetFixtures.OtherSalonId,
                    isPrimary: false,
                    weekly: WeekWithout(DayOfWeek.Monday)),
                BarberCabinetData.ScheduleSalon(
                    salonId: BarberCabinetFixtures.SalonId,
                    isPrimary: true,
                    weekly: BarberCabinetData.Week()),
            ])),
        };
        using var harness = new Harness(
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsWorkingDayToday);
    }

    [Fact]
    public async Task InitializeAsync_SalonWorkingHoursDayOff_IsGray()
    {
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule(
                workingHours: SalonHours(dayOff: DayOfWeek.Monday))),
        };
        using var harness = new Harness(
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.IsWorkingDayToday);
    }

    [Fact]
    public async Task InitializeAsync_IncompleteSalonWorkingHours_AreIgnored()
    {
        var incomplete = SalonHours(dayOff: DayOfWeek.Monday)
            .Where(day => day.DayOfWeek != DayOfWeek.Saturday)
            .ToList();
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule(workingHours: incomplete)),
        };
        using var harness = new Harness(
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsWorkingDayToday);
    }

    [Fact]
    public async Task InitializeAsync_SalonWorkingHoursWithoutOverlap_IsGray()
    {
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule(
                workingHours: SalonHours(startHour: 21, endHour: 23))),
        };
        using var harness = new Harness(
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.IsWorkingDayToday);
    }

    [Fact]
    public async Task InitializeAsync_SalonWorkingHoursTouchingBoundary_IsGray()
    {
        // Окно мастера кончается ровно в открытие салона: пересечение пустое, как в
        // серверной SalonHoursFrame.
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule(
                workingHours: SalonHours(startHour: 20, endHour: 23))),
        };
        using var harness = new Harness(
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.IsWorkingDayToday);
    }

    [Fact]
    public async Task InitializeAsync_UnknownSalonTimeZone_IsGrayWithoutThrowing()
    {
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule(timeZoneId: "Invalid/Zone")),
        };
        using var harness = new Harness(
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsReady);
        Assert.False(harness.ViewModel.IsWorkingDayToday);
    }

    [Fact]
    public async Task InitializeAsync_ScheduleWithoutSalons_IsGray()
    {
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(BarberCabinetData.Schedule(salons: [])),
        };
        using var harness = new Harness(
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.IsWorkingDayToday);
    }

    [Fact]
    public async Task InitializeAsync_TimezoneBoundary_ComputesTodayInSalonTimeZone()
    {
        // 14:00 UTC 14 ноября — суббота в UTC и уже воскресенье 15-го в Камчатке (UTC+12).
        // Пояс устройства в этих сутках совпадает с одной из двух дат: салон выбирается так,
        // чтобы его «сегодня» отличалось от даты устройства, а рабочий день был только там.
        var now = new DateTimeOffset(2026, 11, 14, 14, 0, 0, TimeSpan.Zero);
        var utcDate = new DateOnly(2026, 11, 14);
        var kamchatkaDate = new DateOnly(2026, 11, 15);
        var deviceDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local).DateTime);
        var useKamchatka = deviceDate != kamchatkaDate;
        var salonDate = useKamchatka ? kamchatkaDate : utcDate;
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(BarberCabinetData.Schedule(
            [
                BarberCabinetData.ScheduleSalon(
                    timeZoneId: useKamchatka ? "Asia/Kamchatka" : "UTC",
                    weekly: WeekWithOnly(salonDate.DayOfWeek)),
            ])),
        };
        using var harness = new Harness(
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(now));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsWorkingDayToday);
    }

    [Fact]
    public async Task ReloadAsync_RefreshesHeaderIdentityAndWorkingStatus()
    {
        var profile = new FakeBarberProfileApi
        {
            Own = _ => Task.FromResult(BarberCabinetData.Profile(
                displayName: "Первый Мастер",
                avatarUrl: "/api/media/avatars/first.jpg")),
        };
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule()),
        };
        using var harness = new Harness(
            profileApi: profile,
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow),
            apiOptions: HeaderApiOptions);
        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal("Первый Мастер", viewModel.BarberHeaderName);
        Assert.True(viewModel.IsWorkingDayToday);

        profile.Own = _ => Task.FromResult(BarberCabinetData.Profile(
            displayName: "Второй Мастер",
            avatarUrl: "/api/media/avatars/second.jpg"));
        schedule.Get = _ => Task.FromResult(
            MondaySchedule(weekly: WeekWithout(DayOfWeek.Monday)));
        var changed = new List<string?>();

        viewModel.PropertyChanged += (_, eventArgs) => changed.Add(eventArgs.PropertyName);

        await viewModel.ReloadAsync();

        Assert.True(viewModel.IsReady);
        Assert.Equal("Второй Мастер", viewModel.BarberHeaderName);
        Assert.Equal(
            "https://api.example.test/api/media/avatars/second.jpg?size=md",
            viewModel.BarberHeaderAvatarUrl);
        Assert.Equal("ВМ", viewModel.BarberHeaderInitials);
        Assert.False(viewModel.IsWorkingDayToday);
        Assert.Equal("Сегодня выходной", viewModel.WorkingDayStatusText);
        Assert.Equal(
            "Второй Мастер, Сегодня выходной",
            viewModel.BarberHeaderAccessibilityText);
        Assert.Contains(nameof(BarberCabinetViewModel.BarberHeaderName), changed);
        Assert.Contains(nameof(BarberCabinetViewModel.BarberHeaderAvatarUrl), changed);
        Assert.Contains(nameof(BarberCabinetViewModel.IsWorkingDayToday), changed);
    }

    [Fact]
    public async Task ReloadAsync_HeaderReadFailure_KeepsPreviousHeader()
    {
        var profile = new FakeBarberProfileApi
        {
            Own = _ => Task.FromResult(BarberCabinetData.Profile(
                displayName: "Тимур Мастеров",
                avatarUrl: "/api/media/avatars/avatar.jpg")),
        };
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule()),
        };
        using var harness = new Harness(
            profileApi: profile,
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow),
            apiOptions: HeaderApiOptions);
        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        profile.Own = _ => Task.FromException<BarberProfileResponse>(
            new HttpRequestException("offline"));
        schedule.Get = _ => Task.FromException<BarberScheduleResponse>(
            new HttpRequestException("offline"));

        await viewModel.ReloadAsync();

        Assert.True(viewModel.IsReady);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Equal("Тимур Мастеров", viewModel.BarberHeaderName);
        Assert.Equal(
            "https://api.example.test/api/media/avatars/avatar.jpg?size=md",
            viewModel.BarberHeaderAvatarUrl);
        Assert.True(viewModel.IsWorkingDayToday);
        Assert.Equal("Сегодня рабочий день", viewModel.WorkingDayStatusText);
    }

    [Fact]
    public async Task InitializeAsync_NewProfile_ResetsOldHeader()
    {
        var profile = new FakeBarberProfileApi
        {
            Own = _ => Task.FromResult(BarberCabinetData.Profile(
                displayName: "Старый Мастер",
                avatarUrl: "/api/media/avatars/old.jpg")),
        };
        var schedule = new FakeBarberScheduleApi
        {
            Get = _ => Task.FromResult(MondaySchedule()),
        };
        using var harness = new Harness(
            profileApi: profile,
            scheduleApi: schedule,
            timeProvider: new FixedTimeProvider(MondayNoonMoscow),
            apiOptions: HeaderApiOptions);
        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal("Старый Мастер", viewModel.BarberHeaderName);
        Assert.True(viewModel.IsWorkingDayToday);
        Assert.True(viewModel.HasBarberHeaderAvatar);

        var newProfileId = Guid.Parse("9e100000-0000-4000-8000-0000000000f2");

        harness.Account.Me = _ => Task.FromResult(
            BarberCabinetFixtures.Me(email: "new@example.com") with
            {
                BarberProfileId = newProfileId,
            });
        profile.Own = _ => Task.FromException<BarberProfileResponse>(
            new HttpRequestException("offline"));
        schedule.Get = _ => Task.FromException<BarberScheduleResponse>(
            new HttpRequestException("offline"));

        await viewModel.InitializeAsync();

        Assert.True(viewModel.IsReady);
        Assert.Equal(newProfileId, viewModel.BarberProfileId);
        Assert.Equal("new@example.com", viewModel.DisplayName);
        Assert.Equal("new@example.com", viewModel.BarberHeaderName);
        Assert.Null(viewModel.BarberHeaderAvatarUrl);
        Assert.False(viewModel.HasBarberHeaderAvatar);
        Assert.Equal("N", viewModel.BarberHeaderInitials);
        Assert.False(viewModel.IsWorkingDayToday);
        Assert.Equal("Сегодня выходной", viewModel.WorkingDayStatusText);
        Assert.Equal(
            "new@example.com, Сегодня выходной",
            viewModel.BarberHeaderAccessibilityText);
    }

    private static IReadOnlyList<BarberScheduleDayResponse> WeekWithOnly(DayOfWeek workingDay) =>
    [
        .. Enum.GetValues<DayOfWeek>().Select(day =>
            BarberCabinetData.Day(day, isDayOff: day != workingDay)),
    ];

    private static IReadOnlyList<BarberScheduleDayResponse> WeekWithout(DayOfWeek dayOff) =>
    [
        .. Enum.GetValues<DayOfWeek>().Select(day =>
            BarberCabinetData.Day(day, isDayOff: day == dayOff)),
    ];

    private static IReadOnlyList<BarberScheduleDayResponse> SalonHours(
        DayOfWeek? dayOff = null,
        int startHour = 10,
        int endHour = 20) =>
    [
        .. Enum.GetValues<DayOfWeek>().Select(day =>
            BarberCabinetData.Day(
                day,
                isDayOff: day == dayOff,
                startHour: startHour,
                endHour: endHour)),
    ];

    private static BarberScheduleResponse MondaySchedule(
        IReadOnlyList<BarberScheduleDayResponse>? weekly = null,
        IReadOnlyList<BarberScheduleExceptionResponse>? exceptions = null,
        IReadOnlyList<BarberScheduleDayResponse>? workingHours = null,
        IReadOnlyList<BarberScheduleTimeOffResponse>? timeOffs = null,
        string timeZoneId = BarberCabinetFixtures.Moscow) =>
        BarberCabinetData.Schedule(
        [
            BarberCabinetData.ScheduleSalon(
                timeZoneId: timeZoneId,
                weekly: weekly,
                exceptions: exceptions,
                workingHours: workingHours),
        ],
        timeOffs);

    /// <summary>
    /// Собранный гейт: хранилище пары, клиенты и ViewModel.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(
            bool authenticated = true,
            AutoRetryLoop? retry = null,
            FakeBarberProfileApi? profileApi = null,
            FakeBarberScheduleApi? scheduleApi = null,
            TimeProvider? timeProvider = null,
            BarberSearchApiOptions? apiOptions = null)
        {
            if (authenticated)
            {
                Store.Tokens = new StoredTokens("access-1", "refresh-1");
            }

            Session = new TokenSession(Store);
            Retry = retry;

            var hasHeaderServices = profileApi is not null
                || scheduleApi is not null
                || timeProvider is not null
                || apiOptions is not null;

            Profile = profileApi ?? new FakeBarberProfileApi();
            Schedule = scheduleApi ?? new FakeBarberScheduleApi();
            Time = timeProvider ?? new FixedTimeProvider(BarberCabinetFixtures.Now);

            ViewModel = hasHeaderServices
                ? new BarberCabinetViewModel(
                    Account,
                    Notifications,
                    Session,
                    retry,
                    null,
                    Profile,
                    Schedule,
                    Time,
                    apiOptions)
                : new BarberCabinetViewModel(Account, Notifications, Session, retry);
        }

        public FakeAccountApi Account { get; } = new();

        public FakeBarberNotificationsApi Notifications { get; } = new();

        public FakeTokenStore Store { get; } = new();

        public AutoRetryLoop? Retry { get; }

        public TokenSession Session { get; }

        public FakeBarberProfileApi Profile { get; }

        public FakeBarberScheduleApi Schedule { get; }

        public TimeProvider Time { get; }

        public BarberCabinetViewModel ViewModel { get; }

        public void Dispose()
        {
            Session.Dispose();
            Retry?.Dispose();
        }
    }
}
