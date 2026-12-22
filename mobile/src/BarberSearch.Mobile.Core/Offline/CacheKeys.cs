namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Имена ключей локального кэша.
/// </summary>
/// <remarks>
/// Один ресурс — один ключ на всех экранах: иначе два экрана, читающие один и тот же ответ
/// API, не увидели бы кэш друг друга. Публичные данные строятся через <see cref="Public"/>,
/// данные текущего пользователя — через <see cref="User"/>. Идентификатор пользователя в ключ
/// не входит намеренно: пользовательское пространство принадлежит текущей сессии и целиком
/// стирается при её завершении.
/// </remarks>
public static class CacheKeys
{
    /// <summary>
    /// Префикс данных, общих для всех пользователей устройства.
    /// </summary>
    public const string PublicPrefix = "public:";

    /// <summary>
    /// Префикс данных текущей сессии.
    /// </summary>
    public const string UserPrefix = "user:";

    /// <summary>
    /// Ключ публичного ресурса.
    /// </summary>
    /// <param name="resource">Имя ресурса без префикса.</param>
    /// <returns>Ключ с префиксом <see cref="PublicPrefix"/>.</returns>
    public static string Public(string resource) => PublicPrefix + resource;

    /// <summary>
    /// Ключ ресурса текущего пользователя.
    /// </summary>
    /// <param name="resource">Имя ресурса без префикса.</param>
    /// <returns>Ключ с префиксом <see cref="UserPrefix"/>.</returns>
    public static string User(string resource) => UserPrefix + resource;

    /// <summary>
    /// Справочник специализаций — общий для поиска и кабинета мастера.
    /// </summary>
    public const string Specializations = "catalog:specializations";

    /// <summary>
    /// Справочник услуг — общий для поиска и кабинета мастера.
    /// </summary>
    public const string HairServices = "catalog:hair-services";

    /// <summary>
    /// Ответ <c>GET api/auth/me</c>.
    /// </summary>
    public const string AuthMe = "auth-me";

    /// <summary>
    /// Ответ <c>GET api/users/me</c>.
    /// </summary>
    public const string Me = "me";

    /// <summary>
    /// Список избранных мастеров.
    /// </summary>
    public const string Favorites = "favorites";

    /// <summary>
    /// Сводка администрирования для бейджа и хаба.
    /// </summary>
    public const string AdminSummary = "admin-summary";

    /// <summary>
    /// Заявка текущего пользователя на роль мастера.
    /// </summary>
    public const string BarberRequestMine = "barber-request";

    /// <summary>
    /// Счётчик непрочитанных сообщений поддержки.
    /// </summary>
    public const string SupportUnread = "support-unread";

    /// <summary>
    /// Счётчик непрочитанных уведомлений мастера.
    /// </summary>
    public const string BarberNotificationsUnread = "barber-notifications-unread";

    /// <summary>
    /// Имя ресурса публичной карточки мастера.
    /// </summary>
    /// <param name="barberProfileId">Идентификатор карточки мастера.</param>
    /// <returns>Имя ресурса без префикса.</returns>
    public static string BarberProfile(Guid barberProfileId) => $"barber:{barberProfileId:D}";

    /// <summary>
    /// Имя ресурса сохранённой первой страницы отзывов мастера.
    /// </summary>
    /// <param name="barberProfileId">Идентификатор карточки мастера.</param>
    /// <returns>Имя ресурса без префикса.</returns>
    public static string BarberReviews(Guid barberProfileId) => $"barber:{barberProfileId:D}:reviews";
}
