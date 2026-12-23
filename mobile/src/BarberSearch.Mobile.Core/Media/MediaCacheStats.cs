namespace BarberSearch.Mobile.Core.Media;

/// <summary>
/// Текущее состояние и счётчики медиа-кэша.
/// </summary>
/// <remarks>
/// Размер и число записей отражают диск, а счётчики hits/misses/evictions накапливаются за
/// время жизни процесса. URL и имена файлов в диагностику и UI не входят.
/// </remarks>
/// <param name="Entries">Сколько файлов сейчас в индексе.</param>
/// <param name="Bytes">Суммарный размер файлов в индексе в байтах.</param>
/// <param name="MaxBytes">Настроенный предел размера в байтах.</param>
/// <param name="Hits">Сколько обращений к кэшу обслужено с диска.</param>
/// <param name="Misses">Сколько обращений к кэшу не обслужено с диска.</param>
/// <param name="Evictions">Сколько файлов вытеснено по лимитам за процесс.</param>
public sealed record MediaCacheStats(
    int Entries,
    long Bytes,
    long MaxBytes,
    long Hits,
    long Misses,
    long Evictions);
