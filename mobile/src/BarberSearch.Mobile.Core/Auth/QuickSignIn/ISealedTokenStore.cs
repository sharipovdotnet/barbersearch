namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Хранилище пары, которое умеет её запечатывать.
/// </summary>
/// <remarks>
/// <para>
/// Это тот же <see cref="ITokenStore"/>, который получает <see cref="TokenSession"/>: при
/// выключенном быстром входе он ведёт себя как обычное хранилище, при включённом — не отдаёт
/// пару в открытом виде. Методы с «Sealed» — то, чем пользуется <see cref="QuickSignInService"/>;
/// <see cref="ITokenStore.ReadAsync"/> в запечатанном состоянии честно отвечает <c>null</c>.
/// </para>
/// <para>
/// <see cref="HasSealedSession"/> = «включено и блоб существует». Флаг, который врёт (включено,
/// а блоба нет; блоб есть, а выключено), — мусор, и <see cref="QuickSignInService"/> вычищает
/// его при чтении настроек.
/// </para>
/// </remarks>
public interface ISealedTokenStore : ITokenStore
{
    /// <summary>
    /// Привязка жива: быстрый вход включён, и запечатанный блоб на месте.
    /// </summary>
    bool HasSealedSession { get; }

    /// <summary>
    /// Причина последнего неудачного <see cref="ReadSealedAsync"/>.
    /// </summary>
    SealedReadFailure LastReadFailure { get; }

    /// <summary>
    /// Перечитывает блоб с диска и сообщает, существует ли он.
    /// </summary>
    /// <remarks>
    /// Нужен для проверки мусорных состояний: синхронное <see cref="HasSealedSession"/> отвечает
    /// по кэшу, а сервис при появлении экрана обязан увидеть настоящий диск.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если блоб существует.</returns>
    Task<bool> HasSealedSessionAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Запечатывает пару и кладёт её в хранилище блоба.
    /// </summary>
    /// <remarks>
    /// Вызывается включением до записи настроек: флаг «включено» появляется только вместе с
    /// живым блобом, иначе он врал бы. <c>false</c> означает, что запечатать не удалось —
    /// ключ не разблокирован или хранилище отказало; тогда писать нечего.
    /// </remarks>
    /// <param name="tokens">Пара в памяти.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если блоб записан.</returns>
    Task<bool> SaveSealedAsync(StoredTokens tokens, CancellationToken cancellationToken = default);

    /// <summary>
    /// Распечатывает пару, при необходимости показав системный диалог.
    /// </summary>
    /// <param name="reason">Описание для системного диалога.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Пара или <c>null</c>; причина — в <see cref="LastReadFailure"/>.</returns>
    Task<StoredTokens?> ReadSealedAsync(string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет блоб, не трогая настройки.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task DeleteSealedAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Убирает с диска обычную пару и запечатанный блоб, не трогая память и настройки.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Нужен включению кода: только что введённый пароль оставил пару в обычном хранилище, а в
    /// режиме кода пары на диске быть не должно. Сессия в памяти остаётся — человек только что
    /// вошёл, и выкидывать его из аккаунта из-за смены способа входа нельзя.
    /// </para>
    /// <para>
    /// Привязка кода не трогается: ключ устройства — это способ входа, а не сессия. Снимают её
    /// выход по кнопке и «Войти по паролю» (<c>PinSignInService.DisableAsync</c>), выключение
    /// в «Безопасности» и смена пароля (локально — <c>ForgetAsync</c>).
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task ClearStoredAsync(CancellationToken cancellationToken = default);
}
