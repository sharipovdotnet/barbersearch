using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BarberSearch.Contracts.Auth.ChangePassword;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.Auth.Logout;
using BarberSearch.Contracts.Auth.Refresh;
using BarberSearch.Contracts.QuickSignIn.RegisterQuickSignInDevice;
using BarberSearch.Contracts.QuickSignIn.RevokeQuickSignInDevice;
using BarberSearch.Contracts.QuickSignIn.UnlockQuickSignIn;
using BarberSearch.Domain;
using BarberSearch.Domain.QuickSignIn;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Вход по 4-значному коду на реальном хосте и реальной PostgreSQL: регистрация привязки,
/// разблокировка, отзыв, лимиты и отзыв привязок сменой пароля.
/// </summary>
/// <remarks>
/// <para>
/// Проверяется контракт §3–§5 среза и то, что не воспроизводит unit-тест с фейком репозитория:
/// строки <c>quick_sign_in_devices</c>, хеши вместо открытых значений, счётчик попыток под
/// настоящей транзакцией, каскад при удалении аккаунта и поведение <c>auth</c>-лимитера.
/// </para>
/// <para>
/// Каждый тест поднимает собственный хост: rate limiter живёт в памяти инстанса, а
/// <c>TestServer</c> не заполняет <c>RemoteIpAddress</c>, поэтому все запросы попадают в одну
/// партицию <c>unknown</c> (10 запросов в минуту). Это же свойство делает тест <c>429</c>
/// детерминированным: лимит расходуется на том же хосте и обнуляется вместе с ним.
/// </para>
/// <para>
/// PIN и <c>deviceKey</c> в тексте тестов — тестовые значения. Хеши читаются только из базы:
/// ответы API их не содержат, и это тоже проверяется.
/// </para>
/// </remarks>
[Collection(IntegrationCollection.Name)]
public sealed class QuickSignInTests
{
    private const string RegisterEndpoint = "api/auth/quick-sign-in/devices";

    private const string RevokeEndpoint = "api/auth/quick-sign-in/devices/revoke";

    private const string UnlockEndpoint = "api/auth/quick-sign-in/unlock";

    private const string Pin = "1234";

    private const string WrongPin = "0000";

    /// <summary>
    /// Поля <c>TokenResponse</c> в алфавитном порядке: одинаковый набор обязан прийти и от
    /// <c>login</c>, и от <c>unlock</c> — пара собирается одной фабрикой.
    /// </summary>
    private static readonly string[] TokenResponseFieldNames =
    [
        "accessToken",
        "expiresInSeconds",
        "refreshToken",
        "refreshTokenExpiresInSeconds",
        "tokenType"
    ];

    private readonly PostgresFixture _database;

