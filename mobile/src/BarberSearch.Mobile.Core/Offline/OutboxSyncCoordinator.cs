using BarberSearch.Mobile.Core.Auth;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Связывает очередь с жизнью приложения: старт, возврат из фона, сеть и сессия.
/// </summary>
/// <remarks>
/// <para>
/// Координатор проверяет сессию, восстанавливает строки, бывшие <c>InFlight</c> после
/// убийства процесса, удаляет <c>Failed</c> старше 30 дней и просит первый прогон. Он
/// подписан на <see cref="IConnectivity.Changed"/> и события сессии; экраны на сеть не
/// подписываются. Явный выход очередь не чистит: это делает экран через
/// <see cref="IOutbox.ClearCurrentOwnerAsync"/> до очистки сессии, а <c>401</c> лишь
/// приостанавливает отправку.
/// </para>
/// <para>
/// Внутренний таймер 15 секунд работает только на переднем плане и проверяет, есть ли
/// неотправленные строки: это не фоновая служба ОС и не будильник. Пауза между повторами
/// уважается движком. На том же таймере раз в сутки запускается очистка просроченных
/// отказов, квитанций текущего владельца, слотов и записей этапа 1; повторный запуск во
/// время уже идущей очистки не допускается.
/// </para>
/// </remarks>
public sealed class OutboxSyncCoordinator : IDisposable
{
    /// <summary>
    /// Период внутреннего таймера на переднем плане.
    /// </summary>
    private static readonly TimeSpan ForegroundInterval = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Период фоновой очистки локальных данных: сутки.
    /// </summary>
    /// <remarks>
    /// Проверка выполняется на том же таймере переднего плана, поэтому лишнего будильника
    /// и отдельной подсистемы нет. Если приложение не было открыто сутки, очистка уже
    /// выполнена при следующем старте, а затем снова по расписанию.
    /// </remarks>
    private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromDays(1);

    /// <summary>
    /// Срок, после которого неуспешная строка безнадёжно устарела и удаляется.
    /// </summary>
    private static readonly TimeSpan ExpiredFailedAge = TimeSpan.FromDays(30);

    /// <summary>
    /// Срок жизни прочитанной квитанции: после показа результат уже не нужен.
    /// </summary>
    private static readonly TimeSpan ExpiredSeenReceiptAge = TimeSpan.FromDays(7);

    /// <summary>
    /// Срок жизни любой квитанции, даже непрочитанной: дольше человек её уже не ждёт.
    /// </summary>
    private static readonly TimeSpan ExpiredReceiptAge = TimeSpan.FromDays(30);

    /// <summary>
    /// Максимальный TTL записей этапа 1: более старые записи кэша удаляются общей очисткой.
    /// </summary>
    private static readonly TimeSpan ExpiredCacheAge = TimeSpan.FromDays(30);

    private readonly IOutbox _outbox;
    private readonly IOutboxSync _sync;
    private readonly IOutboxStore _store;
    private readonly IConnectivity _connectivity;
    private readonly TokenSession _session;
    private readonly TimeProvider _timeProvider;
    private readonly ILocalCache? _localCache;
    private readonly IOfflineDiagnostics? _diagnostics;
    private readonly IOutboxOwnerProvider? _ownerProvider;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly SemaphoreSlim _maintenanceGate = new(1, 1);
    private readonly object _timerGate = new();

    private Timer? _timer;
    private long _nextMaintenanceAtTicks;
    private bool _started;
    private bool _subscribed;
    private bool _foreground;
    private bool _disposed;

