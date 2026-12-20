using BarberSearch.Domain.Users;

namespace BarberSearch.Contracts.SupportRequests.Admin;

/// <summary>
/// Контекст клиента в админской карточке обращения: контакты, доступ и подтверждения.
/// </summary>
/// <param name="Id">Идентификатор клиента.</param>
/// <param name="Email">Email клиента.</param>
/// <param name="FullName">Полное имя либо email, если имя не заполнено.</param>
/// <param name="Role">Роль клиента.</param>
/// <param name="IsActive">Открыт ли доступ к сервису.</param>
/// <param name="IsEmailVerified">Подтверждён ли email.</param>
/// <param name="CreatedAt">Когда создан аккаунт.</param>
public record AdminSupportCustomerDetailResponse(
    Guid Id,
    string Email,
    string FullName,
    UserRole Role,
    bool IsActive,
    bool IsEmailVerified,
    DateTimeOffset CreatedAt);
