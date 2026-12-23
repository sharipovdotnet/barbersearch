namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Очередь операций для экранов: ключ, владелец, события и запуск синхронизации.
/// </summary>
/// <remarks>
/// <para>
/// Ключ идемпотентности создаётся здесь один раз и передаётся хранилищу готовым: экран не
/// может случайно сменить ключ между попытками, а тест может задать его заранее. Владелец
/// берётся у <see cref="IOutboxOwnerProvider"/>; без сессии операция не ставится.
/// </para>
/// <para>
/// Сбой хранилища при постановке возвращается как <see cref="OutboxOperationOutcome.StorageUnavailable"/>,
/// а не проглатывается: экран должен сохранить форму и показать ошибку. Чтения очереди —
/// best-effort: сбой базы даёт пустой список, чтобы экран не падал.
/// </para>
/// </remarks>
public sealed class OutboxService : IOutbox
{
    private readonly IOutboxStore _store;
    private readonly IOutboxOwnerProvider _ownerProvider;
    private readonly OutboxEvents _events;
    private readonly IOutboxSync _sync;
    private readonly TimeProvider _timeProvider;
    private readonly IOfflineDiagnostics? _diagnostics;

    /// <summary>
    /// Создаёт сервис очереди.
    /// </summary>
    /// <param name="store">Хранилище строк.</param>
    /// <param name="ownerProvider">Определение владельца по сессии.</param>
    /// <param name="events">Источник событий для экранов.</param>
    /// <param name="sync">Движок синхронизации, который просят после постановки и повтора.</param>
    /// <param name="timeProvider">Часы для меток времени.</param>
    /// <param name="diagnostics">Обезличенный приёмник; может отсутствовать.</param>
    public OutboxService(
        IOutboxStore store,
        IOutboxOwnerProvider ownerProvider,
        OutboxEvents events,
        IOutboxSync sync,
        TimeProvider timeProvider,
        IOfflineDiagnostics? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(ownerProvider);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _store = store;
        _ownerProvider = ownerProvider;
        _events = events;
        _sync = sync;
        _timeProvider = timeProvider;
        _diagnostics = diagnostics;
    }

    /// <inheritdoc />
    public async Task<OutboxEnqueueResult> EnqueueAsync(
        OutboxEnqueueRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            Record(new OfflineDiagnostic(
                OfflineDiagnosticArea.Outbox,
                "Outbox.Enqueue",
                Outcome: nameof(OutboxOperationOutcome.NoSession),
                OperationKind: request.Kind));

            return new OutboxEnqueueResult(OutboxOperationOutcome.NoSession, null);
        }

        var key = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? Guid.NewGuid().ToString("N")
            : request.IdempotencyKey.Trim();

        var keyedRequest = request with { IdempotencyKey = key };

        OutboxOperation operation;

        try
        {
            operation = await _store
                .EnqueueAsync(ownerId.Value, keyedRequest, _timeProvider.GetUtcNow(), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Запись в очередь не проглатывается: операция не поставлена, форма остаётся.
            Record(new OfflineDiagnostic(
                OfflineDiagnosticArea.Outbox,
                "Outbox.Enqueue",
                Outcome: nameof(OutboxOperationOutcome.StorageUnavailable),
                OperationKind: request.Kind));

            return new OutboxEnqueueResult(OutboxOperationOutcome.StorageUnavailable, null);
        }

        _events.Notify(OutboxChangeKind.Enqueued, operation);
        _sync.RequestSync(OutboxSyncTrigger.Enqueue);

        Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Outbox,
            "Outbox.Enqueue",
            Outcome: nameof(OutboxOperationOutcome.Enqueued),
            OperationKind: operation.Kind));

        if (operation.Kind is OutboxOperationKind.CreateBooking
            or OutboxOperationKind.RescheduleBooking)
        {
            Record(new OfflineDiagnostic(
                OfflineDiagnosticArea.Booking,
                "Booking.Queued",
                Outcome: "Queued",
                OperationKind: operation.Kind));
        }

        return new OutboxEnqueueResult(OutboxOperationOutcome.Enqueued, operation);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
        CancellationToken cancellationToken = default)
    {
        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            return [];
        }

        try
        {
            return await _store.GetOperationsAsync(ownerId.Value, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
        OutboxOperationKind kind,
        string? entityKey = null,
        CancellationToken cancellationToken = default)
    {
        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            return [];
        }

        try
        {
            return await _store
                .GetOperationsAsync(ownerId.Value, kind, entityKey, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<bool> RetryAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            return false;
        }

        OutboxOperation? operation;

        try
        {
            operation = await _store
                .RetryAsync(ownerId.Value, operationId, _timeProvider.GetUtcNow(), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }

        if (operation is null)
        {
            return false;
        }

        _events.Notify(OutboxChangeKind.Retrying, operation);
        _sync.RequestSync(OutboxSyncTrigger.ManualRetry);

        return true;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            return false;
        }

        OutboxOperation? operation;

        try
        {
            operation = await _store
                .DeleteAsync(ownerId.Value, operationId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }

        if (operation is null)
        {
            return false;
        }

        _events.Notify(OutboxChangeKind.Deleted, operation);

        return true;
    }

    /// <inheritdoc />
    public async Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default)
    {
        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            return 0;
        }

        IReadOnlyList<OutboxOperation> removed;

        try
        {
            removed = await _store.ClearOwnerAsync(ownerId.Value, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Очистка при выходе не должна отменять выход: строки остаются привязаны к
            // владельцу и не видны другому аккаунту.
            return 0;
        }

        foreach (var operation in removed)
        {
            _events.Notify(OutboxChangeKind.Deleted, operation);
        }

        return removed.Count;
    }

    /// <inheritdoc />
    public async Task<int> CountUnsentAsync(CancellationToken cancellationToken = default)
    {
        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            return 0;
        }

        try
        {
            return await _store.CountUnsentAsync(ownerId.Value, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>
    /// Определяет владельца; сбой определения — отсутствие владельца, а не падение экрана.
    /// </summary>
    private async Task<Guid?> TryGetOwnerAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _ownerProvider.GetOwnerIdAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Записывает обезличенное событие очереди, не позволяя журналу сломать постановку.
    /// </summary>
    /// <param name="diagnostic">Событие только с разрешёнными полями.</param>
    private void Record(OfflineDiagnostic diagnostic)
    {
        if (_diagnostics is null)
        {
            return;
        }

        try
        {
            _diagnostics.Record(diagnostic);
        }
        catch (Exception)
        {
            // Диагностика не должна влиять на постановку операции.
        }
    }
}
