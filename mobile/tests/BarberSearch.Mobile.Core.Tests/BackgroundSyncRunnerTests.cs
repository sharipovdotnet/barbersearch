using System.Globalization;
using System.Text.Json;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Фоновый раннер: сессия и владелец, сеть, порядок outbox → delta, приостановка при смене
/// сессии, занятость, бюджет, деградация без исключений и журнал без пользовательских данных.
/// </summary>
/// <remarks>
/// Движки, сеть, владелец, часы и журнал подменены. Сессия настоящая
/// <see cref="TokenSession"/> над подменённым хранилищем пары: так проверяются именно
/// загрузка сессии без UI и смена поколения, а не копия их поведения. Бюджет использует
/// управляемые часы, поэтому четыре минуты проверяются без реального ожидания.
/// </remarks>
public sealed class BackgroundSyncRunnerTests
{
    private static readonly Guid OwnerId = Guid.Parse("f3000000-0000-4000-8000-000000000003");
    private static readonly Guid OtherOwnerId = Guid.Parse("f3000000-0000-4000-8000-000000000004");
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RunAsync_WithoutSession_ReturnsNoSessionWithoutHttp()
    {
        var harness = new RunnerHarness(signedIn: false);

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.NoSession, outcome);
        Assert.Equal(1, harness.TokenStore.Reads);
        Assert.Equal(0, harness.Owner.Calls);
        Assert.Empty(harness.Outbox.SyncTriggers);
        Assert.Empty(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_TokenStoreUnreadable_ReturnsNoSessionWithoutHttp()
    {
        var harness = new RunnerHarness(signedIn: false);
        harness.TokenStore.ThrowOnRead = true;

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.NoSession, outcome);
        Assert.Empty(harness.Outbox.SyncTriggers);
        Assert.Empty(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_WithStoredSession_RunsOutboxThenDeltaAndCompletes()
    {
        var harness = new RunnerHarness(signedIn: true);

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Immediate);

        Assert.Equal(BackgroundSyncOutcome.Completed, outcome);
        Assert.Equal(["outbox", "delta"], harness.Log.Calls);
        Assert.Equal([OutboxSyncTrigger.BackgroundTimer], harness.Outbox.SyncTriggers);
        Assert.Equal([DeltaSyncTrigger.Background], harness.Delta.SyncTriggers);
        Assert.Empty(harness.Outbox.RequestTriggers);
        Assert.Empty(harness.Delta.RequestTriggers);
        Assert.Equal(1, harness.TokenStore.Reads);
        Assert.True(harness.Owner.Calls >= 2);
    }

    [Fact]
    public async Task RunAsync_LocalDataUnavailable_ReturnsStorageUnavailableWithoutEngines()
    {
        var harness = new RunnerHarness(
            signedIn: true,
            localData: new RunnerLocalData(LocalDataState.KeyMissing));

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.StorageUnavailable, outcome);
        Assert.Empty(harness.Outbox.SyncTriggers);
        Assert.Empty(harness.Delta.SyncTriggers);
        Assert.Equal(1, harness.Owner.Calls);

        var diagnostic = Assert.Single(harness.Diagnostics.Events);

        Assert.Equal("background.periodic", diagnostic.Event);
        Assert.Equal("storageUnavailable", diagnostic.Outcome);
        Assert.Null(diagnostic.ErrorCode);
    }

    [Fact]
    public async Task RunAsync_LocalDataThrowsUnavailable_ReturnsStorageUnavailable()
    {
        var harness = new RunnerHarness(
            signedIn: true,
            localData: new RunnerLocalData(LocalDataState.KeyInvalid, throwUnavailable: true));

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Immediate);

        Assert.Equal(BackgroundSyncOutcome.StorageUnavailable, outcome);
        Assert.Empty(harness.Outbox.SyncTriggers);
        Assert.Empty(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_WithoutOwner_ReturnsNoSessionWithoutHttp()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Owner.Owner = null;

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.NoSession, outcome);
        Assert.Equal(1, harness.Owner.Calls);
        Assert.Empty(harness.Outbox.SyncTriggers);
        Assert.Empty(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_WhenOffline_ReturnsOfflineWithoutHttp()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Connectivity.IsOnline = false;

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Connectivity);

