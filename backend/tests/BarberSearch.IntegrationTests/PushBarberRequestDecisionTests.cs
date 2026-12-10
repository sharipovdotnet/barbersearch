using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BarberSearch.Application.Push;
using BarberSearch.Contracts.BarberRequests;
using BarberSearch.Contracts.BarberRequests.Admin;
using BarberSearch.Contracts.BarberRequests.CreateBarberRequest;
using BarberSearch.Contracts.BarberRequests.RejectBarberRequest;
using BarberSearch.Domain.Push;
using BarberSearch.Domain.Users;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Решение по заявке на мастера на реальной PostgreSQL через API: одобрение и отказ ставят
/// в очередь событие заявителю в той же транзакции, а следующий тик доставляет его на устройство.
/// </summary>
/// <remarks>
/// Проверяется весь путь «решение администратора → строка очереди → доставка на тике»: строка
/// читается из БД, сообщение — из <see cref="CapturingPushSender"/>. Заявка создаётся через
/// публичный API, поэтому в таблице нет строк «создание заявки» — событие решения единственное.
/// Заявитель и администратор создаются доменной фабрикой: вход идёт через настоящий логин,
/// а роли проверяет реальная авторизация.
/// </remarks>
[Collection(IntegrationCollection.Name)]
public sealed class PushBarberRequestDecisionTests
{
    /// <summary>
    /// Причина отказа: она сохраняется в заявке, но в текст push попадать не должна.
    /// </summary>
    private const string REJECTION_REASON = "Мало подтверждённого опыта";

    /// <summary>
    /// Настройки чтения JSON: сервер пишет перечисления строками
    /// (<c>JsonStringEnumConverter</c>), поэтому клиент обязан читать их так же.
    /// </summary>
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresFixture _database;

    public PushBarberRequestDecisionTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task Approve_ThroughTheApi_EnqueuesTheApprovalEvent()
    {
        var sender = new CapturingPushSender();

        await using var app = await TestApp.StartAsync(
            _database,
            PushEnabled(),
            pushSender: sender);

        var customer = await app.CreateUserAsync(CustomerEmail("approve"));
        await app.AuthenticateAsync(customer.Email.Value);

        var requestId = await CreateRequestAsync(app);

        // Токен сидируется до решения: после одобрения заявитель уже барбер, а устройство
        // всё равно принадлежит тому же пользователю.
        var push = new PushTestData(app);
        await push.SeedDeviceTokenAsync(customer.Id, "integration-device-token");

        var admin = await app.CreateUserAsync(
            AdminEmail("approve"),
            UserRole.Admin);
        await app.AuthenticateAsync(admin.Email.Value);

        using (var approved = await app.Client.PostAsync(
            $"api/admin/barber-requests/{requestId}/approval",
            content: null))
        {
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        }

        var result = await app.RunPushTickAsync();

        Assert.Equal(1, result.Sent);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(0, result.Failed);

        var row = Assert.Single(await push.GetNotificationsAsync(customer.Id));
        Assert.Equal(PushNotificationKind.BarberRequestApproved, row.Kind);
        Assert.Equal(requestId, row.BarberRequestId);
        Assert.Null(row.BookingId);
        Assert.Null(row.StartAt);
        Assert.Equal(PushDelivery.Sent, row.Delivery);

        var captured = Assert.Single(sender.Messages);
        Assert.Equal("integration-device-token", captured.Token);
        Assert.Equal("Заявка на мастера одобрена", captured.Message.Title);
        Assert.Equal(
            "Профиль мастера открыт. Войдите снова, чтобы начать работу.",
            captured.Message.Body);
        Assert.Equal(PushMessage.BARBER_REQUEST_APPROVED_TYPE, captured.Message.Type);
        Assert.Null(captured.Message.BookingId);
    }

