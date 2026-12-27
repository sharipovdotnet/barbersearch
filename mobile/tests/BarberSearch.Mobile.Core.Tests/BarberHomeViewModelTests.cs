using System.Net;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.Bookings.Barber;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки раздела «Главная»: сегодняшний день из обоих скоупов, сводка, карточка визита,
/// блок внимания и жизненный цикл чтения с автоповтором.
/// </summary>
/// <remarks>
/// «Сегодня» считается по календарю устройства, поэтому моменты визитов строятся от
/// локального «сейчас»: тест не зависит от пояса машины. Начало сегодняшнего визита равно
/// текущему моменту — это середина дня для любого пояса, а конец до текущего момента или
/// после него задаёт статус, не пересекая границу дня назад.
/// </remarks>
public sealed class BarberHomeViewModelTests
{
    private const string NetworkErrorText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    private const string LoadFailedText = "Не удалось загрузить главную.";

    private const string VerificationNoticeText =
        "Профиль на проверке. Заполняйте карточку — она появится в поиске после подтверждения администратором.";

    private static readonly DateTimeOffset LocalNow =
        TimeZoneInfo.ConvertTime(BarberCabinetFixtures.Now, TimeZoneInfo.Local);

    [Fact]
    public async Task ActivateAsync_FirstLoad_ReadsBothScopesAndSplitsDoneFromRemaining()
    {
        var harness = new Harness();
        var completed = AtNow(1, BookingStatus.Completed, endMinutes: 0, price: 1500m);
        var confirmed = Future(2, BookingStatus.Confirmed, startMinutes: 20, price: 2400m);
        var pendingFuture = Future(3, BookingStatus.Pending, startMinutes: 40, durationMinutes: 50, price: 3000m);
        var pendingEnded = AtNow(4, BookingStatus.Pending, endMinutes: 0, price: 700m);

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(scope switch
        {
            "upcoming" => Page(confirmed, pendingFuture),
            "past" => Page(completed, pendingEnded),
            _ => Page(),
        });

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(2, harness.Bookings.PageRequests.Count);
        Assert.Contains(harness.Bookings.PageRequests, request => request.Scope == "upcoming");
        Assert.Contains(harness.Bookings.PageRequests, request => request.Scope == "past");
        Assert.All(harness.Bookings.PageRequests, request =>
        {
            Assert.Null(request.Cursor);
            Assert.Equal(50, request.PageSize);
        });
        Assert.Equal(1, harness.Profile.OwnCalls);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.IsFirstLoading);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.ShowEmpty);
        Assert.True(viewModel.ShowDaySummary);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 1), viewModel.DoneVisitsText);
        Assert.Equal(BarberText.Price(1500m), viewModel.DoneMoneyText);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 2), viewModel.RemainingVisitsText);
        Assert.Equal(BarberText.Price(5400m), viewModel.RemainingMoneyText);
        Assert.True(viewModel.ShowAttention);
        Assert.False(viewModel.ShowAttentionPlaceholder);
        Assert.True(viewModel.ShowPendingAttention);
        Assert.Equal(Loc.Plural(PluralKey.PendingBookings, 2), viewModel.PendingAttentionText);
        Assert.False(viewModel.ShowUnclosedAttention);
        Assert.Equal(Loc.Plural(PluralKey.UnclosedVisits, 0), viewModel.UnclosedAttentionText);
        Assert.True(viewModel.ShowHeroVisit);
        Assert.Equal("Следующий клиент", viewModel.HeroStatusText);
        Assert.Equal("через 20 минут", viewModel.HeroTimingText);
        Assert.Equal(
            "Иван Петров",
            viewModel.HeroClientText);
        Assert.Equal("Стрижка · Klipp", viewModel.HeroMetaText);
        Assert.Equal(
            SalonClock.FormatTimeRange(
                confirmed.StartAt,
                confirmed.EndAt,
                SalonClock.TryResolve(confirmed.Salon.TimeZoneId)),
            viewModel.HeroTimeRangeText);
        Assert.False(viewModel.ShowNoUpcoming);
        Assert.Equal(
            SalonClock.FormatDateCapitalized(BarberCabinetFixtures.Today),
            viewModel.TodayDateText);
    }

    [Fact]
    public async Task ActivateAsync_Hero_PrefersInProgressVisitOverNearestFuture()
    {
        var harness = new Harness();
        var inProgress = AtNow(
            1,
            BookingStatus.Pending,
            endMinutes: 90,
            customerName: "Идущий клиент");
        var future = Future(
            2,
            BookingStatus.Confirmed,
            startMinutes: 30,
            durationMinutes: 30,
            customerName: "Будущий клиент");

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "upcoming" ? Page(future, inProgress) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowHeroVisit);
        Assert.Equal("Идёт визит", viewModel.HeroStatusText);
        Assert.Equal("до конца 1 ч 30 мин", viewModel.HeroTimingText);
        Assert.Equal("Идущий клиент", viewModel.HeroClientText);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 2), viewModel.RemainingVisitsText);
        Assert.Equal(BarberText.Price(4800m), viewModel.RemainingMoneyText);
        Assert.True(viewModel.ShowPendingAttention);
        Assert.Equal(Loc.Plural(PluralKey.PendingBookings, 1), viewModel.PendingAttentionText);
        Assert.False(viewModel.ShowUnclosedAttention);
        Assert.False(viewModel.ShowEmpty);
        Assert.True(viewModel.ShowDaySummary);
        Assert.False(viewModel.ShowNoUpcoming);
    }

    [Fact]
    public async Task ActivateAsync_HeroInProgressWithFuture_FillsNextVisit()
    {
        var harness = new Harness();
        var inProgress = AtNow(
            1,
            BookingStatus.Pending,
            endMinutes: 90,
            customerName: "Идущий клиент");
        var next = Future(
            2,
            BookingStatus.Confirmed,
            startMinutes: 20,
            customerName: "Будущий клиент");
        var later = Future(
            3,
            BookingStatus.Confirmed,
            startMinutes: 40,
            customerName: "Поздний клиент");

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "upcoming" ? Page(later, next, inProgress) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;
        var nextTimeZone = SalonClock.TryResolve(next.Salon.TimeZoneId);

        Assert.True(viewModel.ShowHeroVisit);
        Assert.Equal("Идёт визит", viewModel.HeroStatusText);
        Assert.Equal("Идущий клиент", viewModel.HeroClientText);
        Assert.True(viewModel.ShowNextVisit);
        Assert.Equal("Будущий клиент", viewModel.NextVisitClientText);
        Assert.Equal("Стрижка · Klipp", viewModel.NextVisitMetaText);
        Assert.Equal("через 20 минут", viewModel.NextVisitTimingText);
        Assert.Equal(
            BarberCabinetText.HeroTiming(next.StartAt, next.EndAt, LocalNow, nextTimeZone),
            viewModel.NextVisitTimingText);
        Assert.Equal(
            SalonClock.FormatTimeRange(next.StartAt, next.EndAt, nextTimeZone),
            viewModel.NextVisitTimeRangeText);
    }

    [Fact]
    public async Task ActivateAsync_HeroInProgressWithoutFuture_HidesNextVisit()
    {
        var harness = new Harness();
        var inProgress = AtNow(1, BookingStatus.Confirmed, endMinutes: 60);

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "upcoming" ? Page(inProgress) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowHeroVisit);
        Assert.Equal("Идёт визит", viewModel.HeroStatusText);
        Assert.False(viewModel.ShowNextVisit);
        Assert.Equal(string.Empty, viewModel.NextVisitTimingText);
        Assert.Equal(string.Empty, viewModel.NextVisitTimeRangeText);
        Assert.Equal(string.Empty, viewModel.NextVisitClientText);
        Assert.Equal(string.Empty, viewModel.NextVisitMetaText);
    }

    [Fact]
    public async Task ActivateAsync_HeroFuture_KeepsNextVisitHidden()
    {
        var harness = new Harness();
        var first = Future(
            1,
            BookingStatus.Confirmed,
            startMinutes: 20,
            customerName: "Первый клиент");
        var second = Future(
            2,
            BookingStatus.Confirmed,
            startMinutes: 40,
            customerName: "Второй клиент");

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "upcoming" ? Page(second, first) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowHeroVisit);
        Assert.Equal("Следующий клиент", viewModel.HeroStatusText);
        Assert.Equal("Первый клиент", viewModel.HeroClientText);
        Assert.False(viewModel.ShowNextVisit);
        Assert.Equal(string.Empty, viewModel.NextVisitTimingText);
        Assert.Equal(string.Empty, viewModel.NextVisitTimeRangeText);
        Assert.Equal(string.Empty, viewModel.NextVisitClientText);
        Assert.Equal(string.Empty, viewModel.NextVisitMetaText);
    }

    [Fact]
    public async Task ActivateAsync_NextVisit_OnlyUsesVisitsStartingAfterNow()
    {
        var harness = new Harness();
        var inProgress = AtNow(
            1,
            BookingStatus.Confirmed,
            endMinutes: 90,
            customerName: "Идущий клиент");
        var startedNow = AtNow(
            2,
            BookingStatus.Confirmed,
            endMinutes: 60,
            customerName: "Начавшийся клиент");
        var future = Future(
            3,
            BookingStatus.Confirmed,
            startMinutes: 20,
            customerName: "Будущий клиент");

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "upcoming" ? Page(future, startedNow, inProgress) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowHeroVisit);
        Assert.Equal("Идёт визит", viewModel.HeroStatusText);
        Assert.Equal("Идущий клиент", viewModel.HeroClientText);
        Assert.True(viewModel.ShowNextVisit);
        Assert.Equal("Будущий клиент", viewModel.NextVisitClientText);
    }

    [Fact]
    public async Task AutoRefreshAsync_EmptyDay_ClearsNextVisit()
    {
        var harness = new Harness();
        var inProgress = AtNow(1, BookingStatus.Confirmed, endMinutes: 90);
        var next = Future(2, BookingStatus.Confirmed, startMinutes: 20);

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "upcoming" ? Page(inProgress, next) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowNextVisit);
        Assert.Equal("Иван Петров", viewModel.NextVisitClientText);

        harness.Bookings.Page = (_, _, _, _) => Task.FromResult(Page());

        await viewModel.AutoRefreshAsync();

        Assert.False(viewModel.ShowHeroVisit);
        Assert.False(viewModel.ShowNextVisit);
        Assert.Equal(string.Empty, viewModel.NextVisitTimingText);
        Assert.Equal(string.Empty, viewModel.NextVisitTimeRangeText);
        Assert.Equal(string.Empty, viewModel.NextVisitClientText);
        Assert.Equal(string.Empty, viewModel.NextVisitMetaText);
    }

    [Fact]
    public async Task AutoRefreshAsync_FutureHero_ClearsNextVisit()
    {
        var harness = new Harness();
        var inProgress = AtNow(1, BookingStatus.Confirmed, endMinutes: 90);
        var future = Future(2, BookingStatus.Confirmed, startMinutes: 20);

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "upcoming" ? Page(inProgress, future) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowNextVisit);
        Assert.Equal("Идёт визит", viewModel.HeroStatusText);

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "upcoming" ? Page(future) : Page());

        await viewModel.AutoRefreshAsync();

        Assert.True(viewModel.ShowHeroVisit);
        Assert.Equal("Следующий клиент", viewModel.HeroStatusText);
        Assert.False(viewModel.ShowNextVisit);
        Assert.Equal(string.Empty, viewModel.NextVisitTimingText);
        Assert.Equal(string.Empty, viewModel.NextVisitTimeRangeText);
        Assert.Equal(string.Empty, viewModel.NextVisitClientText);
        Assert.Equal(string.Empty, viewModel.NextVisitMetaText);
    }

    [Fact]
    public async Task ActivateAsync_Hero_UnderOneMinuteRemaining_ShowsLessThanMinute()
    {
        var harness = new Harness();
        var inProgress = BarberCabinetFixtures.Booking(
            BookingId(1),
            BookingStatus.Confirmed,
            startAt: LocalNow,
            endAt: LocalNow.AddSeconds(20));

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "upcoming" ? Page(inProgress) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowHeroVisit);
        Assert.Equal("Идёт визит", viewModel.HeroStatusText);
        Assert.Equal("меньше минуты", viewModel.HeroTimingText);
    }

    [Fact]
    public async Task ActivateAsync_Hero_WhitespaceCustomerName_FallsBackToClient()
    {
        var harness = new Harness();
        var booking = Future(
            1,
            BookingStatus.Confirmed,
            startMinutes: 20,
            customerName: "   ");

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "upcoming" ? Page(booking) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal("Следующий клиент", viewModel.HeroStatusText);
        Assert.Equal("Клиент", viewModel.HeroClientText);
    }

    [Fact]
    public async Task ActivateAsync_Hero_EqualStart_ChoosesSmallerBookingId()
    {
        var harness = new Harness();
        var first = Future(
            1,
            BookingStatus.Confirmed,
            startMinutes: 20,
            customerName: "Первый клиент");
        var second = Future(
            2,
            BookingStatus.Confirmed,
            startMinutes: 20,
            customerName: "Второй клиент");

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "upcoming" ? Page(second, first) : Page());

        await harness.ViewModel.ActivateAsync();

        Assert.Equal("Первый клиент", harness.ViewModel.HeroClientText);
    }

    [Fact]
    public async Task ActivateAsync_OnlyCompleted_ShowsNoUpcomingWithAllDoneText()
    {
        var harness = new Harness();
        var completed = AtNow(1, BookingStatus.Completed, endMinutes: 0, price: 2400m);

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "past" ? Page(completed) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowEmpty);
        Assert.True(viewModel.ShowDaySummary);
        Assert.True(viewModel.ShowNoUpcoming);
        Assert.False(viewModel.ShowHeroVisit);
        Assert.Equal("На сегодня всё", viewModel.NoUpcomingText);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 1), viewModel.DoneVisitsText);
        Assert.Equal(BarberText.Price(2400m), viewModel.DoneMoneyText);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 0), viewModel.RemainingVisitsText);
        Assert.Equal(BarberText.Price(0m), viewModel.RemainingMoneyText);
        Assert.True(viewModel.ShowAttention);
        Assert.True(viewModel.ShowAttentionPlaceholder);
    }

    [Fact]
    public async Task ActivateAsync_AttentionOnly_SplitsPendingFromUnclosed()
    {
        var harness = new Harness();
        var pendingEnded = AtNow(1, BookingStatus.Pending, endMinutes: 0);
        var unclosed = AtNow(2, BookingStatus.Confirmed, endMinutes: 0);

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "past" ? Page(pendingEnded, unclosed) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowEmpty);
        Assert.True(viewModel.ShowDaySummary);
        Assert.False(viewModel.ShowHeroVisit);
        Assert.True(viewModel.ShowNoUpcoming);
        Assert.Equal("Следующих визитов нет", viewModel.NoUpcomingText);
        Assert.True(viewModel.ShowAttention);
        Assert.False(viewModel.ShowAttentionPlaceholder);
        Assert.True(viewModel.ShowPendingAttention);
        Assert.Equal(Loc.Plural(PluralKey.PendingBookings, 1), viewModel.PendingAttentionText);
        Assert.True(viewModel.ShowUnclosedAttention);
        Assert.Equal(Loc.Plural(PluralKey.UnclosedVisits, 1), viewModel.UnclosedAttentionText);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 0), viewModel.DoneVisitsText);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 0), viewModel.RemainingVisitsText);
        Assert.Equal(BarberText.Price(0m), viewModel.RemainingMoneyText);
        Assert.Equal(Loc.Plural(PluralKey.Cancellations, 0), viewModel.CancelledVisitsText);
        Assert.Equal(BarberText.Price(0m), viewModel.CancelledMoneyText);
        Assert.Equal(BarberText.Price(0m), viewModel.TotalMoneyText);
        Assert.Equal(0d, viewModel.DoneShare);
        Assert.Equal(0d, viewModel.RemainingShare);
        Assert.Equal(0d, viewModel.CancelledShare);
    }

    [Fact]
    public async Task ActivateAsync_NoShowOnlyDay_IsEmpty()
    {
        var harness = new Harness();
        var noShow = AtNow(1, BookingStatus.NoShow, endMinutes: 0);

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "past" ? Page(noShow) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.ShowEmpty);
        Assert.True(viewModel.ShowDaySummary);
        Assert.False(viewModel.ShowNoUpcoming);
        Assert.False(viewModel.ShowHeroVisit);
        Assert.True(viewModel.ShowAttention);
        Assert.True(viewModel.ShowAttentionPlaceholder);
        Assert.Equal(Loc.Plural(PluralKey.Cancellations, 0), viewModel.CancelledVisitsText);
        Assert.Equal(BarberText.Price(0m), viewModel.CancelledMoneyText);
        Assert.Equal(BarberText.Price(0m), viewModel.TotalMoneyText);
        Assert.Equal(0d, viewModel.DoneShare);
        Assert.Equal(0d, viewModel.RemainingShare);
        Assert.Equal(0d, viewModel.CancelledShare);
    }

    [Fact]
    public async Task ActivateAsync_CancelledBookings_CountAndSumBesideDoneAndRemaining()
    {
        var harness = new Harness();
        var completed = AtNow(1, BookingStatus.Completed, endMinutes: 0, price: 1500m);
        var confirmed = Future(2, BookingStatus.Confirmed, startMinutes: 20, price: 2400m);
        var cancelledPast = AtNow(3, BookingStatus.Cancelled, endMinutes: 0, price: 500m);
        var cancelledUpcoming = Future(4, BookingStatus.Cancelled, startMinutes: 30, price: 200m);
        var noShow = AtNow(5, BookingStatus.NoShow, endMinutes: 0, price: 999m);

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(scope switch
        {
            "upcoming" => Page(confirmed, cancelledUpcoming, noShow),
            "past" => Page(completed, cancelledPast),
            _ => Page(),
        });

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(Loc.Plural(PluralKey.Visits, 1), viewModel.DoneVisitsText);
        Assert.Equal(BarberText.Price(1500m), viewModel.DoneMoneyText);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 1), viewModel.RemainingVisitsText);
        Assert.Equal(BarberText.Price(2400m), viewModel.RemainingMoneyText);
        Assert.Equal(Loc.Plural(PluralKey.Cancellations, 2), viewModel.CancelledVisitsText);
        Assert.Equal(BarberText.Price(700m), viewModel.CancelledMoneyText);
        Assert.Equal(BarberText.Price(4600m), viewModel.TotalMoneyText);
        Assert.Equal(1500d / 4600d, viewModel.DoneShare, 10);
        Assert.Equal(2400d / 4600d, viewModel.RemainingShare, 10);
        Assert.Equal(700d / 4600d, viewModel.CancelledShare, 10);
        Assert.Equal(
            1d,
            viewModel.DoneShare + viewModel.RemainingShare + viewModel.CancelledShare,
            10);
        Assert.False(viewModel.ShowEmpty);
        Assert.True(viewModel.ShowDaySummary);
        Assert.True(viewModel.ShowHeroVisit);
        Assert.True(viewModel.ShowAttention);
        Assert.True(viewModel.ShowAttentionPlaceholder);
    }

    [Fact]
    public async Task ActivateAsync_CancelledOnlyDay_IsNotEmptyShowsSummaryAndNoUpcoming()
    {
        var harness = new Harness();
        var cancelled = AtNow(1, BookingStatus.Cancelled, endMinutes: 0, price: 700m);

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "past" ? Page(cancelled) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowEmpty);
        Assert.True(viewModel.ShowDaySummary);
        Assert.True(viewModel.ShowNoUpcoming);
        Assert.False(viewModel.ShowHeroVisit);
        Assert.True(viewModel.ShowAttention);
        Assert.True(viewModel.ShowAttentionPlaceholder);
        Assert.Equal("Следующих визитов нет", viewModel.NoUpcomingText);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 0), viewModel.DoneVisitsText);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 0), viewModel.RemainingVisitsText);
        Assert.Equal(Loc.Plural(PluralKey.Cancellations, 1), viewModel.CancelledVisitsText);
        Assert.Equal(BarberText.Price(700m), viewModel.CancelledMoneyText);
        Assert.Equal(BarberText.Price(700m), viewModel.TotalMoneyText);
        Assert.Equal(0d, viewModel.DoneShare);
        Assert.Equal(0d, viewModel.RemainingShare);
        Assert.Equal(1d, viewModel.CancelledShare, 10);
    }

    [Fact]
    public async Task ActivateAsync_EmptyDay_ShowsEmptyState()
    {
        var harness = new Harness();

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.ShowEmpty);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.IsFirstLoading);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal("Свободный день", viewModel.EmptyText);
        Assert.Equal(
            "Запишите клиента, если он придёт без записи.",
            viewModel.EmptyHintText);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 0), viewModel.EmptyVisitsText);
        Assert.Equal("Здесь появится ближайший клиент", viewModel.EmptyClientText);
        Assert.True(viewModel.ShowDaySummary);
        Assert.False(viewModel.ShowHeroVisit);
        Assert.False(viewModel.ShowNoUpcoming);
        Assert.True(viewModel.ShowAttention);
        Assert.True(viewModel.ShowAttentionPlaceholder);
        Assert.Equal("Всё под контролем", viewModel.AttentionPlaceholderTitle);
        Assert.Equal(
            "Сейчас нет записей, требующих внимания.",
            viewModel.AttentionPlaceholderText);
        Assert.False(viewModel.ShowPendingAttention);
        Assert.False(viewModel.ShowUnclosedAttention);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 0), viewModel.DoneVisitsText);
        Assert.Equal(BarberText.Price(0m), viewModel.DoneMoneyText);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 0), viewModel.RemainingVisitsText);
        Assert.Equal(BarberText.Price(0m), viewModel.RemainingMoneyText);
        Assert.Equal(Loc.Plural(PluralKey.Cancellations, 0), viewModel.CancelledVisitsText);
        Assert.Equal(BarberText.Price(0m), viewModel.CancelledMoneyText);
        Assert.Equal(BarberText.Price(0m), viewModel.TotalMoneyText);
        Assert.Equal(0d, viewModel.DoneShare);
        Assert.Equal(0d, viewModel.RemainingShare);
        Assert.Equal(0d, viewModel.CancelledShare);
        Assert.Equal(Loc.Plural(PluralKey.PendingBookings, 0), viewModel.PendingAttentionText);
        Assert.Equal(Loc.Plural(PluralKey.UnclosedVisits, 0), viewModel.UnclosedAttentionText);
        Assert.Equal(string.Empty, viewModel.HeroStatusText);
        Assert.Equal(string.Empty, viewModel.HeroTimingText);
        Assert.Equal(string.Empty, viewModel.HeroTimeRangeText);
        Assert.Equal(string.Empty, viewModel.HeroClientText);
        Assert.Equal(string.Empty, viewModel.HeroMetaText);
        Assert.False(viewModel.ShowNextVisit);
        Assert.Equal(string.Empty, viewModel.NextVisitTimingText);
        Assert.Equal(string.Empty, viewModel.NextVisitTimeRangeText);
        Assert.Equal(string.Empty, viewModel.NextVisitClientText);
        Assert.Equal(string.Empty, viewModel.NextVisitMetaText);
    }

    [Fact]
    public async Task ActivateAsync_MultiplePages_StopsAtDayBoundaries()
    {
        var harness = new Harness();
        var upcomingFuture = Future(1, BookingStatus.Confirmed, startMinutes: 20);
        var upcomingInProgress = AtNow(2, BookingStatus.Confirmed, endMinutes: 20);
        var upcomingTomorrow = BarberCabinetFixtures.Booking(
            BookingId(3),
            BookingStatus.Confirmed,
            startAt: BarberCabinetFixtures.At(BarberCabinetFixtures.Today.AddDays(1), 10));
        var pastFutureCancelled = BarberCabinetFixtures.Booking(
            BookingId(4),
            BookingStatus.Cancelled,
            startAt: BarberCabinetFixtures.At(BarberCabinetFixtures.Today.AddDays(1), 10));
        var pastToday = AtNow(5, BookingStatus.Completed, endMinutes: 0);
        var pastTodaySecond = AtNow(6, BookingStatus.Completed, endMinutes: 0);
        var pastYesterday = BarberCabinetFixtures.Booking(
            BookingId(7),
            BookingStatus.Completed,
            startAt: BarberCabinetFixtures.At(BarberCabinetFixtures.Today.AddDays(-1), 10));

        harness.Bookings.Page = (scope, cursor, _, _) => Task.FromResult((scope, cursor) switch
        {
            ("upcoming", null) => Page("u2", upcomingFuture),
            ("upcoming", "u2") => Page("u3", upcomingInProgress, upcomingTomorrow),
            ("past", null) => Page("p2", pastFutureCancelled, pastToday),
            ("past", "p2") => Page("p3", pastTodaySecond, pastYesterday),
            _ => Page(),
        });

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;
        var upcomingRequests = harness.Bookings.PageRequests
            .Where(request => request.Scope == "upcoming")
            .ToArray();
        var pastRequests = harness.Bookings.PageRequests
            .Where(request => request.Scope == "past")
            .ToArray();

        Assert.Equal(
            new string?[] { null, "u2" },
            upcomingRequests.Select(request => request.Cursor).ToArray());
        Assert.Equal(
            new string?[] { null, "p2" },
            pastRequests.Select(request => request.Cursor).ToArray());
        Assert.Equal(4, harness.Bookings.PageRequests.Count);
        Assert.All(harness.Bookings.PageRequests, request => Assert.Equal(50, request.PageSize));
        Assert.Equal(Loc.Plural(PluralKey.Visits, 2), viewModel.RemainingVisitsText);
        Assert.Equal(BarberText.Price(4800m), viewModel.RemainingMoneyText);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 2), viewModel.DoneVisitsText);
        Assert.Equal(BarberText.Price(4800m), viewModel.DoneMoneyText);
        Assert.True(viewModel.ShowAttention);
        Assert.True(viewModel.ShowAttentionPlaceholder);
        Assert.True(viewModel.ShowHeroVisit);
        Assert.Equal("Идёт визит", viewModel.HeroStatusText);
        Assert.False(viewModel.ShowEmpty);
        Assert.False(viewModel.ShowNoUpcoming);
    }

    [Fact]
    public async Task ActivateAsync_BookingInBothScopes_DeduplicatesWithUpcomingWinning()
    {
        var harness = new Harness();
        var sharedId = BookingId(1);
        var upcoming = BarberCabinetFixtures.Booking(
            sharedId,
            BookingStatus.Confirmed,
            startAt: LocalNow.AddMinutes(20),
            endAt: LocalNow.AddMinutes(40),
            price: 2400m);
        var past = BarberCabinetFixtures.Booking(
            sharedId,
            BookingStatus.Completed,
            startAt: LocalNow,
            endAt: LocalNow,
            price: 1000m);

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(scope switch
        {
            "upcoming" => Page(upcoming),
            "past" => Page(past),
            _ => Page(),
        });

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(Loc.Plural(PluralKey.Visits, 0), viewModel.DoneVisitsText);
        Assert.Equal(BarberText.Price(0m), viewModel.DoneMoneyText);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 1), viewModel.RemainingVisitsText);
        Assert.Equal(BarberText.Price(2400m), viewModel.RemainingMoneyText);
        Assert.Equal("Следующий клиент", viewModel.HeroStatusText);
    }

    [Fact]
    public async Task ActivateAsync_RequestsBothScopesConcurrently()
    {
        var upcomingGate = new TaskCompletionSource<PagedResponse<BarberBookingResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var pastGate = new TaskCompletionSource<PagedResponse<BarberBookingResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness();

        harness.Bookings.Page = (scope, _, _, _) => scope switch
        {
            "upcoming" => upcomingGate.Task,
            "past" => pastGate.Task,
            _ => Task.FromResult(Page()),
        };

        var activation = harness.ViewModel.ActivateAsync();

        Assert.Equal(2, harness.Bookings.PageRequests.Count);
        Assert.Contains(harness.Bookings.PageRequests, request => request.Scope == "upcoming");
        Assert.Contains(harness.Bookings.PageRequests, request => request.Scope == "past");

        upcomingGate.SetResult(Page());
        pastGate.SetResult(Page());

        await activation;

        Assert.True(harness.ViewModel.ShowContent);
    }

    [Theory]
    [InlineData("upcoming")]
    [InlineData("past")]
    public async Task ActivateAsync_ScopeFailure_FailsRefreshAndRetryRecovers(string failingScope)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(BarberCabinetRetry.Gated(gate.Task));
        var successBooking = Future(1, BookingStatus.Confirmed, startMinutes: 20);
        var failing = true;

        harness.Bookings.Page = (scope, _, _, _) =>
            failing && scope == failingScope
                ? Task.FromException<PagedResponse<BarberBookingResponse>>(
                    new HttpRequestException("offline"))
                : Task.FromResult(scope == "upcoming" ? Page(successBooking) : Page());

        var names = new List<string?>();
        harness.ViewModel.PropertyChanged += (_, eventArgs) => names.Add(eventArgs.PropertyName);
        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(NetworkErrorText, viewModel.ErrorMessage);
        Assert.True(viewModel.ShowError);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.ShowEmpty);
        Assert.False(viewModel.ShowDaySummary);
        Assert.False(viewModel.ShowHeroVisit);
        Assert.False(viewModel.ShowNoUpcoming);
        Assert.False(viewModel.ShowAttention);
        Assert.False(viewModel.ShowAttentionPlaceholder);
        Assert.True(viewModel.IsAutoRetrying);
        Assert.True(viewModel.HomeAutoRetry.IsRunning);
        Assert.Contains(nameof(BarberHomeViewModel.ShowError), names);
        Assert.Contains(nameof(BarberHomeViewModel.ShowHeroVisit), names);

        failing = false;
        await viewModel.RetryCommand.ExecuteAsync(null);

        Assert.Equal(4, harness.Bookings.PageRequests.Count);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.ShowError);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.False(viewModel.HomeAutoRetry.IsRunning);
        Assert.True(viewModel.ShowHeroVisit);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 1), viewModel.RemainingVisitsText);

        gate.SetResult();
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
        Assert.False(viewModel.ShowDaySummary);
        Assert.False(viewModel.ShowHeroVisit);
        Assert.False(viewModel.ShowNoUpcoming);
        Assert.False(viewModel.ShowAttention);
        Assert.False(viewModel.ShowAttentionPlaceholder);
        Assert.False(viewModel.ShowError);

        gate.SetResult(Page(Future(1, BookingStatus.Confirmed, startMinutes: 20)));

        await activation;

        Assert.False(viewModel.IsFirstLoading);
        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.ShowHeroVisit);
    }

    [Fact]
    public async Task ActivateAsync_TerminalFailure_ShowsFallbackErrorWithoutAutoRetry()
    {
        var harness = new Harness();

        harness.Bookings.Page = (scope, _, _, _) => scope == "upcoming"
            ? Task.FromException<PagedResponse<BarberBookingResponse>>(
                BarberCabinetApiError.Create(HttpStatusCode.BadRequest, "barberHome.failed"))
            : Task.FromResult(Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(LoadFailedText, viewModel.ErrorMessage);
        Assert.True(viewModel.ShowError);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.False(viewModel.HomeAutoRetry.IsRunning);
        Assert.True(viewModel.HomeRetryCompletion.IsCompleted);
    }

    [Theory]
    [InlineData("upcoming")]
    [InlineData("past")]
    public async Task ActivateAsync_SilentRefreshFailure_KeepsDataWithoutError(string failingScope)
    {
        var harness = new Harness(BarberCabinetRetry.StopAfterFirst());
        var booking = Future(1, BookingStatus.Confirmed, startMinutes: 20, price: 2400m);

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "upcoming" ? Page(booking) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;
        var heroTiming = viewModel.HeroTimingText;
        var remainingVisits = viewModel.RemainingVisitsText;
        var remainingMoney = viewModel.RemainingMoneyText;

        harness.Bookings.Page = (scope, _, _, _) =>
            scope == failingScope
                ? Task.FromException<PagedResponse<BarberBookingResponse>>(
                    new HttpRequestException("offline"))
                : Task.FromResult(scope == "upcoming" ? Page(booking) : Page());

        await viewModel.ActivateAsync();

        Assert.Equal(heroTiming, viewModel.HeroTimingText);
        Assert.Equal(remainingVisits, viewModel.RemainingVisitsText);
        Assert.Equal(remainingMoney, viewModel.RemainingMoneyText);
        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.ShowDaySummary);
        Assert.True(viewModel.ShowAttention);
        Assert.True(viewModel.ShowAttentionPlaceholder);
        Assert.True(viewModel.ShowHeroVisit);
        Assert.False(viewModel.ShowError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.IsFirstLoading);
        Assert.True(viewModel.IsAutoRetrying);

        viewModel.Deactivate();
    }

    [Fact]
    public async Task ActivateAsync_ProfileFailure_StillBuildsSummaryWithoutVerificationNotice()
    {
        var harness = new Harness();

        harness.Profile.Own = _ => Task.FromException<BarberProfileResponse>(
            new HttpRequestException("offline"));
        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(scope == "upcoming"
            ? Page(Future(1, BookingStatus.Confirmed, startMinutes: 20, price: 2400m))
            : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 1), viewModel.RemainingVisitsText);
        Assert.Equal(BarberText.Price(2400m), viewModel.RemainingMoneyText);
        Assert.True(viewModel.ShowHeroVisit);
        Assert.False(viewModel.ShowVerificationNotice);
    }

    [Fact]
    public async Task ActivateAsync_ProfileFailure_KeepsPreviousVerificationState()
    {
        var harness = new Harness();

        harness.Profile.Own = _ => Task.FromResult(
            BarberCabinetData.Profile(displayName: "Тимур Мастеров", isVerified: false));
        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(scope == "upcoming"
            ? Page(Future(1, BookingStatus.Confirmed, startMinutes: 20))
            : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowVerificationNotice);

        harness.Profile.Own = _ => Task.FromException<BarberProfileResponse>(
            new HttpRequestException("offline"));

        await viewModel.ActivateAsync();

        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.True(viewModel.ShowVerificationNotice);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 1), viewModel.RemainingVisitsText);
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
    public async Task Initialize_NewProfile_ResetsStateAndIgnoresInFlightResultOfOldProfile()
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
        Assert.False(viewModel.ShowDaySummary);
        Assert.False(viewModel.ShowHeroVisit);
        Assert.False(viewModel.ShowNoUpcoming);
        Assert.False(viewModel.ShowAttention);
        Assert.False(viewModel.ShowAttentionPlaceholder);
        Assert.False(viewModel.ShowPendingAttention);
        Assert.False(viewModel.ShowUnclosedAttention);
        Assert.False(viewModel.ShowVerificationNotice);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 0), viewModel.DoneVisitsText);
        Assert.Equal(BarberText.Price(0m), viewModel.DoneMoneyText);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 0), viewModel.RemainingVisitsText);
        Assert.Equal(BarberText.Price(0m), viewModel.RemainingMoneyText);
        Assert.Equal(Loc.Plural(PluralKey.Cancellations, 0), viewModel.CancelledVisitsText);
        Assert.Equal(BarberText.Price(0m), viewModel.CancelledMoneyText);
        Assert.Equal(BarberText.Price(0m), viewModel.TotalMoneyText);
        Assert.Equal(0d, viewModel.DoneShare);
        Assert.Equal(0d, viewModel.RemainingShare);
        Assert.Equal(0d, viewModel.CancelledShare);
        Assert.Equal(Loc.Plural(PluralKey.PendingBookings, 0), viewModel.PendingAttentionText);
        Assert.Equal(Loc.Plural(PluralKey.UnclosedVisits, 0), viewModel.UnclosedAttentionText);
        Assert.Equal(string.Empty, viewModel.HeroStatusText);
        Assert.Equal(string.Empty, viewModel.HeroTimingText);
        Assert.Equal(string.Empty, viewModel.HeroTimeRangeText);
        Assert.Equal(string.Empty, viewModel.HeroClientText);
        Assert.Equal(string.Empty, viewModel.HeroMetaText);
        Assert.False(viewModel.ShowNextVisit);
        Assert.Equal(string.Empty, viewModel.NextVisitTimingText);
        Assert.Equal(string.Empty, viewModel.NextVisitTimeRangeText);
        Assert.Equal(string.Empty, viewModel.NextVisitClientText);
        Assert.Equal(string.Empty, viewModel.NextVisitMetaText);
        Assert.False(viewModel.HomeAutoRetry.IsRunning);

        gate.SetResult(Page(Future(1, BookingStatus.Confirmed, startMinutes: 20)));

        await activation;

        Assert.False(viewModel.ShowContent);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 0), viewModel.RemainingVisitsText);

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(scope == "upcoming"
            ? Page(Future(2, BookingStatus.Confirmed, startMinutes: 20))
            : Page());

        await viewModel.ActivateAsync();

        Assert.True(viewModel.ShowContent);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 1), viewModel.RemainingVisitsText);
        Assert.True(viewModel.ShowHeroVisit);
    }

    [Fact]
    public async Task Initialize_NewProfile_NotifiesHomeStateProperties()
    {
        var harness = new Harness();

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(scope == "upcoming"
            ? Page(
                AtNow(1, BookingStatus.Confirmed, endMinutes: 90),
                Future(2, BookingStatus.Confirmed, startMinutes: 20))
            : Page());

        await harness.ViewModel.ActivateAsync();

        Assert.True(harness.ViewModel.ShowNextVisit);

        var names = new List<string?>();
        harness.ViewModel.PropertyChanged += (_, eventArgs) => names.Add(eventArgs.PropertyName);

        harness.ViewModel.Initialize(BarberCabinetData.CreatedProfileId);

        string[] expected =
        [
            nameof(BarberHomeViewModel.BarberProfileId),
            nameof(BarberHomeViewModel.ShowEmpty),
            nameof(BarberHomeViewModel.ShowDaySummary),
            nameof(BarberHomeViewModel.EmptyText),
            nameof(BarberHomeViewModel.EmptyVisitsText),
            nameof(BarberHomeViewModel.EmptyClientText),
            nameof(BarberHomeViewModel.DoneVisitsText),
            nameof(BarberHomeViewModel.DoneMoneyText),
            nameof(BarberHomeViewModel.RemainingVisitsText),
            nameof(BarberHomeViewModel.RemainingMoneyText),
            nameof(BarberHomeViewModel.CancelledVisitsText),
            nameof(BarberHomeViewModel.CancelledMoneyText),
            nameof(BarberHomeViewModel.TotalMoneyText),
            nameof(BarberHomeViewModel.DoneShare),
            nameof(BarberHomeViewModel.RemainingShare),
            nameof(BarberHomeViewModel.CancelledShare),
            nameof(BarberHomeViewModel.ShowHeroVisit),
            nameof(BarberHomeViewModel.HeroStatusText),
            nameof(BarberHomeViewModel.HeroTimingText),
            nameof(BarberHomeViewModel.HeroTimeRangeText),
            nameof(BarberHomeViewModel.HeroClientText),
            nameof(BarberHomeViewModel.HeroMetaText),
            nameof(BarberHomeViewModel.ShowNextVisit),
            nameof(BarberHomeViewModel.NextVisitTimingText),
            nameof(BarberHomeViewModel.NextVisitTimeRangeText),
            nameof(BarberHomeViewModel.NextVisitClientText),
            nameof(BarberHomeViewModel.NextVisitMetaText),
            nameof(BarberHomeViewModel.ShowNoUpcoming),
            nameof(BarberHomeViewModel.NoUpcomingText),
            nameof(BarberHomeViewModel.ShowAttention),
            nameof(BarberHomeViewModel.ShowAttentionPlaceholder),
            nameof(BarberHomeViewModel.AttentionPlaceholderTitle),
            nameof(BarberHomeViewModel.AttentionPlaceholderText),
            nameof(BarberHomeViewModel.ShowPendingAttention),
            nameof(BarberHomeViewModel.PendingAttentionText),
            nameof(BarberHomeViewModel.ShowUnclosedAttention),
            nameof(BarberHomeViewModel.UnclosedAttentionText),
        ];

        Assert.All(expected, name => Assert.True(names.Contains(name), name));
        Assert.False(harness.ViewModel.ShowNextVisit);
        Assert.Equal(string.Empty, harness.ViewModel.NextVisitTimingText);
        Assert.Equal(string.Empty, harness.ViewModel.NextVisitTimeRangeText);
        Assert.Equal(string.Empty, harness.ViewModel.NextVisitClientText);
        Assert.Equal(string.Empty, harness.ViewModel.NextVisitMetaText);
    }

    [Fact]
    public async Task ActivateAsync_Success_NotifiesHomeStateProperties()
    {
        var harness = new Harness();

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(scope == "upcoming"
            ? Page(Future(1, BookingStatus.Confirmed, startMinutes: 20))
            : Page());

        var names = new List<string?>();
        harness.ViewModel.PropertyChanged += (_, eventArgs) => names.Add(eventArgs.PropertyName);

        await harness.ViewModel.ActivateAsync();

        string[] expected =
        [
            nameof(BarberHomeViewModel.TodayDateText),
            nameof(BarberHomeViewModel.ShowVerificationNotice),
            nameof(BarberHomeViewModel.ShowError),
            nameof(BarberHomeViewModel.ShowContent),
            nameof(BarberHomeViewModel.ShowEmpty),
            nameof(BarberHomeViewModel.ShowDaySummary),
            nameof(BarberHomeViewModel.EmptyText),
            nameof(BarberHomeViewModel.EmptyVisitsText),
            nameof(BarberHomeViewModel.EmptyClientText),
            nameof(BarberHomeViewModel.DoneVisitsText),
            nameof(BarberHomeViewModel.DoneMoneyText),
            nameof(BarberHomeViewModel.RemainingVisitsText),
            nameof(BarberHomeViewModel.RemainingMoneyText),
            nameof(BarberHomeViewModel.CancelledVisitsText),
            nameof(BarberHomeViewModel.CancelledMoneyText),
            nameof(BarberHomeViewModel.TotalMoneyText),
            nameof(BarberHomeViewModel.DoneShare),
            nameof(BarberHomeViewModel.RemainingShare),
            nameof(BarberHomeViewModel.CancelledShare),
            nameof(BarberHomeViewModel.ShowHeroVisit),
            nameof(BarberHomeViewModel.HeroStatusText),
            nameof(BarberHomeViewModel.HeroTimingText),
            nameof(BarberHomeViewModel.HeroTimeRangeText),
            nameof(BarberHomeViewModel.HeroClientText),
            nameof(BarberHomeViewModel.HeroMetaText),
            nameof(BarberHomeViewModel.ShowNextVisit),
            nameof(BarberHomeViewModel.NextVisitTimingText),
            nameof(BarberHomeViewModel.NextVisitTimeRangeText),
            nameof(BarberHomeViewModel.NextVisitClientText),
            nameof(BarberHomeViewModel.NextVisitMetaText),
            nameof(BarberHomeViewModel.ShowNoUpcoming),
            nameof(BarberHomeViewModel.NoUpcomingText),
            nameof(BarberHomeViewModel.ShowAttention),
            nameof(BarberHomeViewModel.ShowAttentionPlaceholder),
            nameof(BarberHomeViewModel.AttentionPlaceholderTitle),
            nameof(BarberHomeViewModel.AttentionPlaceholderText),
            nameof(BarberHomeViewModel.ShowPendingAttention),
            nameof(BarberHomeViewModel.PendingAttentionText),
            nameof(BarberHomeViewModel.ShowUnclosedAttention),
            nameof(BarberHomeViewModel.UnclosedAttentionText),
        ];

        Assert.All(expected, name => Assert.True(names.Contains(name), name));
    }

    [Fact]
    public async Task AutoRefreshAsync_UpdatesSilentlyWithoutFirstLoadingOrErrors()
    {
        var harness = new Harness();
        var first = Future(1, BookingStatus.Confirmed, startMinutes: 20, price: 2400m);
        var second = Future(2, BookingStatus.Confirmed, startMinutes: 40, price: 3000m);

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "upcoming" ? Page(first) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;
        var oldRemainingMoney = viewModel.RemainingMoneyText;
        var gate = new TaskCompletionSource<PagedResponse<BarberBookingResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Bookings.Page = (scope, _, _, _) =>
            scope == "upcoming" ? gate.Task : Task.FromResult(Page());

        var refresh = viewModel.AutoRefreshAsync();

        Assert.False(viewModel.IsFirstLoading);
        Assert.True(viewModel.ShowContent);
        Assert.Equal(oldRemainingMoney, viewModel.RemainingMoneyText);

        gate.SetResult(Page(first, second));

        await refresh;

        Assert.False(viewModel.IsFirstLoading);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.ShowError);
        Assert.True(viewModel.ShowContent);
        Assert.Equal(Loc.Plural(PluralKey.Visits, 2), viewModel.RemainingVisitsText);
        Assert.Equal(BarberText.Price(5400m), viewModel.RemainingMoneyText);
    }

    [Fact]
    public async Task AutoRefreshAsync_NewCancellation_UpdatesSummaryAndNotifies()
    {
        var harness = new Harness();
        var confirmed = Future(1, BookingStatus.Confirmed, startMinutes: 20, price: 2400m);
        var cancelled = AtNow(2, BookingStatus.Cancelled, endMinutes: 0, price: 600m);

        harness.Bookings.Page = (scope, _, _, _) =>
            Task.FromResult(scope == "upcoming" ? Page(confirmed) : Page());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;
        var names = new List<string?>();

        viewModel.PropertyChanged += (_, eventArgs) => names.Add(eventArgs.PropertyName);

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(scope switch
        {
            "upcoming" => Page(confirmed, cancelled),
            _ => Page(),
        });

        await viewModel.AutoRefreshAsync();

        Assert.Equal(Loc.Plural(PluralKey.Cancellations, 1), viewModel.CancelledVisitsText);
        Assert.Equal(BarberText.Price(600m), viewModel.CancelledMoneyText);
        Assert.Equal(BarberText.Price(3000m), viewModel.TotalMoneyText);
        Assert.Equal(0.8d, viewModel.RemainingShare, 10);
        Assert.Equal(0.2d, viewModel.CancelledShare, 10);
        Assert.Contains(nameof(BarberHomeViewModel.CancelledVisitsText), names);
        Assert.Contains(nameof(BarberHomeViewModel.CancelledMoneyText), names);
        Assert.Contains(nameof(BarberHomeViewModel.TotalMoneyText), names);
        Assert.Contains(nameof(BarberHomeViewModel.DoneShare), names);
        Assert.Contains(nameof(BarberHomeViewModel.RemainingShare), names);
        Assert.Contains(nameof(BarberHomeViewModel.CancelledShare), names);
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

    /// <summary>
    /// Сегодняшняя запись с началом в текущий момент: конец задаёт статус, не уходя вчера.
    /// </summary>
    private static BarberBookingResponse AtNow(
        int id,
        BookingStatus status,
        int endMinutes,
        decimal price = 2400m,
        string customerName = "Иван Петров") =>
        BarberCabinetFixtures.Booking(
            BookingId(id),
            status,
            startAt: LocalNow,
            endAt: LocalNow.AddMinutes(endMinutes),
            price: price,
            customerName: customerName);

    /// <summary>
    /// Сегодняшняя запись с началом в будущем в пределах часа: не пересекает полночь.
    /// </summary>
    private static BarberBookingResponse Future(
        int id,
        BookingStatus status,
        int startMinutes,
        int durationMinutes = 30,
        decimal price = 2400m,
        string customerName = "Иван Петров")
    {
        var start = LocalNow.AddMinutes(startMinutes);

        return BarberCabinetFixtures.Booking(
            BookingId(id),
            status,
            startAt: start,
            endAt: start.AddMinutes(durationMinutes),
            price: price,
            customerName: customerName);
    }

    private static Guid BookingId(int number) =>
        Guid.Parse($"9e100000-0000-4000-8000-{number:D12}");

    private static PagedResponse<BarberBookingResponse> Page(
        params BarberBookingResponse[] items) => new(items, null);

    private static PagedResponse<BarberBookingResponse> Page(
        string? nextCursor,
        params BarberBookingResponse[] items) => new(items, nextCursor);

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
