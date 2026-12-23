using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Координатор delta на переднем плане: триггеры старт/возврат/сеть/очередь/таймер, сессия,
/// передний и фоновый режим, подписки и освобождение.
/// </summary>
/// <remarks>
/// Движок, планировщик, сеть и события очереди подменены. Сессия настоящая
/// <see cref="TokenSession"/>: события входа и завершения проверяются на ней, а не на копии
/// поведения. Таймер использует тестовый <see cref="TimeProvider"/>, поэтому пять минут
/// проверяются без реального ожидания.
/// </remarks>
public sealed class DeltaSyncCoordinatorTests
{
    private static readonly Guid OwnerId = Guid.Parse("f3000000-0000-4000-8000-000000000001");
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task StartAsync_WithSession_RequestsDeltaSchedulesPeriodicAndStartsTimer()
    {
        var harness = new CoordinatorHarness(Start, signedIn: true);

        await harness.Coordinator.StartAsync();

        Assert.Equal([DeltaSyncTrigger.AppStart], harness.Sync.Triggers);
        Assert.Equal(1, harness.Scheduler.EnsurePeriodicCalls);
        Assert.Equal(1, harness.Connectivity.SubscriberCount);

        harness.Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(
            [DeltaSyncTrigger.AppStart, DeltaSyncTrigger.ForegroundTimer],
            harness.Sync.Triggers);
    }

    [Fact]
    public async Task StartAsync_WithoutSession_DoesNotSchedulePeriodicWorkOrStartTimer()
    {
        var harness = new CoordinatorHarness(Start, signedIn: false);

        await harness.Coordinator.StartAsync();

        // Запрос движку делается и без сессии: сам движок вернёт NoSession без HTTP.
        Assert.Equal([DeltaSyncTrigger.AppStart], harness.Sync.Triggers);
        Assert.Equal(0, harness.Scheduler.EnsurePeriodicCalls);

        harness.Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal([DeltaSyncTrigger.AppStart], harness.Sync.Triggers);
    }

    [Fact]
    public async Task StartAsync_CalledTwice_RequestsOnceAndSubscribesOnce()
    {
        var harness = new CoordinatorHarness(Start, signedIn: true);

        await harness.Coordinator.StartAsync();
        await harness.Coordinator.StartAsync();

        Assert.Equal([DeltaSyncTrigger.AppStart], harness.Sync.Triggers);
        Assert.Equal(1, harness.Scheduler.EnsurePeriodicCalls);
        Assert.Equal(1, harness.Connectivity.SubscriberCount);
    }

    [Fact]
    public async Task OnAppResumed_AfterStop_RequestsAppResumeAndRestartsTimer()
    {
        var harness = new CoordinatorHarness(Start, signedIn: true);

        await harness.Coordinator.StartAsync();

        harness.Coordinator.OnAppStopped();

        var immediate = Assert.Single(harness.Scheduler.ImmediateReasons);

        Assert.Equal(BackgroundSyncReason.Immediate, immediate);

        harness.Sync.Clear();
        harness.Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Empty(harness.Sync.Triggers);

        harness.Coordinator.OnAppResumed();

        Assert.Equal([DeltaSyncTrigger.AppResume], harness.Sync.Triggers);

        harness.Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(
            [DeltaSyncTrigger.AppResume, DeltaSyncTrigger.ForegroundTimer],
            harness.Sync.Triggers);
    }

    [Fact]
    public async Task OnAppStopped_WithoutSession_DoesNotRequestImmediateWork()
    {
        var harness = new CoordinatorHarness(Start, signedIn: false);

        await harness.Coordinator.StartAsync();
        harness.Sync.Clear();
        harness.Coordinator.OnAppStopped();

        Assert.Empty(harness.Scheduler.ImmediateReasons);
        Assert.Empty(harness.Sync.Triggers);
    }

