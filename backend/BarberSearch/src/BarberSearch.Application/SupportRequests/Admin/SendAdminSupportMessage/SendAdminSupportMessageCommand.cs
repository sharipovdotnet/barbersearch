using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;

namespace BarberSearch.Application.SupportRequests.Admin.SendAdminSupportMessage;

/// <summary>Команда ответа оператора в обращение поддержки.</summary>
/// <param name="RequestId">Идентификатор обращения.</param>
/// <param name="Request">Текст и ключ идемпотентности из тела.</param>
public sealed record SendAdminSupportMessageCommand(
    Guid RequestId,
    SendSupportMessageRequest Request) : ICommand;
