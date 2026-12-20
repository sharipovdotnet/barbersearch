using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.ViewModels.Support;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки экрана «Сообщения»: гейт входа, активное обращение, опрос, закрытие,
/// отправка и создание, повтор с тем же ключом и уход данных при смене аккаунта.
/// </summary>
/// <remarks>
/// Опрос проверяется <see cref="MessagesViewModel.PollAsync"/> без таймеров: страница зовёт
/// его по своему расписанию. Сеть подменена <see cref="FakeSupportApi"/>, поэтому видно и
/// число запросов, и что именно ушло с ключом идемпотентности.
/// </remarks>
public sealed class MessagesViewModelTests
{
    private static readonly Guid RequestId = SupportTestData.RequestId;
    private static readonly Guid OtherRequestId = SupportTestData.OtherRequestId;
    private static readonly Guid MessageId = SupportTestData.MessageId;
    private static readonly Guid OtherMessageId = SupportTestData.OtherMessageId;
    private static readonly DateTimeOffset FirstMessageAt = SupportTestData.FirstMessageAt;
    private static readonly DateTimeOffset SecondMessageAt = SupportTestData.SecondMessageAt;

    private static readonly SupportTopic[] ExpectedTopics =
    [
        SupportTopic.Booking,
        SupportTopic.Payment,
        SupportTopic.Account,
        SupportTopic.Other,
    ];

    private static readonly string[] ExpectedTopicLabels = ["Запись", "Оплата", "Аккаунт", "Другое"];

    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string RateLimitText =
        "Слишком много запросов. Подождите минуту и повторите.";
    private const string LoadErrorText = "Не удалось загрузить обращения.";
    private const string MessageTooLongText =
        "Слишком длинное сообщение: максимум 2000 символов.";

    [Fact]
    public async Task InitializeAsync_WithoutSession_ShowsGateAndMakesNoRequests()
    {
        using var harness = new Harness(authenticated: false);

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.PollAsync();

        Assert.False(harness.ViewModel.IsSignedIn);
        Assert.True(harness.ViewModel.ShowGate);
        Assert.Equal(0, harness.Api.ActiveCalls);
        Assert.Empty(harness.Api.GetRequestCalls);
        Assert.Empty(harness.Api.CreateCalls);
        Assert.Empty(harness.Api.SendCalls);
        Assert.Empty(harness.Api.MarkReadCalls);
    }

