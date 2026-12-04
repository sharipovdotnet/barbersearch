using BarberSearch.Domain.Common;
using CSharpFunctionalExtensions;
using Shared;
using Entity = BarberSearch.Domain.Common.Entity;

namespace BarberSearch.Domain.QuickSignIn;

/// <summary>
/// Привязка устройства к аккаунту для входа по 4-значному коду.
/// </summary>
/// <remarks>
/// <para>
/// Строка хранит только привязку: хеш ключа устройства, хеш кода (код + серверный перец)
/// и счётчик неудачных попыток. Пара access/refresh-токенов здесь не живёт: сервер выдаёт её
/// после успешной проверки кода через обычный <c>IssueRefreshToken</c>, поэтому отзыв привязки
/// гасит сессию, а утечка таблицы не даёт готовых учётных данных.
/// </para>
/// <para>
/// Код — это 10 000 вариантов, поэтому проверяет его только сервер: локальный хеш на телефоне
/// перебирается офлайн за минуты. Ключ устройства — не секрет пользователя, а пропуск устройства:
/// без него нельзя ни разблокировать, ни снять привязку.
/// </para>
/// <para>
/// Бизнес-«сейчас» приходит аргументом (<c>AGENT.md</c> §7.6): домен не читает часы, а
/// <see cref="Entity.CreatedAt"/>/<see cref="Entity.UpdatedAt"/> ставит базовая сущность.
/// </para>
/// </remarks>
public sealed class QuickSignInDevice : Entity
{
    /// <summary>
    /// Внутренний код ошибки «не задан владелец привязки».
    /// </summary>
    private const string USER_INVALID_CODE = "quickSignIn.device.user";

    /// <summary>
    /// Внутренний код ошибки «не задан идентификатор устройства».
    /// </summary>
    private const string DEVICE_INVALID_CODE = "quickSignIn.device.deviceId";

    /// <summary>
    /// Внутренний код ошибки «пустой хеш ключа устройства».
    /// </summary>
    private const string KEY_HASH_INVALID_CODE = "quickSignIn.device.deviceKeyHash";

    /// <summary>
    /// Внутренний код ошибки «пустой хеш кода».
    /// </summary>
    private const string PIN_HASH_INVALID_CODE = "quickSignIn.device.pinHash";

    /// <summary>
    /// Внутренний код ошибки «не задан момент времени».
    /// </summary>
    private const string NOW_INVALID_CODE = "quickSignIn.device.now";

    /// <summary>
    /// Владелец привязки.
    /// </summary>
    public Guid UserId { get; private set; }

    /// <summary>
    /// Идентификатор устройства (не секрет); глобально уникален.
    /// </summary>
    public Guid DeviceId { get; private set; }

    /// <summary>
    /// Хеш ключа устройства: открытый ключ знает только телефон, на сервере его нет.
    /// </summary>
    public string DeviceKeyHash { get; private set; } = null!;

    /// <summary>
    /// Хеш кода вместе с серверным перцем (<c>pin + pepper</c>).
    /// </summary>
    /// <remarks>
    /// Порядок «код, затем перец» зафиксирован и одинаков в регистрации и разблокировке:
    /// смена порядка инвалидирует все привязки.
    /// </remarks>
    public string PinHash { get; private set; } = null!;

    /// <summary>
    /// Сколько неверных кодов подряд введено; <c>0..MAX_QUICK_SIGN_IN_ATTEMPTS</c>.
    /// </summary>
    public int FailedAttempts { get; private set; }

    /// <summary>
    /// Момент отзыва привязки; <c>null</c> — привязка жива.
    /// </summary>
    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>
    /// Момент последней успешной разблокировки.
    /// </summary>
    public DateTimeOffset LastUsedAt { get; private set; }

    /// <summary>
    /// Признак отозванной привязки.
    /// </summary>
    public bool IsRevoked => RevokedAt is not null;

    private QuickSignInDevice()
    {
    }

    /// <summary>
    /// Создаёт привязку устройства к аккаунту.
    /// </summary>
    /// <param name="userId">Владелец привязки.</param>
    /// <param name="deviceId">Идентификатор устройства.</param>
    /// <param name="deviceKeyHash">Хеш ключа устройства.</param>
    /// <param name="pinHash">Хеш кода вместе с перцем.</param>
    /// <param name="now">Момент создания в UTC.</param>
    public static Result<QuickSignInDevice, Failure> Create(
        Guid userId,
        Guid deviceId,
        string? deviceKeyHash,
        string? pinHash,
        DateTimeOffset now)
    {
        var errors = DomainErrors.Collect();

        if (userId == Guid.Empty)
        {
            errors.Add(Error.Validation(
                USER_INVALID_CODE,
                "Quick sign-in device owner cannot be empty.",
                nameof(userId)));
        }

        if (deviceId == Guid.Empty)
        {
            errors.Add(Error.Validation(
                DEVICE_INVALID_CODE,
                "Quick sign-in device identifier cannot be empty.",
                nameof(deviceId)));
        }

        ValidateHashes(deviceKeyHash, pinHash, errors);
        ValidateNow(now, errors);

        if (errors.Count != 0)
        {
            return new Failure(errors);
        }

        return new QuickSignInDevice
        {
            UserId = userId,
            DeviceId = deviceId,
            DeviceKeyHash = deviceKeyHash!,
            PinHash = pinHash!,
            FailedAttempts = 0,
            LastUsedAt = now
        };
    }

