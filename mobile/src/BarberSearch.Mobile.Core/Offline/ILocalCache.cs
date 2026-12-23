namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Локальное хранилище последних успешных ответов чтения, переживающее перезапуск процесса.
/// </summary>
/// <remarks>
/// <para>
/// Ни один метод не бросает наружу сбой базы или диска: для вызывающего кода это промах
/// чтения или проигнорированная запись. Кэш — необязательная копия данных, и его поломка
/// не должна превращаться в ошибку экрана. Единственное исключение — отмена, переданная
/// вызывающим: она остаётся обычной <see cref="OperationCanceledException"/>.
/// </para>
/// <para>
/// Ключи делятся на публичные (<see cref="CacheKeys.PublicPrefix"/>) и принадлежащие текущей
/// сессии (<see cref="CacheKeys.UserPrefix"/>). Идентификатора пользователя в ключе нет:
/// пользовательское пространство полностью стирается при завершении сессии, поэтому кэш
/// одного пользователя не может достаться другому.
/// </para>
/// </remarks>
public interface ILocalCache
{
    /// <summary>
    /// Читает сохранённое значение.
    /// </summary>
    /// <typeparam name="T">Тип значения; запись с другим типом считается промахом.</typeparam>
    /// <param name="key">Ключ записи.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>
    /// Значение и момент записи либо <c>null</c>, если записи нет, она не разбирается или
    /// хранилище недоступно. Запись с сохранённым <c>null</c> — не промах: значение в ней
    /// равно значению по умолчанию для <typeparamref name="T"/>.
    /// </returns>
    Task<CacheEntry<T>?> ReadAsync<T>(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Записывает значение, перезаписывая существующую запись с тем же ключом.
    /// </summary>
    /// <remarks>
    /// Момент сохранения берётся у <see cref="TimeProvider"/>, переданного хранилищу.
    /// Сбой сериализации или диска запись не ломает экран: вызов просто ничего не сохраняет.
    /// </remarks>
    /// <typeparam name="T">Тип значения.</typeparam>
    /// <param name="key">Ключ записи.</param>
    /// <param name="value">Значение; <c>null</c> — допустимое значение.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task WriteAsync<T>(string key, T value, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет одну запись.
    /// </summary>
    /// <param name="key">Ключ записи.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task RemoveAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет все записи текущей сессии (с префиксом <see cref="CacheKeys.UserPrefix"/>).
    /// </summary>
    /// <remarks>
    /// Публичный кэш остаётся: справочники и карточки мастеров не принадлежат пользователю и
    /// не должны исчезать при выходе.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task ClearUserDataAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет записи старше заданного возраста.
    /// </summary>
    /// <remarks>
    /// Очистка нужна слотам (старше 24 часов) и общему кэшу (старше максимального TTL).
    /// Публичные и пользовательские записи удаляются одинаково: фильтр задаёт только префикс
    /// ключа. Сбой хранилища даёт ноль удалённых записей и не ломает вызывающий код.
    /// </remarks>
    /// <param name="keyPrefix">
    /// Префикс ключей (например, <c>public:slots:</c>) или <c>null</c> — все записи.
    /// </param>
    /// <param name="maxAge">Максимальный возраст записи; более старые удаляются.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Число удалённых записей.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Возраст отрицательный.</exception>
    Task<int> RemoveOlderThanAsync(
        string? keyPrefix,
        TimeSpan maxAge,
        CancellationToken cancellationToken = default);
}
