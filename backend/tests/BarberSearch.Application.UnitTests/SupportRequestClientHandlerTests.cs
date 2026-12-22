using BarberSearch.Application.SupportRequests;
using BarberSearch.Application.SupportRequests.CreateSupportRequest;
using BarberSearch.Application.SupportRequests.GetActiveSupportRequest;
using BarberSearch.Application.SupportRequests.GetSupportRequest;
using BarberSearch.Application.SupportRequests.GetSupportRequests;
using BarberSearch.Application.SupportRequests.GetSupportUnreadCount;
using BarberSearch.Application.SupportRequests.MarkSupportRequestRead;
using BarberSearch.Application.SupportRequests.SendSupportMessage;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Domain.SupportRequests;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Клиентские обработчики поддержки: создание, активное обращение, история, отправка,
/// прочтение и счётчик непрочитанных.
/// </summary>
public class SupportRequestClientHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeSupportRequestRepository _repository = new();
    private readonly FakeSupportTelegramNotifier _notifier = new();
    private readonly FakeTimeProvider _timeProvider = new(Now);
    private readonly Guid _userId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly Guid _adminId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task Create_WithValidData_ReturnsDetailSavesAndPingsAfterCommit()
    {
        var handler = CreateCreateHandler();

        var result = await handler.Handle(
            new CreateSupportRequestCommand(new CreateSupportRequestRequest(
                SupportTopic.Booking,
                "  Помогите с записью  ",
                "c-1")),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        var detail = result.Value.Value;
        Assert.Equal(SupportRequestStatus.AwaitingSupport, detail.Status);
        Assert.Equal(SupportTopic.Booking, detail.Topic);
        Assert.Equal(Now, detail.CreatedAt);
        Assert.Equal(Now, detail.LastMessageAt);
        Assert.Null(detail.ClosedAt);
        Assert.False(detail.HasUnread);
        var message = Assert.Single(detail.Messages);
        Assert.Equal(SupportMessageSender.Customer, message.Sender);
        Assert.Equal("Помогите с записью", message.Body);
        Assert.Equal(Now, message.CreatedAt);

        Assert.Equal(1, _repository.AddCallCount);
        var stored = Assert.Single(_repository.Requests);
        Assert.Equal(_userId, stored.UserId);
        Assert.Equal("c-1", Assert.Single(stored.Messages).ClientMessageId);

        var call = Assert.Single(_notifier.Calls);
        Assert.True(call.IsNewRequest);
        Assert.Equal(stored.Id, call.Request.Id);
    }

    [Fact]
    public async Task Create_WhenActiveRequestExists_ReturnsAlreadyActiveWithoutPing()
    {
        SeedRequest();
        var handler = CreateCreateHandler();

        var result = await handler.Handle(
            new CreateSupportRequestCommand(new CreateSupportRequestRequest(
                SupportTopic.Other,
                "Второе",
                "c-2")),
            CancellationToken.None);
        // Без ключа идемпотентности повторное создание с тем же первым clientMessageId —
        // тоже 409: клиент загружает активное обращение.
        var sameFirstMessage = await handler.Handle(
            new CreateSupportRequestCommand(new CreateSupportRequestRequest(
                SupportTopic.Booking,
                "Первое сообщение",
                "c-1")),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.CONFLICT, result.Error.Errors[0].Type);
        Assert.Equal(ApiErrorCodes.Support.AlreadyActive, result.Error.Errors[0].Code);
        Assert.True(sameFirstMessage.IsFailure);
        Assert.Equal(
            ApiErrorCodes.Support.AlreadyActive,
            sameFirstMessage.Error.Errors[0].Code);
        Assert.Equal(0, _repository.AddCallCount);
        Assert.Empty(_notifier.Calls);
    }

    [Fact]
    public async Task Create_WhenUniqueIndexRace_LosesAsAlreadyActiveWithoutPing()
    {
        _repository.AddBehavior = _ => UnitResult.Failure(new Failure(Error.Conflict(
            ApiErrorCodes.Support.AddUniqueViolation,
            "race")));
        var handler = CreateCreateHandler();

        var result = await handler.Handle(
            new CreateSupportRequestCommand(new CreateSupportRequestRequest(
                SupportTopic.Other,
                "Текст",
                "c-1")),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.AlreadyActive, result.Error.Errors[0].Code);
        Assert.Equal(1, _repository.AddCallCount);
        Assert.Empty(_notifier.Calls);
    }

    [Theory]
    [InlineData(null, "c-1", "support.message.empty")]
    [InlineData("   ", "c-1", "support.message.empty")]
    [InlineData("Текст", null, "support.message.clientMessageId.invalid")]
    [InlineData("Текст", "", "support.message.clientMessageId.invalid")]
    [InlineData("Текст", "c-1", "support.topic.invalid", 999)]
    public async Task Create_WithInvalidInput_ReturnsValidationAndDoesNotSave(
        string? message,
        string? clientMessageId,
        string expectedCode,
        int? topic = null)
    {
        var handler = CreateCreateHandler();

        var result = await handler.Handle(
            new CreateSupportRequestCommand(new CreateSupportRequestRequest(
                topic is null ? SupportTopic.Other : (SupportTopic)topic.Value,
                message,
                clientMessageId)),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.VALIDATION, result.Error.Errors[0].Type);
        Assert.Contains(result.Error.Errors, error => error.Code == expectedCode);
        Assert.Equal(0, _repository.AddCallCount);
        Assert.Empty(_notifier.Calls);
    }

    [Fact]
    public async Task Create_WithTooLongMessage_ReturnsMessageTooLong()
    {
        var handler = CreateCreateHandler();

        var result = await handler.Handle(
            new CreateSupportRequestCommand(new CreateSupportRequestRequest(
                SupportTopic.Other,
                new string('а', 2001),
                "c-1")),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.MessageTooLong, result.Error.Errors[0].Code);
        Assert.Equal(0, _repository.AddCallCount);
    }

    [Fact]
    public async Task Create_Anonymous_ReturnsUnauthorized()
    {
        var handler = new CreateSupportRequestHandler(
            _repository,
            new FakeUnitOfWork(_repository),
            FakeCurrentUser.Anonymous(),
            _timeProvider,
            _notifier,
            new RecordingLogger<CreateSupportRequestHandler>());

        var result = await handler.Handle(
            new CreateSupportRequestCommand(new CreateSupportRequestRequest(
                SupportTopic.Other,
                "Текст",
                "c-1")),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.UNAUTHORIZED, result.Error.Errors[0].Type);
        Assert.Equal(0, _repository.AddCallCount);
    }

    [Fact]
    public async Task Send_NewMessage_SavesAndPingsOnceWithoutNewRequestFlag()
    {
        var request = SeedRequest();
        var handler = CreateSendHandler();

        var result = await handler.Handle(
            new SendSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("  Ещё вопрос  ", "c-2")),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.IsNew);
        Assert.Equal("Ещё вопрос", result.Value.Message.Body);
        Assert.Equal(SupportMessageSender.Customer, result.Value.Message.Sender);
        Assert.Equal(2, request.Messages.Count);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, request.Status);
        Assert.Equal(1, _repository.UpdateCallCount);

        var call = Assert.Single(_notifier.Calls);
        Assert.False(call.IsNewRequest);
        Assert.Equal(request.Id, call.Request.Id);
    }

    [Fact]
    public async Task Send_ReplayWithSameClientMessageId_ReturnsExistingAndDoesNotPing()
    {
        var request = SeedRequest();
        var handler = CreateSendHandler();

        var first = await handler.Handle(
            new SendSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Первое", "c-2")),
            CancellationToken.None);
        var second = await handler.Handle(
            new SendSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Другой текст", "c-2")),
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.True(first.Value.IsNew);
        Assert.False(second.Value.IsNew);
        Assert.Equal(first.Value.Message.Id, second.Value.Message.Id);
        Assert.Equal("Первое", second.Value.Message.Body);
        Assert.Single(_notifier.Calls);
        Assert.Equal(1, _repository.UpdateCallCount);
        Assert.Equal(2, request.Messages.Count);
    }

    [Fact]
    public async Task Send_ToForeignRequest_ReturnsNotFoundWithoutOracle()
    {
        var foreign = SeedRequest(userId: Guid.CreateVersion7());
        var handler = CreateSendHandler();

        var result = await handler.Handle(
            new SendSupportMessageCommand(
                foreign.Id,
                new SendSupportMessageRequest("Текст", "c-2")),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NOT_FOUND, result.Error.Errors[0].Type);
        Assert.Equal(ApiErrorCodes.Support.NotFound, result.Error.Errors[0].Code);
        Assert.Equal(0, _repository.UpdateCallCount);
        Assert.Empty(_notifier.Calls);
    }

    [Fact]
    public async Task Send_ToClosedRequest_ReplayReturnsExistingAndNewMessageIsClosed()
    {
        var request = SeedRequest();
        Assert.True(request.Close(Now.AddMinutes(1)).IsSuccess);
        var handler = CreateSendHandler();
        var firstMessage = Assert.Single(request.Messages);

        var newMessage = await handler.Handle(
            new SendSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Текст", "c-2")),
            CancellationToken.None);
        var replay = await handler.Handle(
            new SendSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Текст", "c-1")),
            CancellationToken.None);

        Assert.True(newMessage.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.Closed, newMessage.Error.Errors[0].Code);
        Assert.True(replay.IsSuccess);
        Assert.False(replay.Value.IsNew);
        Assert.Equal(firstMessage.Id, replay.Value.Message.Id);
        Assert.Equal(0, _repository.UpdateCallCount);
        Assert.Empty(_notifier.Calls);
    }

    [Fact]
    public async Task Send_WithInvalidMessage_ReturnsValidationWithoutSaveOrPing()
    {
        var request = SeedRequest();
        var handler = CreateSendHandler();

        var empty = await handler.Handle(
            new SendSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("   ", "c-2")),
            CancellationToken.None);
        var missingId = await handler.Handle(
            new SendSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Текст", null)),
            CancellationToken.None);

        Assert.True(empty.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.MessageEmpty, empty.Error.Errors[0].Code);
        Assert.True(missingId.IsFailure);
        Assert.Equal(
            ApiErrorCodes.Support.ClientMessageIdInvalid,
            missingId.Error.Errors[0].Code);
        Assert.Equal(0, _repository.UpdateCallCount);
        Assert.Empty(_notifier.Calls);
        Assert.Single(request.Messages);
    }

    [Fact]
    public async Task Send_WhenUniqueIndexRace_LosesAsReplayWithoutPing()
    {
        var request = SeedRequest();
        _repository.UpdateBehavior = _ => UnitResult.Failure(new Failure(Error.Conflict(
            ApiErrorCodes.Support.UpdateUniqueViolation,
            "race")));
        var handler = CreateSendHandler();

        var result = await handler.Handle(
            new SendSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Текст", "c-2")),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.IsNew);
        Assert.Equal("Текст", result.Value.Message.Body);
        Assert.Empty(_notifier.Calls);
    }

    [Fact]
    public async Task Send_WhenXminConflict_MapsToConflict409()
    {
        var request = SeedRequest();
        _repository.UpdateBehavior = _ => UnitResult.Failure(new Failure(Error.Conflict(
            ApiErrorCodes.Support.UpdateConcurrencyConflict,
            "xmin")));
        var handler = CreateSendHandler();

        var result = await handler.Handle(
            new SendSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Текст", "c-2")),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.CONFLICT, result.Error.Errors[0].Type);
        Assert.Equal(ApiErrorCodes.Support.Conflict, result.Error.Errors[0].Code);
        Assert.Empty(_notifier.Calls);
    }

    [Fact]
    public async Task Send_AfterOperatorReply_PingsOnNewCustomerMessage()
    {
        var request = SeedRequest();
        Assert.True(request.AddOperatorMessage(
            _adminId,
            "Ответ поддержки",
            "op-1",
            Now.AddMinutes(1)).IsSuccess);
        var handler = CreateSendHandler();

        var result = await handler.Handle(
            new SendSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Спасибо", "c-2")),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.IsNew);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, request.Status);
        Assert.Single(_notifier.Calls);
        Assert.False(_notifier.Calls[0].IsNewRequest);
    }

    [Fact]
    public async Task MarkRead_UpdatesCustomerMarkerAndIsAllowedWhenClosed()
    {
        var request = SeedRequest();
        Assert.True(request.AddOperatorMessage(
            _adminId,
            "Ответ",
            "op-1",
            Now.AddMinutes(1)).IsSuccess);
        _timeProvider.UtcNow = Now.AddMinutes(5);
        var handler = CreateReadHandler();

        var first = await handler.Handle(
            new MarkSupportRequestReadCommand(request.Id),
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.Equal(Now.AddMinutes(5), request.CustomerLastReadAt);
        Assert.Equal(SupportRequestStatus.AwaitingCustomer, request.Status);
        Assert.False(request.HasUnreadForCustomer);
        Assert.Equal(1, _repository.UpdateCallCount);

        Assert.True(request.Close(Now.AddMinutes(6)).IsSuccess);
        _timeProvider.UtcNow = Now.AddMinutes(7);

        var second = await handler.Handle(
            new MarkSupportRequestReadCommand(request.Id),
            CancellationToken.None);

        Assert.True(second.IsSuccess);
        Assert.Equal(Now.AddMinutes(7), request.CustomerLastReadAt);
        Assert.Equal(SupportRequestStatus.Closed, request.Status);
        Assert.Equal(2, _repository.UpdateCallCount);
    }

    [Fact]
    public async Task MarkRead_ForeignRequest_ReturnsNotFound()
    {
        var foreign = SeedRequest(userId: Guid.CreateVersion7());
        var handler = CreateReadHandler();

        var result = await handler.Handle(
            new MarkSupportRequestReadCommand(foreign.Id),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.NotFound, result.Error.Errors[0].Code);
        Assert.Equal(0, _repository.UpdateCallCount);
    }

    [Fact]
    public async Task MarkRead_WhenXminConflict_MapsToConflict409()
    {
        var request = SeedRequest();
        _repository.UpdateBehavior = _ => UnitResult.Failure(new Failure(Error.Conflict(
            ApiErrorCodes.Support.UpdateConcurrencyConflict,
            "xmin")));
        var handler = CreateReadHandler();

        var result = await handler.Handle(
            new MarkSupportRequestReadCommand(request.Id),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.Conflict, result.Error.Errors[0].Code);
    }

    [Fact]
    public async Task GetActive_WhenNoActive_ReturnsNullRequest()
    {
        var handler = new GetActiveSupportRequestHandler(
            _repository,
            new FakeCurrentUser(_userId));

        var result = await handler.Handle(
            new GetActiveSupportRequestQuery(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Request);
    }

    [Fact]
    public async Task GetActive_ReturnsDetailWithUnreadAndMessages()
    {
        var request = SeedRequest();
        Assert.True(request.AddOperatorMessage(
            _adminId,
            "Ответ",
            "op-1",
            Now.AddMinutes(1)).IsSuccess);
        var handler = new GetActiveSupportRequestHandler(
            _repository,
            new FakeCurrentUser(_userId));

        var result = await handler.Handle(
            new GetActiveSupportRequestQuery(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        var detail = Assert.IsType<SupportRequestDetailResponse>(result.Value.Request);
        Assert.Equal(request.Id, detail.Id);
        Assert.Equal(SupportRequestStatus.AwaitingCustomer, detail.Status);
        Assert.True(detail.HasUnread);
        Assert.Equal(2, detail.Messages.Count);
        Assert.Equal(SupportMessageSender.Customer, detail.Messages[0].Sender);
        Assert.Equal(SupportMessageSender.Operator, detail.Messages[1].Sender);
    }

    [Fact]
    public async Task GetById_OwnRequest_ReturnsDetail_ForeignAndMissingAreNotFound()
    {
        var own = SeedRequest();
        var foreign = SeedRequest(userId: Guid.CreateVersion7());
        var handler = new GetSupportRequestHandler(
            _repository,
            new FakeCurrentUser(_userId));

        var ownResult = await handler.Handle(
            new GetSupportRequestQuery(own.Id),
            CancellationToken.None);
        var foreignResult = await handler.Handle(
            new GetSupportRequestQuery(foreign.Id),
            CancellationToken.None);
        var missingResult = await handler.Handle(
            new GetSupportRequestQuery(Guid.CreateVersion7()),
            CancellationToken.None);

        Assert.True(ownResult.IsSuccess);
        Assert.Equal(own.Id, ownResult.Value.Id);
        Assert.True(foreignResult.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.NotFound, foreignResult.Error.Errors[0].Code);
        Assert.True(missingResult.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.NotFound, missingResult.Error.Errors[0].Code);
    }

    [Fact]
    public async Task GetSupportRequests_ReturnsClosedHistoryNewestFirstWithCursor()
    {
        var old = SeedClosedRequest(Now.AddHours(-3), "c-old", "Старое закрытое");
        var latest = SeedClosedRequest(Now.AddHours(-1), "c-latest", new string('а', 250));
        // Активное обращение в историю закрытых не попадает.
        SeedRequest(now: Now.AddHours(1));
        var handler = new GetSupportRequestsHandler(
            _repository,
            new FakeCurrentUser(_userId));

        var first = await handler.Handle(
            new GetSupportRequestsQuery(null, 1),
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.Equal(2, _repository.LastClientLimit);
        var page = Assert.Single(first.Value.Items);
        Assert.Equal(latest.Id, page.Id);
        Assert.Equal(SupportRequestStatus.Closed, page.Status);
        Assert.Equal(200, page.LastMessagePreview.Length);
        Assert.Equal(SupportMessageSender.Customer, page.LastMessageSender);
        Assert.NotNull(first.Value.NextCursor);

        var second = await handler.Handle(
            new GetSupportRequestsQuery(first.Value.NextCursor, 1),
            CancellationToken.None);

        Assert.True(second.IsSuccess);
        Assert.Equal(old.Id, Assert.Single(second.Value.Items).Id);
        Assert.Null(second.Value.NextCursor);
    }

    [Fact]
    public async Task GetSupportRequests_UsesDefaultPageSizeTen()
    {
        var handler = new GetSupportRequestsHandler(
            _repository,
            new FakeCurrentUser(_userId));

        var result = await handler.Handle(
            new GetSupportRequestsQuery(null, null),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(11, _repository.LastClientLimit);
    }

    [Fact]
    public async Task GetSupportRequests_InvalidCursorScopeOrBrokenOrPageSize_Returns400()
    {
        var handler = new GetSupportRequestsHandler(
            _repository,
            new FakeCurrentUser(_userId));

        var foreignScopeCursor = new SupportRequestCursor(
            Now,
            Guid.CreateVersion7(),
            SupportRequestCursor.SCOPE_AWAITING).Encode();

        var wrongScope = await handler.Handle(
            new GetSupportRequestsQuery(foreignScopeCursor, null),
            CancellationToken.None);
        var broken = await handler.Handle(
            new GetSupportRequestsQuery("not-a-cursor", null),
            CancellationToken.None);
        var tooSmall = await handler.Handle(
            new GetSupportRequestsQuery(null, 0),
            CancellationToken.None);
        var tooLarge = await handler.Handle(
            new GetSupportRequestsQuery(null, 101),
            CancellationToken.None);

        Assert.True(wrongScope.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.CursorInvalid, wrongScope.Error.Errors[0].Code);
        Assert.True(broken.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.CursorInvalid, broken.Error.Errors[0].Code);
        Assert.True(tooSmall.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.PageSizeInvalid, tooSmall.Error.Errors[0].Code);
        Assert.True(tooLarge.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.PageSizeInvalid, tooLarge.Error.Errors[0].Code);
    }

    [Fact]
    public async Task GetUnreadCount_CountsOperatorMessagesAcrossClosedRequests()
    {
        var active = SeedRequest();
        Assert.True(active.AddOperatorMessage(
            _adminId,
            "Ответ",
            "op-1",
            Now.AddMinutes(1)).IsSuccess);
        var closed = SupportRequest.Create(
            _userId,
            SupportTopic.Booking,
            "Закрытое",
            "c-closed",
            Now.AddHours(-1)).Value;
        Assert.True(closed.AddOperatorMessage(
            _adminId,
            "Ответ в закрытом",
            "op-closed",
            Now.AddMinutes(1)).IsSuccess);
        Assert.True(closed.Close(Now.AddMinutes(2)).IsSuccess);
        _repository.Add(closed);
        var handler = new GetSupportUnreadCountHandler(
            _repository,
            new FakeCurrentUser(_userId));

        var result = await handler.Handle(
            new GetSupportUnreadCountQuery(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.UnreadCount);

        // Прочтение активного снимает только его непрочитанное.
        active.MarkReadByCustomer(Now.AddMinutes(5));

        var afterRead = await handler.Handle(
            new GetSupportUnreadCountQuery(),
            CancellationToken.None);

        Assert.True(afterRead.IsSuccess);
        Assert.Equal(1, afterRead.Value.UnreadCount);
    }

    private CreateSupportRequestHandler CreateCreateHandler()
        => new(
            _repository,
            new FakeUnitOfWork(_repository),
            new FakeCurrentUser(_userId),
            _timeProvider,
            _notifier,
            new RecordingLogger<CreateSupportRequestHandler>());

    private SendSupportMessageHandler CreateSendHandler()
        => new(
            _repository,
            new FakeUnitOfWork(_repository),
            new FakeCurrentUser(_userId),
            _timeProvider,
            _notifier);

    private MarkSupportRequestReadHandler CreateReadHandler()
        => new(
            _repository,
            new FakeUnitOfWork(_repository),
            new FakeCurrentUser(_userId),
            _timeProvider);

    private SupportRequest SeedRequest(
        Guid? userId = null,
        DateTimeOffset? now = null,
        string message = "Первое сообщение",
        string clientMessageId = "c-1")
    {
        var request = SupportRequest.Create(
            userId ?? _userId,
            SupportTopic.Booking,
            message,
            clientMessageId,
            now ?? Now).Value;

        _repository.Add(request);
        return request;
    }

    private SupportRequest SeedClosedRequest(
        DateTimeOffset now,
        string clientMessageId,
        string message)
    {
        var request = SeedRequest(now: now, message: message, clientMessageId: clientMessageId);
        Assert.True(request.Close(now.AddMinutes(30)).IsSuccess);
        return request;
    }
}
