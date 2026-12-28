using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Application.Users;
using BarberSearch.Application.Users.LoginUser;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain;
using BarberSearch.Domain.Users;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.QuickSignIn.UnlockQuickSignIn;

/// <summary>
/// Проверяет ключ устройства и код и возвращает подтверждённого пользователя.
/// </summary>
/// <remarks>
/// <para>
/// Порядок шагов задан правилами безопасности среза: формат кода и ключа — до транзакции,
/// привязка читается <c>FOR UPDATE</c>, ключ проверяется раньше отзыва, а <c>attemptsLeft</c>
/// появляется только после совпавшего ключа. Неизвестная привязка и чужой ключ дают один
/// и тот же <see cref="QuickSignInUnlockOutcome.Invalid"/> и одинаковое время ответа:
/// фиктивная проверка пароля выполняется и для несуществующей привязки.
/// </para>
/// <para>
/// Пара токенов здесь не выдаётся: обработчик возвращает снимок пользователя, а слой Web
/// вызывает тот же <c>IssueRefreshToken</c>, что и при входе по паролю. Поэтому <c>SecurityStamp</c>
/// берётся из перечитанного агрегата, а не из привязки.
/// </para>
/// <para>
/// Неактивный аккаунт получает <c>401 auth.login.inactive</c>, как и обычный вход, при этом
/// ни счётчик, ни <c>last_used_at</c> не меняются: сначала проверка активности, потом запись.
/// </para>
/// <para>
/// Аккаунт с истёкшим сроком подтверждения email получает
/// <c>401 auth.login.emailVerificationExpired</c>, как и обычный вход; привязка при этом
/// не расходуется и её метки не меняются. После подтверждения адреса вход по коду снова
/// работает: срок хранится в самом аккаунте и проверяется на каждом открытии.
/// </para>
/// <para>
/// Код, ключ и хеши в журнал не попадают: в лог идёт только идентификатор привязки.
/// </para>
/// </remarks>
public sealed class UnlockQuickSignInHandler
    : ICommandHandler<QuickSignInUnlockOutcome, UnlockQuickSignInCommand>
{
    private readonly IQuickSignInDeviceRepository _devices;
    private readonly IUserRepository _users;
    private readonly IPasswordService _passwords;
    private readonly IPinPepper _pinPepper;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<UnlockQuickSignInHandler> _logger;

    public UnlockQuickSignInHandler(
        IQuickSignInDeviceRepository devices,
        IUserRepository users,
        IPasswordService passwords,
        IPinPepper pinPepper,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<UnlockQuickSignInHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(passwords);
        ArgumentNullException.ThrowIfNull(pinPepper);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _devices = devices;
        _users = users;
        _passwords = passwords;
        _pinPepper = pinPepper;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Проверяет ключ и код; неверный код расходует попытку привязки.
    /// </summary>
    public async Task<Result<QuickSignInUnlockOutcome, Failure>> Handle(
        UnlockQuickSignInCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Request);

        // Формат — без транзакции и без расхода попытки: кривой ввод не должен даже
        // открывать транзакцию, а битый base64 не должен доходить до декодера.
        var format = QuickSignInCredentials.Validate(command.Request.Pin, command.Request.DeviceKey);
        if (format is not null)
        {
            return format;
        }

        var now = _timeProvider.GetUtcNow();
        var pin = _pinPepper.Apply(command.Request.Pin);

        return await _unitOfWork.ExecuteAsync<QuickSignInUnlockOutcome>(
            async token =>
            {
                // FOR UPDATE: три параллельные неудачи иначе прочитали бы один и тот же счётчик
                // и оставили 1 вместо 3.
                var found = await _devices.FindByDeviceIdForUpdateAsync(command.Request.DeviceId, token);
                if (found.IsFailure)
                {
                    return found.Error;
                }

                var device = found.Value;

                if (device is null)
                {
                    // Время ответа не должно выдавать существование привязки: проверяем и ключ,
                    // и код по фиктивному хешу.
                    _passwords.VerifyDummy(command.Request.DeviceKey);
                    _passwords.VerifyDummy(pin);

                    return QuickSignInUnlockOutcome.Invalid;
                }

                var keyMatches =
                    _passwords.Verify(device.DeviceKeyHash, command.Request.DeviceKey)
                    != PasswordVerification.Failed;

                // Код сверяется и при чужом ключе: иначе оставшийся код не выполнялся бы,
                // и по времени ответа можно было бы отличить свой ключ от чужого.
                var pinMatches =
                    _passwords.Verify(device.PinHash, pin) != PasswordVerification.Failed;

                if (!keyMatches)
                {
                    return QuickSignInUnlockOutcome.Invalid;
                }

                if (device.IsRevoked)
                {
                    return QuickSignInUnlockOutcome.Revoked;
                }

                if (!pinMatches)
                {
                    var failed = device.RegisterFailedAttempt(now);
                    if (failed.IsFailure)
                    {
                        return failed.Error;
                    }

                    var saved = await _devices.UpdateAsync(device, token);
                    if (saved.IsFailure)
                    {
                        return saved.Error;
                    }

                    _logger.LogInformation(
                        "Quick sign-in for device {DeviceId} failed: {FailedAttempts} of "
                        + "{MaxAttempts} attempts used.",
                        device.DeviceId,
                        device.FailedAttempts,
                        Constants.MAX_QUICK_SIGN_IN_ATTEMPTS);

                    return device.IsRevoked
                        ? QuickSignInUnlockOutcome.Revoked
                        : QuickSignInUnlockOutcome.WrongPin(
                            Constants.MAX_QUICK_SIGN_IN_ATTEMPTS - device.FailedAttempts);
                }

                // Пользователь перечитывается ради SecurityStamp и активности: привязка его
                // не дублирует, а смена пароля уже отозвала бы все привязки.
                var userResult = await _users.GetByIdAsync(device.UserId, token);
                if (userResult.IsFailure)
                {
                    return userResult.Error;
                }

                var user = userResult.Value;

                if (!user.IsActive)
                {
                    // Ни счётчик, ни last_used_at не трогаются: аккаунт не «использовал» привязку.
                    _logger.LogWarning(
                        "Quick sign-in for device {DeviceId} was rejected: the account is deactivated.",
                        device.DeviceId);

                    return new Failure(Error.Unauthorized(
                        "auth.login.inactive",
                        Messages.ACCOUNT_DEACTIVATED));
                }

                if (user.IsEmailVerificationExpired(now))
                {
                    // Привязка тоже не расходуется: доступ закрыт не из-за кода, а из-за email.
                    _logger.LogWarning(
                        "Quick sign-in for device {DeviceId} was rejected: the email verification deadline has expired.",
                        device.DeviceId);

                    return new Failure(Error.Unauthorized(
                        ApiErrorCodes.Auth.EmailVerificationExpired,
                        "Email address is not verified and access to the account is closed."));
                }

                device.ResetFailures(now);
                device.MarkUsed(now);

                var updated = await _devices.UpdateAsync(device, token);
                if (updated.IsFailure)
                {
                    return updated.Error;
                }

                _logger.LogInformation(
                    "Quick sign-in for device {DeviceId} succeeded for user {UserId}.",
                    device.DeviceId,
                    user.Id);

                return QuickSignInUnlockOutcome.Success(AuthenticatedUser.From(user));
            },
            cancellationToken);
    }
}
