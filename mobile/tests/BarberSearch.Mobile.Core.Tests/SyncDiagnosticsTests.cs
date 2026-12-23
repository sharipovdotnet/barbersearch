using System.Globalization;
using System.Text.Json;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Журнал синхронизации: допустимые поля события и отсутствие payload, ключей и
/// пользовательских текстов через тестовый адаптер <see cref="ISyncDiagnostics"/>.
/// </summary>
public sealed class SyncDiagnosticsTests
{
    private static readonly Guid OwnerId = Guid.Parse("a3b00000-0000-4000-8000-000000000001");
    private static readonly Guid OperationId = Guid.Parse("a3b00000-0000-4000-8000-0000000000f1");

    [Fact]
    public void SyncDiagnostic_AllFields_ArePreservedByAdapter()
    {
        var diagnostics = new CapturingSyncDiagnostics();
        var diagnostic = new SyncDiagnostic(
            "sync.pull",
            SyncResource.Reviews,
            OperationId,
            OutboxOperationKind.ReviewUpdate,
            "ok",
            200,
            null,
            2);

        diagnostics.Record(diagnostic);

        var captured = Assert.Single(diagnostics.Events);

        Assert.Equal("sync.pull", captured.Event);
        Assert.Equal(SyncResource.Reviews, captured.Resource);
        Assert.Equal(OperationId, captured.OperationId);
        Assert.Equal(OutboxOperationKind.ReviewUpdate, captured.OperationKind);
        Assert.Equal("ok", captured.Outcome);
        Assert.Equal(200, captured.HttpStatus);
        Assert.Null(captured.ErrorCode);
        Assert.Equal(2, captured.Count);
    }

    [Fact]
    public void SyncDiagnostic_OptionalFields_DefaultToNull()
    {
        var diagnostic = new SyncDiagnostic("sync.started");

        Assert.Equal("sync.started", diagnostic.Event);
        Assert.Null(diagnostic.Resource);
        Assert.Null(diagnostic.OperationId);
        Assert.Null(diagnostic.OperationKind);
        Assert.Null(diagnostic.Outcome);
        Assert.Null(diagnostic.HttpStatus);
        Assert.Null(diagnostic.ErrorCode);
        Assert.Null(diagnostic.Count);
    }

    [Fact]
    public void SyncDiagnostic_PublicProperties_OnlyAllowedFields()
    {
        // Событие не должно обрастать payload, ключом идемпотентности или текстом:
        // добавление такого свойства обязано остановить тест, а не утечь в журнал.
        var names = typeof(SyncDiagnostic)
            .GetProperties()
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            [
                "Count",
                "ErrorCode",
                "Event",
                "HttpStatus",
                "OperationId",
                "OperationKind",
                "Outcome",
                "Resource",
            ],
            names);
    }

    [Fact]
    public async Task SyncSessionCleaner_StoreFailure_RecordsCodeWithoutPayloadOrOwner()
    {
        var store = new FailingSyncStore(
            new SyncStorageException(
                "payload-sentinel key-sentinel text-sentinel",
                new InvalidOperationException("inner-sentinel")));
        var diagnostics = new CapturingSyncDiagnostics();
        var cleaner = new SyncSessionCleaner(store, new FixedOwnerProvider(OwnerId), diagnostics);

        await cleaner.ClearCurrentOwnerAsync();

        var recorded = Assert.Single(diagnostics.Events);

        Assert.Equal(SyncSessionCleaner.FailureEvent, recorded.Event);
        Assert.Equal(SyncSessionCleaner.FailureOutcome, recorded.Outcome);
        Assert.Equal(SyncSessionCleaner.FailureCode, recorded.ErrorCode);
        Assert.Null(recorded.Resource);
        Assert.Null(recorded.OperationId);
        Assert.Null(recorded.OperationKind);
        Assert.Null(recorded.HttpStatus);
        Assert.Null(recorded.Count);

        var json = JsonSerializer.Serialize(recorded);

        Assert.DoesNotContain("sentinel", json, StringComparison.Ordinal);
        Assert.DoesNotContain("payload", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            OwnerId.ToString("N", CultureInfo.InvariantCulture),
            json,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task SyncSessionCleaner_OwnerProviderFailure_RecordsCodeWithoutExceptionText()
    {
        var diagnostics = new CapturingSyncDiagnostics();
        var provider = new ThrowingOwnerProvider("owner-sentinel");
        var cleaner = new SyncSessionCleaner(new FailingSyncStore(null), provider, diagnostics);

        await cleaner.ClearCurrentOwnerAsync();

        var recorded = Assert.Single(diagnostics.Events);

        Assert.Equal(SyncSessionCleaner.FailureCode, recorded.ErrorCode);
        Assert.DoesNotContain(
            "sentinel",
            JsonSerializer.Serialize(recorded),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task SyncSessionCleaner_NoOwner_RecordsNothing()
    {
        var diagnostics = new CapturingSyncDiagnostics();
        var cleaner = new SyncSessionCleaner(
            new FailingSyncStore(null),
            new FixedOwnerProvider(null),
            diagnostics);

        await cleaner.ClearCurrentOwnerAsync();

        Assert.Empty(diagnostics.Events);
    }

    private sealed class CapturingSyncDiagnostics : ISyncDiagnostics
    {
        public List<SyncDiagnostic> Events { get; } = [];

        public void Record(SyncDiagnostic diagnostic) => Events.Add(diagnostic);
    }

    private sealed class FixedOwnerProvider(Guid? owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(owner);
    }

    private sealed class ThrowingOwnerProvider(string reason) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(reason);
    }

    /// <summary>
    /// Хранилище, у которого очистка владельца падает заданной ошибкой; остальные
    /// операции в этом тесте не вызываются.
    /// </summary>
    private sealed class FailingSyncStore(Exception? failure) : ISyncStore
    {
        public Task ClearOwnerAsync(Guid ownerId, CancellationToken ct = default) =>
            failure is null ? Task.CompletedTask : Task.FromException(failure);

        public Task<SyncState> GetStateAsync(
            Guid ownerId,
            SyncResource resource,
            CancellationToken ct = default) =>
            throw new NotSupportedException("Журнал не читает состояние.");

        public Task ApplyIncrementalPageAsync(
            Guid ownerId,
            SyncResource resource,
            string? cursor,
            IReadOnlyList<SyncEntityChange> changes,
            CancellationToken ct = default) =>
            throw new NotSupportedException("Журнал не пишет страницы.");

        public Task<string> BeginFullSyncAsync(
            Guid ownerId,
            SyncResource resource,
            CancellationToken ct = default) =>
            throw new NotSupportedException("Журнал не начинает полную синхронизацию.");

        public Task ApplyFullPageAsync(
            Guid ownerId,
            SyncResource resource,
            string generation,
            string? nextCursor,
            IReadOnlyList<SyncEntityChange> changes,
            CancellationToken ct = default) =>
            throw new NotSupportedException("Журнал не пишет страницы.");

        public Task CompleteFullSyncAsync(
            Guid ownerId,
            SyncResource resource,
            string generation,
            string? cursor,
            CancellationToken ct = default) =>
            throw new NotSupportedException("Журнал не завершает синхронизацию.");
    }
}
