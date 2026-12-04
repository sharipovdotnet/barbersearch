using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Users;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.QuickSignIn.RevokeQuickSignInDevice;

/// <summary>
/// Снимает привязку устройства по ключу устройства.
/// </summary>
/// <remarks>
/// <para>
/// Ответ всегда успешен: неизвестная привязка, чужой ключ, уже отозванная привязка и битый
/// base64 дают <c>204</c>. Разные ответы работали бы oracle'ом «существует ли привязка»,
/// а клиенту нужно лишь освободить слот и погасить сессию.
/// </para>
/// <para>
/// PIN для отзыва не нужен: устройство доказывает право ключом из своего <c>SecureStorage</c>.
/// Ключ и его хеш в журнал не попадают.
/// </para>
/// </remarks>
public sealed class RevokeQuickSignInDeviceHandler : ICommandHandler<RevokeQuickSignInDeviceCommand>
{
    private readonly IQuickSignInDeviceRepository _devices;
    private readonly IPasswordService _passwords;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RevokeQuickSignInDeviceHandler> _logger;

    public RevokeQuickSignInDeviceHandler(
        IQuickSignInDeviceRepository devices,
        IPasswordService passwords,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<RevokeQuickSignInDeviceHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(passwords);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _devices = devices;
        _passwords = passwords;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Отзывает привязку, если ключ совпал; иначе ничего не делает.
    /// </summary>
    public async Task<UnitResult<Failure>> Handle(
        RevokeQuickSignInDeviceCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Request);

        // Битый base64 — тоже 204: разбирать нечего, а 400 отличал бы «кривой запрос»
        // от «нет привязки» и подсказывал бы существование устройства.
        if (!QuickSignInCredentials.IsValidDeviceKey(command.Request.DeviceKey))
        {
            return UnitResult.Success<Failure>();
        }

        var now = _timeProvider.GetUtcNow();

        return await _unitOfWork.ExecuteAsync(
            async token =>
            {
                var found = await _devices.FindByDeviceIdForUpdateAsync(command.Request.DeviceId, token);
                if (found.IsFailure)
                {
                    return found.Error;
                }

                var device = found.Value;

                if (device is null)
                {
                    return UnitResult.Success<Failure>();
                }

                var keyMatches =
                    _passwords.Verify(device.DeviceKeyHash, command.Request.DeviceKey)
                    != PasswordVerification.Failed;

                if (!keyMatches || device.IsRevoked)
                {
                    // Чужой ключ не должен отзывать привязку: иначе достаточно знать deviceId.
                    return UnitResult.Success<Failure>();
                }

                var revoked = device.Revoke(now);
                if (revoked.IsFailure)
                {
                    return revoked.Error;
                }

                var updated = await _devices.UpdateAsync(device, token);
                if (updated.IsFailure)
                {
                    return updated.Error;
                }

                _logger.LogInformation(
                    "Quick sign-in device {DeviceId} was revoked by its owner.",
                    device.DeviceId);

                return UnitResult.Success<Failure>();
            },
            cancellationToken);
    }
}
