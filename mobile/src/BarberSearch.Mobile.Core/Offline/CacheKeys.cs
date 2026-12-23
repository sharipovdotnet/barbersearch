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

    /// <summary>
    /// Префикс ресурсов кэша слотов создания записи.
    /// </summary>
    /// <remarks>
    /// Ключ хранится как публичный (<see cref="Public"/>): слоты не принадлежат пользователю
    /// и переживают выход. Префикс используется очисткой записей старше суток.
    /// </remarks>
    public const string BarberSlotsResourcePrefix = "slots:";

    /// <summary>
    /// Префикс ресурсов кэша слотов переноса записи.
    /// </summary>
    /// <remarks>
    /// Ключ хранится как пользовательский (<see cref="User"/>): при завершении сессии он
    /// очищается существующим <c>ISessionDataCleaner</c>. Префикс используется очисткой
    /// записей старше суток.
    /// </remarks>
    public const string RescheduleSlotsResourcePrefix = "reschedule-slots:";

    /// <summary>
    /// Имя ресурса сетки слотов мастера на дату.
    /// </summary>
    /// <param name="barberProfileId">Идентификатор профиля мастера.</param>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="hairServiceId">Идентификатор услуги справочника либо <c>null</c> — «любая».</param>
    /// <param name="date">Локальная дата салона.</param>
    /// <returns>Имя ресурса без префикса.</returns>
    public static string BarberSlots(
        Guid barberProfileId,
        Guid salonId,
        Guid? hairServiceId,
        DateOnly date) =>
        $"{BarberSlotsResourcePrefix}{barberProfileId:N}:{salonId:N}:{(hairServiceId is { } service ? service.ToString("N", System.Globalization.CultureInfo.InvariantCulture) : "any")}:{date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>
    /// Имя ресурса сетки слотов переноса записи на дату.
    /// </summary>
    /// <param name="bookingId">Идентификатор брони.</param>
    /// <param name="date">Локальная дата салона.</param>
    /// <returns>Имя ресурса без префикса.</returns>
    public static string RescheduleSlots(Guid bookingId, DateOnly date) =>
        $"{RescheduleSlotsResourcePrefix}{bookingId:N}:{date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}";
}
