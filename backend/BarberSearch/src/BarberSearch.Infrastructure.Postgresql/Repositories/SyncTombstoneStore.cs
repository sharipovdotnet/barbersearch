using BarberSearch.Application.Sync;
using BarberSearch.Infrastructure.Postgresql.Sync;
using Microsoft.EntityFrameworkCore;

namespace BarberSearch.Infrastructure.Postgresql.Repositories;

/// <summary>
/// Реализация <see cref="ISyncTombstones"/> поверх <c>sync_tombstones</c>.
/// </summary>
/// <remarks>
/// <see cref="StageDeletionAsync"/> заменяет прежнюю строку с тем же ключом и добавляет
/// новую в контекст: её сохранит ближайший <c>SaveChanges</c> обработчика в той же
/// транзакции <c>IUnitOfWork</c>. <see cref="RemoveDeletionAsync"/> удаляет строку сразу —
/// это часть транзакции повторного добавления избранного.
/// </remarks>
public sealed class SyncTombstoneStore : ISyncTombstones
{
    private readonly ApplicationDbContext _context;

    public SyncTombstoneStore(ApplicationDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;
    }

    /// <inheritdoc />
    public async Task StageDeletionAsync(
        Guid userId,
        string resource,
        Guid entityId,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken = default)
    {
        await _context.SyncTombstones
            .Where(tombstone =>
                tombstone.UserId == userId
                && tombstone.Resource == resource
                && tombstone.EntityId == entityId)
            .ExecuteDeleteAsync(cancellationToken);

        await _context.SyncTombstones.AddAsync(
            SyncTombstone.Create(userId, resource, entityId, deletedAt),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task RemoveDeletionAsync(
        Guid userId,
        string resource,
        Guid entityId,
        CancellationToken cancellationToken = default)
        => _context.SyncTombstones
            .Where(tombstone =>
                tombstone.UserId == userId
                && tombstone.Resource == resource
                && tombstone.EntityId == entityId)
            .ExecuteDeleteAsync(cancellationToken);

    /// <inheritdoc />
    public Task<int> DeleteOlderThanAsync(
        DateTimeOffset cutoff,
        CancellationToken cancellationToken = default)
        => _context.SyncTombstones
            .Where(tombstone => tombstone.DeletedAt < cutoff)
            .ExecuteDeleteAsync(cancellationToken);
}