    public QuickSignInTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task Anonymous_registration_is_rejected_with_401()
    {
        await using var app = await TestApp.StartAsync(_database);

        // Владелец берётся из сессии, поэтому без Bearer регистрация невозможна.
        using var response = await RegisterAsync(app, Guid.NewGuid(), NewDeviceKey());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact(Timeout = 180_000)]
    public async Task Registration_returns_201_and_stores_hashes_not_raw_values()
    {
        await using var app = await TestApp.StartAsync(_database);

        var email = NewEmail("quick-register");
        var user = await app.CreateUserAsync(email);
        await app.AuthenticateAsync(email);

        var deviceId = Guid.NewGuid();
        var deviceKey = NewDeviceKey();

        var created = await RegisterExpectCreatedAsync(app, deviceId, deviceKey);

        Assert.Equal(deviceId, created.DeviceId);
        Assert.NotEqual(default, created.CreatedAt);

        var stored = await FindDeviceAsync(app, deviceId);
        Assert.NotNull(stored);
        Assert.Equal(user.Id, stored.UserId);
        Assert.Equal(0, stored.FailedAttempts);
        Assert.Null(stored.RevokedAt);

        // В таблице только хеши: ни код, ни ключ устройства не сохраняются открытыми.
        Assert.False(string.IsNullOrWhiteSpace(stored.PinHash));
        Assert.False(string.IsNullOrWhiteSpace(stored.DeviceKeyHash));
        Assert.NotEqual(Pin, stored.PinHash);
        Assert.NotEqual(deviceKey, stored.DeviceKeyHash);

        Assert.Equal(1, await CountActiveAsync(app, user.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task Unlock_returns_a_token_pair_and_refresh_rotation_rejects_the_old_token()
    {
        await using var app = await TestApp.StartAsync(_database);

        var email = NewEmail("quick-unlock");
        await app.CreateUserAsync(email);
        await app.AuthenticateAsync(email);

        var deviceId = Guid.NewGuid();
        var deviceKey = NewDeviceKey();
        await RegisterExpectCreatedAsync(app, deviceId, deviceKey);

        var unlocked = await UnlockExpectOkAsync(app, deviceId, deviceKey);

        Assert.False(string.IsNullOrWhiteSpace(unlocked.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(unlocked.RefreshToken));

        // Unlock выдаёт пару тем же кодом, что логин: refresh обязан ротироваться.
        using (var rotation = await TestApp.PostJsonAsync(
                   app.Client,
                   "api/auth/refresh",
                   new RefreshTokenRequest(unlocked.RefreshToken)))
        {
            Assert.Equal(HttpStatusCode.OK, rotation.StatusCode);

            var rotated = await rotation.Content.ReadFromJsonAsync<TokenResponse>();
            Assert.NotNull(rotated);
            Assert.False(string.IsNullOrWhiteSpace(rotated.RefreshToken));
            Assert.NotEqual(unlocked.RefreshToken, rotated.RefreshToken);
        }

        // Повторный показ заменённого токена — reuse-detection, а не тихое продление сессии.
        using (var replay = await TestApp.PostJsonAsync(
                   app.Client,
                   "api/auth/refresh",
                   new RefreshTokenRequest(unlocked.RefreshToken)))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
            Assert.Contains("auth.refresh.reused", await ReadErrorCodesAsync(replay));
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Three_wrong_pins_revoke_the_binding_and_further_unlock_does_not_increment()
    {
        await using var app = await TestApp.StartAsync(_database);

        var email = NewEmail("quick-attempts");
        await app.CreateUserAsync(email);
        await app.AuthenticateAsync(email);

        var deviceId = Guid.NewGuid();
        var deviceKey = NewDeviceKey();
        await RegisterExpectCreatedAsync(app, deviceId, deviceKey);

        using (var first = await UnlockAsync(app, deviceId, deviceKey, WrongPin))
        {
            Assert.Equal(HttpStatusCode.BadRequest, first.StatusCode);
            Assert.Contains("quickSignIn.invalid", await ReadErrorCodesAsync(first));
            Assert.Equal(2, await ReadAttemptsLeftAsync(first));
        }

        using (var second = await UnlockAsync(app, deviceId, deviceKey, WrongPin))
        {
            Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
            Assert.Equal(1, await ReadAttemptsLeftAsync(second));
        }

        using (var third = await UnlockAsync(app, deviceId, deviceKey, WrongPin))
        {
            Assert.Equal(HttpStatusCode.Gone, third.StatusCode);
            Assert.Contains("quickSignIn.revoked", await ReadErrorCodesAsync(third));
            Assert.Null(await ReadAttemptsLeftAsync(third));
        }

        var revoked = await FindDeviceAsync(app, deviceId);
        Assert.NotNull(revoked);
        Assert.NotNull(revoked.RevokedAt);
        Assert.Equal(Constants.MAX_QUICK_SIGN_IN_ATTEMPTS, revoked.FailedAttempts);

        // Отозванная привязка больше не проверяет код и не двигает счётчик.
        using (var further = await UnlockAsync(app, deviceId, deviceKey))
        {
            Assert.Equal(HttpStatusCode.Gone, further.StatusCode);
            Assert.Contains("quickSignIn.revoked", await ReadErrorCodesAsync(further));
        }

        var unchanged = await FindDeviceAsync(app, deviceId);
        Assert.NotNull(unchanged);
        Assert.Equal(Constants.MAX_QUICK_SIGN_IN_ATTEMPTS, unchanged.FailedAttempts);
    }

    [Fact(Timeout = 180_000)]
    public async Task Successful_unlock_after_two_failures_resets_failed_attempts()
    {
        await using var app = await TestApp.StartAsync(_database);

        var email = NewEmail("quick-reset");
        await app.CreateUserAsync(email);
        await app.AuthenticateAsync(email);

        var deviceId = Guid.NewGuid();
        var deviceKey = NewDeviceKey();
        await RegisterExpectCreatedAsync(app, deviceId, deviceKey);

        using (var first = await UnlockAsync(app, deviceId, deviceKey, WrongPin))
        {
            Assert.Equal(HttpStatusCode.BadRequest, first.StatusCode);
            Assert.Equal(2, await ReadAttemptsLeftAsync(first));
        }

        using (var second = await UnlockAsync(app, deviceId, deviceKey, WrongPin))
        {
            Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
            Assert.Equal(1, await ReadAttemptsLeftAsync(second));
        }

        // Верный код после двух неудач — успех и обнуление счётчика.
        await UnlockExpectOkAsync(app, deviceId, deviceKey);

        var stored = await FindDeviceAsync(app, deviceId);
        Assert.NotNull(stored);
        Assert.Equal(0, stored.FailedAttempts);
        Assert.Null(stored.RevokedAt);
    }

    [Fact(Timeout = 180_000)]
    public async Task Wrong_device_key_and_unknown_device_return_invalid_without_attempts_left()
    {
        await using var app = await TestApp.StartAsync(_database);

        var email = NewEmail("quick-invalid");
        await app.CreateUserAsync(email);
        await app.AuthenticateAsync(email);

        var deviceId = Guid.NewGuid();
        var deviceKey = NewDeviceKey();
        await RegisterExpectCreatedAsync(app, deviceId, deviceKey);

        // Ключ не совпал: ответ не подтверждает существование привязки и не тратит попытку.
        using (var wrongKey = await UnlockAsync(app, deviceId, NewDeviceKey()))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrongKey.StatusCode);
            Assert.Contains("quickSignIn.invalid", await ReadErrorCodesAsync(wrongKey));
            Assert.Null(await ReadAttemptsLeftAsync(wrongKey));
        }

        var afterWrongKey = await FindDeviceAsync(app, deviceId);
        Assert.NotNull(afterWrongKey);
        Assert.Equal(0, afterWrongKey.FailedAttempts);
        Assert.Null(afterWrongKey.RevokedAt);

        // Неизвестный deviceId — ровно тот же ответ, что и чужой ключ.
        using (var unknown = await UnlockAsync(app, Guid.NewGuid(), NewDeviceKey()))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
            Assert.Contains("quickSignIn.invalid", await ReadErrorCodesAsync(unknown));
            Assert.Null(await ReadAttemptsLeftAsync(unknown));
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Malformed_device_key_and_pin_return_validation_problems()
    {
        await using var app = await TestApp.StartAsync(_database);

        // Формат проверяется до обращения к таблице: привязка для этих запросов не нужна.
        using (var brokenKey = await UnlockAsync(app, Guid.NewGuid(), "not-base64!", Pin))
        {
            Assert.Equal(HttpStatusCode.BadRequest, brokenKey.StatusCode);
            Assert.Contains("quickSignIn.deviceKey.format", await ReadErrorCodesAsync(brokenKey));
            Assert.Contains("deviceKey", await ReadFieldErrorKeysAsync(brokenKey));
        }

        foreach (var invalidPin in new[] { "12a4", "12345" })
        {
            using var badPin = await UnlockAsync(app, Guid.NewGuid(), NewDeviceKey(), invalidPin);

            Assert.Equal(HttpStatusCode.BadRequest, badPin.StatusCode);
            Assert.Contains("quickSignIn.pin.format", await ReadErrorCodesAsync(badPin));
            Assert.Contains("pin", await ReadFieldErrorKeysAsync(badPin));
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Revoked_binding_returns_410_without_incrementing_failed_attempts()
    {
        await using var app = await TestApp.StartAsync(_database);

        var email = NewEmail("quick-revoked");
        await app.CreateUserAsync(email);
        await app.AuthenticateAsync(email);

        var deviceId = Guid.NewGuid();
        var deviceKey = NewDeviceKey();
        await RegisterExpectCreatedAsync(app, deviceId, deviceKey);

        using (var revoke = await RevokeAsync(app, deviceId, deviceKey))
        {
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        }

        using (var unlock = await UnlockAsync(app, deviceId, deviceKey))
        {
            Assert.Equal(HttpStatusCode.Gone, unlock.StatusCode);
            Assert.Contains("quickSignIn.revoked", await ReadErrorCodesAsync(unlock));
        }

        var stored = await FindDeviceAsync(app, deviceId);
        Assert.NotNull(stored);
        Assert.NotNull(stored.RevokedAt);
        Assert.Equal(0, stored.FailedAttempts);
    }

    [Fact(Timeout = 180_000)]
    public async Task Revoke_is_idempotent_and_ignores_foreign_keys()
    {
        await using var app = await TestApp.StartAsync(_database);

        var email = NewEmail("quick-revoke");
        await app.CreateUserAsync(email);
        await app.AuthenticateAsync(email);

        var deviceId = Guid.NewGuid();
        var deviceKey = NewDeviceKey();
        await RegisterExpectCreatedAsync(app, deviceId, deviceKey);

        // Чужой (но формат-валидный) ключ не отзывает привязку: права даёт только свой ключ.
        using (var foreign = await RevokeAsync(app, deviceId, NewDeviceKey()))
        {
            Assert.Equal(HttpStatusCode.NoContent, foreign.StatusCode);
        }

        var afterForeign = await FindDeviceAsync(app, deviceId);
        Assert.NotNull(afterForeign);
        Assert.Null(afterForeign.RevokedAt);

        // Неизвестная привязка и битый base64 — тоже 204, чтобы ответ не был oracle'ом.
        using (var unknown = await RevokeAsync(app, Guid.NewGuid(), NewDeviceKey()))
        {
            Assert.Equal(HttpStatusCode.NoContent, unknown.StatusCode);
        }

        using (var broken = await RevokeAsync(app, deviceId, "not-base64!"))
        {
            Assert.Equal(HttpStatusCode.NoContent, broken.StatusCode);
        }

        var afterBroken = await FindDeviceAsync(app, deviceId);
        Assert.NotNull(afterBroken);
        Assert.Null(afterBroken.RevokedAt);

        using (var own = await RevokeAsync(app, deviceId, deviceKey))
        {
            Assert.Equal(HttpStatusCode.NoContent, own.StatusCode);
        }

        var revoked = await FindDeviceAsync(app, deviceId);
        Assert.NotNull(revoked);
        Assert.NotNull(revoked.RevokedAt);

        // Повторный отзыв идемпотентен: ответ снова 204, состояние не меняется.
        using (var repeated = await RevokeAsync(app, deviceId, deviceKey))
        {
            Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        }

        using (var unlock = await UnlockAsync(app, deviceId, deviceKey))
        {
            Assert.Equal(HttpStatusCode.Gone, unlock.StatusCode);
            Assert.Contains("quickSignIn.revoked", await ReadErrorCodesAsync(unlock));
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Sixth_active_binding_is_rejected_and_revoking_frees_a_slot()
    {
        await using var app = await TestApp.StartAsync(_database);

        var email = NewEmail("quick-limit");
        var user = await app.CreateUserAsync(email);
        await app.AuthenticateAsync(email);

        var devices = new List<(Guid DeviceId, string DeviceKey)>();

        for (var index = 0; index < Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES; index++)
        {
            var deviceId = Guid.NewGuid();
            var deviceKey = NewDeviceKey();
            await RegisterExpectCreatedAsync(app, deviceId, deviceKey);
            devices.Add((deviceId, deviceKey));
        }

        Assert.Equal(Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES, await CountActiveAsync(app, user.Id));

        using (var sixth = await RegisterAsync(app, Guid.NewGuid(), NewDeviceKey()))
        {
            Assert.Equal(HttpStatusCode.Conflict, sixth.StatusCode);
            Assert.Contains("quickSignIn.device.limit", await ReadErrorCodesAsync(sixth));
        }

        // Отзыв освобождает слот: повторная регистрация той же отозванной привязки — снова 201.
        var revoked = devices[0];
        using (var revoke = await RevokeAsync(app, revoked.DeviceId, revoked.DeviceKey))
        {
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        }

        Assert.Equal(
            Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES - 1,
            await CountActiveAsync(app, user.Id));

        await RegisterExpectCreatedAsync(app, revoked.DeviceId, revoked.DeviceKey);

        Assert.Equal(Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES, await CountActiveAsync(app, user.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task Re_registering_a_revoked_binding_with_five_active_hits_the_limit()
    {
        await using var app = await TestApp.StartAsync(_database);

        var email = NewEmail("quick-limit-revoked");
        var user = await app.CreateUserAsync(email);
        await app.AuthenticateAsync(email);

        var devices = new List<(Guid DeviceId, string DeviceKey)>();

        for (var index = 0; index < Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES; index++)
        {
            var deviceId = Guid.NewGuid();
            var deviceKey = NewDeviceKey();
            await RegisterExpectCreatedAsync(app, deviceId, deviceKey);
            devices.Add((deviceId, deviceKey));
        }

        var revoked = devices[0];
        using (var revoke = await RevokeAsync(app, revoked.DeviceId, revoked.DeviceKey))
        {
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        }

        // Пятый слот занимает новое устройство, поэтому «оживление» отозванного — уже шестая
        // активная привязка, то есть предел, а не освободившееся место.
        await RegisterExpectCreatedAsync(app, Guid.NewGuid(), NewDeviceKey());
        Assert.Equal(Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES, await CountActiveAsync(app, user.Id));

        using (var revived = await RegisterAsync(app, revoked.DeviceId, revoked.DeviceKey))
        {
            Assert.Equal(HttpStatusCode.Conflict, revived.StatusCode);
            Assert.Contains("quickSignIn.device.limit", await ReadErrorCodesAsync(revived));
        }

        var stored = await FindDeviceAsync(app, revoked.DeviceId);
        Assert.NotNull(stored);
        Assert.NotNull(stored.RevokedAt);
    }

    [Fact(Timeout = 180_000)]
    public async Task Foreign_device_id_returns_device_taken()
    {
        await using var app = await TestApp.StartAsync(_database);

        var ownerEmail = NewEmail("quick-owner");
        var owner = await app.CreateUserAsync(ownerEmail);
        await app.AuthenticateAsync(ownerEmail);

        var deviceId = Guid.NewGuid();
        var deviceKey = NewDeviceKey();
        await RegisterExpectCreatedAsync(app, deviceId, deviceKey);

        var otherEmail = NewEmail("quick-other");
        await app.CreateUserAsync(otherEmail);
        await app.AuthenticateAsync(otherEmail);

        using (var taken = await RegisterAsync(app, deviceId, NewDeviceKey()))
        {
            Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
            Assert.Contains("quickSignIn.device.taken", await ReadErrorCodesAsync(taken));
        }

        // Владение не перешло: строка осталась у первого аккаунта.
        var stored = await FindDeviceAsync(app, deviceId);
        Assert.NotNull(stored);
        Assert.Equal(owner.Id, stored.UserId);
    }

    [Fact(Timeout = 180_000)]
    public async Task Logout_does_not_revoke_the_binding()
    {
        await using var app = await TestApp.StartAsync(_database);

        var email = NewEmail("quick-logout");
        await app.CreateUserAsync(email);

        var tokens = await app.LoginAsync(email);
        SetBearer(app.Client, tokens.AccessToken);

        var deviceId = Guid.NewGuid();
        var deviceKey = NewDeviceKey();
        await RegisterExpectCreatedAsync(app, deviceId, deviceKey);

        using (var logout = await TestApp.PostJsonAsync(
                   app.Client,
                   "api/auth/logout",
                   new LogoutRequest(tokens.RefreshToken)))
        {
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        }

        // Logout гасит refresh-токен, но не привязку: её снимает только явный revoke.
        var stored = await FindDeviceAsync(app, deviceId);
        Assert.NotNull(stored);
        Assert.Null(stored.RevokedAt);

        await UnlockExpectOkAsync(app, deviceId, deviceKey);
    }

    [Fact(Timeout = 180_000)]
    public async Task Change_password_revokes_all_bindings()
    {
        await using var app = await TestApp.StartAsync(_database);

        var email = NewEmail("quick-change-password");
        var user = await app.CreateUserAsync(email);
        await app.AuthenticateAsync(email);

        var first = (DeviceId: Guid.NewGuid(), DeviceKey: NewDeviceKey());
        var second = (DeviceId: Guid.NewGuid(), DeviceKey: NewDeviceKey());
        await RegisterExpectCreatedAsync(app, first.DeviceId, first.DeviceKey);
        await RegisterExpectCreatedAsync(app, second.DeviceId, second.DeviceKey);

        using (var change = await app.Client.PostAsJsonAsync(
                   "api/auth/change-password",
                   new ChangePasswordRequest(TestApp.Password, TestApp.Password + "New")))
        {
            Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        }

        foreach (var device in new[] { first, second })
        {
            using var unlock = await UnlockAsync(app, device.DeviceId, device.DeviceKey);

            Assert.Equal(HttpStatusCode.Gone, unlock.StatusCode);
            Assert.Contains("quickSignIn.revoked", await ReadErrorCodesAsync(unlock));
        }

        // Отозваны все привязки пользователя, а не только «текущая».
        var stored = await GetDevicesAsync(app, user.Id);
        Assert.Equal(2, stored.Count);
        Assert.All(stored, device => Assert.NotNull(device.RevokedAt));
    }

    [Fact(Timeout = 180_000)]
    public async Task Deleting_the_user_cascades_the_binding_rows()
    {
        await using var app = await TestApp.StartAsync(_database);

        var email = NewEmail("quick-cascade");
        var user = await app.CreateUserAsync(email);
        await app.AuthenticateAsync(email);

        await RegisterExpectCreatedAsync(app, Guid.NewGuid(), NewDeviceKey());
        await RegisterExpectCreatedAsync(app, Guid.NewGuid(), NewDeviceKey());

        Assert.Equal(2, await CountDevicesAsync(app));

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var tracked = await db.Users.SingleAsync(candidate => candidate.Id == user.Id);

            db.Users.Remove(tracked);
            await db.SaveChangesAsync();
        }

        // Внешний ключ ON DELETE CASCADE: без владельца привязка не существует.
        Assert.Equal(0, await CountDevicesAsync(app));
    }

    [Fact(Timeout = 240_000)]
    public async Task Auth_rate_limit_rejects_unlock_without_spending_an_attempt()
    {
        await using var app = await TestApp.StartAsync(_database);

        var email = NewEmail("quick-rate-limit");
        await app.CreateUserAsync(email);
        await app.AuthenticateAsync(email);

        var deviceId = Guid.NewGuid();
        var deviceKey = NewDeviceKey();
        await RegisterExpectCreatedAsync(app, deviceId, deviceKey);

        // Политика auth — 10 запросов в минуту на адрес клиента (TestServer: партиция unknown).
        // Чужие deviceId не тратят попытку, поэтому счётчик настоящей привязки остаётся нулём.
        // Десяти запросов достаточно при любом устройстве партиции: 11-й unlock обязан получить 429.
        for (var index = 0; index < 10; index++)
        {
            using var probe = await UnlockAsync(app, Guid.NewGuid(), NewDeviceKey(), WrongPin);

            // Первые запросы отвечают 400 invalid, последний на границе партиции может быть 429;
            // для проверки важно только то, что настоящая привязка не участвует.
            Assert.True(
                probe.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.TooManyRequests,
                $"Unexpected probe status {probe.StatusCode}.");
        }

        using (var limited = await UnlockAsync(app, deviceId, deviceKey))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.Contains("rateLimit.exceeded", await ReadErrorCodesAsync(limited));

            Assert.True(
                limited.Headers.TryGetValues("Retry-After", out var retryAfter)
                && long.TryParse(retryAfter.Single(), out var seconds)
                && seconds > 0,
                "429 must carry a positive Retry-After header.");
        }

        // 429 приходит до действия: ни попытки, ни отзыва, ни last_used_at.
        var stored = await FindDeviceAsync(app, deviceId);
        Assert.NotNull(stored);
        Assert.Equal(0, stored.FailedAttempts);
        Assert.Null(stored.RevokedAt);
    }

    [Fact(Timeout = 240_000)]
    public async Task Host_does_not_start_without_the_pin_pepper()
    {
        // Пустое значение перекрывает тестовый перец по умолчанию: хост обязан не стартовать.
        var withoutPepper = await Assert.ThrowsAnyAsync<Exception>(() => TestApp.StartAsync(
            _database,
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["App__PinPepper"] = string.Empty }));

        var emptyMessage = FlattenException(withoutPepper);

        Assert.Contains("App:PinPepper", emptyMessage);

        // Короткий секрет — та же проверка длины; значение в тексте ошибки не появляется.
        const string shortPepper = "leaky-pepper-value";

        var withShortPepper = await Assert.ThrowsAnyAsync<Exception>(() => TestApp.StartAsync(
            _database,
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["App__PinPepper"] = shortPepper }));

        var shortMessage = FlattenException(withShortPepper);

        Assert.Contains("App:PinPepper", shortMessage);
        Assert.DoesNotContain(shortPepper, shortMessage, StringComparison.Ordinal);

        // Упавший старт не ломает следующие хосты: окружение восстановлено, обычный хост жив.
        await using var recovered = await TestApp.StartAsync(_database);
        using var health = await recovered.Client.GetAsync("health/live");

        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact(Timeout = 180_000)]
    public async Task Unlock_and_login_return_the_same_token_response_fields()
    {
        await using var app = await TestApp.StartAsync(_database);

        var email = NewEmail("quick-fields");
        await app.CreateUserAsync(email);
        await app.AuthenticateAsync(email);

        var deviceId = Guid.NewGuid();
        var deviceKey = NewDeviceKey();
        await RegisterExpectCreatedAsync(app, deviceId, deviceKey);

        string loginBody;

        using (var login = await TestApp.PostJsonAsync(
                   app.Client,
                   "api/auth/login",
                   new LoginRequest(email, TestApp.Password)))
        {
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            loginBody = await login.Content.ReadAsStringAsync();
        }

        string unlockBody;

        using (var unlock = await UnlockAsync(app, deviceId, deviceKey))
        {
            Assert.Equal(HttpStatusCode.OK, unlock.StatusCode);
            unlockBody = await unlock.Content.ReadAsStringAsync();
        }

        var loginFields = ReadPropertyNames(loginBody);
        var unlockFields = ReadPropertyNames(unlockBody);

        Assert.Equal(loginFields, unlockFields);
        Assert.Equal(TokenResponseFieldNames, unlockFields);
    }

    private static string NewEmail(string prefix)
        => $"{prefix}-{Guid.NewGuid():N}@barbersearch.test";

    /// <summary>
    /// Ключ устройства: base64 ровно из <c>QUICK_SIGN_IN_DEVICE_KEY_BYTES</c> случайных байт.
    /// </summary>
    private static string NewDeviceKey()
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(Constants.QUICK_SIGN_IN_DEVICE_KEY_BYTES));

    private static Task<HttpResponseMessage> RegisterAsync(
        TestApp app,
        Guid deviceId,
        string deviceKey,
        string pin = Pin)
        => TestApp.PostJsonAsync(
            app.Client,
            RegisterEndpoint,
            new RegisterQuickSignInDeviceRequest(
                deviceId,
                deviceKey,
                pin,
                "Integration",
                "Tests"));

    private static Task<HttpResponseMessage> UnlockAsync(
        TestApp app,
        Guid deviceId,
        string deviceKey,
        string pin = Pin)
        => TestApp.PostJsonAsync(
            app.Client,
            UnlockEndpoint,
            new QuickSignInUnlockRequest(deviceId, deviceKey, pin));

    private static Task<HttpResponseMessage> RevokeAsync(
        TestApp app,
        Guid deviceId,
        string deviceKey)
        => TestApp.PostJsonAsync(
            app.Client,
            RevokeEndpoint,
            new RevokeQuickSignInDeviceRequest(deviceId, deviceKey));

    private static async Task<QuickSignInDeviceResponse> RegisterExpectCreatedAsync(
        TestApp app,
        Guid deviceId,
        string deviceKey)
    {
        using var response = await RegisterAsync(app, deviceId, deviceKey);
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            $"Registration failed: {response.StatusCode} {body}");

        var created = JsonSerializer.Deserialize<QuickSignInDeviceResponse>(body, TestApp.JsonOptions);
        Assert.NotNull(created);

        return created;
    }

    private static async Task<TokenResponse> UnlockExpectOkAsync(
        TestApp app,
        Guid deviceId,
        string deviceKey)
    {
        using var response = await UnlockAsync(app, deviceId, deviceKey);
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"Unlock failed: {response.StatusCode} {body}");

        var tokens = JsonSerializer.Deserialize<TokenResponse>(body, TestApp.JsonOptions);
        Assert.NotNull(tokens);

        return tokens;
    }

    private static void SetBearer(HttpClient client, string accessToken)
        => client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", accessToken);

    /// <summary>
    /// Привязка по <c>device_id</c> из базы: проверяются хеши, счётчик и <c>revoked_at</c>,
    /// а не только тело ответа.
    /// </summary>
    private static async Task<QuickSignInDevice?> FindDeviceAsync(TestApp app, Guid deviceId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.QuickSignInDevices
            .AsNoTracking()
            .SingleOrDefaultAsync(device => device.DeviceId == deviceId);
    }

    private static async Task<IReadOnlyList<QuickSignInDevice>> GetDevicesAsync(
        TestApp app,
        Guid userId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.QuickSignInDevices
            .AsNoTracking()
            .Where(device => device.UserId == userId)
            .ToListAsync();
    }

    private static async Task<int> CountDevicesAsync(TestApp app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.QuickSignInDevices.CountAsync();
    }

    private static async Task<int> CountActiveAsync(TestApp app, Guid userId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.QuickSignInDevices.CountAsync(
            device => device.UserId == userId && device.RevokedAt == null);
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

    /// <summary>
    /// Значение расширения <c>attemptsLeft</c>; <c>null</c> — расширения нет.
    /// </summary>
    private static async Task<int?> ReadAttemptsLeftAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        return document.RootElement.TryGetProperty("attemptsLeft", out var attemptsLeft)
               && attemptsLeft.ValueKind == JsonValueKind.Number
            ? attemptsLeft.GetInt32()
            : null;
    }

    /// <summary>
    /// Ключи словаря <c>errors</c> у <c>ValidationProblemDetails</c>: по ним клиент показывает
    /// сообщение рядом с полем.
    /// </summary>
    private static async Task<IReadOnlyList<string>> ReadFieldErrorKeysAsync(
        HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        if (!document.RootElement.TryGetProperty("errors", out var errors) ||
            errors.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        return errors.EnumerateObject()
            .Select(field => field.Name)
            .ToList();
    }

    /// <summary>
    /// Имена полей JSON-объекта в алфавитном порядке: так сравнивается форма ответа
    /// <c>TokenResponse</c> у <c>login</c> и <c>unlock</c>.
    /// </summary>
    private static string[] ReadPropertyNames(string json)
    {
        using var document = JsonDocument.Parse(json);

        return document.RootElement.EnumerateObject()
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Все сообщения цепочки исключений: <c>WebApplicationFactory</c> может обернуть провал
    /// старта, а проверяемое имя настройки должно найтись в тексте при любом уровне обёртки.
    /// </summary>
    private static string FlattenException(Exception exception)
    {
        var messages = new List<string>();
        var pending = new Stack<Exception>();
        pending.Push(exception);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            messages.Add(current.Message);

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    pending.Push(inner);
                }
            }
            else if (current.InnerException is not null)
            {
                pending.Push(current.InnerException);
            }
        }

        return string.Join(Environment.NewLine, messages);
    }
}
