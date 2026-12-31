using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.TelegramVerifications.RequestBarberProfileTelegramVerification;

/// <summary>
/// Команда выдачи одноразового кода подтверждения имени Telegram профиля барбера.
/// </summary>
/// <remarks>
/// Владение профилем проверяет обработчик: идентификатор в пути не даёт права на чужой
/// профиль. Команда не подтверждает имя сама — это делает отправитель <c>/start {code}</c>
/// в Telegram через <c>VerifyTelegramUsernameCommand</c>.
/// </remarks>
/// <param name="BarberProfileId">Профиль барбера, чьё имя Telegram подтверждается.</param>
public sealed record RequestBarberProfileTelegramVerificationCommand(Guid BarberProfileId) : ICommand;
