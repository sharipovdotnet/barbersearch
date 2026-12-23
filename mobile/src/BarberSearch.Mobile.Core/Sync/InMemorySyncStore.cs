namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Хранилище синхронизации в памяти процесса — тот же контракт, что у SQLite-хранилища.
/// </summary>
/// <remarks>
/// <para>
/// Нужно тестам delta-движка: они проверяют курсоры, поколения, tombstone'ы и гонку с
/// очисткой владельца без файла и нативной SQLite. Правила те же, что в бою: страница и
/// курсор меняются вместе, полная синхронизация живёт в отдельном поколении, а после
/// <see cref="ClearOwnerAsync"/> запоздалая страница бросает
/// <see cref="SyncStorageException"/> и не воскрешает строки.
/// </para>
/// <para>
/// Блокировка одна на экземпляр, поэтому операции атомарны относительно друг друга.
/// Схемы и <c>schema_version</c> здесь нет — это забота файлового хранилища.
/// </para>
/// </remarks>
public sealed class InMemorySyncStore : ISyncStore
{
    private readonly object _gate = new();
    private readonly Dictionary<(Guid OwnerId, SyncResource Resource), State> _states = [];
    private readonly Dictionary<(Guid OwnerId, SyncResource Resource, Guid EntityId), Entity> _entities = [];
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Создаёт хранилище в памяти.
    /// </summary>
    /// <param name="timeProvider">Часы для служебных меток; по умолчанию системные.</param>
    public InMemorySyncStore(TimeProvider? timeProvider = null) =>
        _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public Task<SyncState> GetStateAsync(Guid ownerId, SyncResource resource, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_states.TryGetValue((ownerId, resource), out var state)
                ? new SyncState(state.Cursor, state.Generation, state.FullGeneration, state.FullCursor)
                : new SyncState(null, null, null, null));
        }
    }

    /// <inheritdoc />
    public Task ApplyIncrementalPageAsync(
        Guid ownerId,
        SyncResource resource,
        string? cursor,
        IReadOnlyList<SyncEntityChange> changes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_states.TryGetValue((ownerId, resource), out var state))
            {
                throw new SyncStorageException(
                    "Состояние синхронизации удалено: страница не записана.");
            }

            var generation = string.IsNullOrEmpty(state.Generation)
                ? NewGeneration()
                : state.Generation;

            var now = _timeProvider.GetUtcNow();

            foreach (var change in changes)
            {
                Upsert(ownerId, resource, change, generation, now);
            }

            state.Generation = generation;

            if (cursor is not null)
            {
                state.Cursor = cursor;
            }

            state.UpdatedAt = now;

            return Task.CompletedTask;
        }
    }

    /// <inheritdoc />
    public Task<string> BeginFullSyncAsync(
        Guid ownerId,
        SyncResource resource,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var generation = NewGeneration();

            if (!_states.TryGetValue((ownerId, resource), out var state))
            {
                // Текущие курсор и поколение пусты: строк ещё нет, а полная синхронизация
                // только начинает наполнять их.
                _states[(ownerId, resource)] = new State
                {
                    FullGeneration = generation,
                    FullCursor = null,
                    UpdatedAt = _timeProvider.GetUtcNow(),
                };
            }
            else
            {
                state.FullGeneration = generation;
                state.FullCursor = null;
                state.UpdatedAt = _timeProvider.GetUtcNow();
            }

            return Task.FromResult(generation);
        }
    }

    /// <inheritdoc />
    public Task ApplyFullPageAsync(
        Guid ownerId,
        SyncResource resource,
        string generation,
        string? nextCursor,
        IReadOnlyList<SyncEntityChange> changes,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(generation);
        ArgumentNullException.ThrowIfNull(changes);
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_states.TryGetValue((ownerId, resource), out var state)
                || !string.Equals(state.FullGeneration, generation, StringComparison.Ordinal))
            {
                throw new SyncStorageException(
                    "Поколение полной синхронизации не совпадает: страница не записана.");
            }

            var now = _timeProvider.GetUtcNow();

            foreach (var change in changes)
            {
                Upsert(ownerId, resource, change, generation, now);
            }

            state.FullCursor = nextCursor;
            state.UpdatedAt = now;

            return Task.CompletedTask;
        }
    }

    /// <inheritdoc />
    public Task CompleteFullSyncAsync(
        Guid ownerId,
        SyncResource resource,
        string generation,
        string? cursor,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(generation);
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_states.TryGetValue((ownerId, resource), out var state)
                || !string.Equals(state.FullGeneration, generation, StringComparison.Ordinal))
            {
                throw new SyncStorageException(
                    "Поколение полной синхронизации не совпадает: завершение отклонено.");
            }

            foreach (var key in _entities
                .Where(pair => pair.Key.OwnerId == ownerId
                    && pair.Key.Resource == resource
                    && !string.Equals(pair.Value.Generation, generation, StringComparison.Ordinal))
                .Select(pair => pair.Key)
                .ToList())
            {
                _entities.Remove(key);
            }

            state.Generation = generation;
            state.Cursor = cursor;
            state.FullGeneration = null;
            state.FullCursor = null;
            state.UpdatedAt = _timeProvider.GetUtcNow();

            return Task.CompletedTask;
        }
    }

    /// <inheritdoc />
    public Task ClearOwnerAsync(Guid ownerId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            foreach (var key in _states.Keys.Where(key => key.OwnerId == ownerId).ToList())
            {
                _states.Remove(key);
            }

            foreach (var key in _entities.Keys.Where(key => key.OwnerId == ownerId).ToList())
            {
                _entities.Remove(key);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Вставляет или заменяет строку сущности в её поколении.
    /// </summary>
    private void Upsert(
        Guid ownerId,
        SyncResource resource,
        SyncEntityChange change,
        string generation,
        DateTimeOffset now)
    {
        _entities[(ownerId, resource, change.Id)] = new Entity
        {
            UpdatedAt = change.UpdatedAt,
            DeletedAt = change.DeletedAt,
            IsDeleted = change.IsDeleted,
            PayloadJson = change.IsDeleted ? null : change.PayloadJson,
            Generation = generation,
            StoredAt = now,
        };
    }

    /// <summary>
    /// Новое поколение в том же текстовом виде, что и у файлового хранилища.
    /// </summary>
    private static string NewGeneration() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// Состояние синхронизации владельца и ресурса.
    /// </summary>
    private sealed class State
    {
        public string? Cursor { get; set; }

        public string? Generation { get; set; }

        public string? FullGeneration { get; set; }

        public string? FullCursor { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }
    }

    /// <summary>
    /// Строка канонического слоя; поля повторяют колонки <c>sync_entity</c>.
    /// </summary>
    private sealed class Entity
    {
        public DateTimeOffset? UpdatedAt { get; init; }

        public DateTimeOffset? DeletedAt { get; init; }

        public bool IsDeleted { get; init; }

        public string? PayloadJson { get; init; }

        public string Generation { get; init; } = string.Empty;

        public DateTimeOffset StoredAt { get; init; }
    }
}
