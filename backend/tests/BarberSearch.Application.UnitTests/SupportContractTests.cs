using BarberSearch.Application.SupportRequests;
using BarberSearch.Contracts.Admin;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.Admin;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Контракты поддержки и публичные коды ошибок: имена полей и кодов — часть контракта.
/// </summary>
public class SupportContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ClientDetail_ExposesNoPiiOrOperatorIdentity()
    {
        Assert.Equal(
            new[]
            {
                nameof(SupportRequestDetailResponse.Id),
                nameof(SupportRequestDetailResponse.Topic),
                nameof(SupportRequestDetailResponse.Status),
                nameof(SupportRequestDetailResponse.HasUnread),
                nameof(SupportRequestDetailResponse.CreatedAt),
                nameof(SupportRequestDetailResponse.LastMessageAt),
                nameof(SupportRequestDetailResponse.ClosedAt),
                nameof(SupportRequestDetailResponse.Messages)
            },
            PropertyNames(typeof(SupportRequestDetailResponse)));

        var properties = PropertyNames(typeof(SupportRequestDetailResponse));
        Assert.DoesNotContain(properties, name =>
            name.Contains("UserId", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Email", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Name", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Operator", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ClientMessage_ExposesNoAuthor()
    {
        Assert.Equal(
            new[]
            {
                nameof(SupportMessageResponse.Id),
                nameof(SupportMessageResponse.Sender),
                nameof(SupportMessageResponse.Body),
                nameof(SupportMessageResponse.CreatedAt)
            },
            PropertyNames(typeof(SupportMessageResponse)));
        Assert.DoesNotContain(
            PropertyNames(typeof(SupportMessageResponse)),
            name => name.Contains("Author", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ClientSummary_HasNoUnreadFlag()
    {
        var properties = PropertyNames(typeof(SupportRequestSummaryResponse));

        Assert.Contains(nameof(SupportRequestSummaryResponse.LastMessagePreview), properties);
        Assert.Contains(nameof(SupportRequestSummaryResponse.LastMessageSender), properties);
        Assert.DoesNotContain(
            properties,
            name => name.Equals("HasUnread", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            properties,
            name => name.Contains("Email", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AdminDetail_ContainsCustomerRecentBookingsAndMessageAuthors()
    {
        var detailProperties = PropertyNames(typeof(AdminSupportRequestDetailResponse));

        Assert.Contains(nameof(AdminSupportRequestDetailResponse.Customer), detailProperties);
        Assert.Contains(nameof(AdminSupportRequestDetailResponse.RecentBookings), detailProperties);
        Assert.Contains(nameof(AdminSupportRequestDetailResponse.Messages), detailProperties);
        Assert.Contains(nameof(AdminSupportRequestDetailResponse.HasUnread), detailProperties);

        Assert.Equal(
            new[]
            {
                nameof(AdminSupportCustomerDetailResponse.Id),
                nameof(AdminSupportCustomerDetailResponse.Email),
                nameof(AdminSupportCustomerDetailResponse.FullName),
                nameof(AdminSupportCustomerDetailResponse.Role),
                nameof(AdminSupportCustomerDetailResponse.IsActive),
                nameof(AdminSupportCustomerDetailResponse.IsEmailVerified),
                nameof(AdminSupportCustomerDetailResponse.CreatedAt)
            },
            PropertyNames(typeof(AdminSupportCustomerDetailResponse)));

        Assert.Contains(
            nameof(AdminSupportMessageResponse.Author),
            PropertyNames(typeof(AdminSupportMessageResponse)));
        Assert.Equal(
            new[]
            {
                nameof(AdminSupportMessageAuthorResponse.Id),
                nameof(AdminSupportMessageAuthorResponse.Email),
                nameof(AdminSupportMessageAuthorResponse.FullName),
                nameof(AdminSupportMessageAuthorResponse.Role)
            },
            PropertyNames(typeof(AdminSupportMessageAuthorResponse)));
        Assert.Equal(
            new[]
            {
                nameof(AdminSupportRecentBookingResponse.Id),
                nameof(AdminSupportRecentBookingResponse.StartAt),
                nameof(AdminSupportRecentBookingResponse.Status),
                nameof(AdminSupportRecentBookingResponse.ServiceName),
                nameof(AdminSupportRecentBookingResponse.BarberName),
                nameof(AdminSupportRecentBookingResponse.SalonName),
                nameof(AdminSupportRecentBookingResponse.SalonTimeZoneId)
            },
            PropertyNames(typeof(AdminSupportRecentBookingResponse)));
    }

    [Fact]
    public void ErrorCodes_HaveStableNamesAndValues()
    {
        Assert.Equal("support.topic.invalid", ApiErrorCodes.Support.TopicInvalid);
        Assert.Equal("support.message.empty", ApiErrorCodes.Support.MessageEmpty);
        Assert.Equal("support.message.tooLong", ApiErrorCodes.Support.MessageTooLong);
        Assert.Equal(
            "support.message.clientMessageId.invalid",
            ApiErrorCodes.Support.ClientMessageIdInvalid);
        Assert.Equal("support.pageSize", ApiErrorCodes.Support.PageSizeInvalid);
        Assert.Equal("support.page.limit", ApiErrorCodes.Support.PageLimitInvalid);
        Assert.Equal("support.cursor.invalid", ApiErrorCodes.Support.CursorInvalid);
        Assert.Equal("support.request.notFound", ApiErrorCodes.Support.NotFound);
        Assert.Equal("support.request.alreadyActive", ApiErrorCodes.Support.AlreadyActive);
        Assert.Equal("support.request.closed", ApiErrorCodes.Support.Closed);
        Assert.Equal("support.request.invalidStatus", ApiErrorCodes.Support.InvalidStatus);
        Assert.Equal("support.request.conflict", ApiErrorCodes.Support.Conflict);
    }

    [Fact]
    public void Cursor_EncodesScopeAndRejectsAnotherScopeOrBrokenValue()
    {
        var cursor = new SupportRequestCursor(
            Now,
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            SupportRequestCursor.SCOPE_CLOSED);

        var encoded = cursor.Encode();

        var decoded = SupportRequestCursor.Decode(encoded, SupportRequestCursor.SCOPE_CLOSED);
        Assert.True(decoded.IsSuccess);
        Assert.Equal(cursor, decoded.Value);

        var wrongScope = SupportRequestCursor.Decode(encoded, SupportRequestCursor.SCOPE_AWAITING);
        Assert.True(wrongScope.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.CursorInvalid, wrongScope.Error.Errors[0].Code);

        var broken = SupportRequestCursor.Decode("not-a-cursor", SupportRequestCursor.SCOPE_CLOSED);
        Assert.True(broken.IsFailure);
        Assert.Equal(ApiErrorCodes.Support.CursorInvalid, broken.Error.Errors[0].Code);
    }

    [Fact]
    public void Preview_IsTruncatedToTwoHundredCharacters()
    {
        var shortBody = new string('а', 199);
        var longBody = new string('а', 250);

        Assert.Equal(shortBody, SupportRequestMapper.Preview(shortBody));
        Assert.Equal(200, SupportRequestMapper.Preview(longBody).Length);
        Assert.Equal(string.Empty, SupportRequestMapper.Preview(null));
    }

    [Fact]
    public void AdminSummary_SupportIsLastAndContainsOnlyAwaitingCount()
    {
        var properties = PropertyNames(typeof(AdminSummaryResponse));

        Assert.Equal("Support", properties[^1]);
        Assert.Equal(
            new[] { nameof(AdminSummarySupportResponse.AwaitingCount) },
            PropertyNames(typeof(AdminSummarySupportResponse)));
    }

    private static string[] PropertyNames(Type type)
        => type.GetProperties().Select(property => property.Name).ToArray();
}
