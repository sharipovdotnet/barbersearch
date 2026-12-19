using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BarberSearch.Application.Notifications;
using BarberSearch.Application.SupportRequests;
using BarberSearch.Contracts.Admin;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql;
using BarberSearch.Infrastructure.Postgresql.Repositories;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shared;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Чат поддержки на реальной PostgreSQL: клиентский и админский сценарии, права и
/// владение, идемпотентность, keyset-очереди, ограничения БД, конкуренция, Telegram-пинг,
/// очистка по ретенции и отсутствие записей в <c>audit_log</c>.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class SupportChatTests
{
    private const string SUPPORT_REQUESTS = "api/v1/support/requests";
    private const string ADMIN_SUPPORT_REQUESTS = "api/v1/admin/support/requests";
    private const string ADMIN_SUMMARY = "api/v1/admin/summary";
    private const string SUPPORT_ACTIVE = "api/v1/support/active";
    private const string SUPPORT_UNREAD = "api/v1/support/unread-count";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresFixture _database;

    public SupportChatTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task Client_and_admin_chat_flow_is_idempotent_reads_closes_and_reopens()
    {
        await using var app = await TestApp.StartAsync(_database);
        var customer = await app.CreateUserAsync(
            $"support-flow-customer-{Guid.NewGuid():N}@barbersearch.test");
        var admin = await app.CreateUserAsync(
            $"support-flow-admin-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Admin);
        var other = await app.CreateUserAsync(
            $"support-flow-other-{Guid.NewGuid():N}@barbersearch.test");

        var auditBefore = await CountAuditRowsAsync(app);

        await app.AuthenticateAsync(customer.Email.Value);

        using (var create = await TestApp.PostJsonAsync(
                   app.Client,
                   SUPPORT_REQUESTS,
                   new CreateSupportRequestRequest(SupportTopic.Booking, "  Здравствуйте  ", "c-1")))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            var detail = await ReadAsync<SupportRequestDetailResponse>(create);
            Assert.Equal(SupportRequestStatus.AwaitingSupport, detail.Status);
            Assert.Equal(SupportTopic.Booking, detail.Topic);
            Assert.False(detail.HasUnread);
            Assert.Null(detail.ClosedAt);
            var message = Assert.Single(detail.Messages);
            Assert.Equal("Здравствуйте", message.Body);
            Assert.Equal(SupportMessageSender.Customer, message.Sender);
        }

        using (var duplicate = await TestApp.PostJsonAsync(
                   app.Client,
                   SUPPORT_REQUESTS,
                   new CreateSupportRequestRequest(SupportTopic.Other, "Второе", "c-dup")))
        {
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            Assert.Contains(
                ApiErrorCodes.Support.AlreadyActive,
                await duplicate.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        Guid requestId;
        using (var active = await app.Client.GetAsync(SUPPORT_ACTIVE))
        {
            Assert.Equal(HttpStatusCode.OK, active.StatusCode);
            var activeBody = await ReadAsync<ActiveSupportRequestResponse>(active);
            var detail = Assert.IsType<SupportRequestDetailResponse>(activeBody.Request);
            requestId = detail.Id;
            Assert.Single(detail.Messages);
        }

        // Клиентский контракт не отдаёт userId, email и имя клиента.
        using (var activeRaw = await app.Client.GetAsync(SUPPORT_ACTIVE))
        {
            var raw = await activeRaw.Content.ReadAsStringAsync();
            Assert.DoesNotContain("\"userId\"", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(customer.Email.Value, raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Integration", raw, StringComparison.OrdinalIgnoreCase);
        }

        Guid secondMessageId;
        using (var send = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{SUPPORT_REQUESTS}/{requestId}/messages",
                   new SendSupportMessageRequest("  Уточнение  ", "c-2")))
        {
            Assert.Equal(HttpStatusCode.Created, send.StatusCode);
            var message = await ReadAsync<SupportMessageResponse>(send);
            secondMessageId = message.Id;
            Assert.Equal("Уточнение", message.Body);
            Assert.Equal(SupportMessageSender.Customer, message.Sender);
        }

        using (var replay = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{SUPPORT_REQUESTS}/{requestId}/messages",
                   new SendSupportMessageRequest("Другой текст", "c-2")))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            var message = await ReadAsync<SupportMessageResponse>(replay);
            Assert.Equal(secondMessageId, message.Id);
            Assert.Equal("Уточнение", message.Body);
        }

        using (var unread = await app.Client.GetAsync(SUPPORT_UNREAD))
        {
            Assert.Equal(HttpStatusCode.OK, unread.StatusCode);
            Assert.Equal(0, (await ReadAsync<SupportUnreadCountResponse>(unread)).UnreadCount);
        }

        await app.AuthenticateAsync(admin.Email.Value);

        using (var summary = await app.Client.GetAsync(ADMIN_SUMMARY))
        {
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            var body = await ReadAsync<AdminSummaryResponse>(summary);
            Assert.Equal(1, body.Support.AwaitingCount);
        }

        using (var queue = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}?status=awaiting&pageSize=20"))
        {
            Assert.Equal(HttpStatusCode.OK, queue.StatusCode);
            var page = await ReadAsync<PagedResponse<AdminSupportRequestSummaryResponse>>(queue);
            var row = Assert.Single(page.Items);
            Assert.Equal(requestId, row.Id);
            Assert.Equal(SupportRequestStatus.AwaitingSupport, row.Status);
            Assert.Equal(customer.Email.Value, row.Customer.Email, ignoreCase: true);
            Assert.Equal("Integration Test", row.Customer.FullName);
            Assert.True(row.HasUnread);
            Assert.Equal("Уточнение", row.LastMessagePreview);
            Assert.Equal(SupportMessageSender.Customer, row.LastMessageSender);
        }

        using (var detailResponse = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}"))
        {
            Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);
            var detail = await ReadAsync<AdminSupportRequestDetailResponse>(detailResponse);
            Assert.Equal(customer.Id, detail.Customer.Id);
            Assert.Equal(customer.Email.Value, detail.Customer.Email, ignoreCase: true);
            Assert.Equal("Integration Test", detail.Customer.FullName);
            Assert.Equal(UserRole.Customer, detail.Customer.Role);
            Assert.True(detail.Customer.IsActive);
            Assert.False(detail.Customer.IsEmailVerified);
            // PostgreSQL timestamptz хранит микросекунды: допускаем усечение наносекунд.
            Assert.Equal(customer.CreatedAt, detail.Customer.CreatedAt, TimeSpan.FromMilliseconds(1));
            Assert.Empty(detail.RecentBookings);
            Assert.Equal(2, detail.Messages.Count);
            var customerAuthor = detail.Messages[0].Author;
            Assert.NotNull(customerAuthor);
            Assert.Equal(customer.Id, customerAuthor.Id);
            Assert.Equal(UserRole.Customer, customerAuthor.Role);
            Assert.True(detail.HasUnread);
        }

        using (var reply = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}/messages",
                   new SendSupportMessageRequest("  Ответ поддержки  ", "op-1")))
        {
            Assert.Equal(HttpStatusCode.Created, reply.StatusCode);
            var message = await ReadAsync<AdminSupportMessageResponse>(reply);
            Assert.Equal("Ответ поддержки", message.Body);
            Assert.Equal(SupportMessageSender.Operator, message.Sender);
            var replyAuthor = message.Author;
            Assert.NotNull(replyAuthor);
            Assert.Equal(admin.Id, replyAuthor.Id);
            Assert.Equal(admin.Email.Value, replyAuthor.Email, ignoreCase: true);
            Assert.Equal(UserRole.Admin, replyAuthor.Role);
        }

        using (var replayReply = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}/messages",
                   new SendSupportMessageRequest("Повтор", "op-1")))
        {
            Assert.Equal(HttpStatusCode.OK, replayReply.StatusCode);
            var message = await ReadAsync<AdminSupportMessageResponse>(replayReply);
            Assert.Equal("Ответ поддержки", message.Body);
        }

        using (var read = await app.Client.PostAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}/read",
                   null))
        {
            Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        }

        using (var summary = await app.Client.GetAsync(ADMIN_SUMMARY))
        {
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            Assert.Equal(0, (await ReadAsync<AdminSummaryResponse>(summary)).Support.AwaitingCount);
        }

        using (var detailAfterReply = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}"))
        {
            var detail = await ReadAsync<AdminSupportRequestDetailResponse>(detailAfterReply);
            Assert.False(detail.HasUnread);
            Assert.Equal(SupportRequestStatus.AwaitingCustomer, detail.Status);
            Assert.Equal(3, detail.Messages.Count);
            Assert.Equal(SupportMessageSender.Operator, detail.Messages[2].Sender);
            var operatorAuthor = detail.Messages[2].Author;
            Assert.NotNull(operatorAuthor);
            Assert.Equal(admin.Id, operatorAuthor.Id);
        }

        await app.AuthenticateAsync(customer.Email.Value);

        using (var active = await app.Client.GetAsync(SUPPORT_ACTIVE))
        {
            Assert.Equal(HttpStatusCode.OK, active.StatusCode);
            var detail = Assert.IsType<SupportRequestDetailResponse>(
                (await ReadAsync<ActiveSupportRequestResponse>(active)).Request);
            Assert.Equal(SupportRequestStatus.AwaitingCustomer, detail.Status);
            Assert.True(detail.HasUnread);
            Assert.Equal(3, detail.Messages.Count);
        }

        using (var unread = await app.Client.GetAsync(SUPPORT_UNREAD))
        {
            Assert.Equal(HttpStatusCode.OK, unread.StatusCode);
            Assert.Equal(1, (await ReadAsync<SupportUnreadCountResponse>(unread)).UnreadCount);
        }

        using (var read = await app.Client.PostAsync($"{SUPPORT_REQUESTS}/{requestId}/read", null))
        {
            Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        }

        using (var unread = await app.Client.GetAsync(SUPPORT_UNREAD))
        {
            Assert.Equal(HttpStatusCode.OK, unread.StatusCode);
            Assert.Equal(0, (await ReadAsync<SupportUnreadCountResponse>(unread)).UnreadCount);
        }

        using (var send = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{SUPPORT_REQUESTS}/{requestId}/messages",
                   new SendSupportMessageRequest("Ещё вопрос", "c-3")))
        {
            Assert.Equal(HttpStatusCode.Created, send.StatusCode);
        }

        using (var summary = await app.Client.GetAsync(ADMIN_SUMMARY))
        {
            // Сводка под клиентом недоступна, поэтому переключаемся на администратора ниже.
            Assert.Equal(HttpStatusCode.Forbidden, summary.StatusCode);
        }

        await app.AuthenticateAsync(admin.Email.Value);

        using (var summary = await app.Client.GetAsync(ADMIN_SUMMARY))
        {
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            Assert.Equal(1, (await ReadAsync<AdminSummaryResponse>(summary)).Support.AwaitingCount);
        }

        using (var close = await app.Client.PostAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}/close",
                   null))
        {
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
            var detail = await ReadAsync<AdminSupportRequestDetailResponse>(close);
            Assert.Equal(SupportRequestStatus.Closed, detail.Status);
            Assert.NotNull(detail.ClosedAt);
        }

        using (var closeAgain = await app.Client.PostAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}/close",
                   null))
        {
            Assert.Equal(HttpStatusCode.Conflict, closeAgain.StatusCode);
            Assert.Contains(
                ApiErrorCodes.Support.InvalidStatus,
                await closeAgain.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var summary = await app.Client.GetAsync(ADMIN_SUMMARY))
        {
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            Assert.Equal(0, (await ReadAsync<AdminSummaryResponse>(summary)).Support.AwaitingCount);
        }

        await app.AuthenticateAsync(customer.Email.Value);

        using (var active = await app.Client.GetAsync(SUPPORT_ACTIVE))
        {
            Assert.Equal(HttpStatusCode.OK, active.StatusCode);
            Assert.Null((await ReadAsync<ActiveSupportRequestResponse>(active)).Request);
        }

        using (var closedSend = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{SUPPORT_REQUESTS}/{requestId}/messages",
                   new SendSupportMessageRequest("В закрытое", "c-4")))
        {
            Assert.Equal(HttpStatusCode.Conflict, closedSend.StatusCode);
            Assert.Contains(
                ApiErrorCodes.Support.Closed,
                await closedSend.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var history = await app.Client.GetAsync($"{SUPPORT_REQUESTS}?pageSize=10"))
        {
            Assert.Equal(HttpStatusCode.OK, history.StatusCode);
            var page = await ReadAsync<PagedResponse<SupportRequestSummaryResponse>>(history);
            var row = Assert.Single(page.Items);
            Assert.Equal(requestId, row.Id);
            Assert.Equal(SupportRequestStatus.Closed, row.Status);
            Assert.Equal("Ещё вопрос", row.LastMessagePreview);
        }

        await app.AuthenticateAsync(other.Email.Value);

        using (var foreign = await app.Client.GetAsync($"{SUPPORT_REQUESTS}/{requestId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            Assert.Contains(
                ApiErrorCodes.Support.NotFound,
                await foreign.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var foreignSend = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{SUPPORT_REQUESTS}/{requestId}/messages",
                   new SendSupportMessageRequest("Чужое", "c-foreign")))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignSend.StatusCode);
        }

        using (var foreignRead = await app.Client.PostAsync(
                   $"{SUPPORT_REQUESTS}/{requestId}/read",
                   null))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignRead.StatusCode);
        }

        using (var contact = await app.Client.GetAsync(SUPPORT_ACTIVE))
        {
            Assert.Equal(HttpStatusCode.OK, contact.StatusCode);
            Assert.Null((await ReadAsync<ActiveSupportRequestResponse>(contact)).Request);
        }

        await app.AuthenticateAsync(admin.Email.Value);

        using (var closedAdminSend = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}/messages",
                   new SendSupportMessageRequest("В закрытое", "op-2")))
        {
            Assert.Equal(HttpStatusCode.Conflict, closedAdminSend.StatusCode);
            Assert.Contains(
                ApiErrorCodes.Support.Closed,
                await closedAdminSend.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var reopen = await app.Client.PostAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}/reopen",
                   null))
        {
            Assert.Equal(HttpStatusCode.OK, reopen.StatusCode);
            var detail = await ReadAsync<AdminSupportRequestDetailResponse>(reopen);
            Assert.Equal(SupportRequestStatus.AwaitingSupport, detail.Status);
            Assert.Null(detail.ClosedAt);
        }

        using (var reopenAgain = await app.Client.PostAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}/reopen",
                   null))
        {
            Assert.Equal(HttpStatusCode.Conflict, reopenAgain.StatusCode);
            Assert.Contains(
                ApiErrorCodes.Support.InvalidStatus,
                await reopenAgain.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        // Переписка не пишется в audit_log.
        Assert.Equal(auditBefore, await CountAuditRowsAsync(app));

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var request = await db.SupportRequests
                .AsNoTracking()
                .Include(x => x.Messages)
                .SingleAsync(x => x.Id == requestId);
            Assert.Equal(customer.Id, request.UserId);
            Assert.Equal(SupportRequestStatus.AwaitingSupport, request.Status);
            Assert.Equal(4, request.Messages.Count);
            Assert.Contains(
                request.Messages,
                message => message.Sender == SupportMessageSender.Operator
                    && message.AuthorUserId == admin.Id);
        }
    }

    [Fact(Timeout = 120_000)]
    public async Task Access_is_anonymous_401_non_admin_403_and_foreign_or_missing_404()
    {
        await using var app = await TestApp.StartAsync(_database);
        var customer = await app.CreateUserAsync(
            $"support-access-customer-{Guid.NewGuid():N}@barbersearch.test");
        var other = await app.CreateUserAsync(
            $"support-access-other-{Guid.NewGuid():N}@barbersearch.test");
        var barber = await app.CreateUserAsync(
            $"support-access-barber-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Barber);
        var admin = await app.CreateUserAsync(
            $"support-access-admin-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Admin);

        using (var anonymousActive = await app.Client.GetAsync(SUPPORT_ACTIVE))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousActive.StatusCode);
        }

        using (var anonymousCreate = await TestApp.PostJsonAsync(
                   app.Client,
                   SUPPORT_REQUESTS,
                   new CreateSupportRequestRequest(SupportTopic.Other, "Текст", "c-1")))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousCreate.StatusCode);
        }

        using (var anonymousAdmin = await app.Client.GetAsync(ADMIN_SUPPORT_REQUESTS))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousAdmin.StatusCode);
        }

        await app.AuthenticateAsync(customer.Email.Value);

        using (var create = await TestApp.PostJsonAsync(
                   app.Client,
                   SUPPORT_REQUESTS,
                   new CreateSupportRequestRequest(SupportTopic.Other, "Текст", "c-1")))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        }

        Guid requestId;
        using (var active = await app.Client.GetAsync(SUPPORT_ACTIVE))
        {
            requestId = Assert.IsType<SupportRequestDetailResponse>(
                (await ReadAsync<ActiveSupportRequestResponse>(active)).Request).Id;
        }

        using (var forbiddenList = await app.Client.GetAsync(ADMIN_SUPPORT_REQUESTS))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenList.StatusCode);
        }

        using (var forbiddenDetail = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenDetail.StatusCode);
        }

        using (var forbiddenSummary = await app.Client.GetAsync(ADMIN_SUMMARY))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenSummary.StatusCode);
        }

        using (var forbiddenClose = await app.Client.PostAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}/close",
                   null))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenClose.StatusCode);
        }

        await app.AuthenticateAsync(barber.Email.Value);

        using (var forbiddenBarber = await app.Client.GetAsync(ADMIN_SUPPORT_REQUESTS))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenBarber.StatusCode);
        }

        using (var forbiddenBarberSummary = await app.Client.GetAsync(ADMIN_SUMMARY))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenBarberSummary.StatusCode);
        }

        await app.AuthenticateAsync(other.Email.Value);

        using (var foreignDetail = await app.Client.GetAsync(
                   $"{SUPPORT_REQUESTS}/{requestId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignDetail.StatusCode);
        }

        using (var foreignSend = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{SUPPORT_REQUESTS}/{requestId}/messages",
                   new SendSupportMessageRequest("Текст", "c-foreign")))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignSend.StatusCode);
        }

        using (var foreignRead = await app.Client.PostAsync(
                   $"{SUPPORT_REQUESTS}/{requestId}/read",
                   null))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignRead.StatusCode);
        }

        using (var missing = await app.Client.GetAsync(
                   $"{SUPPORT_REQUESTS}/{Guid.CreateVersion7()}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        await app.AuthenticateAsync(admin.Email.Value);

        using (var adminMissing = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{Guid.CreateVersion7()}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, adminMissing.StatusCode);
        }

        using (var forbiddenCloseMissing = await app.Client.PostAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{Guid.CreateVersion7()}/close",
                   null))
        {
            Assert.Equal(HttpStatusCode.NotFound, forbiddenCloseMissing.StatusCode);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Concurrent_create_message_close_and_xmin_are_safe()
    {
        await using var app = await TestApp.StartAsync(_database);
        var customer = await app.CreateUserAsync(
            $"support-concurrency-customer-{Guid.NewGuid():N}@barbersearch.test");
        var admin = await app.CreateUserAsync(
            $"support-concurrency-admin-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Admin);

        var customerTokens = await app.LoginAsync(customer.Email.Value);
        var adminTokens = await app.LoginAsync(admin.Email.Value);
        using var customerClientA = CreateBearerClient(app, customerTokens.AccessToken);
        using var customerClientB = CreateBearerClient(app, customerTokens.AccessToken);
        using var adminClientA = CreateBearerClient(app, adminTokens.AccessToken);
        using var adminClientB = CreateBearerClient(app, adminTokens.AccessToken);

        var createBody = new CreateSupportRequestRequest(SupportTopic.Other, "Текст", "c-1");
        var createResponses = await Task.WhenAll(
            TestApp.PostJsonAsync(customerClientA, SUPPORT_REQUESTS, createBody),
            TestApp.PostJsonAsync(customerClientB, SUPPORT_REQUESTS, createBody));

        try
        {
            var statuses = createResponses.Select(response => response.StatusCode).ToArray();
            Assert.Contains(HttpStatusCode.Created, statuses);
            Assert.Contains(HttpStatusCode.Conflict, statuses);
            var conflict = Assert.Single(
                createResponses,
                response => response.StatusCode == HttpStatusCode.Conflict);
            Assert.Contains(
                ApiErrorCodes.Support.AlreadyActive,
                await conflict.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
        finally
        {
            foreach (var response in createResponses)
            {
                response.Dispose();
            }
        }

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(1, await db.SupportRequests.AsNoTracking().CountAsync());
        }

        Guid requestId;
        using (var active = await customerClientA.GetAsync(SUPPORT_ACTIVE))
        {
            requestId = Assert.IsType<SupportRequestDetailResponse>(
                (await ReadAsync<ActiveSupportRequestResponse>(active)).Request).Id;
        }

        var messageBody = new SendSupportMessageRequest("Одновременное", "c-dup");
        var messageResponses = await Task.WhenAll(
            TestApp.PostJsonAsync(
                customerClientA,
                $"{SUPPORT_REQUESTS}/{requestId}/messages",
                messageBody),
            TestApp.PostJsonAsync(
                customerClientB,
                $"{SUPPORT_REQUESTS}/{requestId}/messages",
                messageBody));

        try
        {
            var statuses = messageResponses.Select(response => response.StatusCode).ToArray();
            Assert.Contains(HttpStatusCode.Created, statuses);
            Assert.Contains(HttpStatusCode.OK, statuses);
            var bodies = await Task.WhenAll(
                messageResponses.Select(response =>
                    response.Content.ReadFromJsonAsync<SupportMessageResponse>(JsonOptions)));
            Assert.All(bodies, body => Assert.NotNull(body));
            var ids = bodies.Select(body => body!.Id).Distinct().ToList();
            Assert.Single(ids);
        }
        finally
        {
            foreach (var response in messageResponses)
            {
                response.Dispose();
            }
        }

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var messageCount = await db.SupportMessages
                .AsNoTracking()
                .CountAsync(message => message.RequestId == requestId);
            Assert.Equal(2, messageCount);
        }

        // Детерминированная проверка xmin: два контекста читают одно обращение до записи.
        await using (var scopeA = app.Services.CreateAsyncScope())
        await using (var scopeB = app.Services.CreateAsyncScope())
        {
            var repositoryA = scopeA.ServiceProvider
                .GetRequiredService<ISupportRequestRepository>();
            var repositoryB = scopeB.ServiceProvider
                .GetRequiredService<ISupportRequestRepository>();

            var loadedA = await repositoryA.GetByIdAsync(requestId);
            var loadedB = await repositoryB.GetByIdAsync(requestId);
            Assert.True(loadedA.IsSuccess);
            Assert.True(loadedB.IsSuccess);

            var now = DateTimeOffset.UtcNow;
            Assert.True(loadedA.Value.MarkReadByCustomer(now).IsSuccess);
            Assert.True((await repositoryA.UpdateAsync(loadedA.Value)).IsSuccess);

            Assert.True(loadedB.Value.MarkReadByCustomer(now.AddSeconds(1)).IsSuccess);
            var stale = await repositoryB.UpdateAsync(loadedB.Value);

            Assert.True(stale.IsFailure);
            Assert.Equal(ErrorType.CONFLICT, stale.Error.Errors[0].Type);
            Assert.Equal(
                ApiErrorCodes.Support.UpdateConcurrencyConflict,
                stale.Error.Errors[0].Code);
        }

        var closeResponses = await Task.WhenAll(
            adminClientA.PostAsync($"{ADMIN_SUPPORT_REQUESTS}/{requestId}/close", null),
            adminClientB.PostAsync($"{ADMIN_SUPPORT_REQUESTS}/{requestId}/close", null));

        try
        {
            var statuses = closeResponses.Select(response => response.StatusCode).ToArray();
            Assert.Contains(HttpStatusCode.OK, statuses);
            Assert.Contains(HttpStatusCode.Conflict, statuses);
        }
        finally
        {
            foreach (var response in closeResponses)
            {
                response.Dispose();
            }
        }

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var status = await db.SupportRequests
                .AsNoTracking()
                .Where(request => request.Id == requestId)
                .Select(request => request.Status)
                .SingleAsync();
            Assert.Equal(SupportRequestStatus.Closed, status);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Keyset_pagination_order_and_cursor_scope_are_enforced()
    {
        await using var app = await TestApp.StartAsync(_database);
        var admin = await app.CreateUserAsync(
            $"support-paging-admin-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Admin);
        var baseTime = new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);

        var awaitingUsers = new List<User>();
        var waitingUsers = new List<User>();
        var awaitingIds = new List<Guid>();
        var waitingIds = new List<Guid>();

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            for (var index = 1; index <= 3; index++)
            {
                var user = await app.CreateUserAsync(
                    $"support-paging-awaiting-{index}-{Guid.NewGuid():N}@barbersearch.test");
                awaitingUsers.Add(user);
                var request = Require(SupportRequest.Create(
                    user.Id,
                    SupportTopic.Other,
                    $"Ждёт {index}",
                    $"c-awaits-{index}",
                    baseTime.AddMinutes(index)));
                db.SupportRequests.Add(request);
                awaitingIds.Add(request.Id);
            }

            for (var index = 1; index <= 2; index++)
            {
                var user = await app.CreateUserAsync(
                    $"support-paging-waiting-{index}-{Guid.NewGuid():N}@barbersearch.test");
                waitingUsers.Add(user);
                var request = Require(SupportRequest.Create(
                    user.Id,
                    SupportTopic.Other,
                    $"Ждёт клиента {index}",
                    $"c-waits-{index}",
                    baseTime.AddMinutes(10 + index)));
                Require(request.AddOperatorMessage(
                    admin.Id,
                    "Ответ",
                    $"op-{index}",
                    baseTime.AddMinutes(10 + index).AddSeconds(30)));
                db.SupportRequests.Add(request);
                waitingIds.Add(request.Id);
            }

            var historyUser = await app.CreateUserAsync(
                $"support-paging-history-{Guid.NewGuid():N}@barbersearch.test");
            var longText = new string('а', 250);
            var closedRequests = new List<SupportRequest>();
            for (var index = 1; index <= 3; index++)
            {
                var body = index == 3 ? longText : $"Закрытое {index}";
                var request = Require(SupportRequest.Create(
                    historyUser.Id,
                    SupportTopic.Other,
                    body,
                    $"c-closed-{index}",
                    baseTime.AddMinutes(20 + index)));
                Require(request.Close(baseTime.AddMinutes(21 + index)));
                closedRequests.Add(request);
            }

            db.SupportRequests.AddRange(closedRequests);
            await db.SaveChangesAsync();

            // Администратор аутентифицируется ниже; пользователь истории нужен для проверки.
            _ = historyUser;
        }

        await app.AuthenticateAsync(admin.Email.Value);

        SupportRequestCursor? firstCursor = null;
        using (var first = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}?status=awaiting&pageSize=2"))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var page = await ReadAsync<PagedResponse<AdminSupportRequestSummaryResponse>>(first);
            Assert.Equal(
                new[] { awaitingIds[0], awaitingIds[1] },
                page.Items.Select(row => row.Id).ToArray());
            Assert.NotNull(page.NextCursor);
            firstCursor = SupportRequestCursor.Decode(
                page.NextCursor!,
                SupportRequestCursor.SCOPE_AWAITING).Value;
        }

        using (var second = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}?status=awaiting&pageSize=2&cursor={Uri.EscapeDataString(firstCursor!.Encode())}"))
        {
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
            var page = await ReadAsync<PagedResponse<AdminSupportRequestSummaryResponse>>(second);
            Assert.Equal(awaitingIds[2], Assert.Single(page.Items).Id);
            Assert.Null(page.NextCursor);
        }

        using (var wrongScope = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}?status=closed&cursor={Uri.EscapeDataString(firstCursor.Encode())}"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrongScope.StatusCode);
            Assert.Contains(
                ApiErrorCodes.Support.CursorInvalid,
                await wrongScope.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var waiting = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}?status=waiting&pageSize=10"))
        {
            Assert.Equal(HttpStatusCode.OK, waiting.StatusCode);
            var page = await ReadAsync<PagedResponse<AdminSupportRequestSummaryResponse>>(waiting);
            Assert.Equal(
                new[] { waitingIds[1], waitingIds[0] },
                page.Items.Select(row => row.Id).ToArray());
        }

        using (var closed = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}?status=closed&pageSize=10"))
        {
            Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
            var page = await ReadAsync<PagedResponse<AdminSupportRequestSummaryResponse>>(closed);
            Assert.Equal(3, page.Items.Count);
            Assert.True(page.Items[0].LastMessageAt > page.Items[1].LastMessageAt);
            Assert.True(page.Items[1].LastMessageAt > page.Items[2].LastMessageAt);
        }

        using (var all = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}?status=all&pageSize=100"))
        {
            Assert.Equal(HttpStatusCode.OK, all.StatusCode);
            var page = await ReadAsync<PagedResponse<AdminSupportRequestSummaryResponse>>(all);
            Assert.Equal(8, page.Items.Count);
            Assert.True(page.Items[0].LastMessageAt >= page.Items[^1].LastMessageAt);
        }

        using (var invalidStatus = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}?status=bogus"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidStatus.StatusCode);
            Assert.Contains(
                ApiErrorCodes.Support.InvalidStatus,
                await invalidStatus.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var invalidPageSize = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}?pageSize=0"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidPageSize.StatusCode);
            Assert.Contains(
                ApiErrorCodes.Support.PageSizeInvalid,
                await invalidPageSize.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var brokenCursor = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}?cursor=broken"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, brokenCursor.StatusCode);
            Assert.Contains(
                ApiErrorCodes.Support.CursorInvalid,
                await brokenCursor.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var summary = await app.Client.GetAsync(ADMIN_SUMMARY))
        {
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            Assert.Equal(3, (await ReadAsync<AdminSummaryResponse>(summary)).Support.AwaitingCount);
        }

        using (var awaitingCount = await app.Client.GetAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}?status=awaiting&pageSize=100"))
        {
            Assert.Equal(HttpStatusCode.OK, awaitingCount.StatusCode);
            var page = await ReadAsync<PagedResponse<AdminSupportRequestSummaryResponse>>(
                awaitingCount);
            Assert.Equal(3, page.Items.Count);
        }

        // История клиента: только закрытые, свежие сверху, превью до 200 символов.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var historyRequest = await db.SupportRequests
                .AsNoTracking()
                .Where(request => request.Status == SupportRequestStatus.Closed)
                .OrderByDescending(request => request.LastMessageAt)
                .FirstAsync();
            var historyUserId = historyRequest.UserId;
            var historyUser = await db.Users
                .AsNoTracking()
                .SingleAsync(user => user.Id == historyUserId);

            await app.AuthenticateAsync(historyUser.Email.Value);

            using var firstPage = await app.Client.GetAsync($"{SUPPORT_REQUESTS}?pageSize=1");
            Assert.Equal(HttpStatusCode.OK, firstPage.StatusCode);
            var page = await ReadAsync<PagedResponse<SupportRequestSummaryResponse>>(firstPage);
            var latest = Assert.Single(page.Items);
            Assert.Equal(200, latest.LastMessagePreview.Length);
            Assert.NotNull(page.NextCursor);

            using var secondPage = await app.Client.GetAsync(
                $"{SUPPORT_REQUESTS}?pageSize=2&cursor={Uri.EscapeDataString(page.NextCursor!)}");
            Assert.Equal(HttpStatusCode.OK, secondPage.StatusCode);
            var second = await ReadAsync<PagedResponse<SupportRequestSummaryResponse>>(secondPage);
            Assert.Equal(2, second.Items.Count);
            Assert.True(latest.LastMessageAt >= second.Items[0].LastMessageAt);
            Assert.Null(second.NextCursor);

            using var wrongClientCursor = await app.Client.GetAsync(
                $"{SUPPORT_REQUESTS}?cursor={Uri.EscapeDataString(firstCursor.Encode())}");
            Assert.Equal(HttpStatusCode.BadRequest, wrongClientCursor.StatusCode);
            Assert.Contains(
                ApiErrorCodes.Support.CursorInvalid,
                await wrongClientCursor.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Database_constraints_cascade_and_set_null_author_work()
    {
        await using var app = await TestApp.StartAsync(_database);
        var customer = await app.CreateUserAsync(
            $"support-db-customer-{Guid.NewGuid():N}@barbersearch.test");
        var constraintUser = await app.CreateUserAsync(
            $"support-db-constraint-{Guid.NewGuid():N}@barbersearch.test");
        var cascadeUser = await app.CreateUserAsync(
            $"support-db-cascade-{Guid.NewGuid():N}@barbersearch.test");
        var admin = await app.CreateUserAsync(
            $"support-db-admin-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Admin);

        Guid requestId;

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var repository = scope.ServiceProvider
                .GetRequiredService<ISupportRequestRepository>();

            var first = Require(SupportRequest.Create(
                customer.Id,
                SupportTopic.Booking,
                "Первое",
                "c-1",
                DateTimeOffset.UtcNow));
            Assert.True((await repository.AddAsync(first)).IsSuccess);
            requestId = first.Id;

            // Частичный уникальный индекс активного обращения ловит гонку второго POST.
            var second = Require(SupportRequest.Create(
                customer.Id,
                SupportTopic.Other,
                "Второе",
                "c-2",
                DateTimeOffset.UtcNow));
            var duplicateActive = await repository.AddAsync(second);
            Assert.True(duplicateActive.IsFailure);
            Assert.Equal(ErrorType.CONFLICT, duplicateActive.Error.Errors[0].Type);
            Assert.Equal(
                ApiErrorCodes.Support.AddUniqueViolation,
                duplicateActive.Error.Errors[0].Code);

            // Уникальность client_message_id внутри обращения.
            var duplicateMessageId = Guid.CreateVersion7();
            var uniqueException = await Record.ExceptionAsync(() =>
                db.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO support_messages (id, request_id, sender, author_user_id, body, client_message_id, created_at) VALUES ({duplicateMessageId}, {requestId}, 'Customer', {customer.Id}, 'Дубль', 'c-1', now())"));
            var unique = Assert.IsType<PostgresException>(uniqueException);
            Assert.Equal(PostgresErrorCodes.UniqueViolation, unique.SqlState);
            Assert.Equal(
                "ux_support_messages_request_client_message_id",
                unique.ConstraintName);

            // Check-ограничения темы и согласованности closed_at.
            var badTopicId = Guid.CreateVersion7();
            var topicException = await Record.ExceptionAsync(() =>
                db.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO support_requests (id, user_id, topic, status, last_message_at, closed_at, created_at, updated_at) VALUES ({badTopicId}, {constraintUser.Id}, 'Bogus', 'AwaitingSupport', now(), NULL, now(), now())"));
            var topic = Assert.IsType<PostgresException>(topicException);
            Assert.Equal(PostgresErrorCodes.CheckViolation, topic.SqlState);
            Assert.Equal("ck_support_requests_topic", topic.ConstraintName);

            var badClosedId = Guid.CreateVersion7();
            var closedException = await Record.ExceptionAsync(() =>
                db.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO support_requests (id, user_id, topic, status, last_message_at, closed_at, created_at, updated_at) VALUES ({badClosedId}, {constraintUser.Id}, 'Other', 'AwaitingSupport', now(), now(), now(), now())"));
            var closed = Assert.IsType<PostgresException>(closedException);
            Assert.Equal(PostgresErrorCodes.CheckViolation, closed.SqlState);
            Assert.Equal("ck_support_requests_closed_at", closed.ConstraintName);

            // Пустое тело сообщения: check-ограничение тела.
            var emptyBodyId = Guid.CreateVersion7();
            var bodyException = await Record.ExceptionAsync(() =>
                db.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO support_messages (id, request_id, sender, author_user_id, body, client_message_id, created_at) VALUES ({emptyBodyId}, {requestId}, 'Customer', {customer.Id}, '', 'c-empty', now())"));
            var body = Assert.IsType<PostgresException>(bodyException);
            Assert.Equal(PostgresErrorCodes.CheckViolation, body.SqlState);
            Assert.Equal("ck_support_messages_body", body.ConstraintName);

            // Автор-администратор: удаление пользователя обнуляет author_user_id.
            var withAdmin = Require(SupportRequest.Create(
                constraintUser.Id,
                SupportTopic.Other,
                "С ответом",
                "c-admin",
                DateTimeOffset.UtcNow));
            Require(withAdmin.AddOperatorMessage(
                admin.Id,
                "Ответ администратора",
                "op-1",
                DateTimeOffset.UtcNow.AddMinutes(1)));
            db.SupportRequests.Add(withAdmin);
            await db.SaveChangesAsync();

            // Каскад: удаление пользователя уносит его обращения и сообщения.
            var cascadeRequest = Require(SupportRequest.Create(
                cascadeUser.Id,
                SupportTopic.Other,
                "Удалится",
                "c-cascade",
                DateTimeOffset.UtcNow));
            db.SupportRequests.Add(cascadeRequest);
            await db.SaveChangesAsync();

            var trackedCascadeUser = await db.Users.SingleAsync(user => user.Id == cascadeUser.Id);
            db.Users.Remove(trackedCascadeUser);
            await db.SaveChangesAsync();

            Assert.False(await db.SupportRequests
                .AsNoTracking()
                .AnyAsync(request => request.Id == cascadeRequest.Id));
            Assert.False(await db.SupportMessages
                .AsNoTracking()
                .AnyAsync(message => message.RequestId == cascadeRequest.Id));

            var trackedAdmin = await db.Users.SingleAsync(user => user.Id == admin.Id);
            db.Users.Remove(trackedAdmin);
            await db.SaveChangesAsync();

            var adminMessage = await db.SupportMessages
                .AsNoTracking()
                .SingleAsync(message =>
                    message.RequestId == withAdmin.Id
                    && message.Sender == SupportMessageSender.Operator);
            Assert.Null(adminMessage.AuthorUserId);
            Assert.True(await db.SupportRequests
                .AsNoTracking()
                .AnyAsync(request => request.Id == withAdmin.Id));
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Telegram_ping_is_sent_only_for_new_customer_message_without_pii()
    {
        var telegram = new CapturingTelegramSender();
        await using var app = await TestApp.StartAsync(
            _database,
            new Dictionary<string, string?>
            {
                ["Support__TelegramChatId"] = "-1001234567890",
                ["App__PublicUrl"] = "https://support.example/"
            },
            telegramSender: telegram);
        var customer = await app.CreateUserAsync(
            $"support-ping-customer-{Guid.NewGuid():N}@barbersearch.test");
        var admin = await app.CreateUserAsync(
            $"support-ping-admin-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Admin);

        await app.AuthenticateAsync(customer.Email.Value);

        Guid requestId;
        using (var create = await TestApp.PostJsonAsync(
                   app.Client,
                   SUPPORT_REQUESTS,
                   new CreateSupportRequestRequest(
                       SupportTopic.Booking,
                       "Секретный текст перового сообщения",
                       "c-1")))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            requestId = (await ReadAsync<SupportRequestDetailResponse>(create)).Id;
        }

        var firstPing = Assert.Single(telegram.Messages);
        Assert.Equal(-1001234567890, firstPing.ChatId);
        Assert.Contains("Тема: Запись", firstPing.Text, StringComparison.Ordinal);
        Assert.Contains(
            $"https://support.example/admin/support/{requestId}",
            firstPing.Text,
            StringComparison.Ordinal);
        AssertNoPii(firstPing.Text, customer, "Секретный текст");

        // Повтор первого сообщения по clientMessageId не пингует.
        using (var replay = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{SUPPORT_REQUESTS}/{requestId}/messages",
                   new SendSupportMessageRequest("Повтор", "c-1")))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        }

        Assert.Single(telegram.Messages);

        using (var send = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{SUPPORT_REQUESTS}/{requestId}/messages",
                   new SendSupportMessageRequest("Второе секретное сообщение", "c-2")))
        {
            Assert.Equal(HttpStatusCode.Created, send.StatusCode);
        }

        Assert.Equal(2, telegram.Messages.Count);
        AssertNoPii(telegram.Messages[1].Text, customer, "Второе секретное");

        await app.AuthenticateAsync(admin.Email.Value);

        using (var reply = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}/messages",
                   new SendSupportMessageRequest("Ответ оператора", "op-1")))
        {
            Assert.Equal(HttpStatusCode.Created, reply.StatusCode);
        }

        using (var read = await app.Client.PostAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}/read",
                   null))
        {
            Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        }

        using (var close = await app.Client.PostAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}/close",
                   null))
        {
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        }

        using (var reopen = await app.Client.PostAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}/reopen",
                   null))
        {
            Assert.Equal(HttpStatusCode.OK, reopen.StatusCode);
        }

        Assert.Equal(2, telegram.Messages.Count);
        Assert.All(telegram.Messages, message =>
            AssertNoPii(message.Text, customer, "Секретный текст"));
    }

    [Fact(Timeout = 120_000)]
    public async Task Telegram_ping_is_disabled_or_skipped_without_public_url_and_does_not_break_api()
    {
        var disabledTelegram = new CapturingTelegramSender();
        await using (var app = await TestApp.StartAsync(
            _database,
            telegramSender: disabledTelegram))
        {
            var customer = await app.CreateUserAsync(
                $"support-ping-off-{Guid.NewGuid():N}@barbersearch.test");
            await app.AuthenticateAsync(customer.Email.Value);

            using var create = await TestApp.PostJsonAsync(
                app.Client,
                SUPPORT_REQUESTS,
                new CreateSupportRequestRequest(SupportTopic.Other, "Текст", "c-1"));
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            Assert.Empty(disabledTelegram.Messages);
        }

        var noUrlTelegram = new CapturingTelegramSender();
        await using (var app = await TestApp.StartAsync(
            _database,
            new Dictionary<string, string?>
            {
                ["Support__TelegramChatId"] = "-42",
                ["App__PublicUrl"] = string.Empty
            },
            telegramSender: noUrlTelegram))
        {
            var customer = await app.CreateUserAsync(
                $"support-ping-no-url-{Guid.NewGuid():N}@barbersearch.test");
            await app.AuthenticateAsync(customer.Email.Value);

            using var create = await TestApp.PostJsonAsync(
                app.Client,
                SUPPORT_REQUESTS,
                new CreateSupportRequestRequest(SupportTopic.Other, "Текст", "c-1"));
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            Assert.Empty(noUrlTelegram.Messages);
        }

        var failingTelegram = new FailingTelegramSender();
        await using (var app = await TestApp.StartAsync(
            _database,
            new Dictionary<string, string?>
            {
                ["Support__TelegramChatId"] = "-42",
                ["App__PublicUrl"] = "https://support.example"
            },
            telegramSender: failingTelegram))
        {
            var customer = await app.CreateUserAsync(
                $"support-ping-fail-{Guid.NewGuid():N}@barbersearch.test");
            await app.AuthenticateAsync(customer.Email.Value);

            using var create = await TestApp.PostJsonAsync(
                app.Client,
                SUPPORT_REQUESTS,
                new CreateSupportRequestRequest(SupportTopic.Other, "Текст", "c-1"));
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            Assert.Equal(1, failingTelegram.CallCount);

            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(1, await db.SupportRequests.AsNoTracking().CountAsync());
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Admin_card_returns_customer_context_and_three_recent_bookings()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Support Context Barber");
        var customer = await app.CreateUserAsync(
            $"support-card-customer-{Guid.NewGuid():N}@barbersearch.test");
        var admin = await app.CreateUserAsync(
            $"support-card-admin-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Admin);

        var startAt = DateTimeOffset.UtcNow.AddDays(3);
        for (var index = 0; index < 4; index++)
        {
            await data.CreateBookingAsync(
                barber,
                customer.Id,
                startAt.AddHours(index),
                BookingStatus.Pending);
        }

        await app.AuthenticateAsync(customer.Email.Value);

        Guid requestId;
        using (var create = await TestApp.PostJsonAsync(
                   app.Client,
                   SUPPORT_REQUESTS,
                   new CreateSupportRequestRequest(SupportTopic.Booking, "Вопрос", "c-1")))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            requestId = (await ReadAsync<SupportRequestDetailResponse>(create)).Id;
        }

        await app.AuthenticateAsync(admin.Email.Value);

        using var detailResponse = await app.Client.GetAsync(
            $"{ADMIN_SUPPORT_REQUESTS}/{requestId}");
        Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);
        var detail = await ReadAsync<AdminSupportRequestDetailResponse>(detailResponse);

        Assert.Equal(customer.Id, detail.Customer.Id);
        Assert.Equal(customer.Email.Value, detail.Customer.Email, ignoreCase: true);
        Assert.Equal("Integration Test", detail.Customer.FullName);
        Assert.Equal(UserRole.Customer, detail.Customer.Role);
        Assert.True(detail.Customer.IsActive);
        Assert.False(detail.Customer.IsEmailVerified);
        Assert.Equal(customer.CreatedAt, detail.Customer.CreatedAt, TimeSpan.FromMilliseconds(1));

        Assert.Equal(3, detail.RecentBookings.Count);
        Assert.Equal(
            startAt.AddHours(3),
            detail.RecentBookings[0].StartAt,
            TimeSpan.FromMilliseconds(1));
        Assert.Equal(
            startAt.AddHours(2),
            detail.RecentBookings[1].StartAt,
            TimeSpan.FromMilliseconds(1));
        Assert.Equal(
            startAt.AddHours(1),
            detail.RecentBookings[2].StartAt,
            TimeSpan.FromMilliseconds(1));
        Assert.All(detail.RecentBookings, booking =>
        {
            Assert.Equal(BookingStatus.Pending, booking.Status);
            Assert.Equal(barber.HairService.Name, booking.ServiceName);
            Assert.Equal(barber.Profile.DisplayName.Value, booking.BarberName);
            Assert.Equal(barber.Salon.Name, booking.SalonName);
            Assert.Equal(barber.Salon.TimeZoneId, booking.SalonTimeZoneId);
        });
    }

    [Fact(Timeout = 180_000)]
    public async Task Cleanup_deletes_only_old_closed_requests_and_is_idempotent()
    {
        var now = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        var time = new MutableTimeProvider();
        time.SetUtcNow(now);

        await using var app = await TestApp.StartAsync(
            _database,
            new Dictionary<string, string?> { ["Support__RetentionDays"] = "30" },
            timeProvider: time);

        var oldClosedUser = await app.CreateUserAsync(
            $"support-cleanup-old-{Guid.NewGuid():N}@barbersearch.test");
        var boundaryUser = await app.CreateUserAsync(
            $"support-cleanup-boundary-{Guid.NewGuid():N}@barbersearch.test");
        var freshUser = await app.CreateUserAsync(
            $"support-cleanup-fresh-{Guid.NewGuid():N}@barbersearch.test");
        var activeUser = await app.CreateUserAsync(
            $"support-cleanup-active-{Guid.NewGuid():N}@barbersearch.test");

        Guid oldRequestId;
        Guid boundaryRequestId;
        Guid freshRequestId;
        Guid activeRequestId;

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var oldClosed = Require(SupportRequest.Create(
                oldClosedUser.Id,
                SupportTopic.Other,
                "Старое закрытое",
                "c-old",
                now.AddDays(-100)));
            Require(oldClosed.Close(now.AddDays(-31)));
            oldRequestId = oldClosed.Id;

            var boundary = Require(SupportRequest.Create(
                boundaryUser.Id,
                SupportTopic.Other,
                "Граница",
                "c-boundary",
                now.AddDays(-40)));
            Require(boundary.Close(now.AddDays(-30)));
            boundaryRequestId = boundary.Id;

            var fresh = Require(SupportRequest.Create(
                freshUser.Id,
                SupportTopic.Other,
                "Свежее закрытое",
                "c-fresh",
                now.AddDays(-10)));
            Require(fresh.Close(now.AddDays(-5)));
            freshRequestId = fresh.Id;

            var active = Require(SupportRequest.Create(
                activeUser.Id,
                SupportTopic.Other,
                "Старое активное",
                "c-active",
                now.AddDays(-100)));
            activeRequestId = active.Id;

            db.SupportRequests.AddRange(oldClosed, boundary, fresh, active);
            await db.SaveChangesAsync();
        }

        var deleted = await app.RunSupportCleanupAsync();
        Assert.Equal(1, deleted);

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            Assert.False(await db.SupportRequests
                .AsNoTracking()
                .AnyAsync(request => request.Id == oldRequestId));
            Assert.False(await db.SupportMessages
                .AsNoTracking()
                .AnyAsync(message => message.RequestId == oldRequestId));
            Assert.True(await db.SupportRequests
                .AsNoTracking()
                .AnyAsync(request => request.Id == boundaryRequestId));
            Assert.True(await db.SupportRequests
                .AsNoTracking()
                .AnyAsync(request => request.Id == freshRequestId));
            Assert.True(await db.SupportRequests
                .AsNoTracking()
                .AnyAsync(request => request.Id == activeRequestId));
            Assert.Equal(3, await db.SupportRequests.AsNoTracking().CountAsync());
        }

        // Повторный прогон безопасен.
        Assert.Equal(0, await app.RunSupportCleanupAsync());
    }

    private static async Task<int> CountAuditRowsAsync(TestApp app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.AuditLogs.AsNoTracking().CountAsync();
    }

    private static HttpClient CreateBearerClient(TestApp app, string accessToken)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", accessToken);

        return client;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var value = JsonSerializer.Deserialize<T>(body, JsonOptions);

        Assert.NotNull(value);

        return value;
    }

    private static void AssertNoPii(string text, User customer, string secretBodyPrefix)
    {
        Assert.DoesNotContain(secretBodyPrefix, text, StringComparison.Ordinal);
        Assert.DoesNotContain(customer.Email.Value, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(customer.FirstName, text, StringComparison.Ordinal);
        Assert.DoesNotContain(customer.LastName, text, StringComparison.Ordinal);
    }

    private static T Require<T>(Result<T, Failure> result)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException(
                $"Seeding failed: {string.Join("; ", result.Error.Errors.Select(error => $"{error.Code}: {error.Message}"))}");
        }

        return result.Value;
    }

    private static UnitResult<Failure> Require(UnitResult<Failure> result)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException(
                $"Seeding failed: {string.Join("; ", result.Error.Errors.Select(error => $"{error.Code}: {error.Message}"))}");
        }

        return result;
    }

    private sealed class FailingTelegramSender : ITelegramSender
    {
        public int CallCount { get; private set; }

        public Task<UnitResult<Failure>> SendMessageAsync(
            long chatId,
            string text,
            CancellationToken cancellationToken = default)
        {
            CallCount++;

            return Task.FromResult(UnitResult.Failure(new Failure(
                Error.Failure(
                    ApiErrorCodes.Notification.TelegramSendFailed,
                    "Telegram send failed."))));
        }
    }
}
