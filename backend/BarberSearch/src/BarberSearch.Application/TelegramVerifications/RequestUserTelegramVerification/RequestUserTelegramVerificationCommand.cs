using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.TelegramVerifications.RequestUserTelegramVerification;

/// <summary>
/// Команда выдачи одноразового кода подтверждения имени Telegram текущего пользователя.
/// </summary>
/// <remarks>
/// Параметров нет: пользователь берётся из сессии. Команда не подтверждает имя сама —
/// владение докажет отправитель <c>/start {code}</c> в Telegram, а вебхук или polling
/// передаст результат в <c>VerifyTelegramUsernameCommand</c>.
/// </remarks>
public sealed record RequestUserTelegramVerificationCommand : ICommand;
