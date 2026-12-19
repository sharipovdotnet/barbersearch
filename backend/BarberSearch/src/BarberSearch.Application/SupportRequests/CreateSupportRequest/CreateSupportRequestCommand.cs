using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;

namespace BarberSearch.Application.SupportRequests.CreateSupportRequest;

/// <summary>Команда создания обращения с первым сообщением.</summary>
/// <param name="Request">Данные запроса из тела.</param>
public sealed record CreateSupportRequestCommand(CreateSupportRequestRequest Request) : ICommand;
