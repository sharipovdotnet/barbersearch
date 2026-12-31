namespace BarberSearch.Contracts.Users.UpdateUserProfile;

/// <summary>
/// Данные запроса на обновление профиля пользователя.
/// </summary>
/// <remarks>
/// Email здесь нет: смена адреса — отдельный сценарий с подтверждением, а не правка профиля.
/// <see cref="PhoneNumber"/> и <see cref="AvatarUrl"/> nullable, чтобы значение можно было очистить.
/// <see cref="ExpectedUpdatedAt"/> — необязательная ожидаемая версия (момент последнего
/// изменения, который видел пользователь); <c>null</c> — прежнее безусловное поведение.
/// <see cref="TelegramUsername"/> = <c>null</c> означает «не менять»: старый клиент не знает
/// о поле и не должен его очищать. Пустая и пробельная строка явно снимают имя, непустая —
/// нормализуется и заменяет текущее; формат проверяет домен.
/// <see cref="MaxUsername"/> = <c>null</c> означает «не менять»; пустая и пробельная строка
/// явно снимают имя MAX, непустая — нормализуется и заменяет текущее; формат проверяет домен.
/// </remarks>
public record UpdateUserProfileRequest(
    string FirstName,
    string LastName,
    string? PhoneNumber,
    string? AvatarUrl,
    DateTimeOffset? ExpectedUpdatedAt = null,
    string? TelegramUsername = null,
    string? MaxUsername = null);
