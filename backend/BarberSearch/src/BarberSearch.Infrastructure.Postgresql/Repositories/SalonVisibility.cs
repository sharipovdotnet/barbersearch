using BarberSearch.Domain.Salons;

namespace BarberSearch.Infrastructure.Postgresql.Repositories;

/// <summary>
/// Публичная видимость салона: одно правило для витрины, карточки и избранного.
/// </summary>
/// <remarks>
/// Салон участвует в публичных чтениях, только когда он включён
/// (<see cref="Salon.IsActive"/>) и одобрен администратором
/// (<see cref="Salon.ModerationStatus"/> = <see cref="SalonModerationStatus.Active"/>).
/// Выключенный или ожидающий проверки салон не показывается, даже если связь «барбер × салон»
/// осталась.
/// </remarks>
internal static class SalonVisibility
{
    /// <summary>
    /// Оставляет в наборе только публично видимые салоны.
    /// </summary>
    /// <param name="salons">Исходный набор салонов.</param>
    internal static IQueryable<Salon> WherePublic(IQueryable<Salon> salons)
    {
        ArgumentNullException.ThrowIfNull(salons);

        return salons.Where(salon =>
            salon.IsActive && salon.ModerationStatus == SalonModerationStatus.Active);
    }
}
