using BarberSearch.Mobile.Core.Sync;
using BackgroundTasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BarberSearch.Mobile.Sync;

/// <summary>
/// Обработчики фоновых задач iOS: запускает раннер без UI и завершает <c>BGTask</c>.
/// </summary>
/// <remarks>
/// <para>
/// Регистрация выполняется один раз из <see cref="AppDelegate.FinishedLaunching"/> до возврата
/// из него. Обработчик получает сервисы через <see cref="IPlatformApplication.Current"/> и
/// разрешает только <see cref="IBackgroundSyncRunner"/> и планировщик; <c>App</c>/Shell/страницы
/// и ViewModel'и не создаются, разрешения не запрашиваются, UI не показывается.
/// </para>
/// <para>
/// У refresh-задачи бюджет 25 секунд, у processing — до 2 минут. По истечении бюджета или при
/// <c>ExpirationHandler</c> токен отменяется, а задача завершается с <c>false</c>. Следующий
/// периодический запуск ставится сразу при входе в обработчик; после прогона цепочка
/// продлевается ещё раз, в том числе после неудачи. Явная отмена планирования уважается.
/// </para>
/// <para>
/// <c>SetTaskCompleted</c> вызывается не более одного раза: и основной путь, и
/// <c>ExpirationHandler</c> проходят через атомарный флаг. При отсутствии сервисов задача
/// завершается с <c>false</c> без исключения.
/// </para>
/// </remarks>
internal static partial class IosBackgroundSyncHandler
{
    /// <summary>
    /// Категория журнала платформенной фоновой синхронизации.
    /// </summary>
    private const string Category = "BarberSearch.Sync.iOS";

    /// <summary>
    /// Бюджет refresh-задачи: меньше системного окна, чтобы успеть завершить задачу.
    /// </summary>
    private static readonly TimeSpan RefreshBudget = TimeSpan.FromSeconds(25);

    /// <summary>
    /// Бюджет processing-задачи: не выходит за системное окно.
    /// </summary>
    private static readonly TimeSpan ProcessingBudget = TimeSpan.FromMinutes(2);

    private static int _registered;

    /// <summary>
    /// Регистрирует обработчики refresh и processing в <c>BGTaskScheduler</c>.
    /// </summary>
    /// <remarks>
    /// Повторный вызов ничего не делает. Оба обработчика регистрируются до возврата из
    /// <c>FinishedLaunching</c>; ошибка регистрации не должна ронять запуск приложения.
    /// </remarks>
    internal static void Register()
    {
        if (Interlocked.Exchange(ref _registered, 1) != 0)
        {
            return;
        }

        RegisterTask(
            IosBackgroundSyncScheduler.RefreshIdentifier,
            BackgroundSyncReason.Periodic,
            RefreshBudget);

        RegisterTask(
            IosBackgroundSyncScheduler.ProcessingIdentifier,
            BackgroundSyncReason.Immediate,
            ProcessingBudget);
    }

    /// <summary>
    /// Регистрирует один обработчик <c>BGTaskScheduler</c>.
    /// </summary>
    /// <param name="identifier">Идентификатор задачи из Info.plist.</param>
    /// <param name="reason">Причина, передаваемая раннеру.</param>
    /// <param name="budget">Бюджет работы обработчика.</param>
    private static void RegisterTask(
        string identifier,
        BackgroundSyncReason reason,
        TimeSpan budget)
    {
        try
        {
            var registered = BGTaskScheduler.Shared.Register(
                identifier,
                null,
                task => OnTask(task, identifier, reason, budget));

            LogTask(
                GetLogger(),
                identifier,
                reason,
                registered ? "registered" : "registrationFailed",
                null);
        }
        catch (Exception)
        {
            LogTask(GetLogger(), identifier, reason, "registrationFailed", "exception");
        }
    }

    /// <summary>
    /// Запускает обработку одной фоновой задачи.
    /// </summary>
    /// <param name="task">Задача системы.</param>
    /// <param name="identifier">Идентификатор задачи.</param>
    /// <param name="reason">Причина запуска.</param>
    /// <param name="budget">Бюджет работы.</param>
    private static void OnTask(
        BGTask task,
        string identifier,
        BackgroundSyncReason reason,
        TimeSpan budget)
    {
        var expiration = new CancellationTokenSource();
        var completed = 0;

        // Завершение задачи ровно один раз: основной путь и ExpirationHandler соревнуются
        // за этот флаг, поэтому SetTaskCompleted после уже завершённой задачи не вызывается.
        void Complete(bool success)
        {
            if (Interlocked.Exchange(ref completed, 1) != 0)
            {
                return;
            }

            try
            {
                task.SetTaskCompleted(success);
            }
            catch (Exception)
            {
                // Задача уже отдана системе или исчерпала окно; падать из обработчика нельзя.
            }
        }

        try
        {
            task.ExpirationHandler = () =>
            {
                try
                {
                    expiration.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Задача уже завершилась и освободила токен; отменять нечего.
                }

                Complete(false);
            };
        }
        catch (Exception)
        {
            Complete(false);
            expiration.Dispose();

            return;
        }

        _ = RunTaskAsync(identifier, reason, budget, expiration, Complete);
    }