    [Fact(Timeout = 180_000)]
    public async Task Reject_ThroughTheApi_EnqueuesTheRejectionEvent()
    {
        var sender = new CapturingPushSender();

        await using var app = await TestApp.StartAsync(
            _database,
            PushEnabled(),
            pushSender: sender);

        var customer = await app.CreateUserAsync(CustomerEmail("reject"));
        await app.AuthenticateAsync(customer.Email.Value);

        var requestId = await CreateRequestAsync(app);

        var push = new PushTestData(app);
        await push.SeedDeviceTokenAsync(customer.Id, "integration-device-token");

        var admin = await app.CreateUserAsync(
            AdminEmail("reject"),
            UserRole.Admin);
        await app.AuthenticateAsync(admin.Email.Value);

        using (var rejected = await app.Client.PostAsJsonAsync(
            $"api/admin/barber-requests/{requestId}/rejection",
            new RejectBarberRequestRequest(REJECTION_REASON)))
        {
            Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);

            // Причина действительно сохранена в решении: её отсутствие в тексте push ниже —
            // осознанное поведение, а не следствие потерянной причины.
            var rejectedBody = await rejected.Content.ReadFromJsonAsync<AdminBarberRequestResponse>(
                JsonOptions);
            Assert.NotNull(rejectedBody);
            Assert.Equal(REJECTION_REASON, rejectedBody.RejectionReason);
        }

        var result = await app.RunPushTickAsync();

        Assert.Equal(1, result.Sent);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(0, result.Failed);

        var row = Assert.Single(await push.GetNotificationsAsync(customer.Id));
        Assert.Equal(PushNotificationKind.BarberRequestRejected, row.Kind);
        Assert.Equal(requestId, row.BarberRequestId);
        Assert.Null(row.BookingId);
        Assert.Null(row.StartAt);
        Assert.Equal(PushDelivery.Sent, row.Delivery);

        var captured = Assert.Single(sender.Messages);
        Assert.Equal("integration-device-token", captured.Token);
        Assert.Equal("Заявка на мастера отклонена", captured.Message.Title);
        Assert.Equal(
            "Причину можно посмотреть в разделе «Стать мастером».",
            captured.Message.Body);
        Assert.Equal(PushMessage.BARBER_REQUEST_REJECTED_TYPE, captured.Message.Type);
        Assert.Null(captured.Message.BookingId);

        // Причина отказа остаётся в заявке и в администраторском ответе, а в текст push
        // не попадает: заявитель читает её в разделе «Стать мастером».
        Assert.DoesNotContain(REJECTION_REASON, captured.Message.Title, StringComparison.Ordinal);
        Assert.DoesNotContain(REJECTION_REASON, captured.Message.Body, StringComparison.Ordinal);
    }

    /// <summary>
    /// Создаёт заявку от текущего пользователя через публичный API и возвращает её id.
    /// </summary>
    /// <remarks>
    /// <c>201</c> и тело <see cref="BarberRequestResponse"/>: отдельного чтения «своей заявки
    /// по id» нет, поэтому идентификатор берётся из ответа на создание.
    /// </remarks>
    private static async Task<Guid> CreateRequestAsync(TestApp app)
    {
        using var created = await app.Client.PostAsJsonAsync(
            "api/barber-requests",
            new CreateBarberRequestRequest(
                DisplayName: "Алексей Смирнов",
                YearsOfExperience: 7,
                City: "Москва",
                About: "Стригу с 2015 года.",
                HasSalon: false,
                PhoneNumber: "8 (999) 123-45-67"));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var body = await created.Content.ReadFromJsonAsync<BarberRequestResponse>(JsonOptions);
        Assert.NotNull(body);
        Assert.NotEqual(Guid.Empty, body.Id);

        return body.Id;
    }

    private static string CustomerEmail(string scenario)
        => $"push-decision-{scenario}-{Guid.NewGuid():N}@barbersearch.test";

    private static string AdminEmail(string scenario)
        => $"push-decision-{scenario}-admin-{Guid.NewGuid():N}@barbersearch.test";

    private static Dictionary<string, string?> PushEnabled()
        => new(StringComparer.Ordinal)
        {
            ["Push__Enabled"] = "true",
            ["Push__IntervalSeconds"] = "3600"
        };
}
