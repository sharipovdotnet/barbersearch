using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Contracts.Users.Admin;

namespace BarberSearch.Application.SupportRequests.Admin;

/// <summary>
/// Проекция пользователей в админские контракты поддержки.
/// </summary>
public static class SupportRequestAdminMapper
{
    /// <summary>
    /// Полное имя: «Имя Фамилия» после обрезки; если имя пустое — email.
    /// </summary>
    /// <param name="firstName">Имя.</param>
    /// <param name="lastName">Фамилия.</param>
    /// <param name="email">Email — запасное отображаемое значение.</param>
    public static string FullName(string firstName, string lastName, string email)
    {
        var fullName = $"{firstName} {lastName}".Trim();

        return string.IsNullOrWhiteSpace(fullName) ? email : fullName;
    }

    /// <summary>Клиент в строке админской очереди.</summary>
    public static AdminSupportCustomerResponse ToSummaryCustomer(AdminUserDetailResponse user)
    {
        ArgumentNullException.ThrowIfNull(user);

        return new AdminSupportCustomerResponse(
            user.Id,
            user.Email,
            FullName(user.FirstName, user.LastName, user.Email),
            user.Role);
    }

    /// <summary>Контекст клиента в админской карточке обращения.</summary>
    public static AdminSupportCustomerDetailResponse ToDetailCustomer(AdminUserDetailResponse user)
    {
        ArgumentNullException.ThrowIfNull(user);

        return new AdminSupportCustomerDetailResponse(
            user.Id,
            user.Email,
            FullName(user.FirstName, user.LastName, user.Email),
            user.Role,
            user.IsActive,
            user.IsEmailVerified,
            user.CreatedAt);
    }

    /// <summary>Автор сообщения в админской ленте.</summary>
    public static AdminSupportMessageAuthorResponse ToAuthor(AdminUserDetailResponse user)
    {
        ArgumentNullException.ThrowIfNull(user);

        return new AdminSupportMessageAuthorResponse(
            user.Id,
            user.Email,
            FullName(user.FirstName, user.LastName, user.Email),
            user.Role);
    }
}
