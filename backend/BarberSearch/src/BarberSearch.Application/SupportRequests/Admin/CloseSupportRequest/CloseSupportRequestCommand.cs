using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.SupportRequests.Admin.CloseSupportRequest;

/// <summary>Команда закрытия обращения оператором.</summary>
/// <param name="RequestId">Идентификатор обращения.</param>
public sealed record CloseSupportRequestCommand(Guid RequestId) : ICommand;
