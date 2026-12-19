using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;

namespace BarberSearch.Application.SupportRequests.SendSupportMessage;

/// <summary>Команда отправки сообщения клиентом в своё обращение.</summary>
/// <param name="RequestId">Идентификатор обращения.</param>
/// <param name="Request">Текст и ключ идемпотентности из тела.</param>
public sealed record SendSupportMessageCommand(
    Guid RequestId,
    SendSupportMessageRequest Request) : ICommand;
