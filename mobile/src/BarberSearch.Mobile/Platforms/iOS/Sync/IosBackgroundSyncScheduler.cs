using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using BackgroundTasks;
using Foundation;
using Microsoft.Extensions.Logging;

namespace BarberSearch.Mobile.Sync;

/// <summary>
/// Планировщик фоновой синхронизации iOS через <c>BGTaskScheduler</c>.
/// </summary>
/// <remarks>
/// <para>
/// Периодический запуск — это <c>BGAppRefreshTask</c> с <c>EarliestBeginDate</c> не раньше чем
/// через 15 минут. <c>BGProcessingTask</c> с требованием сети ставится, когда в очереди есть
/// неотправленные операции или предыдущий фоновый прогон остался незавершённым. По
/// <see cref="RequestImmediateAsync"/> processing-запрос ставится с <c>EarliestBeginDate</c>
/// «сейчас»; если система его не принимает, используется refresh-запрос.
/// </para>
/// <para>
/// Apple не гарантирует ни запуск, ни срок: <c>EarliestBeginDate</c> — только нижняя граница.
/// Поэтому периодический refresh ставится заново в начале и в конце каждого запуска, чтобы
/// цепочка продолжалась и после неудачи. После явного <see cref="CancelAsync"/> (выход или
/// завершение сессии) планирование блокируется до следующего <see cref="EnsurePeriodicAsync"/>.
/// </para>
/// <para>
/// Планировщик потокобезопасен: вызовы могут приходить из переднего плана, событий сети и
/// фонового обработчика. Исключения наружу не выходят, сбой <c>Submit</c> не роняет процесс;
/// в журнал пишутся только идентификатор задачи, причина, исход и числовой код ошибки.
/// </para>
/// </remarks>
public sealed partial class IosBackgroundSyncScheduler : IBackgroundSyncScheduler
{
    /// <summary>
    /// Идентификатор периодического refresh-запроса; совпадает с Info.plist.
    /// </summary>
    internal const string RefreshIdentifier = "ru.klipp.mobile.sync.refresh";

    /// <summary>
    /// Идентификатор processing-запроса; совпадает с Info.plist.
    /// </summary>
    internal const string ProcessingIdentifier = "ru.klipp.mobile.sync.processing";

    /// <summary>
    /// Категория журнала платформенной фоновой синхронизации.
    /// </summary>
    private const string Category = "BarberSearch.Sync.iOS";

    /// <summary>
    /// Минимальная задержка периодического запуска: нижняя граница для системы, а не расписание.
    /// </summary>
    private static readonly TimeSpan PeriodicDelay = TimeSpan.FromMinutes(15);

    private readonly IOutbox _outbox;
    private readonly ILogger _logger;
    private readonly object _gate = new();

    private bool _cancelled;
    private bool _unfinishedSync;
    private int _cancelVersion;

    /// <summary>
    /// Создаёт планировщик iOS.
    /// </summary>
    /// <param name="outbox">Очередь: по ней решается, нужен ли processing-запрос.</param>
    /// <param name="loggerFactory">Фабрика журнала приложения.</param>
    public IosBackgroundSyncScheduler(IOutbox outbox, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        _outbox = outbox;
        _logger = loggerFactory.CreateLogger(Category);
    }

    /// <inheritdoc />
    public async Task EnsurePeriodicAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            int cancelVersion;

