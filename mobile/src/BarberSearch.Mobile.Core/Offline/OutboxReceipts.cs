namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Сервис квитанций: владелец из сессии и best-effort-ошибки хранилища.
/// </summary>
/// <remarks>
/// Регистрируется singleton: квитанции одного владельца читаются из одного хранилища и не
/// должны зависеть от экрана. Отмена вызывающего выходит наружу, остальные сбои — нет:
/// результат брони не должен ронять список «Записи».
/// </remarks>
public sealed class OutboxReceipts : IOutboxReceipts
{
    private readonly IOutboxStore _store;
    private readonly IOutboxOwnerProvider _ownerProvider;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Создаёт сервис квитанций.
    /// </summary>
    /// <param name="store">Хранилище очереди и квитанций.</param>
    /// <param name="ownerProvider">Определение владельца по сессии.</param>
    /// <param name="timeProvider">Часы для отметки просмотра.</param>
    public OutboxReceipts(
        IOutboxStore store,
        IOutboxOwnerProvider ownerProvider,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(ownerProvider);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _store = store;
        _ownerProvider = ownerProvider;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxReceipt>> GetUnseenAsync(
        CancellationToken cancellationToken = default)
    {
        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            return [];
        }

        try
        {
            var receipts = await _store
                .GetReceiptsAsync(ownerId.Value, cancellationToken)
                .ConfigureAwait(false);

            return receipts
                .Where(receipt => receipt.SeenAt is null && IsBookingKind(receipt.Kind))
                .ToList();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Квитанции — вспомогательный результат: недоступная база не должна ронять экран.
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<bool> MarkSeenAsync(
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            return false;
        }

        try
        {
            return await _store
                .MarkReceiptSeenAsync(
                    ownerId.Value,
                    operationId,
                    _timeProvider.GetUtcNow(),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default)
    {
        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            return 0;
        }

        try
        {
            return await _store
                .ClearReceiptsAsync(ownerId.Value, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>
    /// Квитанции создают только виды брони.
    /// </summary>
    private static bool IsBookingKind(OutboxOperationKind kind) =>
        kind is OutboxOperationKind.CreateBooking or OutboxOperationKind.RescheduleBooking;

    /// <summary>
    /// Определяет владельца; сбой определения — отсутствие владельца.
    /// </summary>
    private async Task<Guid?> TryGetOwnerAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _ownerProvider.GetOwnerIdAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
