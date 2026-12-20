using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.SupportRequests.Admin.MarkAdminSupportRequestRead;

/// <summary>Команда отметки обращения прочитанным оператором.</summary>
/// <param name="RequestId">Идентификатор обращения.</param>
public sealed record MarkAdminSupportRequestReadCommand(Guid RequestId) : ICommand;
