using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using Microsoft.Extensions.Logging;

namespace BarberSearch.Mobile.Sync;

/// <summary>
/// Тонкий адаптер журнала синхронизации над логгером MAUI.
/// </summary>
/// <remarks>
/// Core не ссылается на <c>Microsoft.Extensions.Logging</c>: движки формируют
/// <see cref="SyncDiagnostic"/> с ограниченным набором полей, а приложение пишет их своим
/// логгером. Адаптер не добавляет к событию ничего своего: ни payload, ни текстов, ни имён,
/// ни телефонов, ни email, ни токенов, ни ключей идемпотентности. Сбой журнала не должен
/// ломать синхронизацию, поэтому <see cref="Record"/> не бросает наружу.
/// </remarks>
public sealed partial class MauiSyncDiagnostics : ISyncDiagnostics
{
    /// <summary>
    /// Категория логгера: по ней события синхронизации отличаются в консоли и logcat.
    /// </summary>
    private const string Category = "BarberSearch.Sync";

    private readonly ILogger _logger;

    /// <summary>
    /// Создаёт адаптер поверх фабрики логгеров приложения.
    /// </summary>
    /// <param name="loggerFactory">Фабрика, из которой берётся логгер категории синхронизации.</param>
    public MauiSyncDiagnostics(ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);

        _logger = loggerFactory.CreateLogger(Category);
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
            LogDiagnostic(
                _logger,
                diagnostic.Event,
                diagnostic.Resource,
                diagnostic.OperationId,
                diagnostic.OperationKind,
                diagnostic.Outcome,
                diagnostic.HttpStatus,
                diagnostic.ErrorCode,
                diagnostic.Count);
        }
        catch (Exception)
        {
            // Журнал — вспомогательный канал: его сбой не должен ломать синхронизацию.
        }
    }

    /// <summary>
    /// Пишет разрешённые поля события через сгенерированный <c>LoggerMessage</c>.
    /// </summary>
    /// <param name="logger">Логгер категории синхронизации.</param>
    /// <param name="eventName">Имя события синхронизации.</param>
    /// <param name="resource">Ресурс синхронизации, если событие к нему относится.</param>
    /// <param name="operationId">Идентификатор операции outbox, если событие о ней.</param>
    /// <param name="operationKind">Вид операции outbox, если событие о ней.</param>
    /// <param name="outcome">Исход события.</param>
    /// <param name="httpStatus">HTTP-статус ответа, если запрос дошёл до сервера.</param>
    /// <param name="errorCode">Публичный или локальный код ошибки.</param>
    /// <param name="count">Количество изменений, ресурсов или операций.</param>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Sync {EventName} resource={Resource} operationId={OperationId} kind={OperationKind} outcome={Outcome} httpStatus={HttpStatus} errorCode={ErrorCode} count={Count}")]
    private static partial void LogDiagnostic(
        ILogger logger,
        string eventName,
        SyncResource? resource,
        Guid? operationId,
        OutboxOperationKind? operationKind,
        string? outcome,
        int? httpStatus,
        string? errorCode,
        int? count);
}
