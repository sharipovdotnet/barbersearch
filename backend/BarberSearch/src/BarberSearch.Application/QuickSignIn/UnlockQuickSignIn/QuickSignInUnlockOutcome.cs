using BarberSearch.Application.Users.LoginUser;

namespace BarberSearch.Application.QuickSignIn.UnlockQuickSignIn;

/// <summary>
/// Результат проверки кода при разблокировке.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="User"/> заполнен только при <see cref="QuickSignInUnlockStatus.Success"/>:
/// это снимок перечитанного пользователя, из которого слой Web строит пару токенов.
/// <see cref="AttemptsLeft"/> заполнен только при <see cref="QuickSignInUnlockStatus.WrongPin"/>
/// и только тогда, когда ключ устройства уже совпал, — иначе ответ выдавал бы существование
/// привязки.
/// </para>
/// <para>
/// Создаётся только фабриками: набор сочетаний полей намеренно узкий.
/// </para>
/// </remarks>
public sealed record QuickSignInUnlockOutcome
{
    private QuickSignInUnlockOutcome(
        QuickSignInUnlockStatus status,
        AuthenticatedUser? user,
        int? attemptsLeft)
    {
        Status = status;
        User = user;
        AttemptsLeft = attemptsLeft;
    }

    /// <summary>
    /// Статус исхода.
    /// </summary>
    public QuickSignInUnlockStatus Status { get; }

    /// <summary>
    /// Подтверждённый пользователь; только для <see cref="QuickSignInUnlockStatus.Success"/>.
    /// </summary>
    public AuthenticatedUser? User { get; }

    /// <summary>
    /// Сколько попыток осталось; только для <see cref="QuickSignInUnlockStatus.WrongPin"/>.
    /// </summary>
    public int? AttemptsLeft { get; }

    /// <summary>
    /// Код верен, пользователь активен.
    /// </summary>
    /// <param name="user">Снимок перечитанного пользователя.</param>
    public static QuickSignInUnlockOutcome Success(AuthenticatedUser user)
        => new(QuickSignInUnlockStatus.Success, user, null);

    /// <summary>
    /// Ключ верен, код неверен и попытки ещё остались.
    /// </summary>
    /// <param name="attemptsLeft">Сколько попыток осталось после этой неудачи.</param>
    public static QuickSignInUnlockOutcome WrongPin(int attemptsLeft)
        => new(QuickSignInUnlockStatus.WrongPin, null, attemptsLeft);

    /// <summary>
    /// Неизвестная привязка или чужой ключ устройства.
    /// </summary>
    public static QuickSignInUnlockOutcome Invalid { get; } =
        new(QuickSignInUnlockStatus.Invalid, null, null);

    /// <summary>
    /// Привязка отозвана.
    /// </summary>
    public static QuickSignInUnlockOutcome Revoked { get; } =
        new(QuickSignInUnlockStatus.Revoked, null, null);
}