            lock (_gate)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                // Если выход/отмена случится, пока читается очередь, поздний вызов не должен
                // снять запрет планирования: версия отмены проверяется под тем же замком.
                cancelVersion = _cancelVersion;
            }

            bool pending;

            try
            {
                pending = await HasPendingWorkAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                pending = false;
            }

            lock (_gate)
            {
                if (cancellationToken.IsCancellationRequested
                    || cancelVersion != _cancelVersion)
                {
                    return;
                }

                // Явный вход или старт с живой сессией снова разрешает планирование после выхода.
                _cancelled = false;

                if (pending)
                {
                    _unfinishedSync = true;
                }

                var earliest = NSDate.Now.AddSeconds(PeriodicDelay.TotalSeconds);

                ScheduleRefreshLocked(earliest, "periodic");

                if (pending || _unfinishedSync)
                {
                    ScheduleProcessingLocked(earliest, replace: false, reason: "pending");
                }
            }
        }
        catch (Exception)
        {
            LogSchedule(_logger, RefreshIdentifier, "failed", "periodic", null);
        }
    }

    /// <inheritdoc />
    public Task RequestImmediateAsync(
        BackgroundSyncReason reason,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.CompletedTask;
            }

            lock (_gate)
            {
                if (_cancelled)
                {
                    return Task.CompletedTask;
                }

                var now = NSDate.Now;

                if (reason == BackgroundSyncReason.Periodic)
                {
                    ScheduleRefreshLocked(now, "immediate-periodic");

                    return Task.CompletedTask;
                }

                // processing-запрос с "сейчас"; прежний pending-запрос того же идентификатора
                // заменяется, чтобы не нарушить правило одного pending на идентификатор и
                // переставить нижнюю границу на более раннюю.
                if (!ScheduleProcessingLocked(now, replace: true, reason: reason.ToString()))
                {
                    ScheduleRefreshLocked(now, "immediate-fallback");
                }
            }
        }
        catch (Exception)
        {
            LogSchedule(_logger, ProcessingIdentifier, "failed", reason.ToString(), null);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task CancelAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            lock (_gate)
            {
                // Флаг не даёт обработчику снова поставить refresh после явного выхода:
                // он проверяется и при запуске, и при завершении фоновой задачи.
                _cancelVersion++;
                _cancelled = true;
                _unfinishedSync = false;

                CancelLocked(RefreshIdentifier, "cancel");
                CancelLocked(ProcessingIdentifier, "cancel");
            }
        }
        catch (Exception)
        {
            LogSchedule(_logger, "both", "failed", "cancel", null);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Ставит следующий refresh в начале фонового запуска.
    /// </summary>
    /// <remarks>
    /// Вызывается обработчиком до начала синхронизации. Явная отмена планирования
    /// (<see cref="CancelAsync"/>) уважается: в этом случае запрос не ставится.
    /// </remarks>
    internal void ScheduleRefreshAfterLaunch()
    {
        try
        {
            lock (_gate)
            {
                if (_cancelled)
                {
                    LogSchedule(_logger, RefreshIdentifier, "skipped", "cancelled", null);

                    return;
                }

                ScheduleRefreshLocked(
                    NSDate.Now.AddSeconds(PeriodicDelay.TotalSeconds),
                    "launch");
            }
        }
        catch (Exception)
        {
            LogSchedule(_logger, RefreshIdentifier, "failed", "launch", null);
        }
    }

    /// <summary>
    /// Ставит продолжение цепочки после завершения фонового прогона.
    /// </summary>
    /// <param name="outcome">Итог прогона; по нему решается, нужен ли processing-запрос.</param>
    /// <remarks>
    /// Refresh ставится при любом итоге, включая ошибку и тайм-аут, чтобы цепочка продолжалась.
    /// После явной отмены или выхода запросы не ставятся. Processing добавляется, если прогон
    /// не завершил синхронизацию (очередь, сеть, ошибка или тайм-аут), и только как один
    /// pending-запрос с сетевой границей.
    /// </remarks>
    internal void ScheduleContinuationAfterRun(BackgroundSyncOutcome outcome)
    {
        try
        {
            lock (_gate)
            {
                if (_cancelled)
                {
                    LogSchedule(_logger, RefreshIdentifier, "skipped", "cancelled", null);

                    return;
                }

                _unfinishedSync = IsUnfinished(outcome);

                var earliest = NSDate.Now.AddSeconds(PeriodicDelay.TotalSeconds);

                ScheduleRefreshLocked(earliest, "after-run");

                if (_unfinishedSync)
                {
                    ScheduleProcessingLocked(earliest, replace: false, reason: outcome.ToString());
                }
            }
        }
        catch (Exception)
        {
            LogSchedule(_logger, RefreshIdentifier, "failed", "after-run", null);
        }
    }

    /// <summary>
    /// Проверяет, остались ли в очереди неотправленные операции.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если очередь не пуста.</returns>
    /// <remarks>
    /// Сбой чтения очереди не должен мешать периодическому планированию: возвращается
    /// <c>false</c>, а refresh всё равно ставится. Конфликтные и окончательно неуспешные
    /// строки входят в счётчик очереди, как и в контракте <see cref="IOutbox.CountUnsentAsync"/>.
    /// </remarks>
    private async Task<bool> HasPendingWorkAsync(CancellationToken cancellationToken)
    {
        try
        {
            var count = await _outbox.CountUnsentAsync(cancellationToken).ConfigureAwait(false);

            return count > 0;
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

    /// <summary>
    /// Ставит периодический refresh-запрос, заменяя прежний pending-запрос того же идентификатора.
    /// </summary>
    /// <param name="earliest">Нижняя граница запуска.</param>
    /// <param name="reason">Повод планирования для журнала.</param>
    private void ScheduleRefreshLocked(NSDate earliest, string reason)
    {
        BGTaskScheduler.Shared.Cancel(RefreshIdentifier);

        var request = new BGAppRefreshTaskRequest(RefreshIdentifier)
        {
            EarliestBeginDate = earliest,
        };

        if (BGTaskScheduler.Shared.Submit(request, out var error))
        {
            LogSchedule(_logger, RefreshIdentifier, "scheduled", reason, null);

            return;
        }

        LogSchedule(_logger, RefreshIdentifier, "failed", reason, ErrorCode(error));
    }

    /// <summary>
    /// Ставит processing-запрос с требованием сети.
    /// </summary>
    /// <param name="earliest">Нижняя граница запуска.</param>
    /// <param name="replace">
    /// <c>true</c> — заменить прежний pending-запрос; <c>false</c> — если запрос уже есть,
    /// оставить его (он мог быть поставлен с более ранней границей).
    /// </param>
    /// <param name="reason">Повод планирования для журнала.</param>
    /// <returns><c>true</c>, если запрос поставлен или уже был поставлен.</returns>
    private bool ScheduleProcessingLocked(NSDate earliest, bool replace, string reason)
    {
        if (replace)
        {
            BGTaskScheduler.Shared.Cancel(ProcessingIdentifier);
        }

        var request = new BGProcessingTaskRequest(ProcessingIdentifier)
        {
            RequiresNetworkConnectivity = true,
            EarliestBeginDate = earliest,
        };

        if (BGTaskScheduler.Shared.Submit(request, out var error))
        {
            LogSchedule(_logger, ProcessingIdentifier, "scheduled", reason, null);

            return true;
        }

        if (!replace
            && error is not null
            && error.Code == (nint)BGTaskSchedulerErrorCode.TooManyPendingTaskRequests)
        {
            // Один pending на идентификатор уже есть — это допустимое состояние.
            LogSchedule(_logger, ProcessingIdentifier, "alreadyPending", reason, ErrorCode(error));

            return true;
        }

        LogSchedule(_logger, ProcessingIdentifier, "failed", reason, ErrorCode(error));

        return false;
    }

    /// <summary>
    /// Отменяет pending-запрос по идентификатору.
    /// </summary>
    /// <param name="identifier">Идентификатор задачи.</param>
    /// <param name="reason">Повод отмены для журнала.</param>
    private void CancelLocked(string identifier, string reason)
    {
        BGTaskScheduler.Shared.Cancel(identifier);
        LogSchedule(_logger, identifier, "cancelled", reason, null);
    }

    /// <summary>
    /// Остался ли прогон незавершённым и нуждается ли в отложенном доборе.
    /// </summary>
    /// <param name="outcome">Итог прогона.</param>
    /// <returns><c>true</c> для отложенного, сетевого, упавшего или превысившего бюджет прогона.</returns>
    private static bool IsUnfinished(BackgroundSyncOutcome outcome) => outcome switch
    {
        BackgroundSyncOutcome.Deferred => true,
        BackgroundSyncOutcome.Offline => true,
        BackgroundSyncOutcome.Failed => true,
        BackgroundSyncOutcome.TimedOut => true,
        _ => false,
    };

    /// <summary>
    /// Приводит код ошибки <c>NSError</c> к числу для журнала.
    /// </summary>
    /// <param name="error">Ошибка <c>Submit</c> либо <c>null</c>.</param>
    /// <returns>Числовой код ошибки либо <c>null</c>.</returns>
    private static long? ErrorCode(NSError? error) =>
        error is null ? null : (long)error.Code;

    /// <summary>
    /// Пишет в журнал только идентификатор задачи, исход, повод и числовой код ошибки.
    /// </summary>
    /// <param name="logger">Логгер категории синхронизации.</param>
    /// <param name="identifier">Идентификатор задачи.</param>
    /// <param name="outcome">Исход планирования.</param>
    /// <param name="reason">Повод планирования.</param>
    /// <param name="errorCode">Числовой код ошибки, если она была.</param>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "iOS background task identifier={Identifier} outcome={Outcome} reason={Reason} errorCode={ErrorCode}")]
    private static partial void LogSchedule(
        ILogger logger,
        string identifier,
        string outcome,
        string reason,
        long? errorCode);
}
