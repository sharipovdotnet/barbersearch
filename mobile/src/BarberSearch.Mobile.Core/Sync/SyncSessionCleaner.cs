using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Удаляет канонический слой текущего владельца при явном выходе.
/// </summary>
/// <remarks>
/// <para>
/// Владелец берётся из <see cref="IOutboxOwnerProvider"/>: тот же источник, что у очереди,
/// чтобы очистка не разошлась с владельцем строк. Без сессии или владельца метод ничего
/// не делает — очищать нечего, а при истечении сессии (<c>401</c>) данные обязаны
/// сохраниться.
/// </para>
/// <para>
/// Сбой очистки не бросается наружу: выход важнее, а строки остаются привязаны к
/// владельцу и чужому аккаунту не видны. Для журнала без PII передаётся только событие
/// <c>sync.session.clear</c>, исход <c>failed</c> и код <c>sync.clear.failed</c>;
/// текст исключения не попадает в событие.
/// </para>
/// </remarks>
public sealed class SyncSessionCleaner : ISyncSessionCleaner
{
    /// <summary>Имя события сбоя очистки в журнале.</summary>
    public const string FailureEvent = "sync.session.clear";

    /// <summary>Исход сбоя очистки в журнале.</summary>
    public const string FailureOutcome = "failed";

    /// <summary>Код сбоя очистки без пользовательских данных.</summary>
    public const string FailureCode = "sync.clear.failed";

    private readonly ISyncStore _store;
    private readonly IOutboxOwnerProvider _ownerProvider;
    private readonly ISyncDiagnostics? _diagnostics;

    /// <summary>
    /// Создаёт очиститель поверх хранилища синхронизации.
    /// </summary>
    /// <param name="store">Хранилище, из которого удаляются строки владельца.</param>
    /// <param name="ownerProvider">Источник текущего владельца.</param>
    /// <param name="diagnostics">Журнал без PII; необязателен.</param>
    public SyncSessionCleaner(
        ISyncStore store,
        IOutboxOwnerProvider ownerProvider,
        ISyncDiagnostics? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(ownerProvider);

        _store = store;
        _ownerProvider = ownerProvider;
        _diagnostics = diagnostics;
    }

    /// <inheritdoc />
    public async Task ClearCurrentOwnerAsync(CancellationToken ct = default)
    {
        Guid? ownerId;

        try
        {
            ownerId = await _ownerProvider.GetOwnerIdAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Владелец не определён: очищать нечего, но выход не должен из-за этого падать.
            RecordFailure();
            return;
        }

        if (ownerId is null || ownerId == Guid.Empty)
        {
            return;
        }

        try
        {
            await _store.ClearOwnerAsync(ownerId.Value, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Сбой очистки не отменяет выход: строки остаются за своим владельцем.
            RecordFailure();
        }
    }

    /// <summary>
    /// Пишет обезличенный код сбоя, не пропуская наружу ошибку самого журнала.
    /// </summary>
    private void RecordFailure()
    {
        if (_diagnostics is null)
        {
            return;
        }

        try
        {
            _diagnostics.Record(new SyncDiagnostic(
                FailureEvent,
                Outcome: FailureOutcome,
                ErrorCode: FailureCode));
        }
        catch (Exception)
        {
            // Журнал — вспомогательный канал; его сбой не должен мешать выходу.
        }
    }
}
