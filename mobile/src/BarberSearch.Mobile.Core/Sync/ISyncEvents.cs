namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Поток применённых изменений канонического слоя для экранов.
/// </summary>
/// <remarks>
/// Это логическая инвалидация, а не подтверждение outbox: экран считает свои данные
/// устаревшими и перечитывает их, но физически снимки этапа 1 не удаляются. Подписчик сам
/// переходит на UI-поток: Core не знает про диспетчер MAUI.
/// </remarks>
public interface ISyncEvents
{
    /// <summary>
    /// Ресурс успешно обработан в delta-прогоне.
    /// </summary>
    event EventHandler<SyncAppliedEventArgs>? Changed;
}
