using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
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
/// поэтому гонка двух <c>POST</c> не превращается в <c>500</c>. Повторное создание с тем же
/// первым <c>clientMessageId</c> идемпотентным возвратом не считается: клиент получает
/// <c>409</c> и загружает активное обращение через <c>GET api/support/active</c>.
/// </para>
/// <para>
/// Запись идёт в одной транзакции <c>IUnitOfWork</c>. Telegram-пинг отправляется только после
/// успешного коммита и только для нового обращения; его сбой не меняет результат команды.
/// В журнал попадает только идентификатор обращения — текст и авторские данные не пишутся.
/// </para>
/// </remarks>
public sealed class CreateSupportRequestHandler
    : ICommandHandler<SupportRequestDetailResponse, CreateSupportRequestCommand>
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
    public async Task<Result<SupportRequestDetailResponse, Failure>> Handle(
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

        var createdResult = await _unitOfWork.ExecuteAsync<SupportRequest>(
            async token =>
            {
                // Домен проверяет тему, текст и clientMessageId до обращения к базе.
                var created = SupportRequest.Create(
                    userId,
                    request.Topic,
                    request.Message,
                    request.ClientMessageId ?? string.Empty,
                    now);
                if (created.IsFailure)
                {
                    return created.Error;
                }

                var activeResult = await _repository.HasActiveAsync(userId, token);
                if (activeResult.IsFailure)
                {
                    return activeResult.Error;
                }

                if (activeResult.Value)
                {
                    return SupportRequestFailures.AlreadyActive();
                }

                var added = await _repository.AddAsync(created.Value, token);
                if (added.IsFailure)
                {
                    if (added.Error.Errors.Any(error =>
                            error.Code == ApiErrorCodes.Support.AddUniqueViolation))
                    {
                        return SupportRequestFailures.AlreadyActive();
                    }

                    return added.Error;
                }

                return created.Value;
            },
            cancellationToken);

        if (createdResult.IsFailure)
        {
            return createdResult.Error;
        }

        var createdRequest = createdResult.Value;

        // Пинг — только после успешного коммита и только для нового обращения.
        await _notifier.NotifyNewCustomerMessageAsync(
            createdRequest,
            isNewRequest: true,
            cancellationToken);

        // Только идентификатор: тема, текст и данные клиента в журнал не попадают.
        _logger.LogInformation(
            "Support request {SupportRequestId} has been created.",
            createdRequest.Id);

        return SupportRequestMapper.ToDetail(createdRequest);
    }
}
