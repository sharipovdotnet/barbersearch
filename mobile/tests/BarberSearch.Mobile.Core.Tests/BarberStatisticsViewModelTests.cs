using System.Net;
using BarberSearch.Contracts.BarberStatistics;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Barber;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки экрана «Статистика» мастера: период, пресеты и свои даты, сравнение,
/// состояния первого чтения и обновления, ошибки <c>401</c>/<c>403</c>/<c>400</c>/<c>429</c>,
/// автоповтор, пустой период и раскладка ответа по секциям.
/// </summary>
/// <remarks>
/// <para>
/// Часы фиксированы и переопределяют не только <see cref="TimeProvider.GetUtcNow"/>, но и
/// <see cref="TimeProvider.GetLocalNow"/>: период по умолчанию считается по местному дню
/// устройства, а общий <c>FixedTimeProvider</c> кабинета умеет только UTC. Местное «сейчас»
/// — 00:30 15 ноября в поясе +05, поэтому UTC-дата ещё 14 ноября: тест видит, что окно
/// строится по местному календарю, а не по UTC.
/// </para>
/// <para>
/// Фейковый API записывает период и режим сравнения каждого запроса, а ответ собирается
/// тем же <c>from</c>/<c>to</c>, что пришли: так проверяется, что экран просит ровно тот
/// период, который показывает. Паузы автоповтора приходят делегатом, поэтому тесты
/// не спят.
/// </para>
/// </remarks>
public sealed class BarberStatisticsViewModelTests
{
    /// <summary>
    /// Локальное «сейчас» теста: 00:30 15 ноября 2026 в поясе +05.
    /// </summary>
    private static readonly DateTimeOffset LocalNow =
        new(2026, 11, 15, 0, 30, 0, TimeSpan.FromHours(5));

    /// <summary>
    /// Профиль мастера для инициализации экрана.
    /// </summary>
    private static readonly Guid BarberProfileId =
        Guid.Parse("9e100000-0000-4000-8000-000000000001");

    /// <summary>
    /// Пояс салона в ответах: IANA, как в контракте.
    /// </summary>
    private const string SalonTimeZone = "Asia/Yekaterinburg";

    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    private const string PeriodErrorText = "Проверьте период: максимум — 366 дней.";

    [Fact]
    public async Task ActivateAsync_DefaultPeriod_Loads30DaysAndCompare()
    {
        var harness = new Harness();

        harness.Api.Get = (from, toDate, _, _) => Task.FromResult(Sample(from, toDate));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;
        var request = Assert.Single(harness.Api.Requests);

        // Местный день — 15 ноября, хотя UTC ещё 14-е: окно строится по устройству.
        Assert.Equal(new DateOnly(2026, 10, 17), request.From);
        Assert.Equal(new DateOnly(2026, 11, 15), request.ToDate);
        Assert.True(request.Compare);

        Assert.True(viewModel.Compare);
        Assert.Equal(30, viewModel.SelectedPresetDays);
        Assert.Equal(new DateTime(2026, 10, 17), viewModel.FromDate);
        Assert.Equal(new DateTime(2026, 11, 15), viewModel.ToDate);
        Assert.Equal("17 октября — 15 ноября 2026", viewModel.PeriodLabel);
        Assert.True(viewModel.IsReady);
        Assert.False(viewModel.IsFirstLoading);
        Assert.False(viewModel.IsRefreshing);
        Assert.NotNull(viewModel.UpdatedAtText);
    }

    [Fact]
    public async Task SelectPresetAsync_7Days_RequestsWindowAndReloads()
    {
        var harness = new Harness();
        var visits = 0;

        harness.Api.Get = (from, toDate, _, _) => Task.FromResult(Sample(from, toDate, visits++));

        await harness.ViewModel.ActivateAsync();
        await harness.ViewModel.SelectPresetAsync(7);

        var viewModel = harness.ViewModel;

        Assert.Equal(2, harness.Api.Requests.Count);
        Assert.Equal(new DateOnly(2026, 11, 9), harness.Api.Requests[1].From);
        Assert.Equal(new DateOnly(2026, 11, 15), harness.Api.Requests[1].ToDate);
        Assert.True(harness.Api.Requests[1].Compare);
        Assert.Equal(7, viewModel.SelectedPresetDays);
        Assert.Equal("9–15 ноября 2026", viewModel.PeriodLabel);
        Assert.Equal("1", viewModel.VisitsValue);
        Assert.True(viewModel.IsReady);
        Assert.False(viewModel.IsFirstLoading);
    }