    /// <summary>
    /// Создаёт координатор.
    /// </summary>
    /// <param name="outbox">Очередь: по ней проверяется наличие неотправленного.</param>
    /// <param name="sync">Движок отправки.</param>
    /// <param name="store">Хранилище для восстановления и очистки на старте.</param>
    /// <param name="connectivity">Подсказка о сети и событие её смены.</param>
    /// <param name="session">Сессия: загрузка, старт и завершение.</param>
    /// <param name="timeProvider">Часы для возраста строк.</param>
    /// <param name="localCache">
    /// Локальный кэш для очистки устаревших слотов и записей этапа 1; <c>null</c> — очистка
    /// кэша не выполняется (совместимость тестов и старых композиций).
    /// </param>
    /// <param name="diagnostics">Обезличенный приёмник; может отсутствовать.</param>
    /// <param name="ownerProvider">
    /// Определение текущего владельца для очистки его квитанций; <c>null</c> — квитанции не
    /// очищаются (совместимость тестов и старых композиций). Чужие квитанции не трогаются.
    /// </param>
    public OutboxSyncCoordinator(
        IOutbox outbox,
        IOutboxSync sync,
        IOutboxStore store,
        IConnectivity connectivity,
        TokenSession session,
        TimeProvider timeProvider,
        ILocalCache? localCache = null,
        IOfflineDiagnostics? diagnostics = null,
        IOutboxOwnerProvider? ownerProvider = null)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(connectivity);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _outbox = outbox;
        _sync = sync;
        _store = store;
        _connectivity = connectivity;
        _session = session;
        _timeProvider = timeProvider;
        _localCache = localCache;
        _diagnostics = diagnostics;
        _ownerProvider = ownerProvider;
    }

    /// <summary>
    /// Запускает координатор: загружает сессию, восстанавливает очередь и просит прогон.
    /// </summary>
    /// <remarks>
    /// Повторный вызов ничего не делает. Сбой загрузки сессии не отменяет подписку и запуск:
    /// следующий триггер (сеть, вход, возврат в приложение) попробует снова.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (_started || _disposed)
            {
                return;
            }

            try
            {
                await _session.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Хранилище токенов недоступно: сессия загрузится при следующем обращении.
            }

            Subscribe();

            try
            {
                await _store
                    .RecoverInFlightAsync(_timeProvider.GetUtcNow(), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Восстановление повторится при следующем запуске; строки не теряются.
            }

            await RunMaintenanceAsync(true, cancellationToken).ConfigureAwait(false);

            _started = true;
            MarkForeground();
            _sync.RequestSync(OutboxSyncTrigger.AppStart);
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>
    /// Приложение вернулось на экран: таймер продолжает работу, очередь просит прогон.
    /// </summary>
    public void OnAppResumed()
    {
        if (_disposed)
        {
            return;
        }

        MarkForeground();
        _sync.RequestSync(OutboxSyncTrigger.AppResume);
    }

    /// <summary>
    /// Приложение ушло с экрана: внутренний таймер останавливается.
    /// </summary>
    public void OnAppStopped()
    {
        lock (_timerGate)
        {
            _foreground = false;
            _timer?.Dispose();
            _timer = null;
        }
    }

    /// <summary>
    /// Останавливает таймер и отписывается от событий.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        Unsubscribe();

        lock (_timerGate)
        {
            _foreground = false;
            _timer?.Dispose();
            _timer = null;
        }

        _startGate.Dispose();
        _maintenanceGate.Dispose();
    }

    /// <summary>
    /// Подписывается на сеть и сессию ровно один раз.
    /// </summary>
    private void Subscribe()
    {
        if (_subscribed)
        {
            return;
        }

        _connectivity.Changed += OnConnectivityChanged;
        _session.SessionStarted += OnSessionStarted;
        _session.SessionEnded += OnSessionEnded;
        _subscribed = true;
    }

    /// <summary>
    /// Отписывается от событий.
    /// </summary>
    private void Unsubscribe()
    {
        if (!_subscribed)
        {
            return;
        }

        _connectivity.Changed -= OnConnectivityChanged;
        _session.SessionStarted -= OnSessionStarted;
        _session.SessionEnded -= OnSessionEnded;
        _subscribed = false;
    }

    /// <summary>
    /// Сеть появилась — просим прогон; пропадание сети ничего не запускает.
    /// </summary>
    private void OnConnectivityChanged(object? sender, EventArgs e)
    {
        if (_connectivity.IsOnline)
        {
            _sync.RequestSync(OutboxSyncTrigger.ConnectivityChanged);
        }
    }

    /// <summary>
    /// Вход — просим прогон: очередь прежнего владельца при этом не отправляется.
    /// </summary>
    private void OnSessionStarted(object? sender, EventArgs e) =>
        _sync.RequestSync(OutboxSyncTrigger.AppStart);

    /// <summary>
    /// Завершение сессии ничего не чистит и не запускает: движок сам увидит отсутствие
    /// владельца и приостановится.
    /// </summary>
    private void OnSessionEnded(object? sender, EventArgs e)
    {
        // Намеренно пусто: 401/отказ refresh сохраняет очередь до повторного входа.
    }

    /// <summary>
    /// Запускает таймер переднего плана, если его ещё нет.
    /// </summary>
    private void MarkForeground()
    {
        lock (_timerGate)
        {
            if (_disposed || _foreground)
            {
                return;
            }

            _foreground = true;
            _timer?.Dispose();
            _timer = new Timer(
                static state => ((OutboxSyncCoordinator)state!).OnTimer(),
                this,
                ForegroundInterval,
                ForegroundInterval);
        }
    }

    /// <summary>
    /// Тик таймера: проверяет наличие неотправленного и просит прогон.
    /// </summary>
    private void OnTimer() => _ = RunTimerTickAsync();

    /// <summary>
    /// Один тик переднего таймера: очередь и, если пришло время, фоновая очистка.
    /// </summary>
    /// <remarks>
    /// Метод внутренний, чтобы тесты могли проверить расписание без ожидания реальных
    /// пятнадцати секунд и суток. Сам таймер по-прежнему один и живёт только на переднем
    /// плане; очистка не создаёт UI и не запускает отдельную службу.
    /// </remarks>
    internal async Task RunTimerTickAsync()
    {
        try
        {
            await CheckQueueAsync().ConfigureAwait(false);
            await RunMaintenanceTickAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Тик таймера не должен ронять приложение; следующий тик попробует снова.
        }
    }

    /// <summary>
    /// Запускает фоновую очистку, если с прошлой прошли сутки и она ещё не выполняется.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Сколько записей удалено; <c>0</c>, если очистка не требовалась или уже идёт.</returns>
    internal async Task<int> RunMaintenanceTickAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_disposed)
        {
            return 0;
        }

        var nowTicks = _timeProvider.GetUtcNow().UtcDateTime.Ticks;

        if (nowTicks < Interlocked.Read(ref _nextMaintenanceAtTicks))
        {
            return 0;
        }

        return await RunMaintenanceAsync(false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Просит прогон, если у текущего владельца есть строки; пауза уважается движком.
    /// </summary>
    private async Task CheckQueueAsync()
    {
        try
        {
            var count = await _outbox.CountUnsentAsync().ConfigureAwait(false);

            if (count > 0)
            {
                _sync.RequestSync(OutboxSyncTrigger.BackgroundTimer);
            }
        }
        catch (Exception)
        {
            // Таймер не должен ронять приложение; следующий тик попробует снова.
        }
    }

    /// <summary>
    /// Выполняет очистку один раз, не допуская параллельного второго прохода.
    /// </summary>
    private async Task<int> RunMaintenanceAsync(
        bool waitForTurn,
        CancellationToken cancellationToken)
    {
        if (waitForTurn)
        {
            await _maintenanceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        else if (!_maintenanceGate.Wait(0, cancellationToken))
        {
            // Предыдущая очистка ещё идёт: второй проход не нужен и только дублировал бы
            // удаление. Следующий тик попробует снова.
            return 0;
        }

        try
        {
            if (!waitForTurn
                && _timeProvider.GetUtcNow().UtcDateTime.Ticks
                    < Interlocked.Read(ref _nextMaintenanceAtTicks))
            {
                // Пока ждали освобождения прохода, предыдущая очистка успела завершиться и
                // перенести срок. Повторять её сейчас не нужно.
                return 0;
            }

            var started = _timeProvider.GetTimestamp();
            var cleanupCount = await RunMaintenanceCoreAsync(cancellationToken)
                .ConfigureAwait(false);

            Interlocked.Exchange(
                ref _nextMaintenanceAtTicks,
                _timeProvider.GetUtcNow().Add(MaintenanceInterval).UtcDateTime.Ticks);
            Record(new OfflineDiagnostic(
                OfflineDiagnosticArea.Maintenance,
                "Maintenance.Cleanup",
                Outcome: "ok",
                Count: cleanupCount,
                DurationMs: ElapsedMs(started)));

            return cleanupCount;
        }
        finally
        {
            _maintenanceGate.Release();
        }
    }

    /// <summary>
    /// Общая очистка: старые отказы, квитанции владельца, слоты и записи этапа 1.
    /// </summary>
    private async Task<int> RunMaintenanceCoreAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var count = 0;

        try
        {
            count += await _store
                .DeleteExpiredFailedAsync(now - ExpiredFailedAge, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Очистка старых отказов не должна мешать старту и синхронизации.
        }

        count += await DeleteExpiredReceiptsAsync(now, cancellationToken).ConfigureAwait(false);
        count += await CleanupLocalCacheAsync(cancellationToken).ConfigureAwait(false);

        return count;
    }

    /// <summary>
    /// Удаляет просроченные квитанции текущего владельца; чужие и при отсутствии владельца
    /// не трогает.
    /// </summary>
    private async Task<int> DeleteExpiredReceiptsAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            return 0;
        }

        try
        {
            return await _store
                .DeleteExpiredReceiptsAsync(
                    ownerId.Value,
                    now - ExpiredSeenReceiptAge,
                    now - ExpiredReceiptAge,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Очистка квитанций не должна мешать старту и синхронизации.
            return 0;
        }
    }

    /// <summary>
    /// Определяет текущего владельца; сбой определения — отсутствие владельца.
    /// </summary>
    private async Task<Guid?> TryGetOwnerAsync(CancellationToken cancellationToken)
    {
        if (_ownerProvider is null)
        {
            return null;
        }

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

    /// <summary>
    /// Удаляет слоты старше суток и записи этапа 1 старше максимального TTL.
    /// </summary>
    private async Task<int> CleanupLocalCacheAsync(CancellationToken cancellationToken)
    {
        if (_localCache is null)
        {
            return 0;
        }

        try
        {
            var count = await _localCache
                .RemoveOlderThanAsync(
                    CacheKeys.PublicPrefix + CacheKeys.BarberSlotsResourcePrefix,
                    CacheDurations.SlotsMaxAge,
                    cancellationToken)
                .ConfigureAwait(false);
            count += await _localCache
                .RemoveOlderThanAsync(
                    CacheKeys.UserPrefix + CacheKeys.RescheduleSlotsResourcePrefix,
                    CacheDurations.SlotsMaxAge,
                    cancellationToken)
                .ConfigureAwait(false);
            count += await _localCache
                .RemoveOlderThanAsync(null, ExpiredCacheAge, cancellationToken)
                .ConfigureAwait(false);

            return count;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Очистка кэша не должна мешать старту и синхронизации.
            return 0;
        }
    }

    /// <summary>
    /// Прошедшее время в миллисекундах по часам координатора.
    /// </summary>
    private long ElapsedMs(long started) =>
        (long)_timeProvider.GetElapsedTime(started).TotalMilliseconds;

    /// <summary>
    /// Записывает обезличенное событие очистки, не позволяя журналу сломать запуск.
    /// </summary>
    private void Record(OfflineDiagnostic diagnostic)
    {
        if (_diagnostics is null)
        {
            return;
        }

        try
        {
            _diagnostics.Record(diagnostic);
        }
        catch (Exception)
        {
            // Диагностика не должна влиять на запуск очереди.
        }
    }
}
