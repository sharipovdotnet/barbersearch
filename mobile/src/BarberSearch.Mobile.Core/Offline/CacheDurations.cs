namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Сроки жизни локального кэша по видам данных.
/// </summary>
/// <remarks>
/// TTL проверяет <see cref="IOfflineReader"/>: запись старше срока считается промахом. Сроки
/// разные, потому что разная цена устаревших данных: выдача поиска зависит от времени и
/// меняется быстро, справочники и карточки мастеров — редко, а личные данные без сети всё
/// равно показывать лучше дольше, чем ошибку.
/// </remarks>
public static class CacheDurations
{
    /// <summary>
    /// Выдача поиска мастеров: сутки.
    /// </summary>
    public static readonly TimeSpan SearchResults = TimeSpan.FromHours(24);

    /// <summary>
    /// Справочники специализаций и услуг: неделя.
    /// </summary>
    public static readonly TimeSpan Catalog = TimeSpan.FromDays(7);

    /// <summary>
    /// Публичные карточки мастеров и их отзывы: неделя.
    /// </summary>
    public static readonly TimeSpan PublicCard = TimeSpan.FromDays(7);

    /// <summary>
    /// Личные данные текущего пользователя: месяц.
    /// </summary>
    public static readonly TimeSpan UserData = TimeSpan.FromDays(30);

    /// <summary>
    /// Слоты создания и переноса, которым можно верить без пометки: 10 минут.
    /// </summary>
    /// <remarks>
    /// Слоты меняются быстро: чужую запись могли поставить сразу после чтения. Свежий кэш
    /// всё равно проверяется сервером при отправке брони.
    /// </remarks>
    public static readonly TimeSpan SlotsFresh = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Жёсткий предел возраста слотов: 24 часа.
    /// </summary>
    /// <remarks>
    /// После суток слоты не предлагаются даже с предупреждением: вероятность устаревания
    /// слишком велика, а сервер всё равно проверяет время заново.
    /// </remarks>
    public static readonly TimeSpan SlotsMaxAge = TimeSpan.FromHours(24);
}
