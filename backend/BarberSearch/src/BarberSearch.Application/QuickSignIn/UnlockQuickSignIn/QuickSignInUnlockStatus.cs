namespace BarberSearch.Application.QuickSignIn.UnlockQuickSignIn;

/// <summary>
/// Итог разблокировки по 4-значному коду, который не является транспортной ошибкой.
/// </summary>
/// <remarks>
/// <see cref="Success"/>, <see cref="WrongPin"/> и <see cref="Invalid"/> — часть контракта
/// ответа (<c>200</c> и <c>400 quickSignIn.invalid</c>); <see cref="Revoked"/> отдаётся как
/// <c>410 quickSignIn.revoked</c>. Отказы формата и деактивированный аккаунт сюда не входят:
/// это обычные <c>Failure</c> (<c>400</c> с <c>invalidField</c> и <c>401</c>).
/// </remarks>
public enum QuickSignInUnlockStatus
{
    /// <summary>
    /// Код верен: привязка сброшена и отмечена использованной, пользователь подтверждён.
    /// </summary>
    Success = 1,

    /// <summary>
    /// Ключ верен, код неверен; остались попытки <see cref="QuickSignInUnlockOutcome.AttemptsLeft"/>.
    /// </summary>
    WrongPin = 2,

    /// <summary>
    /// Неизвестная привязка, чужой ключ или битые данные — один ответ без различения причины.
    /// </summary>
    Invalid = 3,

    /// <summary>
    /// Привязка отозвана: три неудачи, смена пароля или явный отзыв.
    /// </summary>
    Revoked = 4
}