    [Fact]
    public async Task ConnectivityChanged_Foreground_RequestsDeltaOnlyWhenOnline()
    {
        var harness = new CoordinatorHarness(Start, signedIn: true);

        await harness.Coordinator.StartAsync();
        harness.Sync.Clear();

        harness.Connectivity.Raise(true);

        Assert.Equal([DeltaSyncTrigger.ConnectivityChanged], harness.Sync.Triggers);

        harness.Sync.Clear();
        harness.Connectivity.Raise(false);

        Assert.Empty(harness.Sync.Triggers);
        Assert.Empty(harness.Scheduler.ImmediateReasons);
    }

    [Fact]
    public async Task ConnectivityChanged_BackgroundWithSession_RequestsImmediateWork()
    {
        var harness = new CoordinatorHarness(Start, signedIn: true);

        await harness.Coordinator.StartAsync();

        harness.Coordinator.OnAppStopped();
        harness.Sync.Clear();

        harness.Connectivity.Raise(true);

        // В фоне движок не запускается напрямую: работу планирует ОС.
        Assert.Empty(harness.Sync.Triggers);
        Assert.Equal(2, harness.Scheduler.ImmediateReasons.Count);
        Assert.Equal(BackgroundSyncReason.Connectivity, harness.Scheduler.ImmediateReasons[1]);
    }

    [Fact]
    public async Task OutboxChanged_Completed_RequestsDeltaAndOtherKindsAreIgnored()
    {
        var harness = new CoordinatorHarness(Start, signedIn: true);

        await harness.Coordinator.StartAsync();
        harness.Sync.Clear();

        harness.Outbox.Raise(OutboxChangeKind.Completed);

        Assert.Equal([DeltaSyncTrigger.OutboxCompleted], harness.Sync.Triggers);

        harness.Outbox.Raise(OutboxChangeKind.Enqueued);
        harness.Outbox.Raise(OutboxChangeKind.Failed);

        Assert.Equal([DeltaSyncTrigger.OutboxCompleted], harness.Sync.Triggers);
    }

    [Fact]
    public async Task SessionEnded_StopsTimerAndCancelsBackgroundWorkWithoutNewRequests()
    {
        var harness = new CoordinatorHarness(Start, signedIn: true);

        await harness.Coordinator.StartAsync();
        harness.Sync.Clear();

        await harness.Session.ClearAsync();

        Assert.Equal(1, harness.Scheduler.CancelCalls);
        Assert.Empty(harness.Sync.Triggers);

        // До нового входа сеть, очередь и возврат в приложение не будят delta.
        harness.Connectivity.Raise(true);
        harness.Outbox.Raise(OutboxChangeKind.Completed);
        harness.Coordinator.OnAppResumed();
        harness.Coordinator.OnAppStopped();

        Assert.Empty(harness.Sync.Triggers);
        Assert.Empty(harness.Scheduler.ImmediateReasons);

        harness.Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Empty(harness.Sync.Triggers);
        Assert.Equal(1, harness.Scheduler.EnsurePeriodicCalls);
    }

    [Fact]
    public async Task SessionStarted_ResumesTimerRequestsDeltaAndSchedulesPeriodicWork()
    {
        var harness = new CoordinatorHarness(Start, signedIn: false);

        await harness.Coordinator.StartAsync();
        harness.Sync.Clear();

        await harness.Session.AdoptAsync(new StoredTokens("access-1", "refresh-1"));

        Assert.Equal(1, harness.Scheduler.EnsurePeriodicCalls);
        Assert.Equal([DeltaSyncTrigger.AppStart], harness.Sync.Triggers);

        harness.Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(
            [DeltaSyncTrigger.AppStart, DeltaSyncTrigger.ForegroundTimer],
            harness.Sync.Triggers);
    }

