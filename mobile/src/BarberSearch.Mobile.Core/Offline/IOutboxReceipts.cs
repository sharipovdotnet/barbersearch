namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Квитанции подтверждённых броней текущего владельца для экрана «Записи».
/// </summary>
/// <remarks>
/// <para>
/// Отдельный сервис, а не расширение <see cref="IOutbox"/>: экраны этапа 2 и их фейки не
/// должны меняться из-за квитанций, а сама квитанция — это результат уже удалённой строки.
/// Владелец определяется по сессии; без владельца методы возвращают пустой список, <c>false</c>
/// или <c>0</c>. Сбой хранилища не выходит наружу, как у <see cref="IOutbox"/>.
/// </para>
/// <para>
/// Квитанции создают только <see cref="OutboxOperationKind.CreateBooking"/> и
/// <see cref="OutboxOperationKind.RescheduleBooking"/>.
/// </para>
/// </remarks>
public interface IOutboxReceipts
{
    /// <summary>
    /// Читает ещё не показанные квитанции текущего владельца.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Квитанции в порядке подтверждения; пустой список без владельца или при сбое.</returns>
    Task<IReadOnlyList<OutboxReceipt>> GetUnseenAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Отмечает квитанцию показанной.
    /// </summary>
    /// <param name="operationId">Идентификатор операции, которой принадлежит квитанция.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если непрочитанная квитанция найдена и отмечена.</returns>
    Task<bool> MarkSeenAsync(Guid operationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет все квитанции текущего владельца — только для явного выхода.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Сколько квитанций удалено; <c>0</c> без владельца или при сбое.</returns>
    Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default);
}
