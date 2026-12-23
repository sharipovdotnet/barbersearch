using System.Reflection;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Media;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Диагностический экран локальных данных: состояния, счётчики, медиа-статистика, отложенный
/// сброс и отсутствие идентификаторов/URL в показываемых строках.
/// </summary>
/// <remarks>
/// <para>
/// Проверки идут через настоящие <see cref="OfflineMetrics"/> и <see cref="OutboxText"/>, поэтому
/// тексты и агрегаты совпадают с боевыми. Хранилища и медиа заменены фейками; MAUI в Core-тестах
/// не используется.
/// </para>
/// <para>
/// Состояние и флаг сброса проверяются и по инициализатору, и по <see cref="ILocalDataResetStore"/>:
/// экран должен показывать отложенный сброс, даже если инициализатор ещё держит прежнее состояние.
/// </para>
/// </remarks>
public sealed class OfflineStatusViewModelTests
{
    private static readonly Guid OwnerId = Guid.Parse("9eb50000-0000-4000-8000-000000000001");
    private static readonly Guid BookingId = Guid.Parse("9eb50000-0000-4000-8000-0000000000d1");
    private static readonly Guid OperationId = Guid.Parse("9eb50000-0000-4000-8000-0000000000e1");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private const string WarningKey = "Локальные данные недоступны. Офлайн-режим отключён.";
    private const string NextStartKey = "Локальные данные будут сброшены при следующем запуске приложения.";
    private const string ResetConfirmationKey = "Неотправленные изменения будут потеряны.";
    private const string ResetFailureKey = "Не удалось запросить сброс локальных данных. Попробуйте ещё раз.";

    [Fact]
    public async Task InitializeAsync_Ready_ShowsReadyAndNoReset()
    {
        var resetStore = new InMemoryLocalDataResetStore();
        var viewModel = new OfflineStatusViewModel(
            localData: new FakeLocalDataInitializer { State = LocalDataState.Ready },
            resetService: CreateResetService(resetStore));

        await viewModel.InitializeAsync();

        Assert.Equal("Ready", viewModel.LocalDataStateName);
        Assert.False(viewModel.IsLocalDataUnavailable);
        Assert.False(viewModel.HasLocalDataStateText);
        Assert.False(viewModel.ShowResetAction);
        Assert.False(viewModel.HasResetNotice);
    }

    [Fact]
    public async Task InitializeAsync_Migrating_ShowsLoadingAndNoReset()
    {
        var viewModel = new OfflineStatusViewModel(
            localData: new FakeLocalDataInitializer { State = LocalDataState.Migrating },
            resetService: CreateResetService(new InMemoryLocalDataResetStore()));

        await viewModel.InitializeAsync();

        Assert.Equal("Migrating", viewModel.LocalDataStateName);
        Assert.True(viewModel.IsLocalDataUnavailable);
        Assert.Equal(Loc.T("Загрузка…"), viewModel.LocalDataStateText);
        Assert.False(viewModel.ShowResetAction);
    }

    [Theory]
    [InlineData(LocalDataState.KeyMissing)]
    [InlineData(LocalDataState.KeyInvalid)]
    [InlineData(LocalDataState.StorageUnavailable)]
    public async Task InitializeAsync_UnavailableState_ExplainsOfflineDisabledAndOffersReset(
        LocalDataState state)
    {
        var viewModel = new OfflineStatusViewModel(
            localData: new FakeLocalDataInitializer { State = state },
            resetService: CreateResetService(new InMemoryLocalDataResetStore()));

        await viewModel.InitializeAsync();

        Assert.Equal(state.ToString(), viewModel.LocalDataStateName);
        Assert.True(viewModel.IsLocalDataUnavailable);
        Assert.Equal(Loc.T(WarningKey), viewModel.LocalDataStateText);
        Assert.True(viewModel.ShowResetAction);
    }