    [Fact]
    public async Task SessionStarted_AfterSessionEnded_ReschedulesPeriodicWorkAndRestartsTimer()
    {
        var harness = new CoordinatorHarness(Start, signedIn: true);

        await harness.Coordinator.StartAsync();

        var periodic = harness.Scheduler.EnsurePeriodicCalls;

        await harness.Session.ClearAsync();

        Assert.Equal(1, harness.Scheduler.CancelCalls);

        harness.Sync.Clear();
        harness.Scheduler.ClearImmediate();
        harness.Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Empty(harness.Sync.Triggers);

        await harness.Session.AdoptAsync(new StoredTokens("access-2", "refresh-2"));

        Assert.Equal(periodic + 1, harness.Scheduler.EnsurePeriodicCalls);
        Assert.Equal([DeltaSyncTrigger.AppStart], harness.Sync.Triggers);

        harness.Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(
            [DeltaSyncTrigger.AppStart, DeltaSyncTrigger.ForegroundTimer],
            harness.Sync.Triggers);
    }

    [Fact]
    public async Task StopAsync_StopsTimerUnsubscribesAndCancelsScheduler()
    {
        var harness = new CoordinatorHarness(Start, signedIn: true);

        await harness.Coordinator.StartAsync();

        await harness.Coordinator.StopAsync();
        await harness.Coordinator.StopAsync();

        Assert.Equal(1, harness.Scheduler.CancelCalls);
        Assert.Equal(0, harness.Connectivity.SubscriberCount);

        harness.Sync.Clear();
        harness.Clock.Advance(TimeSpan.FromMinutes(5));
        harness.Connectivity.Raise(true);

        Assert.Empty(harness.Sync.Triggers);
        Assert.True(harness.Session.IsAuthenticated);
    }

    [Fact]
    public async Task Dispose_StopsTimerAndUnsubscribesFromEvents()
    {
        var harness = new CoordinatorHarness(Start, signedIn: true);

        await harness.Coordinator.StartAsync();

        harness.Coordinator.Dispose();

        Assert.Equal(0, harness.Connectivity.SubscriberCount);

        harness.Sync.Clear();
        harness.Clock.Advance(TimeSpan.FromMinutes(5));
        harness.Connectivity.Raise(true);
        harness.Coordinator.OnAppResumed();
        harness.Coordinator.OnAppStopped();

        Assert.Empty(harness.Sync.Triggers);
        Assert.Empty(harness.Scheduler.ImmediateReasons);
    }

    /// <summary>
    /// Сборка координатора с подменёнными движком, планировщиком, сетью и событиями очереди.
    /// </summary>
    private sealed class CoordinatorHarness
    {
        public CoordinatorHarness(DateTimeOffset now, bool signedIn)
        {
            Clock = new TimerClock(now);
            Tokens = new FakeTokenStore
            {
                Tokens = signedIn ? new StoredTokens("access-1", "refresh-1") : null,
            };
            Session = new TokenSession(Tokens);
            Coordinator = new DeltaSyncCoordinator(
                Sync,
                Connectivity,
                Session,
                Outbox,
                Scheduler,
                Clock);
        }

        public TimerClock Clock { get; }

        public FakeTokenStore Tokens { get; }

        public TokenSession Session { get; }

        public FakeDeltaSync Sync { get; } = new();

        public CoordinatorConnectivity Connectivity { get; } = new();

        public FakeOutboxEvents Outbox { get; } = new();

        public FakeScheduler Scheduler { get; } = new();

        public DeltaSyncCoordinator Coordinator { get; }
    }

    private sealed class FakeDeltaSync : IDeltaSync
    {
        private readonly object _gate = new();
        private readonly List<DeltaSyncTrigger> _triggers = [];

        public IReadOnlyList<DeltaSyncTrigger> Triggers
        {
            get
            {
                lock (_gate)
                {
                    return [.. _triggers];
                }
            }
        }

        public Task<DeltaSyncResult> SyncAsync(
            DeltaSyncTrigger trigger,
            CancellationToken cancellationToken = default)
        {
            RequestSync(trigger);

            return Task.FromResult(new DeltaSyncResult(false, false, 0, 0, 0, 0));
        }

        public void RequestSync(DeltaSyncTrigger trigger)
        {
            lock (_gate)
            {
                _triggers.Add(trigger);
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _triggers.Clear();
            }
        }
    }

