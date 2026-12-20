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
/// Проверки страницы обращения поддержки для чтения: загрузка, «не найдено», отметка
/// прочтения, гейт входа и сброс при смене аккаунта.
/// </summary>
/// <remarks>
/// Композера здесь нет: страница только читает обращение, а отметка прочтения не должна
/// мешать показу переписки даже при своём сбое.
/// </remarks>
public sealed class SupportRequestViewModelTests
{
    private static readonly Guid RequestId = SupportTestData.RequestId;
    private static readonly Guid MessageId = SupportTestData.MessageId;
    private static readonly Guid OtherMessageId = SupportTestData.OtherMessageId;
    private static readonly DateTimeOffset FirstMessageAt = SupportTestData.FirstMessageAt;

    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string RateLimitText =
        "Слишком много запросов. Подождите минуту и повторите.";

    [Fact]
    public async Task LoadAsync_Success_ShowsReadOnlyConversation()
    {
        using var harness = new Harness();
        var detail = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Payment,
            hasUnread: false,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
                SupportTestData.Message(OtherMessageId, "Ответ", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Request = (_, _) => Task.FromResult(detail);

        var viewModel = harness.ViewModel;

        await viewModel.LoadAsync(RequestId);

        Assert.True(viewModel.IsSignedIn);
        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.IsNotFound);
        Assert.False(viewModel.IsClosed);
        Assert.True(viewModel.IsReadOnly);
        Assert.Equal(RequestId, viewModel.RequestId);
        Assert.Equal("Оплата", viewModel.TopicLabel);
        Assert.Equal("Ожидает ответа клиента", viewModel.StatusLabel);
        Assert.Equal(2, viewModel.Messages.Count);
        Assert.Equal("Вопрос", viewModel.Messages[0].Body);
        Assert.Equal("Вы", viewModel.Messages[0].AuthorLabel);
        Assert.True(viewModel.Messages[0].IsCustomer);
        Assert.Equal("Ответ", viewModel.Messages[1].Body);
        Assert.Equal("Поддержка", viewModel.Messages[1].AuthorLabel);
        Assert.False(viewModel.Messages[1].IsCustomer);
        Assert.Equal(
            SupportText.MessageTime(FirstMessageAt, TimeZoneInfo.Local),
            viewModel.Messages[0].TimeText);
        Assert.Equal(RequestId, Assert.Single(harness.Api.GetRequestCalls));
        Assert.Empty(harness.Api.MarkReadCalls);
    }

    [Fact]
    public async Task LoadAsync_ClosedRequest_ShowsClosedStatus()
    {
        using var harness = new Harness();
        var detail = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.Closed,
            SupportTopic.Account,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Request = (_, _) => Task.FromResult(detail);

        var viewModel = harness.ViewModel;

        await viewModel.LoadAsync(RequestId);

        Assert.True(viewModel.IsClosed);
        Assert.True(viewModel.IsReadOnly);
        Assert.True(viewModel.ShowContent);
        Assert.Equal("Закрыто", viewModel.StatusLabel);
        Assert.Equal("Аккаунт", viewModel.TopicLabel);
        Assert.Single(viewModel.Messages);
    }

    [Fact]
    public async Task LoadAsync_NotFound_ShowsNotFoundWithoutRetry()
    {
        using var harness = new Harness();
        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            SupportTestData.ApiError(HttpStatusCode.NotFound, ApiErrorCodes.Support.NotFound));

        var viewModel = harness.ViewModel;