    [Fact]
    public async Task InitializeAsync_ResetPending_ShowsNextStartMessage()
    {
        var viewModel = new OfflineStatusViewModel(
            localData: new FakeLocalDataInitializer { State = LocalDataState.ResetPending });

        await viewModel.InitializeAsync();

        Assert.Equal("ResetPending", viewModel.LocalDataStateName);
        Assert.True(viewModel.IsLocalDataUnavailable);
        Assert.True(viewModel.IsResetPending);
        Assert.True(viewModel.HasResetNotice);
        Assert.Equal(Loc.T(NextStartKey), viewModel.ResetNoticeText);
        Assert.False(viewModel.HasLocalDataStateText);
        Assert.False(viewModel.ShowResetAction);
    }

    [Fact]
    public async Task InitializeAsync_ResetFlagPending_StateBecomesResetPending()
    {
        var resetStore = new InMemoryLocalDataResetStore(pending: true);
        var viewModel = new OfflineStatusViewModel(
            localData: new FakeLocalDataInitializer { State = LocalDataState.Ready },
            resetService: CreateResetService(resetStore));

        await viewModel.InitializeAsync();

        Assert.Equal("ResetPending", viewModel.LocalDataStateName);
        Assert.True(viewModel.IsResetPending);
        Assert.True(viewModel.HasResetNotice);
    }

    [Fact]
    public async Task InitializeAsync_OutboxStatuses_CountsByStatus()
    {
        var outbox = new FakeOutbox();
        outbox.Operations.Add(Operation(OutboxOperationStatus.Pending));
        outbox.Operations.Add(Operation(OutboxOperationStatus.Pending));
        outbox.Operations.Add(Operation(OutboxOperationStatus.InFlight));
        outbox.Operations.Add(Operation(OutboxOperationStatus.Failed));
        outbox.Operations.Add(Operation(OutboxOperationStatus.Failed));
        outbox.Operations.Add(Operation(OutboxOperationStatus.Failed));
        outbox.Operations.Add(Operation(OutboxOperationStatus.Conflict));
        var viewModel = new OfflineStatusViewModel(outbox: outbox);

        await viewModel.InitializeAsync();

        Assert.Equal(2, viewModel.PendingCount);
        Assert.Equal(1, viewModel.InFlightCount);
        Assert.Equal(3, viewModel.FailedCount);
        Assert.Equal(1, viewModel.ConflictCount);
        Assert.Equal(7, viewModel.QueueTotalCount);
        Assert.True(viewModel.HasQueueItems);
        Assert.False(viewModel.IsQueueEmpty);
        Assert.Equal(
            $"{OutboxText.Status(OutboxOperationStatus.Pending)}: 2",
            viewModel.PendingText);
        Assert.Equal(
            $"{OutboxText.Status(OutboxOperationStatus.InFlight)}: 1",
            viewModel.InFlightText);
        Assert.Equal(
            $"{OutboxText.Status(OutboxOperationStatus.Failed)}: 3",
            viewModel.FailedText);
        Assert.Equal(
            $"{OutboxText.Status(OutboxOperationStatus.Conflict)}: 1",
            viewModel.ConflictText);
    }

    [Fact]
    public async Task InitializeAsync_NoOperations_ShowsSafeEmptyQueue()
    {
        var viewModel = new OfflineStatusViewModel(outbox: new FakeOutbox());

        await viewModel.InitializeAsync();

        Assert.Equal(0, viewModel.QueueTotalCount);
        Assert.False(viewModel.HasQueueItems);
        Assert.True(viewModel.IsQueueEmpty);
        Assert.Equal(Loc.T("Очередь пуста"), viewModel.QueueEmptyText);
    }

