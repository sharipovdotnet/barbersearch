namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Ресурс пользовательских данных, который синхронизируется delta-движком.
/// </summary>
/// <remarks>
/// Набор ровно из пяти ресурсов: публичные каталоги, кабинет мастера и админка в
/// синхронизацию не входят и остаются на кэше чтения или онлайн-запросе. Имена значений
/// (в нижнем регистре) — часть контракта серверного маршрута и схемы <c>offline-sync.db</c>,
/// поэтому переименование значения без миграции сломает сопоставление строк и курсоров.
/// </remarks>
public enum SyncResource
{
    /// <summary>Брони пользователя в любом статусе.</summary>
    Bookings,

    /// <summary>Избранные мастера; удаление приходит tombstone'ом.</summary>
    Favorites,

    /// <summary>Собственные отзывы пользователя; удаление приходит tombstone'ом.</summary>
    Reviews,

    /// <summary>Профиль текущего пользователя — максимум одна строка.</summary>
    Profile,

    /// <summary>Обращения поддержки пользователя с лентой сообщений.</summary>
    Support,
}

/// <summary>
/// Строковые имена ресурсов — для маршрута delta и колонки <c>resource</c>.
/// </summary>
/// <remarks>
/// Отдельный помощник, а не <c>ToString().ToLowerInvariant()</c>: имя ресурса в базе и
/// запросе должно совпадать даже для числового значения перечисления, а явный <c>switch</c>
/// делает новое значение ошибкой компиляции, а не молчаливым несовпадением курсора.
/// </remarks>
public static class SyncResourceNames
{
    /// <summary>
    /// Возвращает имя ресурса для маршрута и хранилища.
    /// </summary>
    /// <param name="resource">Ресурс синхронизации.</param>
    /// <returns><c>bookings</c>, <c>favorites</c>, <c>reviews</c>, <c>profile</c> или <c>support</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Значение не является известным ресурсом.</exception>
    public static string Name(SyncResource resource) => resource switch
    {
        SyncResource.Bookings => "bookings",
        SyncResource.Favorites => "favorites",
        SyncResource.Reviews => "reviews",
        SyncResource.Profile => "profile",
        SyncResource.Support => "support",
        _ => throw new ArgumentOutOfRangeException(
            nameof(resource),
            resource,
            "Неизвестный ресурс синхронизации."),
    };
}
