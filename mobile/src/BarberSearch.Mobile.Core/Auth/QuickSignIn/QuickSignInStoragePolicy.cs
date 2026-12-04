namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Что хранилище пары делает в текущем режиме быстрого входа.
/// </summary>
/// <remarks>
/// <see cref="Ordinary"/> — читать и писать обычное хранилище пары;
/// <see cref="Sealed"/> — читать нельзя, писать только запечатанным;
/// <see cref="None"/> — читать нечего и писать нельзя (режим кода).
/// </remarks>
public enum QuickSignInStorageMode
{
    /// <summary>
    /// Обычное хранилище пары.
    /// </summary>
    Ordinary,

    /// <summary>
    /// Запечатанный блоб: чтение без биометрии невозможно.
    /// </summary>
    Sealed,

    /// <summary>
    /// Ни чтения, ни записи: в режиме кода пары на диске нет вообще.
    /// </summary>
    None,
}

/// <summary>
/// Решение хранилища пары: что отдать в <c>ReadAsync</c> и куда писать в <c>SaveAsync</c>.
/// </summary>
/// <param name="Read">Источник пары для чтения.</param>
/// <param name="Save">Куда писать пару.</param>
public sealed record QuickSignInStorageDecision(
    QuickSignInStorageMode Read,
    QuickSignInStorageMode Save);

/// <summary>
/// Единственное правило «куда класть пару» для двух взаимоисключающих режимов быстрого входа.
/// </summary>
/// <remarks>
/// <para>
/// Правило вынесено из <c>SealedTokenStore</c> в чистый класс, чтобы проверяться xunit без
/// MAUI и без <c>SecureStorage</c>: само хранилище только исполняет решение.
/// </para>
/// <para>
/// Таблица среза 23 (§5):
/// </para>
/// <list type="table">
/// <item><term>оба выключены</term><description>читать и писать обычное хранилище;</description></item>
/// <item><term>биометрия включена</term><description>читать <c>null</c>, писать запечатанным;</description></item>
/// <item><term>код включён</term><description>читать <c>null</c>, не писать ничего;</description></item>
/// <item><term>оба включены (мусор)</term><description>читать <c>null</c>, не писать ничего — побеждает код.</description></item>
/// </list>
/// <para>
/// Почему «код побеждает»: режим кода принципиально не держит пару на диске, а биометрия держит
/// блоб. Смешать их — значит получить блоб, который нечем открыть, или пару, которая переживёт
/// код. <c>ClearAsync</c> при этом всегда убирает обычную пару и блоб (но не привязку кода):
/// привязку снимают выход по кнопке, «Войти по паролю» и смена пароля, а не истечение сессии.
/// </para>
/// </remarks>
public static class QuickSignInStoragePolicy
{
    /// <summary>
    /// Решает, что читать и куда писать при данных флагах режимов.
    /// </summary>
    /// <param name="biometricEnabled">Включён ли быстрый вход по биометрии.</param>
    /// <param name="pinEnabled">Включён ли вход по 4-значному коду.</param>
    /// <returns>Решение для <c>ReadAsync</c> и <c>SaveAsync</c>.</returns>
    public static QuickSignInStorageDecision Decide(bool biometricEnabled, bool pinEnabled) =>
        (biometricEnabled, pinEnabled) switch
        {
            (false, false) => new QuickSignInStorageDecision(
                QuickSignInStorageMode.Ordinary,
                QuickSignInStorageMode.Ordinary),
            (true, false) => new QuickSignInStorageDecision(
                QuickSignInStorageMode.None,
                QuickSignInStorageMode.Sealed),
            _ => new QuickSignInStorageDecision(
                QuickSignInStorageMode.None,
                QuickSignInStorageMode.None),
        };
}
