namespace BarberSearch.Mobile.Core.Media;

/// <summary>
/// Файловый кэш публичных изображений клиентских экранов.
/// </summary>
/// <remarks>
/// <para>
/// Кэшируются только публичные аватары и портфолио мастеров. Загрузка идёт без токена,
/// cookies и <c>X-Client-Surface</c>; приватные и админские изображения сюда не попадают.
/// Медиа на диске не шифруется: это публичные файлы в приватной кэш-папке приложения,
/// которые очищаются при явном выходе и сбросе локальных данных.
/// </para>
/// <para>
/// <see cref="GetAsync"/> и <see cref="PrefetchAsync"/> не бросают сетевые и файловые
/// ошибки: они возвращают <c>null</c>/пропускают URL. Отмена вызывающего и пустой либо
/// не-<c>http(s)</c> URL — исключения. <c>401</c> и истечение сессии кэш не чистят.
/// </para>
/// </remarks>
public interface IMediaCache
{
    /// <summary>
    /// Возвращает сохранённый файл или загружает его, если сети есть.
    /// </summary>
    /// <param name="url">Абсолютный <c>http(s)</c>-адрес изображения.</param>
    /// <param name="ct">Токен отмены.</param>
    /// <returns>Файл в кэше либо <c>null</c>, если изображение недоступно.</returns>
    Task<MediaCacheEntry?> GetAsync(string url, CancellationToken ct = default);

    /// <summary>
    /// Заранее загружает перечисленные изображения, не дублируя уже сохранённые.
    /// </summary>
    /// <param name="urls">Адреса изображений.</param>
    /// <param name="ct">Токен отмены.</param>
    Task PrefetchAsync(IReadOnlyList<string> urls, CancellationToken ct = default);

    /// <summary>
    /// Удаляет файл и запись индекса для одного адреса.
    /// </summary>
    /// <param name="url">Абсолютный <c>http(s)</c>-адрес изображения.</param>
    /// <param name="ct">Токен отмены.</param>
    Task InvalidateAsync(string url, CancellationToken ct = default);

    /// <summary>
    /// Возвращает текущие размеры кэша и счётчики за процесс.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    /// <returns>Размеры, лимит и счётчики hits/misses/evictions.</returns>
    Task<MediaCacheStats> GetStatsAsync(CancellationToken ct = default);

    /// <summary>
    /// Удаляет все файлы и индекс кэша.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    Task ClearAsync(CancellationToken ct = default);
}
