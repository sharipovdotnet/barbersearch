namespace BarberSearch.Mobile.Core.Media;

/// <summary>
/// Пределы файлового кэша публичных изображений.
/// </summary>
/// <remarks>
/// Значения — константы кода, а не remote config: кэш не должен внезапно менять лимиты по
/// команде сервера. По умолчанию это 64 МБ и 500 записей; один файл больше 8 МБ не
/// кэшируется. Срок жизни считается по моменту сохранения файла.
/// </remarks>
/// <param name="MaxBytes">Суммарный предел размера файлов кэша в байтах.</param>
/// <param name="MaxEntries">Предельное число записей индекса.</param>
/// <param name="MaxEntryBytes">Предельный размер одного файла в байтах.</param>
public sealed record MediaCacheOptions(
    long MaxBytes = 64L * 1024 * 1024,
    int MaxEntries = 500,
    long MaxEntryBytes = 8L * 1024 * 1024)
{
    /// <summary>
    /// Срок жизни записи: после него файл считается устаревшим и удаляется при чтении.
    /// </summary>
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromDays(30);
}
