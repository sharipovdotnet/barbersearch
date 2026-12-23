using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Domain.SupportRequests;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.SupportRequests.CreateSupportRequest;

/// <summary>
/// Создаёт обращение текущего пользователя с первым сообщением клиента.
/// </summary>
/// <remarks>
/// <para>
/// Одно активное обращение на пользователя обеспечивают две линии: предпроверка
/// <see cref="ISupportRequestRepository.HasActiveAsync"/> и частичный уникальный индекс
/// <c>ux_support_requests_active_user</c>. Обе дают <c>409 support.request.alreadyActive</c>,
/// поэтому гонка двух <c>POST</c> не превращается в <c>500</c>.
/// </para>
/// <para>
/// Необязательный ключ идемпотентности хранится на обращении. Если ключ передан, поиск по
/// (владелец, ключ) идёт <b>до</b> проверки активного обращения: повтор запроса после обрыва
/// сети возвращает то же обращение — в том числе уже закрытое — с <c>200</c>, а не
/// <c>409 alreadyActive</c>. Тот же ключ с другой темой, текстом или первым
/// <c>clientMessageId</c> — <c>409 support.request.idempotencyConflict</c>. Ключ необязателен,
/// поэтому старый клиент без поля получает прежние <c>201</c>/<c>409</c>. Ключ не пишется в
/// журнал и в ответ.
/// </para>
/// <para>
/// Запись идёт в одной транзакции <c>IUnitOfWork</c>. Telegram-пинг отправляется только после
/// успешного коммита и только для нового обращения; его сбой не меняет результат команды.
/// В журнал попадает только идентификатор обращения — текст и авторские данные не пишутся.
/// </para>
/// </remarks>
public sealed class CreateSupportRequestHandler
    : ICommandHandler<CreateResult<SupportRequestDetailResponse>, CreateSupportRequestCommand>
{
    private readonly ISupportRequestRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;
    private readonly ISupportTelegramNotifier _notifier;
    private readonly ILogger<CreateSupportRequestHandler> _logger;

    public CreateSupportRequestHandler(
        ISupportRequestRepository repository,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        TimeProvider timeProvider,
        ISupportTelegramNotifier notifier,
        ILogger<CreateSupportRequestHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(notifier);
        ArgumentNullException.ThrowIfNull(logger);

        _repository = repository;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
        _notifier = notifier;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<Result<CreateResult<SupportRequestDetailResponse>, Failure>> Handle(
        CreateSupportRequestCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var userIdResult = _currentUser.RequireUserId();
        if (userIdResult.IsFailure)
        {
            return userIdResult.Error;
        }

        var userId = userIdResult.Value;
        var now = _timeProvider.GetUtcNow();
        var request = command.Request;

        // Ключ нормализуется и проверяется до обращения к репозиторию: слишком длинный ключ —
        // 400 support.request.idempotencyKey, а не ошибка инфраструктуры.
        var idempotencyKey = SupportRequest.NormalizeIdempotencyKey(request.IdempotencyKey);
        if (SupportRequest.ValidateIdempotencyKey(idempotencyKey) is { } idempotencyKeyError)
        {
            return new Failure(idempotencyKeyError);
        }

        Failure? addFailure = null;

        var createdResult = await _unitOfWork.ExecuteAsync<CreateOutcome>(
            async token =>
            {
                // Повтор по ключу проверяется раньше активности и валидации нового тела:
                // уже созданное обращение (в том числе закрытое) возвращается повтором.
                if (idempotencyKey is not null)
                {
                    var existingResult = await _repository.GetByIdempotencyKeyAsync(
                        userId,
                        idempotencyKey,
                        token);
                    if (existingResult.IsSuccess)
                    {
                        if (Matches(existingResult.Value, request))
                        {
                            return Result.Success<CreateOutcome, Failure>(
                                new CreateOutcome(existingResult.Value, IsNew: false));
                        }

                        return Result.Failure<CreateOutcome, Failure>(new Failure(Error.Conflict(
                            ApiErrorCodes.Support.RequestIdempotencyConflict,
                            "A support request with this idempotency key already exists with a different payload.")));
                    }

                    if (!existingResult.Error.Errors.Any(error => error.Type == ErrorType.NOT_FOUND))
                    {
                        return Result.Failure<CreateOutcome, Failure>(existingResult.Error);
                    }
                }

                // Домен проверяет тему, текст и clientMessageId до обращения к базе.
                var created = SupportRequest.Create(
                    userId,
                    request.Topic,
                    request.Message,
                    request.ClientMessageId ?? string.Empty,
                    now,
                    idempotencyKey);
                if (created.IsFailure)
                {
                    return Result.Failure<CreateOutcome, Failure>(created.Error);
                }

                var activeResult = await _repository.HasActiveAsync(userId, token);
                if (activeResult.IsFailure)
                {
                    return Result.Failure<CreateOutcome, Failure>(activeResult.Error);
                }

                if (activeResult.Value)
                {
                    return Result.Failure<CreateOutcome, Failure>(
                        SupportRequestFailures.AlreadyActive());
                }

                var added = await _repository.AddAsync(created.Value, token);
                if (added.IsFailure)
                {
                    addFailure = added.Error;

                    return Result.Failure<CreateOutcome, Failure>(added.Error);
                }

                return Result.Success<CreateOutcome, Failure>(
                    new CreateOutcome(created.Value, IsNew: true));
            },
            cancellationToken);

        if (createdResult.IsFailure)
        {
            // Транзакция уже откатилась. Гонка по ключу идемпотентности перечитывается вне её:
            // победитель уже закоммитил обращение, возвращаем его (или конфликт тела).
            if (idempotencyKey is not null && addFailure is not null && IsAddUniqueViolation(addFailure))
            {
                var raced = await _repository.GetByIdempotencyKeyAsync(
                    userId,
                    idempotencyKey,
                    cancellationToken);
                if (raced.IsSuccess)
                {
                    if (Matches(raced.Value, request))
                    {
                        return new CreateResult<SupportRequestDetailResponse>(
                            SupportRequestMapper.ToDetail(raced.Value),
                            IsNew: false);
                    }

                    return new Failure(Error.Conflict(
                        ApiErrorCodes.Support.RequestIdempotencyConflict,
                        "A support request with this idempotency key already exists with a different payload."));
                }
            }

            // Частичный уникальный индекс активного обращения — прежний 409 alreadyActive.
            if (addFailure is not null && IsAddUniqueViolation(addFailure))
            {
                return SupportRequestFailures.AlreadyActive();
            }

            return createdResult.Error;
        }

        var outcome = createdResult.Value;

        if (outcome.IsNew)
        {
            // Пинг — только после успешного коммита и только для нового обращения.
            await _notifier.NotifyNewCustomerMessageAsync(
                outcome.Request,
                isNewRequest: true,
                cancellationToken);

            // Только идентификатор: тема, текст и данные клиента в журнал не попадают.
            _logger.LogInformation(
                "Support request {SupportRequestId} has been created.",
                outcome.Request.Id);
        }
        else
        {
            _logger.LogInformation(
                "Support request {SupportRequestId} has been returned by idempotency key.",
                outcome.Request.Id);
        }

        return new CreateResult<SupportRequestDetailResponse>(
            SupportRequestMapper.ToDetail(outcome.Request),
            outcome.IsNew);
    }

    /// <summary>
    /// Проверяет, что повтор с тем же ключом несёт то же тело: тему, нормализованный текст
    /// первого сообщения и его <c>clientMessageId</c>.
    /// </summary>
    private static bool Matches(SupportRequest request, CreateSupportRequestRequest incoming)
    {
        var firstMessage = request.Messages
            .OrderBy(message => message.CreatedAt)
            .ThenBy(message => message.Id)
            .FirstOrDefault();

        if (firstMessage is null)
        {
            return false;
        }

        var message = incoming.Message?.Trim() ?? string.Empty;
        var clientMessageId = incoming.ClientMessageId?.Trim() ?? string.Empty;

        return request.Topic == incoming.Topic
            && string.Equals(firstMessage.Body, message, StringComparison.Ordinal)
            && string.Equals(firstMessage.ClientMessageId, clientMessageId, StringComparison.Ordinal);
    }

    private static bool IsAddUniqueViolation(Failure failure)
        => failure.Errors.Any(error => error.Code == ApiErrorCodes.Support.AddUniqueViolation);

    private sealed record CreateOutcome(
        SupportRequest Request,
        bool IsNew);
}
