using AndroidX.Work;
using BarberSearch.Mobile.Core.Sync;
using Java.Util.Concurrent;

namespace BarberSearch.Mobile.Sync;

/// <summary>
/// Планировщик фоновой синхронизации Android через WorkManager.
/// </summary>
/// <remarks>
/// <para>
/// Периодическая работа идемпотентна: уникальное имя
/// <see cref="PeriodicWorkName"/> и политика <see cref="ExistingPeriodicWorkPolicy.Keep"/>
/// не дают повторному входу создать вторую цепочку. Немедленная работа — отдельное
/// уникальное имя <see cref="ImmediateWorkName"/> с политикой
/// <see cref="ExistingWorkPolicy.Keep"/>, поэтому наложение запросов не множит прогоны.
/// </para>
/// <para>
/// Обе работы ограничены сетью и имеют экспоненциальный backoff. Ускоренный запуск
/// запрашивается только на Android 12 (API 31) и новее через <c>SetExpedited</c>: там
/// WorkManager использует JobScheduler без foreground service. На API 24–30 вызывать
/// <c>SetExpedited</c> нельзя — иначе WorkManager поднял бы foreground service с
/// уведомлением, что запрещено правилами этапа. Службы, уведомления, разрешения и
/// receiver'ы для перезагрузки не добавляются: WorkManager сам восстанавливает периодическую
/// работу после boot.
/// </para>
/// <para>
/// Вызовы приходят из переднего плана и из событий сети, поэтому операции сериализуются
/// семафором. Если WorkManager ещё не инициализирован или недоступен, планировщик не бросает
/// исключение: следующий вызов попробует снова. Сама задача получает раннер через DI и
/// проверяет сессию; этот класс только ставит и отменяет работы.
/// </para>
/// </remarks>
public sealed class AndroidBackgroundSyncScheduler : IBackgroundSyncScheduler, IDisposable
{
    /// <summary>
    /// Уникальное имя периодической работы; его же видно в диагностике WorkManager.
    /// </summary>
    public const string PeriodicWorkName = "klipp.sync.periodic";

    /// <summary>
    /// Уникальное имя немедленной (в том числе ускоренной) работы.
    /// </summary>
    public const string ImmediateWorkName = "klipp.sync.now";

    /// <summary>
    /// Минимальный интервал периодической работы WorkManager — 15 минут; меньше нельзя.
    /// </summary>
    private const long PeriodicIntervalMinutes = 15;

    /// <summary>
    /// Начальная задержка backoff при повторе; WorkManager требует не меньше 10 секунд.
    /// </summary>
    private const long BackoffSeconds = 30;

    /// <summary>
    /// Сериализует постановку и отмену: вызовы могут прийти одновременно из App и из сети.
    /// </summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly ISyncDiagnostics? _diagnostics;

    /// <summary>
    /// Создаёт планировщик.
    /// </summary>
    /// <param name="diagnostics">Обезличенный журнал; может отсутствовать.</param>
    public AndroidBackgroundSyncScheduler(ISyncDiagnostics? diagnostics = null)
    {
        _diagnostics = diagnostics;
    }

