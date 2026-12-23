namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Очищает канонический слой текущего владельца при явном выходе.
/// </summary>
/// <remarks>
/// Не расширение <see cref="BarberSearch.Mobile.Core.Auth.ISessionDataCleaner"/>:
/// тот срабатывает и на <c>401</c>/истечении сессии, а sync в этом случае должен
/// сохраняться. Сюда попадает только явный выход, когда владелец ещё определяется.
/// </remarks>
public interface ISyncSessionCleaner
{
    /// <summary>
    /// Удаляет строки и курсоры текущего владельца; без владельца ничего не делает.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    Task ClearCurrentOwnerAsync(CancellationToken ct = default);
}
