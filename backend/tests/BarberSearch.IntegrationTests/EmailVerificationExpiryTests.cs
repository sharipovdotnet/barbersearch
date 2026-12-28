using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BarberSearch.Contracts.Auth.EmailVerification;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.Auth.Refresh;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Users.CreateUser;
using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Обязательное подтверждение email сквозь реальный хост: трёхдневный срок регистрации
/// закрывает вход, refresh и уже выданные сессии, а анонимная переотправка и подтверждение
/// возвращают доступ, не продлевая сам срок.
/// </summary>
/// <remarks>
/// Каждый тест поднимает собственный хост и управляемые часы: проверяется связка
/// «регистрация/создание пользователя → срок в базе → вход/сессия → письмо → подтверждение».
/// Письма перехватывает <see cref="CapturingEmailSender"/>, настоящий SMTP не участвует.
/// </remarks>
[Collection(IntegrationCollection.Name)]
public sealed class EmailVerificationExpiryTests
{
    private const string PublicUrl = "http://localhost:5173";

    private static readonly TimeSpan GracePeriod = TimeSpan.FromDays(3);

    private readonly PostgresFixture _database;

    public EmailVerificationExpiryTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 240_000)]
    public async Task Registration_deadline_blocks_login_at_three_days_and_never_blocks_verified_user()
    {
        var clock = new MutableTimeProvider();
        var startedAt = StartClock(clock);
        var sender = new CapturingEmailSender();

        await using var app = await TestApp.StartAsync(
            _database,
            ConfiguredEmail(),
            timeProvider: clock,
            emailSender: sender);

        var unverifiedEmail = NewEmail("deadline-unverified");
        var verifiedEmail = NewEmail("deadline-verified");
        var unverifiedId = await app.RegisterAsync(unverifiedEmail);
        var verifiedId = await app.RegisterAsync(verifiedEmail);

        await app.RunEmailDispatchAsync();

        using var anonymous = app.CreateClient();

        var verifiedMessage = Assert.Single(
            sender.Messages,
            message => message.To == verifiedEmail);
        var verifiedLink = ExtractVerificationLink(verifiedMessage);

        using (var confirm = await anonymous.PostAsJsonAsync(
                   "api/v1/auth/email-verification/confirm",
                   new ConfirmEmailVerificationRequest(verifiedLink.Token)))
        {
            Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);
        }

        var unverifiedState = await ReadEmailVerificationStateAsync(app, unverifiedId);
        Assert.False(unverifiedState.IsEmailVerified);
        Assert.NotNull(unverifiedState.Deadline);
        Assert.Equal(
            startedAt + GracePeriod,
            unverifiedState.Deadline.Value,
            TimeSpan.FromMilliseconds(1));

        var verifiedState = await ReadEmailVerificationStateAsync(app, verifiedId);
        Assert.True(verifiedState.IsEmailVerified);
        Assert.Null(verifiedState.Deadline);

        // Внутри трёхдневного окна вход работает; за секунду до границы — тоже.
        await app.LoginAsync(unverifiedEmail);
        clock.SetUtcNow(startedAt + GracePeriod - TimeSpan.FromSeconds(1));
        await app.LoginAsync(unverifiedEmail);

        // Ровно на границе неподтверждённый аккаунт уже закрыт.
        clock.SetUtcNow(startedAt + GracePeriod);
        using (var expired = await anonymous.PostAsJsonAsync(
                   "api/v1/auth/login",
                   new LoginRequest(unverifiedEmail, TestApp.Password)))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
            Assert.Contains(
                "auth.login.emailVerificationExpired",
                await ReadErrorCodesAsync(expired));
        }

        // Тот же сдвиг часов не блокирует подтверждённый адрес.
        await app.LoginAsync(verifiedEmail);
    }

    [Fact(Timeout = 240_000)]
    public async Task Anonymous_resend_after_expired_deadline_restores_access_without_extending_deadline()
    {
        var clock = new MutableTimeProvider();
        var startedAt = StartClock(clock);
        var sender = new CapturingEmailSender();

        await using var app = await TestApp.StartAsync(
            _database,
            ConfiguredEmail(),
            timeProvider: clock,
            emailSender: sender);

        var email = NewEmail("deadline-recovery");
        var userId = await app.RegisterAsync(email);
        await app.RunEmailDispatchAsync();
        Assert.Single(sender.Messages, message => message.To == email);

        using var anonymous = app.CreateClient();

        clock.SetUtcNow(startedAt + GracePeriod);

        using (var expired = await anonymous.PostAsJsonAsync(
                   "api/v1/auth/login",
                   new LoginRequest(email, TestApp.Password)))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
            Assert.Contains(
                "auth.login.emailVerificationExpired",
                await ReadErrorCodesAsync(expired));
        }

        await AssertResendIsNoContentAsync(anonymous, email);

        // Переотправка не продлевает окно: срок всё ещё на границе трёх дней.
        var afterResend = await ReadEmailVerificationStateAsync(app, userId);
        Assert.False(afterResend.IsEmailVerified);
        Assert.NotNull(afterResend.Deadline);
        Assert.Equal(startedAt + GracePeriod, afterResend.Deadline.Value, TimeSpan.FromMilliseconds(1));

        await app.RunEmailDispatchAsync();

        var messagesForEmail = sender.Messages
            .Where(message => message.To == email)
            .ToList();
        Assert.Equal(2, messagesForEmail.Count);

        var freshLink = ExtractVerificationLink(messagesForEmail[^1]);

        using (var confirm = await anonymous.PostAsJsonAsync(
                   "api/v1/auth/email-verification/confirm",
                   new ConfirmEmailVerificationRequest(freshLink.Token)))
        {
            Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);
        }

        var afterConfirm = await ReadEmailVerificationStateAsync(app, userId);
        Assert.True(afterConfirm.IsEmailVerified);
        Assert.Null(afterConfirm.Deadline);

        // Вход и доступ к защищённому эндпоинту снова работают.
        var tokens = await app.LoginAsync(email);
        SetBearer(app.Client, tokens.AccessToken);

        using (var me = await app.Client.GetAsync("api/v1/users/me"))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        }
    }

    [Fact(Timeout = 240_000)]
    public async Task Existing_bearer_session_is_rejected_after_short_deadline_and_same_token_works_after_confirm()
    {
        var clock = new MutableTimeProvider();
        var startedAt = StartClock(clock);
        var sender = new CapturingEmailSender();

        await using var app = await TestApp.StartAsync(
            _database,
            ConfiguredEmail(),
            timeProvider: clock,
            emailSender: sender);

        var email = NewEmail("deadline-session");
        await app.CreateUserAsync(
            email,
            emailVerificationDeadline: startedAt.AddMinutes(5));

        var tokens = await app.LoginAsync(email);
        Assert.False(string.IsNullOrWhiteSpace(tokens.AccessToken));

        SetBearer(app.Client, tokens.AccessToken);

        using (var allowed = await app.Client.GetAsync("api/v1/users/me"))
        {
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        // Access-токен живёт 15 минут: через 6 минут JWT ещё не истёк.
        var expiresAt = ReadJwtExpiry(tokens.AccessToken);
        Assert.True(expiresAt > startedAt.AddMinutes(6));

        clock.SetUtcNow(startedAt.AddMinutes(6));

        using (var blocked = await app.Client.GetAsync("api/v1/users/me"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, blocked.StatusCode);
        }

        using var anonymous = app.CreateClient();
        await AssertResendIsNoContentAsync(anonymous, email);
        await app.RunEmailDispatchAsync();

        var message = Assert.Single(sender.Messages, item => item.To == email);
        var link = ExtractVerificationLink(message);

        using (var confirm = await anonymous.PostAsJsonAsync(
                   "api/v1/auth/email-verification/confirm",
                   new ConfirmEmailVerificationRequest(link.Token)))
        {
            Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);
        }

        // Тот же самый, всё ещё не истёкший по JWT, токен теперь проходит:
        // проверка security stamp перечитала очищенный срок в базе.
        using (var restored = await app.Client.GetAsync("api/v1/users/me"))
        {
            Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        }
    }

    [Fact(Timeout = 240_000)]
    public async Task Refresh_after_deadline_returns_email_verification_expired()
    {
        var clock = new MutableTimeProvider();
        var startedAt = StartClock(clock);

        await using var app = await TestApp.StartAsync(
            _database,
            timeProvider: clock);

        var email = NewEmail("deadline-refresh");
        await app.CreateUserAsync(
            email,
            emailVerificationDeadline: startedAt.AddMinutes(5));

        var tokens = await app.LoginAsync(email);
        Assert.False(string.IsNullOrWhiteSpace(tokens.RefreshToken));

        clock.SetUtcNow(startedAt.AddMinutes(6));

        using var refresh = await app.Client.PostAsJsonAsync(
            "api/v1/auth/refresh",
            new RefreshTokenRequest(tokens.RefreshToken!));

        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        Assert.Contains(
            "auth.refresh.emailVerificationExpired",
            await ReadErrorCodesAsync(refresh));
    }

    [Fact(Timeout = 240_000)]
    public async Task Anonymous_resend_returns_204_for_unknown_verified_cooldown_blank_and_expired_users()
    {
        var clock = new MutableTimeProvider();
        var startedAt = StartClock(clock);
        var sender = new CapturingEmailSender();

        await using var app = await TestApp.StartAsync(
            _database,
            ConfiguredEmail(),
            timeProvider: clock,
            emailSender: sender);

        using var anonymous = app.CreateClient();

        // Несуществующий адрес: 204, ни письма, ни строки outbox.
        var unknownEmail = NewEmail("resend-unknown");
        await AssertResendIsNoContentAsync(anonymous, unknownEmail);

        var unknownTick = await app.RunEmailDispatchAsync();
        Assert.Equal(0, unknownTick.Sent);
        Assert.Empty(sender.Messages);
        Assert.Equal(0, await CountOutboxAsync(app));

        // Уже подтверждённый адрес: 204 и ни одного нового письма.
        var verifiedEmail = NewEmail("resend-verified");
        await app.RegisterAsync(verifiedEmail);
        await app.RunEmailDispatchAsync();

        var registrationMessage = Assert.Single(
            sender.Messages,
            message => message.To == verifiedEmail);
        var registrationLink = ExtractVerificationLink(registrationMessage);

        using (var confirm = await anonymous.PostAsJsonAsync(
                   "api/v1/auth/email-verification/confirm",
                   new ConfirmEmailVerificationRequest(registrationLink.Token)))
        {
            Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);
        }

        Assert.Equal(1, sender.Messages.Count(message => message.To == verifiedEmail));

        await AssertResendIsNoContentAsync(anonymous, verifiedEmail);
        await app.RunEmailDispatchAsync();
        Assert.Equal(1, sender.Messages.Count(message => message.To == verifiedEmail));

        // Неподтверждённый пользователь: первая переотправка ставит письмо,
        // немедленная вторая попадает в тихий кулдаун и письма не добавляет.
        var eligibleEmail = NewEmail("resend-eligible");
        var eligible = await app.CreateUserAsync(
            eligibleEmail,
            emailVerificationDeadline: startedAt + GracePeriod);

        await AssertResendIsNoContentAsync(anonymous, eligibleEmail);
        await app.RunEmailDispatchAsync();

        var firstMessage = Assert.Single(
            sender.Messages,
            message => message.To == eligibleEmail);
        var firstToken = ExtractVerificationLink(firstMessage).Token;

        await AssertResendIsNoContentAsync(anonymous, eligibleEmail);
        await app.RunEmailDispatchAsync();
        Assert.Single(sender.Messages, message => message.To == eligibleEmail);

        // После истечения срока аккаунт закрыт, но анонимная переотправка работает
        // и выдаёт новый токен; срок при этом не продлевается.
        clock.SetUtcNow(startedAt + GracePeriod);

        using (var expired = await anonymous.PostAsJsonAsync(
                   "api/v1/auth/login",
                   new LoginRequest(eligibleEmail, TestApp.Password)))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
            Assert.Contains(
                "auth.login.emailVerificationExpired",
                await ReadErrorCodesAsync(expired));
        }

        await AssertResendIsNoContentAsync(anonymous, eligibleEmail);
        await app.RunEmailDispatchAsync();

        var eligibleMessages = sender.Messages
            .Where(message => message.To == eligibleEmail)
            .ToList();
        Assert.Equal(2, eligibleMessages.Count);

        var secondToken = ExtractVerificationLink(eligibleMessages[^1]).Token;
        Assert.NotEqual(firstToken, secondToken);

        var state = await ReadEmailVerificationStateAsync(app, eligible.Id);
        Assert.False(state.IsEmailVerified);
        Assert.NotNull(state.Deadline);
        Assert.Equal(startedAt + GracePeriod, state.Deadline.Value, TimeSpan.FromMilliseconds(1));

        // Пустой адрес — тот же 204 без письма.
        var messagesBeforeBlank = sender.Messages.Count;
        await AssertResendIsNoContentAsync(anonymous, "   ");

        var blankTick = await app.RunEmailDispatchAsync();
        Assert.Equal(0, blankTick.Sent);
        Assert.Equal(messagesBeforeBlank, sender.Messages.Count);
    }

    [Fact(Timeout = 240_000)]
    public async Task Admin_created_user_gets_deadline_and_can_recover_through_anonymous_resend()
    {
        var clock = new MutableTimeProvider();
        var startedAt = StartClock(clock);
        var sender = new CapturingEmailSender();

        await using var app = await TestApp.StartAsync(
            _database,
            ConfiguredEmail(),
            timeProvider: clock,
            emailSender: sender);

        var adminEmail = NewEmail("admin-create-deadline");
        await app.CreateUserAsync(adminEmail, UserRole.Admin);

        var adminTokens = await app.LoginAsync(adminEmail);
        SetBearer(app.Client, adminTokens.AccessToken);

        var email = NewEmail("admin-created-deadline");
        Guid createdId;

        using (var created = await TestApp.PostJsonAsync(
                   app.Client,
                   "api/v1/users",
                   new CreateUserRequest(
                       email,
                       TestApp.Password,
                       "Integration",
                       "Test",
                       UserRole.Customer)))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);

            var body = await created.Content.ReadFromJsonAsync<CreatedResourceResponse>();
            Assert.NotNull(body);
            createdId = body.Id;

            var initialState = await ReadEmailVerificationStateAsync(app, createdId);
            Assert.False(initialState.IsEmailVerified);
            Assert.NotNull(initialState.Deadline);
            Assert.Equal(
                startedAt + GracePeriod,
                initialState.Deadline.Value,
                TimeSpan.FromMilliseconds(1));
        }

        using var anonymous = app.CreateClient();

        clock.SetUtcNow(startedAt + GracePeriod + TimeSpan.FromHours(1));

        using (var expired = await anonymous.PostAsJsonAsync(
                   "api/v1/auth/login",
                   new LoginRequest(email, TestApp.Password)))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
            Assert.Contains(
                "auth.login.emailVerificationExpired",
                await ReadErrorCodesAsync(expired));
        }

        await AssertResendIsNoContentAsync(anonymous, email);
        await app.RunEmailDispatchAsync();

        var message = Assert.Single(sender.Messages, item => item.To == email);
        var link = ExtractVerificationLink(message);

        using (var confirm = await anonymous.PostAsJsonAsync(
                   "api/v1/auth/email-verification/confirm",
                   new ConfirmEmailVerificationRequest(link.Token)))
        {
            Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);
        }

        await app.LoginAsync(email);

        var finalState = await ReadEmailVerificationStateAsync(app, createdId);
        Assert.True(finalState.IsEmailVerified);
        Assert.Null(finalState.Deadline);
    }

    [Fact(Timeout = 240_000)]
    public async Task Cookie_session_is_rejected_after_short_deadline_and_works_after_confirm()
    {
        var clock = new MutableTimeProvider();
        var startedAt = StartClock(clock);
        var sender = new CapturingEmailSender();

        await using var app = await TestApp.StartAsync(
            _database,
            ConfiguredEmail(),
            timeProvider: clock,
            emailSender: sender);

        var email = NewEmail("deadline-cookie");
        await app.CreateUserAsync(
            email,
            emailVerificationDeadline: startedAt.AddMinutes(5));

        await using var session = await app.SignInWithCookieAsync(email);

        using (var allowed = await session.Client.GetAsync("api/v1/users/me"))
        {
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        // Cookie живёт 8 часов: через 6 минут она ещё действительна.
        clock.SetUtcNow(startedAt.AddMinutes(6));

        using (var blocked = await session.Client.GetAsync("api/v1/users/me"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, blocked.StatusCode);
        }

        using var anonymous = app.CreateClient();
        await AssertResendIsNoContentAsync(anonymous, email);
        await app.RunEmailDispatchAsync();

        var message = Assert.Single(sender.Messages, item => item.To == email);
        var link = ExtractVerificationLink(message);

        using (var confirm = await anonymous.PostAsJsonAsync(
                   "api/v1/auth/email-verification/confirm",
                   new ConfirmEmailVerificationRequest(link.Token)))
        {
            Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);
        }

        // Отклонённая cookie удалена обработчиком проверки, поэтому после подтверждения
        // адреса нужен новый вход: он снова выдаёт рабочую браузерную сессию.
        await using var restoredSession = await app.SignInWithCookieAsync(email);

        using (var restored = await restoredSession.Client.GetAsync("api/v1/users/me"))
        {
            Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        }
    }

    /// <summary>
    /// Переставляет часы на текущий момент, выровненный до миллисекунды: срок в PostgreSQL
    /// хранится с точностью до микросекунды, и граница трёх дней сравнивается точно.
    /// </summary>
    private static DateTimeOffset StartClock(MutableTimeProvider clock)
    {
        var now = DateTimeOffset.UtcNow;
        var startedAt = new DateTimeOffset(
            now.Ticks - (now.Ticks % TimeSpan.TicksPerMillisecond),
            TimeSpan.Zero);

        clock.SetUtcNow(startedAt);

        return startedAt;
    }

    private static Dictionary<string, string?> ConfiguredEmail()
        => new()
        {
            ["Email__Enabled"] = "true",
            ["Email__Host"] = "localhost",
            ["Email__Port"] = "1025",
            ["Email__UseTls"] = "false",
            ["Email__FromAddress"] = "no-reply@barbersearch.test",
            ["App__PublicUrl"] = PublicUrl
        };

    private static string NewEmail(string prefix)
        => $"{prefix}-{Guid.NewGuid():N}@barbersearch.test";

    private static void SetBearer(HttpClient client, string accessToken)
        => client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", accessToken);

    private static async Task AssertResendIsNoContentAsync(HttpClient client, string? email)
    {
        using var response = await client.PostAsJsonAsync(
            "api/v1/auth/email-verification/resend",
            new ResendEmailVerificationRequest(email));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static (string Link, string Token) ExtractVerificationLink(
        CapturedEmailMessage message)
    {
        var match = Regex.Match(
            message.HtmlBody,
            @"href=""(?<link>http[^""]*/verify-email\?token=(?<token>[A-Za-z0-9_-]+))""");

        Assert.True(match.Success, message.HtmlBody);

        return (match.Groups["link"].Value, match.Groups["token"].Value);
    }

    private static async Task<(bool IsEmailVerified, DateTimeOffset? Deadline)>
        ReadEmailVerificationStateAsync(TestApp app, Guid userId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = await db.Users
            .AsNoTracking()
            .SingleAsync(candidate => candidate.Id == userId);

        return (user.IsEmailVerified, user.EmailVerificationDeadline);
    }

    private static async Task<int> CountOutboxAsync(TestApp app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.EmailOutbox.CountAsync();
    }

    /// <summary>
    /// Читает <c>exp</c> access-токена без проверки подписи: тесту нужно доказать, что
    /// 401 после сдвига часов пришёл не из-за истечения JWT.
    /// </summary>
    private static DateTimeOffset ReadJwtExpiry(string accessToken)
    {
        var parts = accessToken.Split('.');
        Assert.Equal(3, parts.Length);

        var payload = parts[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - (payload.Length % 4)) % 4, '=');

        using var document = JsonDocument.Parse(Convert.FromBase64String(payload));
        var expiresAt = document.RootElement.GetProperty("exp").GetInt64();

        return DateTimeOffset.FromUnixTimeSeconds(expiresAt);
    }

    private static async Task<IReadOnlyList<string>> ReadErrorCodesAsync(
        HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        if (!document.RootElement.TryGetProperty("errorCodes", out var codes) ||
            codes.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException(
                $"Response {response.StatusCode} does not contain errorCodes.");
        }

        return codes.EnumerateArray()
            .Select(code => code.GetString() ?? string.Empty)
            .ToList();
    }
}