    [Fact]
    public async Task ApplyCustomPeriodAsync_FromAfterTo_ShowsErrorAndDoesNotCallApi()
    {
        var harness = new Harness();

        harness.Api.Get = (from, toDate, _, _) =>
            Task.FromResult(Sample(from, toDate, visits: 47));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        viewModel.FromDate = new DateTime(2026, 11, 20);
        viewModel.ToDate = new DateTime(2026, 11, 10);

        await viewModel.ApplyCustomPeriodAsync();

        Assert.Equal(PeriodErrorText, viewModel.CustomPeriodError);

        // Запрос не уходит, прежние данные остаются на экране.
        Assert.Single(harness.Api.Requests);
        Assert.True(viewModel.IsReady);
        Assert.Equal("47", viewModel.VisitsValue);
        Assert.Equal(30, viewModel.SelectedPresetDays);
    }

    [Fact]
    public async Task ApplyCustomPeriodAsync_MoreThan366Days_ShowsError()
    {
        var harness = new Harness();

        harness.Api.Get = (from, toDate, _, _) => Task.FromResult(Sample(from, toDate));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        viewModel.FromDate = new DateTime(2025, 1, 1);
        viewModel.ToDate = new DateTime(2026, 11, 1);

        await viewModel.ApplyCustomPeriodAsync();

        Assert.Equal(PeriodErrorText, viewModel.CustomPeriodError);
        Assert.Single(harness.Api.Requests);
        Assert.True(viewModel.IsReady);
    }

    [Fact]
    public async Task ApplyCustomPeriodAsync_ValidDates_RequestsPeriodAndClearsPreset()
    {
        var harness = new Harness();

        harness.Api.Get = (from, toDate, _, _) => Task.FromResult(Sample(from, toDate, visits: 3));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        viewModel.FromDate = new DateTime(2026, 1, 1);
        viewModel.ToDate = new DateTime(2026, 1, 31);

        await viewModel.ApplyCustomPeriodAsync();

        Assert.Null(viewModel.SelectedPresetDays);
        Assert.Null(viewModel.CustomPeriodError);
        Assert.Equal(2, harness.Api.Requests.Count);
        Assert.Equal(new DateOnly(2026, 1, 1), harness.Api.Requests[1].From);
        Assert.Equal(new DateOnly(2026, 1, 31), harness.Api.Requests[1].ToDate);
        Assert.Equal("1–31 января 2026", viewModel.PeriodLabel);
        Assert.True(viewModel.IsReady);
    }

    [Fact]
    public async Task SetCompareAsync_False_ReloadsWithoutPrevious()
    {
        var harness = new Harness();

        harness.Api.Get = (from, toDate, compare, _) => Task.FromResult(Sample(
            from,
            toDate,
            visits: 47,
            turnover: 58400m,
            averageCheck: 1242.55m,
            noShow: new BarberStatisticsNoShowResponse(3, 50, 0.06m),
            previous: compare ? Previous() : null));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.NotNull(viewModel.VisitsDelta);

        await viewModel.SetCompareAsync(false);

        Assert.False(viewModel.Compare);
        Assert.False(harness.Api.Requests[1].Compare);
        Assert.Null(viewModel.VisitsDelta);
        Assert.Null(viewModel.TurnoverDelta);
        Assert.Null(viewModel.AverageCheckDelta);
        Assert.Null(viewModel.NoShowDelta);
        Assert.Equal(30, viewModel.SelectedPresetDays);
        Assert.True(viewModel.IsReady);
    }

    [Fact]
    public async Task ActivateAsync_TransportFailure_ShowsReasonAndAutoRetries()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(BarberCabinetRetry.Gated(gate.Task));
        var calls = 0;

