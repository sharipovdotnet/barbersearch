using BarberSearch.Domain.Users;

namespace BarberSearch.Contracts.SupportRequests.Admin;

/// <summary>
/// Клиент в строке админской очереди поддержки: минимальный контекст для выбора обращения.
/// </summary>
/// <param name="Id">Идентификатор клиента.</param>
/// <param name="Email">Email клиента.</param>
/// <param name="FullName">Полное имя либо email, если имя не заполнено.</param>
/// <param name="Role">Роль клиента.</param>
public record AdminSupportCustomerResponse(
    Guid Id,
    string Email,
    string FullName,
    UserRole Role);
