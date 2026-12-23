using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Contracts.Sync;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Delta поддержки на реальной PostgreSQL: сообщение, ответ оператора, прочтение,
/// закрытие и повторное открытие двигают <c>updated_at</c>; лента сообщений не теряется;
/// чужое обращение не видно.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class SyncSupportTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresFixture _database;

    public SyncSupportTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task Support_changes_move_version_and_keep_full_message_feed()
    {
        await using var app = await TestApp.StartAsync(_database);
        var customer = await app.CreateUserAsync($"sync-support-{Guid.NewGuid():N}@barbersearch.test");
        var admin = await app.CreateUserAsync(
            $"sync-support-admin-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Admin);
        var stranger = await app.CreateUserAsync($"sync-support-other-{Guid.NewGuid():N}@barbersearch.test");

        await app.AuthenticateAsync(customer.Email.Value);

        Guid requestId;
        using (var create = await TestApp.PostJsonAsync(
                   app.Client,
                   "api/v1/support/requests",
                   new CreateSupportRequestRequest(SupportTopic.Other, "First message", "support-idem-1")))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            requestId = (await ReadAsync<SupportRequestDetailResponse>(create)).Id;
        }

        string cursor;
        DateTimeOffset version;
        using (var full = await app.Client.GetAsync("api/v1/sync/support"))
        {
            Assert.Equal(HttpStatusCode.OK, full.StatusCode);
            var body = await ReadAsync<SyncPageResponse<SupportRequestDetailResponse>>(full);
            var item = Assert.Single(body.Items);
            Assert.Equal(requestId, item.Id);
            Assert.NotNull(item.UpdatedAt);
            Assert.Null(item.DeletedAt);
            Assert.NotNull(item.Data);
            var request = item.Data;
            Assert.Equal(SupportRequestStatus.AwaitingSupport, request.Status);
            Assert.Equal("First message", Assert.Single(request.Messages).Body);
            version = item.UpdatedAt!.Value;
            cursor = body.NextCursor!;
        }

        // Сообщение клиента.
        using (var send = await TestApp.PostJsonAsync(
                   app.Client,
                   $"api/v1/support/requests/{requestId}/messages",
                   new SendSupportMessageRequest("Second message", "support-msg-1")))
        {
            Assert.Equal(HttpStatusCode.Created, send.StatusCode);
        }

        (version, cursor) = await AssertIncrementalAsync(
            app,
            cursor,
            version,
            request =>
            {
                Assert.Equal(2, request.Messages.Count);
                Assert.Equal(SupportRequestStatus.AwaitingSupport, request.Status);
                Assert.Equal("Second message", request.Messages[1].Body);
            });

        // Ответ оператора.
        await app.AuthenticateAsync(admin.Email.Value);
        using (var reply = await TestApp.PostJsonAsync(
                   app.Client,
                   $"api/v1/admin/support/requests/{requestId}/messages",
                   new SendSupportMessageRequest("Operator reply", "support-op-1")))
        {
            Assert.Equal(HttpStatusCode.Created, reply.StatusCode);
        }

        await app.AuthenticateAsync(customer.Email.Value);
        (version, cursor) = await AssertIncrementalAsync(
            app,
            cursor,
            version,
            request =>
            {
                Assert.Equal(3, request.Messages.Count);
                Assert.Equal(SupportRequestStatus.AwaitingCustomer, request.Status);
                Assert.Equal(SupportMessageSender.Operator, request.Messages[2].Sender);
                Assert.Equal("Operator reply", request.Messages[2].Body);
            });

        // Прочтение клиентом двигает updated_at, лента остаётся полной.
        using (var read = await app.Client.PostAsync(
                   $"api/v1/support/requests/{requestId}/read",
                   null))
        {
            Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        }

        (version, cursor) = await AssertIncrementalAsync(
            app,
            cursor,
            version,
            request =>
            {
                Assert.Equal(3, request.Messages.Count);
                Assert.False(request.HasUnread);
            });

        // Закрытие и повторное открытие оператором.
        await app.AuthenticateAsync(admin.Email.Value);
        using (var close = await app.Client.PostAsync(
                   $"api/v1/admin/support/requests/{requestId}/close",
                   null))
        {
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        }

        await app.AuthenticateAsync(customer.Email.Value);
        (version, cursor) = await AssertIncrementalAsync(
            app,
            cursor,
            version,
            request =>
            {
                Assert.Equal(SupportRequestStatus.Closed, request.Status);
                Assert.NotNull(request.ClosedAt);
                Assert.Equal(3, request.Messages.Count);
            });

        await app.AuthenticateAsync(admin.Email.Value);
        using (var reopen = await app.Client.PostAsync(
                   $"api/v1/admin/support/requests/{requestId}/reopen",
                   null))
        {
            Assert.Equal(HttpStatusCode.OK, reopen.StatusCode);
        }

        await app.AuthenticateAsync(customer.Email.Value);
        (version, _) = await AssertIncrementalAsync(
            app,
            cursor,
            version,
            request =>
            {
                Assert.NotEqual(SupportRequestStatus.Closed, request.Status);
                Assert.Null(request.ClosedAt);
                Assert.Equal(3, request.Messages.Count);
            });

        // Чужой пользователь не видит обращение ни в полной, ни в инкрементальной выдаче.
        await app.AuthenticateAsync(stranger.Email.Value);
        using (var foreign = await app.Client.GetAsync("api/v1/sync/support"))
        {
            var body = await ReadAsync<SyncPageResponse<SupportRequestDetailResponse>>(foreign);
            Assert.Empty(body.Items);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Support_full_sync_paginates_by_updated_at()
    {
        await using var app = await TestApp.StartAsync(_database);
        var customer = await app.CreateUserAsync($"sync-support-pages-{Guid.NewGuid():N}@barbersearch.test");
        var admin = await app.CreateUserAsync(
            $"sync-support-pages-admin-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Admin);

        await app.AuthenticateAsync(customer.Email.Value);

        Guid firstId;
        using (var first = await TestApp.PostJsonAsync(
                   app.Client,
                   "api/v1/support/requests",
                   new CreateSupportRequestRequest(SupportTopic.Booking, "First request", "support-page-1")))
        {
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            firstId = (await ReadAsync<SupportRequestDetailResponse>(first)).Id;
        }

        await app.AuthenticateAsync(admin.Email.Value);
        using (var close = await app.Client.PostAsync(
                   $"api/v1/admin/support/requests/{firstId}/close",
                   null))
        {
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        }

        await app.AuthenticateAsync(customer.Email.Value);

        Guid secondId;
        using (var second = await TestApp.PostJsonAsync(
                   app.Client,
                   "api/v1/support/requests",
                   new CreateSupportRequestRequest(SupportTopic.Other, "Second request", "support-page-2")))
        {
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
            secondId = (await ReadAsync<SupportRequestDetailResponse>(second)).Id;
        }

        using (var firstPage = await app.Client.GetAsync("api/v1/sync/support?limit=1"))
        {
            var body = await ReadAsync<SyncPageResponse<SupportRequestDetailResponse>>(firstPage);
            var item = Assert.Single(body.Items);
            Assert.Equal(firstId, item.Id);
            Assert.True(body.HasMore);
            Assert.NotNull(body.NextCursor);

            using var secondPage = await app.Client.GetAsync(
                $"api/v1/sync/support?limit=1&cursor={Uri.EscapeDataString(body.NextCursor!)}");
            var page = await ReadAsync<SyncPageResponse<SupportRequestDetailResponse>>(secondPage);
            Assert.Equal(secondId, Assert.Single(page.Items).Id);
            Assert.False(page.HasMore);
            Assert.NotNull(page.NextCursor);
        }
    }

    private static async Task<(DateTimeOffset Version, string Cursor)> AssertIncrementalAsync(
        TestApp app,
        string cursor,
        DateTimeOffset previousVersion,
        Action<SupportRequestDetailResponse> assert)
    {
        using var response = await app.Client.GetAsync(
            $"api/v1/sync/support?cursor={Uri.EscapeDataString(cursor)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await ReadAsync<SyncPageResponse<SupportRequestDetailResponse>>(response);
        var item = Assert.Single(body.Items);
        Assert.NotNull(item.UpdatedAt);
        Assert.Null(item.DeletedAt);
        Assert.NotNull(item.Data);
        Assert.True(item.UpdatedAt > previousVersion);
        assert(item.Data);
        Assert.NotNull(body.NextCursor);

        return (item.UpdatedAt!.Value, body.NextCursor!);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<T>(JsonOptions);
        Assert.NotNull(body);

        return body!;
    }
}