        harness.Api.Get = (from, toDate, _, _) =>
        {
            calls++;

            return calls == 1
                ? Task.FromException<BarberStatisticsResponse>(new HttpRequestException("offline"))
                : Task.FromResult(Sample(from, toDate, visits: 47));
        };

        harness.ViewModel.StartAutoRetry();

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.False(viewModel.IsReady);
        Assert.True(viewModel.IsAutoRetrying);
        Assert.True(viewModel.AutoRetry.IsRunning);

        gate.SetResult();

        await viewModel.AutoRetryCompletion;

        Assert.Equal(2, calls);
        Assert.True(viewModel.IsReady);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task ActivateAsync_RateLimited_ShowsReasonAndAutoRetries()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(BarberCabinetRetry.Gated(gate.Task));

        harness.Api.Get = (_, _, _, _) => Task.FromException<BarberStatisticsResponse>(
            BarberCabinetApiError.Create(HttpStatusCode.TooManyRequests));

        harness.ViewModel.StartAutoRetry();

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(
            "Слишком много запросов. Подождите минуту и повторите.",
            viewModel.ErrorMessage);
        Assert.True(viewModel.IsAutoRetrying);

        viewModel.StopAutoRetry();

        Assert.False(viewModel.IsAutoRetrying);
        Assert.False(viewModel.AutoRetry.IsRunning);
    }

    [Fact]
    public async Task ActivateAsync_Unauthorized_ClearsSessionAndRequiresSignIn()
    {
        var harness = new Harness();

        harness.Store.Tokens = new StoredTokens("access-1", "refresh-1");
        await harness.Session.EnsureLoadedAsync();

        harness.Api.Get = (_, _, _, _) => Task.FromException<BarberStatisticsResponse>(
            BarberCabinetApiError.Create(HttpStatusCode.Unauthorized));

        harness.ViewModel.StartAutoRetry();

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsSignInRequired);
        Assert.False(viewModel.IsReady);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);

        // 401 — окончательный ответ: цикл не запускается.
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Equal(0, viewModel.AutoRetry.Attempts);
    }

    [Fact]
    public async Task ActivateAsync_Forbidden_ShowsForbiddenWithoutRetry()
    {
        var harness = new Harness();

        harness.Api.Get = (_, _, _, _) => Task.FromException<BarberStatisticsResponse>(
            BarberCabinetApiError.Create(HttpStatusCode.Forbidden));

        harness.ViewModel.StartAutoRetry();

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsForbidden);
        Assert.False(viewModel.IsReady);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Equal(0, viewModel.AutoRetry.Attempts);
    }

    [Fact]
    public async Task ActivateAsync_PeriodRejected_ShowsPeriodErrorWithoutRetry()
    {
        var harness = new Harness();

        harness.Api.Get = (_, _, _, _) => Task.FromException<BarberStatisticsResponse>(
            BarberCabinetApiError.Create(HttpStatusCode.BadRequest, "barber.statistics.period"));

        harness.ViewModel.StartAutoRetry();

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(PeriodErrorText, viewModel.CustomPeriodError);
        Assert.Equal(PeriodErrorText, viewModel.ErrorMessage);
        Assert.False(viewModel.IsReady);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Equal(0, viewModel.AutoRetry.Attempts);
    }

    [Fact]
    public async Task RefreshAsync_Failure_KeepsDataAndShowsRefreshError()
    {
        var harness = new Harness();

        harness.Api.Get = (from, toDate, _, _) =>
            Task.FromResult(Sample(from, toDate, visits: 47, turnover: 58400m));

        await harness.ViewModel.ActivateAsync();

        harness.Api.Get = (_, _, _, _) =>
            Task.FromException<BarberStatisticsResponse>(new HttpRequestException("offline"));

        var viewModel = harness.ViewModel;

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("47", viewModel.VisitsValue);
        Assert.Equal(NetworkText, viewModel.RefreshError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.True(viewModel.IsReady);
        Assert.False(viewModel.IsRefreshing);
        Assert.True(viewModel.HasData);

        // Обновление свайпом не запускает фоновый цикл: жест человека — уже повтор.
        Assert.False(viewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task ActivateAsync_QuietReloadFailure_KeepsDataAndShowsRefreshError()
    {
        var harness = new Harness();
        var calls = 0;

        harness.Api.Get = (from, toDate, _, _) =>
        {
            calls++;

            return calls == 1
                ? Task.FromResult(Sample(from, toDate, visits: 47))
                : Task.FromException<BarberStatisticsResponse>(new HttpRequestException("offline"));
        };

        harness.ViewModel.StartAutoRetry();

        await harness.ViewModel.ActivateAsync();
        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal("47", viewModel.VisitsValue);
        Assert.Equal(NetworkText, viewModel.RefreshError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.True(viewModel.IsReady);
    }

    [Fact]
    public async Task ActivateAsync_EmptyPeriod_ShowsEmpty()
    {
        var harness = new Harness();

        harness.Api.Get = (from, toDate, _, _) => Task.FromResult(Sample(from, toDate));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsReady);
        Assert.True(viewModel.ShowEmpty);
        Assert.False(viewModel.ShowFirstRun);
        Assert.False(viewModel.HasData);
        Assert.False(viewModel.HasAttention);

        // Секции периода не дублируют пустую карточку нулевыми блоками.
        Assert.False(viewModel.HasClients);
        Assert.False(viewModel.HasServices);
        Assert.False(viewModel.HasWeekdays);
        Assert.False(viewModel.HasSalons);
    }

    [Fact]
    public async Task ActivateAsync_NoVisitsButBookings_ShowsFirstRun()
    {
        var harness = new Harness();

        harness.Api.Get = (from, toDate, _, _) =>
            Task.FromResult(Sample(from, toDate, bookingsCreated: 5));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsReady);
        Assert.False(viewModel.ShowEmpty);
        Assert.True(viewModel.ShowFirstRun);
        Assert.True(viewModel.HasData);
        Assert.Equal("0", viewModel.VisitsValue);

        // Записи есть, поэтому секции периода показываются с честными нулями.
        Assert.True(viewModel.HasClients);
        Assert.True(viewModel.HasWeekdays);

        // Средний чек без визитов — прочерк, а не ноль.
        Assert.Equal("—", viewModel.AverageCheckValue);
    }

    [Fact]
    public async Task ActivateAsync_Attention_ExposesTextAndOldest()
    {
        var harness = new Harness();

        harness.Api.Get = (from, toDate, _, _) => Task.FromResult(Sample(
            from,
            toDate,
            visits: 47,
            attention: new BarberStatisticsAttentionResponse(
                3,
                new DateTimeOffset(2026, 11, 27, 14, 0, 0, TimeSpan.FromHours(5)))));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.HasAttention);
        Assert.Equal("3 визита не закрыты", viewModel.AttentionText);
        Assert.Equal("27 ноября 2026, 14:00", viewModel.AttentionOldestText);
    }

    [Fact]
    public async Task ActivateAsync_MapsTilesClientsServicesWeekdaysQualitySalons()
    {
        var harness = new Harness();

        harness.Api.Get = (_, _, _, _) => Task.FromResult(FullResponse());

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsReady);
        Assert.True(viewModel.HasData);
        Assert.False(viewModel.ShowEmpty);
        Assert.False(viewModel.ShowFirstRun);
        Assert.Equal("1–30 ноября 2026", viewModel.PeriodLabel);
        Assert.Equal("Обновлено в 09:15", viewModel.UpdatedAtText);

        // Плитки: значения и дельты к прошлому периоду.
        Assert.Equal("47", viewModel.VisitsValue);
        Assert.Equal("+11,9 %", viewModel.VisitsDelta);
        Assert.Equal("58\u00A0400\u00A0₽", viewModel.TurnoverValue);
        Assert.Equal("+8,1 %", viewModel.TurnoverDelta);
        Assert.Equal("1\u00A0242,55\u00A0₽", viewModel.AverageCheckValue);
        Assert.Equal("−3,4 %", viewModel.AverageCheckDelta);
        Assert.Equal("3 · 6 %", viewModel.NoShowValue);
        Assert.Equal("−4,6 п.п.", viewModel.NoShowDelta);
        Assert.Equal("Создано 52 · завершено 47", viewModel.SummaryText);

        // Клиенты: повторные показываются с долей.
        Assert.True(viewModel.HasClients);
        Assert.Equal(["С визитом", "Новые", "Повторные", "Без аккаунта"],
            viewModel.ClientRows.Select(row => row.Label));
        Assert.Equal(["41", "15", "26 (63 %)", "9"],
            viewModel.ClientRows.Select(row => row.Value));

        // Услуги: топ и строка «Остальные».
        Assert.True(viewModel.HasServices);
        Assert.Equal(2, viewModel.ServiceRows.Count);
        Assert.Equal("Стрижка", viewModel.ServiceRows[0].Name);
        Assert.Equal("21 визит · 26\u00A0000\u00A0₽", viewModel.ServiceRows[0].Meta);
        Assert.Equal("Борода", viewModel.ServiceRows[1].Name);
        Assert.Equal("14 визитов · 18\u00A0200\u00A0₽", viewModel.ServiceRows[1].Meta);
        Assert.Equal("26 визитов · 32\u00A0400\u00A0₽", viewModel.OtherServicesText);

        // Ритм: семь дней, полоса — доля от лучшего дня, лучший день подписан.
        Assert.True(viewModel.HasWeekdays);
        Assert.Equal(7, viewModel.WeekdayRows.Count);
        Assert.Equal("пн", viewModel.WeekdayRows[0].Label);
        Assert.Equal("1,6", viewModel.WeekdayRows[0].AverageText);
        Assert.Equal(1d, viewModel.WeekdayRows[0].Progress);
        Assert.Equal("вт", viewModel.WeekdayRows[1].Label);
        Assert.Equal("0,8", viewModel.WeekdayRows[1].AverageText);
        Assert.Equal(0.5d, viewModel.WeekdayRows[1].Progress);
        Assert.Equal("0", viewModel.WeekdayRows[2].AverageText);
        Assert.Equal(0d, viewModel.WeekdayRows[2].Progress);
        Assert.Equal("—", viewModel.WeekdayRows[3].AverageText);
        Assert.Equal(0d, viewModel.WeekdayRows[3].Progress);
        Assert.Equal("Лучший день — понедельник", viewModel.BestWeekdayText);
        Assert.Equal("Часовой пояс: Asia/Yekaterinburg", viewModel.TimeZoneText);

        // Репутация: снимок профиля, новые отзывы и модерация — разные строки.
        Assert.True(viewModel.HasReviews);
        Assert.Equal("4,8", viewModel.RatingText);
        Assert.Equal("26 отзывов", viewModel.ReviewsText);
        Assert.Equal("4", viewModel.NewReviewsText);
        Assert.Equal("1", viewModel.PendingReviewsText);

        // Салоны: блок нужен только при двух и больше.
        Assert.True(viewModel.HasSalons);
        Assert.Equal(2, viewModel.SalonRows.Count);
        Assert.Equal("Барбершоп на Ленина", viewModel.SalonRows[0].Name);
        Assert.Equal("47 визитов · 58\u00A0400\u00A0₽", viewModel.SalonRows[0].Meta);
        Assert.Equal("Барбершоп на Пушкина", viewModel.SalonRows[1].Name);
        Assert.Equal("7 визитов · 8\u00A0400\u00A0₽", viewModel.SalonRows[1].Meta);
    }

    [Fact]
    public async Task SelectPresetAsync_WhilePreviousLoadInFlight_DoesNotApplyStaleResponse()
    {
        var harness = new Harness();
        var firstLoad = new TaskCompletionSource<BarberStatisticsResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        harness.Api.Get = (from, toDate, _, _) =>
        {
            calls++;

            return calls == 1
                ? firstLoad.Task
                : Task.FromResult(Sample(from, toDate, visits: 7));
        };

        var stale = harness.ViewModel.ActivateAsync();

        await harness.ViewModel.SelectPresetAsync(7);

        // Ответ прошлого периода приходит позже и не имеет права попасть на экран.
        firstLoad.SetResult(Sample(
            new DateOnly(2026, 10, 17),
            new DateOnly(2026, 11, 15),
            visits: 99));

        await stale;

        var viewModel = harness.ViewModel;

        Assert.Equal("7", viewModel.VisitsValue);
        Assert.Equal("9–15 ноября 2026", viewModel.PeriodLabel);
        Assert.Equal(7, viewModel.SelectedPresetDays);
        Assert.False(viewModel.IsFirstLoading);
    }

    [Fact]
    public void BarberProfileId_BeforeAndAfterInitialize_ReflectsProfile()
    {
        using var viewModel = new BarberStatisticsViewModel(
            new FakeBarberStatisticsApi(),
            new TokenSession(new FakeTokenStore()),
            new FixedLocalTimeProvider(LocalNow));

        Assert.Null(viewModel.BarberProfileId);

        viewModel.Initialize(BarberProfileId);

        Assert.Equal(BarberProfileId, viewModel.BarberProfileId);
    }

    [Fact]
    public async Task ActivateAsync_RetryableFailure_StartsAutoRetryWithoutStartAutoRetry()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(BarberCabinetRetry.Gated(gate.Task));

        harness.Api.Get = (_, _, _, _) => Task.FromException<BarberStatisticsResponse>(
            new HttpRequestException("offline"));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsAutoRetrying);
        Assert.True(viewModel.AutoRetry.IsRunning);

        // Скрытие раздела гасит цикл, не дожидаясь следующей попытки.
        viewModel.Deactivate();

        Assert.False(viewModel.IsAutoRetrying);
        Assert.False(viewModel.AutoRetry.IsRunning);
    }

    [Fact]
    public async Task Deactivate_WithRetryRunning_StopsLoopAndKeepsLoadedData()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(BarberCabinetRetry.Gated(gate.Task));
        var calls = 0;

        harness.Api.Get = (from, toDate, _, _) =>
        {
            calls++;

            return calls == 1
                ? Task.FromResult(Sample(from, toDate, visits: 47))
                : Task.FromException<BarberStatisticsResponse>(new HttpRequestException("offline"));
        };

        await harness.ViewModel.ActivateAsync();
        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsAutoRetrying);
        Assert.Equal("47", viewModel.VisitsValue);

        viewModel.Deactivate();

        Assert.False(viewModel.IsAutoRetrying);
        Assert.False(viewModel.AutoRetry.IsRunning);
        Assert.True(viewModel.IsReady);
        Assert.True(viewModel.HasData);
        Assert.Equal("47", viewModel.VisitsValue);
        Assert.Equal(NetworkText, viewModel.RefreshError);
    }

    /// <summary>
    /// Завершённый ответ обзора за прошлый период для проверки дельт.
    /// </summary>
    /// <returns>Значения прошлого периода.</returns>
    private static BarberStatisticsOverviewValuesResponse Previous() => new(
        42,
        54000m,
        1285.71m,
        46,
        4,
        new BarberStatisticsNoShowResponse(5, 47, 0.106m));

    /// <summary>
    /// Собирает ответ API из периода запроса и нужных секций: остальное — честные нули.
    /// </summary>
    /// <param name="from">Первый день периода.</param>
    /// <param name="toDate">Последний день периода.</param>
    /// <param name="visits">Завершённые визиты.</param>
    /// <param name="turnover">Оборот.</param>
    /// <param name="averageCheck">Средний чек; <c>null</c> — визитов не было.</param>
    /// <param name="bookingsCreated">Созданные записи.</param>
    /// <param name="cancellations">Отмены.</param>
    /// <param name="noShow">Неявки.</param>
    /// <param name="previous">Значения прошлого периода; <c>null</c> — сравнение выключено.</param>
    /// <param name="clients">Клиенты; <c>null</c> — пустая база.</param>
    /// <param name="services">Услуги; <c>null</c> — без строк.</param>
    /// <param name="salons">Салоны; <c>null</c> — пусто.</param>
    /// <param name="quality">Репутация; <c>null</c> — без отзывов.</param>
    /// <param name="attention">Незакрытые визиты; <c>null</c> — нет.</param>
    /// <param name="weekdays">Дни недели; <c>null</c> — семь нулевых дней.</param>
    /// <returns>Ответ статистики.</returns>
    private static BarberStatisticsResponse Sample(
        DateOnly from,
        DateOnly toDate,
        int visits = 0,
        decimal turnover = 0m,
        decimal? averageCheck = null,
        int bookingsCreated = 0,
        int cancellations = 0,
        BarberStatisticsNoShowResponse? noShow = null,
        BarberStatisticsOverviewValuesResponse? previous = null,
        BarberStatisticsClientsResponse? clients = null,
        BarberStatisticsServicesResponse? services = null,
        IReadOnlyList<BarberStatisticsSalonRowResponse>? salons = null,
        BarberStatisticsQualityResponse? quality = null,
        BarberStatisticsAttentionResponse? attention = null,
        IReadOnlyList<BarberStatisticsWeekdayResponse>? weekdays = null)
    {
        var days = toDate.DayNumber - from.DayNumber + 1;

        return new BarberStatisticsResponse(
            new BarberStatisticsPeriodResponse(
                from,
                toDate,
                days,
                SalonTimeZone,
                previous is null
                    ? null
                    : new BarberStatisticsPeriodRangeResponse(
                        from.AddDays(-days),
                        from.AddDays(-1))),
            new DateTimeOffset(2026, 12, 1, 9, 15, 0, TimeSpan.FromHours(5)),
            "RUB",
            new BarberStatisticsOverviewResponse(
                visits,
                turnover,
                averageCheck,
                bookingsCreated,
                cancellations,
                noShow ?? new BarberStatisticsNoShowResponse(0, visits, null),
                previous),
            new BarberStatisticsSeriesResponse("day", []),
            weekdays ?? EmptyWeekdays(),
            clients ?? new BarberStatisticsClientsResponse(0, 0, 0, 0, null, null),
            services ?? new BarberStatisticsServicesResponse([], null),
            salons ?? [],
            quality ?? new BarberStatisticsQualityResponse(null, 0, 0, 0),
            attention ?? new BarberStatisticsAttentionResponse(0, null));
    }

    /// <summary>
    /// Семь дней недели без визитов: так выглядит пустой период.
    /// </summary>
    /// <returns>Дни по ISO от понедельника.</returns>
    private static BarberStatisticsWeekdayResponse[] EmptyWeekdays() =>
        Enumerable
            .Range(1, 7)
            .Select(weekday => new BarberStatisticsWeekdayResponse(weekday, 0, 4, null))
            .ToArray();

    /// <summary>
    /// Полный ответ из макета §4.2: плитки, клиенты, услуги, ритм, отзывы и два салона.
    /// </summary>
    /// <returns>Ответ для проверки раскладки по секциям.</returns>
    private static BarberStatisticsResponse FullResponse() => Sample(
        new DateOnly(2026, 11, 1),
        new DateOnly(2026, 11, 30),
        visits: 47,
        turnover: 58400m,
        averageCheck: 1242.55m,
        bookingsCreated: 52,
        cancellations: 2,
        noShow: new BarberStatisticsNoShowResponse(3, 50, 0.06m),
        previous: Previous(),
        clients: new BarberStatisticsClientsResponse(
            41,
            15,
            26,
            9,
            0.634m,
            new BarberStatisticsClientsValuesResponse(38, 12, 26, 7, 0.684m)),
        services: new BarberStatisticsServicesResponse(
        [
            new BarberStatisticsServiceRowResponse(
                Guid.Parse("9e100000-0000-4000-8000-000000000101"),
                "Стрижка",
                21,
                26000m),
            new BarberStatisticsServiceRowResponse(
                Guid.Parse("9e100000-0000-4000-8000-000000000102"),
                "Борода",
                14,
                18200m),
        ],
        new BarberStatisticsServiceOtherResponse(26, 32400m)),
        salons:
        [
            new BarberStatisticsSalonRowResponse(
                Guid.Parse("9e100000-0000-4000-8000-000000000201"),
                "Барбершоп на Ленина",
                47,
                58400m),
            new BarberStatisticsSalonRowResponse(
                Guid.Parse("9e100000-0000-4000-8000-000000000202"),
                "Барбершоп на Пушкина",
                7,
                8400m),
        ],
        quality: new BarberStatisticsQualityResponse(4.8m, 26, 4, 1),
        attention: new BarberStatisticsAttentionResponse(
            3,
            new DateTimeOffset(2026, 11, 27, 14, 0, 0, TimeSpan.FromHours(5))),
        weekdays:
        [
            new BarberStatisticsWeekdayResponse(1, 8, 5, 1.6m),
            new BarberStatisticsWeekdayResponse(2, 4, 5, 0.8m),
            new BarberStatisticsWeekdayResponse(3, 0, 4, 0m),
            new BarberStatisticsWeekdayResponse(4, 0, 4, null),
            new BarberStatisticsWeekdayResponse(5, 0, 4, null),
            new BarberStatisticsWeekdayResponse(6, 0, 4, null),
            new BarberStatisticsWeekdayResponse(7, 0, 4, null),
        ]);

    /// <summary>
    /// Собранный экран: подменённый API, сессия над фейковым хранилищем и местные часы.
    /// </summary>
    private sealed class Harness
    {
        public Harness(AutoRetryLoop? autoRetry = null)
        {
            Session = new TokenSession(Store);

            ViewModel = new BarberStatisticsViewModel(
                Api,
                Session,
                new FixedLocalTimeProvider(LocalNow),
                autoRetry);

            ViewModel.Initialize(BarberProfileId);
        }

        public FakeBarberStatisticsApi Api { get; } = new();

        public FakeTokenStore Store { get; } = new();

        public TokenSession Session { get; }

        public BarberStatisticsViewModel ViewModel { get; }
    }

    /// <summary>
    /// Подменённый клиент статистики: запоминает период каждого чтения.
    /// </summary>
    private sealed class FakeBarberStatisticsApi : IBarberStatisticsApi
    {
        public Func<DateOnly, DateOnly, bool, CancellationToken, Task<BarberStatisticsResponse>> Get
        {
            get;
            set;
        } = static (_, _, _, _) => Task.FromException<BarberStatisticsResponse>(
            new InvalidOperationException("Чтение статистики не настроено."));

        public List<StatisticsRequest> Requests { get; } = [];

        public async Task<BarberStatisticsResponse> GetAsync(
            DateOnly from,
            DateOnly toDate,
            bool compare,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(new StatisticsRequest(from, toDate, compare));

            return await Get(from, toDate, compare, cancellationToken);
        }
    }

    /// <summary>
    /// Параметры чтения: период и режим сравнения, чтобы проверять, что ушло на сервер.
    /// </summary>
    /// <param name="From">Первый день периода.</param>
    /// <param name="ToDate">Последний день периода.</param>
    /// <param name="Compare">Считался ли прошлый период.</param>
    private sealed record StatisticsRequest(DateOnly From, DateOnly ToDate, bool Compare);

    /// <summary>
    /// Часы теста: местное «сейчас» фиксировано, поэтому период не зависит от пояса CI.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Общий <c>FixedTimeProvider</c> кабинета переопределяет только UTC. Пресет статистики
    /// считается от местного дня, поэтому здесь переопределён и <see cref="TimeProvider.LocalTimeZone"/>:
    /// <see cref="TimeProvider.GetLocalNow"/> не виртуальный и собирается из пары «UTC + пояс»,
    /// а без фиксированного пояса «последние 30 дней» зависели бы от часового пояса машины.
    /// </para>
    /// <para>
    /// Пояс — ровно +05 без перехода на летнее время: тесту нужна не история зоны, а
    /// стабильное смещение, при котором UTC-дата ещё 14 ноября, а местная уже 15-е.
    /// </para>
    /// </remarks>
    private sealed class FixedLocalTimeProvider : TimeProvider
    {
        /// <summary>
        /// Пояс +05 без перехода: местное «сейчас» теста всегда на пять часов впереди UTC.
        /// </summary>
        private static readonly TimeZoneInfo FixedZone = TimeZoneInfo.CreateCustomTimeZone(
            "Test/Fixed+05",
            TimeSpan.FromHours(5),
            "Test +05",
            "Test +05");

        private readonly DateTimeOffset _utcNow;

        public FixedLocalTimeProvider(DateTimeOffset localNow) => _utcNow = localNow.ToUniversalTime();

        public override TimeZoneInfo LocalTimeZone => FixedZone;

        public override DateTimeOffset GetUtcNow() => _utcNow;
    }
}