    /// <summary>
    /// Освобождает семафор сериализации постановок и отмен.
    /// </summary>
    public void Dispose()
    {
        _gate.Dispose();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Идемпотентность обеспечивает <see cref="ExistingPeriodicWorkPolicy.Keep"/>: если
    /// периодическая работа уже есть, повторный вызов ничего не меняет.
    /// </remarks>
    public async Task EnsurePeriodicAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var manager = TryGetWorkManager();

            if (manager is null)
            {
                Record("background.schedule.periodic", "unavailable");
                return;
            }

            manager.EnqueueUniquePeriodicWork(
                PeriodicWorkName,
                ExistingPeriodicWorkPolicy.Keep!,
                CreatePeriodicRequest());
            Record("background.schedule.periodic", "ensured");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Планирование — best-effort: сбой WorkManager не должен ломать вызывающий код.
            Record("background.schedule.periodic", "failed");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Одноразовая работа с <see cref="ExistingWorkPolicy.Keep"/>: пока предыдущая ещё
    /// ожидает или выполняется, новая не ставится. Причина влияет только на событие журнала.
    /// </remarks>
    public async Task RequestImmediateAsync(
        BackgroundSyncReason reason,
        CancellationToken cancellationToken = default)
    {
        var eventName = reason switch
        {
            BackgroundSyncReason.Periodic => "background.schedule.periodic",
            BackgroundSyncReason.Connectivity => "background.schedule.connectivity",
            _ => "background.schedule.immediate",
        };

        cancellationToken.ThrowIfCancellationRequested();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var manager = TryGetWorkManager();

            if (manager is null)
            {
                Record(eventName, "unavailable");
                return;
            }

            manager.EnqueueUniqueWork(
                ImmediateWorkName,
                ExistingWorkPolicy.Keep!,
                CreateImmediateRequest());
            Record(eventName, "requested");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            Record(eventName, "failed");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Отменяются оба уникальных имени; новых работ метод не ставит. Пока приложение не
    /// запустит новую сессию или не запросит немедленную работу, фон не возобновляется.
    /// </remarks>
    public async Task CancelAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var manager = TryGetWorkManager();

            if (manager is null)
            {
                Record("background.schedule", "unavailable");
                return;
            }

            manager.CancelUniqueWork(PeriodicWorkName);
            manager.CancelUniqueWork(ImmediateWorkName);
            Record("background.schedule", "cancelled");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            Record("background.schedule", "failed");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Возвращает WorkManager, только если он инициализирован; иначе <c>null</c>.
    /// </summary>
    /// <remarks>
    /// Инициализацию выполняет стандартный провайдер WorkManager при старте приложения;
    /// собственную инициализацию и службу не поднимаем. Проверка нужна, чтобы отсутствие
    /// инициализации не превращалось в исключение.
    /// </remarks>
    private static WorkManager? TryGetWorkManager()
    {
        if (!WorkManager.IsInitialized)
        {
            return null;
        }

        return WorkManager.GetInstance(Android.App.Application.Context);
    }

    /// <summary>
    /// Собирает периодическую работу: сеть, backoff и интервал 15 минут.
    /// </summary>
    private static PeriodicWorkRequest CreatePeriodicRequest()
    {
        var constraints = new Constraints.Builder()
            .SetRequiredNetworkType(NetworkType.Connected!)
            .Build();

        var builder = new PeriodicWorkRequest.Builder(
            typeof(KlippSyncWorker),
            PeriodicIntervalMinutes,
            TimeUnit.Minutes!);

        builder.SetConstraints(constraints);
        builder.SetBackoffCriteria(BackoffPolicy.Exponential!, BackoffSeconds, TimeUnit.Seconds!);

        return builder.Build();
    }

    /// <summary>
    /// Собирает немедленную работу: сеть, backoff и ускорение только на API 31+.
    /// </summary>
    /// <remarks>
    /// На Android 12+ <c>SetExpedited</c> с политикой
    /// <see cref="OutOfQuotaPolicy.RunAsNonExpeditedWorkRequest"/> при исчерпании квоты
    /// превращает работу в обычную, а не теряет её. На API 24–30 метод не вызывается:
    /// там он привёл бы к foreground service с уведомлением, которого этап не допускает.
    /// </remarks>
    private static OneTimeWorkRequest CreateImmediateRequest()
    {
        var constraints = new Constraints.Builder()
            .SetRequiredNetworkType(NetworkType.Connected!)
            .Build();

        var builder = new OneTimeWorkRequest.Builder(typeof(KlippSyncWorker));

        builder.SetConstraints(constraints);
        builder.SetBackoffCriteria(BackoffPolicy.Exponential!, BackoffSeconds, TimeUnit.Seconds!);

        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            builder.SetExpedited(OutOfQuotaPolicy.RunAsNonExpeditedWorkRequest!);
        }

        return builder.Build();
    }

    /// <summary>
    /// Пишет в журнал только событие планирования и его итог.
    /// </summary>
    /// <param name="eventName">Короткое имя события.</param>
    /// <param name="outcome">Итог: <c>ensured</c>, <c>requested</c>, <c>cancelled</c>, <c>failed</c> или <c>unavailable</c>.</param>
    private void Record(string eventName, string outcome)
    {
        if (_diagnostics is null)
        {
            return;
        }

        try
        {
            _diagnostics.Record(new SyncDiagnostic(eventName, Outcome: outcome));
        }
        catch (Exception)
        {
            // Журнал — вспомогательный канал, а не часть планирования.
        }
    }
}
