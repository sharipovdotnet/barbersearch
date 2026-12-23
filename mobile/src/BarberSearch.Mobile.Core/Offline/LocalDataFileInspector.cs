using System.Text;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Вид файла локальной базы по первым байтам.
/// </summary>
internal enum LocalDataFileKind
{
    /// <summary>Файла нет или он пустой — новая база.</summary>
    Missing,

    /// <summary>Файл начинается с заголовка SQLite — база этапов 1–3 без шифрования.</summary>
    Plaintext,

    /// <summary>Файл не похож на открытый SQLite — зашифрованная или повреждённая база.</summary>
    Encrypted,
}

/// <summary>
/// Определяет по сигнатуре, нужно ли мигрировать файл базы.
/// </summary>
/// <remarks>
/// Сигнатура — единственный признак, доступный без ключа: зашифрованный файл начинается со
/// случайных байтов, а не с заголовка SQLite. Нулевой файл считается новой базой: так ведёт себя
/// SQLite, создавший файл до первой записи. Отсутствие файла и пустой файл различаются только
/// для удаления sidecar-файлов, поэтому классификация намеренно одна.
/// </remarks>
internal static class LocalDataFileInspector
{
    /// <summary>
    /// Первые 16 байтов незашифрованного файла SQLite.
    /// </summary>
    private static readonly byte[] PlaintextHeader = Encoding.ASCII.GetBytes("SQLite format 3\0");

    /// <summary>
    /// Классифицирует файл базы.
    /// </summary>
    /// <param name="path">Полный путь к файлу базы.</param>
    /// <returns>Вид файла.</returns>
    /// <exception cref="IOException">Файл не читается.</exception>
    /// <exception cref="UnauthorizedAccessException">Нет прав на чтение файла.</exception>
    internal static LocalDataFileKind Classify(string path)
    {
        if (!File.Exists(path))
        {
            return LocalDataFileKind.Missing;
        }

        if (new FileInfo(path).Length == 0)
        {
            return LocalDataFileKind.Missing;
        }

        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        Span<byte> header = stackalloc byte[PlaintextHeader.Length];
        var read = stream.Read(header);

        if (read == PlaintextHeader.Length && header.SequenceEqual(PlaintextHeader))
        {
            return LocalDataFileKind.Plaintext;
        }

        return LocalDataFileKind.Encrypted;
    }
}
