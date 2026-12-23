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
/// уважается движком.
/// </para>
/// </remarks>
public sealed class OutboxSyncCoordinator : IDisposable
{
    /// <summary>
    /// Период внутреннего таймера на переднем плане.
    /// </summary>
    private static readonly TimeSpan ForegroundInterval = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Срок, после которого неуспешная строка безнадёжно устарела и удаляется.
    /// </summary>
    private static readonly TimeSpan ExpiredFailedAge = TimeSpan.FromDays(30);

    private readonly IOutbox _outbox;
    private readonly IOutboxSync _sync;
    private readonly IOutboxStore _store;
    private readonly IConnectivity _connectivity;
    private readonly TokenSession _session;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly object _timerGate = new();

    private Timer? _timer;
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
    public OutboxSyncCoordinator(
        IOutbox outbox,
        IOutboxSync sync,
        IOutboxStore store,
        IConnectivity connectivity,
        TokenSession session,
        TimeProvider timeProvider)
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

            try
            {
                await _store
                    .DeleteExpiredFailedAsync(
                        _timeProvider.GetUtcNow() - ExpiredFailedAge,
                        cancellationToken)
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
    private void OnTimer() => _ = CheckQueueAsync();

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
}
