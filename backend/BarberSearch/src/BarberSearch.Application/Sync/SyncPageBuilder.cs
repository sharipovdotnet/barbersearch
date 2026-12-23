using BarberSearch.Contracts.Sync;

namespace BarberSearch.Application.Sync;

/// <summary>
/// Собирает публичную страницу delta из результата репозитория: отрезает лишнюю строку
/// <c>limit + 1</c>, взводит <c>HasMore</c> и кодирует курсор после последней строки.
/// </summary>
/// <remarks>
/// Курсор при <c>HasMore = false</c> и непустой странице остаётся: клиент сохраняет его
/// как позицию продолжения. Пустая страница курсора не выдаёт — иначе клиент сохранил бы
/// «вечный» курсор вместо повторной полной проверки пустого ресурса.
/// </remarks>
public static class SyncPageBuilder
{
    /// <summary>
    /// Строит страницу. <paramref name="page"/> может содержать <c>limit + 1</c> строку.
    /// </summary>
    /// <param name="page">Результат чтения репозитория.</param>
    /// <param name="limit">Запрошенный размер страницы.</param>
    /// <param name="epoch">Текущая эпоха синхронизации.</param>
    /// <param name="userId">Владелец ресурса.</param>
    /// <param name="resource">Имя ресурса delta.</param>
    public static SyncPageResponse<T> Build<T>(
        SyncPage<T> page,
        int limit,
        int epoch,
        Guid userId,
        string resource) where T : class
    {
        ArgumentNullException.ThrowIfNull(page);

        var hasMore = page.Items.Count > limit;
        var items = hasMore
            ? page.Items.Take(limit).ToList()
            : page.Items.ToList();

        var changes = items
            .Select(item => item.IsDeleted
                ? new SyncChangeResponse<T>(item.Id, null, item.At, null)
                : new SyncChangeResponse<T>(item.Id, item.At, null, item.Data))
            .ToList();

        var nextCursor = items.Count > 0
            ? SyncCursorCodec.Encode(epoch, userId, resource, items[^1].At, items[^1].Id)
            : null;

        return new SyncPageResponse<T>(changes, nextCursor, hasMore);
    }
}
