using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Auth;

namespace BarberSearch.Mobile.Auth;

/// <summary>
/// Хранит пару токенов в <see cref="SecureStorage"/> одной JSON-строкой.
/// </summary>
/// <remarks>
/// <para>
/// Почему одной строкой: между двумя записями приложение может быть убито, и на диске
/// остались бы новый access рядом со старым refresh. Сервер счёл бы такой refresh повторно
/// использованным, отозвал всю цепочку, и пользователь потерял бы вход без объяснения.
/// </para>
/// <para>
/// Почему чтение обёрнуто в <c>catch</c>: Android Auto Backup переносит shared preferences
/// на новое устройство, но не переносит ключ шифрования. Восстановленное значение
/// расшифровать уже нельзя, и платформа бросает исключение вместо <c>null</c>. Правильная
/// реакция — считать, что сессии нет, и почистить хранилище, а не падать на старте.
/// </para>
/// </remarks>
public sealed class SecureStorageTokenStore : ITokenStore
{
    /// <summary>
    /// Ключ записи; префикс отделяет пару от будущих значений вроде настроек уведомлений.
    /// </summary>
    private const string StorageKey = "auth.tokens";

    /// <inheritdoc />
    public async Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string? raw;

        try
        {
            raw = await SecureStorage.Default.GetAsync(StorageKey).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Значение повреждено или ключ шифрования потерян: сессии нет, мусор убираем.
            RemoveOwnKey();

            return null;
        }

        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<StoredTokens>(raw, ApiJson.Options);
        }
        catch (JsonException)
        {
            // Запись сделана другой версией приложения и не разбирается — тот же ответ.
            RemoveOwnKey();

            return null;
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await SecureStorage.Default
                .SetAsync(StorageKey, JsonSerializer.Serialize(tokens, ApiJson.Options))
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Вход уже состоялся, и сбой записи не должен его отменять: сессия живёт в памяти
            // до конца запуска, а на следующем старте человек войдёт снова. Показать ошибку
            // здесь нечем — экран уже показал бы профиль, а причина в устройстве, не в сервере.
        }
    }

    /// <inheritdoc />
    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        RemoveOwnKey();

        return Task.CompletedTask;
    }

    /// <summary>
    /// Удаляет только пару, не трогая остальное содержимое хранилища.
    /// </summary>
    /// <remarks>
    /// Нужно первому запечатыванию и всем очисткам этого класса: <c>auth.tokens</c> — его
    /// единственная запись. Защищённые записи быстрого входа, ключ устройства входа по коду и
    /// ключ локальных баз живут в том же <c>SecureStorage</c> и принадлежат другим хранилищам.
    /// Поэтому <c>RemoveAll</c> здесь недопустим: он стёр бы чужой ключ, включая
    /// <c>offline.dataKey.v1</c>, который не удаляется ни выходом, ни <c>401</c>.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public static Task RemovePairAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            RemoveOwnKey();
        }
        catch (Exception)
        {
            // Значение не отдаётся и не удаляется по ключу — считать, что пары нет.
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Удаляет запись пары, не трогая остальное содержимое защищённого хранилища.
    /// </summary>
    /// <remarks>
    /// Повреждённую запись платформа может не отдать при чтении, но удаление по ключу не
    /// затрагивает ключ локальных баз и записи других хранилищ. Полная очистка
    /// (<c>RemoveAll</c>) в production-коде не используется: она разрушила бы ключ шифрования
    /// баз, который переживает выход и <c>401</c>.
    /// </remarks>
    private static void RemoveOwnKey()
    {
        try
        {
            SecureStorage.Default.Remove(StorageKey);
        }
        catch (Exception)
        {
            // Устройство без рабочего хранилища: стирать нечего, запись и так недоступна.
        }
    }
}