    [Fact]
    public async Task InitializeAsync_NoActiveRequest_ShowsIntroWithTopicPicker()
    {
        using var harness = new Harness();

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsSignedIn);
        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.ShowIntro);
        Assert.False(viewModel.ShowThread);
        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.ShowComposer);
        Assert.True(viewModel.ShowTopicPicker);
        Assert.Equal(SupportTopic.Other, viewModel.SelectedTopic);
        Assert.Equal(4, viewModel.TopicOptions.Count);
        Assert.Equal(
            ExpectedTopics,
            viewModel.TopicOptions.Select(option => option.Topic));
        Assert.Equal(
            ExpectedTopicLabels,
            viewModel.TopicOptions.Select(option => option.Label));
        Assert.True(viewModel.TopicOptions.Single(option => option.Topic == SupportTopic.Other).IsSelected);
        Assert.Empty(viewModel.Messages);
        Assert.Equal(1, harness.Api.ActiveCalls);

        await viewModel.PollAsync();

        Assert.Equal(1, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task InitializeAsync_ActiveRequest_ShowsThreadAndLabels()
    {
        using var harness = new Harness();
        var detail = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Payment,
            hasUnread: false,
            messages:
            [
                SupportTestData.Message(MessageId, "Здравствуйте", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(detail);

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsSignedIn);
        Assert.True(viewModel.IsActiveChatOpen);
        Assert.False(viewModel.IsClosedView);
        Assert.False(viewModel.ShowIntro);
        Assert.True(viewModel.ShowThread);
        Assert.True(viewModel.ShowComposer);
        Assert.False(viewModel.ShowTopicPicker);
        Assert.Equal("Оплата", viewModel.VisibleTopicLabel);
        Assert.Equal("Ожидает ответа клиента", viewModel.VisibleStatusLabel);

        var message = Assert.Single(viewModel.Messages);

        Assert.Equal(MessageId, message.Id);
        Assert.Equal("Здравствуйте", message.Body);
        Assert.Equal("Поддержка", message.AuthorLabel);
        Assert.False(message.IsCustomer);
        Assert.Equal(SupportText.MessageTime(FirstMessageAt, TimeZoneInfo.Local), message.TimeText);
        Assert.Empty(harness.Api.MarkReadCalls);
    }

    [Fact]
    public async Task PollAsync_Unread_IsMarkedReadOnceAndAgainOnlyAfterNewMessage()
    {
        using var harness = new Harness();
        var first = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            hasUnread: true,
            messages:
            [
                SupportTestData.Message(MessageId, "Первый ответ", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        var stale = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            hasUnread: true,
            messages:
            [
                SupportTestData.Message(MessageId, "Первый ответ", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        var newer = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            hasUnread: true,
            messages:
            [
                SupportTestData.Message(MessageId, "Первый ответ", SupportMessageSender.Operator, FirstMessageAt),
                SupportTestData.Message(OtherMessageId, "Второй ответ", SupportMessageSender.Operator, SecondMessageAt),
            ],
            lastMessageAt: SecondMessageAt);
        var responses = new Queue<SupportRequestDetailResponse?>([first, stale, newer]);
        harness.Api.Active = _ => Task.FromResult(responses.Dequeue());

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.Single(harness.Api.MarkReadCalls);
        Assert.Equal(RequestId, harness.Api.MarkReadCalls[0]);

        // Тот же непрочитанный ответ сервера после отметки не вызывает второй POST.
        await viewModel.PollAsync();

        Assert.Single(harness.Api.MarkReadCalls);

        // Новое сообщение меняет ленту и снова требует отметки прочтения.
        await viewModel.PollAsync();

        Assert.Equal(2, harness.Api.MarkReadCalls.Count);
        Assert.All(harness.Api.MarkReadCalls, id => Assert.Equal(RequestId, id));
        Assert.Equal(2, viewModel.Messages.Count);
    }

    [Fact]
    public async Task PollAsync_UnchangedThread_DoesNotRaiseCollectionChanged()
    {
        using var harness = new Harness();
        var initial = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Первое", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        var same = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Первое", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        var appended = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Первое", SupportMessageSender.Customer, FirstMessageAt),
                SupportTestData.Message(OtherMessageId, "Второе", SupportMessageSender.Customer, SecondMessageAt),
            ],
            lastMessageAt: SecondMessageAt);
        var responses = new Queue<SupportRequestDetailResponse?>([initial, same, appended]);
        harness.Api.Active = _ => Task.FromResult(responses.Dequeue());

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var changes = 0;
        viewModel.Messages.CollectionChanged += (_, _) => changes++;

        await viewModel.PollAsync();

        Assert.Equal(0, changes);
        Assert.Single(viewModel.Messages);

        await viewModel.PollAsync();

        // Новое сообщение добавляется одной операцией, а не пересборкой коллекции.
        Assert.Equal(1, changes);
        Assert.Equal(2, viewModel.Messages.Count);
    }

    [Fact]
    public async Task PollAsync_RequestClosedBySupport_ShowsReadOnlyClosedConversation()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Payment,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var closed = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.Closed,
            SupportTopic.Payment,
            hasUnread: true,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
                SupportTestData.Message(OtherMessageId, "Ответ", SupportMessageSender.Operator, SecondMessageAt),
            ],
            lastMessageAt: SecondMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        harness.Api.Request = (_, _) => Task.FromResult(closed);

        await viewModel.PollAsync();

        Assert.Equal(RequestId, Assert.Single(harness.Api.GetRequestCalls));
        Assert.True(viewModel.IsClosedView);
        Assert.True(viewModel.IsReadOnly);
        Assert.False(viewModel.IsActiveChatOpen);
        Assert.False(viewModel.ShowIntro);
        Assert.False(viewModel.ShowComposer);
        Assert.True(viewModel.ShowThread);
        Assert.True(viewModel.ShowClosedActions);
        Assert.Equal("Закрыто", viewModel.VisibleStatusLabel);
        Assert.Equal("Оплата", viewModel.VisibleTopicLabel);
        Assert.Equal(2, viewModel.Messages.Count);
        Assert.Equal(RequestId, Assert.Single(harness.Api.MarkReadCalls));

        // Закрытое обращение больше не опрашивается и повторно не отмечается.
        var calls = harness.Api.ActiveCalls;

        await viewModel.PollAsync();

        Assert.Equal(calls, harness.Api.ActiveCalls);
        Assert.Single(harness.Api.MarkReadCalls);
    }

    [Fact]
    public async Task PollAsync_ClosedLookupNotFound_ClearsConversationAndShowsIntro()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            SupportTestData.ApiError(HttpStatusCode.NotFound, ApiErrorCodes.Support.NotFound));

        await viewModel.PollAsync();

        Assert.Equal(RequestId, Assert.Single(harness.Api.GetRequestCalls));
        Assert.False(viewModel.IsActiveChatOpen);
        Assert.False(viewModel.IsClosedView);
        Assert.True(viewModel.ShowIntro);
        Assert.Empty(viewModel.Messages);
        Assert.Null(viewModel.LoadError);
        Assert.False(viewModel.ShowLoadError);
    }

    [Fact]
    public async Task PollAsync_NetworkFailure_KeepsThreadAndShowsNoError()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Ответ", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            new HttpRequestException("offline"));

        await viewModel.PollAsync();

        Assert.True(viewModel.ShowThread);
        Assert.Single(viewModel.Messages);
        Assert.Equal("Ожидает ответа клиента", viewModel.VisibleStatusLabel);
        Assert.Null(viewModel.LoadError);
        Assert.False(viewModel.ShowLoadError);
        Assert.Null(viewModel.MessageError);
        Assert.Null(viewModel.Notice);
    }

    [Fact]
    public async Task PollAsync_ClosedLookupNetworkFailure_KeepsThreadSilently()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            new HttpRequestException("offline"));

        await viewModel.PollAsync();

        Assert.True(viewModel.IsActiveChatOpen);
        Assert.True(viewModel.ShowThread);
        Assert.Single(viewModel.Messages);
        Assert.Null(viewModel.LoadError);
    }

    [Fact]
    public async Task PollAsync_OverlappingCall_DoesNotStartSecondRequest()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var gate = new TaskCompletionSource<SupportRequestDetailResponse?>();
        harness.Api.Active = _ => gate.Task;

        var calls = harness.Api.ActiveCalls;
        var first = viewModel.PollAsync();
        var second = viewModel.PollAsync();

        Assert.Equal(calls + 1, harness.Api.ActiveCalls);

        gate.SetResult(active);

        await Task.WhenAll(first, second);

        Assert.Equal(calls + 1, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task PollAsync_WhileSubmitting_DoesNotStartRequest()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var response = new TaskCompletionSource<SupportMessageResponse>();
        harness.Api.Send = (_, _, _) => response.Task;
        viewModel.Draft = "Новое сообщение";

        var send = viewModel.SubmitAsync();

        Assert.True(viewModel.IsSubmitting);

        var calls = harness.Api.ActiveCalls;

        await viewModel.PollAsync();

        Assert.Equal(calls, harness.Api.ActiveCalls);

        response.SetResult(SupportTestData.Message(OtherMessageId, "Новое сообщение"));

        Assert.True(await send);
        Assert.False(viewModel.IsSubmitting);
    }

    [Fact]
    public async Task PollAsync_Unauthorized_ShowsSignInGate()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            SupportTestData.ApiError(HttpStatusCode.Unauthorized));

        await viewModel.PollAsync();

        Assert.False(viewModel.IsSignedIn);
        Assert.True(viewModel.IsSessionExpired);
        Assert.True(viewModel.ShowGate);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.False(viewModel.IsSubmitting);
    }

    [Fact]
    public async Task PollResponseAfterMutation_DoesNotOverwriteNewerThread()
    {
        using var harness = new Harness();
        var initial = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Ответ", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(initial);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var gate = new TaskCompletionSource<SupportRequestDetailResponse?>();
        harness.Api.Active = _ => gate.Task;

        var poll = viewModel.PollAsync();
        var sent = SupportTestData.Message(OtherMessageId, "Моё сообщение", SupportMessageSender.Customer, SecondMessageAt);
        harness.Api.Send = (_, _, _) => Task.FromResult(sent);
        viewModel.Draft = "Моё сообщение";

        var submit = viewModel.SubmitAsync();

        gate.SetResult(initial);

        await Task.WhenAll(poll, submit);

        Assert.Equal(2, viewModel.Messages.Count);
        Assert.Contains(viewModel.Messages, item => item.Id == OtherMessageId);
        Assert.Equal("Ожидает ответа поддержки", viewModel.VisibleStatusLabel);
        Assert.Equal(string.Empty, viewModel.Draft);
    }

    [Fact]
    public async Task InitializeAsync_LoadFailure_ShowsErrorAndRetryLoads()
    {
        using var harness = new Harness();
        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            new HttpRequestException("offline"));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.ShowLoadError);
        Assert.Equal(NetworkText, viewModel.LoadError);
        Assert.False(viewModel.ShowThread);
        Assert.False(viewModel.ShowComposer);

        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);

        await viewModel.RetryLoadCommand.ExecuteAsync(null);

        Assert.Null(viewModel.LoadError);
        Assert.False(viewModel.ShowLoadError);
        Assert.True(viewModel.ShowThread);
        Assert.Single(viewModel.Messages);
        Assert.Equal(2, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_ShowsSignInGateWithoutError()
    {
        using var harness = new Harness();
        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            SupportTestData.ApiError(HttpStatusCode.Unauthorized));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.False(viewModel.IsSignedIn);
        Assert.True(viewModel.IsSessionExpired);
        Assert.True(viewModel.ShowGate);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(viewModel.LoadError);
        Assert.False(viewModel.IsLoading);
    }

    [Fact]
    public async Task SendCommand_ActiveRequestSuccess_AppendsMessageAndClearsDraft()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Ответ", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);
        var sent = SupportTestData.Message(OtherMessageId, "Привет", SupportMessageSender.Customer, SecondMessageAt);
        harness.Api.Send = (_, _, _) => Task.FromResult(sent);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.Draft = "  Привет  ";

        Assert.True(viewModel.CanSend);

        await viewModel.SendCommand.ExecuteAsync(null);

        var call = Assert.Single(harness.Api.SendCalls);

        Assert.Equal(RequestId, call.RequestId);
        Assert.Equal("Привет", call.Body);
        Assert.False(string.IsNullOrWhiteSpace(call.ClientMessageId));
        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.False(viewModel.IsSubmitting);
        Assert.False(viewModel.CanSend);
        Assert.Equal(2, viewModel.Messages.Count);
        Assert.Equal("Привет", viewModel.Messages[^1].Body);
        Assert.True(viewModel.Messages[^1].IsCustomer);
        Assert.Equal("Ожидает ответа поддержки", viewModel.VisibleStatusLabel);
    }

    [Fact]
    public async Task SendCommand_CreateRequestSuccess_OpensNewActiveConversation()
    {
        using var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        var created = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Payment,
            messages:
            [
                SupportTestData.Message(MessageId, "Первое сообщение", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Create = (_, _) => Task.FromResult(created);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.SelectTopicCommand.Execute(viewModel.TopicOptions.Single(option => option.Topic == SupportTopic.Payment));
        viewModel.Draft = "  Первое сообщение ";

        await viewModel.SendCommand.ExecuteAsync(null);

        var call = Assert.Single(harness.Api.CreateCalls);

        Assert.Equal(SupportTopic.Payment, call.Topic);
        Assert.Equal("Первое сообщение", call.Message);
        Assert.False(string.IsNullOrWhiteSpace(call.ClientMessageId));
        Assert.Empty(harness.Api.SendCalls);
        Assert.True(viewModel.IsActiveChatOpen);
        Assert.False(viewModel.ShowIntro);
        Assert.True(viewModel.ShowThread);
        Assert.False(viewModel.ShowTopicPicker);
        Assert.Equal("Оплата", viewModel.VisibleTopicLabel);
        Assert.Single(viewModel.Messages);
        Assert.Equal("Первое сообщение", viewModel.Messages[0].Body);
        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.False(viewModel.IsSubmitting);
    }

    [Fact]
    public async Task SelectTopicCommand_UpdatesSelectedOption()
    {
        using var harness = new Harness();

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var booking = viewModel.TopicOptions.Single(option => option.Topic == SupportTopic.Booking);

        viewModel.SelectTopicCommand.Execute(booking);

        Assert.Equal(SupportTopic.Booking, viewModel.SelectedTopic);
        Assert.True(booking.IsSelected);
        Assert.False(viewModel.TopicOptions.Single(option => option.Topic == SupportTopic.Other).IsSelected);
    }

    [Fact]
    public async Task SendCommand_NetworkFailure_KeepsDraftAndOffersRetry()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);
        harness.Api.Send = (_, _, _) => Task.FromException<SupportMessageResponse>(
            new HttpRequestException("offline"));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal("Текст", viewModel.Draft);
        Assert.Equal(NetworkText, viewModel.MessageError);
        Assert.True(viewModel.CanRetryMessage);
        Assert.True(viewModel.HasMessageError);
        Assert.True(viewModel.ShowMessageRetry);
        Assert.Null(viewModel.Notice);
        Assert.False(viewModel.IsSubmitting);
        Assert.Single(viewModel.Messages);
        Assert.Single(harness.Api.SendCalls);
    }

    [Fact]
    public async Task SendCommand_TooManyRequests_ShowsRateLimitErrorWithRetry()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(RequestId, messages: []);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);
        harness.Api.Send = (_, _, _) => Task.FromException<SupportMessageResponse>(
            SupportTestData.ApiError(HttpStatusCode.TooManyRequests));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(RateLimitText, viewModel.MessageError);
        Assert.True(viewModel.CanRetryMessage);
        Assert.Equal("Текст", viewModel.Draft);
    }

    [Fact]
    public async Task SendCommand_ServerError_UsesFallbackWithRetry()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(RequestId, messages: []);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);
        harness.Api.Send = (_, _, _) => Task.FromException<SupportMessageResponse>(
            SupportTestData.ApiError(HttpStatusCode.InternalServerError));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal("Не удалось отправить сообщение.", viewModel.MessageError);
        Assert.True(viewModel.CanRetryMessage);
        Assert.Equal("Текст", viewModel.Draft);
    }

    [Fact]
    public async Task SendCommand_CreateNetworkFailure_RetryReusesClientMessageIdAndKeepsDraft()
    {
        using var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        var attempt = 0;
        var ids = new List<string?>();
        var created = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Payment,
            messages:
            [
                SupportTestData.Message(MessageId, "Текст", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Create = (request, _) =>
        {
            ids.Add(request.ClientMessageId);

            return attempt++ == 0
                ? Task.FromException<SupportRequestDetailResponse>(new HttpRequestException("offline"))
                : Task.FromResult(created);
        };

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.SelectTopic(SupportTopic.Payment);
        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(NetworkText, viewModel.MessageError);
        Assert.True(viewModel.CanRetryMessage);
        Assert.Equal("Текст", viewModel.Draft);
        Assert.Single(harness.Api.CreateCalls);

        await viewModel.RetryMessageCommand.ExecuteAsync(null);

        Assert.Equal(2, ids.Count);
        Assert.Equal(ids[0], ids[1]);
        Assert.Equal(2, harness.Api.CreateCalls.Count);
        Assert.Equal("Текст", harness.Api.CreateCalls[1].Message);
        Assert.Equal(SupportTopic.Payment, harness.Api.CreateCalls[1].Topic);
        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.True(viewModel.IsActiveChatOpen);
    }

    [Fact]
    public async Task SendCommand_CreateTopicEdited_UsesNewClientMessageId()
    {
        using var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        var ids = new List<string?>();
        var fail = true;
        harness.Api.Create = (request, _) =>
        {
            ids.Add(request.ClientMessageId);

            if (fail)
            {
                fail = false;

                return Task.FromException<SupportRequestDetailResponse>(new HttpRequestException("offline"));
            }

            return Task.FromResult(SupportTestData.Detail(
                RequestId,
                SupportRequestStatus.AwaitingSupport,
                request.Topic,
                messages:
                [
                    SupportTestData.Message(MessageId, request.Message ?? string.Empty),
                ],
                lastMessageAt: FirstMessageAt));
        };

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.SelectTopic(SupportTopic.Payment);
        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        var firstId = Assert.Single(ids);

        viewModel.SelectTopic(SupportTopic.Account);

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(2, ids.Count);
        Assert.NotEqual(firstId, ids[1]);
        Assert.Equal(SupportTopic.Account, harness.Api.CreateCalls[1].Topic);
        Assert.Equal("Текст", harness.Api.CreateCalls[1].Message);
    }

    [Fact]
    public async Task SendCommand_CreateInvalidStatus_ShowsNoticeReloadsAndKeepsDraft()
    {
        using var harness = new Harness();
        var existing = SupportTestData.Detail(
            OtherRequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Payment,
            messages:
            [
                SupportTestData.Message(MessageId, "Уже есть", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        var activeCalls = 0;
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            activeCalls++ == 0 ? null : existing);
        harness.Api.Create = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            SupportTestData.ApiError(HttpStatusCode.Conflict, ApiErrorCodes.Support.InvalidStatus));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal("Обращение уже изменилось. Обновите переписку.", viewModel.Notice);
        Assert.Null(viewModel.MessageError);
        Assert.False(viewModel.CanRetryMessage);
        Assert.Equal("Текст", viewModel.Draft);
        Assert.True(viewModel.IsActiveChatOpen);
        Assert.Equal("Ожидает ответа клиента", viewModel.VisibleStatusLabel);
        Assert.Equal(2, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task SendCommand_RetryReusesSameClientMessageId()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(RequestId, messages: []);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);
        var attempt = 0;
        var ids = new List<string?>();
        harness.Api.Send = (_, request, _) =>
        {
            ids.Add(request.ClientMessageId);

            return attempt++ == 0
                ? Task.FromException<SupportMessageResponse>(new HttpRequestException("offline"))
                : Task.FromResult(SupportTestData.Message(MessageId, "Текст"));
        };

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.True(viewModel.CanRetryMessage);

        await viewModel.RetryMessageCommand.ExecuteAsync(null);

        Assert.Equal(2, ids.Count);
        Assert.Equal(ids[0], ids[1]);
        Assert.False(string.IsNullOrWhiteSpace(ids[0]));
        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.Null(viewModel.MessageError);
        Assert.False(viewModel.CanRetryMessage);
    }

    [Fact]
    public async Task SendCommand_EditedDraft_UsesNewClientMessageId()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(RequestId, messages: []);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);
        var ids = new List<string?>();
        var fail = true;
        harness.Api.Send = (_, request, _) =>
        {
            ids.Add(request.ClientMessageId);

            if (fail)
            {
                fail = false;

                return Task.FromException<SupportMessageResponse>(new HttpRequestException("offline"));
            }

            return Task.FromResult(SupportTestData.Message(MessageId, request.Body ?? string.Empty));
        };

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.Draft = "Первый текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        var firstId = Assert.Single(ids);

        viewModel.Draft = "Другой текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(2, ids.Count);
        Assert.NotEqual(firstId, ids[1]);
        Assert.Equal("Другой текст", harness.Api.SendCalls[1].Body);
    }

    [Fact]
    public async Task SendCommand_DuplicateMessageId_IsNotAddedTwice()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            messages:
            [
                SupportTestData.Message(MessageId, "Старое", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);
        harness.Api.Send = (_, _, _) => Task.FromResult(
            SupportTestData.Message(MessageId, "Старое", SupportMessageSender.Customer, FirstMessageAt));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.Draft = "Старое";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Single(viewModel.Messages);
    }

    [Fact]
    public async Task SendCommand_CreateAlreadyActive_ShowsNoticeReloadsAndKeepsDraft()
    {
        using var harness = new Harness();
        var existing = SupportTestData.Detail(
            OtherRequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Account,
            messages:
            [
                SupportTestData.Message(MessageId, "Уже есть", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        var activeCalls = 0;
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            activeCalls++ == 0 ? null : existing);
        harness.Api.Create = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            SupportTestData.ApiError(HttpStatusCode.Conflict, ApiErrorCodes.Support.AlreadyActive));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.SelectTopic(SupportTopic.Account);
        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal("У вас уже есть активное обращение. Открываем его.", viewModel.Notice);
        Assert.Null(viewModel.MessageError);
        Assert.False(viewModel.CanRetryMessage);
        Assert.Equal("Текст", viewModel.Draft);
        Assert.True(viewModel.IsActiveChatOpen);
        Assert.Equal("Аккаунт", viewModel.VisibleTopicLabel);
        Assert.Single(viewModel.Messages);
        Assert.Equal(2, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task SendCommand_ActiveClosed_ShowsNoticeReloadsClosedReadOnlyAndKeepsDraft()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Payment,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);
        harness.Api.Send = (_, _, _) => Task.FromException<SupportMessageResponse>(
            SupportTestData.ApiError(HttpStatusCode.Conflict, ApiErrorCodes.Support.Closed));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var closed = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.Closed,
            SupportTopic.Payment,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
                SupportTestData.Message(OtherMessageId, "Итог", SupportMessageSender.Operator, SecondMessageAt),
            ],
            lastMessageAt: SecondMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        harness.Api.Request = (_, _) => Task.FromResult(closed);
        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(
            "Обращение закрыто. Начните новое, чтобы написать снова.",
            viewModel.Notice);
        Assert.Null(viewModel.MessageError);
        Assert.False(viewModel.CanRetryMessage);
        Assert.Equal("Текст", viewModel.Draft);
        Assert.True(viewModel.IsClosedView);
        Assert.True(viewModel.IsReadOnly);
        Assert.False(viewModel.IsActiveChatOpen);
        Assert.Equal("Закрыто", viewModel.VisibleStatusLabel);
        Assert.Equal(2, viewModel.Messages.Count);
        Assert.Equal(2, harness.Api.ActiveCalls);
        Assert.Equal(RequestId, Assert.Single(harness.Api.GetRequestCalls));
    }

    [Fact]
    public async Task SendCommand_InvalidStatus_ShowsNoticeAndReloadsConversation()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);
        harness.Api.Send = (_, _, _) => Task.FromException<SupportMessageResponse>(
            SupportTestData.ApiError(HttpStatusCode.Conflict, ApiErrorCodes.Support.InvalidStatus));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var updated = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
                SupportTestData.Message(OtherMessageId, "Ответ", SupportMessageSender.Operator, SecondMessageAt),
            ],
            lastMessageAt: SecondMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(updated);
        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal("Обращение уже изменилось. Обновите переписку.", viewModel.Notice);
        Assert.Null(viewModel.MessageError);
        Assert.False(viewModel.CanRetryMessage);
        Assert.Equal("Текст", viewModel.Draft);
        Assert.Equal("Ожидает ответа клиента", viewModel.VisibleStatusLabel);
        Assert.Equal(2, viewModel.Messages.Count);
        Assert.Equal(2, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task SendCommand_NotFound_ShowsErrorWithoutRetryReloadsAndKeepsDraft()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);
        harness.Api.Send = (_, _, _) => Task.FromException<SupportMessageResponse>(
            SupportTestData.ApiError(HttpStatusCode.NotFound, ApiErrorCodes.Support.NotFound));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            SupportTestData.ApiError(HttpStatusCode.NotFound, ApiErrorCodes.Support.NotFound));
        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal("Обращение не найдено.", viewModel.MessageError);
        Assert.False(viewModel.CanRetryMessage);
        Assert.Null(viewModel.Notice);
        Assert.Equal("Текст", viewModel.Draft);
        Assert.Equal(2, harness.Api.ActiveCalls);
        Assert.Equal(RequestId, Assert.Single(harness.Api.GetRequestCalls));
        Assert.True(viewModel.ShowIntro);
        Assert.Empty(viewModel.Messages);
    }

    [Fact]
    public async Task SendCommand_Unauthorized_ShowsGateAndForgetsAccountState()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);
        harness.Api.Send = (_, _, _) => Task.FromException<SupportMessageResponse>(
            SupportTestData.ApiError(HttpStatusCode.Unauthorized));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsSignedIn);
        Assert.True(viewModel.IsSessionExpired);
        Assert.True(viewModel.ShowGate);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.False(viewModel.IsSubmitting);
        Assert.Empty(viewModel.Messages);
    }

    [Fact]
    public async Task SendCommand_TooLongDraft_ValidatesBeforeSending()
    {
        using var harness = new Harness();

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var draft = new string('а', SupportText.MessageMaxLength + 1);
        viewModel.Draft = draft;

        Assert.True(viewModel.CanSend);

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(MessageTooLongText, viewModel.MessageError);
        Assert.False(viewModel.CanRetryMessage);
        Assert.Equal(draft, viewModel.Draft);
        Assert.Empty(harness.Api.CreateCalls);
        Assert.Empty(harness.Api.SendCalls);
    }

    [Fact]
    public async Task SendCommand_BlankDraft_DoesNothing()
    {
        using var harness = new Harness();

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.Draft = "   ";

        Assert.False(viewModel.CanSend);

        Assert.False(await viewModel.SubmitAsync());
        Assert.Null(viewModel.MessageError);
        Assert.Empty(harness.Api.CreateCalls);
        Assert.Empty(harness.Api.SendCalls);
    }

    [Fact]
    public async Task SendCommand_InvalidTopic_ValidatesBeforeSending()
    {
        using var harness = new Harness();

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.SelectedTopic = (SupportTopic)999;
        viewModel.Draft = "Текст";

        Assert.False(await viewModel.SubmitAsync());
        Assert.Equal("Выберите тему обращения.", viewModel.MessageError);
        Assert.False(viewModel.CanRetryMessage);
        Assert.Equal("Текст", viewModel.Draft);
        Assert.Empty(harness.Api.CreateCalls);
        Assert.Empty(harness.Api.SendCalls);
    }

    [Fact]
    public async Task StartNewRequestCommand_ClosedConversation_ReturnsToIntro()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var closed = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.Closed,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        harness.Api.Request = (_, _) => Task.FromResult(closed);

        await viewModel.PollAsync();

        Assert.True(viewModel.IsClosedView);

        var calls = harness.Api.ActiveCalls;
        viewModel.Draft = "Новое обращение";

        await viewModel.StartNewRequestCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsClosedView);
        Assert.False(viewModel.IsReadOnly);
        Assert.True(viewModel.ShowIntro);
        Assert.True(viewModel.ShowTopicPicker);
        Assert.False(viewModel.ShowThread);
        Assert.Empty(viewModel.Messages);
        Assert.Equal(calls, harness.Api.ActiveCalls);
        Assert.Equal("Новое обращение", viewModel.Draft);
    }

    [Fact]
    public async Task InitializeAsync_AccountSwitch_ForgetsPreviousConversationAndDraft()
    {
        using var harness = new Harness();
        var first = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Старый аккаунт", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(first);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.Draft = "Черновик";
        viewModel.SelectTopic(SupportTopic.Payment);

        await harness.SwitchAccountAsync();

        var second = SupportTestData.Detail(
            OtherRequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Account,
            messages:
            [
                SupportTestData.Message(OtherMessageId, "Новый аккаунт", SupportMessageSender.Customer, SecondMessageAt),
            ],
            lastMessageAt: SecondMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(second);

        await viewModel.InitializeAsync();

        Assert.True(viewModel.IsSignedIn);
        Assert.True(viewModel.IsActiveChatOpen);
        Assert.Equal("Аккаунт", viewModel.VisibleTopicLabel);
        Assert.Equal("Новый аккаунт", Assert.Single(viewModel.Messages).Body);
        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.Equal(SupportTopic.Other, viewModel.SelectedTopic);
        Assert.True(viewModel.TopicOptions.Single(option => option.Topic == SupportTopic.Other).IsSelected);
        Assert.Equal(2, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task SendFailure_ThenClosedBySupport_ClearsErrorAndRetry()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Payment,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);
        harness.Api.Send = (_, _, _) => Task.FromException<SupportMessageResponse>(
            new HttpRequestException("offline"));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.NotNull(viewModel.MessageError);
        Assert.True(viewModel.ShowMessageRetry);

        var closed = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.Closed,
            SupportTopic.Payment,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
                SupportTestData.Message(OtherMessageId, "Итог", SupportMessageSender.Operator, SecondMessageAt),
            ],
            lastMessageAt: SecondMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        harness.Api.Request = (_, _) => Task.FromResult(closed);

        await viewModel.PollAsync();

        Assert.True(viewModel.IsClosedView);
        Assert.Null(viewModel.MessageError);
        Assert.False(viewModel.CanRetryMessage);
        Assert.False(viewModel.HasMessageError);
        Assert.False(viewModel.ShowMessageRetry);
        Assert.Equal("Текст", viewModel.Draft);
        Assert.Equal(2, viewModel.Messages.Count);
    }

    [Fact]
    public async Task SendFailure_ThenActiveEndpointReturnsClosed_ClearsErrorAndRetry()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);
        harness.Api.Send = (_, _, _) => Task.FromException<SupportMessageResponse>(
            new HttpRequestException("offline"));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.True(viewModel.ShowMessageRetry);

        var closed = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.Closed,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: SecondMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(closed);

        await viewModel.PollAsync();

        Assert.True(viewModel.IsClosedView);
        Assert.Null(viewModel.MessageError);
        Assert.False(viewModel.CanRetryMessage);
        Assert.False(viewModel.HasMessageError);
        Assert.False(viewModel.ShowMessageRetry);
        Assert.Equal("Текст", viewModel.Draft);
        Assert.Empty(harness.Api.GetRequestCalls);
    }

    [Fact]
    public async Task RetryMessageCommand_InClosedView_DoesNotSendOrCreate()
    {
        using var harness = new Harness();
        var closed = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.Closed,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(closed);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.True(viewModel.IsClosedView);

        // Даже если в закрытом виде осталась старая ошибка, кнопка не показывается и не шлёт запрос.
        viewModel.Draft = "Новое обращение";
        viewModel.MessageError = "Старая ошибка";
        viewModel.CanRetryMessage = true;

        Assert.False(viewModel.HasMessageError);
        Assert.False(viewModel.ShowMessageRetry);

        var activeCalls = harness.Api.ActiveCalls;

        await viewModel.RetryMessageCommand.ExecuteAsync(null);

        Assert.Equal(activeCalls, harness.Api.ActiveCalls);
        Assert.Empty(harness.Api.SendCalls);
        Assert.Empty(harness.Api.CreateCalls);
        Assert.True(viewModel.IsClosedView);
        Assert.Equal("Новое обращение", viewModel.Draft);
    }

    [Fact]
    public async Task PollAsync_PageHidesBeforeResponse_DoesNotMarkReadAndVisibleAgainMarks()
    {
        using var harness = new Harness();
        var initial = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            hasUnread: false,
            messages:
            [
                SupportTestData.Message(MessageId, "Ответ", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(initial);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        Assert.Empty(harness.Api.MarkReadCalls);

        var unread = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            hasUnread: true,
            messages:
            [
                SupportTestData.Message(MessageId, "Ответ", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        var gate = new TaskCompletionSource<SupportRequestDetailResponse?>();
        harness.Api.Active = _ => gate.Task;

        var poll = viewModel.PollAsync();

        viewModel.SetVisible(false);
        gate.SetResult(unread);

        await poll;

        Assert.Empty(harness.Api.MarkReadCalls);
        Assert.True(viewModel.ShowThread);

        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(unread);
        viewModel.SetVisible(true);

        await viewModel.PollAsync();

        Assert.Equal(RequestId, Assert.Single(harness.Api.MarkReadCalls));
    }

    [Fact]
    public async Task InitializeAsync_Hidden_DoesNotMarkReadAndVisibleAgainMarks()
    {
        using var harness = new Harness();
        var unread = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            hasUnread: true,
            messages:
            [
                SupportTestData.Message(MessageId, "Ответ", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(unread);

        var viewModel = harness.ViewModel;

        viewModel.SetVisible(false);

        await viewModel.InitializeAsync();

        Assert.Empty(harness.Api.MarkReadCalls);
        Assert.True(viewModel.ShowThread);

        viewModel.SetVisible(true);

        await viewModel.PollAsync();

        Assert.Equal(RequestId, Assert.Single(harness.Api.MarkReadCalls));
    }

    [Fact]
    public async Task SendCommand_Conflict_ShowsNoticeAndReloadsConversation()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);
        harness.Api.Send = (_, _, _) => Task.FromException<SupportMessageResponse>(
            SupportTestData.ApiError(HttpStatusCode.Conflict, ApiErrorCodes.Support.Conflict));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var updated = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Вопрос", SupportMessageSender.Customer, FirstMessageAt),
                SupportTestData.Message(OtherMessageId, "Ответ", SupportMessageSender.Operator, SecondMessageAt),
            ],
            lastMessageAt: SecondMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(updated);
        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal("Обращение уже изменилось. Обновите переписку.", viewModel.Notice);
        Assert.Null(viewModel.MessageError);
        Assert.False(viewModel.CanRetryMessage);
        Assert.Equal("Текст", viewModel.Draft);
        Assert.Equal("Ожидает ответа клиента", viewModel.VisibleStatusLabel);
        Assert.Equal(2, viewModel.Messages.Count);
        Assert.Equal(2, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task SendCommand_CreateConflict_ShowsNoticeAndReloadsConversation()
    {
        using var harness = new Harness();
        var existing = SupportTestData.Detail(
            OtherRequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Уже есть", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        var activeCalls = 0;
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            activeCalls++ == 0 ? null : existing);
        harness.Api.Create = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            SupportTestData.ApiError(HttpStatusCode.Conflict, ApiErrorCodes.Support.Conflict));

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        viewModel.Draft = "Текст";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal("Обращение уже изменилось. Обновите переписку.", viewModel.Notice);
        Assert.Null(viewModel.MessageError);
        Assert.False(viewModel.CanRetryMessage);
        Assert.Equal("Текст", viewModel.Draft);
        Assert.True(viewModel.IsActiveChatOpen);
        Assert.Equal("Ожидает ответа клиента", viewModel.VisibleStatusLabel);
        Assert.Equal(2, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task ActiveLoadStartedAfterSubmit_DoesNotOverwriteSuccessfulSend()
    {
        using var harness = new Harness();
        var initial = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(MessageId, "Ответ", SupportMessageSender.Operator, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(initial);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var sendGate = new TaskCompletionSource<SupportMessageResponse>();
        harness.Api.Send = (_, _, _) => sendGate.Task;
        viewModel.Draft = "Новое сообщение";

        var submit = viewModel.SubmitAsync();

        Assert.True(viewModel.IsSubmitting);

        var loadGate = new TaskCompletionSource<SupportRequestDetailResponse?>();
        harness.Api.Active = _ => loadGate.Task;

        var reload = viewModel.RetryLoadCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsLoading);

        sendGate.SetResult(SupportTestData.Message(
            OtherMessageId,
            "Новое сообщение",
            SupportMessageSender.Customer,
            SecondMessageAt));

        Assert.True(await submit);
        Assert.Equal(2, viewModel.Messages.Count);

        loadGate.SetResult(initial);

        await reload;

        Assert.Equal(2, viewModel.Messages.Count);
        Assert.Contains(viewModel.Messages, item => item.Id == OtherMessageId);
        Assert.Equal("Ожидает ответа поддержки", viewModel.VisibleStatusLabel);
        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.False(viewModel.IsSubmitting);
        Assert.False(viewModel.IsLoading);
        Assert.Null(viewModel.LoadError);
    }

    [Fact]
    public async Task ActiveLoadStartedAfterCreateSubmit_DoesNotOverwriteCreatedConversation()
    {
        using var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);

        var viewModel = harness.ViewModel;

        await viewModel.InitializeAsync();

        var createGate = new TaskCompletionSource<SupportRequestDetailResponse>();
        harness.Api.Create = (_, _) => createGate.Task;
        viewModel.Draft = "Новое обращение";

        var submit = viewModel.SubmitAsync();

        Assert.True(viewModel.IsSubmitting);

        var loadGate = new TaskCompletionSource<SupportRequestDetailResponse?>();
        harness.Api.Active = _ => loadGate.Task;

        var reload = viewModel.RetryLoadCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsLoading);

        var created = SupportTestData.Detail(
            RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Other,
            messages:
            [
                SupportTestData.Message(MessageId, "Новое обращение", SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: FirstMessageAt);
        createGate.SetResult(created);

        Assert.True(await submit);
        Assert.True(viewModel.IsActiveChatOpen);

        loadGate.SetResult(null);

        await reload;

        Assert.True(viewModel.IsActiveChatOpen);
        Assert.Equal("Новое обращение", Assert.Single(viewModel.Messages).Body);
        Assert.Equal("Ожидает ответа поддержки", viewModel.VisibleStatusLabel);
        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.False(viewModel.IsSubmitting);
        Assert.False(viewModel.IsLoading);
        Assert.Null(viewModel.LoadError);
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
            ViewModel = new MessagesViewModel(Api, Session);
        }

        public FakeSupportApi Api { get; } = new();

        public FakeSupportTokenStore Store { get; } = new();

        public TokenSession Session { get; }

        public MessagesViewModel ViewModel { get; }

        public async Task SwitchAccountAsync()
        {
            await Session.ClearAsync();
            await Session.ApplyAsync(SupportTestData.Pair("b"));
        }

        public void Dispose() => Session.Dispose();
    }
}