    [Fact]
    public async Task InitializeAsync_MediaStats_ShowsEntriesAndBytes()
    {
        var media = new FakeMediaCache
        {
            Stats = new MediaCacheStats(3, 512, 1024, 10, 20, 30),
        };
        var viewModel = new OfflineStatusViewModel(mediaCache: media);

        await viewModel.InitializeAsync();

        Assert.Equal(3, viewModel.MediaEntries);
        Assert.Equal(512L, viewModel.MediaBytes);
        Assert.Equal(1024L, viewModel.MediaMaxBytes);
        Assert.Contains("3", viewModel.MediaSummaryText);
        Assert.Contains("512", viewModel.MediaSummaryText);
    }

    [Fact]
    public async Task InitializeAsync_MetricsSnapshot_ShowsProcessAggregates()
    {
        var metrics = new OfflineMetrics();
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Outbox,
            "Outbox.Operation",
            Outcome: "success"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Outbox,
            "Outbox.Operation",
            Outcome: "error"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Outbox,
            "Outbox.Operation",
            Outcome: "conflict"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Delta,
            "Delta.Run",
            Outcome: "failed"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Media,
            "Media.Cache",
            Outcome: "hit"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Media,
            "Media.Cache",
            Outcome: "miss"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Media,
            "Media.Evict",
            Count: 2));
        var viewModel = new OfflineStatusViewModel(metrics: metrics);

        await viewModel.InitializeAsync();

        Assert.True(viewModel.HasMetrics);
        Assert.Equal(1L, viewModel.OutboxSuccessCount);
        Assert.Equal(1L, viewModel.OutboxErrorCount);
        Assert.Equal(1L, viewModel.OutboxConflictCount);
        Assert.Equal(1L, viewModel.DeltaRunCount);
        Assert.Equal(1L, viewModel.DeltaErrorCount);
        Assert.Equal(1L, viewModel.MediaHitCount);
        Assert.Equal(1L, viewModel.MediaMissCount);
        Assert.Equal(2L, viewModel.MediaEvictionCount);
        Assert.Contains("1", viewModel.MetricsSummaryText);
        Assert.Contains("2", viewModel.MetricsSummaryText);
    }

    [Fact]
    public async Task InitializeAsync_NoMetrics_ShowsNoProcessSection()
    {
        var viewModel = new OfflineStatusViewModel();

        await viewModel.InitializeAsync();

        Assert.False(viewModel.HasMetrics);
        Assert.Equal(string.Empty, viewModel.MetricsSummaryText);
        Assert.Equal(0L, viewModel.OutboxSuccessCount);
    }

    [Fact]
    public async Task InitializeAsync_LastErrorCode_UsesLastSafePublicCode()
    {
        var outbox = new FakeOutbox();
        outbox.Operations.Add(Operation(
            OutboxOperationStatus.Failed,
            lastErrorCode: "booking.create.priceChanged"));
        outbox.Operations.Add(Operation(
            OutboxOperationStatus.Failed,
            lastErrorCode: "https://evil.example/secret"));
        var viewModel = new OfflineStatusViewModel(outbox: outbox);

        await viewModel.InitializeAsync();

        Assert.Equal("booking.create.priceChanged", viewModel.LastErrorCode);
        Assert.True(viewModel.HasLastError);
    }

    [Fact]
    public async Task InitializeAsync_LastErrorCodeUrlOnly_HidesError()
    {
        var outbox = new FakeOutbox();
        outbox.Operations.Add(Operation(
            OutboxOperationStatus.Failed,
            lastErrorCode: "https://evil.example/secret"));
        var viewModel = new OfflineStatusViewModel(outbox: outbox);

        await viewModel.InitializeAsync();

        Assert.Null(viewModel.LastErrorCode);
        Assert.False(viewModel.HasLastError);
    }

    [Fact]
    public async Task InitializeAsync_ConflictWithoutLastError_UsesConflictCode()
    {
        var outbox = new FakeOutbox();
        outbox.Operations.Add(Operation(
            OutboxOperationStatus.Conflict,
            conflictCode: "booking.create.priceChanged"));
        var viewModel = new OfflineStatusViewModel(outbox: outbox);

        await viewModel.InitializeAsync();

        Assert.Equal("booking.create.priceChanged", viewModel.LastErrorCode);
        Assert.True(viewModel.HasLastError);
    }

    [Fact]
    public async Task InitializeAsync_OutboxFailure_ShowsSafeEmptyQueue()
    {
        var viewModel = new OfflineStatusViewModel(outbox: new FakeOutbox { Throws = true });

        await viewModel.InitializeAsync();

        Assert.Equal(0, viewModel.QueueTotalCount);
        Assert.True(viewModel.IsQueueEmpty);
        Assert.Null(viewModel.LastErrorCode);
    }

    [Fact]
    public async Task InitializeAsync_MediaFailure_ShowsSafeEmptyMedia()
    {
        var viewModel = new OfflineStatusViewModel(
            mediaCache: new FakeMediaCache { Throws = true });

        await viewModel.InitializeAsync();

        Assert.Equal(0, viewModel.MediaEntries);
        Assert.Equal(0L, viewModel.MediaBytes);
        Assert.Contains("0 B", viewModel.MediaSummaryText);
    }

    [Fact]
    public async Task ResetLocalDataCommand_Confirmed_RequestsResetAndShowsNextStart()
    {
        var resetStore = new InMemoryLocalDataResetStore();
        var media = new FakeMediaCache
        {
            Stats = new MediaCacheStats(2, 512, 1024, 1, 2, 3),
        };
        var viewModel = new OfflineStatusViewModel(
            localData: new FakeLocalDataInitializer { State = LocalDataState.KeyMissing },
            resetService: CreateResetService(resetStore),
            mediaCache: media);
        await viewModel.InitializeAsync();

        Assert.Equal(Loc.T(ResetConfirmationKey), viewModel.ResetConfirmationText);
        Assert.True(viewModel.ShowResetAction);
        Assert.Equal(2, viewModel.MediaEntries);

        await viewModel.ResetLocalDataCommand.ExecuteAsync(null);

        Assert.True(resetStore.IsPending);
        Assert.True(viewModel.IsResetPending);
        Assert.Equal("ResetPending", viewModel.LocalDataStateName);
        Assert.True(viewModel.HasResetNotice);
        Assert.Equal(Loc.T(NextStartKey), viewModel.ResetNoticeText);
        Assert.False(viewModel.ShowResetAction);
        Assert.Null(viewModel.ActionErrorText);
        Assert.Equal(1, media.ClearCalls);
        Assert.Equal(0, viewModel.MediaEntries);
        Assert.Equal(0L, viewModel.MediaBytes);
    }

    [Fact]
    public async Task ResetLocalDataCommand_NotOffered_DoesNotSetFlag()
    {
        var resetStore = new InMemoryLocalDataResetStore();
        var viewModel = new OfflineStatusViewModel(
            localData: new FakeLocalDataInitializer { State = LocalDataState.Ready },
            resetService: CreateResetService(resetStore));
        await viewModel.InitializeAsync();

        Assert.False(viewModel.ShowResetAction);

        await viewModel.ResetLocalDataCommand.ExecuteAsync(null);

        Assert.False(resetStore.IsPending);
        Assert.False(viewModel.IsResetPending);
    }

    [Fact]
    public async Task ResetLocalDataCommand_RequestFails_ShowsActionErrorAndKeepsResetOffered()
    {
        var resetStore = new ThrowingResetStore();
        var viewModel = new OfflineStatusViewModel(
            localData: new FakeLocalDataInitializer { State = LocalDataState.KeyMissing },
            resetService: CreateResetService(resetStore));
        await viewModel.InitializeAsync();

        await viewModel.ResetLocalDataCommand.ExecuteAsync(null);

        Assert.Equal(1, resetStore.SetCalls);
        Assert.False(resetStore.IsPending);
        Assert.False(viewModel.IsResetPending);
        Assert.True(viewModel.HasActionError);
        Assert.Equal(Loc.T(ResetFailureKey), viewModel.ActionErrorText);
        Assert.Equal("KeyMissing", viewModel.LocalDataStateName);
        Assert.True(viewModel.ShowResetAction);
    }

    [Fact]
    public async Task InitializeAsync_NoDependencies_ShowsSafeDefaults()
    {
        var viewModel = new OfflineStatusViewModel();

        await viewModel.InitializeAsync();

        Assert.Equal("Migrating", viewModel.LocalDataStateName);
        Assert.True(viewModel.IsLocalDataUnavailable);
        Assert.False(viewModel.ShowResetAction);
        Assert.False(viewModel.HasResetNotice);
        Assert.True(viewModel.IsQueueEmpty);
        Assert.Equal(0, viewModel.MediaEntries);
        Assert.Equal(0L, viewModel.MediaBytes);
        Assert.False(viewModel.HasMetrics);
    }

    [Fact]
    public async Task InitializeAsync_OperationIdentifiersAndPayload_AreNotShown()
    {
        const string url = "https://evil.example/secret-photo.jpg";
        const string customerName = "secret-customer-name";
        const string phone = "+79990000000";
        const string email = "secret@example.test";
        var outbox = new FakeOutbox();
        outbox.Operations.Add(Operation(
            OutboxOperationStatus.Conflict,
            lastErrorCode: "booking.create.priceChanged",
            operationId: OperationId,
            ownerId: OwnerId,
            entityKey: OutboxEntityKeys.Booking(BookingId),
            payloadJson: $"{{\"url\":\"{url}\",\"customerName\":\"{customerName}\",\"phone\":\"{phone}\",\"email\":\"{email}\"}}"));
        var viewModel = new OfflineStatusViewModel(
            outbox: outbox,
            mediaCache: new FakeMediaCache
            {
                Stats = new MediaCacheStats(1, 512, 1024, 1, 2, 3),
            });

        await viewModel.InitializeAsync();

        var displayed = typeof(OfflineStatusViewModel)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.PropertyType == typeof(string))
            .Select(property => property.GetValue(viewModel) as string)
            .Where(value => !string.IsNullOrEmpty(value))
            .ToList();

        Assert.NotEmpty(displayed);

        foreach (var text in displayed)
        {
            var safeText = text!;

            Assert.False(safeText.Contains(OperationId.ToString("D"), StringComparison.OrdinalIgnoreCase));
            Assert.False(safeText.Contains(OperationId.ToString("N"), StringComparison.OrdinalIgnoreCase));
            Assert.False(safeText.Contains(BookingId.ToString("D"), StringComparison.OrdinalIgnoreCase));
            Assert.False(safeText.Contains(OwnerId.ToString("D"), StringComparison.OrdinalIgnoreCase));
            Assert.False(safeText.Contains(url, StringComparison.OrdinalIgnoreCase));
            Assert.False(safeText.Contains(customerName, StringComparison.OrdinalIgnoreCase));
            Assert.False(safeText.Contains(phone, StringComparison.OrdinalIgnoreCase));
            Assert.False(safeText.Contains(email, StringComparison.OrdinalIgnoreCase));
        }

        Assert.Equal("booking.create.priceChanged", viewModel.LastErrorCode);
    }

    private static LocalDataResetService CreateResetService(ILocalDataResetStore store) =>
        new(
            new LocalDataPaths(
                Path.Combine(Path.GetTempPath(), "offline-status-" + Guid.NewGuid().ToString("N"))),
            new InMemoryLocalDataKeyStore(),
            store);

    private static OutboxOperation Operation(
        OutboxOperationStatus status,
        string? lastErrorCode = null,
        Guid? operationId = null,
        Guid? ownerId = null,
        string? entityKey = null,
        string? payloadJson = null,
        string? conflictCode = null)
    {
        IReadOnlyList<string> errorCodes = lastErrorCode is null
            ? Array.Empty<string>()
            : new[] { lastErrorCode! };

        return new(
            operationId ?? Guid.NewGuid(),
            ownerId ?? OwnerId,
            OutboxOperationKind.CreateBooking,
            entityKey ?? OutboxEntityKeys.BookingDraft(Guid.NewGuid()),
            payloadJson ?? "{}",
            "key-" + Guid.NewGuid().ToString("N"),
            status,
            0,
            Now,
            Now,
            null,
            null,
            lastErrorCode,
            errorCodes,
            conflictCode is null
                ? null
                : new OutboxConflict(conflictCode, "bookings", BookingId, null, false, null));
    }

    /// <summary>
    /// Подменённый инициализатор локальных баз.
    /// </summary>
    private sealed class FakeLocalDataInitializer : ILocalDataInitializer
    {
        public LocalDataState State { get; set; } = LocalDataState.Ready;

        public Task<LocalDataState> InitializeAsync(CancellationToken ct = default) =>
            Task.FromResult(State);
    }

    /// <summary>
    /// Подменённая очередь: отдаёт заданные строки или падает на чтении.
    /// </summary>
    private sealed class FakeOutbox : IOutbox
    {
        public List<OutboxOperation> Operations { get; } = [];

        public bool Throws { get; init; }

        public Task<OutboxEnqueueResult> EnqueueAsync(
            OutboxEnqueueRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест диагностики не ставит операции.");

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            CancellationToken cancellationToken = default) =>
            Throws
                ? throw new InvalidOperationException("Сбой чтения очереди.")
                : Task.FromResult<IReadOnlyList<OutboxOperation>>([.. Operations]);

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            OutboxOperationKind kind,
            string? entityKey = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OutboxOperation>>(
                Operations
                    .Where(operation => operation.Kind == kind
                        && (entityKey is null || operation.EntityKey == entityKey))
                    .ToList());

        public Task<bool> RetryAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест диагностики не повторяет операции.");

        public Task<bool> DeleteAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест диагностики не удаляет операции.");

        public Task<int> CountUnsentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Operations.Count);

        public Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест диагностики не очищает очередь.");
    }

    /// <summary>
    /// Подменённый медиа-кэш: отдаёт заданную статистику или падает на чтении.
    /// </summary>
    private sealed class FakeMediaCache : IMediaCache
    {
        public MediaCacheStats Stats { get; set; } = new(0, 0, 0, 0, 0, 0);

        public bool Throws { get; init; }

        public int ClearCalls { get; private set; }

        public Task<MediaCacheEntry?> GetAsync(string url, CancellationToken ct = default) =>
            throw new NotSupportedException("Тест диагностики не читает медиа.");

        public Task PrefetchAsync(IReadOnlyList<string> urls, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task InvalidateAsync(string url, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<MediaCacheStats> GetStatsAsync(CancellationToken ct = default) =>
            Throws
                ? throw new InvalidOperationException("Сбой чтения медиа-кэша.")
                : Task.FromResult(Stats);

        public Task ClearAsync(CancellationToken ct = default)
        {
            ClearCalls++;

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Флаг сброса, который падает только на установке: экран должен показать ошибку, а не упасть.
    /// </summary>
    private sealed class ThrowingResetStore : ILocalDataResetStore
    {
        public bool IsPending { get; private set; }

        public int SetCalls { get; private set; }

        public Task<bool> IsResetPendingAsync(CancellationToken ct = default) =>
            Task.FromResult(IsPending);

        public Task SetResetPendingAsync(CancellationToken ct = default)
        {
            SetCalls++;

            throw new InvalidOperationException("Сбой установки флага сброса.");
        }

        public Task ClearResetPendingAsync(CancellationToken ct = default)
        {
            IsPending = false;

            return Task.CompletedTask;
        }
    }
}