    /// <summary>
    /// Заменяет ключ и код существующей привязки: повторная регистрация того же устройства.
    /// </summary>
    /// <remarks>
    /// Счётчик и <see cref="RevokedAt"/> сбрасываются: владелец устройства заново задал код,
    /// значит блокировка «три неудачи» больше не действует. <see cref="Entity.Id"/> и
    /// <see cref="Entity.CreatedAt"/> не меняются — это та же привязка.
    /// </remarks>
    /// <param name="deviceKeyHash">Новый хеш ключа устройства.</param>
    /// <param name="pinHash">Новый хеш кода вместе с перцем.</param>
    /// <param name="now">Момент замены в UTC.</param>
    public UnitResult<Failure> ReplaceCredentials(
        string? deviceKeyHash,
        string? pinHash,
        DateTimeOffset now)
    {
        var errors = DomainErrors.Collect();

        ValidateHashes(deviceKeyHash, pinHash, errors);
        ValidateNow(now, errors);

        if (errors.Count != 0)
        {
            return DomainErrors.Fail(new Failure(errors));
        }

        DeviceKeyHash = deviceKeyHash!;
        PinHash = pinHash!;
        FailedAttempts = 0;
        RevokedAt = null;
        LastUsedAt = now;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Учитывает неверный код; на последней попытке отзывает привязку.
    /// </summary>
    /// <remarks>
    /// Отозванная привязка счётчик не двигает: после <c>410</c> новых попыток не бывает.
    /// </remarks>
    /// <param name="now">Момент неудачи в UTC.</param>
    public UnitResult<Failure> RegisterFailedAttempt(DateTimeOffset now)
    {
        if (now == default)
        {
            return DomainErrors.Fail(Error.Validation(
                NOW_INVALID_CODE,
                "The failure time cannot be default.",
                nameof(now)));
        }

        if (IsRevoked)
        {
            return DomainErrors.Ok();
        }

        FailedAttempts++;

        if (FailedAttempts >= Constants.MAX_QUICK_SIGN_IN_ATTEMPTS)
        {
            RevokedAt = now;
        }

        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Сбрасывает счётчик неудачных попыток после верного кода.
    /// </summary>
    /// <param name="now">Не используется как значение, момент нужен для проверки часов.</param>
    public UnitResult<Failure> ResetFailures(DateTimeOffset now)
    {
        if (now == default)
        {
            return DomainErrors.Fail(Error.Validation(
                NOW_INVALID_CODE,
                "The reset time cannot be default.",
                nameof(now)));
        }

        FailedAttempts = 0;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Отмечает успешное использование привязки.
    /// </summary>
    /// <param name="now">Момент разблокировки в UTC.</param>
    public UnitResult<Failure> MarkUsed(DateTimeOffset now)
    {
        if (now == default)
        {
            return DomainErrors.Fail(Error.Validation(
                NOW_INVALID_CODE,
                "The usage time cannot be default.",
                nameof(now)));
        }

        LastUsedAt = now;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Отзывает привязку; повторный вызов идемпотентен.
    /// </summary>
    /// <param name="now">Момент отзыва в UTC.</param>
    public UnitResult<Failure> Revoke(DateTimeOffset now)
    {
        if (now == default)
        {
            return DomainErrors.Fail(Error.Validation(
                NOW_INVALID_CODE,
                "The revocation time cannot be default.",
                nameof(now)));
        }

        if (IsRevoked)
        {
            return DomainErrors.Ok();
        }

        RevokedAt = now;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    private static void ValidateHashes(string? deviceKeyHash, string? pinHash, List<Error> errors)
    {
        if (string.IsNullOrWhiteSpace(deviceKeyHash))
        {
            errors.Add(Error.Validation(
                KEY_HASH_INVALID_CODE,
                "The device key hash cannot be empty.",
                nameof(deviceKeyHash)));
        }

        if (string.IsNullOrWhiteSpace(pinHash))
        {
            errors.Add(Error.Validation(
                PIN_HASH_INVALID_CODE,
                "The PIN hash cannot be empty.",
                nameof(pinHash)));
        }
    }

    private static void ValidateNow(DateTimeOffset now, List<Error> errors)
    {
        if (now == default)
        {
            errors.Add(Error.Validation(
                NOW_INVALID_CODE,
                "The moment cannot be default.",
                nameof(now)));
        }
    }
}
