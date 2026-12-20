using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.ViewModels.Admin;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки очереди обращений в поддержку: четыре фильтра, курсор, догрузка, отказ в
/// доступе, автоповтор чтения и тихое обновление по таймеру страницы.
/// </summary>
/// <remarks>
/// Список — курсорная страница без общего числа; фильтр повторяет значения API. Смена фильтра
/// начинает другую выборку, поэтому проверяется, что запоздавший ответ прошлого фильтра не
/// попадает в список. Ответы, закрытие и переоткрытие живут в карточке и здесь не проверяются.
/// </remarks>
public sealed class AdminSupportRequestsViewModelTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    [Fact]
    public async Task InitializeAsync_FirstPage_ShowsSpinnerThenLoadsRowsAndCursor()
    {
        var harness = new Harness();
        var pending = new TaskCompletionSource<PagedResponse<AdminSupportRequestSummaryResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Api.GetPage = (_, _, _) => pending.Task;

        var first = harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsFirstLoading);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.ShowList);
        Assert.False(harness.ViewModel.ShowEmptyState);

        pending.SetResult(Page(
            [
                RequestOf(),
                RequestOf(customerName: "Пётр Петров", status: SupportRequestStatus.AwaitingCustomer),
            ],
            "cursor-1"));

        await first;

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.IsFirstLoading);
        Assert.True(viewModel.IsAwaitingFilter);
        Assert.False(viewModel.IsWaitingFilter);
        Assert.False(viewModel.IsClosedFilter);
        Assert.False(viewModel.IsAllFilter);
        Assert.Equal(AdminSupportFilter.Awaiting, viewModel.Filter);
        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.ShowList);
        Assert.False(viewModel.ShowEmptyState);
        Assert.Equal(2, viewModel.Items.Count);
        Assert.True(viewModel.CanLoadMore);
        Assert.True(viewModel.HasUpdatedAt);
        Assert.Contains("Обновлено в ", viewModel.UpdatedAtText, StringComparison.Ordinal);
        Assert.Equal("Сначала старые", viewModel.SortHint);

        var firstItem = viewModel.Items[0];

        Assert.Equal("Ева Клиентова", firstItem.CustomerName);
        Assert.Equal("eva@example.com", firstItem.CustomerEmail);
        Assert.Equal("Клиент: Не могу отменить запись", firstItem.PreviewText);
        Assert.Equal("ждёт 3 дня", firstItem.TimeText);

        // Первая страница запрашивается без курсора, с фильтром очереди и размером 20.
        Assert.Equal(AdminSupportFilter.Awaiting, Assert.Single(harness.Api.Filters));
        Assert.Null(Assert.Single(harness.Api.Cursors));
        Assert.Equal(AdminSupportRequestsViewModel.PageSize, Assert.Single(harness.Api.PageSizes));
    }

    [Fact]
    public async Task InitializeAsync_SecondAppearance_ReplacesRowsSilently()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromResult(Page([RequestOf(customerName: "Старый")], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        var pending = new TaskCompletionSource<PagedResponse<AdminSupportRequestSummaryResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.GetPage = (_, _, _) => pending.Task;

        var second = harness.ViewModel.InitializeAsync();

        // Возврат из карточки — это обновление: индикатор не показывается, строки остаются
        // на экране до ответа.
        Assert.False(harness.ViewModel.IsFirstLoading);
        Assert.False(harness.ViewModel.IsRefreshing);
        Assert.True(harness.ViewModel.ShowContent);
        Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Старый", harness.ViewModel.Items[0].CustomerName);

        pending.SetResult(Page([RequestOf(customerName: "Новый")], "cursor-2"));
        await second;

        Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Новый", harness.ViewModel.Items[0].CustomerName);
        Assert.True(harness.ViewModel.CanLoadMore);
        Assert.False(harness.ViewModel.IsFirstLoading);
        Assert.Equal(2, harness.Api.Filters.Count);
        Assert.Equal(AdminSupportFilter.Awaiting, harness.Api.Filters[1]);
        Assert.Equal(2, harness.Api.Cursors.Count);
        Assert.Null(harness.Api.Cursors[1]);
    }

    [Fact]
    public async Task InitializeAsync_EmptyAwaitingQueue_ShowsAwaitingEmptyState()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page([], null));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowEmptyState);
        Assert.True(viewModel.ShowList);
        Assert.False(viewModel.CanLoadMore);
        Assert.True(viewModel.HasUpdatedAt);
        Assert.Equal("Нет обращений, ждущих ответа", viewModel.EmptyStateTitle);
        Assert.Equal(
            "Новые обращения появятся здесь, как только клиенты их напишут.",
            viewModel.EmptyStateDescription);
        Assert.Equal("Сначала старые", viewModel.SortHint);
    }

    [Theory]
    [InlineData(
        AdminSupportFilter.Waiting,
        "Нет обращений, ждущих клиента",
        "Здесь появятся обращения, на которые поддержка уже ответила и ждёт клиента.")]
    [InlineData(
        AdminSupportFilter.Closed,
        "Закрытых обращений нет",
        "Закрытые обращения остаются в истории раздела.")]
    [InlineData(
        AdminSupportFilter.All,
        "Обращений нет",
        "Обращения клиентов появятся здесь.")]
    public async Task SelectFilterAsync_OtherFilters_LoadFilterAndUseItsEmptyWording(
        AdminSupportFilter filter,
        string title,
        string description)
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page([], null));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.SelectFilterCommand.ExecuteAsync(filter);

        var viewModel = harness.ViewModel;

        Assert.Equal(filter, viewModel.Filter);
        Assert.False(viewModel.IsAwaitingFilter);
        Assert.Equal(filter == AdminSupportFilter.Waiting, viewModel.IsWaitingFilter);
        Assert.Equal(filter == AdminSupportFilter.Closed, viewModel.IsClosedFilter);
        Assert.Equal(filter == AdminSupportFilter.All, viewModel.IsAllFilter);
        Assert.Equal(filter, harness.Api.Filters[^1]);
        Assert.Null(harness.Api.Cursors[^1]);
        Assert.Equal(AdminSupportRequestsViewModel.PageSize, harness.Api.PageSizes[^1]);
        Assert.Equal("Сначала новые", viewModel.SortHint);
        Assert.Equal(title, viewModel.EmptyStateTitle);
        Assert.Equal(description, viewModel.EmptyStateDescription);
        Assert.True(viewModel.ShowEmptyState);
    }

    [Fact]
    public async Task SelectFilterAsync_SameFilter_DoesNothing()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page([], null));

        await harness.ViewModel.InitializeAsync();

        var requests = harness.Api.Filters.Count;

        await harness.ViewModel.SelectFilterCommand.ExecuteAsync(AdminSupportFilter.Awaiting);

        Assert.Equal(requests, harness.Api.Filters.Count);
        Assert.True(harness.ViewModel.IsAwaitingFilter);
        Assert.False(harness.ViewModel.IsFirstLoading);
    }

    [Fact]
    public async Task SelectFilterAsync_Switch_ClearsRowsImmediatelyAndShowsInitialSpinner()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromResult(Page([RequestOf(customerName: "Старый")], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        var pending = new TaskCompletionSource<PagedResponse<AdminSupportRequestSummaryResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.GetPage = (_, _, _) => pending.Task;

        var select = harness.ViewModel.SelectFilterCommand.ExecuteAsync(AdminSupportFilter.All);

        var viewModel = harness.ViewModel;

        // Фильтр — часть выборки: строки прошлой выборки стираются сразу, а не после ответа.
        Assert.True(viewModel.IsFirstLoading);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.ShowList);
        Assert.Empty(viewModel.Items);
        Assert.False(viewModel.CanLoadMore);
        Assert.False(viewModel.IsAwaitingFilter);
        Assert.True(viewModel.IsAllFilter);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Null(viewModel.LoadMoreError);
        Assert.False(viewModel.IsForbidden);
        Assert.False(viewModel.IsSignInRequired);
        Assert.False(viewModel.IsRefreshing);
        Assert.False(viewModel.IsLoadingMore);
        Assert.Equal(AdminSupportFilter.All, harness.Api.Filters[^1]);
        Assert.Null(harness.Api.Cursors[^1]);

        pending.SetResult(Page([RequestOf(customerName: "Из всех")], null));
        await select;

        Assert.False(viewModel.IsFirstLoading);
        Assert.Single(viewModel.Items);
        Assert.Equal("Из всех", viewModel.Items[0].CustomerName);
    }

    [Fact]
    public async Task SelectFilterAsync_StaleAwaitingResponse_IsDiscarded()
    {
        var harness = new Harness();
        var pending = new TaskCompletionSource<PagedResponse<AdminSupportRequestSummaryResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Api.GetPage = (filter, _, _) => filter == AdminSupportFilter.Awaiting
            ? pending.Task
            : Task.FromResult(Page([RequestOf(customerName: "Из всех")], null));

        var first = harness.ViewModel.InitializeAsync();

        // Пока очередь висит, человек переключился на «Все»: ответ очереди уже не нужен.
        await harness.ViewModel.SelectFilterCommand.ExecuteAsync(AdminSupportFilter.All);

        pending.SetResult(Page([RequestOf(customerName: "Из ожидания")], null));
        await first;

        Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Из всех", harness.ViewModel.Items[0].CustomerName);
        Assert.True(harness.ViewModel.IsAllFilter);
        Assert.False(harness.ViewModel.IsFirstLoading);
    }

    [Fact]
    public async Task LoadMoreAsync_AppendsNextPageAndStopsAtEnd()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, cursor, _) => Task.FromResult(cursor is null
            ? Page(
                [RequestOf(customerName: "Первый"), RequestOf(customerName: "Второй")],
                "cursor-1")
            : Page([RequestOf(customerName: "Третий")], null));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.Equal(3, viewModel.Items.Count);
        Assert.Equal("Первый", viewModel.Items[0].CustomerName);
        Assert.Equal("Третий", viewModel.Items[2].CustomerName);
        Assert.False(viewModel.CanLoadMore);
        Assert.False(viewModel.IsLoadingMore);
        Assert.False(viewModel.ShowLoadMoreError);
        Assert.Null(viewModel.LoadMoreError);
        Assert.Equal(2, harness.Api.Cursors.Count);
        Assert.Null(harness.Api.Cursors[0]);
        Assert.Equal("cursor-1", harness.Api.Cursors[1]);
        Assert.Equal(AdminSupportRequestsViewModel.PageSize, harness.Api.PageSizes[1]);
        Assert.Equal(AdminSupportFilter.Awaiting, harness.Api.Filters[1]);
    }

    [Fact]
    public async Task LoadMoreAsync_DuplicatesById_AreSkipped()
    {
        var harness = new Harness();
        var sharedId = Guid.CreateVersion7();

        harness.Api.GetPage = (_, cursor, _) => Task.FromResult(cursor is null
            ? Page(
                [
                    RequestOf(id: sharedId, customerName: "Первый"),
                    RequestOf(customerName: "Второй"),
                ],
                "cursor-1")
            : Page(
                [
                    RequestOf(id: sharedId, customerName: "Повтор"),
                    RequestOf(customerName: "Третий"),
                ],
                null));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.Equal(3, viewModel.Items.Count);
        Assert.Equal("Первый", viewModel.Items[0].CustomerName);
        Assert.Equal("Второй", viewModel.Items[1].CustomerName);
        Assert.Equal("Третий", viewModel.Items[2].CustomerName);
    }

    [Fact]
    public async Task LoadMoreAsync_ServerFailure_KeepsRowsAndShowsListFallback()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, cursor, _) => cursor is null
            ? Task.FromResult(Page([RequestOf()], "cursor-1"))
            : Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                ApiError(HttpStatusCode.InternalServerError, "internal.database"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;
        var loadMoreError = Assert.IsType<string>(viewModel.LoadMoreError);

        Assert.Single(viewModel.Items);
        Assert.True(viewModel.ShowLoadMoreError);
        Assert.Equal("Не удалось загрузить ещё обращения.", loadMoreError);
        Assert.DoesNotContain("Request failed.", loadMoreError, StringComparison.Ordinal);
        Assert.True(viewModel.CanLoadMore);
        Assert.False(viewModel.IsLoadingMore);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal("cursor-1", harness.Api.Cursors[^1]);
    }

    [Fact]
    public async Task RetryLoadMoreAsync_AfterFailure_RepeatsFailedCursor()
    {
        var harness = new Harness();
        var failed = false;

        harness.Api.GetPage = (_, cursor, _) =>
        {
            if (cursor is null)
            {
                return Task.FromResult(Page([RequestOf()], "cursor-1"));
            }

            if (!failed)
            {
                failed = true;

                return Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                    new HttpRequestException("refused"));
            }

            return Task.FromResult(Page([RequestOf(customerName: "Догруженное")], null));
        };

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowLoadMoreError);
        Assert.Equal("cursor-1", harness.Api.Cursors[^1]);

        await viewModel.RetryLoadMoreCommand.ExecuteAsync(null);

        Assert.Equal("cursor-1", harness.Api.Cursors[^1]);
        Assert.False(viewModel.ShowLoadMoreError);
        Assert.Null(viewModel.LoadMoreError);
        Assert.Equal(2, viewModel.Items.Count);
        Assert.Equal("Догруженное", viewModel.Items[1].CustomerName);
        Assert.False(viewModel.IsLoadingMore);
        Assert.False(viewModel.CanLoadMore);
    }

    [Fact]
    public async Task LoadMoreAsync_Forbidden_ShowsForbiddenAndClearsRows()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, cursor, _) => cursor is null
            ? Task.FromResult(Page([RequestOf()], "cursor-1"))
            : Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsForbidden);
        Assert.True(viewModel.ShowForbidden);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.ShowList);
        Assert.Empty(viewModel.Items);
        Assert.False(viewModel.CanLoadMore);
        Assert.False(viewModel.HasUpdatedAt);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Null(viewModel.LoadMoreError);
        Assert.False(viewModel.IsLoadingMore);
    }

    [Fact]
    public async Task LoadMoreAsync_Unauthorized_ClearsSessionAndShowsSignIn()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, cursor, _) => cursor is null
            ? Task.FromResult(Page([RequestOf()], "cursor-1"))
            : Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.Session.EnsureLoadedAsync();
        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);
        Assert.True(viewModel.IsSignInRequired);
        Assert.True(viewModel.ShowSignInRequired);
        Assert.False(viewModel.ShowForbidden);
        Assert.False(viewModel.ShowContent);
        Assert.Empty(viewModel.Items);
        Assert.False(viewModel.CanLoadMore);
        Assert.False(viewModel.HasUpdatedAt);
    }

    [Fact]
    public async Task InitializeAsync_Forbidden_ShowsForbiddenStateAndHidesRows()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowForbidden);
        Assert.True(viewModel.IsForbidden);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.ShowList);
        Assert.False(viewModel.ShowEmptyState);
        Assert.False(viewModel.IsFirstLoading);
        Assert.Empty(viewModel.Items);
        Assert.False(viewModel.HasUpdatedAt);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_ClearsSessionAndShowsSignIn()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.Session.EnsureLoadedAsync();
        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);
        Assert.True(viewModel.ShowSignInRequired);
        Assert.False(viewModel.ShowForbidden);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.ShowList);
        Assert.False(viewModel.HasUpdatedAt);
        Assert.Empty(viewModel.Items);
    }

    [Fact]
    public async Task InitializeAsync_NetworkFailure_KeepsSessionAndShowsNetworkText()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                new HttpRequestException("refused"));

        await harness.Session.EnsureLoadedAsync();
        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(harness.Session.IsAuthenticated);
        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.Null(viewModel.RefreshError);
        Assert.False(viewModel.HasRefreshError);
        Assert.True(viewModel.ShowError);
        Assert.False(viewModel.ShowContent);
    }

    [Fact]
    public async Task InitializeAsync_ServerFailure_UsesListFallback()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                ApiError(HttpStatusCode.InternalServerError, "internal.database"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var error = Assert.IsType<string>(viewModel.ErrorMessage);

        Assert.Equal("Не удалось загрузить обращения.", error);
        Assert.DoesNotContain("Request failed.", error, StringComparison.Ordinal);
        Assert.True(viewModel.ShowError);
    }

    [Fact]
    public async Task RetryAsync_AfterTransportFailure_LoadsList()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.False(viewModel.IsAutoRetrying);

        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page([RequestOf()], null));

        await viewModel.RetryCommand.ExecuteAsync(null);

        Assert.False(viewModel.ShowError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Single(viewModel.Items);
        Assert.False(viewModel.IsFirstLoading);
        Assert.Equal(2, harness.Api.Filters.Count);
    }

    [Fact]
    public async Task RetryAsync_WhileAutoRetrying_StopsLoopAndLoadsImmediately()
    {
        var harness = new Harness(autoRetry: HangingRetry());
        var calls = 0;

        harness.Api.GetPage = (_, _, _) =>
        {
            calls++;

            return calls == 1
                ? Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                    new HttpRequestException("refused"))
                : Task.FromResult(Page([RequestOf()], null));
        };

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);

        viewModel.StartAutoRetry();
        Assert.True(viewModel.IsAutoRetrying);
        Assert.Equal(0, viewModel.AutoRetry.Attempts);

        await viewModel.RetryCommand.ExecuteAsync(null);

        Assert.Equal(2, calls);
        Assert.Equal(0, viewModel.AutoRetry.Attempts);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Single(viewModel.Items);
        Assert.False(viewModel.ShowError);

        await viewModel.AutoRetryCompletion;
    }

    [Fact]
    public async Task StartAutoRetry_TransportFailure_RetriesUntilSuccess()
    {
        var harness = new Harness(autoRetry: FastRetry());
        var calls = 0;

        harness.Api.GetPage = (_, _, _) =>
        {
            calls++;

            return calls <= 3
                ? Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                    new HttpRequestException("refused"))
                : Task.FromResult(Page([RequestOf()], null));
        };

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);

        viewModel.StartAutoRetry();
        await viewModel.AutoRetryCompletion;

        Assert.Equal(3, viewModel.AutoRetry.Attempts);
        Assert.Single(viewModel.Items);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Equal(4, harness.Api.Filters.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task StartAutoRetry_TerminalFailure_DoesNotStart(HttpStatusCode statusCode)
    {
        var harness = new Harness(autoRetry: FastRetry());

        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                ApiError(statusCode, "error.terminal"));

        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.StartAutoRetry();

        Assert.Equal(0, harness.ViewModel.AutoRetry.Attempts);
        Assert.False(harness.ViewModel.IsAutoRetrying);
        Assert.Single(harness.Api.Filters);
    }

    [Fact]
    public async Task StartAutoRetry_LoadMoreTransportFailure_RetriesSameCursor()
    {
        var harness = new Harness(autoRetry: FastRetry(), loadMoreAutoRetry: FastRetry());
        var loadMoreCalls = 0;

        harness.Api.GetPage = (_, cursor, _) =>
        {
            if (cursor is null)
            {
                return Task.FromResult(Page([RequestOf()], "cursor-1"));
            }

            loadMoreCalls++;

            return loadMoreCalls == 1
                ? Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                    new HttpRequestException("refused"))
                : Task.FromResult(Page([RequestOf(customerName: "Догруженное")], null));
        };

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowLoadMoreError);

        viewModel.StartAutoRetry();
        await viewModel.LoadMoreAutoRetryCompletion;

        Assert.Equal(1, viewModel.LoadMoreAutoRetry.Attempts);
        Assert.False(viewModel.ShowLoadMoreError);
        Assert.False(viewModel.IsLoadMoreAutoRetrying);
        Assert.Equal(2, viewModel.Items.Count);
        Assert.Equal("cursor-1", harness.Api.Cursors[^1]);
        Assert.Equal("cursor-1", harness.Api.Cursors[^2]);
    }

    [Fact]
    public async Task SelectFilterAsync_WhileAutoRetrying_StopsLoopAndLoadsNewFilter()
    {
        var harness = new Harness(autoRetry: HangingRetry());
        var calls = 0;

        harness.Api.GetPage = (filter, _, _) =>
        {
            calls++;

            return filter == AdminSupportFilter.Awaiting
                ? Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                    new HttpRequestException("refused"))
                : Task.FromResult(Page([RequestOf(customerName: "Из всех")], null));
        };

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        viewModel.StartAutoRetry();
        Assert.True(viewModel.IsAutoRetrying);

        await viewModel.SelectFilterCommand.ExecuteAsync(AdminSupportFilter.All);

        Assert.False(viewModel.IsAutoRetrying);
        Assert.Equal(2, calls);
        Assert.True(viewModel.IsAllFilter);
        Assert.Single(viewModel.Items);
        Assert.Equal("Из всех", viewModel.Items[0].CustomerName);
        Assert.False(viewModel.ShowError);

        await viewModel.AutoRetryCompletion;
    }

    [Fact]
    public async Task AutoRefreshAsync_NotLoaded_DoesNothing()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page([RequestOf()], null));

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Empty(harness.Api.Filters);
        Assert.False(harness.ViewModel.HasLoaded);
        Assert.Empty(harness.ViewModel.Items);
    }

    [Fact]
    public async Task AutoRefreshAsync_Loaded_ReplacesRowsSilentlyAndUpdatesSnapshot()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromResult(Page([RequestOf(customerName: "Старый")], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var before = viewModel.UpdatedAtText;

        harness.Clock.Moment = Now.AddMinutes(7);

        var pending = new TaskCompletionSource<PagedResponse<AdminSupportRequestSummaryResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.GetPage = (_, _, _) => pending.Task;

        var refresh = viewModel.AutoRefreshAsync();

        // Тихое обновление не показывает ни первый индикатор, ни индикатор свайпа; строки
        // остаются на экране до ответа.
        Assert.False(viewModel.IsFirstLoading);
        Assert.False(viewModel.IsRefreshing);
        Assert.Single(viewModel.Items);
        Assert.Equal("Старый", viewModel.Items[0].CustomerName);
        Assert.Equal(AdminSupportFilter.Awaiting, harness.Api.Filters[^1]);
        Assert.Null(harness.Api.Cursors[^1]);
        Assert.Equal(AdminSupportRequestsViewModel.PageSize, harness.Api.PageSizes[^1]);

        pending.SetResult(Page([RequestOf(customerName: "Новый")], "cursor-2"));
        await refresh;

        Assert.Single(viewModel.Items);
        Assert.Equal("Новый", viewModel.Items[0].CustomerName);
        Assert.True(viewModel.CanLoadMore);
        Assert.Equal(AdminText.UpdatedAt(harness.Clock.Moment), viewModel.UpdatedAtText);
        Assert.NotEqual(before, viewModel.UpdatedAtText);
        Assert.Equal(2, harness.Api.Filters.Count);
    }

    [Fact]
    public async Task AutoRefreshAsync_WhileFirstLoading_DoesNothing()
    {
        var harness = new Harness();
        var pending = new TaskCompletionSource<PagedResponse<AdminSupportRequestSummaryResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.GetPage = (_, _, _) => pending.Task;

        var first = harness.ViewModel.InitializeAsync();

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Single(harness.Api.Filters);

        pending.SetResult(Page([RequestOf()], null));
        await first;

        Assert.Single(harness.ViewModel.Items);
        Assert.Single(harness.Api.Filters);
    }

    [Fact]
    public async Task AutoRefreshAsync_WhileSilentFirstPageLoadInFlight_DoesNothing()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page([RequestOf()], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        var pending = new TaskCompletionSource<PagedResponse<AdminSupportRequestSummaryResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.GetPage = (_, _, _) => pending.Task;

        var second = harness.ViewModel.InitializeAsync();

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Equal(2, harness.Api.Filters.Count);
        Assert.False(harness.ViewModel.IsFirstLoading);

        pending.SetResult(Page([RequestOf(customerName: "Новый")], null));
        await second;

        Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Новый", harness.ViewModel.Items[0].CustomerName);
    }

    [Fact]
    public async Task AutoRefreshAsync_WhileRefreshing_DoesNothing()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromResult(Page([RequestOf(customerName: "Старый")], null));

        await harness.ViewModel.InitializeAsync();

        var pending = new TaskCompletionSource<PagedResponse<AdminSupportRequestSummaryResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.GetPage = (_, _, _) => pending.Task;

        var refresh = harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.IsRefreshing);

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Equal(2, harness.Api.Filters.Count);

        pending.SetResult(Page([RequestOf(customerName: "Новый")], null));
        await refresh;

        Assert.False(harness.ViewModel.IsRefreshing);
        Assert.Equal("Новый", harness.ViewModel.Items[0].CustomerName);
    }

    [Fact]
    public async Task AutoRefreshAsync_WhileLoadingMore_DoesNothing()
    {
        var harness = new Harness();
        var pending = new TaskCompletionSource<PagedResponse<AdminSupportRequestSummaryResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Api.GetPage = (_, cursor, _) => cursor is null
            ? Task.FromResult(Page([RequestOf()], "cursor-1"))
            : pending.Task;

        await harness.ViewModel.InitializeAsync();

        var loadMore = harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.IsLoadingMore);

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Equal(2, harness.Api.Filters.Count);

        pending.SetResult(Page([RequestOf(customerName: "Второй")], null));
        await loadMore;

        Assert.Equal(2, harness.ViewModel.Items.Count);
    }

    [Fact]
    public async Task AutoRefreshAsync_WhenForbidden_DoesNothing()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await harness.ViewModel.InitializeAsync();

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Single(harness.Api.Filters);
        Assert.True(harness.ViewModel.IsForbidden);
    }

    [Fact]
    public async Task AutoRefreshAsync_WhenSignInRequired_DoesNothing()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.Session.EnsureLoadedAsync();
        await harness.ViewModel.InitializeAsync();

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Single(harness.Api.Filters);
        Assert.True(harness.ViewModel.IsSignInRequired);
        Assert.False(harness.Session.IsAuthenticated);
    }

    [Fact]
    public async Task AutoRefreshAsync_WhenFirstPageErrorVisible_DoesNothing()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);

        await viewModel.AutoRefreshAsync();

        Assert.Single(harness.Api.Filters);
        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkText, viewModel.ErrorMessage);
    }

    [Fact]
    public async Task AutoRefreshAsync_Failure_KeepsRowsAndSetsRefreshError()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page(
            [RequestOf(customerName: "Первый"), RequestOf(customerName: "Второй")],
            "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var updatedAt = viewModel.UpdatedAtText;
        var changedProperties = new List<string?>();

        viewModel.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);

        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                new HttpRequestException("refused"));

        await viewModel.AutoRefreshAsync();

        Assert.Equal(2, viewModel.Items.Count);
        Assert.Equal("Первый", viewModel.Items[0].CustomerName);
        Assert.Equal("Второй", viewModel.Items[1].CustomerName);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(NetworkText, viewModel.RefreshError);
        Assert.True(viewModel.HasRefreshError);
        Assert.Contains(nameof(AdminSupportRequestsViewModel.RefreshError), changedProperties);
        Assert.Contains(nameof(AdminSupportRequestsViewModel.HasRefreshError), changedProperties);
        Assert.False(viewModel.ShowError);
        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.ShowList);
        Assert.False(viewModel.ShowEmptyState);
        Assert.Equal(updatedAt, viewModel.UpdatedAtText);
        Assert.False(viewModel.IsFirstLoading);
        Assert.False(viewModel.IsRefreshing);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Equal(2, harness.Api.Filters.Count);
    }

    [Fact]
    public async Task AutoRefreshAsync_AfterFailedSilentRefresh_SuccessReplacesRows()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromResult(Page([RequestOf(customerName: "Старый")], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        harness.Clock.Moment = Now.AddMinutes(5);

        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                new HttpRequestException("refused"));

        await viewModel.AutoRefreshAsync();

        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(NetworkText, viewModel.RefreshError);
        Assert.True(viewModel.HasRefreshError);
        Assert.Single(viewModel.Items);

        harness.Api.GetPage = (_, _, _) =>
            Task.FromResult(Page([RequestOf(customerName: "Новый")], null));

        await viewModel.AutoRefreshAsync();

        Assert.Single(viewModel.Items);
        Assert.Equal("Новый", viewModel.Items[0].CustomerName);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Null(viewModel.RefreshError);
        Assert.False(viewModel.HasRefreshError);
        Assert.False(viewModel.ShowError);
        Assert.Equal(AdminText.UpdatedAt(harness.Clock.Moment), viewModel.UpdatedAtText);
    }

    [Fact]
    public async Task AutoRefreshAsync_Success_ClearsPreviousLoadMoreFailure()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, cursor, _) => cursor is null
            ? Task.FromResult(Page([RequestOf()], "cursor-1"))
            : Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowLoadMoreError);

        harness.Api.GetPage = (_, _, _) =>
            Task.FromResult(Page([RequestOf(customerName: "Обновлённое")], "cursor-2"));

        await viewModel.AutoRefreshAsync();

        Assert.False(viewModel.ShowLoadMoreError);
        Assert.Null(viewModel.LoadMoreError);
        Assert.Single(viewModel.Items);
        Assert.Equal("Обновлённое", viewModel.Items[0].CustomerName);
        Assert.True(viewModel.CanLoadMore);
    }

    [Fact]
    public async Task RefreshAsync_KeepsRowsWhileRequestInFlight()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromResult(Page([RequestOf(customerName: "Старый")], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        var pending = new TaskCompletionSource<PagedResponse<AdminSupportRequestSummaryResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.GetPage = (_, _, _) => pending.Task;

        var refresh = harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsRefreshing);
        Assert.False(viewModel.IsFirstLoading);
        Assert.Single(viewModel.Items);
        Assert.Equal("Старый", viewModel.Items[0].CustomerName);

        pending.SetResult(Page([RequestOf(customerName: "Новый")], null));
        await refresh;

        Assert.False(viewModel.IsRefreshing);
        Assert.Single(viewModel.Items);
        Assert.Equal("Новый", viewModel.Items[0].CustomerName);
        Assert.False(viewModel.CanLoadMore);
    }

    [Fact]
    public async Task RefreshAsync_Failure_KeepsRowsAndSetsRefreshError()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromResult(Page([RequestOf(customerName: "Старый")], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                new HttpRequestException("refused"));

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.IsRefreshing);
        Assert.Single(viewModel.Items);
        Assert.Equal("Старый", viewModel.Items[0].CustomerName);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(NetworkText, viewModel.RefreshError);
        Assert.True(viewModel.HasRefreshError);
        Assert.False(viewModel.ShowError);
        Assert.True(viewModel.ShowList);

        harness.Api.GetPage = (_, _, _) =>
            Task.FromResult(Page([RequestOf(customerName: "Новый")], null));

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Null(viewModel.RefreshError);
        Assert.False(viewModel.HasRefreshError);
        Assert.Single(viewModel.Items);
        Assert.Equal("Новый", viewModel.Items[0].CustomerName);
    }

    [Fact]
    public async Task RefreshAsync_WhileFirstLoading_DoesNothing()
    {
        var harness = new Harness();
        var pending = new TaskCompletionSource<PagedResponse<AdminSupportRequestSummaryResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.GetPage = (_, _, _) => pending.Task;

        var first = harness.ViewModel.InitializeAsync();

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.IsRefreshing);
        Assert.Single(harness.Api.Filters);

        pending.SetResult(Page([RequestOf()], null));
        await first;

        Assert.Single(harness.ViewModel.Items);
    }

    [Fact]
    public async Task ApplySignedOutState_ClearsRowsAndShowsSignIn()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromResult(Page([RequestOf()], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                new HttpRequestException("refused"));

        await viewModel.AutoRefreshAsync();

        Assert.True(viewModel.HasRefreshError);

        viewModel.ApplySignedOutState();

        Assert.Empty(viewModel.Items);
        Assert.False(viewModel.CanLoadMore);
        Assert.False(viewModel.HasUpdatedAt);
        Assert.Null(viewModel.RefreshError);
        Assert.False(viewModel.HasRefreshError);
        Assert.True(viewModel.IsSignInRequired);
        Assert.True(viewModel.ShowSignInRequired);
        Assert.False(viewModel.ShowForbidden);
        Assert.False(viewModel.ShowList);
        Assert.False(viewModel.ShowEmptyState);
        Assert.False(viewModel.IsFirstLoading);
        Assert.False(viewModel.HasLoaded);
    }

    [Fact]
    public async Task AutoRefreshAsync_WithLoadedTail_UnchangedFirstPage_RaisesNoCollectionChangesAndPreservesTail()
    {
        var harness = new Harness();
        var (first, tail) = await SeedLoadedTailAsync(harness);

        var viewModel = harness.ViewModel;

        Assert.Equal(AdminSupportRequestsViewModel.PageSize + tail.Length, viewModel.Items.Count);

        var changes = 0;
        viewModel.Items.CollectionChanged += (_, _) => changes++;

        var firstBefore = viewModel.Items[0];
        var tailBefore = viewModel.Items[AdminSupportRequestsViewModel.PageSize];
        var updatedAtBefore = viewModel.UpdatedAtText;

        harness.Clock.Moment = Now.AddMinutes(7);
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page(first, "cursor-2"));

        await viewModel.AutoRefreshAsync();

        // Неизменный опрос не поднимает CollectionChanged: прокрутка и строки остаются.
        Assert.Equal(0, changes);
        Assert.Equal(AdminSupportRequestsViewModel.PageSize + tail.Length, viewModel.Items.Count);
        Assert.Same(firstBefore, viewModel.Items[0]);
        Assert.Same(tailBefore, viewModel.Items[AdminSupportRequestsViewModel.PageSize]);
        Assert.Equal<Guid>(
            first.Concat(tail).Select(request => request.Id).ToArray(),
            viewModel.Items.Select(item => item.Id).ToArray());
        Assert.False(viewModel.HasRefreshError);
        Assert.Null(viewModel.RefreshError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.True(viewModel.CanLoadMore);
        Assert.NotEqual(updatedAtBefore, viewModel.UpdatedAtText);
        Assert.Equal(AdminText.UpdatedAt(harness.Clock.Moment), viewModel.UpdatedAtText);
    }

    [Fact]
    public async Task InitializeAsync_SecondAppearance_WithLoadedTail_UnchangedRows_RaisesNoCollectionChanges()
    {
        var harness = new Harness();
        var (first, tail) = await SeedLoadedTailAsync(harness);

        var viewModel = harness.ViewModel;
        var changes = 0;

        viewModel.Items.CollectionChanged += (_, _) => changes++;

        var tailBefore = viewModel.Items[AdminSupportRequestsViewModel.PageSize];

        harness.Clock.Moment = Now.AddMinutes(3);
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page(first, "cursor-1"));

        await viewModel.InitializeAsync();

        Assert.Equal(0, changes);
        Assert.Equal(AdminSupportRequestsViewModel.PageSize + tail.Length, viewModel.Items.Count);
        Assert.Same(tailBefore, viewModel.Items[AdminSupportRequestsViewModel.PageSize]);
        Assert.False(viewModel.HasRefreshError);
        Assert.Null(viewModel.RefreshError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(AdminText.UpdatedAt(harness.Clock.Moment), viewModel.UpdatedAtText);
    }

    [Fact]
    public async Task AutoRefreshAsync_WithLoadedTail_ChangedRow_ReplacesOnlyThatRow()
    {
        var harness = new Harness();
        var (first, tail) = await SeedLoadedTailAsync(harness);

        var viewModel = harness.ViewModel;
        var before = viewModel.Items.ToArray();
        var changes = 0;

        viewModel.Items.CollectionChanged += (_, _) => changes++;

        var changedFirst = first.ToArray();
        changedFirst[1] = first[1] with
        {
            Customer = first[1].Customer with { FullName = "Изменённая клиентка" },
        };

        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page(changedFirst, "cursor-1"));

        await viewModel.AutoRefreshAsync();

        Assert.Equal(1, changes);
        Assert.Equal(before.Length, viewModel.Items.Count);
        Assert.Equal("Изменённая клиентка", viewModel.Items[1].CustomerName);
        Assert.NotSame(before[1], viewModel.Items[1]);

        for (var index = 0; index < before.Length; index++)
        {
            if (index == 1)
            {
                continue;
            }

            Assert.Same(before[index], viewModel.Items[index]);
        }

        Assert.False(viewModel.HasRefreshError);
        Assert.Null(viewModel.RefreshError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(AdminSupportRequestsViewModel.PageSize + tail.Length, viewModel.Items.Count);
    }

    [Fact]
    public async Task AutoRefreshAsync_WithLoadedTail_NewTopRow_PreservesTailWithoutDuplicates()
    {
        var harness = new Harness();
        var (first, tail) = await SeedLoadedTailAsync(harness);

        var viewModel = harness.ViewModel;
        var oldItems = viewModel.Items.ToArray();
        var newTop = RequestOf(
            customerName: "Новая",
            status: SupportRequestStatus.AwaitingCustomer);
        var refreshedFirst = new[] { newTop }
            .Concat(first.Take(AdminSupportRequestsViewModel.PageSize - 1))
            .ToArray();

        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page(refreshedFirst, "cursor-2"));

        await viewModel.AutoRefreshAsync();

        var expectedIds = refreshedFirst.Concat(tail).Select(request => request.Id).ToArray();
        var actualIds = viewModel.Items.Select(item => item.Id).ToArray();

        Assert.Equal<Guid>(expectedIds, actualIds);
        Assert.Equal(actualIds.Length, actualIds.Distinct().Count());
        Assert.Equal(AdminSupportRequestsViewModel.PageSize + tail.Length, viewModel.Items.Count);
        Assert.DoesNotContain(
            actualIds,
            id => id == first[AdminSupportRequestsViewModel.PageSize - 1].Id);
        Assert.Equal(newTop.Id, viewModel.Items[0].Id);
        Assert.True(viewModel.CanLoadMore);

        for (var index = 0; index < tail.Length; index++)
        {
            Assert.Same(
                oldItems[AdminSupportRequestsViewModel.PageSize + index],
                viewModel.Items[AdminSupportRequestsViewModel.PageSize + index]);
        }
    }

    [Fact]
    public async Task AutoRefreshAsync_FullPageWithoutNextCursor_DropsLoadedTail()
    {
        var harness = new Harness();
        var (first, tail) = await SeedLoadedTailAsync(harness);

        var viewModel = harness.ViewModel;

        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page(first, null));

        await viewModel.AutoRefreshAsync();

        var actualIds = viewModel.Items.Select(item => item.Id).ToArray();

        Assert.Equal<Guid>(first.Select(request => request.Id).ToArray(), actualIds);
        Assert.Equal(AdminSupportRequestsViewModel.PageSize, viewModel.Items.Count);
        Assert.False(viewModel.CanLoadMore);
        Assert.DoesNotContain(tail, request => actualIds.Contains(request.Id));
    }

    [Fact]
    public async Task AutoRefreshAsync_ShortPage_DropsLoadedTail()
    {
        var harness = new Harness();
        var (first, tail) = await SeedLoadedTailAsync(harness);

        var viewModel = harness.ViewModel;
        var shortPage = first.Take(5).ToArray();

        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page(shortPage, "cursor-9"));

        await viewModel.AutoRefreshAsync();

        var actualIds = viewModel.Items.Select(item => item.Id).ToArray();

        Assert.Equal<Guid>(shortPage.Select(request => request.Id).ToArray(), actualIds);
        Assert.Equal(5, viewModel.Items.Count);
        Assert.True(viewModel.CanLoadMore);
        Assert.DoesNotContain(tail, request => actualIds.Contains(request.Id));
    }

    [Fact]
    public async Task InitializeAsync_SecondAppearanceFailure_KeepsRowsAndSetsRefreshError()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromResult(Page([RequestOf(customerName: "Старый")], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                new HttpRequestException("refused"));

        await viewModel.InitializeAsync();

        Assert.Single(viewModel.Items);
        Assert.Equal("Старый", viewModel.Items[0].CustomerName);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(NetworkText, viewModel.RefreshError);
        Assert.True(viewModel.HasRefreshError);
        Assert.False(viewModel.ShowError);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.IsFirstLoading);
    }

    [Fact]
    public async Task SelectFilterAsync_Change_ClearsRefreshError()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromResult(Page([RequestOf()], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                new HttpRequestException("refused"));

        await viewModel.AutoRefreshAsync();

        Assert.True(viewModel.HasRefreshError);

        var pending = new TaskCompletionSource<PagedResponse<AdminSupportRequestSummaryResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.GetPage = (_, _, _) => pending.Task;

        var select = viewModel.SelectFilterCommand.ExecuteAsync(AdminSupportFilter.All);

        Assert.Null(viewModel.RefreshError);
        Assert.False(viewModel.HasRefreshError);
        Assert.Empty(viewModel.Items);
        Assert.True(viewModel.IsFirstLoading);

        pending.SetResult(Page([], null));
        await select;

        Assert.Null(viewModel.RefreshError);
        Assert.False(viewModel.HasRefreshError);
        Assert.True(viewModel.IsAllFilter);
    }

    [Fact]
    public async Task RetryAsync_Start_ClearsRefreshErrorAndShowsInitialSpinner()
    {
        var harness = new Harness();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromResult(Page([RequestOf(customerName: "Старый")], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                new HttpRequestException("refused"));

        await viewModel.AutoRefreshAsync();

        Assert.True(viewModel.HasRefreshError);

        var pending = new TaskCompletionSource<PagedResponse<AdminSupportRequestSummaryResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.GetPage = (_, _, _) => pending.Task;

        var retry = viewModel.RetryCommand.ExecuteAsync(null);

        Assert.Null(viewModel.RefreshError);
        Assert.False(viewModel.HasRefreshError);
        Assert.True(viewModel.IsFirstLoading);
        Assert.False(viewModel.ShowContent);

        pending.SetResult(Page([RequestOf(customerName: "Новый")], null));
        await retry;

        Assert.False(viewModel.IsFirstLoading);
        Assert.Single(viewModel.Items);
        Assert.Equal("Новый", viewModel.Items[0].CustomerName);
        Assert.Null(viewModel.RefreshError);
        Assert.Null(viewModel.ErrorMessage);
    }

    /// <summary>
    /// Загружает полную первую страницу и догружает хвост следующей: у списка появляются
    /// сохранённые страницы, которые тихое обновление обязано не терять.
    /// </summary>
    /// <param name="harness">Собранный экран.</param>
    /// <param name="tailCount">Сколько строк догрузить во вторую страницу.</param>
    /// <returns>Строки первой страницы и хвоста для повторных ответов API.</returns>
    private static async Task<(
        AdminSupportRequestSummaryResponse[] First,
        AdminSupportRequestSummaryResponse[] Tail)> SeedLoadedTailAsync(
        Harness harness,
        int tailCount = 3)
    {
        var first = Enumerable.Range(0, AdminSupportRequestsViewModel.PageSize)
            .Select(index => RequestOf(
                customerName: $"Клиент {index}",
                status: SupportRequestStatus.AwaitingCustomer))
            .ToArray();
        var tail = Enumerable.Range(0, tailCount)
            .Select(index => RequestOf(
                customerName: $"Хвост {index}",
                status: SupportRequestStatus.AwaitingCustomer))
            .ToArray();

        harness.Api.GetPage = (_, cursor, _) => Task.FromResult(cursor is null
            ? Page(first, "cursor-1")
            : Page(tail, null));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        return (first, tail);
    }

    /// <summary>
    /// Цикл с мгновенной паузой: секунды расписания в тесте не тратятся.
    /// </summary>
    private static AutoRetryLoop FastRetry() =>
        new(
            static (_, _) => Task.CompletedTask,
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Цикл, который висит на первой же паузе до отмены: проверяется остановка до попытки.
    /// </summary>
    private static AutoRetryLoop HangingRetry() =>
        new(
            (_, cancellationToken) => WaitForCancellationAsync(cancellationToken),
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Ожидание, которое заканчивается только отменой: Stop проверяется без таймеров.
    /// </summary>
    private static Task WaitForCancellationAsync(CancellationToken cancellationToken)
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() => pending.TrySetCanceled(cancellationToken));

        return pending.Task;
    }

    private static PagedResponse<AdminSupportRequestSummaryResponse> Page(
        IReadOnlyList<AdminSupportRequestSummaryResponse> items,
        string? nextCursor) =>
        new(items, nextCursor);

    private static AdminSupportRequestSummaryResponse RequestOf(
        string customerName = "Ева Клиентова",
        string email = "eva@example.com",
        SupportRequestStatus status = SupportRequestStatus.AwaitingSupport,
        bool hasUnread = false,
        Guid? id = null,
        string preview = "Не могу отменить запись",
        SupportMessageSender sender = SupportMessageSender.Customer,
        DateTimeOffset? lastMessageAt = null) =>
        new(
            id ?? Guid.CreateVersion7(),
            SupportTopic.Payment,
            status,
            Now.AddDays(-5),
            lastMessageAt ?? Now.AddDays(-3),
            hasUnread,
            preview,
            sender,
            new AdminSupportCustomerResponse(
                Guid.CreateVersion7(),
                email,
                customerName,
                UserRole.Customer));

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Часы с управляемым моментом: «Обновлено в …» не зависит от времени запуска.
    /// </summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Moment { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Moment;
    }

    /// <summary>
    /// Собранный экран: сессия с парой, подменённый клиент обращений и открытый ViewModel.
    /// </summary>
    private sealed class Harness
    {
        public Harness(
            bool withTokens = true,
            AutoRetryLoop? autoRetry = null,
            AutoRetryLoop? loadMoreAutoRetry = null)
        {
            Store = new FakeTokenStore
            {
                Tokens = withTokens ? new StoredTokens("access-1", "refresh-1") : null,
            };
            Session = new TokenSession(Store);
            Clock = new FixedTimeProvider(Now);

            ViewModel = new AdminSupportRequestsViewModel(
                Api,
                Session,
                Clock,
                autoRetry,
                loadMoreAutoRetry);
        }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FixedTimeProvider Clock { get; }

        public FakeAdminSupportApi Api { get; } = new();

        public AdminSupportRequestsViewModel ViewModel { get; }
    }

    /// <summary>
    /// Подменённый клиент обращений: страницы по фильтру и курсору.
    /// </summary>
    private sealed class FakeAdminSupportApi : IAdminSupportApi
    {
        public List<AdminSupportFilter> Filters { get; } = [];

        public List<string?> Cursors { get; } = [];

        public List<int> PageSizes { get; } = [];

        public Func<AdminSupportFilter, string?, int, Task<PagedResponse<AdminSupportRequestSummaryResponse>>> GetPage { get; set; } =
            (_, _, _) => Task.FromResult(Page([], null));

        public Task<PagedResponse<AdminSupportRequestSummaryResponse>> GetRequestsAsync(
            AdminSupportFilter filter,
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            Filters.Add(filter);
            Cursors.Add(cursor);
            PageSizes.Add(pageSize);

            return GetPage(filter, cursor, pageSize);
        }

        public Task<AdminSupportRequestDetailResponse> GetRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не читает карточку.");

        public Task<AdminSupportMessageResponse> SendMessageAsync(
            Guid requestId,
            string body,
            string clientMessageId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не отвечает в обращение.");

        public Task MarkReadAsync(Guid requestId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не отмечает прочтение.");

        public Task<AdminSupportRequestDetailResponse> CloseRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не закрывает обращения.");

        public Task<AdminSupportRequestDetailResponse> ReopenRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не переоткрывает обращения.");
    }

    /// <summary>
    /// Подменённое хранилище пары.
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
}
