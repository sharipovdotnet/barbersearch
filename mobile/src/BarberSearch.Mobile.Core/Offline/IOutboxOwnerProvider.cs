namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Определяет владельца очереди по текущей сессии.
/// </summary>
public interface IOutboxOwnerProvider
{
    /// <summary>
    /// Возвращает идентификатор владельца или <c>null</c>, если сессии нет или владельца
    /// не удалось определить.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Идентификатор пользователя либо <c>null</c>.</returns>
    Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default);
}