    /// <summary>
    /// Выполняет фоновый прогон с бюджетом и завершает задачу.
    /// </summary>
    /// <param name="identifier">Идентификатор задачи.</param>
    /// <param name="reason">Причина запуска.</param>
    /// <param name="budget">Бюджет работы.</param>
    /// <param name="expiration">Токен, отменяемый <c>ExpirationHandler</c>.</param>
    /// <param name="complete">Однократное завершение задачи.</param>
    private static async Task RunTaskAsync(
        string identifier,
        BackgroundSyncReason reason,
        TimeSpan budget,
        CancellationTokenSource expiration,
        Action<bool> complete)
    {
        var logger = GetLogger();

        try
        {
            var services = IPlatformApplication.Current?.Services;

            if (services is null)
            {
                LogTask(logger, identifier, reason, "noServices", null);
                complete(false);

                return;
            }

            var scheduler = services.GetService<IBackgroundSyncScheduler>() as IosBackgroundSyncScheduler;

            // Следующий периодический запуск ставится сразу, до первого await: даже если
            // прогон упадёт или не уложится в бюджет, цепочка не прервётся.
            scheduler?.ScheduleRefreshAfterLaunch();

            var runner = services.GetService<IBackgroundSyncRunner>();

            if (runner is null)
            {
                LogTask(logger, identifier, reason, "noRunner", null);
                complete(false);

                return;
            }

            using var timeout = new CancellationTokenSource(budget);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                expiration.Token,
                timeout.Token);

            LogTask(logger, identifier, reason, "started", null);

            BackgroundSyncOutcome outcome;

            try
            {
                outcome = await runner
                    .RunAsync(reason, linked.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Истёк бюджет обработчика или сработал ExpirationHandler.
                outcome = BackgroundSyncOutcome.TimedOut;
            }
            catch (Exception)
            {
                outcome = BackgroundSyncOutcome.Failed;
            }

            // Продлеваем цепочку до завершения задачи: планирование не должно зависеть от того,
            // успеет ли система дождаться выхода из обработчика.
            scheduler?.ScheduleContinuationAfterRun(outcome);

            LogTask(logger, identifier, reason, OutcomeName(outcome), null);
            complete(IsSuccess(outcome));
        }
        catch (Exception)
        {
            LogTask(logger, identifier, reason, "failed", "exception");
            complete(false);
        }
        finally
        {
            expiration.Dispose();
        }
    }

    /// <summary>
    /// Получает логгер приложения; при недоступности DI возвращает пустой логгер.
    /// </summary>
    /// <returns>Логгер категории фоновой синхронизации.</returns>
    private static ILogger GetLogger()
    {
        try
        {
            var services = IPlatformApplication.Current?.Services;

            return services?.GetService<ILoggerFactory>()?.CreateLogger(Category)
                ?? NullLogger.Instance;
        }
        catch (Exception)
        {
            return NullLogger.Instance;
        }
    }

    /// <summary>
    /// Успешен ли итог прогона для системы.
    /// </summary>
    /// <param name="outcome">Итог раннера.</param>
    /// <returns>
    /// <c>true</c> для <see cref="BackgroundSyncOutcome.Completed"/>,
    /// <see cref="BackgroundSyncOutcome.Deferred"/>, <see cref="BackgroundSyncOutcome.NoSession"/>,
    /// <see cref="BackgroundSyncOutcome.Offline"/>, <see cref="BackgroundSyncOutcome.Busy"/> и
    /// <see cref="BackgroundSyncOutcome.PausedForSession"/>, а также для
    /// <see cref="BackgroundSyncOutcome.StorageUnavailable"/>: недоступные локальные данные не
    /// исправить тесным повтором; <c>false</c> для <see cref="BackgroundSyncOutcome.Failed"/> и
    /// <see cref="BackgroundSyncOutcome.TimedOut"/>.
    /// </returns>
    private static bool IsSuccess(BackgroundSyncOutcome outcome) => outcome is
        BackgroundSyncOutcome.Completed
        or BackgroundSyncOutcome.Deferred
        or BackgroundSyncOutcome.NoSession
        or BackgroundSyncOutcome.Offline
        or BackgroundSyncOutcome.Busy
        or BackgroundSyncOutcome.PausedForSession
        or BackgroundSyncOutcome.StorageUnavailable;

    /// <summary>
    /// Строковое имя итога для журнала.
    /// </summary>
    /// <param name="outcome">Итог раннера.</param>
    /// <returns>Короткое имя без пользовательских данных.</returns>
    private static string OutcomeName(BackgroundSyncOutcome outcome) => outcome switch
    {
        BackgroundSyncOutcome.Completed => "completed",
        BackgroundSyncOutcome.Deferred => "deferred",
        BackgroundSyncOutcome.NoSession => "noSession",
        BackgroundSyncOutcome.Offline => "offline",
        BackgroundSyncOutcome.PausedForSession => "pausedForSession",
        BackgroundSyncOutcome.Busy => "busy",
        BackgroundSyncOutcome.TimedOut => "timedOut",
        BackgroundSyncOutcome.Failed => "failed",
        BackgroundSyncOutcome.StorageUnavailable => "storageUnavailable",
        _ => "unknown",
    };

    /// <summary>
    /// Пишет в журнал только идентификатор задачи, причину, исход и код ошибки.
    /// </summary>
    /// <param name="logger">Логгер категории синхронизации.</param>
    /// <param name="identifier">Идентификатор задачи.</param>
    /// <param name="reason">Причина запуска.</param>
    /// <param name="outcome">Исход обработки.</param>
    /// <param name="errorCode">Код ошибки, если она была.</param>
    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "iOS background task identifier={Identifier} reason={Reason} outcome={Outcome} errorCode={ErrorCode}")]
    private static partial void LogTask(
        ILogger logger,
        string identifier,
        BackgroundSyncReason reason,
        string outcome,
        string? errorCode);
}
