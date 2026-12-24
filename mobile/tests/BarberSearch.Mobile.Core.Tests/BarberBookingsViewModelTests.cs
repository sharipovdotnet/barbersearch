using System.Net;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.Bookings.Barber;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки раздела «Записи» кабинета мастера: слияние дня, три вида, пейджинг, действия
/// над визитом и тихое автообновление, которое уступает другим операциям.
/// </summary>
/// <remarks>
/// «Сегодня» считается по календарю устройства, поэтому моменты визитов строятся от
/// локальной даты <see cref="BarberCabinetFixtures.TodayAt"/>, а не от UTC: тест не зависит
/// от пояса машины. Первые страницы обоих списков приходят из подменённого клиента; паузы
/// циклов повтора подменяются задачами, чтобы «Пробуем снова…» проверялось без времени.
/// </remarks>
public sealed class BarberBookingsViewModelTests
{
    private const string ConfirmFailedText = "Не удалось подтвердить запись.";

    [Fact]
    public async Task ActivateAsync_FirstLoad_BuildsTodayFromBothScopes()
    {
        var harness = new Harness();
        var first = Booking(BarberCabinetFixtures.BookingId, start: BarberCabinetFixtures.TodayAt(10));
        var second = Booking(BarberCabinetFixtures.SecondBookingId, start: BarberCabinetFixtures.TodayAt(14));
        var history = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000b3"),
            BookingStatus.Completed,
            BarberCabinetFixtures.TodayAt(12));

        harness.Bookings.Page = (scope, cursor, _, _) => Task.FromResult(cursor is not null
            ? EmptyPage()
            : scope == "past"
                ? Page([history])
                : Page([first, second]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.IsFirstLoading);
        Assert.True(viewModel.IsSchedule);
        Assert.True(viewModel.ShowList);
        // Завершённая строка из истории в «Сегодня» скрыта: остаются только живые записи.
        Assert.Equal(
            [BarberCabinetFixtures.BookingId, second.Id],
            viewModel.Items.Where(item => !item.IsGap).Select(item => item.Id));
        Assert.Equal(1, viewModel.Items.Count(item => item.IsGap));
        Assert.Contains("2 визита", viewModel.DaySubtitleText, StringComparison.Ordinal);
        Assert.Contains("1 окно", viewModel.DaySubtitleText, StringComparison.Ordinal);
        Assert.NotNull(viewModel.UpdatedAt);
        Assert.Equal(
            ["upcoming", "past"],
            harness.Bookings.PageRequests.Select(request => request.Scope));
    }

    [Fact]
    public async Task ActivateAsync_TerminalStatusesToday_AreHiddenFromDay()
    {
        var harness = new Harness();
        var pending = Booking(
            BarberCabinetFixtures.BookingId,
            BookingStatus.Pending,
            BarberCabinetFixtures.TodayAt(10));
        var confirmed = Booking(
            BarberCabinetFixtures.SecondBookingId,
            start: BarberCabinetFixtures.TodayAt(14));
        var completed = Booking(
            Guid.NewGuid(),
            BookingStatus.Completed,
            BarberCabinetFixtures.TodayAt(9));
        var cancelled = Booking(
            Guid.NewGuid(),
            BookingStatus.Cancelled,
            BarberCabinetFixtures.TodayAt(11));
        var noShow = Booking(
            Guid.NewGuid(),
            BookingStatus.NoShow,
            BarberCabinetFixtures.TodayAt(12));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past"
                ? Page([completed, cancelled, noShow])
                : Page([pending, confirmed]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        // Завершённая, отменённая и неявка скрыты; счётчики и сумма — по живым записям.
        Assert.Equal(
            [pending.Id, confirmed.Id],
            viewModel.Items.Where(item => !item.IsGap).Select(item => item.Id));
        Assert.Single(viewModel.Items, item => item.IsGap);
        Assert.Contains("2 визита", viewModel.DaySubtitleText, StringComparison.Ordinal);
        Assert.Equal(
            BarberCabinetText.Summary(2, 4800m),
            viewModel.TodaySummaryText);
    }

    /// <summary>
    /// Активная запись, которую сервер уже отдаёт только в «Истории», из дня уходит:
    /// грейс после окончания визита истёк, а статус при этом не изменился.
    /// </summary>
    [Fact]
    public async Task ActivateAsync_ActiveRowOnlyInPast_IsHiddenFromDay()
    {
        var harness = new Harness();
        var inHistory = Booking(
            BarberCabinetFixtures.BookingId,
            BookingStatus.Confirmed,
            BarberCabinetFixtures.TodayAt(1));
        var upcoming = Booking(
            BarberCabinetFixtures.SecondBookingId,
            start: BarberCabinetFixtures.TodayAt(10));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? Page([inHistory]) : Page([upcoming]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        // «TodayAt(1)» уже прошёл: сервер держит такую запись в «Ближайших» только десять
        // минут после конца визита, поэтому в дне она не показывается и не считается.
        Assert.DoesNotContain(
            viewModel.Items,
            item => !item.IsGap && item.Id == inHistory.Id);
        Assert.Equal(
            [BarberCabinetFixtures.SecondBookingId],
            viewModel.Items.Where(item => !item.IsGap).Select(item => item.Id));
        Assert.Contains("1 визит", viewModel.DaySubtitleText, StringComparison.Ordinal);
        Assert.Equal(BarberCabinetText.Summary(1, 2400m), viewModel.TodaySummaryText);
    }

    [Fact]
    public async Task SelectDateCommand_FutureDate_ShowsThatDayAndGaps()
    {
        var harness = new Harness();
        var tomorrow = BarberCabinetFixtures.Today.AddDays(1);
        var todayBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000b9"),
            start: BarberCabinetFixtures.TodayAt(10));
        var first = Booking(
            BarberCabinetFixtures.BookingId,
            start: BarberCabinetFixtures.At(tomorrow, 10));
        var second = Booking(
            BarberCabinetFixtures.SecondBookingId,
            start: BarberCabinetFixtures.At(tomorrow, 14));
        var cancelled = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000bf"),
            BookingStatus.Cancelled,
            BarberCabinetFixtures.At(tomorrow, 16));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([todayBooking, first, second, cancelled]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();

        var option = harness.ViewModel.DateOptions.Single(item => item.Date == tomorrow);

        await harness.ViewModel.SelectDateCommand.ExecuteAsync(option);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsSchedule);
        Assert.Equal(tomorrow, viewModel.SelectedDate);
        Assert.Equal("Завтра", viewModel.DayHeadingText);
        Assert.Equal(
            [first.Id, second.Id],
            viewModel.Items.Where(item => !item.IsGap).Select(item => item.Id));
        Assert.DoesNotContain(viewModel.Items, item => item.Id == cancelled.Id);
        Assert.Single(viewModel.Items, item => item.IsGap);
        Assert.Contains("2 визита", viewModel.DaySubtitleText, StringComparison.Ordinal);
        Assert.Contains("1 окно", viewModel.DaySubtitleText, StringComparison.Ordinal);
        Assert.Equal(BarberCabinetText.Summary(2, 4800m), viewModel.TodaySummaryText);
        Assert.True(option.IsSelected);
        Assert.False(harness.ViewModel.DateOptions.Single(item => item.Date == BarberCabinetFixtures.Today).IsSelected);
    }

