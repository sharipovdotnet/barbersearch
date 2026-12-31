using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.Users.UpdateUserProfile;

/// <summary>
/// Команда обновления профиля пользователя.
/// </summary>
/// <param name="UserId">Идентификатор пользователя.</param>
/// <param name="FirstName">Новое имя.</param>
/// <param name="LastName">Новая фамилия.</param>
/// <param name="PhoneNumber">Новый телефон либо <c>null</c>.</param>
/// <param name="AvatarUrl">Новый URL аватара либо <c>null</c>.</param>
/// <param name="ExpectedUpdatedAt">
/// Ожидаемая версия профиля, которую видел пользователь; <c>null</c> — безусловная правка.
/// </param>
/// <param name="TelegramUsername">
/// Имя Telegram: <c>null</c> — не менять, пустая строка — снять, иначе новое имя.
/// Формат проверяет домен.
/// </param>
/// <param name="MaxUsername">
/// Имя MAX: <c>null</c> — не менять, пустая строка — снять, иначе новое имя.
/// Формат проверяет домен.
/// </param>
public record UpdateUserProfileCommand(
    Guid UserId,
    string FirstName,
    string LastName,
    string? PhoneNumber,
    string? AvatarUrl,
    DateTimeOffset? ExpectedUpdatedAt = null,
    string? TelegramUsername = null,
    string? MaxUsername = null) : ICommand;
