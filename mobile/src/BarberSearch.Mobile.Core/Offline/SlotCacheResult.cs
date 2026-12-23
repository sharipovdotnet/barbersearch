using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Свежесть сетки слотов, которую получил экран.
/// </summary>
public enum SlotCacheFreshness
{
    /// <summary>Свежий ответ сервера, только что полученный онлайн.</summary>
    Fresh,

    /// <summary>Сохранённый ответ не старше 10 минут: им можно пользоваться без пометки.</summary>
    CachedFresh,

    /// <summary>Сохранённый ответ старше 10 минут, но не старше 24 часов: только с предупреждением.</summary>
    CachedStale,

    /// <summary>Слотов нет: ни сети, ни подходящего кэша либо срок истёк.</summary>
    Unavailable,
}

/// <summary>
/// Результат чтения сетки слотов с указанием её свежести.
/// </summary>
/// <param name="Response">Сетка слотов; для <see cref="SlotCacheFreshness.Unavailable"/> равен <c>null</c>.</param>
/// <param name="Freshness">Откуда взята сетка и можно ли ей верить.</param>
/// <param name="SavedAt">Момент сохранения кэша; для свежего онлайн-ответа равен <c>null</c>.</param>
public sealed record SlotCacheResult(
    BarberSlotsResponse? Response,
    SlotCacheFreshness Freshness,
    DateTimeOffset? SavedAt);
