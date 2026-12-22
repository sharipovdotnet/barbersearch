using BarberSearch.Mobile.Core.Auth;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Стирает пользовательское пространство локального кэша при завершении сессии.
/// </summary>
/// <remarks>
/// Публичные записи остаются: справочники и карточки мастеров не принадлежат пользователю и
/// пригодны следующему входу. Приватность обеспечивается префиксом <c>user:</c> и отсутствием
/// идентификатора пользователя в ключе — после очистки кэш прошлого сеанса недостижим.
/// </remarks>
public sealed class SessionCacheCleaner : ISessionDataCleaner
{
    private readonly ILocalCache _cache;

    /// <summary>
    /// Создаёт очиститель поверх локального кэша.
    /// </summary>
    /// <param name="cache">Хранилище, из которого удаляются пользовательские записи.</param>
    public SessionCacheCleaner(ILocalCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);

        _cache = cache;
    }

    /// <inheritdoc />
    public Task ClearAsync(CancellationToken cancellationToken = default) =>
        _cache.ClearUserDataAsync(cancellationToken);
}
