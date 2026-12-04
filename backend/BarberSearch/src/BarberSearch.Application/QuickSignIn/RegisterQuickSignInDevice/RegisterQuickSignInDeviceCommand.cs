using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.QuickSignIn.RegisterQuickSignInDevice;

namespace BarberSearch.Application.QuickSignIn.RegisterQuickSignInDevice;

/// <summary>
/// Команда регистрации привязки устройства для входа по 4-значному коду.
/// </summary>
/// <remarks>
/// Владелец привязки — текущий пользователь из сессии, поэтому <c>userId</c> в теле
/// не принимается. Ключ и код хешируются в обработчике: домен получает только хеши.
/// </remarks>
/// <param name="Request">Идентификатор устройства, ключ, код и описательные поля.</param>
public sealed record RegisterQuickSignInDeviceCommand(RegisterQuickSignInDeviceRequest Request) : ICommand;
