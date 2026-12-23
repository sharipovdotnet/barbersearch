namespace BarberSearch.Infrastructure.Postgresql.Sync;

/// <summary>
/// Tombstone-удаление пользовательской сущности для delta-синхронизации.
/// </summary>
/// <remarks>
/// <para>
/// Таблица принадлежит инфраструктуре, а не домену: удаление отзыва и избранного остаётся
/// жёстким, доменные сущности не получают <c>deleted_at</c>. Строка нужна только чтобы
/// клиент с прежним курсором узнал об удалении и убрал сущность из локального слоя.
/// </para>
/// <para>
/// Ключ <c>(user_id, resource, entity_id)</c> — одна строка на сущность: повторное удаление
/// обновляет <c>deleted_at</c>, повторное добавление избранного удаляет tombstone
/// (обработчик в той же транзакции, что и сохранение). Для <c>favorites</c>
/// <see cref="EntityId"/> — профиль барбера, для <c>reviews</c> — отзыв.
/// </para>
/// </remarks>
public sealed class SyncTombstone
{
    /// <summary>Владелец ресурса.</summary>
    public Guid UserId { get; private set; }

    /// <summary>Имя ресурса: <c>favorites</c> или <c>reviews</c>.</summary>
    public string Resource { get; private set; } = null!;

    /// <summary>Идентификатор удалённой сущности.</summary>
    public Guid EntityId { get; private set; }

    /// <summary>Момент удаления в UTC — часы <c>TimeProvider</c> Application.</summary>
    public DateTimeOffset DeletedAt { get; private set; }

    private SyncTombstone()
    {
    }

    /// <summary>
    /// Создаёт tombstone-строку.
    /// </summary>
    /// <param name="userId">Владелец ресурса.</param>
    /// <param name="resource">Имя ресурса: <c>favorites</c> или <c>reviews</c>.</param>
    /// <param name="entityId">Идентификатор удалённой сущности.</param>
    /// <param name="deletedAt">Момент удаления в UTC.</param>
    public static SyncTombstone Create(
        Guid userId,
        string resource,
        Guid entityId,
        DateTimeOffset deletedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);

        return new SyncTombstone
        {
            UserId = userId,
            Resource = resource,
            EntityId = entityId,
            DeletedAt = deletedAt.ToUniversalTime()
        };
    }
}
