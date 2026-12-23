using BarberSearch.Application.SupportRequests;
using BarberSearch.Application.SupportRequests.Admin;
using BarberSearch.Application.SupportRequests.Admin.CloseSupportRequest;
using BarberSearch.Application.SupportRequests.Admin.GetAdminSupportRequest;
using BarberSearch.Application.SupportRequests.Admin.GetAdminSupportRequests;
using BarberSearch.Application.SupportRequests.Admin.MarkAdminSupportRequestRead;
using BarberSearch.Application.SupportRequests.Admin.ReopenSupportRequest;
using BarberSearch.Application.SupportRequests.Admin.SendAdminSupportMessage;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Админские обработчики поддержки: очередь, карточка, ответ оператора, прочтение,
/// закрытие и переоткрытие.
/// </summary>
public class SupportRequestAdminHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeSupportRequestRepository _repository = new();
    private readonly FakeUserRepository _users = new();
    private readonly FakeBookingRepository _bookings = new();
    private readonly FakeTimeProvider _timeProvider = new(Now);

    [Fact]
    public async Task SendAdminMessage_NewMessage_SavesAuthorAndMarksOperatorRead()
    {
        var (customer, admin) = SeedUsers();
        var request = SeedRequest(customer.Id);
        _timeProvider.UtcNow = Now.AddMinutes(1);
        var handler = CreateSendHandler(admin.Id);

        var result = await handler.Handle(
            new SendAdminSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("  Ответ оператора  ", "op-1")),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.IsNew);
        var message = result.Value.Message;
        Assert.Equal(SupportMessageSender.Operator, message.Sender);
        Assert.Equal("Ответ оператора", message.Body);
        Assert.NotNull(message.Author);
        Assert.Equal(admin.Id, message.Author!.Id);
        Assert.Equal(admin.Email.Value, message.Author.Email);
        Assert.Equal("Анна Оператор", message.Author.FullName);
        Assert.Equal(UserRole.Admin, message.Author.Role);

        Assert.Equal(SupportRequestStatus.AwaitingCustomer, request.Status);
        Assert.Equal(Now.AddMinutes(1), request.OperatorLastReadAt);
        Assert.Equal(1, _repository.UpdateCallCount);
    }

    [Fact]
    public async Task SendAdminMessage_Replay_ReturnsExistingWithoutUpdateOrPing()
    {
        var (customer, admin) = SeedUsers();
        var request = SeedRequest(customer.Id);
        var handler = CreateSendHandler(admin.Id);

        var first = await handler.Handle(
            new SendAdminSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Ответ", "op-1")),
            CancellationToken.None);
        var replay = await handler.Handle(
            new SendAdminSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Другой текст", "op-1")),
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(replay.IsSuccess);
        Assert.False(replay.Value.IsNew);
        Assert.Equal(first.Value.Message.Id, replay.Value.Message.Id);
        Assert.Equal("Ответ", replay.Value.Message.Body);
        Assert.Equal(1, _repository.UpdateCallCount);
        Assert.Equal(2, request.Messages.Count);
    }

    [Fact]
    public async Task SendAdminMessage_ToClosedRequest_ReplayReturnsExistingAndNewMessageIsClosed()
    {
        var (customer, admin) = SeedUsers();
        var request = SeedRequest(customer.Id);
        Assert.True(request.AddOperatorMessage(admin.Id, "Ответ", "op-1", Now).IsSuccess);
        var firstMessage = request.Messages.Single(message => message.ClientMessageId == "op-1");
        Assert.True(request.Close(Now.AddMinutes(1)).IsSuccess);
        var handler = CreateSendHandler(admin.Id);

        var newMessage = await handler.Handle(
            new SendAdminSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Ещё ответ", "op-2")),
            CancellationToken.None);
        var replay = await handler.Handle(
            new SendAdminSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Ответ", "op-1")),
            CancellationToken.None);

        Assert.True(newMessage.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.Closed, newMessage.Error.Errors[0].Code);
        Assert.True(replay.IsSuccess);
        Assert.False(replay.Value.IsNew);
        Assert.Equal(firstMessage.Id, replay.Value.Message.Id);
        Assert.Equal("Ответ", replay.Value.Message.Body);
        Assert.Equal(0, _repository.UpdateCallCount);
    }

    [Fact]
    public async Task SendAdminMessage_MissingOrInvalid_Returns404Or400()
    {
        var (customer, admin) = SeedUsers();
        var request = SeedRequest(customer.Id);
        var handler = CreateSendHandler(admin.Id);

        var missing = await handler.Handle(
            new SendAdminSupportMessageCommand(
                Guid.CreateVersion7(),
                new SendSupportMessageRequest("Ответ", "op-1")),
            CancellationToken.None);
        var empty = await handler.Handle(
            new SendAdminSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("   ", "op-1")),
            CancellationToken.None);
        var invalidId = await handler.Handle(
            new SendAdminSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Ответ", null)),
            CancellationToken.None);

        Assert.True(missing.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.NotFound, missing.Error.Errors[0].Code);
        Assert.True(empty.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.MessageEmpty, empty.Error.Errors[0].Code);
        Assert.True(invalidId.IsFailure);
        Assert.Equal(
            ApiErrorCodes.Support.ClientMessageIdInvalid,
            invalidId.Error.Errors[0].Code);
        Assert.Equal(0, _repository.UpdateCallCount);
    }

    [Fact]
    public async Task SendAdminMessage_WhenXminConflict_MapsToConflict409()
    {
        var (customer, admin) = SeedUsers();
        var request = SeedRequest(customer.Id);
        _repository.UpdateBehavior = _ => UnitResult.Failure(new Failure(Error.Conflict(
            ApiErrorCodes.Support.UpdateConcurrencyConflict,
            "xmin")));
        var handler = CreateSendHandler(admin.Id);

        var result = await handler.Handle(
            new SendAdminSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Ответ", "op-1")),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.Conflict, result.Error.Errors[0].Code);
    }

    [Fact]
    public async Task SendAdminMessage_WhenAuthorWasDeleted_ReturnsNullAuthor()
    {
        var (customer, admin) = SeedUsers();
        var request = SeedRequest(customer.Id);
        var deletedAdminId = Guid.CreateVersion7();
        Assert.True(request.AddOperatorMessage(
            deletedAdminId,
            "Ответ удалённого",
            "op-deleted",
            Now.AddMinutes(1)).IsSuccess);
        var handler = CreateSendHandler(admin.Id);

        var result = await handler.Handle(
            new SendAdminSupportMessageCommand(
                request.Id,
                new SendSupportMessageRequest("Ответ удалённого", "op-deleted")),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.IsNew);
        Assert.Null(result.Value.Message.Author);
    }

    [Fact]
    public async Task MarkAdminRead_UpdatesSharedMarkerAndIsAllowedWhenClosed()
    {
        var (customer, admin) = SeedUsers();
        var request = SeedRequest(customer.Id);
        _timeProvider.UtcNow = Now.AddMinutes(1);
        var handler = CreateReadHandler(admin.Id);

        var first = await handler.Handle(
            new MarkAdminSupportRequestReadCommand(request.Id),
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.Equal(Now.AddMinutes(1), request.OperatorLastReadAt);
        Assert.False(request.HasUnreadForOperator);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, request.Status);
        Assert.Equal(1, _repository.UpdateCallCount);

        Assert.True(request.Close(Now.AddMinutes(2)).IsSuccess);
        _timeProvider.UtcNow = Now.AddMinutes(3);

        var second = await handler.Handle(
            new MarkAdminSupportRequestReadCommand(request.Id),
            CancellationToken.None);

        Assert.True(second.IsSuccess);
        Assert.Equal(Now.AddMinutes(3), request.OperatorLastReadAt);
        Assert.Equal(SupportRequestStatus.Closed, request.Status);
    }

    [Fact]
    public async Task MarkAdminRead_MissingOrConflict_MapsCodes()
    {
        var (_, admin) = SeedUsers();
        var request = SeedRequest(_users.Users.First(user => user.Role == UserRole.Customer).Id);
        var handler = CreateReadHandler(admin.Id);

        var missing = await handler.Handle(
            new MarkAdminSupportRequestReadCommand(Guid.CreateVersion7()),
            CancellationToken.None);

        _repository.UpdateBehavior = _ => UnitResult.Failure(new Failure(Error.Conflict(
            ApiErrorCodes.Support.UpdateConcurrencyConflict,
            "xmin")));
        var conflict = await handler.Handle(
            new MarkAdminSupportRequestReadCommand(request.Id),
            CancellationToken.None);

        Assert.True(missing.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.NotFound, missing.Error.Errors[0].Code);
        Assert.True(conflict.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.Conflict, conflict.Error.Errors[0].Code);
    }

    [Fact]
    public async Task Close_ReturnsDetailWithContextAndRecentBookings()
    {
        var (customer, admin) = SeedUsers();
        var request = SeedRequest(customer.Id);
        SeedRecentBookings(customer.Id, 4);
        _timeProvider.UtcNow = Now.AddMinutes(5);
        var handler = CreateCloseHandler(admin.Id);

        var result = await handler.Handle(
            new CloseSupportRequestCommand(request.Id),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        var detail = result.Value;
        Assert.Equal(request.Id, detail.Id);
        Assert.Equal(SupportRequestStatus.Closed, detail.Status);
        Assert.Equal(Now.AddMinutes(5), detail.ClosedAt);
        Assert.Equal(customer.Id, detail.Customer.Id);
        Assert.Equal(customer.Email.Value, detail.Customer.Email);
        Assert.Equal("Иван Петров", detail.Customer.FullName);
        Assert.Equal(UserRole.Customer, detail.Customer.Role);
        Assert.True(detail.Customer.IsActive);
        Assert.False(detail.Customer.IsEmailVerified);
        Assert.Equal(customer.CreatedAt, detail.Customer.CreatedAt);
        Assert.Equal(3, detail.RecentBookings.Count);
        Assert.Equal(
            new[] { Now.AddDays(4), Now.AddDays(3), Now.AddDays(2) },
            detail.RecentBookings.Select(row => row.StartAt).ToArray());
        var message = Assert.Single(detail.Messages);
        Assert.Equal(SupportMessageSender.Customer, message.Sender);
        Assert.NotNull(message.Author);
        Assert.Equal(customer.Id, message.Author!.Id);
        Assert.True(detail.HasUnread);
        Assert.Equal(1, _repository.UpdateCallCount);
    }

    [Fact]
    public async Task Close_AlreadyClosed_MissingOrConflict_ReturnsExpectedCodes()
    {
        var (customer, admin) = SeedUsers();
        var request = SeedRequest(customer.Id);
        Assert.True(request.Close(Now.AddMinutes(1)).IsSuccess);
        var handler = CreateCloseHandler(admin.Id);
        var updateCallsBefore = _repository.UpdateCallCount;

        var alreadyClosed = await handler.Handle(
            new CloseSupportRequestCommand(request.Id),
            CancellationToken.None);
        var missing = await handler.Handle(
            new CloseSupportRequestCommand(Guid.CreateVersion7()),
            CancellationToken.None);

        Assert.True(alreadyClosed.IsFailure);
        Assert.Equal(ErrorType.CONFLICT, alreadyClosed.Error.Errors[0].Type);
        Assert.Equal(
            ApiErrorCodes.Support.InvalidStatus,
            alreadyClosed.Error.Errors[0].Code);
        Assert.True(missing.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.NotFound, missing.Error.Errors[0].Code);
        Assert.Equal(updateCallsBefore, _repository.UpdateCallCount);

        var active = SeedRequest(customer.Id, now: Now.AddMinutes(10), clientMessageId: "c-active");
        _repository.UpdateBehavior = _ => UnitResult.Failure(new Failure(Error.Conflict(
            ApiErrorCodes.Support.UpdateConcurrencyConflict,
            "xmin")));

        var conflict = await handler.Handle(
            new CloseSupportRequestCommand(active.Id),
            CancellationToken.None);

        Assert.True(conflict.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.Conflict, conflict.Error.Errors[0].Code);
    }

    [Fact]
    public async Task Reopen_RestoresStatusByLastMessageAuthor()
    {
        var (customer, admin) = SeedUsers();
        var customerLast = SeedRequest(customer.Id);
        Assert.True(customerLast.Close(Now.AddMinutes(1)).IsSuccess);
        var operatorLast = SeedRequest(
            customer.Id,
            now: Now.AddMinutes(10),
            clientMessageId: "c-2");
        Assert.True(operatorLast.AddOperatorMessage(
            admin.Id,
            "Ответ",
            "op-1",
            Now.AddMinutes(11)).IsSuccess);
        Assert.True(operatorLast.Close(Now.AddMinutes(12)).IsSuccess);
        var handler = CreateReopenHandler(admin.Id);

        var customerResult = await handler.Handle(
            new ReopenSupportRequestCommand(customerLast.Id),
            CancellationToken.None);
        var operatorResult = await handler.Handle(
            new ReopenSupportRequestCommand(operatorLast.Id),
            CancellationToken.None);

        Assert.True(customerResult.IsSuccess);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, customerResult.Value.Status);
        Assert.Null(customerResult.Value.ClosedAt);
        Assert.True(operatorResult.IsSuccess);
        Assert.Equal(SupportRequestStatus.AwaitingCustomer, operatorResult.Value.Status);
        Assert.Null(operatorResult.Value.ClosedAt);
    }

    [Fact]
    public async Task Reopen_ActiveOrMissing_ReturnsInvalidStatusOrNotFound()
    {
        var (customer, admin) = SeedUsers();
        var active = SeedRequest(customer.Id);
        var handler = CreateReopenHandler(admin.Id);

        var activeResult = await handler.Handle(
            new ReopenSupportRequestCommand(active.Id),
            CancellationToken.None);
        var missingResult = await handler.Handle(
            new ReopenSupportRequestCommand(Guid.CreateVersion7()),
            CancellationToken.None);

        Assert.True(activeResult.IsFailure);
        Assert.Equal(ErrorType.CONFLICT, activeResult.Error.Errors[0].Type);
        Assert.Equal(ApiErrorCodes.Support.InvalidStatus, activeResult.Error.Errors[0].Code);
        Assert.True(missingResult.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.NotFound, missingResult.Error.Errors[0].Code);
    }

    [Fact]
    public async Task GetAdminRequests_DefaultsToAwaitingFifoWithCursor()
    {
        var first = AdminRow(SupportRequestStatus.AwaitingSupport, Now.AddMinutes(1));
        var second = AdminRow(SupportRequestStatus.AwaitingSupport, Now.AddMinutes(2));
        var third = AdminRow(SupportRequestStatus.AwaitingSupport, Now.AddMinutes(3));
        AddAdminRows(first, second, third);
        var handler = new GetAdminSupportRequestsHandler(_repository);

        var pageOne = await handler.Handle(
            new GetAdminSupportRequestsQuery(null, null, 2),
            CancellationToken.None);

        Assert.True(pageOne.IsSuccess);
        Assert.Equal(AdminSupportRequestStatus.Awaiting, _repository.LastAdminStatus);
        Assert.Equal(3, _repository.LastAdminLimit);
        Assert.Equal(
            new[] { first.Id, second.Id },
            pageOne.Value.Items.Select(row => row.Id).ToArray());
        Assert.NotNull(pageOne.Value.NextCursor);

        var decoded = SupportRequestCursor.Decode(
            pageOne.Value.NextCursor!,
            SupportRequestCursor.SCOPE_AWAITING);
        Assert.True(decoded.IsSuccess);
        Assert.Equal(second.Id, decoded.Value.Id);

        var pageTwo = await handler.Handle(
            new GetAdminSupportRequestsQuery("awaiting", pageOne.Value.NextCursor, 2),
            CancellationToken.None);

        Assert.True(pageTwo.IsSuccess);
        Assert.Equal(third.Id, Assert.Single(pageTwo.Value.Items).Id);
        Assert.Null(pageTwo.Value.NextCursor);
    }

    [Fact]
    public async Task GetAdminRequests_ParsesFiltersAndOrdersDescending()
    {
        var waitingOld = AdminRow(SupportRequestStatus.AwaitingCustomer, Now.AddMinutes(1));
        var waitingNew = AdminRow(SupportRequestStatus.AwaitingCustomer, Now.AddMinutes(3));
        var closed = AdminRow(SupportRequestStatus.Closed, Now.AddMinutes(2));
        var awaiting = AdminRow(SupportRequestStatus.AwaitingSupport, Now.AddMinutes(4));
        AddAdminRows(waitingOld, waitingNew, closed, awaiting);
        var handler = new GetAdminSupportRequestsHandler(_repository);

        var waiting = await handler.Handle(
            new GetAdminSupportRequestsQuery("WAITING", null, 20),
            CancellationToken.None);

        Assert.True(waiting.IsSuccess);
        Assert.Equal(AdminSupportRequestStatus.Waiting, _repository.LastAdminStatus);
        Assert.Equal(
            new[] { waitingNew.Id, waitingOld.Id },
            waiting.Value.Items.Select(row => row.Id).ToArray());

        var closedResult = await handler.Handle(
            new GetAdminSupportRequestsQuery("closed", null, 20),
            CancellationToken.None);

        Assert.True(closedResult.IsSuccess);
        Assert.Equal(AdminSupportRequestStatus.Closed, _repository.LastAdminStatus);
        Assert.Equal(closed.Id, Assert.Single(closedResult.Value.Items).Id);

        var all = await handler.Handle(
            new GetAdminSupportRequestsQuery("all", null, 20),
            CancellationToken.None);

        Assert.True(all.IsSuccess);
        Assert.Equal(AdminSupportRequestStatus.All, _repository.LastAdminStatus);
        Assert.Equal(4, all.Value.Items.Count);
    }

    [Fact]
    public async Task GetAdminRequests_InvalidInput_Returns400()
    {
        var handler = new GetAdminSupportRequestsHandler(_repository);

        var invalidStatus = await handler.Handle(
            new GetAdminSupportRequestsQuery("bogus", null, null),
            CancellationToken.None);
        var defaultPage = await handler.Handle(
            new GetAdminSupportRequestsQuery(null, null, null),
            CancellationToken.None);
        var tooSmall = await handler.Handle(
            new GetAdminSupportRequestsQuery(null, null, 0),
            CancellationToken.None);
        var tooLarge = await handler.Handle(
            new GetAdminSupportRequestsQuery(null, null, 101),
            CancellationToken.None);
        var wrongScope = await handler.Handle(
            new GetAdminSupportRequestsQuery(
                "awaiting",
                new SupportRequestCursor(
                    Now,
                    Guid.CreateVersion7(),
                    SupportRequestCursor.SCOPE_CLOSED).Encode(),
                null),
            CancellationToken.None);
        var broken = await handler.Handle(
            new GetAdminSupportRequestsQuery("awaiting", "broken-cursor", null),
            CancellationToken.None);

        Assert.True(invalidStatus.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.InvalidStatus, invalidStatus.Error.Errors[0].Code);
        Assert.True(defaultPage.IsSuccess);
        Assert.Equal(21, _repository.LastAdminLimit);
        Assert.True(tooSmall.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.PageSizeInvalid, tooSmall.Error.Errors[0].Code);
        Assert.True(tooLarge.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.PageSizeInvalid, tooLarge.Error.Errors[0].Code);
        Assert.True(wrongScope.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.CursorInvalid, wrongScope.Error.Errors[0].Code);
        Assert.True(broken.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.CursorInvalid, broken.Error.Errors[0].Code);
    }

    [Fact]
    public async Task GetAdminRequest_ReturnsMessagesWithAuthorsCustomerAndRecentBookings()
    {
        var (customer, admin) = SeedUsers();
        var request = SeedRequest(customer.Id);
        Assert.True(request.AddOperatorMessage(
            admin.Id,
            "Ответ",
            "op-1",
            Now.AddMinutes(1)).IsSuccess);
        Assert.True(request.AddCustomerMessage(
            "Уточнение",
            "c-2",
            Now.AddMinutes(2)).IsSuccess);
        SeedRecentBookings(customer.Id, 4);
        var handler = new GetAdminSupportRequestHandler(
            _repository,
            new AdminSupportRequestDetailBuilder(_users, _bookings));

        var result = await handler.Handle(
            new GetAdminSupportRequestQuery(request.Id),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        var detail = result.Value;
        Assert.Equal(request.Id, detail.Id);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, detail.Status);
        Assert.True(detail.HasUnread);
        Assert.Equal(customer.Id, detail.Customer.Id);
        Assert.Equal(3, detail.RecentBookings.Count);
        Assert.Equal(3, detail.Messages.Count);

        var customerAuthor = detail.Messages[0].Author;
        Assert.NotNull(customerAuthor);
        Assert.Equal(customer.Id, customerAuthor.Id);
        Assert.Equal(UserRole.Customer, customerAuthor.Role);
        Assert.Equal(SupportMessageSender.Operator, detail.Messages[1].Sender);
        var adminAuthor = detail.Messages[1].Author;
        Assert.NotNull(adminAuthor);
        Assert.Equal(admin.Id, adminAuthor.Id);
        Assert.Equal("Анна Оператор", adminAuthor.FullName);
        Assert.Equal(UserRole.Admin, adminAuthor.Role);
        Assert.Equal(SupportMessageSender.Customer, detail.Messages[2].Sender);
        var secondCustomerAuthor = detail.Messages[2].Author;
        Assert.NotNull(secondCustomerAuthor);
        Assert.Equal(customer.Id, secondCustomerAuthor.Id);
    }

    [Fact]
    public async Task GetAdminRequest_DeletedAdministratorAuthorIsNull()
    {
        var (customer, _) = SeedUsers();
        var request = SeedRequest(customer.Id);
        var deletedAdminId = Guid.CreateVersion7();
        Assert.True(request.AddOperatorMessage(
            deletedAdminId,
            "Ответ удалённого",
            "op-deleted",
            Now.AddMinutes(1)).IsSuccess);
        var handler = new GetAdminSupportRequestHandler(
            _repository,
            new AdminSupportRequestDetailBuilder(_users, _bookings));

        var result = await handler.Handle(
            new GetAdminSupportRequestQuery(request.Id),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Messages[1].Author);
        Assert.NotNull(result.Value.Messages[0].Author);
    }

    [Fact]
    public async Task GetAdminRequest_Missing_ReturnsNotFound()
    {
        var handler = new GetAdminSupportRequestHandler(
            _repository,
            new AdminSupportRequestDetailBuilder(_users, _bookings));

        var result = await handler.Handle(
            new GetAdminSupportRequestQuery(Guid.CreateVersion7()),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.NotFound, result.Error.Errors[0].Code);
    }

    private (User Customer, User Admin) SeedUsers()
    {
        var customer = User.Create(
            $"support-customer-{Guid.NewGuid():N}@barbersearch.test",
            "hash",
            "Иван",
            "Петров",
            UserRole.Customer).Value;
        var admin = User.Create(
            $"support-admin-{Guid.NewGuid():N}@barbersearch.test",
            "hash",
            "Анна",
            "Оператор",
            UserRole.Admin).Value;
        _users.Add(customer);
        _users.Add(admin);

        return (customer, admin);
    }

    private SupportRequest SeedRequest(
        Guid userId,
        DateTimeOffset? now = null,
        string message = "Первое сообщение",
        string clientMessageId = "c-1")
    {
        var request = SupportRequest.Create(
            userId,
            SupportTopic.Booking,
            message,
            clientMessageId,
            now ?? Now).Value;

        _repository.Add(request);
        return request;
    }

    private void SeedRecentBookings(Guid userId, int count)
    {
        for (var index = 1; index <= count; index++)
        {
            _bookings.AddRecentSupportBooking(
                userId,
                new AdminSupportRecentBookingResponse(
                    Guid.CreateVersion7(),
                    Now.AddDays(index),
                    BookingStatus.Confirmed,
                    $"Услуга {index}",
                    $"Мастер {index}",
                    $"Салон {index}",
                    "Europe/Moscow"));
        }
    }

    private void AddAdminRows(params AdminSupportRequestSummaryResponse[] rows)
    {
        foreach (var row in rows)
        {
            _repository.AddAdminRow(row);
        }
    }

    private static AdminSupportRequestSummaryResponse AdminRow(
        SupportRequestStatus status,
        DateTimeOffset lastMessageAt)
        => new(
            Guid.CreateVersion7(),
            SupportTopic.Other,
            status,
            lastMessageAt.AddMinutes(-10),
            lastMessageAt,
            false,
            "Превью",
            SupportMessageSender.Customer,
            new AdminSupportCustomerResponse(
                Guid.CreateVersion7(),
                "client@barbersearch.test",
                "Клиент",
                UserRole.Customer));

    private SendAdminSupportMessageHandler CreateSendHandler(Guid adminId)
        => new(
            _repository,
            new FakeUnitOfWork(_repository),
            _users,
            new FakeCurrentUser(adminId, isAdmin: true),
            _timeProvider);

    private MarkAdminSupportRequestReadHandler CreateReadHandler(Guid adminId)
        => new(
            _repository,
            new FakeUnitOfWork(_repository),
            new FakeCurrentUser(adminId, isAdmin: true),
            _timeProvider);

    private CloseSupportRequestHandler CreateCloseHandler(Guid adminId)
        => new(
            _repository,
            new FakeUnitOfWork(_repository),
            new FakeCurrentUser(adminId, isAdmin: true),
            _timeProvider,
            new AdminSupportRequestDetailBuilder(_users, _bookings));

    private ReopenSupportRequestHandler CreateReopenHandler(Guid adminId)
        => new(
            _repository,
            new FakeUnitOfWork(_repository),
            new FakeCurrentUser(adminId, isAdmin: true),
            _timeProvider,
            new AdminSupportRequestDetailBuilder(_users, _bookings));
}