        await viewModel.LoadAsync(RequestId);

        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.IsNotFound);
        Assert.True(viewModel.ShowNotFound);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.ShowRetry);
        Assert.False(viewModel.ShowContent);
        Assert.Equal("Обращение не найдено.", viewModel.LoadError);
        Assert.Null(viewModel.TopicLabel);
        Assert.Null(viewModel.StatusLabel);
        Assert.False(viewModel.IsClosed);
        Assert.Empty(viewModel.Messages);

        await viewModel.RetryCommand.ExecuteAsync(null);

        Assert.Single(harness.Api.GetRequestCalls);
    }

    [Fact]
    public async Task LoadAsync_Unread_MarksReadOnceForSameConversationState()
    {
        using var harness = new Harness();
        var detail = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            hasUnread: true,
            messages:
            [
                SupportTestData.Message(MessageId, "Ответ", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Request = (_, _) => Task.FromResult(detail);

        var viewModel = harness.ViewModel;

        await viewModel.LoadAsync(RequestId);

        Assert.Equal(RequestId, Assert.Single(harness.Api.MarkReadCalls));
        Assert.True(viewModel.ShowContent);

        // Повторное чтение того же состояния не шлёт второй POST.
        await viewModel.LoadAsync(RequestId);

        Assert.Single(harness.Api.MarkReadCalls);
        Assert.Equal(2, harness.Api.GetRequestCalls.Count);
    }

    [Fact]
    public async Task LoadAsync_MarkReadFailure_DoesNotBlockConversation()
    {
        using var harness = new Harness();
        var detail = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            hasUnread: true,
            messages:
            [
                SupportTestData.Message(MessageId, "Ответ", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Request = (_, _) => Task.FromResult(detail);
        harness.Api.MarkRead = (_, _) => Task.FromException(new HttpRequestException("offline"));

        var viewModel = harness.ViewModel;

        await viewModel.LoadAsync(RequestId);

        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.Null(viewModel.LoadError);
        Assert.Single(viewModel.Messages);
        Assert.Equal(RequestId, Assert.Single(harness.Api.MarkReadCalls));
    }

    [Fact]
    public async Task LoadAsync_Unauthorized_ShowsSignInGate()
    {
        using var harness = new Harness();
        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            SupportTestData.ApiError(HttpStatusCode.Unauthorized));

        var viewModel = harness.ViewModel;

        await viewModel.LoadAsync(RequestId);

        Assert.False(viewModel.IsSignedIn);
        Assert.True(viewModel.IsSessionExpired);
        Assert.True(viewModel.ShowGate);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(viewModel.LoadError);
        Assert.False(viewModel.ShowError);
    }

    [Fact]
    public async Task LoadAsync_WithoutSession_ShowsGateAndMakesNoRequest()
    {
        using var harness = new Harness(authenticated: false);

        var viewModel = harness.ViewModel;

        await viewModel.LoadAsync(RequestId);

        Assert.False(viewModel.IsSignedIn);
        Assert.True(viewModel.ShowGate);
        Assert.Empty(harness.Api.GetRequestCalls);
        Assert.Empty(harness.Api.MarkReadCalls);
    }

    [Fact]
    public async Task RetryCommand_AfterFailure_LoadsConversation()
    {
        using var harness = new Harness();
        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            new HttpRequestException("offline"));

        var viewModel = harness.ViewModel;

        await viewModel.LoadAsync(RequestId);

        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.ShowError);
        Assert.True(viewModel.ShowRetry);
        Assert.Equal(NetworkText, viewModel.LoadError);
        Assert.False(viewModel.IsNotFound);

        var detail = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Request = (_, _) => Task.FromResult(detail);

        await viewModel.RetryCommand.ExecuteAsync(null);

        Assert.False(viewModel.ShowError);
        Assert.Null(viewModel.LoadError);
        Assert.True(viewModel.ShowContent);
        Assert.Single(viewModel.Messages);
        Assert.Equal(2, harness.Api.GetRequestCalls.Count);
    }

    [Fact]
    public async Task LoadAsync_AccountSwitch_ForgetsPreviousConversation()
    {
        using var harness = new Harness();
        var detail = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Payment,
            messages:
            [
                SupportTestData.Message(MessageId, "Старый аккаунт", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Request = (_, _) => Task.FromResult(detail);

        var viewModel = harness.ViewModel;

        await viewModel.LoadAsync(RequestId);

        Assert.Single(viewModel.Messages);

        await harness.SwitchAccountAsync();

        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            SupportTestData.ApiError(HttpStatusCode.TooManyRequests));

        await viewModel.LoadAsync(RequestId);

        Assert.True(viewModel.IsSignedIn);
        Assert.Empty(viewModel.Messages);
        Assert.Null(viewModel.TopicLabel);
        Assert.Null(viewModel.StatusLabel);
        Assert.False(viewModel.IsClosed);
        Assert.True(viewModel.ShowError);
        Assert.Equal(RateLimitText, viewModel.LoadError);
        Assert.Equal(2, harness.Api.GetRequestCalls.Count);
    }

    [Fact]
    public async Task LoadAsync_Hidden_DoesNotMarkReadAndVisibleAgainMarks()
    {
        using var harness = new Harness();
        var detail = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            hasUnread: true,
            messages:
            [
                SupportTestData.Message(MessageId, "Ответ", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Request = (_, _) => Task.FromResult(detail);

        var viewModel = harness.ViewModel;

        viewModel.SetVisible(false);

        await viewModel.LoadAsync(RequestId);

        Assert.Empty(harness.Api.MarkReadCalls);
        Assert.True(viewModel.ShowContent);

        viewModel.SetVisible(true);

        await viewModel.LoadAsync(RequestId);

        Assert.Equal(RequestId, Assert.Single(harness.Api.MarkReadCalls));
    }

    [Fact]
    public async Task LoadAsync_PageHidesBeforeResponse_DoesNotMarkReadAndVisibleAgainMarks()
    {
        using var harness = new Harness();
        var detail = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            hasUnread: true,
            messages:
            [
                SupportTestData.Message(MessageId, "Ответ", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        var gate = new TaskCompletionSource<SupportRequestDetailResponse>();
        harness.Api.Request = (_, _) => gate.Task;

        var viewModel = harness.ViewModel;

        var load = viewModel.LoadAsync(RequestId);

        viewModel.SetVisible(false);
        gate.SetResult(detail);

        await load;

        Assert.Empty(harness.Api.MarkReadCalls);
        Assert.True(viewModel.ShowContent);

        harness.Api.Request = (_, _) => Task.FromResult(detail);
        viewModel.SetVisible(true);

        await viewModel.LoadAsync(RequestId);

        Assert.Equal(RequestId, Assert.Single(harness.Api.MarkReadCalls));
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
            ViewModel = new SupportRequestViewModel(Api, Session);
        }

        public FakeSupportApi Api { get; } = new();

        public FakeSupportTokenStore Store { get; } = new();

        public TokenSession Session { get; }

        public SupportRequestViewModel ViewModel { get; }

        public async Task SwitchAccountAsync()
        {
            await Session.ClearAsync();
            await Session.ApplyAsync(SupportTestData.Pair("b"));
        }

        public void Dispose() => Session.Dispose();
    }
}
