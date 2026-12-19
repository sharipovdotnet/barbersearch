using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.SupportRequests.MarkSupportRequestRead;

/// <summary>Команда отметки своего обращения прочитанным клиентом.</summary>
/// <param name="RequestId">Идентификатор обращения.</param>
public sealed record MarkSupportRequestReadCommand(Guid RequestId) : ICommand;
