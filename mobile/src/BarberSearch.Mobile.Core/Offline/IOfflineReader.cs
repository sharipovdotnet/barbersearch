namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Чтение с автоматическим переходом на локальный кэш при сетевом сбое.
/// </summary>
/// <remarks>
/// Экран не думает о сети: он передаёт ключ, способ получить свежие данные и срок жизни
/// сохранённой копии. Онлайн ридер возвращает свежий ответ и обновляет кэш; при сетевом
/// сбое или отсутствии сети отдаёт последнюю сохранённую запись, если она ещё не устарела.
/// Терминальные отказы (<c>400</c>, <c>401</c>, <c>403</c>, <c>404</c> и прочие) кэшем не
/// подменяются и уходят наверх как есть — экран и сессия должны увидеть их сами.
/// </remarks>
public interface IOfflineReader
{
    /// <summary>
    /// Читает значение из сети, при необходимости — из кэша.
    /// </summary>
    /// <typeparam name="T">Тип значения.</typeparam>
    /// <param name="key">Ключ кэша из <see cref="CacheKeys"/>.</param>
    /// <param name="fetchAsync">Запрос к API; получает токен отмены вызывающего.</param>
    /// <param name="maxAge">Срок жизни сохранённой записи; должен быть положительным.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>
    /// Свежее значение либо сохранённая копия с пометкой <see cref="OfflineResult{T}.FromCache"/>.
    /// </returns>
    /// <exception cref="HttpRequestException">
    /// Сеть недоступна и подходящей сохранённой записи нет.
    /// </exception>
    Task<OfflineResult<T>> ReadAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> fetchAsync,
        TimeSpan maxAge,
        CancellationToken cancellationToken = default);
}
