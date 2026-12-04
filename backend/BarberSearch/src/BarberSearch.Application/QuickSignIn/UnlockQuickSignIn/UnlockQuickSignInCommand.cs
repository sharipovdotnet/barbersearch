using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.QuickSignIn.UnlockQuickSignIn;

namespace BarberSearch.Application.QuickSignIn.UnlockQuickSignIn;

/// <summary>
/// Команда разблокировки по 4-значному коду.
/// </summary>
/// <remarks>
/// Команда анонимная: пользователь определяется только по привязке устройства, поэтому
/// <c>ICurrentUser</c> здесь не используется. Пара токенов выдаётся слоем Web тем же
/// <c>IssueRefreshToken</c>, что и при входе по паролю.
/// </remarks>
/// <param name="Request">Идентификатор устройства, ключ устройства и код.</param>
public sealed record UnlockQuickSignInCommand(QuickSignInUnlockRequest Request) : ICommand;
