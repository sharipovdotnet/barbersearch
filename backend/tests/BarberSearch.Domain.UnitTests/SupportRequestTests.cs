using BarberSearch.Domain.SupportRequests;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Обращение в поддержку: создание, сообщения, статусы, маркеры прочтения и идемпотентность
/// по <c>clientMessageId</c>.
/// </summary>
/// <remarks>
/// Время приходит аргументом: домен не читает системные часы, поэтому метки очереди и
/// прочтения проверяются детерминированно (R-27).
/// </remarks>
public class SupportRequestTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private static readonly Guid UserId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly Guid AdminId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static SupportRequest CreateValidRequest(
        DateTimeOffset? now = null,
        SupportTopic topic = SupportTopic.Booking,
        string? message = "  Здравствуйте, помогите с записью.  ",
        string? clientMessageId = "c-1")
        => SupportRequest.Create(
            UserId,
            topic,
            message,
            clientMessageId!,
            now ?? Now).Value;

    [Fact]
    public void Create_WithValidData_StartsAwaitingSupportAndCreatesFirstMessage()
    {
        var result = SupportRequest.Create(
            UserId,
            SupportTopic.Payment,
            "  Здравствуйте!  ",
            "  c-1  ",
            Now);

        Assert.True(result.IsSuccess);
        var request = result.Value;

        Assert.Equal(UserId, request.UserId);
        Assert.Equal(SupportTopic.Payment, request.Topic);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, request.Status);
        Assert.Equal(Now, request.LastMessageAt);
        Assert.Null(request.ClosedAt);
        Assert.Equal(Now, request.CustomerLastReadAt);
        Assert.Null(request.OperatorLastReadAt);
        Assert.Equal(Now, request.CreatedAt);
        Assert.Equal(Now, request.UpdatedAt);

        var message = Assert.Single(request.Messages);
        Assert.Equal(request.Id, message.RequestId);
        Assert.Equal(SupportMessageSender.Customer, message.Sender);
        Assert.Equal(UserId, message.AuthorUserId);
        Assert.Equal("Здравствуйте!", message.Body);
        Assert.Equal("c-1", message.ClientMessageId);
        Assert.Equal(Now, message.CreatedAt);

        Assert.False(request.HasUnreadForCustomer);
        Assert.True(request.HasUnreadForOperator);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithEmptyMessage_FailsWithMessageEmpty(string? message)
    {
        var result = SupportRequest.Create(UserId, SupportTopic.Other, message, "c-1", Now);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.VALIDATION, result.Error.Errors[0].Type);
        Assert.Equal("support.message.empty", result.Error.Errors[0].Code);
        Assert.Equal("message", result.Error.Errors[0].InvalidField);
    }

    [Fact]
    public void Create_WithTooLongMessage_FailsWithMessageTooLong()
    {
        var result = SupportRequest.Create(
            UserId,
            SupportTopic.Other,
            new string('а', 2001),
            "c-1",
            Now);

        Assert.True(result.IsFailure);
        Assert.Equal("support.message.tooLong", result.Error.Errors[0].Code);
    }

    [Fact]
    public void Create_WithMaxLengthMessage_Succeeds()
    {
        var body = new string('а', 2000);

        var result = SupportRequest.Create(UserId, SupportTopic.Other, body, "c-1", Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(body, Assert.Single(result.Value.Messages).Body);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345678901234567890123456789012345678901234567890123456789012345")]
    public void Create_WithInvalidClientMessageId_FailsWithClientMessageIdInvalid(string? clientMessageId)
    {
        var result = SupportRequest.Create(
            UserId,
            SupportTopic.Other,
            "Текст",
            clientMessageId!,
            Now);

        Assert.True(result.IsFailure);
        Assert.Equal("support.message.clientMessageId.invalid", result.Error.Errors[0].Code);
        Assert.Equal("clientMessageId", result.Error.Errors[0].InvalidField);
    }

    [Fact]
    public void Create_WithMaxLengthClientMessageId_Succeeds()
    {
        var clientMessageId = new string('a', 64);

        var result = SupportRequest.Create(
            UserId,
            SupportTopic.Other,
            "Текст",
            clientMessageId,
            Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(clientMessageId, Assert.Single(result.Value.Messages).ClientMessageId);
    }

    [Fact]
    public void Create_WithUnknownTopic_FailsWithTopicInvalid()
    {
        var result = SupportRequest.Create(
            UserId,
            (SupportTopic)999,
            "Текст",
            "c-1",
            Now);

        Assert.True(result.IsFailure);
        Assert.Equal("support.topic.invalid", result.Error.Errors[0].Code);
    }

    [Fact]
    public void Create_WithEmptyUserId_Fails()
    {
        var result = SupportRequest.Create(
            Guid.Empty,
            SupportTopic.Other,
            "Текст",
            "c-1",
            Now);

        Assert.True(result.IsFailure);
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "support.request.userId");
    }

    [Fact]
    public void AddOperatorMessage_WhenActive_SetsAwaitingCustomerAndOperatorReadMarker()
    {
        var request = CreateValidRequest();
        var at = Now.AddMinutes(5);

        var result = request.AddOperatorMessage(AdminId, "  Отвечаю.  ", "op-1", at);

        Assert.True(result.IsSuccess);
        var message = result.Value;
        Assert.Equal(SupportMessageSender.Operator, message.Sender);
        Assert.Equal(AdminId, message.AuthorUserId);
        Assert.Equal("Отвечаю.", message.Body);
        Assert.Equal("op-1", message.ClientMessageId);
        Assert.Equal(at, message.CreatedAt);
        Assert.Equal(SupportRequestStatus.AwaitingCustomer, request.Status);
        Assert.Equal(at, request.LastMessageAt);
        Assert.Equal(at, request.OperatorLastReadAt);
        Assert.Equal(Now, request.CustomerLastReadAt);
        Assert.Equal(at, request.UpdatedAt);
        Assert.Equal(2, request.Messages.Count);

        Assert.True(request.HasUnreadForCustomer);
        Assert.False(request.HasUnreadForOperator);
    }

    [Fact]
    public void AddCustomerMessage_WhenActive_SetsAwaitingSupportAndCustomerReadMarker()
    {
        var request = CreateValidRequest();
        var operatorAt = Now.AddMinutes(5);
        Assert.True(request.AddOperatorMessage(AdminId, "Отвечаю.", "op-1", operatorAt).IsSuccess);
        var customerAt = Now.AddMinutes(10);

        var result = request.AddCustomerMessage("  Спасибо!  ", "c-2", customerAt);

        Assert.True(result.IsSuccess);
        var message = result.Value;
        Assert.Equal(SupportMessageSender.Customer, message.Sender);
        Assert.Equal(UserId, message.AuthorUserId);
        Assert.Equal("Спасибо!", message.Body);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, request.Status);
        Assert.Equal(customerAt, request.LastMessageAt);
        Assert.Equal(customerAt, request.CustomerLastReadAt);
        Assert.Equal(operatorAt, request.OperatorLastReadAt);
        Assert.Equal(customerAt, request.UpdatedAt);
        Assert.Equal(3, request.Messages.Count);

        Assert.False(request.HasUnreadForCustomer);
        Assert.True(request.HasUnreadForOperator);
    }

    [Fact]
    public void AddCustomerMessage_WithDuplicateClientMessageId_ReturnsExistingWithoutMutation()
    {
        var request = CreateValidRequest();
        var first = Assert.Single(request.Messages);

        var result = request.AddCustomerMessage("Другой текст", "c-1", Now.AddHours(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(first.Id, result.Value.Id);
        Assert.Equal("Здравствуйте, помогите с записью.", result.Value.Body);
        Assert.Single(request.Messages);
        Assert.Equal(Now, request.LastMessageAt);
        Assert.Equal(Now, request.UpdatedAt);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, request.Status);
    }

    [Fact]
    public void AddOperatorMessage_WithDuplicateClientMessageId_ReturnsExistingWithoutMutation()
    {
        var request = CreateValidRequest();
        var at = Now.AddMinutes(5);
        var first = request.AddOperatorMessage(AdminId, "Отвечаю.", "op-1", at).Value;

        var result = request.AddOperatorMessage(AdminId, "Ещё раз", "op-1", at.AddMinutes(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(first.Id, result.Value.Id);
        Assert.Equal(2, request.Messages.Count);
        Assert.Equal(at, request.LastMessageAt);
        Assert.Equal(at, request.UpdatedAt);
    }

    [Fact]
    public void Messages_InClosedRequest_AreRejected()
    {
        var request = CreateValidRequest();
        var closedAt = Now.AddMinutes(1);
        Assert.True(request.Close(closedAt).IsSuccess);

        var customer = request.AddCustomerMessage("Новое", "c-2", Now.AddMinutes(2));
        var @operator = request.AddOperatorMessage(AdminId, "Ответ", "op-1", Now.AddMinutes(2));

        Assert.True(customer.IsFailure);
        Assert.Equal(ErrorType.CONFLICT, customer.Error.Errors[0].Type);
        Assert.Equal("support.request.closed", customer.Error.Errors[0].Code);
        Assert.True(@operator.IsFailure);
        Assert.Equal("support.request.closed", @operator.Error.Errors[0].Code);
        Assert.Single(request.Messages);
        Assert.Equal(Now, request.LastMessageAt);
        Assert.Equal(SupportRequestStatus.Closed, request.Status);
    }

    [Fact]
    public void Close_FromActive_SetsClosedAtAndStatus()
    {
        var request = CreateValidRequest();
        var at = Now.AddMinutes(3);

        var result = request.Close(at);

        Assert.True(result.IsSuccess);
        Assert.Equal(SupportRequestStatus.Closed, request.Status);
        Assert.Equal(at, request.ClosedAt);
        Assert.Equal(at, request.UpdatedAt);
    }

    [Fact]
    public void Close_WhenAlreadyClosed_FailsWithInvalidStatus()
    {
        var request = CreateValidRequest();
        var at = Now.AddMinutes(3);
        Assert.True(request.Close(at).IsSuccess);

        var result = request.Close(at.AddMinutes(1));

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.CONFLICT, result.Error.Errors[0].Type);
        Assert.Equal("support.request.invalidStatus", result.Error.Errors[0].Code);
        Assert.Equal(at, request.ClosedAt);
        Assert.Equal(at, request.UpdatedAt);
    }

    [Fact]
    public void Reopen_WhenLastMessageIsCustomer_RestoresAwaitingSupport()
    {
        var request = CreateValidRequest();
        Assert.True(request.Close(Now.AddMinutes(1)).IsSuccess);
        var at = Now.AddMinutes(2);

        var result = request.Reopen(at);

        Assert.True(result.IsSuccess);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, request.Status);
        Assert.Null(request.ClosedAt);
        Assert.Equal(at, request.UpdatedAt);
    }

    [Fact]
    public void Reopen_WhenLastMessageIsOperator_RestoresAwaitingCustomer()
    {
        var request = CreateValidRequest();
        Assert.True(request.AddOperatorMessage(AdminId, "Отвечаю.", "op-1", Now.AddMinutes(1)).IsSuccess);
        Assert.True(request.Close(Now.AddMinutes(2)).IsSuccess);
        var at = Now.AddMinutes(3);

        var result = request.Reopen(at);

        Assert.True(result.IsSuccess);
        Assert.Equal(SupportRequestStatus.AwaitingCustomer, request.Status);
        Assert.Null(request.ClosedAt);
    }

    [Fact]
    public void Reopen_WhenNotClosed_FailsWithInvalidStatus()
    {
        var request = CreateValidRequest();

        var result = request.Reopen(Now.AddMinutes(1));

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.CONFLICT, result.Error.Errors[0].Type);
        Assert.Equal("support.request.invalidStatus", result.Error.Errors[0].Code);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, request.Status);
        Assert.Null(request.ClosedAt);
    }

    [Fact]
    public void MarkRead_UpdatesMarkersWithoutChangingStatusAndIsAllowedWhenClosed()
    {
        var request = CreateValidRequest();
        var operatorAt = Now.AddMinutes(1);
        Assert.True(request.AddOperatorMessage(AdminId, "Отвечаю.", "op-1", operatorAt).IsSuccess);
        var customerReadAt = Now.AddMinutes(2);

        var customerRead = request.MarkReadByCustomer(customerReadAt);

        Assert.True(customerRead.IsSuccess);
        Assert.Equal(customerReadAt, request.CustomerLastReadAt);
        Assert.Equal(SupportRequestStatus.AwaitingCustomer, request.Status);
        Assert.Equal(customerReadAt, request.UpdatedAt);
        Assert.False(request.HasUnreadForCustomer);

        Assert.True(request.Close(Now.AddMinutes(3)).IsSuccess);
        var operatorReadAt = Now.AddMinutes(4);
        var operatorRead = request.MarkReadByOperator(operatorReadAt);

        Assert.True(operatorRead.IsSuccess);
        Assert.Equal(operatorReadAt, request.OperatorLastReadAt);
        Assert.Equal(SupportRequestStatus.Closed, request.Status);
        Assert.Equal(operatorReadAt, request.UpdatedAt);

        var closedCustomerReadAt = Now.AddMinutes(5);
        var closedCustomerRead = request.MarkReadByCustomer(closedCustomerReadAt);

        Assert.True(closedCustomerRead.IsSuccess);
        Assert.Equal(closedCustomerReadAt, request.CustomerLastReadAt);
        Assert.Equal(SupportRequestStatus.Closed, request.Status);
    }

    [Fact]
    public void Topic_IsImmutableAndClosedAtMatchesStatus()
    {
        var request = CreateValidRequest(topic: SupportTopic.Account);

        // Тема не имеет публичного сеттера и меняется только фабрикой.
        var topicProperty = typeof(SupportRequest).GetProperty(nameof(SupportRequest.Topic));
        Assert.NotNull(topicProperty);
        Assert.True(topicProperty.SetMethod?.IsPrivate);

        Assert.Null(request.ClosedAt);
        Assert.NotEqual(SupportRequestStatus.Closed, request.Status);

        Assert.True(request.Close(Now.AddMinutes(1)).IsSuccess);
        Assert.NotNull(request.ClosedAt);
        Assert.Equal(SupportRequestStatus.Closed, request.Status);

        Assert.True(request.Reopen(Now.AddMinutes(2)).IsSuccess);
        Assert.Null(request.ClosedAt);
        Assert.NotEqual(SupportRequestStatus.Closed, request.Status);
        Assert.Equal(SupportTopic.Account, request.Topic);
    }

    [Fact]
    public void Messages_AreOrderedByCreationAndExposeSenderAndAuthor()
    {
        var request = CreateValidRequest();
        var operatorMessage = request.AddOperatorMessage(
            AdminId,
            "Ответ",
            "op-1",
            Now.AddMinutes(1)).Value;
        var customerMessage = request.AddCustomerMessage(
            "Уточнение",
            "c-2",
            Now.AddMinutes(2)).Value;

        Assert.Equal(3, request.Messages.Count);
        Assert.All(request.Messages, message => Assert.Equal(request.Id, message.RequestId));
        Assert.Contains(request.Messages, message => message.Id == operatorMessage.Id
            && message.Sender == SupportMessageSender.Operator
            && message.AuthorUserId == AdminId);
        Assert.Contains(request.Messages, message => message.Id == customerMessage.Id
            && message.Sender == SupportMessageSender.Customer
            && message.AuthorUserId == UserId);
    }

    [Fact]
    public void Create_WithIdempotencyKey_TrimsAndStoresKey()
    {
        var result = SupportRequest.Create(
            UserId,
            SupportTopic.Other,
            "Текст",
            "c-1",
            Now,
            "  request-key  ");

        Assert.True(result.IsSuccess);
        Assert.Equal("request-key", result.Value.IdempotencyKey);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithBlankIdempotencyKey_StoresNull(string? idempotencyKey)
    {
        var result = SupportRequest.Create(
            UserId,
            SupportTopic.Other,
            "Текст",
            "c-1",
            Now,
            idempotencyKey);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.IdempotencyKey);
    }

    [Fact]
    public void Create_WithMaxLengthIdempotencyKey_Succeeds()
    {
        var key = new string('a', Constants.MAX_IDEMPOTENCY_KEY_LENGTH);

        var result = SupportRequest.Create(
            UserId,
            SupportTopic.Other,
            "Текст",
            "c-1",
            Now,
            key);

        Assert.True(result.IsSuccess);
        Assert.Equal(key, result.Value.IdempotencyKey);
    }

    [Fact]
    public void Create_WithTooLongIdempotencyKey_FailsWithIdempotencyKeyCode()
    {
        var result = SupportRequest.Create(
            UserId,
            SupportTopic.Other,
            "Текст",
            "c-1",
            Now,
            new string('a', Constants.MAX_IDEMPOTENCY_KEY_LENGTH + 1));

        Assert.True(result.IsFailure);
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "support.request.idempotencyKey");
    }

    [Fact]
    public void AddCustomerMessage_InClosedRequest_ReplayReturnsExistingWithoutMutation()
    {
        var request = CreateValidRequest();
        var first = Assert.Single(request.Messages);
        Assert.True(request.Close(Now.AddMinutes(1)).IsSuccess);

        var result = request.AddCustomerMessage("Другой текст", "c-1", Now.AddMinutes(2));

        Assert.True(result.IsSuccess);
        Assert.Equal(first.Id, result.Value.Id);
        Assert.Equal("Здравствуйте, помогите с записью.", result.Value.Body);
        Assert.Single(request.Messages);
        Assert.Equal(SupportRequestStatus.Closed, request.Status);
        Assert.Equal(Now.AddMinutes(1), request.UpdatedAt);
    }

    [Fact]
    public void AddOperatorMessage_InClosedRequest_ReplayReturnsExistingWithoutMutation()
    {
        var request = CreateValidRequest();
        var at = Now.AddMinutes(5);
        var first = request.AddOperatorMessage(AdminId, "Отвечаю.", "op-1", at).Value;
        Assert.True(request.Close(Now.AddMinutes(6)).IsSuccess);
        var closedAt = request.UpdatedAt;

        var result = request.AddOperatorMessage(
            AdminId,
            "Другой текст",
            "op-1",
            Now.AddMinutes(7));

        Assert.True(result.IsSuccess);
        Assert.Equal(first.Id, result.Value.Id);
        Assert.Equal("Отвечаю.", result.Value.Body);
        Assert.Equal(2, request.Messages.Count);
        Assert.Equal(SupportRequestStatus.Closed, request.Status);
        Assert.Equal(closedAt, request.UpdatedAt);
    }

    [Fact]
    public void AddCustomerMessage_ToClosedRequest_NewMessageStillClosed()
    {
        var request = CreateValidRequest();
        Assert.True(request.Close(Now.AddMinutes(1)).IsSuccess);

        var result = request.AddCustomerMessage("Новое", "c-2", Now.AddMinutes(2));

        Assert.True(result.IsFailure);
        Assert.Equal("support.request.closed", result.Error.Errors[0].Code);
        Assert.Single(request.Messages);
    }
}
