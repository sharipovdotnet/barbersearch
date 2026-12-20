using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Api.Support;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.ViewModels.Support;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки страницы истории закрытых обращений: первая страница, курсор, догрузка,
/// ошибки, гейт входа и сброс при смене аккаунта.
/// </summary>
/// <remarks>
/// Курсор непрозрачен и проверяется как есть. Догрузка при сбое оставляет строки и курсор,
/// а повтор несёт тот же курсор — иначе пропущенная страница потерялась бы.
/// </remarks>
public sealed class SupportHistoryViewModelTests
{
    private static readonly Guid RequestId = SupportTestData.RequestId;
    private static readonly Guid OtherRequestId = SupportTestData.OtherRequestId;
    private static readonly Guid ThirdRequestId = Guid.Parse("9e400000-0000-4000-8000-0000000000a3");
    private static readonly Guid[] ExpectedPageIds = [RequestId, OtherRequestId, ThirdRequestId];

    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string RateLimitText =
        "Слишком много запросов. Подождите минуту и повторите.";

    [Fact]
    public async Task InitializeAsync_WithoutSession_ShowsGateAndMakesNoRequests()
    {
        using var harness = new Harness(authenticated: false);

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);
        await harness.ViewModel.RetryLoadMoreCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.IsSignedIn);
        Assert.True(harness.ViewModel.ShowGate);
        Assert.Empty(harness.Api.RequestCursors);
        Assert.Empty(harness.Api.RequestPageSizes);
    }

    [Fact]
    public async Task InitializeAsync_FirstPage_LoadsRowsWithLabelsAndCursor()
    {
        using var harness = new Harness();
        var created = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var updated = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        var summary = SupportTestData.Summary(
            RequestId,
            SupportTopic.Payment,
            SupportRequestStatus.Closed,
            created,
            updated,
            "Оплата прошла",
            SupportMessageSender.Operator);
        harness.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([summary], "c1"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsSignedIn);
        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.ShowList);
        Assert.False(viewModel.ShowEmptyState);
        Assert.True(viewModel.CanLoadMore);
        Assert.Equal("c1", viewModel.NextCursor);

        var item = Assert.Single(viewModel.Items);

        Assert.Equal(RequestId, item.Id);
        Assert.Equal("Оплата", item.TopicLabel);
        Assert.Equal("Закрыто", item.StatusLabel);
        Assert.Equal(SupportText.HistoryCreated(created, TimeZoneInfo.Local), item.CreatedText);
        Assert.Equal(SupportText.HistoryUpdated(updated, TimeZoneInfo.Local), item.UpdatedText);
        Assert.Equal("Поддержка: Оплата прошла", item.PreviewText);
        Assert.Null(Assert.Single(harness.Api.RequestCursors));
        Assert.Equal(SupportText.HistoryPageSize, Assert.Single(harness.Api.RequestPageSizes));
    }

    [Fact]
    public async Task InitializeAsync_EmptyPage_ShowsEmptyState()
    {
        using var harness = new Harness();
        harness.Api.Requests = (_, _, _) => Task.FromResult(SupportTestData.Page([]));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.IsLoading);
        Assert.False(viewModel.ShowError);
        Assert.True(viewModel.ShowEmptyState);
        Assert.False(viewModel.ShowList);
        Assert.False(viewModel.CanLoadMore);
        Assert.Null(viewModel.NextCursor);
        Assert.Empty(viewModel.Items);
    }

    [Fact]
    public async Task LoadMoreCommand_NextPage_AppendsWithCursorAndDeduplicates()
    {
        using var harness = new Harness();
        var first = SupportTestData.Summary(RequestId);
        var second = SupportTestData.Summary(OtherRequestId);
        var third = SupportTestData.Summary(ThirdRequestId);
        harness.Api.Requests = (cursor, _, _) => Task.FromResult(cursor is null
            ? SupportTestData.Page([first, second], "opaque+/=cursor")
            : SupportTestData.Page([second, third]));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.Equal("opaque+/=cursor", viewModel.NextCursor);

        await viewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(3, viewModel.Items.Count);
        Assert.Equal(ExpectedPageIds, viewModel.Items.Select(item => item.Id));
        Assert.Null(viewModel.NextCursor);
        Assert.False(viewModel.CanLoadMore);
        Assert.False(viewModel.IsLoadingMore);
        Assert.Null(viewModel.LoadMoreError);
        Assert.Equal("opaque+/=cursor", harness.Api.RequestCursors[1]);
        Assert.All(harness.Api.RequestPageSizes, size => Assert.Equal(SupportText.HistoryPageSize, size));
    }

    [Fact]
    public async Task LoadMoreCommand_NoCursor_DoesNothing()
    {
        using var harness = new Harness();
        harness.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([SupportTestData.Summary(RequestId)]));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.False(viewModel.CanLoadMore);

        await viewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Single(harness.Api.RequestCursors);
    }

    [Fact]
    public async Task LoadMoreFailure_KeepsRowsAndCursorAndRetryUsesSameCursor()
    {
        using var harness = new Harness();
        var first = SupportTestData.Summary(RequestId);
        var second = SupportTestData.Summary(OtherRequestId);
        var fail = true;
        harness.Api.Requests = (cursor, _, _) =>
        {
            if (cursor is null)
            {
                return Task.FromResult(SupportTestData.Page([first], "next-1"));
            }

            if (fail)
            {
                fail = false;

                return Task.FromException<PagedResponse<SupportRequestSummaryResponse>>(
                    new HttpRequestException("offline"));
            }

            return Task.FromResult(SupportTestData.Page([second]));
        };

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();
        await viewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Single(viewModel.Items);
        Assert.Equal("next-1", viewModel.NextCursor);
        Assert.True(viewModel.CanLoadMore);
        Assert.Equal(NetworkText, viewModel.LoadMoreError);
        Assert.True(viewModel.ShowLoadMoreError);
        Assert.False(viewModel.IsLoadingMore);
        Assert.Equal("next-1", harness.Api.RequestCursors[1]);

        await viewModel.RetryLoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(2, viewModel.Items.Count);
        Assert.Null(viewModel.NextCursor);
        Assert.False(viewModel.CanLoadMore);
        Assert.Null(viewModel.LoadMoreError);
        Assert.False(viewModel.ShowLoadMoreError);
        Assert.Equal("next-1", harness.Api.RequestCursors[2]);
        Assert.Equal("next-1", harness.Api.RequestCursors[1]);
    }

    [Fact]
    public async Task InitializeAsync_LoadFailure_ShowsErrorAndRetryLoads()
    {
        using var harness = new Harness();
        harness.Api.Requests = (_, _, _) => Task.FromException<PagedResponse<SupportRequestSummaryResponse>>(
            SupportTestData.ApiError(HttpStatusCode.TooManyRequests));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.ShowError);
        Assert.Equal(RateLimitText, viewModel.LoadError);
        Assert.False(viewModel.ShowList);
        Assert.False(viewModel.ShowEmptyState);
        Assert.Empty(viewModel.Items);

        harness.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([SupportTestData.Summary(RequestId)]));

        await viewModel.RetryCommand.ExecuteAsync(null);

        Assert.False(viewModel.ShowError);
        Assert.Null(viewModel.LoadError);
        Assert.Single(viewModel.Items);
        Assert.True(viewModel.ShowList);
        Assert.Equal(2, harness.Api.RequestCursors.Count);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_ShowsSignInGate()
    {
        using var harness = new Harness();
        harness.Api.Requests = (_, _, _) => Task.FromException<PagedResponse<SupportRequestSummaryResponse>>(
            SupportTestData.ApiError(HttpStatusCode.Unauthorized));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.False(viewModel.IsSignedIn);
        Assert.True(viewModel.IsSessionExpired);
        Assert.True(viewModel.ShowGate);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(viewModel.LoadError);
        Assert.False(viewModel.ShowError);
        Assert.Empty(viewModel.Items);
    }

    [Fact]
    public async Task LoadMoreUnauthorized_ShowsSignInGateAndClearsList()
    {
        using var harness = new Harness();
        var first = SupportTestData.Summary(RequestId);
        harness.Api.Requests = (cursor, _, _) => cursor is null
            ? Task.FromResult(SupportTestData.Page([first], "next-1"))
            : Task.FromException<PagedResponse<SupportRequestSummaryResponse>>(
                SupportTestData.ApiError(HttpStatusCode.Unauthorized));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();
        await viewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsSignedIn);
        Assert.True(viewModel.IsSessionExpired);
        Assert.True(viewModel.ShowGate);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Empty(viewModel.Items);
        Assert.False(viewModel.IsLoadingMore);
    }

    [Fact]
    public async Task InitializeAsync_AccountSwitch_ClearsPreviousRowsBeforeLoadingNewAccount()
    {
        using var harness = new Harness();
        harness.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([SupportTestData.Summary(RequestId)], "c1"));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.Single(viewModel.Items);
        Assert.Equal("c1", viewModel.NextCursor);

        await harness.SwitchAccountAsync();

        harness.Api.Requests = (_, _, _) => Task.FromException<PagedResponse<SupportRequestSummaryResponse>>(
            SupportTestData.ApiError(HttpStatusCode.TooManyRequests));

        await viewModel.InitializeAsync();

        Assert.True(viewModel.IsSignedIn);
        Assert.Empty(viewModel.Items);
        Assert.Null(viewModel.NextCursor);
        Assert.False(viewModel.CanLoadMore);
        Assert.True(viewModel.ShowError);
        Assert.Equal(RateLimitText, viewModel.LoadError);
        Assert.Equal(2, harness.Api.RequestCursors.Count);
    }

    /// <summary>
    /// Собранный экран: сессия, подменённый клиент и ViewModel.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(bool authenticated = true)
        {
            if (authenticated)
            {
                Store.Tokens = new StoredTokens("access-1", "refresh-1");
            }

            Session = new TokenSession(Store);
            ViewModel = new SupportHistoryViewModel(Api, Session);
        }

        public FakeSupportApi Api { get; } = new();

        public FakeSupportTokenStore Store { get; } = new();

        public TokenSession Session { get; }

        public SupportHistoryViewModel ViewModel { get; }

        public async Task SwitchAccountAsync()
        {
            await Session.ClearAsync();
            await Session.ApplyAsync(SupportTestData.Pair("b"));
        }

        public void Dispose() => Session.Dispose();
    }
}