    private sealed class FakeScheduler : IBackgroundSyncScheduler
    {
        private readonly object _gate = new();
        private readonly List<BackgroundSyncReason> _immediate = [];

        public int EnsurePeriodicCalls { get; private set; }

        public int CancelCalls { get; private set; }

        public IReadOnlyList<BackgroundSyncReason> ImmediateReasons
        {
            get
            {
                lock (_gate)
                {
                    return [.. _immediate];
                }
            }
        }

        public Task EnsurePeriodicAsync(CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                EnsurePeriodicCalls++;
            }

            return Task.CompletedTask;
        }

        public Task RequestImmediateAsync(
            BackgroundSyncReason reason,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _immediate.Add(reason);
            }

            return Task.CompletedTask;
        }

        public Task CancelAsync(CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                CancelCalls++;
            }

            return Task.CompletedTask;
        }

        public void ClearImmediate()
        {
            lock (_gate)
            {
                _immediate.Clear();
            }
        }
    }

    private sealed class CoordinatorConnectivity : IConnectivity
    {
        public bool IsOnline { get; private set; } = true;

        public event EventHandler? Changed;

        public int SubscriberCount =>
            Changed?.GetInvocationList().Length ?? 0;

        public void Raise(bool isOnline)
        {
            IsOnline = isOnline;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class FakeOutboxEvents : IOutboxEvents
    {
        public event EventHandler<OutboxChangedEventArgs>? Changed;

        public void Raise(OutboxChangeKind kind)
        {
            var operation = new OutboxOperation(
                Guid.NewGuid(),
                OwnerId,
                OutboxOperationKind.FavoriteSet,
                "barber:owner",
                "{}",
                "key-1",
                OutboxOperationStatus.Pending,
                0,
                Start,
                Start,
                null,
                null,
                null,
                []);

            Changed?.Invoke(this, new OutboxChangedEventArgs(kind, operation));
        }
    }

    /// <summary>
    /// Часы с управляемыми таймерами: продвижение времени вызывает истекающие callbacks.
    /// </summary>
    private sealed class TimerClock(DateTimeOffset now) : TimeProvider
    {
        private readonly object _gate = new();
        private readonly List<FakeTimer> _timers = [];

        public DateTimeOffset Now { get; private set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            var timer = new FakeTimer(callback, state, Now, period);

            lock (_gate)
            {
                _timers.Add(timer);
            }

            timer.Change(dueTime, period);

            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            DateTimeOffset target;

            lock (_gate)
            {
                Now = Now + delta;
                target = Now;
            }

            while (true)
            {
                FakeTimer? due;

                lock (_gate)
                {
                    due = _timers
                        .Where(timer => timer.IsScheduled && timer.NextDue <= target)
                        .OrderBy(timer => timer.NextDue)
                        .FirstOrDefault();
                }

                if (due is null)
                {
                    return;
                }

                due.AdvanceNextDue();
                due.Invoke();
            }
        }
    }

    private sealed class FakeTimer : ITimer
    {
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private readonly TimeSpan _period;

        public FakeTimer(TimerCallback callback, object? state, DateTimeOffset now, TimeSpan period)
        {
            _callback = callback;
            _state = state;
            _period = period;
            NextDue = now;
        }

        public DateTimeOffset NextDue { get; private set; }

        public bool IsScheduled { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime == Timeout.InfiniteTimeSpan)
            {
                IsScheduled = false;

                return true;
            }

            NextDue = NextDue + dueTime;
            IsScheduled = true;

            return true;
        }

        public void AdvanceNextDue()
        {
            if (_period <= TimeSpan.Zero)
            {
                IsScheduled = false;

                return;
            }

            NextDue = NextDue + _period;
        }

        public void Invoke() => _callback(_state);

        public void Dispose()
        {
            IsScheduled = false;
        }

        public ValueTask DisposeAsync()
        {
            Dispose();

            return ValueTask.CompletedTask;
        }
    }
}
