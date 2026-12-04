namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Платформенный ключ данных <c>K</c>: Keystore на Android, Keychain на iOS.
/// </summary>
/// <remarks>
/// <para>
/// Порт существует, чтобы Core не знал ни про <c>BiometricPrompt</c>, ни про
/// <c>SecAccessControl</c>, а политика и запечатывание проверялись обычным xunit. Реализация
/// живёт в приложении: на Android <c>K</c> разворачивается только с <c>CryptoObject</c> из
/// системного диалога, на iOS элемент Keychain с <c>UserPresence</c> закрывает система.
/// </para>
/// <para>
/// Ключ, полученный <see cref="CreateKeyAsync"/> или <see cref="GetKeyAsync"/>, остаётся
/// разблокированным в провайдере до конца процесса: иначе первая же запись пары после refresh
/// потребовала бы отпечаток каждые 15 минут. Убийство процесса = следующий вход требует
/// биометрии снова.
/// </para>
/// </remarks>
public interface ISessionKeyProvider
{
    /// <summary>
    /// Какой биометрией подтверждает этот телефон.
    /// </summary>
    BiometryKind Kind { get; }

    /// <summary>
    /// Причина последнего отказа <see cref="GetKeyAsync"/> или <see cref="CreateKeyAsync"/>.
    /// </summary>
    SessionKeyFailure LastFailure { get; }

    /// <summary>
    /// Проверяет, доступна ли биометрия, — без системного диалога.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Готовность и причина, если она не готова.</returns>
    Task<SessionKeyAvailability> CheckAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Показывает системный диалог и возвращает разблокированный <c>K</c>.
    /// </summary>
    /// <remarks>
    /// Если ключ уже разблокирован в этом процессе, диалога нет: пара перевыпускается на каждом
    /// refresh, и подтверждение на каждую запись было бы невыносимым.
    /// </remarks>
    /// <param name="reason">Описание для системного диалога на языке интерфейса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Ключ или <c>null</c>; причина — в <see cref="LastFailure"/>.</returns>
    Task<byte[]?> GetKeyAsync(string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Показывает системный диалог и создаёт новый <c>K</c>, заменяя прежний.
    /// </summary>
    /// <param name="reason">Описание для системного диалога на языке интерфейса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Новый ключ или <c>null</c>; причина — в <see cref="LastFailure"/>.</returns>
    Task<byte[]?> CreateKeyAsync(string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает уже разблокированный ключ, не показывая диалог.
    /// </summary>
    /// <remarks>
    /// Отдельный метод, а не <see cref="GetKeyAsync"/> с пустой причиной: запись пары идёт из
    /// фонового refresh, а системный диалог там запрещён (инвариант 4). <c>null</c> означает
    /// «ключ этого запуска ещё не разблокирован», и запись обязана молча ничего не делать.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Копия ключа или <c>null</c>.</returns>
    Task<byte[]?> GetUnlockedKeyAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Уничтожает ключ: защищённую запись на диске и копию в памяти.
    /// </summary>
    /// <remarks>
    /// Вызывается, когда блоб удалён или уже не расшифровать: ключ существует только ради
    /// одного блоба и без него — мусор. Заодно вычищается копия в памяти, иначе следующий
    /// <c>SealAsync</c> записал бы блоб ключом, защищённой копии которого на диске уже нет, и
    /// после перезапуска такая пара не открылась бы.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task DeleteKeyAsync(CancellationToken cancellationToken = default);
}
