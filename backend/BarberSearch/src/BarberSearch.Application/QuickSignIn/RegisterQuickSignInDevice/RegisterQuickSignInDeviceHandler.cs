using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Application.Users;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain;
using BarberSearch.Domain.QuickSignIn;
using BarberSearch.Domain.Users;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.QuickSignIn.RegisterQuickSignInDevice;

/// <summary>
/// Регистрирует привязку устройства к текущему пользователю.
/// </summary>
/// <remarks>
/// <para>
/// Порядок шагов важен: формат кода и ключа проверяется до <see cref="IPasswordService.Hash"/>,
/// хеширование — до открытия транзакции (PBKDF2 не должен держать соединение), а вся работа
/// с таблицей идёт в одной транзакции под advisory-блокировкой пользователя.
/// </para>
/// <para>
/// Повторная регистрация того же устройства заменяет ключ и код и не занимает новый слот:
/// это та же строка. Чужой <c>deviceId</c> — <c>409 quickSignIn.device.taken</c>, шестая
/// активная привязка — <c>409 quickSignIn.device.limit</c>. Отозванная привязка занимает слот.
/// </para>
/// <para>
/// Код, ключ, хеши и названия устройства в журнал не попадают: <c>DeviceName</c> и
/// <c>Platform</c> вообще не хранятся.
/// </para>
/// </remarks>
public sealed class RegisterQuickSignInDeviceHandler
    : ICommandHandler<QuickSignInDevice, RegisterQuickSignInDeviceCommand>
{
    private readonly IQuickSignInDeviceRepository _devices;
    private readonly IPasswordService _passwords;
    private readonly IPinPepper _pinPepper;
    private readonly ICurrentUser _currentUser;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public RegisterQuickSignInDeviceHandler(
        IQuickSignInDeviceRepository devices,
        IPasswordService passwords,
        IPinPepper pinPepper,
        ICurrentUser currentUser,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(passwords);
        ArgumentNullException.ThrowIfNull(pinPepper);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _devices = devices;
        _passwords = passwords;
        _pinPepper = pinPepper;
        _currentUser = currentUser;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Создаёт или обновляет привязку устройства.
    /// </summary>
    public async Task<Result<QuickSignInDevice, Failure>> Handle(
        RegisterQuickSignInDeviceCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Request);

        var userId = _currentUser.RequireUserId();
        if (userId.IsFailure)
        {
            return userId.Error;
        }

        // Формат — до PBKDF2: кривой код или битый base64 не должны стоить хеширования.
        var format = QuickSignInCredentials.Validate(command.Request.Pin, command.Request.DeviceKey);
        if (format is not null)
        {
            return format;
        }

        var now = _timeProvider.GetUtcNow();

        // Хеширование — до транзакции: PBKDF2 долгий и не должен держать соединение и блокировку.
        var deviceKeyHash = _passwords.Hash(command.Request.DeviceKey);
        var pinHash = _passwords.Hash(_pinPepper.Apply(command.Request.Pin));

        return await _unitOfWork.ExecuteAsync<QuickSignInDevice>(
            async token =>
            {
                // Две параллельные регистрации одного пользователя иначе увидят по четыре
                // активные привязки и оставят шесть: предел проверяется под блокировкой.
                var locked = await _devices.AcquireUserLockAsync(userId.Value, token);
                if (locked.IsFailure)
                {
                    return locked.Error;
                }

                var found = await _devices.FindByDeviceIdAsync(command.Request.DeviceId, token);
                if (found.IsFailure)
                {
                    return found.Error;
                }

                var existing = found.Value;

                if (existing is not null && existing.UserId != userId.Value)
                {
                    // Идентификатор устройства глобально уникален: чужой не переиспользуется
                    // и не называется лимитом, потому что причина другая.
                    return new Failure(Error.Conflict(
                        ApiErrorCodes.QuickSignIn.DeviceTaken,
                        "The device is already registered to another account."));
                }

                if (existing is not null)
                {
                    // Активная привязка слота не занимает, отозванная — занимает: повторная
                    // регистрация живого устройства не должна упираться в собственный предел,
                    // а «оживление» отозванной добавляет ещё одну активную строку.
                    if (existing.IsRevoked)
                    {
                        var activeBefore = await _devices.CountActiveByUserAsync(userId.Value, token);
                        if (activeBefore.IsFailure)
                        {
                            return activeBefore.Error;
                        }

                        if (activeBefore.Value >= Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES)
                        {
                            return new Failure(Error.Conflict(
                                ApiErrorCodes.QuickSignIn.DeviceLimit,
                                $"At most {Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES} active devices are allowed."));
                        }
                    }

                    // Та же привязка: ключ и код заменяются, счётчик и отзыв сбрасываются.
                    var replaced = existing.ReplaceCredentials(deviceKeyHash, pinHash, now);
                    if (replaced.IsFailure)
                    {
                        return replaced.Error;
                    }

                    var saved = await _devices.UpdateAsync(existing, token);
                    if (saved.IsFailure)
                    {
                        return saved.Error;
                    }

                    return existing;
                }

                var active = await _devices.CountActiveByUserAsync(userId.Value, token);
                if (active.IsFailure)
                {
                    return active.Error;
                }

                if (active.Value >= Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES)
                {
                    return new Failure(Error.Conflict(
                        ApiErrorCodes.QuickSignIn.DeviceLimit,
                        $"At most {Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES} active devices are allowed."));
                }

                var created = QuickSignInDevice.Create(
                    userId.Value,
                    command.Request.DeviceId,
                    deviceKeyHash,
                    pinHash,
                    now);
                if (created.IsFailure)
                {
                    return created.Error;
                }

                var added = await _devices.AddAsync(created.Value, token);
                if (added.IsFailure)
                {
                    return added.Error;
                }

                return created.Value;
            },
            cancellationToken);
    }
}
