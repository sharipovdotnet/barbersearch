namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Локальная база SQLite, которую шифрует и открывает фабрика соединений.
/// </summary>
/// <remarks>
/// Три файла имеют разное назначение и разные схемы, но один ключ: кэш чтения, очередь
/// исходящих операций и канонический слой синхронизации. Имена значений не входят в дисковый
/// контракт — по ним выбирается файл в <see cref="LocalDataPaths"/>.
/// </remarks>
public enum LocalDatabase
{
    /// <summary>Кэш последних успешных ответов чтения (<c>offline-cache.db</c>).</summary>
    Cache,

    /// <summary>Очередь исходящих операций (<c>offline-outbox.db</c>).</summary>
    Outbox,

    /// <summary>Канонический слой синхронизации (<c>offline-sync.db</c>).</summary>
    Sync,
}