    [Fact]
    public async Task SelectPastCommand_ShowsHistoryRows()
    {
        var harness = new Harness();
        var history = Booking(
            BarberCabinetFixtures.SecondBookingId,
            BookingStatus.Completed,
            BarberCabinetFixtures.TodayAt(9));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past"
                ? Page([history])
                : Page([Booking(BarberCabinetFixtures.BookingId, start: BarberCabinetFixtures.TodayAt(10))]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();

        await harness.ViewModel.SelectPastCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsPast);
        Assert.Equal([BarberCabinetFixtures.SecondBookingId], viewModel.Items.Select(item => item.Id));
        // Две первых страницы при открытии раздела и перечитывание истории при переходе
        // на вкладку: карточка могла уехать сюда по времени, без действия мастера.
        Assert.Equal(3, harness.Bookings.PageRequests.Count);
        Assert.Equal("past", harness.Bookings.PageRequests[^1].Scope);
        Assert.Null(harness.Bookings.PageRequests[^1].Cursor);
    }

    /// <summary>
    /// Открытие «Истории» перечитывает первую страницу: активная запись могла переехать
    /// туда по времени, пока мастер был на «Ближайших», и закэшированный список устарел.
    /// </summary>
    [Fact]
    public async Task SelectPastCommand_ReReadsPast_ShowsActiveRowMovedByTime()
    {
        var harness = new Harness();
        var upcoming = Booking(
            BarberCabinetFixtures.BookingId,
            start: BarberCabinetFixtures.TodayAt(10));
        var moved = Booking(
            BarberCabinetFixtures.SecondBookingId,
            BookingStatus.Confirmed,
            BarberCabinetFixtures.TodayAt(9));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([upcoming]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();

        // Грейс истёк: сервер отдаёт подтверждённую запись уже только в истории.
        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? Page([moved]) : Page([upcoming]));

        var requestsBefore = harness.Bookings.PageRequests.Count;

        await harness.ViewModel.SelectPastCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.IsPast);
        Assert.Equal(
            [BarberCabinetFixtures.SecondBookingId],
            harness.ViewModel.Items.Select(item => item.Id));
        Assert.Equal(requestsBefore + 1, harness.Bookings.PageRequests.Count);

        var request = harness.Bookings.PageRequests[^1];

