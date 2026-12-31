using BarberSearch.Mobile.Core.Navigation;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки маршрутов поддержки: источник «кабинет мастера» едет через чат, историю и
/// обращение, а клиентские адреса остаются прежними.
/// </summary>
public sealed class SupportRoutesTests
{
    private static readonly Guid RequestId =
        Guid.Parse("9e400000-0000-4000-8000-0000000000a1");

    [Fact]
    public void SupportUri_FromCustomer_IsUnchanged()
    {
        Assert.Equal("support", SupportRoutes.SupportUri(fromCabinet: false));
    }

    [Fact]
    public void SupportUri_FromCabinet_CarriesSource()
    {
        Assert.Equal("support?source=cabinet", SupportRoutes.SupportUri(fromCabinet: true));
    }

    [Fact]
    public void HistoryUri_FromCustomer_IsUnchanged()
    {
        Assert.Equal("support-history", SupportRoutes.HistoryUri(fromCabinet: false));
    }

    [Fact]
    public void HistoryUri_FromCabinet_CarriesSource()
    {
        Assert.Equal(
            "support-history?source=cabinet",
            SupportRoutes.HistoryUri(fromCabinet: true));
    }

    [Fact]
    public void RequestUri_FromCustomer_KeepsIdQuery()
    {
        Assert.Equal(
            "support-request?id=9e400000-0000-4000-8000-0000000000a1",
            SupportRoutes.RequestUri(RequestId, fromCabinet: false));
    }

    [Fact]
    public void RequestUri_FromCabinet_AppendsSourceAfterId()
    {
        Assert.Equal(
            "support-request?id=9e400000-0000-4000-8000-0000000000a1&source=cabinet",
            SupportRoutes.RequestUri(RequestId, fromCabinet: true));
    }

    [Fact]
    public void RequestBackRoute_Customer_ReturnsToMessagesHub()
    {
        Assert.Equal("//messages", SupportRoutes.RequestBackRoute(fromCabinet: false));
    }

    [Fact]
    public void RequestBackRoute_Cabinet_PopsToHistory()
    {
        Assert.Equal("..", SupportRoutes.RequestBackRoute(fromCabinet: true));
    }

    [Theory]
    [InlineData("cabinet", true)]
    [InlineData("CABINET", false)]
    [InlineData("messages", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsCabinetSource_Value_MatchesCabinetOnly(string? source, bool expected)
    {
        Assert.Equal(expected, SupportRoutes.IsCabinetSource(source));
    }

    [Fact]
    public void IsCabinetSource_Query_ReadsSourceValue()
    {
        var query = new Dictionary<string, object>
        {
            [SupportRoutes.SourceParameter] = SupportRoutes.CabinetSource,
        };

        Assert.True(SupportRoutes.IsCabinetSource(query));
    }

    [Fact]
    public void IsCabinetSource_QueryWithoutSource_IsFalse()
    {
        var query = new Dictionary<string, object> { ["id"] = RequestId.ToString("D") };

        Assert.False(SupportRoutes.IsCabinetSource(query));
    }

    [Fact]
    public void IsCabinetSource_NullQuery_IsFalse()
    {
        Assert.False(SupportRoutes.IsCabinetSource((IDictionary<string, object>?)null));
    }
}
