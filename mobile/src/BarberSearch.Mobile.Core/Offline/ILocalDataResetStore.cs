namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Флаг отложенного сброса локальных данных.
/// </summary>
/// <remarks>
/// Сброс не удаляет файлы в момент подтверждения в UI: он лишь ставит флаг, а удаление
/// выполняется при следующем старте до открытия и миграции баз. Так исключается гонка с
/// фоновым воркером и открытыми соединениями, а потерянные данные невозможно «дописать» уже
/// идущей записью.
/// </remarks>
public interface ILocalDataResetStore
{
    /// <summary>
    /// Проверяет, ждёт ли сброс следующего старта.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    /// <returns><c>true</c>, если флаг установлен.</returns>
    Task<bool> IsResetPendingAsync(CancellationToken ct = default);

    /// <summary>
    /// Устанавливает флаг сброса.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    Task SetResetPendingAsync(CancellationToken ct = default);

    /// <summary>
    /// Снимает флаг сброса после успешного удаления данных.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    Task ClearResetPendingAsync(CancellationToken ct = default);
}
