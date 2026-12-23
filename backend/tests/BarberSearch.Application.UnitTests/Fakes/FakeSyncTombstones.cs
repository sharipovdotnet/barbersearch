using BarberSearch.Application.Sync;

namespace BarberSearch.Application.UnitTests.Fakes;

/// <summary>
/// In-memory <see cref="ISyncTombstones"/> для тестов обработчиков: хранит записанные
/// tombstone и умеет откатывать их вместе с фейковой транзакцией.
/// </summary>
public sealed class FakeSyncTombstones : ISyncTombstones, IFakeTransactionParticipant
{
    private readonly List<TombstoneRow> _rows = [];
    private List<TombstoneRow>? _snapshot;

    /// <summary>Текущие tombstone-строки в порядке записи.</summary>
    public IReadOnlyList<TombstoneRow> Rows => _rows;

    /// <summary>Сколько раз ставилась запись удаления.</summary>
    public int StageCount { get; private set; }

    /// <summary>Сколько раз очищался tombstone.</summary>
    public int RemoveCount { get; private set; }

    public Task StageDeletionAsync(
        Guid userId,
        string resource,
        Guid entityId,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken = default)
    {
        StageCount++;
        _rows.RemoveAll(row =>
            row.UserId == userId && row.Resource == resource && row.EntityId == entityId);
        _rows.Add(new TombstoneRow(userId, resource, entityId, deletedAt));

        return Task.CompletedTask;
    }

    public Task RemoveDeletionAsync(
        Guid userId,
        string resource,
        Guid entityId,
        CancellationToken cancellationToken = default)
    {
        RemoveCount++;
        _rows.RemoveAll(row =>
            row.UserId == userId && row.Resource == resource && row.EntityId == entityId);

        return Task.CompletedTask;
    }

    public Task<int> DeleteOlderThanAsync(
        DateTimeOffset cutoff,
        CancellationToken cancellationToken = default)
    {
        var removed = _rows.RemoveAll(row => row.DeletedAt < cutoff);

        return Task.FromResult(removed);
    }

    public void BeginTransaction() => _snapshot = [.. _rows];

    public void CommitTransaction() => _snapshot = null;

    public void RollbackTransaction()
    {
        if (_snapshot is null)
        {
            return;
        }

        _rows.Clear();
        _rows.AddRange(_snapshot);
        _snapshot = null;
    }

    /// <summary>Одна tombstone-строка.</summary>
    public sealed record TombstoneRow(
        Guid UserId,
        string Resource,
        Guid EntityId,
        DateTimeOffset DeletedAt);
}
