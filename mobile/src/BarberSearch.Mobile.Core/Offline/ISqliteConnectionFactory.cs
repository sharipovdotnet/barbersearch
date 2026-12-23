using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Единственный вход к локальным базам: выдаёт уже расшифрованное соединение.
/// </summary>
/// <remarks>
/// Хранилища не знают ключа и пути: они просят соединение у фабрики, а фабрика до первого
/// открытия проверяет ключ, мигрирует незашифрованные базы и применяет
/// <c>PRAGMA key</c> до любого другого SQL. Если данные недоступны, фабрика бросает
/// <see cref="LocalDataUnavailableException"/> вместо открытия незашифрованного файла.
/// Перед возвратом соединения база переводится в WAL, а платформенная защита файлов получает
/// уже существующие <c>-wal</c>/<c>-shm</c>: так sidecar-файлы не остаются без file protection
/// и исключения из backup.
/// </remarks>
public interface ISqliteConnectionFactory
{
    /// <summary>
    /// Открывает соединение с выбранной базой.
    /// </summary>
    /// <param name="database">Какая из трёх баз нужна.</param>
    /// <param name="ct">Токен отмены.</param>
    /// <returns>Открытое соединение с применённым ключом.</returns>
    /// <exception cref="LocalDataUnavailableException">
    /// Ключа нет, ключ не подходит, файлы повреждены или хранилище недоступно.
    /// </exception>
    Task<SqliteConnection> OpenAsync(LocalDatabase database, CancellationToken ct = default);
}
