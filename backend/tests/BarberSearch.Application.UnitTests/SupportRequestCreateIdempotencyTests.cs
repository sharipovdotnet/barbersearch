using BarberSearch.Application.SupportRequests.CreateSupportRequest;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Domain;
using BarberSearch.Domain.SupportRequests;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Идемпотентное создание обращения поддержки по ключу: повтор возвращает то же обращение
/// (в том числе закрытое), другое тело — конфликт, другой ключ при активном — alreadyActive.
/// </summary>
public class SupportRequestCreateIdempotencyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeSupportRequestRepository _repository = new();
    private readonly FakeSupportTelegramNotifier _notifier = new();
    private readonly FakeTimeProvider _timeProvider = new(Now);
    private readonly Guid _userId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task Create_ReplayWithSameKeyAndPayload_ReturnsExistingDetailWithoutSecondAddOrPing()
    {
        var handler = CreateHandler();
        var command = new CreateSupportRequestCommand(new CreateSupportRequestRequest(
            SupportTopic.Booking,
            "  Помогите с записью  ",
            "c-1",
            "request-key"));

        var first = await handler.Handle(command, CancellationToken.None);
        var second = await handler.Handle(command, CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(first.Value.IsNew);
        Assert.True(second.IsSuccess);
        Assert.False(second.Value.IsNew);
        Assert.Equal(first.Value.Value.Id, second.Value.Value.Id);
        Assert.Equal(1, _repository.AddCallCount);
        Assert.Single(_notifier.Calls);
    }

    [Fact]
    public async Task Create_ReplayWithSameKeyAfterClose_ReturnsClosedDetailWithoutPing()
    {
        var handler = CreateHandler();
        var command = new CreateSupportRequestCommand(new CreateSupportRequestRequest(
            SupportTopic.Booking,
            "Помогите с записью",
            "c-1",
            "request-key"));
        var first = await handler.Handle(command, CancellationToken.None);
        var stored = Assert.Single(_repository.Requests);
        Assert.True(stored.Close(Now.AddMinutes(1)).IsSuccess);

        var second = await handler.Handle(command, CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.False(second.Value.IsNew);
        Assert.Equal(SupportRequestStatus.Closed, second.Value.Value.Status);
        Assert.Equal(first.Value.Value.Id, second.Value.Value.Id);
        Assert.Equal(1, _repository.AddCallCount);
        Assert.Single(_notifier.Calls);
    }

    [Fact]
    public async Task Create_WithSameKeyAndDifferentPayload_ReturnsIdempotencyConflict()
    {
        var handler = CreateHandler();

        var first = await handler.Handle(
            new CreateSupportRequestCommand(new CreateSupportRequestRequest(
                SupportTopic.Booking,
                "Помогите с записью",
                "c-1",
                "request-key")),
            CancellationToken.None);
        var second = await handler.Handle(
            new CreateSupportRequestCommand(new CreateSupportRequestRequest(
                SupportTopic.Other,
                "Другое тело",
                "c-1",
                "request-key")),
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsFailure);
        Assert.Equal(ErrorType.CONFLICT, second.Error.Errors[0].Type);
        Assert.Equal(ApiErrorCodes.Support.RequestIdempotencyConflict, second.Error.Errors[0].Code);
        Assert.Equal(1, _repository.AddCallCount);
        Assert.Single(_notifier.Calls);
    }

    [Fact]
    public async Task Create_WithDifferentKeyWhileActiveExists_ReturnsAlreadyActive()
    {
        var handler = CreateHandler();

        var first = await handler.Handle(
            new CreateSupportRequestCommand(new CreateSupportRequestRequest(
                SupportTopic.Booking,
                "Помогите с записью",
                "c-1",
                "first-key")),
            CancellationToken.None);
        var second = await handler.Handle(
            new CreateSupportRequestCommand(new CreateSupportRequestRequest(
                SupportTopic.Other,
                "Второе обращение",
                "c-2",
                "second-key")),
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.AlreadyActive, second.Error.Errors[0].Code);
        Assert.Equal(1, _repository.AddCallCount);
        Assert.Single(_notifier.Calls);
    }

    [Fact]
    public async Task Create_WithTooLongKey_ReturnsValidationBeforeRepositoryAccess()
    {
        var handler = CreateHandler();

        var result = await handler.Handle(
            new CreateSupportRequestCommand(new CreateSupportRequestRequest(
                SupportTopic.Other,
                "Текст",
                "c-1",
                new string('a', Constants.MAX_IDEMPOTENCY_KEY_LENGTH + 1))),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.VALIDATION, result.Error.Errors[0].Type);
        Assert.Equal(ApiErrorCodes.Support.RequestIdempotencyKeyInvalid, result.Error.Errors[0].Code);
        Assert.Equal(0, _repository.AddCallCount);
        Assert.Empty(_notifier.Calls);
    }

    [Fact]
    public async Task Create_WhenUniqueIndexRace_ReturnsWinnerRequestWithoutPing()
    {
        var winner = SupportRequest.Create(
            _userId,
            SupportTopic.Booking,
            "Помогите с записью",
            "c-1",
            Now,
            "race-key").Value;
        var reads = 0;
        _repository.OnGetByIdempotencyKey = (_, _) =>
        {
            reads++;

            return reads == 1
                ? Result.Failure<SupportRequest, Failure>(new Failure(Error.NotFound(
                    ApiErrorCodes.Support.NotFound,
                    "Not found.")))
                : Result.Success<SupportRequest, Failure>(winner);
        };
        _repository.AddBehavior = _ => UnitResult.Failure<Failure>(new Failure(Error.Conflict(
            ApiErrorCodes.Support.AddUniqueViolation,
            "race")));
        var handler = CreateHandler();

        var result = await handler.Handle(
            new CreateSupportRequestCommand(new CreateSupportRequestRequest(
                SupportTopic.Booking,
                "Помогите с записью",
                "c-1",
                "race-key")),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.IsNew);
        Assert.Equal(winner.Id, result.Value.Value.Id);
        Assert.Equal(1, _repository.AddCallCount);
        Assert.Empty(_notifier.Calls);
    }

    private CreateSupportRequestHandler CreateHandler()
        => new(
            _repository,
            new FakeUnitOfWork(_repository),
            new FakeCurrentUser(_userId),
            _timeProvider,
            _notifier,
            new RecordingLogger<CreateSupportRequestHandler>());
}
