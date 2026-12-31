using BarberSearch.Domain.Common;
using BarberSearch.Domain.Users;

namespace BarberSearch.Contracts.Users.Admin;

/// <summary>
/// Админская карточка пользователя: контакты, доступ, подтверждения и профиль барбера.
/// </summary>
/// <remarks>
/// Читается по прямому URL <c>GET api/admin/users/{id}</c> и не пересекается с публичными
/// контрактами. Телефон и аватар показываются администратору, потому что без них
/// поддержка не может связаться с человеком.
/// <para>
/// Запись согласия (#42) отдаётся редакцией и временем; IP-адрес не покидает базу —
/// это персональные данные, и администратору для карточки он не нужен.
/// </para>
/// </remarks>
/// <param name="Id">Идентификатор пользователя.</param>
/// <param name="Email">Адрес электронной почты.</param>
/// <param name="FirstName">Имя.</param>
/// <param name="LastName">Фамилия.</param>
/// <param name="PhoneNumber">Телефон либо <c>null</c>.</param>
/// <param name="AvatarUrl">
/// Ссылка на аватар либо <c>null</c>, если он не загружен. Скрытое и неодобренное фото
/// администратор видит: значение остаётся сырым, состояния — в <paramref name="IsAvatarBlocked"/>,
/// <paramref name="AvatarModerationStatus"/> и <paramref name="AvatarRejectionReason"/>.
/// </param>
/// <param name="Role">Роль пользователя.</param>
/// <param name="IsActive">Открыт ли доступ к сервису.</param>
/// <param name="IsEmailVerified">Подтверждён ли email.</param>
/// <param name="IsPhoneVerified">Подтверждён ли телефон.</param>
/// <param name="BarberProfileId">Идентификатор привязанного профиля барбера.</param>
/// <param name="BarberProfile">Сам профиль барбера либо <c>null</c>, если он не привязан.</param>
/// <param name="LastLoginAt">Последний вход либо <c>null</c>.</param>
/// <param name="LockoutEnd">Конец блокировки входа после неудачных попыток либо <c>null</c>.</param>
/// <param name="FailedLoginAttempts">Сколько неудачных попыток входа подряд записано.</param>
/// <param name="CreatedAt">Когда пользователь создан.</param>
/// <param name="UpdatedAt">Когда пользователь последний раз менялся.</param>
/// <param name="ConsentPolicyVersion">Редакция Политики, на которую дано согласие, либо <c>null</c>.</param>
/// <param name="ConsentedAt">Когда дано согласие (UTC) либо <c>null</c>.</param>
/// <param name="IsAvatarBlocked">Скрыт ли аватар администратором.</param>
/// <param name="AvatarModerationStatus">
/// Состояние проверки аватара: администратор видит, ждёт ли кадр решения, одобрен или отклонён.
/// </param>
/// <param name="AvatarRejectionReason">
/// Причина отказа либо <c>null</c>. Текст администратора; в аудит и логи не попадает.
/// </param>
/// <param name="TelegramUsername">
/// Имя пользователя Telegram в каноническом виде либо <c>null</c>, если имя не задано.
/// Администратор видит его, чтобы связаться с человеком; имя — адрес доставки,
/// а не доказательство владения.
/// </param>
/// <param name="IsTelegramUsernameVerified">
/// Подтверждено ли владение текущим именем Telegram через бота. <c>false</c> и тогда,
/// когда имени нет.
/// </param>
/// <param name="MaxUsername">
/// Имя пользователя MAX в каноническом виде либо <c>null</c>, если имя не задано.
/// Администратор видит его, чтобы связаться с человеком; подтверждения у имени MAX нет.
/// </param>
public record AdminUserDetailResponse(
    Guid Id,
    string Email,
    string FirstName,
    string LastName,
    string? PhoneNumber,
    string? AvatarUrl,
    UserRole Role,
    bool IsActive,
    bool IsEmailVerified,
    bool IsPhoneVerified,
    Guid? BarberProfileId,
    AdminUserBarberProfileResponse? BarberProfile,
    DateTimeOffset? LastLoginAt,
    DateTimeOffset? LockoutEnd,
    int FailedLoginAttempts,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? ConsentPolicyVersion,
    DateTimeOffset? ConsentedAt,
    bool IsAvatarBlocked,
    PhotoModerationStatus AvatarModerationStatus,
    string? AvatarRejectionReason,
    string? TelegramUsername,
    bool IsTelegramUsernameVerified,
    string? MaxUsername);
