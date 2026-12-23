namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Локальные счётчики офлайн-режима без пользовательских данных.
/// </summary>
/// <remarks>
/// <para>
/// Счётчики живут только в памяти процесса: они не пишутся на диск и никуда не отправляются.
/// Значения обновляет приёмник диагностики приложения, а экран состояния читает снимок.
/// </para>
/// <para>
/// Обновление потокобезопасно: события приходят из фона, сети и экранов одновременно.
/// В снимок попадают только агрегаты; адреса, имена, идентификаторы и тексты здесь не
/// хранятся и не могут в него попасть.
/// </para>
/// </remarks>
public sealed class OfflineMetrics
{
    private long _outboxEnqueues;
    private long _outboxEnqueueErrors;
    private long _outboxSuccess;
    private long _outboxErrors;
    private long _outboxConflicts;
    private long _bookingQueued;
    private long _bookingSent;
    private long _bookingConflicts;
    private long _bookingConfirmed;
    private long _deltaRuns;
    private long _deltaErrors;
    private long _mediaHits;
    private long _mediaMisses;
    private long _mediaEvictions;
    private long _slotsFresh;
    private long _slotsStale;
    private long _slotsUnavailable;
    private long _migrationSuccess;
    private long _migrationErrors;
    private long _localDataResets;
    private long _localDataResetErrors;
    private long _maintenanceRuns;
    private long _maintenanceErrors;
    private long _maintenanceRemoved;
    private long _backgroundRuns;
    private long _backgroundErrors;
    private long _lastOutboxRunMs = -1;
    private long _lastDeltaRunMs = -1;
    private long _lastMediaMs = -1;
    private long _lastMigrationMs = -1;
    private long _lastMaintenanceMs = -1;

    /// <summary>
    /// Учитывает обезличенное событие диагностики.
    /// </summary>
    /// <param name="diagnostic">Событие с разрешёнными полями.</param>
    /// <remarks>
    /// Неизвестные события и исходы игнорируются: новые области диагностики не должны
    /// ломать уже работающие счётчики. Метод не бросает на разборе значений.
    /// </remarks>
    public void Record(OfflineDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);

