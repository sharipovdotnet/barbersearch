using BarberSearch.Application.Sync;
using BarberSearch.Contracts.Common;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Кодек курсора delta: кодирование/декодирование и разделение ошибок формата и сброса.
/// </summary>
public class SyncCursorCodecTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly DateTimeOffset At = new(2026, 12, 23, 10, 15, 0, TimeSpan.Zero);
    private static readonly Guid EntityId = Guid.CreateVersion7();

    [Fact]
    public void Decode_RoundTripsOwnerResourceEpochAndPosition()
    {
        var raw = SyncCursorCodec.Encode(1, UserId, SyncResources.Bookings, At, EntityId);

        var decoded = SyncCursorCodec.Decode(raw, 1, UserId, SyncResources.Bookings);

        Assert.True(decoded.IsSuccess);
        Assert.Equal(UserId, decoded.Value.UserId);
        Assert.Equal(SyncResources.Bookings, decoded.Value.Resource);
        Assert.Equal(At, decoded.Value.At);
        Assert.Equal(EntityId, decoded.Value.Id);
    }

    [Fact]
    public void Decode_CursorIsUrlSafeAndOpaque()
    {
        var raw = SyncCursorCodec.Encode(1, UserId, SyncResources.Bookings, At, EntityId);

        Assert.DoesNotContain('+', raw);
        Assert.DoesNotContain('/', raw);
        Assert.DoesNotContain('=', raw);
        Assert.DoesNotContain(UserId.ToString("D"), raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Decode_AnotherEpoch_ReturnsReset()
    {
        var raw = SyncCursorCodec.Encode(1, UserId, SyncResources.Bookings, At, EntityId);

        var decoded = SyncCursorCodec.Decode(raw, 2, UserId, SyncResources.Bookings);

        Assert.True(decoded.IsFailure);
        Assert.Equal(ApiErrorCodes.Sync.CursorReset, decoded.Error.Errors[0].Code);
    }

    [Fact]
    public void Decode_AnotherUser_ReturnsReset()
    {
        var raw = SyncCursorCodec.Encode(1, UserId, SyncResources.Bookings, At, EntityId);

        var decoded = SyncCursorCodec.Decode(raw, 1, Guid.CreateVersion7(), SyncResources.Bookings);

        Assert.True(decoded.IsFailure);
        Assert.Equal(ApiErrorCodes.Sync.CursorReset, decoded.Error.Errors[0].Code);
    }

    [Fact]
    public void Decode_AnotherResource_ReturnsReset()
    {
        var raw = SyncCursorCodec.Encode(1, UserId, SyncResources.Bookings, At, EntityId);

        var decoded = SyncCursorCodec.Decode(raw, 1, UserId, SyncResources.Reviews);

        Assert.True(decoded.IsFailure);
        Assert.Equal(ApiErrorCodes.Sync.CursorReset, decoded.Error.Errors[0].Code);
    }

    [Fact]
    public void Decode_UnknownVersion_ReturnsReset()
    {
        var raw = SyncCursorCodec.Encode(1, UserId, SyncResources.Bookings, At, EntityId);
        var json = System.Text.Encoding.UTF8.GetString(FromBase64Url(raw));
        var patched = json.Replace("\"v\":1", "\"v\":2", StringComparison.Ordinal);
        var badVersion = ToBase64Url(System.Text.Encoding.UTF8.GetBytes(patched));

        var decoded = SyncCursorCodec.Decode(badVersion, 1, UserId, SyncResources.Bookings);

        Assert.True(decoded.IsFailure);
        Assert.Equal(ApiErrorCodes.Sync.CursorReset, decoded.Error.Errors[0].Code);
    }

    [Theory]
    [InlineData("not-a-cursor")]
    [InlineData("eyJ2Ijox")]
    public void Decode_MalformedCursor_ReturnsInvalid(string raw)
    {
        var decoded = SyncCursorCodec.Decode(raw, 1, UserId, SyncResources.Bookings);

        Assert.True(decoded.IsFailure);
        Assert.Equal(ApiErrorCodes.Sync.CursorInvalid, decoded.Error.Errors[0].Code);
    }

    [Fact]
    public void Decode_CursorWithoutPosition_ReturnsInvalid()
    {
        var raw = ToBase64Url(System.Text.Encoding.UTF8.GetBytes(
            $$"""{"v":1,"e":1,"u":"{{UserId:D}}","r":"bookings","t":null,"id":null}"""));

        var decoded = SyncCursorCodec.Decode(raw, 1, UserId, SyncResources.Bookings);

        Assert.True(decoded.IsFailure);
        Assert.Equal(ApiErrorCodes.Sync.CursorInvalid, decoded.Error.Errors[0].Code);
    }

    private static byte[] FromBase64Url(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');

        if (normalized.Length % 4 != 0)
        {
            normalized = normalized.PadRight(normalized.Length + (4 - (normalized.Length % 4)), '=');
        }

        return Convert.FromBase64String(normalized);
    }

    private static string ToBase64Url(byte[] value)
        => Convert.ToBase64String(value)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
