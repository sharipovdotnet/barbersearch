using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Application.Users;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests.Admin.SendAdminSupportMessage;

/// <summary>
/// Ответ оператора в обращение поддержки.
/// </summary>
/// <remarks>
/// <para>
/// Повтор с тем же <c>clientMessageId</c> возвращает существующее сообщение с
/// <c>IsNew = false</c> — даже в закрытом обращении. Новое сообщение в закрытое обращение —
/// <c>409 support.request.closed</c> (сначала переоткрыть).
/// Гонка на уникальном индексе перечитывает сообщение победителя, проигранный <c>xmin</c> —
/// <c>409 support.request.conflict</c>.
/// </para>
/// <para>
/// Пинг в Telegram на сообщения оператора не отправляется. Автор сообщения сохраняется в
/// <c>author_user_id</c> и возвращается в админском контракте; при удалённом администраторе
/// автор — <c>null</c>. В автор ответа попадают id, email, имя и роль.
/// </para>
/// </remarks>
public sealed class SendAdminSupportMessageHandler
    : ICommandHandler<
        SupportMessageSendResult<AdminSupportMessageResponse>,
        SendAdminSupportMessageCommand>
{
    private readonly ISupportRequestRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserRepository _users;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;

    public SendAdminSupportMessageHandler(
        ISupportRequestRepository repository,
        IUnitOfWork unitOfWork,
        IUserRepository users,
        ICurrentUser currentUser,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _repository = repository;
        _unitOfWork = unitOfWork;
        _users = users;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public async Task<Result<SupportMessageSendResult<AdminSupportMessageResponse>, Failure>> Handle(
        SendAdminSupportMessageCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var adminIdResult = _currentUser.RequireUserId();
        if (adminIdResult.IsFailure)
        {
            return adminIdResult.Error;
        }

        var adminId = adminIdResult.Value;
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

                var existing = request.FindMessage(clientMessageId);
                if (existing is not null)
                {
                    return new SendOutcome(request, existing, IsNew: false);
                }

                if (request.Status == SupportRequestStatus.Closed)
                {
                    return SupportRequestFailures.Closed();
                }

                var added = request.AddOperatorMessage(
                    adminId,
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
        var author = await MapAuthorAsync(outcome.Message, cancellationToken);
        var response = new AdminSupportMessageResponse(
            outcome.Message.Id,
            outcome.Message.Sender,
            outcome.Message.Body,
            outcome.Message.CreatedAt,
            author);

        return new SupportMessageSendResult<AdminSupportMessageResponse>(response, outcome.IsNew);
    }

    private async Task<AdminSupportMessageAuthorResponse?> MapAuthorAsync(
        SupportMessage message,
        CancellationToken cancellationToken)
    {
        if (message.AuthorUserId is not { } authorId)
        {
            return null;
        }

        var authorResult = await _users.GetAdminByIdAsync(authorId, cancellationToken);

        return authorResult.IsSuccess
            ? SupportRequestAdminMapper.ToAuthor(authorResult.Value)
            : null;
    }

    private sealed record SendOutcome(
        SupportRequest Request,
        SupportMessage Message,
        bool IsNew);
}
