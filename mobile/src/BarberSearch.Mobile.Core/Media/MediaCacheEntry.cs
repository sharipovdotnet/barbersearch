namespace BarberSearch.Mobile.Core.Media;

/// <summary>
/// Найденный в кэше файл изображения.
/// </summary>
/// <remarks>
/// Адрес в записи нужен вызывающему, чтобы связать файл с исходным запросом; в индекс на
/// диске он не попадает. Локальный путь ведёт в приватную кэш-папку приложения.
/// </remarks>
/// <param name="LocalPath">Полный путь к файлу в кэше.</param>
/// <param name="Url">Адрес, по которому файл был загружен.</param>
/// <param name="Bytes">Размер файла в байтах.</param>
/// <param name="StoredAt">Момент сохранения файла.</param>
/// <param name="LastUsedAt">Момент последнего обращения к записи.</param>
public sealed record MediaCacheEntry(
    string LocalPath,
    string Url,
    long Bytes,
    DateTimeOffset StoredAt,
    DateTimeOffset LastUsedAt);
