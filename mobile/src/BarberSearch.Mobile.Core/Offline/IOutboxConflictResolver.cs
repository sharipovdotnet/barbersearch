namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Решение человека по конфликту очереди: повторить своё или изменить и повторить.
/// </summary>
/// <remarks>
/// <para>
/// Отдельный интерфейс, а не расширение <see cref="IOutbox"/>: экраны этапа 2 и их
/// многочисленные фейки не должны меняться из-за конфликтов. «Оставить серверное» остаётся
/// обычным <see cref="IOutbox.DeleteAsync"/>: операция удаляется, экран перечитывает серверное.
/// </para>
/// <para>
/// Оба метода возвращают <c>false</c> при отсутствии строки, неверном статусе, неподходящем
/// виде операции или сбое хранилища и не бросают исключений, кроме отмены вызывающего.
/// </para>
/// </remarks>
public interface IOutboxConflictResolver
{
    /// <summary>
    /// Повторяет операцию с серверной версией из снимка конфликта.
    /// </summary>
    /// <param name="operationId">Идентификатор операции в статусе <c>Conflict</c>.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если операция возвращена в <c>Pending</c>.</returns>
    Task<bool> RetryMineAsync(Guid operationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Заменяет payload операции и повторяет её с серверной версией из конфликта.
    /// </summary>
    /// <param name="operationId">Идентификатор операции в статусе <c>Conflict</c>.</param>
    /// <param name="payloadJson">
    /// Полный payload того же вида, собранный экраном через <see cref="OutboxOperations"/>.
    /// </param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если операция возвращена в <c>Pending</c>.</returns>
    Task<bool> EditAndRetryAsync(
        Guid operationId,
        string payloadJson,
        CancellationToken cancellationToken = default);
}
