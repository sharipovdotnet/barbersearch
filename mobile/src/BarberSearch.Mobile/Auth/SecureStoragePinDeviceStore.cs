using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Auth;

/// <summary>
/// Хранит привязку устройства для входа по коду в <see cref="SecureStorage"/> одной JSON-строкой.
/// </summary>
/// <remarks>
/// <para>
/// Ключ устройства — секрет, поэтому здесь, а не в <c>Preferences</c>: без кода он бесполезен, но
/// вместе с кодом открывает аккаунт. Запись одна на пару «идентификатор и ключ»: между двумя
/// записями приложение могло бы быть убито, и на диске остался бы новый идентификатор со старым
/// ключом.
/// </para>
/// <para>
/// Почему чтение обёрнуто в <c>catch</c>: Android Auto Backup переносит shared preferences на
/// новое устройство, но не переносит ключ шифрования. Восстановленное значение расшифровать уже
/// нельзя, и платформа бросает исключение вместо <c>null</c>. Правильная реакция — считать, что
/// привязки нет, и почистить запись, а не падать на старте: человек просто задаст код заново.
/// </para>
/// </remarks>
public sealed class SecureStoragePinDeviceStore : IPinDeviceStore
{
    /// <summary>
    /// Ключ записи; префикс отделяет привязку от пары токенов и блоба.
    /// </summary>
    private const string StorageKey = "auth.pin.device";

    /// <inheritdoc />
    public async Task<PinDevice?> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string? raw;

        try
        {
            raw = await SecureStorage.Default.GetAsync(StorageKey).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Значение повреждено или ключ шифрования потерян: привязки нет, мусор убираем.
            Remove();

            return null;
        }

        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        try
        {
            var device = JsonSerializer.Deserialize<PinDevice>(raw, ApiJson.Options);

            if (device is null
                || !Guid.TryParse(device.DeviceId, out _)
                || string.IsNullOrEmpty(device.DeviceKey))
            {
                Remove();

                return null;
            }

            return device;
        }
        catch (JsonException)
        {
            // Запись сделана другой версией приложения и не разбирается — тот же ответ.
            Remove();

            return null;
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(PinDevice device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await SecureStorage.Default
                .SetAsync(StorageKey, JsonSerializer.Serialize(device, ApiJson.Options))
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Включение уже состоялось на сервере, и сбой записи не должен его отменять: пара
            // живёт в памяти до конца запуска, а на следующем старте человек задаст код заново.
        }
    }

    /// <inheritdoc />
    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Remove();

        return Task.CompletedTask;
    }

    /// <summary>
    /// Удаляет только привязку, не трогая остальное содержимое хранилища.
    /// </summary>
    private static void Remove()
    {
        try
        {
            SecureStorage.Default.Remove(StorageKey);
        }
        catch (Exception)
        {
            // Значение не отдаётся и не удаляется по ключу — считать, что привязки нет.
        }
    }
}
