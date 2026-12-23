using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Локальные счётчики офлайн-режима: разбор разрешённых событий и снимок без пользовательских
/// данных.
/// </summary>
public sealed class OfflineMetricsTests
{
    [Fact]
    public void GetSnapshot_BeforeEvents_IsZeroWithoutDurations()
    {
        var metrics = new OfflineMetrics();

        var snapshot = metrics.GetSnapshot();

        Assert.Equal(0, snapshot.OutboxSuccess);
        Assert.Equal(0, snapshot.OutboxErrors);
        Assert.Equal(0, snapshot.OutboxConflicts);
        Assert.Equal(0, snapshot.MediaHits);
        Assert.Equal(0, snapshot.MediaMisses);
        Assert.Equal(0, snapshot.MediaEvictions);
        Assert.Equal(0, snapshot.MigrationSuccess);
        Assert.Equal(0, snapshot.MigrationErrors);
        Assert.Null(snapshot.LastOutboxRunMs);
        Assert.Null(snapshot.LastDeltaRunMs);
        Assert.Null(snapshot.LastMediaMs);
        Assert.Null(snapshot.LastMigrationMs);
        Assert.Null(snapshot.LastMaintenanceMs);
    }

    [Fact]
    public void Record_OutboxEvents_CountSuccessErrorConflictAndRunDuration()
    {
        var metrics = new OfflineMetrics();

        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Outbox,
            "Outbox.Enqueue",
            Outcome: "Enqueued"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Outbox,
            "Outbox.Enqueue",
            Outcome: "StorageUnavailable"));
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
            Outcome: "retry"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Outbox,
            "Outbox.Operation",
            Outcome: "conflict"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Outbox,
            "Outbox.Run",
            Outcome: "completed",
            Count: 3,
            DurationMs: 120));

        var snapshot = metrics.GetSnapshot();

        Assert.Equal(1, snapshot.OutboxEnqueues);
        Assert.Equal(1, snapshot.OutboxEnqueueErrors);
        Assert.Equal(1, snapshot.OutboxSuccess);
        Assert.Equal(2, snapshot.OutboxErrors);
        Assert.Equal(1, snapshot.OutboxConflicts);
        Assert.Equal(120, snapshot.LastOutboxRunMs);
    }

    [Fact]
    public void Record_BookingAndDeltaEvents_CountOutcomesAndLastDuration()
    {
        var metrics = new OfflineMetrics();

        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Booking,
            "Booking.Queued"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Booking,
            "Booking.Sent"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Booking,
            "Booking.Conflict",
            HttpStatus: 409,
            ErrorCode: "booking.add.overlap"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Booking,
            "Booking.Confirmed"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Delta,
            "Delta.Run",
            Outcome: "ok",
            DurationMs: 80));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Delta,
            "Delta.Run",
            Outcome: "failed",
            DurationMs: 90));

        var snapshot = metrics.GetSnapshot();

        Assert.Equal(1, snapshot.BookingQueued);
        Assert.Equal(1, snapshot.BookingSent);
        Assert.Equal(1, snapshot.BookingConflicts);
        Assert.Equal(1, snapshot.BookingConfirmed);
        Assert.Equal(2, snapshot.DeltaRuns);
        Assert.Equal(1, snapshot.DeltaErrors);
        Assert.Equal(90, snapshot.LastDeltaRunMs);
    }

    [Fact]
    public void Record_MediaAndSlotsEvents_CountHitsMissesEvictionsAndFreshness()
    {
        var metrics = new OfflineMetrics();

        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Media,
            "Media.Cache",
            Outcome: "hit",
            DurationMs: 5));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Media,
            "Media.Cache",
            Outcome: "miss",
            DurationMs: 40));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Media,
            "Media.Cache",
            Outcome: "not-cacheable"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Media,
            "Media.Cache",
            Outcome: "too-large"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Media,
            "Media.Evict",
            Outcome: "evicted",
            Count: 2));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Slots,
            "Slots.Cache",
            Outcome: "Fresh"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Slots,
            "Slots.Cache",
            Outcome: "CachedFresh"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Slots,
            "Slots.Cache",
            Outcome: "CachedStale"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Slots,
            "Slots.Cache",
            Outcome: "Unavailable"));

        var snapshot = metrics.GetSnapshot();

        Assert.Equal(1, snapshot.MediaHits);
        Assert.Equal(3, snapshot.MediaMisses);
        Assert.Equal(2, snapshot.MediaEvictions);
        Assert.Equal(40, snapshot.LastMediaMs);
        Assert.Equal(2, snapshot.SlotsFresh);
        Assert.Equal(1, snapshot.SlotsStale);
        Assert.Equal(1, snapshot.SlotsUnavailable);
    }

    [Fact]
    public void Record_LocalDataMaintenanceAndBackground_UpdateCountersAndDurations()
    {
        var metrics = new OfflineMetrics();

        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.LocalData,
            "LocalData.Migration",
            Outcome: "succeeded",
            DurationMs: 25));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.LocalData,
            "LocalData.Migration",
            Outcome: "failed",
            DurationMs: 30));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.LocalData,
            "LocalData.Reset",
            Outcome: "applied"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.LocalData,
            "LocalData.Reset",
            Outcome: "failed"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Maintenance,
            "Maintenance.Cleanup",
            Outcome: "ok",
            Count: 5,
            DurationMs: 45));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Background,
            "Background.Run",
            Outcome: "completed"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Background,
            "Background.Run",
            Outcome: "failed"));

        var snapshot = metrics.GetSnapshot();

        Assert.Equal(1, snapshot.MigrationSuccess);
        Assert.Equal(1, snapshot.MigrationErrors);
        Assert.Equal(30, snapshot.LastMigrationMs);
        Assert.Equal(1, snapshot.LocalDataResets);
        Assert.Equal(1, snapshot.LocalDataResetErrors);
        Assert.Equal(1, snapshot.MaintenanceRuns);
        Assert.Equal(0, snapshot.MaintenanceErrors);
        Assert.Equal(5, snapshot.MaintenanceRemoved);
        Assert.Equal(45, snapshot.LastMaintenanceMs);
        Assert.Equal(2, snapshot.BackgroundRuns);
        Assert.Equal(1, snapshot.BackgroundErrors);
    }

    [Fact]
    public void Record_UnknownAreaOrEvent_IsIgnored()
    {
        var metrics = new OfflineMetrics();

        metrics.Record(new OfflineDiagnostic(
            (OfflineDiagnosticArea)999,
            "Unknown.Event",
            Outcome: "unknown"));
        metrics.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Outbox,
            "Unknown.Event",
            Outcome: "unknown"));

        var snapshot = metrics.GetSnapshot();

        Assert.Equal(0, snapshot.OutboxSuccess);
        Assert.Equal(0, snapshot.OutboxErrors);
        Assert.Equal(0, snapshot.OutboxConflicts);
    }

    [Fact]
    public void Record_ParallelEvents_AllCountersAreConsistent()
    {
        var metrics = new OfflineMetrics();

        Parallel.For(0, 500, _ =>
        {
            metrics.Record(new OfflineDiagnostic(
                OfflineDiagnosticArea.Outbox,
                "Outbox.Operation",
                Outcome: "success"));
            metrics.Record(new OfflineDiagnostic(
                OfflineDiagnosticArea.Media,
                "Media.Cache",
                Outcome: "hit"));
        });

        var snapshot = metrics.GetSnapshot();

        Assert.Equal(500, snapshot.OutboxSuccess);
        Assert.Equal(500, snapshot.MediaHits);
    }
}
