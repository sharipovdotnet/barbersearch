using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.SupportRequests.Admin.ReopenSupportRequest;

/// <summary>Команда переоткрытия обращения оператором.</summary>
/// <param name="RequestId">Идентификатор обращения.</param>
public sealed record ReopenSupportRequestCommand(Guid RequestId) : ICommand;
