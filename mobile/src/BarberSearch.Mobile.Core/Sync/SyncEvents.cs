namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Единственный на приложение источник событий канонического слоя.
/// </summary>
/// <remarks>
/// Как и у очереди, сбой одного подписчика не должен ломать остальных или саму синхронизацию:
/// событие — уведомление, а не транзакция. Подписчики, которые уже получили событие, отвечают
/// за свой UI-поток сами.
/// </remarks>
public sealed class SyncEvents : ISyncEvents
{
    /// <inheritdoc />
    public event EventHandler<SyncAppliedEventArgs>? Changed;

    /// <summary>
    /// Уведомляет подписчиков о применённых изменениях ресурса.
    /// </summary>
    /// <param name="args">Событие с ресурсом, идентификаторами и признаками полной/сброса.</param>
    public void Notify(SyncAppliedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var handler = Changed;

        if (handler is null)
        {
            return;
        }

        foreach (var subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<SyncAppliedEventArgs>)subscriber)(this, args);
            }
            catch (Exception)
            {
                // Один сломанный экран не должен отменять обработку остальных ресурсов и
                // портить событие другим подписчикам: данные уже записаны в канонический слой.
            }
        }
    }
}
