namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Поток изменений очереди для экранов.
/// </summary>
public interface IOutboxEvents
{
    /// <summary>
    /// Очередь изменилась: операция поставлена, подтверждена, удалена или отклонена.
    /// </summary>
    event EventHandler<OutboxChangedEventArgs>? Changed;
}
