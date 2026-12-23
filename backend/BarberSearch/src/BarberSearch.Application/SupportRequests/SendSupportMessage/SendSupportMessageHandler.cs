using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Domain.SupportRequests;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests.SendSupportMessage;

/// <summary>
/// Отправка сообщения клиентом в своё обращение.
/// </summary>
/// <remarks>
/// <para>
/// Порядок проверок: владение, идемпотентность, закрытость. Чужое обращение —
/// <c>404 support.request.notFound</c>; повтор с тем же <c>clientMessageId</c> возвращает
/// существующее сообщение с признаком <c>IsNew = false</c> и не отправляет повторный пинг —
/// даже в закрытом обращении, иначе потерянный ответ после отправки и последующее закрытие
/// давали бы ложный отказ. Новое сообщение в закрытое обращение — <c>409
/// support.request.closed</c>.
/// </para>
/// <para>
/// Гонка двух одинаковых запросов закрывается уникальным индексом
/// <c>(request_id, client_message_id)</c>: проигравший получает <c>support.update.uniqueViolation</c>,
/// перечитывает обращение и возвращает сообщение победителя. Проигранный <c>xmin</c> —
/// <c>409 support.request.conflict</c>. Пинг — только после коммита и только для нового
/// сообщения клиента.
/// </para>
/// </remarks>
public sealed class SendSupportMessageHandler
    : ICommandHandler<SupportMessageSendResult<SupportMessageResponse>, SendSupportMessageCommand>
{
    private readonly ISupportRequestRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;
    private readonly ISupportTelegramNotifier _notifier;

    public SendSupportMessageHandler(
        ISupportRequestRepository repository,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        TimeProvider timeProvider,
        ISupportTelegramNotifier notifier)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(notifier);

        _repository = repository;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
        _notifier = notifier;
    }

    /// <inheritdoc />
    public async Task<Result<SupportMessageSendResult<SupportMessageResponse>, Failure>> Handle(
        SendSupportMessageCommand command,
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
        var clientMessageId = command.Request.ClientMessageId ?? string.Empty;

        var sendResult = await _unitOfWork.ExecuteAsync<SendOutcome>(
            async token =>
            {
                var requestResult = await _repository.GetByIdAsync(command.RequestId, token);
                if (requestResult.IsFailure)
                {
                    return requestResult.Error;
                }

                var request = requestResult.Value;

                if (request.UserId != userId)
                {
                    return SupportRequestFailures.NotFound(command.RequestId);
                }

                var existing = request.FindMessage(clientMessageId);
                if (existing is not null)
                {
                    return new SendOutcome(request, existing, IsNew: false);
                }

                if (request.Status == SupportRequestStatus.Closed)
                {
                    return SupportRequestFailures.Closed();
                }

                var added = request.AddCustomerMessage(
                    command.Request.Body,
                    clientMessageId,
                    now);
                if (added.IsFailure)
                {
                    return added.Error;
                }

                var saved = await _repository.UpdateAsync(request, token);
                if (saved.IsFailure)
                {
                    if (SupportRequestFailures.IsUniqueViolation(saved.Error))
                    {
                        // Гонка двух одинаковых отправок: победитель уже закоммитил сообщение
                        // (PostgreSQL держит уникальность до его коммита), возвращаем его.
                        var reloadedResult = await _repository.GetByIdAsync(
                            command.RequestId,
                            token);
                        if (reloadedResult.IsSuccess
                            && reloadedResult.Value.FindMessage(clientMessageId) is { } winner)
                        {
                            return new SendOutcome(
                                reloadedResult.Value,
                                winner,
                                IsNew: false);
                        }

                        return saved.Error;
                    }

                    return SupportRequestFailures.MapUpdateFailure(saved.Error);
                }

                return new SendOutcome(request, added.Value, IsNew: true);
            },
            cancellationToken);

        if (sendResult.IsFailure)
        {
            return sendResult.Error;
        }

        var outcome = sendResult.Value;

        if (outcome.IsNew)
        {
            // Только после успешного коммита; повтор и прочие действия не пингуют.
            await _notifier.NotifyNewCustomerMessageAsync(
                outcome.Request,
                isNewRequest: false,
                cancellationToken);
        }

        return new SupportMessageSendResult<SupportMessageResponse>(
            SupportRequestMapper.ToMessage(outcome.Message),
            outcome.IsNew);
    }

    private sealed record SendOutcome(
        SupportRequest Request,
        SupportMessage Message,
        bool IsNew);
}
