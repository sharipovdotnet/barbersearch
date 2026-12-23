using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Auth;

/// <summary>
/// Флаг отложенного сброса локальных данных в <see cref="Preferences"/>.
/// </summary>
/// <remarks>
/// Флаг — не секрет и не пользовательские данные: это лишь сигнал «при следующем старте
/// удалить базы и ключ». Он переживает перезапуск, как язык и тема. Сбой
/// <see cref="Preferences"/> превращается в состояние недоступности, а не в падение экрана.
/// </remarks>
public sealed class PreferencesLocalDataResetStore : ILocalDataResetStore
{
    /// <summary>
    /// Имя флага в <c>Preferences</c>.
    /// </summary>
    public const string StorageKey = "offline.resetPending";

    /// <inheritdoc />
    public Task<bool> IsResetPendingAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            return Task.FromResult(Preferences.Default.Get(StorageKey, false));
        }
        catch (Exception exception)
        {
            throw new LocalDataUnavailableException(
                LocalDataState.StorageUnavailable,
                "Настройки сброса локальных данных недоступны.",
                exception);
        }
    }

    /// <inheritdoc />
    public Task SetResetPendingAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            Preferences.Default.Set(StorageKey, true);
        }
        catch (Exception exception)
        {
            throw new LocalDataUnavailableException(
                LocalDataState.StorageUnavailable,
                "Не удалось запросить сброс локальных данных.",
                exception);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task ClearResetPendingAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            Preferences.Default.Remove(StorageKey);
        }
        catch (Exception exception)
        {
            throw new LocalDataUnavailableException(
                LocalDataState.StorageUnavailable,
                "Не удалось снять флаг сброса локальных данных.",
                exception);
        }

        return Task.CompletedTask;
    }
}