        Assert.Equal("past", request.Scope);
        Assert.Null(request.Cursor);
        Assert.False(harness.ViewModel.Items[0].IsUpcoming);
    }

    [Fact]
    public async Task ShowCreateBooking_HiddenInHistoryOnly()
    {
        var harness = new Harness();

        await harness.LoadSingleUpcomingAsync();

        Assert.True(harness.ViewModel.ShowCreateBooking);

        await harness.ViewModel.SelectPastCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.ShowCreateBooking);

        await harness.ViewModel.SelectScheduleCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.ShowCreateBooking);
    }

    [Fact]
    public async Task HistoryPagination_GoNextThenGoPrev_LoadsSecondPageOnceAndReturnsCache()
    {
        var harness = new Harness();
        var first = Booking(
            BarberCabinetFixtures.BookingId,
            BookingStatus.Completed,
            BarberCabinetFixtures.TodayAt(10));
        var second = Booking(
            BarberCabinetFixtures.SecondBookingId,
            BookingStatus.Completed,
            BarberCabinetFixtures.TodayAt(14));

        harness.Bookings.Page = (scope, cursor, _, _) => Task.FromResult(
            scope != "past"
                ? EmptyPage()
                : cursor is null
                    ? Page([first], "cursor-1")
                    : Page([second]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();
        await harness.ViewModel.SelectPastCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsPast);
        Assert.True(viewModel.ShowPager);
        Assert.True(viewModel.HasNext);
        Assert.Equal(1, viewModel.PageNumber);

        await harness.ViewModel.GoNextCommand.ExecuteAsync(null);

        Assert.Equal("cursor-1", harness.Bookings.PageRequests[^1].Cursor);
        Assert.Equal(2, viewModel.PageNumber);
        Assert.Equal(20, viewModel.Offset);
        Assert.True(viewModel.HasPrev);
        Assert.Equal(
            [BarberCabinetFixtures.SecondBookingId],
            viewModel.Items.Select(item => item.Id));

        var requestsAfterNext = harness.Bookings.PageRequests.Count;

        harness.ViewModel.GoPrevCommand.Execute(null);

        Assert.Equal(1, viewModel.PageNumber);
        Assert.Equal(0, viewModel.Offset);
        Assert.Equal([BarberCabinetFixtures.BookingId], viewModel.Items.Select(item => item.Id));
        Assert.Equal(requestsAfterNext, harness.Bookings.PageRequests.Count);
    }

    [Fact]
    public async Task ApplyNote_SetsNoteAndAnnouncement()
    {
        var harness = new Harness();
        var item = await harness.LoadSingleUpcomingAsync();

        harness.ViewModel.ApplyNote(item, "  Покороче сзади  ");

        Assert.Equal("Покороче сзади", item.Booking?.BarberNote);
        Assert.True(item.HasBarberNote);
        Assert.Contains("Покороче сзади", item.BarberNoteText, StringComparison.Ordinal);
        Assert.Equal("Заметка сохранена.", harness.ViewModel.Announcement);
        Assert.True(harness.ViewModel.HasAnnouncement);
    }

    [Fact]
    public async Task ApplyRescheduled_SetsBoundsAndAnnouncement()
    {
        var harness = new Harness();
        var item = await harness.LoadSingleUpcomingAsync();
        var startAt = BarberCabinetFixtures.TodayAt(16);
        var slot = new BarberSlotResponse(startAt, startAt.AddHours(1));

        harness.ViewModel.ApplyRescheduled(item, slot);

        Assert.Equal(startAt, item.StartAt);
        Assert.Equal(slot.EndAt, item.EndAt);
        Assert.Equal(
            string.Concat("Визит перенесён на ", item.MomentText, "."),
            harness.ViewModel.Announcement);
    }

    /// <summary>
    /// Завершённая запись — терминальное состояние: ViewModel не ходит в API и не трогает цену.
    /// </summary>
    [Fact]
    public async Task ChangePriceAsync_CompletedRow_DoesNotCallApiAndKeepsPrice()
    {
        var harness = new Harness();
        var completed = Booking(
            BarberCabinetFixtures.BookingId,
            BookingStatus.Completed,
            BarberCabinetFixtures.TodayAt(10));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? Page([completed]) : EmptyPage());

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();
        await harness.ViewModel.SelectPastCommand.ExecuteAsync(null);

        var item = harness.ViewModel.Items.Single(row => !row.IsGap);

        var changed = await harness.ViewModel.ChangePriceAsync(item, 3000m);

        Assert.False(changed);
        Assert.Empty(harness.Bookings.PriceRequests);
        Assert.Equal(2400m, item.Price);
        Assert.False(item.IsBusy);
    }

    /// <summary>
    /// Подтверждённая запись — активный визит: цена уходит на сервер и применяется локально.
    /// </summary>
    [Fact]
    public async Task ChangePriceAsync_ConfirmedRow_AppliesPrice()
    {
        var harness = new Harness();
        var item = await harness.LoadSingleUpcomingAsync(BookingStatus.Confirmed);

        var changed = await harness.ViewModel.ChangePriceAsync(item, 3200m);

        Assert.True(changed);
        Assert.Equal([(item.Id, 3200m)], harness.Bookings.PriceRequests);
        Assert.Equal(3200m, item.Price);
        Assert.Equal("Цена визита обновлена.", harness.ViewModel.Announcement);
        Assert.False(item.IsBusy);
    }

    [Fact]
    public async Task OnBookingCreated_FromPast_SwitchesToScheduleAndKeepsSelectedDate()
    {
        var harness = new Harness();
        var row = Booking(BarberCabinetFixtures.BookingId, start: BarberCabinetFixtures.TodayAt(10));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([row]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();
        await harness.ViewModel.SelectPastCommand.ExecuteAsync(null);

        var requestsBefore = harness.Bookings.PageRequests.Count;

        await harness.ViewModel.OnBookingCreated("Иван Петров");

        Assert.True(harness.ViewModel.IsSchedule);
        Assert.Equal(BarberCabinetFixtures.Today, harness.ViewModel.SelectedDate);
        Assert.Equal("Клиент записан: Иван Петров.", harness.ViewModel.Announcement);
        Assert.Equal(requestsBefore + 2, harness.Bookings.PageRequests.Count);
        Assert.Contains(harness.ViewModel.Items, item => item.Id == BarberCabinetFixtures.BookingId);
    }

    [Fact]
    public async Task ConfirmAsync_PendingRow_AppliesConfirmation()
    {
        var harness = new Harness();
        var item = await harness.LoadSingleUpcomingAsync(BookingStatus.Pending);

        var confirmed = await harness.ViewModel.ConfirmAsync(item);

        Assert.True(confirmed);
        Assert.Equal(BookingStatus.Confirmed, item.Status);
        Assert.Equal([item.Id], harness.Bookings.ConfirmRequests);
        Assert.Equal("Запись подтверждена.", harness.ViewModel.Announcement);
        Assert.False(item.IsBusy);
    }

    [Fact]
    public async Task ConfirmAsync_NotFound_ShowsNotFoundText()
    {
        var harness = new Harness();
        var item = await harness.LoadSingleUpcomingAsync(BookingStatus.Pending);

        harness.Bookings.Confirm = (_, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.NotFound, "booking.notFound"));

        var confirmed = await harness.ViewModel.ConfirmAsync(item);

        Assert.False(confirmed);
        Assert.Equal("Запись не найдена.", item.ActionError);
        Assert.True(item.HasActionError);
        Assert.Null(harness.ViewModel.Announcement);
        Assert.False(item.IsBusy);
        Assert.NotEqual(ConfirmFailedText, item.ActionError);
    }

    [Fact]
    public async Task CancelAsync_Conflict_ShowsConflictText()
    {
        var harness = new Harness();
        var item = await harness.LoadSingleUpcomingAsync(BookingStatus.Pending);

        harness.Bookings.Cancel = (_, _, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.Conflict, "booking.update.concurrencyConflict"));

        var cancelled = await harness.ViewModel.CancelAsync(item, "Клиент не пришёл");

        Assert.False(cancelled);
        Assert.Equal("Запись уже изменилась — обновите список.", item.ActionError);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task AutoRefreshAsync_WhenNotVisible_DoesNothing()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Empty(harness.Bookings.PageRequests);
        Assert.Empty(harness.ViewModel.Items);
    }

    [Fact]
    public async Task AutoRefreshAsync_History_DoesNothing()
    {
        var harness = new Harness();
        var history = Booking(
            BarberCabinetFixtures.BookingId,
            BookingStatus.Completed,
            BarberCabinetFixtures.TodayAt(10));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? Page([history]) : EmptyPage());

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();
        await harness.ViewModel.SelectPastCommand.ExecuteAsync(null);

        var requestsBefore = harness.Bookings.PageRequests.Count;

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Equal(requestsBefore, harness.Bookings.PageRequests.Count);
        Assert.True(harness.ViewModel.IsPast);
    }

    [Fact]
    public async Task AutoRefreshAsync_SilentFailure_KeepsRowsAndHidesReason()
    {
        var harness = new Harness();
        await harness.LoadSingleUpcomingAsync();

        var itemsBefore = harness.ViewModel.Items.Count;

        harness.Bookings.Page = (_, _, _, _) => Task.FromException<PagedResponse<BarberBookingResponse>>(
            new HttpRequestException("offline"));

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Equal(itemsBefore, harness.ViewModel.Items.Count);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasError);
        Assert.True(harness.ViewModel.ShowList);
    }

    [Fact]
    public async Task AutoRefreshAsync_Schedule_ReplacesRowsSilently()
    {
        var harness = new Harness();
        var first = Booking(BarberCabinetFixtures.BookingId, start: BarberCabinetFixtures.TodayAt(10));
        var replacement = Booking(
            BarberCabinetFixtures.SecondBookingId,
            start: BarberCabinetFixtures.TodayAt(11));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([first]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([replacement]));

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Equal(
            [BarberCabinetFixtures.SecondBookingId],
            harness.ViewModel.Items.Select(item => item.Id));
        Assert.Null(harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task AutoRefreshAsync_DuringAction_DoesNothing()
    {
        var harness = new Harness();
        var item = await harness.LoadSingleUpcomingAsync(BookingStatus.Pending);
        var confirmGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Bookings.Confirm = (_, _) => confirmGate.Task;

        var confirm = harness.ViewModel.ConfirmAsync(item);
        var requestsBefore = harness.Bookings.PageRequests.Count;

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Equal(requestsBefore, harness.Bookings.PageRequests.Count);
        Assert.True(item.IsBusy);

        confirmGate.SetResult();
        await confirm;
    }

    [Fact]
    public async Task FirstPageRetry_KeepsRowsAndReasonUntilAnswer()
    {
        var retryGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCall = new TaskCompletionSource<PagedResponse<BarberBookingResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCallStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var history = Booking(
            BarberCabinetFixtures.SecondBookingId,
            BookingStatus.Completed,
            BarberCabinetFixtures.TodayAt(9));
        var upcoming = Booking(BarberCabinetFixtures.BookingId, start: BarberCabinetFixtures.TodayAt(10));
        var harness = new Harness(pastRetry: BarberCabinetRetry.Gated(retryGate.Task));
        var calls = 0;

        harness.Bookings.Page = (scope, _, _, _) =>
        {
            if (scope == "upcoming")
            {
                return Task.FromResult(Page([upcoming]));
            }

            calls++;

            if (calls == 1)
            {
                return Task.FromException<PagedResponse<BarberBookingResponse>>(
                    new HttpRequestException("offline"));
            }

            secondCallStarted.TrySetResult();

            return secondCall.Task;
        };

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);

        await harness.ViewModel.ActivateAsync();

        // День частичный: строка «Ближайших» осталась, причина «Истории» ждёт ответа.
        Assert.Single(harness.ViewModel.Items);
        Assert.NotNull(harness.ViewModel.PastError);
        Assert.True(harness.ViewModel.IsAutoRetrying);

        retryGate.SetResult();

        await secondCallStarted.Task;

        // Тихая попытка не стирает ни строки, ни причину и не показывает индикатор загрузки.
        Assert.Single(harness.ViewModel.Items);
        Assert.NotNull(harness.ViewModel.PastError);
        Assert.False(harness.ViewModel.IsFirstLoading);
        Assert.True(harness.ViewModel.ShowList);

        secondCall.SetResult(Page([history]));

        await harness.ViewModel.AutoRetryCompletion;

        // История перечиталась, но день строится из живых строк «Ближайших».
        Assert.Equal(
            [BarberCabinetFixtures.BookingId],
            harness.ViewModel.Items.Select(item => item.Id));
        Assert.Null(harness.ViewModel.PastError);
        Assert.False(harness.ViewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task ActivateAsync_CancelledLaterToday_IsHiddenAndNotNextClient()
    {
        var harness = new Harness();

        // «Сегодня» считается по календарю устройства, поэтому моменты строятся от
        // локального «сейчас»: оба визита ещё впереди и в этой же календарной дате.
        var localNow = TimeZoneInfo.ConvertTime(BarberCabinetFixtures.Now, TimeZoneInfo.Local);
        var cancelled = Booking(
            BarberCabinetFixtures.BookingId,
            BookingStatus.Cancelled,
            localNow.AddMinutes(10));
        var confirmed = Booking(
            BarberCabinetFixtures.SecondBookingId,
            BookingStatus.Confirmed,
            localNow.AddMinutes(40));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([cancelled, confirmed]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);

        await harness.ViewModel.ActivateAsync();

        var next = harness.ViewModel.Items.Single(item => !item.IsGap && item.Id == confirmed.Id);

        // Отменённая запись не просто не «следующая» — её нет в ленте дня.
        Assert.DoesNotContain(
            harness.ViewModel.Items,
            item => !item.IsGap && item.Id == cancelled.Id);
        Assert.Equal(
            BarberCabinetText.NextClient(
                next.StartAt,
                next.EndAt,
                BarberCabinetFixtures.Now,
                next.TimeZone),
            harness.ViewModel.NextClientText);
        Assert.True(harness.ViewModel.HasNextClient);
    }

    [Fact]
    public void Initialize_NewProfile_DefaultsToTodayWithFourteenDates()
    {
        var harness = new Harness();
        var today = BarberCabinetFixtures.Today;

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsSchedule);
        Assert.False(viewModel.IsPast);
        Assert.True(viewModel.ShowDateStrip);
        Assert.Equal(today, viewModel.SelectedDate);
        Assert.Equal(14, viewModel.DateOptions.Count);
        Assert.Equal(today, viewModel.DateOptions[0].Date);
        Assert.Equal(today.AddDays(13), viewModel.DateOptions[^1].Date);
        Assert.Single(viewModel.DateOptions, option => option.IsSelected);
        Assert.True(viewModel.DateOptions[0].IsSelected);
        Assert.Equal("Сегодня", viewModel.DayHeadingText);
        Assert.Equal("Сегодня", viewModel.SelectedDateHeading);
        Assert.Equal(today.ToDateTime(TimeOnly.MinValue), viewModel.CalendarDate);
        Assert.Equal(today.ToDateTime(TimeOnly.MinValue), viewModel.CalendarMinimumDate);
        Assert.Equal(
            today.AddDays(BookingDateStrip.CalendarHorizonDays).ToDateTime(TimeOnly.MinValue),
            viewModel.CalendarMaximumDate);
    }

    [Fact]
    public async Task CalendarSelection_OutsideRange_IsIgnored()
    {
        var harness = new Harness();
        var today = BarberCabinetFixtures.Today;

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        await viewModel.SelectCalendarDateAsync(today.AddDays(101));
        Assert.Equal(today, viewModel.SelectedDate);

        await viewModel.SelectCalendarDateAsync(today.AddDays(-1));
        Assert.Equal(today, viewModel.SelectedDate);

        await viewModel.SelectCalendarDateAsync(today.AddDays(BookingDateStrip.CalendarHorizonDays));
        Assert.Equal(
            today.AddDays(BookingDateStrip.CalendarHorizonDays),
            viewModel.SelectedDate);
    }

    [Fact]
    public async Task SelectCalendarDate_AtMaximum_StripStopsAtMaximum()
    {
        var harness = new Harness();
        var today = BarberCabinetFixtures.Today;
        var maximum = today.AddDays(BookingDateStrip.CalendarHorizonDays);

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();
        await harness.ViewModel.SelectCalendarDateAsync(maximum);

        var options = harness.ViewModel.DateOptions;

        Assert.Equal(maximum, harness.ViewModel.SelectedDate);
        Assert.Equal(3, options.Count);
        Assert.Equal(maximum, options[^1].Date);
        Assert.True(options[^1].IsSelected);
        Assert.All(options, option => Assert.True(option.Date <= maximum));
    }

    [Fact]
    public async Task SelectCalendarDate_BeyondStrip_ShiftsWindowAndLoadsPages()
    {
        var harness = new Harness();
        var today = BarberCabinetFixtures.Today;
        var selected = today.AddDays(40);
        var todayBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000ba"),
            start: BarberCabinetFixtures.At(today, 10));
        var afterStrip = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000bb"),
            start: BarberCabinetFixtures.At(today.AddDays(20), 10));
        var selectedBooking = Booking(
            BarberCabinetFixtures.BookingId,
            start: BarberCabinetFixtures.At(selected, 10));
        var stripEndBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000cc"),
            start: BarberCabinetFixtures.At(selected.AddDays(10), 10));

        harness.Bookings.Page = (scope, cursor, _, _) => Task.FromResult(
            scope == "past"
                ? EmptyPage()
                : cursor is null
                    ? Page([todayBooking], "cursor-1")
                    : cursor == "cursor-1"
                        ? Page([afterStrip], "cursor-2")
                        : cursor == "cursor-2"
                            ? Page([selectedBooking], "cursor-3")
                            : Page([stripEndBooking]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();

        var requestsBefore = harness.Bookings.PageRequests.Count;

        await harness.ViewModel.SelectCalendarDateCommand.ExecuteAsync(
            selected.ToDateTime(TimeOnly.MinValue));

        var viewModel = harness.ViewModel;

        Assert.Equal(selected, viewModel.SelectedDate);
        Assert.Equal(
            [selectedBooking.Id],
            viewModel.Items.Where(item => !item.IsGap).Select(item => item.Id));
        Assert.Equal(requestsBefore + 2, harness.Bookings.PageRequests.Count);
        Assert.Equal("cursor-3", harness.Bookings.PageRequests[^1].Cursor);
        Assert.Equal(today.AddDays(38), viewModel.DateOptions[0].Date);
        Assert.Equal(selected, viewModel.DateOptions[2].Date);
        Assert.True(viewModel.DateOptions[2].IsSelected);
        Assert.True(
            viewModel.DateOptions.Single(option => option.Date == selected.AddDays(10)).HasBookings);
        Assert.Equal(14, viewModel.DateOptions.Count);
    }

    [Fact]
    public async Task SelectCalendarDate_EmptyFutureDay_ShowsEmptyOnlyAfterCoverage()
    {
        var harness = new Harness();
        var today = BarberCabinetFixtures.Today;
        var selected = today.AddDays(40);
        var todayBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000bc"),
            start: BarberCabinetFixtures.At(today, 10));
        var afterStrip = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000bd"),
            start: BarberCabinetFixtures.At(today.AddDays(20), 10));

        harness.Bookings.Page = (scope, cursor, _, _) => Task.FromResult(
            scope == "past"
                ? EmptyPage()
                : cursor is null
                    ? Page([todayBooking], "cursor-1")
                    : cursor == "cursor-1"
                        ? Page([afterStrip], "cursor-2")
                        : EmptyPage());

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();

        await harness.ViewModel.SelectCalendarDateAsync(selected);

        var viewModel = harness.ViewModel;

        Assert.Equal(selected, viewModel.SelectedDate);
        Assert.Empty(viewModel.Items);
        Assert.True(viewModel.ShowEmpty);
        Assert.False(viewModel.ShowList);
        Assert.False(viewModel.ShowError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal("Ближайших записей нет.", viewModel.EmptyTitle);
    }

    [Fact]
    public async Task DayRollover_ClampsSelectedDateToNewToday()
    {
        var harness = new Harness();
        var today = BarberCabinetFixtures.Today;

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();
        await harness.ViewModel.SelectCalendarDateAsync(today.AddDays(2));

        harness.Time.Now = BarberCabinetFixtures.Now.AddDays(5);
        var newToday = DeviceToday(harness.Time.Now);

        harness.ViewModel.RecomputeTimes();

        Assert.Equal(newToday, harness.ViewModel.SelectedDate);
        Assert.Equal(newToday, harness.ViewModel.DateOptions[0].Date);
        Assert.True(harness.ViewModel.DateOptions[0].IsSelected);
        Assert.Equal("Сегодня", harness.ViewModel.DayHeadingText);

        await harness.ViewModel.SelectCalendarDateAsync(newToday.AddDays(2));
        harness.Time.Now = harness.Time.Now.AddDays(5);
        var newerToday = DeviceToday(harness.Time.Now);

        await harness.ViewModel.ActivateAsync();

        Assert.Equal(newerToday, harness.ViewModel.SelectedDate);
        Assert.Equal(newerToday, harness.ViewModel.DateOptions[0].Date);
    }

    [Fact]
    public async Task AutoRefreshAsync_KeepsSelectedDateAndReloadsItsCoverage()
    {
        var harness = new Harness();
        var today = BarberCabinetFixtures.Today;
        var selected = today.AddDays(1);
        var todayBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000be"),
            start: BarberCabinetFixtures.At(today, 10));
        var firstTomorrow = Booking(
            BarberCabinetFixtures.BookingId,
            start: BarberCabinetFixtures.At(selected, 10));
        var secondTomorrow = Booking(
            BarberCabinetFixtures.SecondBookingId,
            start: BarberCabinetFixtures.At(selected, 14));

        harness.Bookings.Page = (scope, cursor, _, _) => Task.FromResult(
            scope == "past"
                ? EmptyPage()
                : cursor is null
                    ? Page([todayBooking], "cursor-1")
                    : Page([firstTomorrow]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();
        await harness.ViewModel.SelectDateCommand.ExecuteAsync(
            harness.ViewModel.DateOptions.Single(option => option.Date == selected));

        harness.Bookings.Page = (scope, cursor, _, _) => Task.FromResult(
            scope == "past"
                ? EmptyPage()
                : cursor is null
                    ? Page([todayBooking], "cursor-1")
                    : Page([secondTomorrow]));

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Equal(selected, harness.ViewModel.SelectedDate);
        Assert.Equal("Завтра", harness.ViewModel.DayHeadingText);
        Assert.Equal(
            [secondTomorrow.Id],
            harness.ViewModel.Items.Where(item => !item.IsGap).Select(item => item.Id));
    }

    [Fact]
    public async Task SelectDate_PreservedAcrossViewSwitch()
    {
        var harness = new Harness();
        var selected = BarberCabinetFixtures.Today.AddDays(2);
        var row = Booking(
            BarberCabinetFixtures.BookingId,
            start: BarberCabinetFixtures.At(selected, 10));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([row]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();
        await harness.ViewModel.SelectDateCommand.ExecuteAsync(
            harness.ViewModel.DateOptions.Single(option => option.Date == selected));

        await harness.ViewModel.SelectPastCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.IsPast);
        Assert.False(harness.ViewModel.ShowDateStrip);
        Assert.False(harness.ViewModel.ShowDayHeader);

        await harness.ViewModel.SelectScheduleCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.IsSchedule);
        Assert.Equal(selected, harness.ViewModel.SelectedDate);
        Assert.Equal(
            [row.Id],
            harness.ViewModel.Items.Where(item => !item.IsGap).Select(item => item.Id));
        Assert.True(
            harness.ViewModel.DateOptions.Single(option => option.Date == selected).IsSelected);
    }

    [Fact]
    public async Task Schedule_HasNoUpcomingPager_AndCoverageStopsAtPageCap()
    {
        var harness = new Harness();
        var row = Booking(
            BarberCabinetFixtures.BookingId,
            start: BarberCabinetFixtures.TodayAt(10));
        var page = 0;

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([row], $"cursor-{++page}"));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(
            BarberBookingsViewModel.MaxUpcomingPages,
            harness.Bookings.PageRequests.Count(request => request.Scope == "upcoming"));
        Assert.False(viewModel.ShowPager);
        Assert.False(viewModel.HasNext);
        Assert.Null(viewModel.NextCursor);
        Assert.Null(viewModel.PageError);
        Assert.False(viewModel.IsLoadingPage);
        Assert.True(viewModel.ShowList);

        var far = BarberCabinetFixtures.Today.AddDays(40);

        await viewModel.SelectCalendarDateAsync(far);

        Assert.Equal(far, viewModel.SelectedDate);
        Assert.Empty(viewModel.Items);
        Assert.False(viewModel.ShowEmpty);
        Assert.True(viewModel.ShowError);
        Assert.Equal("Не удалось загрузить ещё записи.", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task RepeatedCursor_StopsCoverageAndShowsIncomplete()
    {
        var harness = new Harness();

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([], "same"));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(
            2,
            harness.Bookings.PageRequests.Count(request => request.Scope == "upcoming"));
        Assert.False(viewModel.ShowEmpty);
        Assert.True(viewModel.ShowError);
        Assert.Equal("Не удалось загрузить ещё записи.", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task AutoRefreshAsync_UpdatesDateStripDots()
    {
        var harness = new Harness();
        var today = BarberCabinetFixtures.Today;
        var tomorrow = today.AddDays(1);
        var todayBooking = Booking(
            BarberCabinetFixtures.BookingId,
            start: BarberCabinetFixtures.At(today, 10));
        var tomorrowBooking = Booking(
            BarberCabinetFixtures.SecondBookingId,
            start: BarberCabinetFixtures.At(tomorrow, 10));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([todayBooking]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();

        var option = harness.ViewModel.DateOptions.Single(item => item.Date == tomorrow);
        var changed = new List<string?>();

        Assert.False(option.HasBookings);

        option.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([todayBooking, tomorrowBooking]));

        await harness.ViewModel.AutoRefreshAsync();

        Assert.True(option.HasBookings);
        Assert.Contains(nameof(BookingDateOption.HasBookings), changed);
    }

    [Fact]
    public async Task RetryAsync_AfterFirstPageFailure_LoadsStripCoverage()
    {
        var harness = new Harness(upcomingRetry: QuietLoop(), pastRetry: QuietLoop());
        var today = BarberCabinetFixtures.Today;
        var tomorrow = today.AddDays(1);
        var todayBooking = Booking(
            BarberCabinetFixtures.BookingId,
            start: BarberCabinetFixtures.At(today, 10));
        var tomorrowBooking = Booking(
            BarberCabinetFixtures.SecondBookingId,
            start: BarberCabinetFixtures.At(tomorrow, 10));
        var upcomingCalls = 0;

        harness.Bookings.Page = (scope, cursor, _, _) =>
        {
            if (scope == "past")
            {
                return Task.FromResult(EmptyPage());
            }

            upcomingCalls++;

            if (upcomingCalls == 1)
            {
                return Task.FromException<PagedResponse<BarberBookingResponse>>(
                    new HttpRequestException("offline"));
            }

            return Task.FromResult(cursor is null
                ? Page([todayBooking], "cursor-1")
                : Page([tomorrowBooking]));
        };

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();

        Assert.NotNull(harness.ViewModel.ErrorMessage);

        await harness.ViewModel.RetryCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.Null(viewModel.ErrorMessage);
        Assert.Contains(viewModel.Items, item => !item.IsGap && item.Id == todayBooking.Id);
        Assert.True(viewModel.DateOptions.Single(option => option.Date == tomorrow).HasBookings);
        Assert.Equal(3, upcomingCalls);
    }

    [Fact]
    public async Task AutoRefreshAsync_CoverageFailure_KeepsPreviouslyVisibleRows()
    {
        var harness = new Harness();
        var today = BarberCabinetFixtures.Today;
        var selected = today.AddDays(2);
        var todayBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000c0"),
            start: BarberCabinetFixtures.At(today, 10));
        var selectedBooking = Booking(
            BarberCabinetFixtures.BookingId,
            start: BarberCabinetFixtures.At(selected, 10));
        var laterBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000c1"),
            start: BarberCabinetFixtures.At(today.AddDays(20), 10));

        harness.Bookings.Page = (scope, cursor, _, _) => Task.FromResult(
            scope == "past"
                ? EmptyPage()
                : cursor is null
                    ? Page([todayBooking], "cursor-1")
                    : Page([selectedBooking, laterBooking]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();
        await harness.ViewModel.SelectDateCommand.ExecuteAsync(
            harness.ViewModel.DateOptions.Single(option => option.Date == selected));

        harness.Bookings.Page = (scope, cursor, _, _) =>
        {
            if (scope == "past")
            {
                return Task.FromResult(EmptyPage());
            }

            return cursor is null
                ? Task.FromResult(Page([todayBooking], "cursor-1"))
                : Task.FromException<PagedResponse<BarberBookingResponse>>(
                    new HttpRequestException("transient"));
        };

        await harness.ViewModel.AutoRefreshAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(selected, viewModel.SelectedDate);
        Assert.Equal(
            [selectedBooking.Id],
            viewModel.Items.Where(item => !item.IsGap).Select(item => item.Id));
        Assert.True(viewModel.ShowList);
        Assert.False(viewModel.ShowEmpty);
        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task SelectCalendarDate_CoverageFailure_ShowsErrorNotEmpty()
    {
        var harness = new Harness(upcomingRetry: QuietLoop(), pastRetry: QuietLoop());
        var today = BarberCabinetFixtures.Today;
        var selected = today.AddDays(50);
        var todayBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000c2"),
            start: BarberCabinetFixtures.At(today, 10));
        var stripCoverBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000c3"),
            start: BarberCabinetFixtures.At(today.AddDays(20), 10));

        harness.Bookings.Page = (scope, cursor, _, _) =>
        {
            if (scope == "past")
            {
                return Task.FromResult(EmptyPage());
            }

            return cursor is null
                ? Task.FromResult(Page([todayBooking], "cursor-1"))
                : cursor == "cursor-1"
                    ? Task.FromResult(Page([stripCoverBooking], "cursor-2"))
                    : Task.FromException<PagedResponse<BarberBookingResponse>>(
                        new HttpRequestException("transient"));
        };

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();

        await harness.ViewModel.SelectCalendarDateAsync(selected);

        var viewModel = harness.ViewModel;

        Assert.Equal(selected, viewModel.SelectedDate);
        Assert.Empty(viewModel.Items);
        Assert.False(viewModel.ShowEmpty);
        Assert.True(viewModel.ShowError);
        Assert.Equal("Нет связи с сервером. Проверьте подключение и повторите попытку.", viewModel.ErrorMessage);
        viewModel.Deactivate();
    }

    [Fact]
    public async Task SelectDate_WhileCoveragePageInFlight_LatestSelectionGetsCovered()
    {
        var harness = new Harness();
        var today = BarberCabinetFixtures.Today;
        var firstSelected = today.AddDays(40);
        var latestSelected = today.AddDays(60);
        var todayBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000c4"),
            start: BarberCabinetFixtures.At(today, 10));
        var afterStrip = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000c5"),
            start: BarberCabinetFixtures.At(today.AddDays(30), 10));
        var latestBooking = Booking(
            BarberCabinetFixtures.BookingId,
            start: BarberCabinetFixtures.At(latestSelected, 10));
        var page2Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var page2Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Bookings.Page = async (scope, cursor, _, _) =>
        {
            if (scope == "past")
            {
                return EmptyPage();
            }

            if (cursor is null)
            {
                return Page([todayBooking], "cursor-1");
            }

            if (cursor == "cursor-1")
            {
                page2Started.TrySetResult();
                await page2Gate.Task;

                return Page([afterStrip], "cursor-2");
            }

            return Page([latestBooking]);
        };

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);

        var activation = harness.ViewModel.ActivateAsync();

        await page2Started.Task;

        var firstSelection = harness.ViewModel.SelectCalendarDateAsync(firstSelected);
        var latestSelection = harness.ViewModel.SelectCalendarDateAsync(latestSelected);

        page2Gate.SetResult();

        await Task.WhenAll(activation, firstSelection, latestSelection);

        var viewModel = harness.ViewModel;

        Assert.Equal(latestSelected, viewModel.SelectedDate);
        Assert.False(viewModel.IsSelectingDate);
        Assert.False(viewModel.ShowFirstLoading);
        Assert.True(viewModel.ShowList);
        Assert.Equal(
            [latestBooking.Id],
            viewModel.Items.Where(item => !item.IsGap).Select(item => item.Id));
        Assert.Equal(3, viewModel.UpcomingPageCount);
    }

    [Fact]
    public async Task Initialize_WhileCoveragePageInFlight_DropsStalePage()
    {
        var harness = new Harness();
        var today = BarberCabinetFixtures.Today;
        var todayBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000c6"),
            start: BarberCabinetFixtures.At(today, 10));
        var staleBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000c7"),
            start: BarberCabinetFixtures.At(today.AddDays(20), 10));
        var page2Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var page2Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Bookings.Page = async (scope, cursor, _, _) =>
        {
            if (scope == "past")
            {
                return EmptyPage();
            }

            if (cursor is null)
            {
                return Page([todayBooking], "cursor-1");
            }

            if (cursor == "cursor-1")
            {
                page2Started.TrySetResult();
                await page2Gate.Task;

                return Page([staleBooking], "cursor-2");
            }

            return EmptyPage();
        };

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);

        var activation = harness.ViewModel.ActivateAsync();

        await page2Started.Task;

        var nextProfileId = Guid.Parse("9e100000-0000-4000-8000-000000000099");
        harness.ViewModel.Initialize(nextProfileId);

        page2Gate.SetResult();

        await activation;

        Assert.Equal(nextProfileId, harness.ViewModel.BarberProfileId);
        Assert.Equal(0, harness.ViewModel.UpcomingPageCount);
        Assert.Empty(harness.ViewModel.Items);
    }

    [Fact]
    public async Task Activate_ProfileSwitchDuringInFlightActivation_NewProfileLoads()
    {
        var harness = new Harness();
        var firstProfileId = BarberCabinetFixtures.BarberProfileId;
        var nextProfileId = Guid.Parse("9e100000-0000-4000-8000-000000000098");
        var oldBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000c8"),
            start: BarberCabinetFixtures.TodayAt(10));
        var newBooking = Booking(
            BarberCabinetFixtures.SecondBookingId,
            start: BarberCabinetFixtures.TodayAt(11));
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var upcomingCalls = 0;

        harness.Bookings.Page = async (scope, _, _, _) =>
        {
            if (scope == "past")
            {
                return EmptyPage();
            }

            upcomingCalls++;

            if (upcomingCalls == 1)
            {
                firstStarted.TrySetResult();
                await firstGate.Task;

                return Page([oldBooking]);
            }

            return Page([newBooking]);
        };

        harness.ViewModel.Initialize(firstProfileId);

        var oldActivation = harness.ViewModel.ActivateAsync();

        await firstStarted.Task;

        harness.ViewModel.Initialize(nextProfileId);
        var newActivation = harness.ViewModel.ActivateAsync();

        firstGate.SetResult();

        await Task.WhenAll(oldActivation, newActivation);

        var viewModel = harness.ViewModel;

        Assert.Equal(nextProfileId, viewModel.BarberProfileId);
        Assert.False(viewModel.IsActivating);
        Assert.False(viewModel.IsFirstLoading);
        Assert.Equal(
            [newBooking.Id],
            viewModel.Items.Where(item => !item.IsGap).Select(item => item.Id));
        Assert.DoesNotContain(viewModel.Items, item => item.Id == oldBooking.Id);
    }

    [Fact]
    public async Task RefreshAsync_WhileAutoRefreshInFlight_DoesNothing()
    {
        var harness = new Harness();
        var row = Booking(
            BarberCabinetFixtures.BookingId,
            start: BarberCabinetFixtures.TodayAt(10));
        var firstPageStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstPageGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdFirstPage = true;

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([row]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();

        harness.Bookings.Page = async (scope, _, _, _) =>
        {
            if (scope == "past")
            {
                return EmptyPage();
            }

            if (holdFirstPage)
            {
                holdFirstPage = false;
                firstPageStarted.TrySetResult();
                await firstPageGate.Task;
            }

            return Page([row]);
        };

        var autoRefresh = harness.ViewModel.AutoRefreshAsync();

        await firstPageStarted.Task;

        var requestsBefore = harness.Bookings.PageRequests.Count;

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(requestsBefore, harness.Bookings.PageRequests.Count);
        Assert.False(harness.ViewModel.IsRefreshing);

        firstPageGate.SetResult();
        await autoRefresh;
    }

    [Fact]
    public async Task AutoRefreshAsync_CursorChainUnchanged_KeepsLoadedTail()
    {
        var harness = new Harness();
        var today = BarberCabinetFixtures.Today;
        var todayBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000c9"),
            start: BarberCabinetFixtures.At(today, 10));
        var tomorrowBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000ca"),
            start: BarberCabinetFixtures.At(today.AddDays(1), 10));
        var laterBooking = Booking(
            Guid.Parse("9e100000-0000-4000-8000-0000000000cb"),
            start: BarberCabinetFixtures.At(today.AddDays(20), 10));

        harness.Bookings.Page = (scope, cursor, _, _) => Task.FromResult(
            scope == "past"
                ? EmptyPage()
                : cursor is null
                    ? Page([todayBooking, tomorrowBooking], "cursor-1")
                    : Page([laterBooking]));

        harness.ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        await harness.ViewModel.ActivateAsync();

        var tailRequestsBefore = harness.Bookings.PageRequests.Count(
            request => request.Scope == "upcoming" && request.Cursor is not null);

        await harness.ViewModel.AutoRefreshAsync();

        var tailRequestsAfter = harness.Bookings.PageRequests.Count(
            request => request.Scope == "upcoming" && request.Cursor is not null);

        Assert.Equal(tailRequestsBefore, tailRequestsAfter);
        Assert.Equal(2, harness.ViewModel.UpcomingPageCount);
    }

    private static BarberBookingResponse Booking(
        Guid id,
        BookingStatus status = BookingStatus.Confirmed,
        DateTimeOffset? start = null,
        string? barberNote = null)
    {
        var value = start ?? BarberCabinetFixtures.TodayAt(10);

        return BarberCabinetFixtures.Booking(
            id: id,
            status: status,
            startAt: value,
            endAt: value.AddHours(1),
            barberNote: barberNote);
    }

    private static PagedResponse<BarberBookingResponse> Page(
        IReadOnlyList<BarberBookingResponse> items,
        string? nextCursor = null) =>
        new(items, nextCursor);

    private static PagedResponse<BarberBookingResponse> EmptyPage() => new([], null);

    private static DateOnly DeviceToday(DateTimeOffset moment) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, TimeZoneInfo.Local).DateTime);

    private static AutoRetryLoop QuietLoop() =>
        new(
            static (_, cancellationToken) =>
                BarberCabinetRetry.WaitForCancellationAsync(cancellationToken),
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Собранный раздел: подменённый клиент записей и часы.
    /// </summary>
    private sealed class Harness
    {
        public Harness(AutoRetryLoop? upcomingRetry = null, AutoRetryLoop? pastRetry = null) =>
            ViewModel = new BarberBookingsViewModel(
                Bookings,
                Time,
                upcomingRetry,
                pastRetry);

        public FakeBarberBookingsApi Bookings { get; } = new();

        public MutableTimeProvider Time { get; } = new(BarberCabinetFixtures.Now);

        public BarberBookingsViewModel ViewModel { get; }

        /// <summary>
        /// Готовит раздел с одной сегодняшней записью в «Ближайших».
        /// </summary>
        /// <param name="status">Статус записи.</param>
        /// <returns>Строка списка.</returns>
        public async Task<BarberBookingItem> LoadSingleUpcomingAsync(
            BookingStatus status = BookingStatus.Confirmed)
        {
            var row = Booking(
                BarberCabinetFixtures.BookingId,
                status,
                BarberCabinetFixtures.TodayAt(10));

            Bookings.Page = (scope, _, _, _) => Task.FromResult(
                scope == "past" ? EmptyPage() : Page([row]));

            ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
            await ViewModel.ActivateAsync();

            return ViewModel.Items.First(item => !item.IsGap);
        }
    }
}
