using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BarberSearch.Application.Notifications;
using BarberSearch.Contracts.Notifications.CreateTelegramLink;
using BarberSearch.Web.Controllers;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Вебхук Telegram для клиентского кода <c>C…</c>: привязка чата, ответ боту, повтор
/// <c>update_id</c>, истёкший и уже использованный код, занятый чат в обе стороны и
/// разрешённая привязка одного чата к одному пользователю в двух ролях.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class TelegramWebhookClientLinkTests
{
    private const string WebhookSecret = "integration-client-webhook-secret";

    private const long ChatId = 777_100;

    private readonly PostgresFixture _database;

    public TelegramWebhookClientLinkTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task Webhook_links_the_client_chat_once_with_the_secret_contract()
    {
        var telegram = new CapturingTelegramSender();

        await using var app = await TestApp.StartAsync(
            _database,
            TelegramConfiguration(),
            telegramSender: telegram);

        var user = await app.CreateUserAsync(CustomerEmail("link"));
        await app.AuthenticateAsync(user.Email.Value);

        using var link = await app.Client.PostAsync(
            "api/v1/users/me/telegram/link",
            content: null);
        Assert.Equal(HttpStatusCode.OK, link.StatusCode);
        var linkBody = await link.Content.ReadFromJsonAsync<TelegramLinkResponse>();
        Assert.NotNull(linkBody);

        using var webhookClient = app.CreateClient();

        using (var wrongSecret = await SendWebhookAsync(
                   webhookClient,
                   "wrong-secret",
                   9201,
                   "UNKNOWNCODE",
                   ChatId))
        {
            Assert.Equal(HttpStatusCode.Forbidden, wrongSecret.StatusCode);
        }

        using (var noSecret = await SendWebhookAsync(
                   webhookClient,
                   null,
                   9202,
                   "UNKNOWNCODE",
                   ChatId))
        {
            Assert.Equal(HttpStatusCode.Forbidden, noSecret.StatusCode);
        }

        using (var unknownCode = await SendWebhookAsync(
                   webhookClient,
                   WebhookSecret,
                   9203,
                   "UNKNOWNCODE",
                   ChatId))
        {
            Assert.Equal(HttpStatusCode.OK, unknownCode.StatusCode);
        }

        Assert.Equal(
            NotificationMessages.TELEGRAM_LINK_CODE_EXPIRED,
            Assert.Single(telegram.Messages).Text);

        using (var webhook = await SendWebhookAsync(
                   webhookClient,
                   WebhookSecret,
                   9204,
                   linkBody.Code,
                   ChatId))
        {
            Assert.Equal(HttpStatusCode.OK, webhook.StatusCode);
        }

        var settings = await new TelegramIntegrationTestData(app)
            .FindClientSettingsAsync(user.Id);
        Assert.NotNull(settings);
        Assert.Equal(ChatId, settings.TelegramChatId);
        Assert.NotNull(settings.TelegramLinkedAt);
        Assert.Null(settings.TelegramLinkCodeHash);
        Assert.Null(settings.TelegramLinkCodeExpiresAt);
        Assert.Equal(NotificationMessages.TELEGRAM_CLIENT_LINKED, telegram.Messages[^1].Text);

        var messageCount = telegram.Messages.Count;

        // Тот же update_id — Telegram ретраит: состояние не меняется и ответ снова 200.
        using (var retry = await SendWebhookAsync(
                   webhookClient,
                   WebhookSecret,
                   9204,
                   linkBody.Code,
                   ChatId))
        {
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        }

        Assert.Equal(messageCount, telegram.Messages.Count);

        // Код одноразовый: после успешной привязки тот же код с новым update_id уже не сработает.
        using (var reused = await SendWebhookAsync(
                   webhookClient,
                   WebhookSecret,
                   9205,
                   linkBody.Code,
                   ChatId))
        {
            Assert.Equal(HttpStatusCode.OK, reused.StatusCode);
        }

        Assert.Equal(
            NotificationMessages.TELEGRAM_LINK_CODE_EXPIRED,
            telegram.Messages[^1].Text);
    }

    [Fact(Timeout = 180_000)]
    public async Task Webhook_refuses_a_chat_already_linked_to_a_barber()
    {
        var telegram = new CapturingTelegramSender();

        await using var app = await TestApp.StartAsync(
            _database,
            TelegramConfiguration(),
            telegramSender: telegram);

        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var clientTelegram = new TelegramIntegrationTestData(app);
        var barber = await data.CreateBookableBarberAsync("Telegram Busy Barber");

        await app.AuthenticateAsync(barber.User.Email.Value);
        using var barberLink = await app.Client.PostAsync(
            "api/barber/notifications/telegram/link",
            content: null);
        var barberCode = await barberLink.Content.ReadFromJsonAsync<TelegramLinkResponse>();
        Assert.NotNull(barberCode);

        using var webhookClient = app.CreateClient();
        using (var barberWebhook = await SendWebhookAsync(
                   webhookClient,
                   WebhookSecret,
                   9301,
                   barberCode.Code,
                   ChatId))
        {
            Assert.Equal(HttpStatusCode.OK, barberWebhook.StatusCode);
        }

        var barberSettings = await notifications.FindSettingsAsync(barber.User.Id);
        Assert.NotNull(barberSettings);
        Assert.Equal(ChatId, barberSettings.TelegramChatId);

        var customerEmail = CustomerEmail("busy-barber");
        var customer = await app.CreateUserAsync(customerEmail);
        await app.AuthenticateAsync(customerEmail);

        using var clientLink = await app.Client.PostAsync(
            "api/v1/users/me/telegram/link",
            content: null);
        Assert.Equal(HttpStatusCode.OK, clientLink.StatusCode);
        var clientCode = await clientLink.Content.ReadFromJsonAsync<TelegramLinkResponse>();
        Assert.NotNull(clientCode);

        using (var clientWebhook = await SendWebhookAsync(
                   webhookClient,
                   WebhookSecret,
                   9302,
                   clientCode.Code,
                   ChatId))
        {
            Assert.Equal(HttpStatusCode.OK, clientWebhook.StatusCode);
        }

        Assert.Equal(
            NotificationMessages.TELEGRAM_CHAT_ALREADY_LINKED,
            telegram.Messages[^1].Text);

        var clientSettings = await clientTelegram.FindClientSettingsAsync(customer.Id);
        Assert.NotNull(clientSettings);
        Assert.Null(clientSettings.TelegramChatId);
        Assert.False(clientSettings.IsTelegramLinked);
        Assert.NotNull(clientSettings.TelegramLinkCodeHash);
    }

    [Fact(Timeout = 180_000)]
    public async Task Webhook_refuses_a_chat_already_linked_to_a_client()
    {
        var telegram = new CapturingTelegramSender();

        await using var app = await TestApp.StartAsync(
            _database,
            TelegramConfiguration(),
            telegramSender: telegram);

        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var clientTelegram = new TelegramIntegrationTestData(app);

        var customerEmail = CustomerEmail("busy-client");
        var customer = await app.CreateUserAsync(customerEmail);
        await app.AuthenticateAsync(customerEmail);

        using var clientLink = await app.Client.PostAsync(
            "api/v1/users/me/telegram/link",
            content: null);
        var clientCode = await clientLink.Content.ReadFromJsonAsync<TelegramLinkResponse>();
        Assert.NotNull(clientCode);

        using var webhookClient = app.CreateClient();
        using (var clientWebhook = await SendWebhookAsync(
                   webhookClient,
                   WebhookSecret,
                   9401,
                   clientCode.Code,
                   ChatId))
        {
            Assert.Equal(HttpStatusCode.OK, clientWebhook.StatusCode);
        }

        var clientSettings = await clientTelegram.FindClientSettingsAsync(customer.Id);
        Assert.NotNull(clientSettings);
        Assert.Equal(ChatId, clientSettings.TelegramChatId);

        var barber = await data.CreateBookableBarberAsync("Telegram Busy Client Barber");
        await app.AuthenticateAsync(barber.User.Email.Value);

        using var barberLink = await app.Client.PostAsync(
            "api/barber/notifications/telegram/link",
            content: null);
        var barberCode = await barberLink.Content.ReadFromJsonAsync<TelegramLinkResponse>();
        Assert.NotNull(barberCode);

        using (var barberWebhook = await SendWebhookAsync(
                   webhookClient,
                   WebhookSecret,
                   9402,
                   barberCode.Code,
                   ChatId))
        {
            Assert.Equal(HttpStatusCode.OK, barberWebhook.StatusCode);
        }

        Assert.Equal(
            NotificationMessages.TELEGRAM_CHAT_ALREADY_LINKED,
            telegram.Messages[^1].Text);

        var barberSettings = await notifications.FindSettingsAsync(barber.User.Id);
        Assert.NotNull(barberSettings);
        Assert.Null(barberSettings.TelegramChatId);

        var unchangedClient = await clientTelegram.FindClientSettingsAsync(customer.Id);
        Assert.NotNull(unchangedClient);
        Assert.Equal(ChatId, unchangedClient.TelegramChatId);
    }

    [Fact(Timeout = 180_000)]
    public async Task Webhook_allows_the_same_user_to_link_both_roles_to_one_chat()
    {
        var telegram = new CapturingTelegramSender();

        await using var app = await TestApp.StartAsync(
            _database,
            TelegramConfiguration(),
            telegramSender: telegram);

        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var clientTelegram = new TelegramIntegrationTestData(app);
        var barber = await data.CreateBookableBarberAsync("Telegram Both Roles Barber");

        await app.AuthenticateAsync(barber.User.Email.Value);

        using var barberLink = await app.Client.PostAsync(
            "api/barber/notifications/telegram/link",
            content: null);
        var barberCode = await barberLink.Content.ReadFromJsonAsync<TelegramLinkResponse>();
        Assert.NotNull(barberCode);

        using var webhookClient = app.CreateClient();
        using (var barberWebhook = await SendWebhookAsync(
                   webhookClient,
                   WebhookSecret,
                   9501,
                   barberCode.Code,
                   ChatId))
        {
            Assert.Equal(HttpStatusCode.OK, barberWebhook.StatusCode);
        }

        Assert.Equal(NotificationMessages.TELEGRAM_LINKED, telegram.Messages[^1].Text);

        using var clientLink = await app.Client.PostAsync(
            "api/v1/users/me/telegram/link",
            content: null);
        Assert.Equal(HttpStatusCode.OK, clientLink.StatusCode);
        var clientCode = await clientLink.Content.ReadFromJsonAsync<TelegramLinkResponse>();
        Assert.NotNull(clientCode);

        using (var clientWebhook = await SendWebhookAsync(
                   webhookClient,
                   WebhookSecret,
                   9502,
                   clientCode.Code,
                   ChatId))
        {
            Assert.Equal(HttpStatusCode.OK, clientWebhook.StatusCode);
        }

        Assert.Equal(NotificationMessages.TELEGRAM_CLIENT_LINKED, telegram.Messages[^1].Text);

        var clientSettings = await clientTelegram.FindClientSettingsAsync(barber.User.Id);
        Assert.NotNull(clientSettings);
        Assert.Equal(ChatId, clientSettings.TelegramChatId);

        var barberSettings = await notifications.FindSettingsAsync(barber.User.Id);
        Assert.NotNull(barberSettings);
        Assert.Equal(ChatId, barberSettings.TelegramChatId);
    }

    [Fact(Timeout = 180_000)]
    public async Task Webhook_expired_client_code_returns_200_and_the_expired_text()
    {
        var telegram = new CapturingTelegramSender();

        await using var app = await TestApp.StartAsync(
            _database,
            TelegramConfiguration(),
            telegramSender: telegram);

        var user = await app.CreateUserAsync(CustomerEmail("expired"));
        var code = "C" + new string('A', 31) + "B";
        await new TelegramIntegrationTestData(app).SeedClientLinkCodeAsync(
            user.Id,
            code,
            DateTimeOffset.UtcNow.AddMinutes(-1));

        using var webhookClient = app.CreateClient();
        using (var webhook = await SendWebhookAsync(
                   webhookClient,
                   WebhookSecret,
                   9601,
                   code,
                   ChatId))
        {
            Assert.Equal(HttpStatusCode.OK, webhook.StatusCode);
        }

        Assert.Equal(
            NotificationMessages.TELEGRAM_LINK_CODE_EXPIRED,
            Assert.Single(telegram.Messages).Text);

        var settings = await new TelegramIntegrationTestData(app)
            .FindClientSettingsAsync(user.Id);
        Assert.NotNull(settings);
        Assert.Null(settings.TelegramChatId);
        Assert.False(settings.IsTelegramLinked);
    }

    [Fact(Timeout = 180_000)]
    public async Task Parallel_client_and_barber_links_for_the_same_chat_leave_exactly_one_owner()
    {
        var telegram = new CapturingTelegramSender();

        await using var app = await TestApp.StartAsync(
            _database,
            TelegramConfiguration(),
            telegramSender: telegram);

        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var clientTelegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Race Barber");
        await app.AuthenticateAsync(barber.User.Email.Value);
        using var barberLink = await app.Client.PostAsync(
            "api/barber/notifications/telegram/link",
            content: null);
        var barberCode = await barberLink.Content.ReadFromJsonAsync<TelegramLinkResponse>();
        Assert.NotNull(barberCode);

        var customerEmail = CustomerEmail("race");
        var customer = await app.CreateUserAsync(customerEmail);
        await app.AuthenticateAsync(customerEmail);
        using var clientLink = await app.Client.PostAsync(
            "api/v1/users/me/telegram/link",
            content: null);
        var clientCode = await clientLink.Content.ReadFromJsonAsync<TelegramLinkResponse>();
        Assert.NotNull(clientCode);

        using var webhookClient = app.CreateClient();
        var responses = await Task.WhenAll(
            SendWebhookAsync(webhookClient, WebhookSecret, 9701, barberCode.Code, ChatId),
            SendWebhookAsync(webhookClient, WebhookSecret, 9702, clientCode.Code, ChatId));

        try
        {
            Assert.All(
                responses,
                response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }

        var barberSettings = await notifications.FindSettingsAsync(barber.User.Id);
        Assert.NotNull(barberSettings);
        var clientSettings = await clientTelegram.FindClientSettingsAsync(customer.Id);
        Assert.NotNull(clientSettings);

        var barberOwnsChat = barberSettings.TelegramChatId == ChatId;
        var clientOwnsChat = clientSettings.TelegramChatId == ChatId;

        Assert.NotEqual(barberOwnsChat, clientOwnsChat);
        Assert.Equal(2, telegram.Messages.Count);
        Assert.Single(
            telegram.Messages,
            message => message.Text == NotificationMessages.TELEGRAM_CHAT_ALREADY_LINKED);
        Assert.Single(
            telegram.Messages,
            message => message.Text == NotificationMessages.TELEGRAM_LINKED
                       || message.Text == NotificationMessages.TELEGRAM_CLIENT_LINKED);
    }

    private static async Task<HttpResponseMessage> SendWebhookAsync(
        HttpClient client,
        string? secret,
        long updateId,
        string code,
        long chatId)
    {
        ArgumentNullException.ThrowIfNull(client);

        var json = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["update_id"] = updateId,
            ["message"] = new Dictionary<string, object?>
            {
                ["text"] = $"/start {code}",
                ["chat"] = new { id = chatId }
            }
        });

        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/telegram/webhook")
        {
            Content = content
        };

        if (secret is not null)
        {
            request.Headers.Add(TelegramWebhookController.SECRET_HEADER_NAME, secret);
        }

        return await client.SendAsync(request);
    }

    private static string CustomerEmail(string scenario)
        => $"client-webhook-{scenario}-{Guid.NewGuid():N}@barbersearch.test";

    private static Dictionary<string, string?> TelegramConfiguration()
        => new(StringComparer.Ordinal)
        {
            ["Telegram__BotToken"] = "123456:integration-test-token",
            ["Telegram__BotUsername"] = "integration_test_bot",
            ["Telegram__WebhookSecret"] = WebhookSecret
        };
}