        switch (diagnostic.Area)
        {
            case OfflineDiagnosticArea.Outbox:
                RecordOutbox(diagnostic);
                break;

            case OfflineDiagnosticArea.Booking:
                RecordBooking(diagnostic);
                break;

            case OfflineDiagnosticArea.Delta:
                RecordDelta(diagnostic);
                break;

            case OfflineDiagnosticArea.Slots:
                RecordSlots(diagnostic);
                break;

            case OfflineDiagnosticArea.Media:
                RecordMedia(diagnostic);
                break;

            case OfflineDiagnosticArea.LocalData:
                RecordLocalData(diagnostic);
                break;

            case OfflineDiagnosticArea.Maintenance:
                RecordMaintenance(diagnostic);
                break;

            case OfflineDiagnosticArea.Background:
                RecordBackground(diagnostic);
                break;
        }
    }

    /// <summary>
    /// Возвращает согласованный снимок счётчиков.
    /// </summary>
    /// <returns>Только разрешённые агрегаты за время жизни процесса.</returns>
    public OfflineMetricsSnapshot GetSnapshot() => new(
        OutboxEnqueues: Interlocked.Read(ref _outboxEnqueues),
        OutboxEnqueueErrors: Interlocked.Read(ref _outboxEnqueueErrors),
        OutboxSuccess: Interlocked.Read(ref _outboxSuccess),
        OutboxErrors: Interlocked.Read(ref _outboxErrors),
        OutboxConflicts: Interlocked.Read(ref _outboxConflicts),
        BookingQueued: Interlocked.Read(ref _bookingQueued),
        BookingSent: Interlocked.Read(ref _bookingSent),
        BookingConflicts: Interlocked.Read(ref _bookingConflicts),
        BookingConfirmed: Interlocked.Read(ref _bookingConfirmed),
        DeltaRuns: Interlocked.Read(ref _deltaRuns),
        DeltaErrors: Interlocked.Read(ref _deltaErrors),
        MediaHits: Interlocked.Read(ref _mediaHits),
        MediaMisses: Interlocked.Read(ref _mediaMisses),
        MediaEvictions: Interlocked.Read(ref _mediaEvictions),
        SlotsFresh: Interlocked.Read(ref _slotsFresh),
        SlotsStale: Interlocked.Read(ref _slotsStale),
        SlotsUnavailable: Interlocked.Read(ref _slotsUnavailable),
        MigrationSuccess: Interlocked.Read(ref _migrationSuccess),
        MigrationErrors: Interlocked.Read(ref _migrationErrors),
        LocalDataResets: Interlocked.Read(ref _localDataResets),
        LocalDataResetErrors: Interlocked.Read(ref _localDataResetErrors),
        MaintenanceRuns: Interlocked.Read(ref _maintenanceRuns),
        MaintenanceErrors: Interlocked.Read(ref _maintenanceErrors),
        MaintenanceRemoved: Interlocked.Read(ref _maintenanceRemoved),
        BackgroundRuns: Interlocked.Read(ref _backgroundRuns),
        BackgroundErrors: Interlocked.Read(ref _backgroundErrors),
        LastOutboxRunMs: ReadLast(ref _lastOutboxRunMs),
        LastDeltaRunMs: ReadLast(ref _lastDeltaRunMs),
        LastMediaMs: ReadLast(ref _lastMediaMs),
        LastMigrationMs: ReadLast(ref _lastMigrationMs),
        LastMaintenanceMs: ReadLast(ref _lastMaintenanceMs));

    /// <summary>
    /// Учитывает событие очереди.
    /// </summary>
    private void RecordOutbox(OfflineDiagnostic diagnostic)
    {
        switch (diagnostic.Event)
        {
            case "Outbox.Enqueue":
                if (Is(diagnostic.Outcome, "Enqueued"))
                {
                    Interlocked.Increment(ref _outboxEnqueues);
                }
                else
                {
                    Interlocked.Increment(ref _outboxEnqueueErrors);
                }

                break;

            case "Outbox.Operation":
                if (Is(diagnostic.Outcome, "success"))
                {
                    Interlocked.Increment(ref _outboxSuccess);
                }
                else if (Is(diagnostic.Outcome, "conflict"))
                {
                    Interlocked.Increment(ref _outboxConflicts);
                }
                else if (Is(diagnostic.Outcome, "error") || Is(diagnostic.Outcome, "retry"))
                {
                    Interlocked.Increment(ref _outboxErrors);
                }

                break;

            case "Outbox.Run":
                SetLast(ref _lastOutboxRunMs, diagnostic.DurationMs);

                if (Is(diagnostic.Outcome, "failed"))
                {
                    Interlocked.Increment(ref _outboxErrors);
                }

                break;
        }
    }

    /// <summary>
    /// Учитывает событие брони.
    /// </summary>
    private void RecordBooking(OfflineDiagnostic diagnostic)
    {
        switch (diagnostic.Event)
        {
            case "Booking.Queued":
                Interlocked.Increment(ref _bookingQueued);
                break;

            case "Booking.Sent":
                Interlocked.Increment(ref _bookingSent);
                break;

            case "Booking.Conflict":
                Interlocked.Increment(ref _bookingConflicts);
                break;

            case "Booking.Confirmed":
                Interlocked.Increment(ref _bookingConfirmed);
                break;
        }
    }

    /// <summary>
    /// Учитывает событие delta-синхронизации.
    /// </summary>
    private void RecordDelta(OfflineDiagnostic diagnostic)
    {
        if (diagnostic.Event != "Delta.Run")
        {
            return;
        }

        Interlocked.Increment(ref _deltaRuns);
        SetLast(ref _lastDeltaRunMs, diagnostic.DurationMs);

        if (Is(diagnostic.Outcome, "failed") || Is(diagnostic.Outcome, "error"))
        {
            Interlocked.Increment(ref _deltaErrors);
        }
    }

    /// <summary>
    /// Учитывает событие кэша слотов.
    /// </summary>
    private void RecordSlots(OfflineDiagnostic diagnostic)
    {
        if (diagnostic.Event != "Slots.Cache")
        {
            return;
        }

        if (Is(diagnostic.Outcome, "Fresh") || Is(diagnostic.Outcome, "CachedFresh"))
        {
            Interlocked.Increment(ref _slotsFresh);
        }
        else if (Is(diagnostic.Outcome, "CachedStale"))
        {
            Interlocked.Increment(ref _slotsStale);
        }
        else if (Is(diagnostic.Outcome, "Unavailable"))
        {
            Interlocked.Increment(ref _slotsUnavailable);
        }
    }

    /// <summary>
    /// Учитывает событие медиа-кэша.
    /// </summary>
    private void RecordMedia(OfflineDiagnostic diagnostic)
    {
        if (diagnostic.Event == "Media.Evict")
        {
            Add(ref _mediaEvictions, diagnostic.Count ?? 1);
            return;
        }

        if (diagnostic.Event != "Media.Cache")
        {
            return;
        }

        SetLast(ref _lastMediaMs, diagnostic.DurationMs);

        if (Is(diagnostic.Outcome, "hit"))
        {
            Interlocked.Increment(ref _mediaHits);
        }
        else if (Is(diagnostic.Outcome, "miss")
            || Is(diagnostic.Outcome, "not-cacheable")
            || Is(diagnostic.Outcome, "too-large"))
        {
            Interlocked.Increment(ref _mediaMisses);
        }
        else if (Is(diagnostic.Outcome, "evicted"))
        {
            Add(ref _mediaEvictions, diagnostic.Count ?? 1);
        }
    }

    /// <summary>
    /// Учитывает событие локальных данных.
    /// </summary>
    private void RecordLocalData(OfflineDiagnostic diagnostic)
    {
        switch (diagnostic.Event)
        {
            case "LocalData.Migration":
                SetLast(ref _lastMigrationMs, diagnostic.DurationMs);

                if (Is(diagnostic.Outcome, "succeeded") || Is(diagnostic.Outcome, "ready"))
                {
                    Interlocked.Increment(ref _migrationSuccess);
                }
                else if (!string.IsNullOrEmpty(diagnostic.Outcome)
                    && !Is(diagnostic.Outcome, "started")
                    && !Is(diagnostic.Outcome, "migrating"))
                {
                    Interlocked.Increment(ref _migrationErrors);
                }

                break;

            case "LocalData.Reset":
                if (Is(diagnostic.Outcome, "applied"))
                {
                    Interlocked.Increment(ref _localDataResets);
                }
                else if (!string.IsNullOrEmpty(diagnostic.Outcome)
                    && diagnostic.Outcome.Contains("failed", StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref _localDataResetErrors);
                }

                break;
        }
    }

    /// <summary>
    /// Учитывает событие очистки локальных данных.
    /// </summary>
    private void RecordMaintenance(OfflineDiagnostic diagnostic)
    {
        if (diagnostic.Event != "Maintenance.Cleanup")
        {
            return;
        }

        Interlocked.Increment(ref _maintenanceRuns);
        SetLast(ref _lastMaintenanceMs, diagnostic.DurationMs);
        Add(ref _maintenanceRemoved, diagnostic.Count ?? 0);

        if (Is(diagnostic.Outcome, "failed") || Is(diagnostic.Outcome, "error"))
        {
            Interlocked.Increment(ref _maintenanceErrors);
        }
    }

    /// <summary>
    /// Учитывает событие фонового прогона.
    /// </summary>
    private void RecordBackground(OfflineDiagnostic diagnostic)
    {
        if (diagnostic.Event != "Background.Run")
        {
            return;
        }

        Interlocked.Increment(ref _backgroundRuns);

        if (Is(diagnostic.Outcome, "failed") || Is(diagnostic.Outcome, "timedOut"))
        {
            Interlocked.Increment(ref _backgroundErrors);
        }
    }

    /// <summary>
    /// Сравнивает исход без чувствительности к регистру.
    /// </summary>
    private static bool Is(string? outcome, string expected) =>
        string.Equals(outcome, expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Добавляет положительное количество.
    /// </summary>
    private static void Add(ref long counter, long amount)
    {
        if (amount > 0)
        {
            Interlocked.Add(ref counter, amount);
        }
    }

    /// <summary>
    /// Запоминает длительность последней операции.
    /// </summary>
    private static void SetLast(ref long slot, long? durationMs)
    {
        if (durationMs is { } value && value >= 0)
        {
            Interlocked.Exchange(ref slot, value);
        }
    }

    /// <summary>
    /// Читает длительность; отрицательное значение означает «ещё не было».
    /// </summary>
    private static long? ReadLast(ref long slot)
    {
        var value = Interlocked.Read(ref slot);

        return value < 0 ? null : value;
    }
}
