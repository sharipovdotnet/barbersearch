using System.Globalization;
using System.Security.Cryptography;
using BarberSearch.Mobile.Core.Offline;
using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Обязательный spike этапа 4: пакеты SQLCipher действительно шифруют базу и отказывают
/// с неверным ключом.
/// </summary>
/// <remarks>
/// Тест проверяет не обёртки проекта, а сам рантайм: версию SQLCipher, запись и чтение через
/// raw key и отказ открыть тот же файл другим ключом. Это защита от случайной подмены
/// провайдера на обычный SQLite, при которой весь остальной код шифрования компилировался бы,
/// но данные лежали бы открытым текстом.
/// </remarks>
public sealed class SqlCipherAvailabilityTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "klipp-sqlcipher-tests-" + Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public SqlCipherAvailabilityTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "encrypted.db");
    }

    [Fact]
    public async Task CipherVersion_AfterInitialization_IsNotEmpty()
    {
        SqlCipherInitializer.EnsureInitialized();

        await using var connection = await OpenAsync();

        var version = Convert.ToString(
            await ScalarAsync(connection, "PRAGMA cipher_version;"),
            CultureInfo.InvariantCulture);

        Assert.False(string.IsNullOrWhiteSpace(version));
    }

    [Fact]
    public async Task Database_WithRawKey_WritesReadsAndStaysEncryptedOnDisk()
    {
        SqlCipherInitializer.EnsureInitialized();
        var keyHex = NewKeyHex();

        await using (var connection = await OpenWithKeyAsync(keyHex))
        {
            await ExecuteAsync(
                connection,
                "CREATE TABLE sample (id INTEGER PRIMARY KEY, value TEXT NOT NULL);");
            await ExecuteAsync(
                connection,
                "INSERT INTO sample (id, value) VALUES (1, 'encrypted-value');");
        }

        var header = File.ReadAllBytes(_databasePath).Take(16).ToArray();

        Assert.NotEqual("SQLite format 3\0", System.Text.Encoding.ASCII.GetString(header));

        await using (var connection = await OpenWithKeyAsync(keyHex))
        {
            Assert.Equal(1L, await ScalarAsync(connection, "SELECT COUNT(*) FROM sample;"));
            Assert.Equal(
                "encrypted-value",
                Convert.ToString(
                    await ScalarAsync(connection, "SELECT value FROM sample WHERE id = 1;"),
                    CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public async Task Database_WithWrongKey_FailsToRead()
    {
        SqlCipherInitializer.EnsureInitialized();

        await using (var connection = await OpenWithKeyAsync(NewKeyHex()))
        {
            await ExecuteAsync(connection, "CREATE TABLE sample (id INTEGER PRIMARY KEY);");
            await ExecuteAsync(connection, "INSERT INTO sample (id) VALUES (1);");
        }

        await using var wrong = await OpenWithKeyAsync(NewKeyHex());

        await Assert.ThrowsAsync<SqliteException>(
            () => ScalarAsync(wrong, "SELECT COUNT(*) FROM sample;"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Временный файл мог остаться занятым антивирусом; уборка не должна ронять тест.
        }
        catch (UnauthorizedAccessException)
        {
            // То же для прав на удаление временного файла.
        }
    }

    private static string NewKeyHex() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private Task<SqliteConnection> OpenAsync() => OpenCoreAsync(keyHex: null);

    private Task<SqliteConnection> OpenWithKeyAsync(string keyHex) => OpenCoreAsync(keyHex);

    private async Task<SqliteConnection> OpenCoreAsync(string? keyHex)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());

        try
        {
            await connection.OpenAsync();

            if (keyHex is not null)
            {
                await ExecuteAsync(connection, $"PRAGMA key = \"x'{keyHex}'\";");
            }

            return connection;
        }
        catch
        {
            await connection.DisposeAsync();

            throw;
        }
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        return await command.ExecuteScalarAsync();
    }
}
