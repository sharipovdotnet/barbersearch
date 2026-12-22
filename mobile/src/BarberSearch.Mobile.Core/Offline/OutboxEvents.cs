namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Единственный на приложение источник событий очереди.
/// </summary>
/// <remarks>
/// Сигнатура события взята у сервисов, а не у конкретных экранов: подписчик сам переходит на
/// UI-поток. Сбой одного подписчика не должен ломать остальных или саму запись: событие — это
/// уведомление, а не транзакция.
/// </remarks>
public sealed class OutboxEvents : IOutboxEvents
{
    /// <inheritdoc />
    public event EventHandler<OutboxChangedEventArgs>? Changed;

    /// <summary>
    /// Уведомляет подписчиков об изменении очереди.
    /// </summary>
    /// <param name="kind">Что произошло.</param>
    /// <param name="operation">Снимок операции.</param>
    public void Notify(OutboxChangeKind kind, OutboxOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        var handler = Changed;

        if (handler is null)
        {
            return;
        }

        var args = new OutboxChangedEventArgs(kind, operation);

        foreach (var subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<OutboxChangedEventArgs>)subscriber)(this, args);
            }
            catch (Exception)
            {
                // Один сломанный экран не должен отменять запись в очередь или портить
                // событие остальным подписчикам: решение уже принято, событие — уведомление.
            }
        }
    }
}
