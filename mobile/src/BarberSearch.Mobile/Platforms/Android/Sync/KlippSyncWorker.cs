using AndroidX.Work;
using BarberSearch.Mobile.Core.Sync;

namespace BarberSearch.Mobile.Sync;

/// <summary>
/// Задача WorkManager для одного фонового прогона синхронизации Klipp.
/// </summary>
/// <remarks>
/// <para>
/// WorkManager создаёт задачу по типу, переданному в запрос, и вызывает
/// <see cref="DoWork"/> в своём фоновом потоке. Отдельная служба в манифесте не нужна:
/// восстановление работы после перезагрузки обеспечивает сам WorkManager, а новых
/// receiver'ов и разрешений приложение не получает.
/// </para>
/// <para>
/// Задача не является вторым UI: она не создаёт <c>App</c>/Shell/страницы, не резолвит их из
/// DI и не показывает уведомлений. Из контейнера берутся только
/// <see cref="IBackgroundSyncRunner"/> и обезличенный журнал. Если контейнер ещё не готов,
/// работа завершается успешно без исключения: догонит передний план или следующий запуск.
/// </para>
/// <para>
/// Бюджет времени и классификация повторяемых ошибок принадлежат раннеру (четыре минуты и
/// собственный backoff движков). WorkManager получает только грубый итог: <c>Retry</c> лишь
/// для <see cref="BackgroundSyncOutcome.Failed"/> и
/// <see cref="BackgroundSyncOutcome.TimedOut"/>, чтобы не крутить тесный повтор при
/// <c>Deferred</c>, <c>NoSession</c>, <c>Offline</c>, <c>PausedForSession</c>, <c>Busy</c> и
/// <c>StorageUnavailable</c>. Недоступный ключ или хранилище локальных баз — не сбой, который
/// лечится тесным повтором: базы не открывались, HTTP не выполнялся, следующий запуск снова
/// проверит ключ, а пользовательский сброс или восстановление ключа придут из переднего плана.
/// </para>
/// </remarks>
public sealed class KlippSyncWorker : Worker
{
    /// <summary>
    /// Защищает токен прогона от одновременной остановки WorkManager и завершения работы.
    /// </summary>
    private readonly object _stopGate = new();

    private CancellationTokenSource? _runCancellation;
    private bool _stopped;

    /// <summary>
    /// Создаёт задачу; WorkManager вызывает этот конструктор при каждом запуске.
    /// </summary>
    /// <param name="context">Контекст приложения, переданный WorkManager.</param>
    /// <param name="workerParameters">Параметры запуска; входные данные не используются.</param>
    public KlippSyncWorker(Android.Content.Context context, WorkerParameters workerParameters)
        : base(context, workerParameters)
    {
    }

    /// <summary>
    /// Отменяет текущий прогон, когда WorkManager останавливает работу.
    /// </summary>
    /// <remarks>
    /// Собственных таймеров и подписок задача не заводит: единственный токен отмены — токен
    /// остановки WorkManager. Остановка может прийти до начала <see cref="DoWork"/>; тогда
    /// задача не запускает раннер.
    /// </remarks>
    public override void OnStopped()
    {
        CancellationTokenSource? cancellation;

        lock (_stopGate)
        {
            _stopped = true;
            cancellation = _runCancellation;
        }

        try
        {
            cancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Прогон уже завершился и освободил токен — отменять нечего.
        }

        base.OnStopped();
    }

