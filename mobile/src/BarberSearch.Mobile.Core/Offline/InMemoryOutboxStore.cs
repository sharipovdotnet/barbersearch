namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Хранилище outbox в памяти процесса — тот же контракт, что у SQLite-хранилища.
/// </summary>
/// <remarks>
/// Нужно тестам сервисов и движка: они проверяют постановку, слияние, повторы и порядок без
/// файла и нативной SQLite. Правила слияния и переходов повторяют боевое хранилище; схема
/// и <c>schema_version</c> здесь всегда поддерживаемые, а метаданные хранятся в словаре.
/// </remarks>
public sealed class InMemoryOutboxStore : IOutboxStore
{
    private readonly object _gate = new();
    private readonly List<Row> _rows = [];
    private readonly List<ReceiptRow> _receipts = [];
    private readonly Dictionary<string, string> _meta = new(StringComparer.Ordinal);
    private long _nextSeq;
    private long _nextReceiptSeq;

    /// <inheritdoc />
    public Task<OutboxOperation> EnqueueAsync(
        Guid ownerId,
        OutboxEnqueueRequest request,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            throw new ArgumentException("Ключ идемпотентности обязателен.", nameof(request));
        }

        lock (_gate)
        {
            var key = request.IdempotencyKey;

            // Новая правка при активном удалении не создаётся: возвращается существующее
            // удаление, потому что после него правка бессмысленна.
            if (request.Kind == OutboxOperationKind.ReviewUpdate)
            {
                var existingDelete = _rows.FirstOrDefault(row =>
                    row.OwnerId == ownerId
                    && row.Kind == OutboxOperationKind.ReviewDelete
                    && row.EntityKey == request.EntityKey);

                if (existingDelete is not null)
                {
                    return Task.FromResult(ToOperation(existingDelete));
                }
            }

            // Тот же ключ — та же строка; вторая не создаётся.
            var byKey = _rows.FirstOrDefault(row =>
                row.OwnerId == ownerId && row.IdempotencyKey == key);

            if (byKey is not null)
            {
                return Task.FromResult(ToOperation(byKey));
            }

            switch (request.Kind)
            {
                case OutboxOperationKind.FavoriteSet:
                case OutboxOperationKind.ReviewUpdate:
                case OutboxOperationKind.ProfileUpdate:
                    return Task.FromResult(EnqueueCoalesced(ownerId, request, now));

                case OutboxOperationKind.BookingCancel:
                case OutboxOperationKind.ReviewCreate:
                case OutboxOperationKind.SupportRequestCreate:
                    return Task.FromResult(EnqueueSingleActive(ownerId, request, now));

                case OutboxOperationKind.ReviewDelete:
                    return Task.FromResult(EnqueueReviewDelete(ownerId, request, now));

                default:
                    return Task.FromResult(Insert(ownerId, request, now));
            }
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
        Guid ownerId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<OutboxOperation>>(
                _rows
                    .Where(row => row.OwnerId == ownerId)
                    .OrderBy(row => row.Seq)
                    .Select(ToOperation)
                    .ToList());
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
        Guid ownerId,
        OutboxOperationKind kind,
        string? entityKey = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<OutboxOperation>>(
                _rows
                    .Where(row => row.OwnerId == ownerId
                        && row.Kind == kind
                        && (entityKey is null || row.EntityKey == entityKey))
                    .OrderBy(row => row.Seq)
                    .Select(ToOperation)
                    .ToList());
        }
    }

    /// <inheritdoc />
    public Task<OutboxOperation?> GetOperationAsync(
        Guid ownerId,
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var row = Find(ownerId, operationId);

            return Task.FromResult(row is null ? null : ToOperation(row));
        }
    }

    /// <inheritdoc />
    public Task<OutboxOperation?> RetryAsync(
        Guid ownerId,
        Guid operationId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var row = Find(ownerId, operationId);

            if (row is null
                || row.Status is OutboxOperationStatus.InFlight or OutboxOperationStatus.Conflict)
            {
                return Task.FromResult<OutboxOperation?>(null);
            }

            row.Status = OutboxOperationStatus.Pending;
            row.NextAttemptAt = now;
            row.LastHttpStatus = null;
            row.LastErrorCode = null;
            row.LastErrorCodes.Clear();
            row.LockedAt = null;
            row.UpdatedAt = now;

            return Task.FromResult<OutboxOperation?>(ToOperation(row));
        }
    }

    /// <inheritdoc />
    public Task<OutboxOperation?> DeleteAsync(
        Guid ownerId,
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var row = Find(ownerId, operationId);

            if (row is null || row.Status == OutboxOperationStatus.InFlight)
            {
                return Task.FromResult<OutboxOperation?>(null);
            }

            var snapshot = ToOperation(row);

            _rows.Remove(row);

            return Task.FromResult<OutboxOperation?>(snapshot);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<OutboxOperation>> ClearOwnerAsync(
        Guid ownerId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var removed = _rows
                .Where(row => row.OwnerId == ownerId)
                .OrderBy(row => row.Seq)
                .Select(ToOperation)
                .ToList();

            _rows.RemoveAll(row => row.OwnerId == ownerId);
            _receipts.RemoveAll(receipt => receipt.OwnerId == ownerId);

            return Task.FromResult<IReadOnlyList<OutboxOperation>>(removed);
        }
    }

    /// <inheritdoc />
    public Task<int> CountUnsentAsync(Guid ownerId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_rows.Count(row => row.OwnerId == ownerId));
        }
    }

    /// <inheritdoc />
    public Task<int> RecoverInFlightAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var count = 0;

            foreach (var row in _rows.Where(row => row.Status == OutboxOperationStatus.InFlight))
            {
                row.Status = OutboxOperationStatus.Pending;
                row.LockedAt = null;
                row.UpdatedAt = now;
                count++;
            }

            return Task.FromResult(count);
        }
    }

    /// <inheritdoc />
    public Task<int> DeleteExpiredFailedAsync(
        DateTimeOffset olderThan,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_rows.RemoveAll(row =>
                row.Status == OutboxOperationStatus.Failed && row.UpdatedAt < olderThan));
        }
    }

    /// <inheritdoc />
    public Task<int> DeleteExpiredReceiptsAsync(
        Guid ownerId,
        DateTimeOffset seenCutoff,
        DateTimeOffset anyCutoff,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_receipts.RemoveAll(receipt =>
                receipt.OwnerId == ownerId
                && ((receipt.SeenAt is { } seenAt && seenAt < seenCutoff)
                    || receipt.CompletedAt < anyCutoff)));
        }
    }

    /// <inheritdoc />
    public Task<OutboxOperation?> ClaimAsync(
        Guid ownerId,
        Guid operationId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var row = Find(ownerId, operationId);

            if (row is null || row.Status != OutboxOperationStatus.Pending)
            {
                return Task.FromResult<OutboxOperation?>(null);
            }

            row.Status = OutboxOperationStatus.InFlight;
            row.Attempts++;
            row.LockedAt = now;
            row.UpdatedAt = now;

            return Task.FromResult<OutboxOperation?>(ToOperation(row));
        }
    }

    /// <inheritdoc />
    public Task<OutboxOperation?> CompleteAsync(
        Guid ownerId,
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var row = Find(ownerId, operationId);

            if (row is null)
            {
                return Task.FromResult<OutboxOperation?>(null);
            }

            var snapshot = ToOperation(row);

            _rows.Remove(row);

            return Task.FromResult<OutboxOperation?>(snapshot);
        }
    }

    /// <inheritdoc />
    public Task<OutboxOperation?> CompleteWithReceiptAsync(
        Guid ownerId,
        Guid operationId,
        OutboxOperationKind kind,
        string entityKey,
        Guid? bookingId,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityKey);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var row = Find(ownerId, operationId);

            if (row is null
                || row.Status == OutboxOperationStatus.Conflict
                || row.Kind != kind
                || row.EntityKey != entityKey)
            {
                return Task.FromResult<OutboxOperation?>(null);
            }

            // Как и в SQLite-хранилище, повторная квитанция по тому же id — сбой, а не
            // вторая строка: строка операции при этом остаётся на месте.
            if (_receipts.Any(receipt => receipt.OperationId == operationId))
            {
                throw new OutboxStorageException("Квитанция операции уже существует.");
            }

            var snapshot = ToOperation(row);
            var receipt = new ReceiptRow
            {
                Seq = ++_nextReceiptSeq,
                OperationId = row.Id,
                OwnerId = row.OwnerId,
                Kind = row.Kind,
                EntityKey = row.EntityKey,
                BookingId = bookingId,
                CompletedAt = completedAt,
                SeenAt = null,
            };

            _rows.Remove(row);
            _receipts.Add(receipt);

            return Task.FromResult<OutboxOperation?>(snapshot);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<OutboxReceipt>> GetReceiptsAsync(
        Guid ownerId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<OutboxReceipt>>(
                _receipts
                    .Where(receipt => receipt.OwnerId == ownerId)
                    .OrderBy(receipt => receipt.Seq)
                    .Select(ToReceipt)
                    .ToList());
        }
    }

    /// <inheritdoc />
    public Task<bool> MarkReceiptSeenAsync(
        Guid ownerId,
        Guid operationId,
        DateTimeOffset seenAt,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var receipt = _receipts.FirstOrDefault(item =>
                item.OwnerId == ownerId
                && item.OperationId == operationId
                && item.SeenAt is null);

            if (receipt is null)
            {
                return Task.FromResult(false);
            }

            receipt.SeenAt = seenAt;

            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<int> ClearReceiptsAsync(
        Guid ownerId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_receipts.RemoveAll(receipt => receipt.OwnerId == ownerId));
        }
    }

    /// <inheritdoc />
    public Task<OutboxOperation?> MarkAsync(
        Guid ownerId,
        Guid operationId,
        OutboxOperationStatus status,
        int? httpStatus,
        string? errorCode,
        IReadOnlyList<string> errorCodes,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(errorCodes);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var row = Find(ownerId, operationId);

            if (row is null)
            {
                return Task.FromResult<OutboxOperation?>(null);
            }

            row.Status = status;
            row.LastHttpStatus = httpStatus;
            row.LastErrorCode = errorCode;
            row.LastErrorCodes.Clear();
            row.LastErrorCodes.AddRange(errorCodes);
            row.NextAttemptAt = nextAttemptAt;
            row.LockedAt = null;
            row.UpdatedAt = now;

            return Task.FromResult<OutboxOperation?>(ToOperation(row));
        }
    }

    /// <inheritdoc />
    public Task<OutboxOperation?> MarkConflictAsync(
        Guid ownerId,
        Guid operationId,
        OutboxConflict conflict,
        int? httpStatus,
        string? errorCode,
        IReadOnlyList<string> errorCodes,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        ArgumentNullException.ThrowIfNull(errorCodes);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var row = Find(ownerId, operationId);

            if (row is null || row.Status != OutboxOperationStatus.InFlight)
            {
                return Task.FromResult<OutboxOperation?>(null);
            }

            row.Status = OutboxOperationStatus.Conflict;
            row.Conflict = conflict;
            row.LastHttpStatus = httpStatus;
            row.LastErrorCode = errorCode;
            row.LastErrorCodes.Clear();
            row.LastErrorCodes.AddRange(errorCodes);
            row.NextAttemptAt = null;
            row.LockedAt = null;
            row.UpdatedAt = now;

            return Task.FromResult<OutboxOperation?>(ToOperation(row));
        }
    }

    /// <inheritdoc />
    public Task<OutboxOperation?> ResolveConflictAsync(
        Guid ownerId,
        Guid operationId,
        string payloadJson,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var row = Find(ownerId, operationId);

            if (row is null || row.Status != OutboxOperationStatus.Conflict)
            {
                return Task.FromResult<OutboxOperation?>(null);
            }

            row.PayloadJson = payloadJson;
            row.Status = OutboxOperationStatus.Pending;
            row.NextAttemptAt = null;
            row.LockedAt = null;
            row.Conflict = null;
            row.LastHttpStatus = null;
            row.LastErrorCode = null;
            row.LastErrorCodes.Clear();
            row.UpdatedAt = now;

            return Task.FromResult<OutboxOperation?>(ToOperation(row));
        }
    }

    /// <inheritdoc />
    public Task SetMetaAsync(
        string key,
        string value,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            _meta[key] = value;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<string?> GetMetaAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_meta.TryGetValue(key, out var value) ? value : null);
        }
    }

    /// <summary>
    /// Добавляет операцию «последняя запись пользователя»: ожидающую без попыток заменяет,
    /// неуспешную без активных удаляет, иначе добавляет новую строку.
    /// </summary>
    private OutboxOperation EnqueueCoalesced(Guid ownerId, OutboxEnqueueRequest request, DateTimeOffset now)
    {
        var same = _rows
            .Where(row => row.OwnerId == ownerId
                && row.Kind == request.Kind
                && row.EntityKey == request.EntityKey)
            .OrderBy(row => row.Seq)
            .ToList();

        // Конфликт не сливается с новым вводом и не заменяется: пока человек не решил,
        // повторное действие возвращает ту же строку и не создаёт вторую.
        var conflict = same.FirstOrDefault(row => row.Status == OutboxOperationStatus.Conflict);

        if (conflict is not null)
        {
            return ToOperation(conflict);
        }

        var latest = same.LastOrDefault();

        if (latest is not null
            && latest.Status == OutboxOperationStatus.Pending
            && latest.Attempts == 0)
        {
            latest.PayloadJson = OutboxPayloadVersion.PreserveExpectedVersion(
                latest.PayloadJson,
                request.PayloadJson);
            latest.UpdatedAt = now;

            return ToOperation(latest);
        }

        if (same.Count > 0 && same.All(row => row.Status == OutboxOperationStatus.Failed))
        {
            _rows.RemoveAll(row =>
                row.OwnerId == ownerId
                && row.Kind == request.Kind
                && row.EntityKey == request.EntityKey
                && row.Status == OutboxOperationStatus.Failed);
        }

        return Insert(ownerId, request, now);
    }

    /// <summary>
    /// Добавляет операцию, у которой на сущность разрешена одна активная строка.
    /// </summary>
    private OutboxOperation EnqueueSingleActive(
        Guid ownerId,
        OutboxEnqueueRequest request,
        DateTimeOffset now)
    {
        var existing = _rows.FirstOrDefault(row =>
            row.OwnerId == ownerId
            && row.Kind == request.Kind
            && row.EntityKey == request.EntityKey);

        return existing is not null
            ? ToOperation(existing)
            : Insert(ownerId, request, now);
    }

    /// <summary>
    /// Добавляет удаление отзыва, вытесняя ожидающие и неуспешные правки той же сущности.
    /// </summary>
    private OutboxOperation EnqueueReviewDelete(
        Guid ownerId,
        OutboxEnqueueRequest request,
        DateTimeOffset now)
    {
        var existingDelete = _rows.FirstOrDefault(row =>
            row.OwnerId == ownerId
            && row.Kind == OutboxOperationKind.ReviewDelete
            && row.EntityKey == request.EntityKey);

        if (existingDelete is not null)
        {
            return ToOperation(existingDelete);
        }

        // Удаление важнее правки: ещё не отправленная или уже отклонённая правка не нужна,
        // а правка в полёте завершится раньше новой строки удаления (FIFO по seq).
        _rows.RemoveAll(row =>
            row.OwnerId == ownerId
            && row.Kind == OutboxOperationKind.ReviewUpdate
            && row.EntityKey == request.EntityKey
            && row.Status is OutboxOperationStatus.Pending or OutboxOperationStatus.Failed);

        return Insert(ownerId, request, now);
    }

    /// <summary>
    /// Вставляет новую строку в конец очереди.
    /// </summary>
    private OutboxOperation Insert(Guid ownerId, OutboxEnqueueRequest request, DateTimeOffset now)
    {
        var row = new Row
        {
            Seq = ++_nextSeq,
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            Kind = request.Kind,
            EntityKey = request.EntityKey,
            PayloadJson = request.PayloadJson,
            IdempotencyKey = request.IdempotencyKey!,
            Status = OutboxOperationStatus.Pending,
            Conflict = null,
            CreatedAt = now,
            UpdatedAt = now,
        };

        _rows.Add(row);

        return ToOperation(row);
    }

    /// <summary>
    /// Находит строку владельца.
    /// </summary>
    private Row? Find(Guid ownerId, Guid operationId) =>
        _rows.FirstOrDefault(row => row.OwnerId == ownerId && row.Id == operationId);

    /// <summary>
    /// Превращает строку в неизменяемый снимок.
    /// </summary>
    private static OutboxOperation ToOperation(Row row) =>
        new(
            row.Id,
            row.OwnerId,
            row.Kind,
            row.EntityKey,
            row.PayloadJson,
            row.IdempotencyKey,
            row.Status,
            row.Attempts,
            row.CreatedAt,
            row.UpdatedAt,
            row.NextAttemptAt,
            row.LastHttpStatus,
            row.LastErrorCode,
            row.LastErrorCodes.ToArray(),
            row.Conflict);

    /// <summary>
    /// Превращает строку квитанции в неизменяемый снимок.
    /// </summary>
    private static OutboxReceipt ToReceipt(ReceiptRow row) =>
        new(
            row.OperationId,
            row.Kind,
            row.EntityKey,
            row.BookingId,
            row.CompletedAt,
            row.SeenAt);

    /// <summary>
    /// Изменяемая строка очереди в памяти.
    /// </summary>
    private sealed class Row
    {
        public long Seq { get; init; }

        public Guid Id { get; init; }

        public Guid OwnerId { get; init; }

        public OutboxOperationKind Kind { get; init; }

        public string EntityKey { get; init; } = string.Empty;

        public string PayloadJson { get; set; } = string.Empty;

        public string IdempotencyKey { get; init; } = string.Empty;

        public OutboxOperationStatus Status { get; set; }

        public int Attempts { get; set; }

        public DateTimeOffset CreatedAt { get; init; }

        public DateTimeOffset UpdatedAt { get; set; }

        public DateTimeOffset? NextAttemptAt { get; set; }

        public DateTimeOffset? LockedAt { get; set; }

        public int? LastHttpStatus { get; set; }

        public string? LastErrorCode { get; set; }

        public List<string> LastErrorCodes { get; } = [];

        public OutboxConflict? Conflict { get; set; }
    }

    /// <summary>
    /// Изменяемая строка квитанции в памяти.
    /// </summary>
    private sealed class ReceiptRow
    {
        public long Seq { get; init; }

        public Guid OperationId { get; init; }

        public Guid OwnerId { get; init; }

        public OutboxOperationKind Kind { get; init; }

        public string EntityKey { get; init; } = string.Empty;

        public Guid? BookingId { get; init; }

        public DateTimeOffset CompletedAt { get; init; }

        public DateTimeOffset? SeenAt { get; set; }
    }
}