        Assert.Equal(BackgroundSyncOutcome.Offline, outcome);
        Assert.Equal(1, harness.Owner.Calls);
        Assert.Empty(harness.Outbox.SyncTriggers);
        Assert.Empty(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_OwnerChangesBeforeOutbox_ReturnsPausedForSessionWithoutEngineCall()
    {
        var harness = new RunnerHarness(signedIn: true);
        var owners = new Queue<Guid?>();
        owners.Enqueue(OwnerId);
        owners.Enqueue(OtherOwnerId);
        harness.Owner.Get = _ => Task.FromResult(owners.Dequeue());

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.PausedForSession, outcome);
        Assert.Empty(owners);
        Assert.Equal(2, harness.Owner.Calls);
        Assert.Empty(harness.Outbox.SyncTriggers);
        Assert.Empty(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_SessionEndedBeforeOutbox_ReturnsPausedForSessionWithoutEngineCall()
    {
        var harness = new RunnerHarness(signedIn: true);
        var calls = 0;
        harness.Owner.Get = async token =>
        {
            calls++;

            if (calls == 2)
            {
                await harness.Session.ClearAsync(token);
            }

            return OwnerId;
        };

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.PausedForSession, outcome);
        Assert.Equal(2, harness.Owner.Calls);
        Assert.Empty(harness.Outbox.SyncTriggers);
        Assert.Empty(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_OwnerChangesDuringOutbox_ReturnsPausedForSessionAndSkipsDelta()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Outbox.Sync = (_, _) =>
        {
            harness.Owner.Owner = OtherOwnerId;

            return Task.FromResult(OutboxResult());
        };

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.PausedForSession, outcome);
        Assert.Single(harness.Outbox.SyncTriggers);
        Assert.Empty(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_SessionEndedDuringOutbox_ReturnsPausedForSessionAndSkipsDelta()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Outbox.Sync = async (_, token) =>
        {
            await harness.Session.ClearAsync(token);

            return OutboxResult();
        };

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.PausedForSession, outcome);
        Assert.Single(harness.Outbox.SyncTriggers);
        Assert.Empty(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_OutboxPausedForSession_ReturnsPausedForSessionWithoutDelta()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Outbox.Sync = (_, _) => Task.FromResult(OutboxResult(paused: true));

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.PausedForSession, outcome);
        Assert.Empty(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_OwnerChangesDuringDelta_ReturnsPausedForSession()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Delta.Sync = (_, _) =>
        {
            harness.Owner.Owner = OtherOwnerId;

            return Task.FromResult(DeltaResult());
        };

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.PausedForSession, outcome);
        Assert.Single(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_SessionEndedDuringDelta_ReturnsPausedForSession()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Delta.Sync = async (_, token) =>
        {
            await harness.Session.ClearAsync(token);

            return DeltaResult();
        };

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.PausedForSession, outcome);
        Assert.Single(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_DeltaPausedForSession_ReturnsPausedForSession()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Delta.Sync = (_, _) => Task.FromResult(DeltaResult(paused: true));

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.PausedForSession, outcome);
    }

    [Fact]
    public async Task RunAsync_WhileAnotherRunIsActive_ReturnsBusyWithoutSecondRun()
    {
        var harness = new RunnerHarness(signedIn: true);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Outbox.Sync = async (_, _) =>
        {
            started.TrySetResult(true);
            await release.Task;

            return OutboxResult();
        };

        var first = harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var second = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.Busy, second);
        Assert.Single(harness.Outbox.SyncTriggers);
        Assert.Empty(harness.Delta.SyncTriggers);

        release.SetResult(true);

        Assert.Equal(BackgroundSyncOutcome.Completed, await first);
        Assert.Single(harness.Outbox.SyncTriggers);
        Assert.Single(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_DefaultBudgetExceeded_ReturnsTimedOut()
    {
        var harness = new RunnerHarness(signedIn: true);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Outbox.Sync = async (_, token) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);

            return OutboxResult();
        };
        using var caller = new CancellationTokenSource();

        var run = harness.Runner.RunAsync(BackgroundSyncReason.Periodic, caller.Token);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        harness.Clock.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(1));