    /// <summary>
    /// Выполняет один фоновый прогон и возвращает итог для WorkManager.
    /// </summary>
    /// <returns>
    /// <c>Success</c> для всех итогов, кроме <see cref="BackgroundSyncOutcome.Failed"/> и
    /// <see cref="BackgroundSyncOutcome.TimedOut"/>; <see cref="BackgroundSyncOutcome.StorageUnavailable"/>
    /// тоже успех без <c>Retry</c>. <c>Retry</c> возвращается для этих двух сбоев и для
    /// необработанного исключения. Выходные данные не записываются.
    /// </returns>
    public override Result DoWork()
    {
        var services = IPlatformApplication.Current?.Services;

        if (services is null)
        {
            return Result.InvokeSuccess();
        }

        IBackgroundSyncRunner? runner;

        try
        {
            runner = services.GetService<IBackgroundSyncRunner>();
        }
        catch (Exception)
        {
            // Контейнер ещё не готов или сломан: фон не должен ронять процесс.
            return Result.InvokeSuccess();
        }

        if (runner is null)
        {
            return Result.InvokeSuccess();
        }

        ISyncDiagnostics? diagnostics = null;

        try
        {
            diagnostics = services.GetService<ISyncDiagnostics>();
        }
        catch (Exception)
        {
            // Журнал не обязателен для прогона: синхронизация важнее события в логе.
        }

        using var cancellation = new CancellationTokenSource();

        lock (_stopGate)
        {
            if (_stopped || IsStopped)
            {
                return Result.InvokeSuccess();
            }

            _runCancellation = cancellation;
        }

        try
        {
            // DoWork уже выполняется в фоновом потоке WorkManager, но Task.Run дополнительно
            // исключает захват синхронизационного контекста и не блокирует главный поток.
            var outcome = Task.Run(
                () => runner.RunAsync(BackgroundSyncReason.Immediate, cancellation.Token),
                cancellation.Token).GetAwaiter().GetResult();

            if (IsStopped || cancellation.IsCancellationRequested)
            {
                // Работа отменена системой: Retry бессмыслен и запустил бы её заново.
                Record(diagnostics, "cancelled");
                return Result.InvokeSuccess();
            }

            var retry = ShouldRetry(outcome);
            Record(diagnostics, retry ? "retry" : "success");

            return retry ? Result.InvokeRetry() : Result.InvokeSuccess();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Отмену вызвала остановка WorkManager, а не сбой синхронизации.
            Record(diagnostics, "cancelled");
            return Result.InvokeSuccess();
        }
        catch (Exception)
        {
            // Текст исключения не журналируется: в нём могут быть данные пользователя.
            Record(diagnostics, "failed");
            return Result.InvokeRetry();
        }
        finally
        {
            lock (_stopGate)
            {
                if (ReferenceEquals(_runCancellation, cancellation))
                {
                    _runCancellation = null;
                }
            }
        }
    }

    /// <summary>
    /// Определяет, запрашивать ли у WorkManager повтор после итога раннера.
    /// </summary>
    /// <remarks>
    /// Повтор нужен только при явном сбое или исчерпанном бюджете. Все остальные итоги, включая
    /// <see cref="BackgroundSyncOutcome.StorageUnavailable"/>, считаются успехом: локальные данные
    /// недоступны до следующего запуска, и тесный повтор не может это исправить.
    /// </remarks>
    /// <param name="outcome">Итог фонового прогона.</param>
    /// <returns><c>true</c>, если WorkManager должен повторить работу.</returns>
    private static bool ShouldRetry(BackgroundSyncOutcome outcome) => outcome switch
    {
        BackgroundSyncOutcome.Failed or BackgroundSyncOutcome.TimedOut => true,
        BackgroundSyncOutcome.StorageUnavailable => false,
        _ => false,
    };

    /// <summary>
    /// Пишет в журнал только итог работы, без пользовательских данных.
    /// </summary>
    /// <remarks>
    /// Сбой журнала не должен менять итог работы, поэтому исключение здесь гасится: адаптер
    /// журнала тоже не бросает, но воркер не обязан на это полагаться.
    /// </remarks>
    /// <param name="diagnostics">Обезличенный журнал синхронизации; может отсутствовать.</param>
    /// <param name="outcome">Итог: <c>success</c>, <c>retry</c>, <c>cancelled</c> или <c>failed</c>.</param>
    private static void Record(ISyncDiagnostics? diagnostics, string outcome)
    {
        if (diagnostics is null)
        {
            return;
        }

        try
        {
            diagnostics.Record(new SyncDiagnostic("background.worker", Outcome: outcome));
        }
        catch (Exception)
        {
            // Журнал — вспомогательный канал, а не часть синхронизации.
        }
    }
}
