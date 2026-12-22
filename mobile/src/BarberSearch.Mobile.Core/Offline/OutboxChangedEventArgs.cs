namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Событие очереди: что изменилось и с какой операцией.
/// </summary>
/// <remarks>
/// <paramref name="Operation"/> — снимок до удаления для <see cref="OutboxChangeKind.Completed"/>
/// и <see cref="OutboxChangeKind.Deleted"/>: после удаления строки её уже не прочитать.
/// Событие поднимается на том потоке, где произошло изменение (часто фоновом); переход на
/// UI-поток — обязанность экрана, Core про диспетчер MAUI не знает.
/// </remarks>
public sealed class OutboxChangedEventArgs : EventArgs
{
    /// <summary>
    /// Создаёт событие очереди.
    /// </summary>
    /// <param name="kind">Что произошло.</param>
    /// <param name="operation">Снимок операции.</param>
    public OutboxChangedEventArgs(OutboxChangeKind kind, OutboxOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        Kind = kind;
        Operation = operation;
    }

    /// <summary>
    /// Что произошло с очередью.
    /// </summary>
    public OutboxChangeKind Kind { get; }

    /// <summary>
    /// Снимок операции; для <c>Completed</c>/<c>Deleted</c> — состояние до удаления.
    /// </summary>
    public OutboxOperation Operation { get; }
}
