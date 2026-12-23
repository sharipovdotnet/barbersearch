using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Связывает delta-синхронизацию с жизнью приложения: старт, возврат, сеть, сессия и очередь.
/// </summary>
/// <remarks>
/// <para>
/// Координатор знает только Core: он не подписывается на UI, не создаёт страниц и не
/// переписывает <see cref="OutboxSyncCoordinator"/>. Подписка на <see cref="IConnectivity.Changed"/>
/// здесь одна: экраны на сеть не подписываются, а после возврата сети прогон просит именно
/// координатор.
/// </para>
/// <para>
/// Внутренний таймер пяти минут работает только на переднем плане и только при живой
/// сессии. Это не фоновая служба ОС: при уходе приложения с экрана он останавливается, а
/// платформенный планировщик получает запрос немедленной работы. Завершение сессии
/// останавливает delta и отменяет фоновые задачи, но не чистит данные канонического слоя;
/// следующий вход снова разрешает синхронизацию.
/// </para>
/// </remarks>
public sealed class DeltaSyncCoordinator : IDisposable
{
    /// <summary>
    /// Период внутреннего таймера на переднем плане.
    /// </summary>
    private static readonly TimeSpan ForegroundInterval = TimeSpan.FromMinutes(5);

    private readonly IDeltaSync _sync;
    private readonly IConnectivity _connectivity;
    private readonly TokenSession _session;
    private readonly IOutboxEvents _outboxEvents;
    private readonly IBackgroundSyncScheduler _scheduler;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly object _timerGate = new();

    private ITimer? _timer;
    private bool _started;
    private bool _subscribed;
    private bool _foreground;
    private int _disposed;
    private int _stopped;
    private int _pausedForSession;

    /// <summary>
    /// Создаёт координатор.
    /// </summary>
    /// <param name="sync">Движок delta-синхронизации.</param>
    /// <param name="connectivity">Подсказка о сети и событие её смены.</param>
    /// <param name="session">Сессия: старт, завершение и признак входа.</param>
    /// <param name="outboxEvents">События очереди: delta просится только после <c>Completed</c>.</param>
    /// <param name="scheduler">Планировщик фоновой работы ОС.</param>
    /// <param name="timeProvider">Часы таймера переднего плана.</param>
    public DeltaSyncCoordinator(
        IDeltaSync sync,
        IConnectivity connectivity,
        TokenSession session,
        IOutboxEvents outboxEvents,
        IBackgroundSyncScheduler scheduler,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(connectivity);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(outboxEvents);
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _sync = sync;
        _connectivity = connectivity;
        _session = session;
        _outboxEvents = outboxEvents;
        _scheduler = scheduler;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Запускает координатор: загружает сессию, подписывается и просит первый прогон.
    /// </summary>
    /// <remarks>
    /// Повторный вызов ничего не делает. Сбой загрузки сессии не отменяет подписку: следующий
    /// триггер (сеть, вход, возврат в приложение) попробует снова. Периодическая фоновая
    /// работа планируется только при живой сессии; ошибка планировщика не роняет запуск.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (_started || IsDisposedOrStopped())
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

            _started = true;
            MarkForeground();

            if (_session.IsAuthenticated)
            {
                await TryEnsurePeriodicAsync(cancellationToken).ConfigureAwait(false);
            }

            _sync.RequestSync(DeltaSyncTrigger.AppStart);
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>
    /// Приложение вернулось на экран: таймер возобновляется, delta просит прогон.
    /// </summary>
    public void OnAppResumed()
    {
        if (IsBlocked())
        {
            return;
        }

        MarkForeground();
        _sync.RequestSync(DeltaSyncTrigger.AppResume);
    }

    /// <summary>
    /// Приложение ушло с экрана: таймер останавливается и запрашивается фоновая работа.
    /// </summary>
    /// <remarks>
    /// Немедленная работа ОС планируется только при живой сессии: без неё воркер всё равно
    /// завершился бы без HTTP. В переднем плане такой запрос не нужен — прогон делает
    /// обычный движок.
    /// </remarks>
    public void OnAppStopped()
    {
        if (IsBlocked())
        {
            return;
        }

        lock (_timerGate)
        {
            _foreground = false;
            DisposeTimerLocked();
        }

        _ = RequestImmediateIfSessionAsync(BackgroundSyncReason.Immediate);
    }

    /// <summary>
    /// Останавливает координатор насовсем: снимает подписки, гасит таймер и отменяет фоновые
    /// задачи ОС.
    /// </summary>
    /// <remarks>
    /// Используется при явном выходе/остановке приложения; в отличие от
    /// <see cref="OnAppStopped"/> подписки не восстанавливаются. Повторный вызов безопасен.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        Unsubscribe();

        lock (_timerGate)
        {
            _foreground = false;
            DisposeTimerLocked();
        }

        try
        {
            await _scheduler.CancelAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Отмена фоновой работы — best-effort; остановка координатора важнее.
        }
    }

    /// <summary>
    /// Останавливает таймер и отписывается от событий.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Unsubscribe();

        lock (_timerGate)
        {
            _foreground = false;
            DisposeTimerLocked();
        }

