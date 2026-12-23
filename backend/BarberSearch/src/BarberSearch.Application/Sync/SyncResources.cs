namespace BarberSearch.Application.Sync;

/// <summary>
/// Имена ресурсов delta-синхронизации. Они же входят в курсор и в имя ресурса снимка.
/// </summary>
/// <remarks>
/// Список ограничен пользовательскими данными: публичные каталоги, кабинет мастера и
/// админка в delta не входят и читаются существующими онлайн-эндпоинтами.
/// </remarks>
public static class SyncResources
{
    /// <summary>Брони пользователя — все статусы.</summary>
    public const string Bookings = "bookings";

    /// <summary>Избранное пользователя: живые строки и tombstone-удаления.</summary>
    public const string Favorites = "favorites";

    /// <summary>Свои отзывы пользователя: живые строки и tombstone-удаления.</summary>
    public const string Reviews = "reviews";

    /// <summary>Профиль текущего пользователя — не больше одной строки.</summary>
    public const string Profile = "profile";

    /// <summary>Обращения пользователя в поддержку с лентой сообщений.</summary>
    public const string Support = "support";

    /// <summary>Ресурсы, которым разрешены tombstone; остальные удалений пользователем не имеют.</summary>
    public static class Tombstoned
    {
        /// <summary>Избранное: <c>entity_id</c> — профиль барбера.</summary>
        public const string Favorites = SyncResources.Favorites;

        /// <summary>Отзывы: <c>entity_id</c> — отзыв.</summary>
        public const string Reviews = SyncResources.Reviews;
    }

    /// <summary>
    /// Известно ли имя ресурса и разрешены ли ему tombstone.
    /// </summary>
    /// <param name="resource">Имя ресурса из курсора или хранилища.</param>
    public static bool SupportsTombstones(string resource)
        => string.Equals(resource, Tombstoned.Favorites, StringComparison.Ordinal)
           || string.Equals(resource, Tombstoned.Reviews, StringComparison.Ordinal);
}
