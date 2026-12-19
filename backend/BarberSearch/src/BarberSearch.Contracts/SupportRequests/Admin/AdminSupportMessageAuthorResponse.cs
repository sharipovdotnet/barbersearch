using BarberSearch.Domain.Users;

namespace BarberSearch.Contracts.SupportRequests.Admin;

/// <summary>
/// Автор сообщения в админской ленте: администратор либо клиент.
/// </summary>
/// <param name="Id">Идентификатор автора.</param>
/// <param name="Email">Email автора.</param>
/// <param name="FullName">Полное имя либо email, если имя не заполнено.</param>
/// <param name="Role">Роль автора.</param>
public record AdminSupportMessageAuthorResponse(
    Guid Id,
    string Email,
    string FullName,
    UserRole Role);
