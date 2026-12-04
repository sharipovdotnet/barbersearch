using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.QuickSignIn.RevokeQuickSignInDevice;

namespace BarberSearch.Application.QuickSignIn.RevokeQuickSignInDevice;

/// <summary>
/// Команда снятия привязки устройства.
/// </summary>
/// <remarks>
/// Право на отзыв даёт пара «идентификатор устройства + ключ устройства»; PIN не нужен,
/// иначе выход из аккаунта зависел бы от того, помнит ли человек код. Ответ всегда успешен.
/// </remarks>
/// <param name="Request">Идентификатор устройства и его ключ.</param>
public sealed record RevokeQuickSignInDeviceCommand(RevokeQuickSignInDeviceRequest Request) : ICommand;
