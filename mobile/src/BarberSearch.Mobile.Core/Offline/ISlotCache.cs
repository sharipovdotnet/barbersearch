namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Короткий кэш слотов создания и переноса брони с явной свежестью.
/// </summary>
/// <remarks>
/// <para>
/// Онлайн-ответ всегда важнее кэша. Терминальные ошибки сервера (<c>400/401/403/404</c> и
/// прочие не-повторяемые) пробрасываются, а сохранённая сетка подменяет только отсутствие
/// сети и повторяемые сбои. Свежие слоты живут 10 минут, устаревшие — до 24 часов; после
/// этого сетка не предлагается даже с предупреждением.
/// </para>
/// <para>
/// Ошибки хранилища превращаются в <see cref="SlotCacheFreshness.Unavailable"/> и не роняют
/// экран. Сервер в любом случае проверяет слот и цену при фактической отправке брони.
/// </para>
/// </remarks>
public interface ISlotCache
{
    /// <summary>
    /// Читает слоты мастера на дату с откатом на кэш при отсутствии сети или повторяемом сбое.
    /// </summary>
    /// <param name="barberProfileId">Идентификатор профиля мастера.</param>
    /// <param name="slotDate">Локальная дата салона.</param>
    /// <param name="hairServiceId">Услуга справочника либо <c>null</c> — «любая».</param>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Сетка слотов и её свежесть.</returns>
    Task<SlotCacheResult> GetBarberSlotsAsync(
        Guid barberProfileId,
        DateOnly slotDate,
        Guid? hairServiceId,
        Guid salonId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает слоты переноса записи на дату с откатом на кэш.
    /// </summary>
    /// <param name="bookingId">Идентификатор переносимой записи.</param>
    /// <param name="slotDate">Локальная дата салона.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Сетка слотов и её свежесть.</returns>
    Task<SlotCacheResult> GetRescheduleSlotsAsync(
        Guid bookingId,
        DateOnly slotDate,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет из кэша слоты мастера на конкретный день.
    /// </summary>
    /// <param name="barberProfileId">Идентификатор профиля мастера.</param>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="hairServiceId">Услуга справочника либо <c>null</c>.</param>
    /// <param name="slotDate">Локальная дата салона.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task InvalidateBarberDayAsync(
        Guid barberProfileId,
        Guid salonId,
        Guid? hairServiceId,
        DateOnly slotDate,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет из кэша слоты переноса записи на конкретный день.
    /// </summary>
    /// <param name="bookingId">Идентификатор записи.</param>
    /// <param name="slotDate">Локальная дата салона.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task InvalidateRescheduleAsync(
        Guid bookingId,
        DateOnly slotDate,
        CancellationToken cancellationToken = default);
}
