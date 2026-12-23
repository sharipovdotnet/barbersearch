using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using Microsoft.Extensions.Logging;

namespace BarberSearch.Mobile.Services;

/// <summary>
/// Единый адаптер локальной диагностики: офлайн-события, синхронизация и локальные данные.
/// </summary>
/// <remarks>
/// <para>
/// Core не ссылается на <c>Microsoft.Extensions.Logging</c>: движки и хранилища формируют
/// обезличенные записи, а приложение пишет их своим журналом и обновляет
/// <see cref="OfflineMetrics"/>. Один экземпляр обслуживает <see cref="IOfflineDiagnostics"/>,
/// <see cref="ISyncDiagnostics"/> и <see cref="ILocalDataLog"/>, поэтому все три канала видят
/// одни и те же правила приватности.
/// </para>
/// <para>
/// В журнал попадают только разрешённые поля: область/событие, исход, вид операции,
/// количество, длительность, размер, HTTP-статус и публичный код ошибки. Payload, имена,
/// телефоны, email, тексты, токены, ключи идемпотентности, URL, владелец и идентификаторы
/// операций не передаются. Сбой журнала или счётчиков не должен ломать работу приложения.
/// </para>
/// </remarks>
public sealed partial class MauiOfflineDiagnostics : IOfflineDiagnostics, ISyncDiagnostics, ILocalDataLog
{
    private readonly ILogger _offlineLogger;
    private readonly ILogger _syncLogger;
    private readonly ILogger _localDataLogger;
    private readonly OfflineMetrics _metrics;

    /// <summary>
    /// Создаёт адаптер поверх фабрики логгеров и локальных счётчиков.
    /// </summary>
    /// <param name="loggerFactory">Фабрика логгеров приложения.</param>
    /// <param name="metrics">Локальные счётчики без пользовательских данных.</param>
    public MauiOfflineDiagnostics(ILoggerFactory loggerFactory, OfflineMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(metrics);

        _offlineLogger = loggerFactory.CreateLogger("BarberSearch.Diagnostics");
        _syncLogger = loggerFactory.CreateLogger("BarberSearch.Sync");
        _localDataLogger = loggerFactory.CreateLogger("BarberSearch.LocalData");
        _metrics = metrics;
    }

    /// <inheritdoc />
    public void Record(OfflineDiagnostic diagnostic)
    {
        if (diagnostic is null)
        {
            return;
        }

        try
        {
            _metrics.Record(diagnostic);

            LogOffline(
                _offlineLogger,
                diagnostic.Area,
                diagnostic.Event,
                diagnostic.Outcome,
                diagnostic.OperationKind,
                diagnostic.Count,
                diagnostic.DurationMs,
                diagnostic.Bytes,
                diagnostic.HttpStatus,
                diagnostic.ErrorCode);
        }
        catch (Exception)
        {
            // Журнал и счётчики — вспомогательный канал: их сбой не ломает приложение.
        }
    }

    /// <inheritdoc />
    public void Record(SyncDiagnostic diagnostic)
    {
        if (diagnostic is null)
        {
            return;
        }

        try
        {
            if (TryMapSync(diagnostic) is { } mapped)
            {
                _metrics.Record(mapped);
            }

            LogSync(
                _syncLogger,
                diagnostic.Event,
                diagnostic.Resource,
                diagnostic.OperationKind,
                diagnostic.Outcome,
                diagnostic.HttpStatus,
                diagnostic.ErrorCode,
                diagnostic.Count);
        }
        catch (Exception)
        {
            // Журнал и счётчики — вспомогательный канал: их сбой не ломает синхронизацию.
        }
    }

    /// <inheritdoc />
    public void Record(LocalDataLogEntry entry)
    {
        if (entry is null)
        {
            return;
        }

        try
        {
            LogLocalData(
                _localDataLogger,
                entry.Event,
                entry.State,
                entry.Outcome,
                entry.DurationMs,
                entry.Bytes);
        }
        catch (Exception)
        {
            // Журнал и счётчики не влияют на открытие локальных данных.
        }
    }

    /// <summary>
    /// Переводит событие этапа 3 в агрегат delta для локальных счётчиков.
    /// </summary>
    /// <param name="diagnostic">Событие синхронизации.</param>
    /// <returns>Разрешённое событие delta или <c>null</c>.</returns>
    private static OfflineDiagnostic? TryMapSync(SyncDiagnostic diagnostic)
    {
        if (!string.Equals(diagnostic.Event, "sync.pull", StringComparison.Ordinal))
        {
            return null;
        }

        return new OfflineDiagnostic(
            OfflineDiagnosticArea.Delta,
            "Delta.Run",
            Outcome: diagnostic.Outcome,
            OperationKind: diagnostic.OperationKind,
            Count: diagnostic.Count,
            HttpStatus: diagnostic.HttpStatus,
            ErrorCode: diagnostic.ErrorCode);
    }

    /// <summary>
    /// Пишет разрешённые поля офлайн-события.
    /// </summary>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "offline area={Area} event={EventName} outcome={Outcome} kind={OperationKind} count={Count} durationMs={DurationMs} bytes={Bytes} httpStatus={HttpStatus} errorCode={ErrorCode}")]
    private static partial void LogOffline(
        ILogger logger,
        OfflineDiagnosticArea area,
        string eventName,
        string? outcome,
        OutboxOperationKind? operationKind,
        int? count,
        long? durationMs,
        long? bytes,
        int? httpStatus,
        string? errorCode);

    /// <summary>
    /// Пишет разрешённые поля события синхронизации без идентификатора операции.
    /// </summary>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "sync event={EventName} resource={Resource} kind={OperationKind} outcome={Outcome} httpStatus={HttpStatus} errorCode={ErrorCode} count={Count}")]
    private static partial void LogSync(
        ILogger logger,
        string eventName,
        SyncResource? resource,
        OutboxOperationKind? operationKind,
        string? outcome,
        int? httpStatus,
        string? errorCode,
        int? count);

    /// <summary>
    /// Пишет разрешённые поля события локальных данных.
    /// </summary>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "local-data event={EventName} state={State} outcome={Outcome} durationMs={DurationMs} bytes={Bytes}")]
    private static partial void LogLocalData(
        ILogger logger,
        LocalDataLogEvent eventName,
        LocalDataState? state,
        string? outcome,
        long? durationMs,
        long? bytes);
}