        _startGate.Dispose();
    }

    /// <summary>
    /// Подписывается на сеть, сессию и очередь ровно один раз.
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
        _outboxEvents.Changed += OnOutboxChanged;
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
        _outboxEvents.Changed -= OnOutboxChanged;
        _subscribed = false;
    }

    /// <summary>
    /// Сеть появилась: на переднем плане просим прогон, в фоне — работу ОС.
    /// </summary>
    private void OnConnectivityChanged(object? sender, EventArgs e)
    {
        if (IsBlocked())
        {
            return;
        }

        if (IsForeground())
        {
            if (_connectivity.IsOnline)
            {
                _sync.RequestSync(DeltaSyncTrigger.ConnectivityChanged);
            }

            return;
        }

        // Приложение не на экране: обычный движок может не успеть до засыпания, поэтому
        // планируем немедленную работу с сетевым ограничением; если сессии нет — no-op.
        _ = RequestImmediateIfSessionAsync(BackgroundSyncReason.Connectivity);
    }

    /// <summary>
    /// Вход: сессия снова разрешает delta, таймер и периодическую фоновую работу.
    /// </summary>
    private void OnSessionStarted(object? sender, EventArgs e)
    {
        if (IsDisposedOrStopped())
        {
            return;
        }

        // Новая сессия снова разрешает запросы delta после завершения прежней.
        Interlocked.Exchange(ref _pausedForSession, 0);

        lock (_timerGate)
        {
            EnsureTimerLocked();
        }

        _ = TryEnsurePeriodicAsync(CancellationToken.None);
        _sync.RequestSync(DeltaSyncTrigger.AppStart);
    }

    /// <summary>
    /// Сессия завершена: delta останавливается, фоновые задачи отменяются, данные не чистятся.
    /// </summary>
    private void OnSessionEnded(object? sender, EventArgs e)
    {
        if (IsDisposedOrStopped())
        {
            return;
        }

        // До следующего входа delta не запрашивается: движок не должен получать триггеры
        // при завершённой сессии, даже если сеть или очередь поднимут событие.
        Interlocked.Exchange(ref _pausedForSession, 1);

        lock (_timerGate)
        {
            DisposeTimerLocked();
        }

        _ = CancelSchedulerSafeAsync();
    }

    /// <summary>
    /// Очередь завершила операцию: просим delta; остальные виды событий не повод для прогона.
    /// </summary>
    private void OnOutboxChanged(object? sender, OutboxChangedEventArgs e)
    {
        if (IsBlocked())
        {
            return;
        }

        if (e.Kind == OutboxChangeKind.Completed)
        {
            _sync.RequestSync(DeltaSyncTrigger.OutboxCompleted);
        }
    }

    /// <summary>
    /// Тик таймера: просит прогон только на переднем плане и при живой сессии.
    /// </summary>
    private void OnTimer()
    {
        lock (_timerGate)
        {
            if (IsBlocked() || !_foreground || !_session.IsAuthenticated)
            {
                return;
            }
        }

        _sync.RequestSync(DeltaSyncTrigger.ForegroundTimer);
    }

    /// <summary>
    /// Переводит координатор в передний план и при необходимости создаёт таймер.
    /// </summary>
    private void MarkForeground()
    {
        lock (_timerGate)
        {
            if (IsDisposedOrStopped())
            {
                return;
            }

            _foreground = true;
            EnsureTimerLocked();
        }
    }

    /// <summary>
    /// Создаёт таймер, если он нужен, или гасит его, если сессии/переднего плана нет.
    /// </summary>
    /// <remarks>
    /// Вызывается под <see cref="_timerGate"/>. Таймер использует <see cref="TimeProvider"/>,
    /// а не системные часы напрямую: тестам не нужно ждать реальные пять минут.
    /// </remarks>
    private void EnsureTimerLocked()
    {
        if (IsDisposedOrStopped() || !_foreground || !_session.IsAuthenticated)
        {
            DisposeTimerLocked();

            return;
        }

        if (_timer is not null)
        {
            return;
        }

        _timer = _timeProvider.CreateTimer(
            static state => ((DeltaSyncCoordinator)state!).OnTimer(),
            this,
            ForegroundInterval,
            ForegroundInterval);
    }

    /// <summary>
    /// Освобождает таймер; вызывается под <see cref="_timerGate"/>.
    /// </summary>
    private void DisposeTimerLocked()
    {
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>
    /// Возвращает переднее ли сейчас состояние приложения.
    /// </summary>
    private bool IsForeground()
    {
        lock (_timerGate)
        {
            return _foreground;
        }
    }

    /// <summary>
    /// Планирует немедленную фоновую работу, только если сессия есть.
    /// </summary>
    private async Task RequestImmediateIfSessionAsync(BackgroundSyncReason reason)
    {
        try
        {
            if (!await _session.IsAuthenticatedAsync().ConfigureAwait(false))
            {
                return;
            }

            if (IsDisposedOrStopped())
            {
                return;
            }

            await _scheduler.RequestImmediateAsync(reason).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Планирование фоновой работы — best-effort; сбой не должен ронять приложение.
        }
    }

    /// <summary>
    /// Планирует периодическую работу, не пропуская отмену вызывающего.
    /// </summary>
    private async Task TryEnsurePeriodicAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _scheduler.EnsurePeriodicAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Планировщик может быть временно недоступен; следующий вход попробует снова.
        }
    }

    /// <summary>
    /// Отменяет фоновые задачи, не пробрасывая сбой планировщика.
    /// </summary>
    private async Task CancelSchedulerSafeAsync()
    {
        try
        {
            await _scheduler.CancelAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Отмена — best-effort; сессия уже завершена.
        }
    }

    /// <summary>
    /// Остановлен ли координатор или освобождён.
    /// </summary>
    private bool IsDisposedOrStopped() =>
        Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _stopped) != 0;

    /// <summary>
    /// Запрещены ли запросы delta: координатор остановлен или сессия завершена.
    /// </summary>
    private bool IsBlocked() =>
        IsDisposedOrStopped() || Volatile.Read(ref _pausedForSession) != 0;
}
