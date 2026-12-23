namespace BarberSearch.Contracts.Users.UpdateUserProfile;

/// <summary>
/// Данные запроса на обновление профиля пользователя.
/// </summary>
/// <remarks>
/// Email здесь нет: смена адреса — отдельный сценарий с подтверждением, а не правка профиля.
/// <see cref="PhoneNumber"/> и <see cref="AvatarUrl"/> nullable, чтобы значение можно было очистить.
/// <see cref="ExpectedUpdatedAt"/> — необязательная ожидаемая версия (момент последнего
/// изменения, который видел пользователь); <c>null</c> — прежнее безусловное поведение.
/// </remarks>
public record UpdateUserProfileRequest(
    string FirstName,
    string LastName,
    string? PhoneNumber,
    string? AvatarUrl,
    DateTimeOffset? ExpectedUpdatedAt = null);
