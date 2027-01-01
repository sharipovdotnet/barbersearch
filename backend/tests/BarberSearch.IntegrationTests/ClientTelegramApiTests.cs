using System.Net;
using System.Net.Http.Json;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Notifications;
using BarberSearch.Contracts.Notifications.CreateTelegramLink;
using BarberSearch.Domain.Users;
using BarberSearch.Web.Auth;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// HTTP-контракт клиентского Telegram-канала: аноним — <c>401</c>, GET без строки не создаёт
/// её, link отвечает <c>409</c> при ненастроенном боте и уже привязанном чате, успешный
/// link выдаёт 33-символьный код <c>C…</c>, unlink идемпотентен, а <c>chatId</c> наружу не
/// отдаётся.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class ClientTelegramApiTests
{
    private const string Endpoint = "api/v1/users/me/telegram";

    private readonly PostgresFixture _database;

    public ClientTelegramApiTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task Anonymous_requests_are_rejected()
    {
        await using var app = await TestApp.StartAsync(_database);
        using var anonymous = app.CreateClient();

        using (var get = await anonymous.GetAsync(Endpoint))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, get.StatusCode);
        }

        using (var link = await anonymous.PostAsync($"{Endpoint}/link", content: null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, link.StatusCode);
        }

        using (var unlink = await anonymous.PostAsync($"{Endpoint}/unlink", content: null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unlink.StatusCode);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Get_without_settings_returns_defaults_and_does_not_create_a_row()
    {
        await using var app = await TestApp.StartAsync(_database);
        var user = await app.CreateUserAsync(CustomerEmail("default"));
        await app.AuthenticateAsync(user.Email.Value);

        using var response = await app.Client.GetAsync(Endpoint);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<ClientTelegramSettingsResponse>();
        Assert.NotNull(body);
        Assert.False(body.TelegramLinked);
        Assert.Null(body.TelegramLinkedAt);
        Assert.False(body.BotConfigured);
        Assert.False(body.NotificationsEnabled);

        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("chatId", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("telegramChatId", raw, StringComparison.OrdinalIgnoreCase);

        var data = new TelegramIntegrationTestData(app);
        Assert.Null(await data.FindClientSettingsAsync(user.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task Link_without_configured_bot_returns_notConfigured()
    {
        await using var app = await TestApp.StartAsync(_database);
        var user = await app.CreateUserAsync(CustomerEmail("no-bot"));
        await app.AuthenticateAsync(user.Email.Value);

        using var response = await app.Client.PostAsync($"{Endpoint}/link", content: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains(
            ApiErrorCodes.Notification.TelegramNotConfigured,
            body,
            StringComparison.Ordinal);

        var data = new TelegramIntegrationTestData(app);
        Assert.Null(await data.FindClientSettingsAsync(user.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task Link_with_configured_bot_issues_a_client_code_even_when_channel_is_disabled()
    {
        await using var app = await TestApp.StartAsync(_database, TelegramConfiguration());
        var user = await app.CreateUserAsync(CustomerEmail("link"));
        await app.AuthenticateAsync(user.Email.Value);
        var data = new TelegramIntegrationTestData(app);

        using (var before = await app.Client.GetAsync(Endpoint))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
            var beforeBody = await before.Content
                .ReadFromJsonAsync<ClientTelegramSettingsResponse>();
            Assert.NotNull(beforeBody);
            Assert.True(beforeBody.BotConfigured);
            Assert.False(beforeBody.NotificationsEnabled);
            Assert.False(beforeBody.TelegramLinked);
        }

        var beforeLink = DateTimeOffset.UtcNow;
        using var response = await app.Client.PostAsync($"{Endpoint}/link", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("chatId", raw, StringComparison.OrdinalIgnoreCase);

        var body = await response.Content.ReadFromJsonAsync<TelegramLinkResponse>();
        Assert.NotNull(body);
        Assert.Equal(TelegramClientLinkCode.LENGTH, body.Code.Length);
        Assert.Equal(33, body.Code.Length);
        Assert.StartsWith(TelegramClientLinkCode.PREFIX, body.Code, StringComparison.Ordinal);
        Assert.All(
            body.Code[TelegramClientLinkCode.PREFIX.Length..],
            symbol => Assert.Contains(symbol, "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567"));
        Assert.Equal(
            $"https://t.me/integration_test_bot?start={body.Code}",
            body.DeepLink);
        Assert.InRange(
            body.ExpiresAt,
            beforeLink.AddMinutes(9),
            DateTimeOffset.UtcNow.AddMinutes(11));

        var stored = await data.FindClientSettingsAsync(user.Id);
        Assert.NotNull(stored);
        Assert.Equal(TelegramClientLinkCode.Hash(body.Code), stored.TelegramLinkCodeHash);
        Assert.NotNull(stored.TelegramLinkCodeExpiresAt);
        Assert.InRange(
            stored.TelegramLinkCodeExpiresAt.Value,
            body.ExpiresAt.AddMilliseconds(-1),
            body.ExpiresAt.AddMilliseconds(1));
        Assert.Null(stored.TelegramChatId);
        Assert.False(stored.IsTelegramLinked);

        using var after = await app.Client.GetAsync(Endpoint);
        var afterBody = await after.Content.ReadFromJsonAsync<ClientTelegramSettingsResponse>();
        Assert.NotNull(afterBody);
        Assert.False(afterBody.TelegramLinked);
        Assert.True(afterBody.BotConfigured);
        Assert.False(afterBody.NotificationsEnabled);
    }

    [Fact(Timeout = 180_000)]
    public async Task Link_when_chat_is_already_linked_returns_alreadyLinked()
    {
        await using var app = await TestApp.StartAsync(_database, TelegramConfiguration());
        var user = await app.CreateUserAsync(CustomerEmail("already-linked"));
        var data = new TelegramIntegrationTestData(app);
        await data.SeedClientSettingsAsync(user.Id, chatId: 4242);
        await app.AuthenticateAsync(user.Email.Value);

        using var response = await app.Client.PostAsync($"{Endpoint}/link", content: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains(
            ApiErrorCodes.Notification.TelegramAlreadyLinked,
            body,
            StringComparison.Ordinal);

        var stored = await data.FindClientSettingsAsync(user.Id);
        Assert.NotNull(stored);
        Assert.Equal(4242, stored.TelegramChatId);
    }

    [Fact(Timeout = 180_000)]
    public async Task Get_with_linked_chat_reports_the_link_and_never_the_chat_id()
    {
        await using var app = await TestApp.StartAsync(_database, TelegramConfiguration());
        var user = await app.CreateUserAsync(CustomerEmail("linked-read"));
        var data = new TelegramIntegrationTestData(app);
        await data.SeedClientSettingsAsync(user.Id, chatId: 4242);
        await app.AuthenticateAsync(user.Email.Value);

        using var response = await app.Client.GetAsync(Endpoint);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ClientTelegramSettingsResponse>();
        Assert.NotNull(body);
        Assert.True(body.TelegramLinked);
        Assert.NotNull(body.TelegramLinkedAt);
        Assert.True(body.BotConfigured);
        Assert.False(body.NotificationsEnabled);

        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("chatId", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("telegramChatId", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact(Timeout = 180_000)]
    public async Task Unlink_is_idempotent_and_accepts_a_missing_row()
    {
        await using var app = await TestApp.StartAsync(_database, TelegramConfiguration());
        var data = new TelegramIntegrationTestData(app);

        var firstUser = await app.CreateUserAsync(CustomerEmail("unlink"));
        await data.SeedClientSettingsAsync(firstUser.Id, chatId: 4242);
        await app.AuthenticateAsync(firstUser.Email.Value);

        using (var first = await app.Client.PostAsync($"{Endpoint}/unlink", content: null))
        {
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        }

        var stored = await data.FindClientSettingsAsync(firstUser.Id);
        Assert.NotNull(stored);
        Assert.Null(stored.TelegramChatId);
        Assert.False(stored.IsTelegramLinked);

        using (var second = await app.Client.PostAsync($"{Endpoint}/unlink", content: null))
        {
            Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        }

        var secondUser = await app.CreateUserAsync(CustomerEmail("unlink-missing"));
        await app.AuthenticateAsync(secondUser.Email.Value);

        using (var missing = await app.Client.PostAsync($"{Endpoint}/unlink", content: null))
        {
            Assert.Equal(HttpStatusCode.NoContent, missing.StatusCode);
        }

        Assert.Null(await data.FindClientSettingsAsync(secondUser.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task Cookie_link_requires_csrf_and_creates_the_settings_only_with_it()
    {
        await using var app = await TestApp.StartAsync(_database, TelegramConfiguration());
        var email = CustomerEmail("csrf");
        var user = await app.CreateUserAsync(email);
        var data = new TelegramIntegrationTestData(app);

        await using var session = await app.SignInWithCookieAsync(email);

        using (var withoutToken = await session.Client.PostAsync(
                   $"{Endpoint}/link",
                   content: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, withoutToken.StatusCode);
            Assert.Contains(
                "auth.csrf.invalid",
                await withoutToken.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        Assert.Null(await data.FindClientSettingsAsync(user.Id));

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Endpoint}/link");
        request.Headers.Add(AuthConstants.CSRF_HEADER_NAME, session.CsrfToken);

        using var withToken = await session.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, withToken.StatusCode);
        Assert.NotNull(await data.FindClientSettingsAsync(user.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task Any_authenticated_role_can_read_and_link()
    {
        await using var app = await TestApp.StartAsync(_database, TelegramConfiguration());
        var data = new TelegramIntegrationTestData(app);

        foreach (var role in new[] { UserRole.Customer, UserRole.Barber, UserRole.Admin })
        {
            var email = CustomerEmail($"role-{role}");
            var user = await app.CreateUserAsync(email, role);
            await app.AuthenticateAsync(email);

            using (var get = await app.Client.GetAsync(Endpoint))
            {
                Assert.Equal(HttpStatusCode.OK, get.StatusCode);
                var body = await get.Content.ReadFromJsonAsync<ClientTelegramSettingsResponse>();
                Assert.NotNull(body);
                Assert.True(body.BotConfigured);
            }

            using (var link = await app.Client.PostAsync($"{Endpoint}/link", content: null))
            {
                Assert.Equal(HttpStatusCode.OK, link.StatusCode);
                var body = await link.Content.ReadFromJsonAsync<TelegramLinkResponse>();
                Assert.NotNull(body);
                Assert.Equal(TelegramClientLinkCode.LENGTH, body.Code.Length);
            }

            Assert.NotNull(await data.FindClientSettingsAsync(user.Id));
        }
    }

    private static string CustomerEmail(string scenario)
        => $"client-telegram-{scenario}-{Guid.NewGuid():N}@barbersearch.test";

    private static Dictionary<string, string?> TelegramConfiguration()
        => new(StringComparer.Ordinal)
        {
            ["Telegram__BotToken"] = "123456:integration-test-token",
            ["Telegram__BotUsername"] = "integration_test_bot"
        };
}
