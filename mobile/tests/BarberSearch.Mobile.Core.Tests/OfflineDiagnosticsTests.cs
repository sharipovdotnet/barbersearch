using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using BarberSearch.Mobile.Core.Media;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Локальная диагностика: закрытый набор полей и отсутствие payload, URL, токенов и владельца
/// в событиях, которые получает тестовый приёмник.
/// </summary>
public sealed class OfflineDiagnosticsTests : IDisposable
{
    private static readonly Guid OwnerId = Guid.Parse("a3b00000-0000-4000-8000-000000000001");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly List<string> _directories = [];

    public void Dispose()
    {
        foreach (var directory in _directories)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception)
            {
                // Временный каталог мог остаться занятым: это не влияет на результат теста.
            }
        }
    }

    [Fact]
    public void OfflineDiagnostic_PublicProperties_AreExactlyAllowedFields()
    {
        var names = typeof(OfflineDiagnostic)
            .GetProperties()
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            [
                "Area",
                "Bytes",
                "Count",
                "DurationMs",
                "ErrorCode",
                "Event",
                "HttpStatus",
                "OperationKind",
                "Outcome",
            ],
            names);
    }

    [Fact]
    public void OfflineDiagnosticArea_Values_AreTheFixedSet()
    {
        Assert.Equal(
            [
                "Outbox",
                "Delta",
                "Booking",
                "Slots",
                "Media",
                "LocalData",
                "Maintenance",
                "Background",
            ],
            Enum.GetNames<OfflineDiagnosticArea>());
    }

    [Fact]
    public void OfflineMetricsSnapshot_Properties_ContainNoIdentifiersOrPayloadFields()
    {
        var names = typeof(OfflineMetricsSnapshot)
            .GetProperties()
            .Select(property => property.Name)
            .ToArray();

        Assert.DoesNotContain(
            names,
            name => name.Contains("Url", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Payload", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Owner", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Token", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Phone", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Email", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("Id", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task OutboxService_EnqueueBooking_EmitsOnlyAllowedFieldsWithoutPayloadOrOwner()
    {
        var metrics = new OfflineMetrics();
        var diagnostics = new CapturingDiagnostics(metrics);
        var store = new InMemoryOutboxStore();
        var service = new OutboxService(
            store,
            new FixedOwnerProvider(OwnerId),
            new OutboxEvents(),
            new NoopOutboxSync(),
            new FixedTimeProvider(Now),
            diagnostics);
        const string url = "https://secret.example.test/media/avatar.png";
        const string payload = "{\"note\":\"sentinel-payload\",\"phone\":\"+79990001122\",\"url\":\""
            + url
            + "\",\"token\":\"secret-token\"}";
        const string idempotencyKey = "secret-idempotency-key";

        var result = await service.EnqueueAsync(new OutboxEnqueueRequest(
            OutboxOperationKind.CreateBooking,
            "booking-draft:sentinel-entity",
            payload,
            idempotencyKey));

        Assert.Equal(OutboxOperationOutcome.Enqueued, result.Outcome);
        Assert.NotNull(result.Operation);
        Assert.Equal(2, diagnostics.Events.Count);
        Assert.Contains(diagnostics.Events, item => item.Event == "Outbox.Enqueue");
        Assert.Contains(diagnostics.Events, item => item.Event == "Booking.Queued");

        var serialized = JsonSerializer.Serialize(diagnostics.Events);

        Assert.DoesNotContain("sentinel", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(url, serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("79990001122", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(
            OwnerId.ToString("N", CultureInfo.InvariantCulture),
            serialized,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            result.Operation!.Id.ToString("N", CultureInfo.InvariantCulture),
            serialized,
            StringComparison.Ordinal);

        var snapshot = metrics.GetSnapshot();

        Assert.Equal(1, snapshot.OutboxEnqueues);
        Assert.Equal(1, snapshot.BookingQueued);
    }

    [Fact]
    public async Task MediaCache_Reads_RecordOutcomeSizeAndDurationWithoutUrlOrFileName()
    {
        var metrics = new OfflineMetrics();
        var diagnostics = new CapturingDiagnostics(metrics);
        var root = Path.Combine(
            Path.GetTempPath(),
            "klipp-media-diagnostics-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        _directories.Add(root);
        const string url = "https://cdn.example.test/media/avatar.png";
        var handler = new StubHttpMessageHandler(ImageResponse(PngBytes()));
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        using var cache = new FileMediaCache(
            new FixedTimeProvider(Now),
            root,
            client,
            new OnlineConnectivity(),
            diagnostics);

        var first = await cache.GetAsync(url);
        var second = await cache.GetAsync(url);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(2, diagnostics.Events.Count);
        Assert.All(diagnostics.Events, item =>
        {
            Assert.Equal(OfflineDiagnosticArea.Media, item.Area);
            Assert.Equal("Media.Cache", item.Event);
            Assert.NotNull(item.Outcome);
            Assert.NotNull(item.Bytes);
            Assert.NotNull(item.DurationMs);
            Assert.Null(item.OperationKind);
            Assert.Null(item.ErrorCode);
        });

        var serialized = JsonSerializer.Serialize(diagnostics.Events);

        Assert.DoesNotContain("https://", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cdn.example.test", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("avatar", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(root, serialized, StringComparison.OrdinalIgnoreCase);

        var snapshot = metrics.GetSnapshot();

        Assert.Equal(1, snapshot.MediaHits);
        Assert.Equal(1, snapshot.MediaMisses);
    }

    [Fact]
    public void NullOfflineDiagnostics_Record_DoesNothing()
    {
        NullOfflineDiagnostics.Instance.Record(new OfflineDiagnostic(
            OfflineDiagnosticArea.Outbox,
            "Outbox.Run"));
    }

    private static byte[] PngBytes()
    {
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var bytes = new byte[16];

        Array.Copy(signature, bytes, signature.Length);

        return bytes;
    }

    private static HttpResponseMessage ImageResponse(byte[] body)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(body),
        };

        response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");

        return response;
    }

    private sealed class CapturingDiagnostics(OfflineMetrics metrics) : IOfflineDiagnostics
    {
        public List<OfflineDiagnostic> Events { get; } = [];

        public void Record(OfflineDiagnostic diagnostic)
        {
            Events.Add(diagnostic);
            metrics.Record(diagnostic);
        }
    }

    private sealed class FixedOwnerProvider(Guid? owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(owner);
    }

    private sealed class NoopOutboxSync : IOutboxSync
    {
        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));

        public void RequestSync(OutboxSyncTrigger trigger)
        {
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override long GetTimestamp() => now.UtcTicks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private sealed class OnlineConnectivity : IConnectivity
    {
        public bool IsOnline => true;

        public event EventHandler? Changed
        {
            add
            {
            }

            remove
            {
            }
        }
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _response;

        public StubHttpMessageHandler(HttpResponseMessage response) =>
            _response = () => response;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(_response());
    }
}