        var outcome = await run;

        Assert.Equal(BackgroundSyncOutcome.TimedOut, outcome);
        Assert.False(caller.IsCancellationRequested);
        Assert.Empty(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_CustomBudget_DoesNotTimeOutBeforeBudgetAndTimesOutAfter()
    {
        var harness = new RunnerHarness(signedIn: true, budget: TimeSpan.FromSeconds(30));
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Outbox.Sync = async (_, token) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);

            return OutboxResult();
        };

        var run = harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        harness.Clock.Advance(TimeSpan.FromSeconds(29));

        Assert.False(run.IsCompleted);

        harness.Clock.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(BackgroundSyncOutcome.TimedOut, await run);
    }

    [Fact]
    public async Task RunAsync_CallerTokenCancelled_PropagatesCancellation()
    {
        var harness = new RunnerHarness(signedIn: true);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Outbox.Sync = async (_, token) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);

            return OutboxResult();
        };
        using var caller = new CancellationTokenSource();

        var run = harness.Runner.RunAsync(BackgroundSyncReason.Periodic, caller.Token);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        caller.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await run);
        Assert.Empty(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_OutboxStillPending_ReturnsDeferredAfterDelta()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Outbox.Sync = (_, _) => Task.FromResult(OutboxResult(pending: 2));

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.Deferred, outcome);
        Assert.Single(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_DeltaHasFailedResources_ReturnsDeferred()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Delta.Sync = (_, _) => Task.FromResult(DeltaResult(failed: 1));

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.Deferred, outcome);
    }

    [Fact]
    public async Task RunAsync_DeltaUnavailable_ReturnsDeferredWithoutFailing()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Delta.Sync = (_, _) => Task.FromResult(DeltaResult(unavailable: true));

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.Deferred, outcome);
    }

    [Fact]
    public async Task RunAsync_OutboxReportsOffline_ReturnsOfflineWithoutDelta()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Outbox.Sync = (_, _) => Task.FromResult(OutboxResult(offline: true));

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.Offline, outcome);
        Assert.Empty(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_DeltaReportsOffline_ReturnsOffline()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Delta.Sync = (_, _) => Task.FromResult(DeltaResult(offline: true));

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.Offline, outcome);
    }

    [Fact]
    public async Task RunAsync_OutboxThrows_ReturnsFailedWithoutThrowing()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Outbox.Sync = (_, _) => throw new InvalidOperationException("secret-failure-text");

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.Failed, outcome);
        Assert.Empty(harness.Delta.SyncTriggers);
    }

    [Fact]
    public async Task RunAsync_FailureWithSecretText_RecordsOnlyAllowedFields()
    {
        var harness = new RunnerHarness(signedIn: true);
        harness.Outbox.Sync = (_, _) => throw new InvalidOperationException(
            "access-secret-token refresh-secret-token user@example.com "
            + OwnerId.ToString("N", CultureInfo.InvariantCulture));

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.Failed, outcome);

        var diagnostic = Assert.Single(harness.Diagnostics.Events);

        Assert.Equal("background.periodic", diagnostic.Event);
        Assert.Equal("failed", diagnostic.Outcome);
        Assert.Null(diagnostic.Resource);
        Assert.Null(diagnostic.OperationId);
        Assert.Null(diagnostic.OperationKind);
        Assert.Null(diagnostic.HttpStatus);
        Assert.Null(diagnostic.ErrorCode);
        Assert.Null(diagnostic.Count);

        var json = JsonSerializer.Serialize(diagnostic);

        Assert.DoesNotContain("access-secret-token", json, StringComparison.Ordinal);
        Assert.DoesNotContain("refresh-secret-token", json, StringComparison.Ordinal);
        Assert.DoesNotContain("user@example.com", json, StringComparison.Ordinal);
        Assert.DoesNotContain(
            OwnerId.ToString("N", CultureInfo.InvariantCulture),
            json,
            StringComparison.Ordinal);
        Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunAsync_Completing_LeavesNoTimersOrSubscriptions()
    {
        var harness = new RunnerHarness(signedIn: true);

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Immediate);

        Assert.Equal(BackgroundSyncOutcome.Completed, outcome);
        Assert.Equal(0, harness.Connectivity.SubscriberCount);
        Assert.Equal(0, harness.Clock.ScheduledTimerCount);

        harness.Clock.Advance(TimeSpan.FromHours(1));

        Assert.Single(harness.Outbox.SyncTriggers);
        Assert.Single(harness.Delta.SyncTriggers);
        Assert.Empty(harness.Outbox.RequestTriggers);
        Assert.Empty(harness.Delta.RequestTriggers);
    }

    [Fact]
    public async Task RunAsync_WithoutDiagnostics_CompletesWithoutRecording()
    {
        var harness = new RunnerHarness(signedIn: true, withDiagnostics: false);

        var outcome = await harness.Runner.RunAsync(BackgroundSyncReason.Periodic);

        Assert.Equal(BackgroundSyncOutcome.Completed, outcome);
        Assert.Empty(harness.Diagnostics.Events);
    }

    private static OutboxSyncResult OutboxResult(
        bool offline = false,
        bool paused = false,
        int pending = 0) =>
        new(offline, paused, 0, 0, pending);

    private static DeltaSyncResult DeltaResult(
        bool offline = false,
        bool paused = false,
        int failed = 0,
        bool unavailable = false) =>
        new(offline, paused, 0, failed, 0, 0, unavailable);

    /// <summary>
    /// Сборка раннера с подменёнными движками, сетью, владельцем, часами и журналом.
    /// </summary>
    private sealed class RunnerHarness
    {
        public RunnerHarness(
            bool signedIn = true,
            DateTimeOffset? now = null,
            TimeSpan? budget = null,
            bool withDiagnostics = true,
            ILocalDataInitializer? localData = null)
        {
            Clock = new RunnerClock(now ?? Start);
            TokenStore = new RunnerTokenStore();

            if (signedIn)
            {
                TokenStore.Tokens = new StoredTokens("access-secret-token", "refresh-secret-token");
            }

            Session = new TokenSession(TokenStore);
            Owner = new RunnerOwnerProvider(OwnerId);
            Outbox = new RunnerOutboxSync(Log);
            Delta = new RunnerDeltaSync(Log);

            Runner = new BackgroundSyncRunner(
                Session,
                Connectivity,
                Outbox,
                Delta,
                Owner,
                Clock,
                withDiagnostics ? Diagnostics : null,
                budget,
                localData);
        }

        public CallLog Log { get; } = new();

        public RunnerTokenStore TokenStore { get; }

        public TokenSession Session { get; }

        public RunnerConnectivity Connectivity { get; } = new();

        public RunnerOwnerProvider Owner { get; }

        public RunnerOutboxSync Outbox { get; }

        public RunnerDeltaSync Delta { get; }

        public RunnerClock Clock { get; }

        public RunnerDiagnostics Diagnostics { get; } = new();

        public BackgroundSyncRunner Runner { get; }
    }

    /// <summary>
    /// Порядок вызовов движков: outbox обязан идти раньше delta.
    /// </summary>
    private sealed class CallLog
    {
        private readonly object _gate = new();
        private readonly List<string> _calls = [];

        public IReadOnlyList<string> Calls
        {
            get
            {
                lock (_gate)
                {
                    return [.. _calls];
                }
            }
        }

        public void Add(string call)
        {
            lock (_gate)
            {
                _calls.Add(call);
            }
        }
    }

    private sealed class RunnerTokenStore : ITokenStore
    {
        public StoredTokens? Tokens { get; set; }

        public bool ThrowOnRead { get; set; }

        public int Reads { get; private set; }

        public Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default)
        {
            Reads++;

            if (ThrowOnRead)
            {
                throw new InvalidOperationException("secret-token-store-failure");
            }

            return Task.FromResult(Tokens);
        }

        public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
        {
            Tokens = tokens;

            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Tokens = null;

            return Task.CompletedTask;
        }
    }

    private sealed class RunnerConnectivity : IConnectivity
    {
        public bool IsOnline { get; set; } = true;

        public event EventHandler? Changed;

        public int SubscriberCount => Changed?.GetInvocationList().Length ?? 0;

        public void Raise(bool isOnline)
        {
            IsOnline = isOnline;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class RunnerOwnerProvider : IOutboxOwnerProvider
    {
        public RunnerOwnerProvider(Guid? owner)
        {
            Owner = owner;
            Get = _ => Task.FromResult(Owner);
        }

        public Guid? Owner { get; set; }

        public int Calls { get; private set; }

        public Func<CancellationToken, Task<Guid?>> Get { get; set; }

        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default)
        {
            Calls++;

            return Get(cancellationToken);
        }
    }

    private sealed class RunnerOutboxSync(CallLog log) : IOutboxSync
    {
        public List<OutboxSyncTrigger> SyncTriggers { get; } = [];

        public List<OutboxSyncTrigger> RequestTriggers { get; } = [];

        public Func<OutboxSyncTrigger, CancellationToken, Task<OutboxSyncResult>> Sync { get; set; } =
            (_, _) => Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));

        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default)
        {
            lock (SyncTriggers)
            {
                SyncTriggers.Add(trigger);
            }

            log.Add("outbox");

            return Sync(trigger, cancellationToken);
        }

        public void RequestSync(OutboxSyncTrigger trigger)
        {
            lock (RequestTriggers)
            {
                RequestTriggers.Add(trigger);
            }
        }
    }

    private sealed class RunnerDeltaSync(CallLog log) : IDeltaSync
    {
        public List<DeltaSyncTrigger> SyncTriggers { get; } = [];

        public List<DeltaSyncTrigger> RequestTriggers { get; } = [];

        public Func<DeltaSyncTrigger, CancellationToken, Task<DeltaSyncResult>> Sync { get; set; } =
            (_, _) => Task.FromResult(new DeltaSyncResult(false, false, 0, 0, 0, 0));

        public Task<DeltaSyncResult> SyncAsync(
            DeltaSyncTrigger trigger,
            CancellationToken cancellationToken = default)
        {
            lock (SyncTriggers)
            {
                SyncTriggers.Add(trigger);
            }

            log.Add("delta");

            return Sync(trigger, cancellationToken);
        }

        public void RequestSync(DeltaSyncTrigger trigger)
        {
            lock (RequestTriggers)
            {
                RequestTriggers.Add(trigger);
            }
        }
    }

    private sealed class RunnerDiagnostics : ISyncDiagnostics
    {
        public List<SyncDiagnostic> Events { get; } = [];

        public void Record(SyncDiagnostic diagnostic) => Events.Add(diagnostic);
    }

    /// <summary>
    /// Подменённая проверка локальных данных: возвращает состояние или бросает
    /// <see cref="LocalDataUnavailableException"/>.
    /// </summary>
    private sealed class RunnerLocalData(
        LocalDataState state,
        bool throwUnavailable = false) : ILocalDataInitializer
    {
        public LocalDataState State => state;

        public Task<LocalDataState> InitializeAsync(CancellationToken ct = default) =>
            throwUnavailable
                ? Task.FromException<LocalDataState>(
                    new LocalDataUnavailableException(state, "local data unavailable"))
                : Task.FromResult(state);
    }

    /// <summary>
    /// Часы с управляемыми одноразовыми таймерами: бюджет прогона проверяется без ожидания.
    /// </summary>
    private sealed class RunnerClock(DateTimeOffset now) : TimeProvider
    {
        private readonly object _gate = new();
        private readonly List<RunnerTimer> _timers = [];

        public DateTimeOffset Now { get; private set; } = now;

        public int ScheduledTimerCount
        {
            get
            {
                lock (_gate)
                {
                    return _timers.Count(timer => timer.IsScheduled);
                }
            }
        }

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            var timer = new RunnerTimer(callback, state, Now, period);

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
                Now += delta;
                target = Now;
            }

            while (true)
            {
                RunnerTimer? due;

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

    private sealed class RunnerTimer : ITimer
    {
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private readonly TimeSpan _period;

        public RunnerTimer(TimerCallback callback, object? state, DateTimeOffset now, TimeSpan period)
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

            NextDue += dueTime;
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

            NextDue += _period;
        }

        public void Invoke() => _callback(_state);

        public void Dispose() => IsScheduled = false;

        public ValueTask DisposeAsync()
        {
            Dispose();

            return ValueTask.CompletedTask;
        }
    }
}
