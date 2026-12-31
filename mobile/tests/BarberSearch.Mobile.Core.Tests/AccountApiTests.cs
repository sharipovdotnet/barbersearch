using System.Net;
using System.Text;
using System.Text.Json;
using BarberSearch.Contracts.Auth.ChangePassword;
using BarberSearch.Contracts.Users.UpdateUserProfile;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Media;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки клиента аккаунта: текущий пользователь, профиль, аватар, пароль и смена email.
/// </summary>
/// <remarks>
/// <para>
/// Сеть подменяется <see cref="HttpMessageHandler"/>: тест не поднимает бэкенд, но проходит
/// через настоящий <see cref="HttpClient"/> и настоящие настройки JSON (<c>ApiJson.Options</c>),
/// поэтому ловит и ошибки адреса, и ошибки сериализации контрактов.
/// </para>
/// <para>
/// Тело запроса проверяется дважды: разбором JSON как документа (видно <c>null</c> вместо
/// пустых строк) и десериализацией в контракт бэкенда (видно, что клиент не придумал своё поле).
/// Ответ <c>204</c> собирается без содержимого: клиент не должен читать у него JSON.
/// </para>
/// <para>
/// У загрузки аватара тело — <c>multipart/form-data</c>, а не JSON: проверяются имя части
/// <c>file</c>, имя файла и байты в теле, иначе сервер получил бы пустую форму.
/// </para>
/// </remarks>
public sealed class AccountApiTests
{
    private const string UserId = "0199d3b4-1f2c-7cc5-9c1a-2b3c4d5e6f70";
    private const string AvatarUrl = "https://cdn.example.test/avatar.jpg";

    /// <summary>
    /// JSON-значение последнего входа: инстант из базы, а не строка «когда-нибудь».
    /// </summary>
    private const string LastLoginJson = "\"2026-11-01T12:30:00+00:00\"";

    private const string MeJson = """
        {
          "id": "0199d3b4-1f2c-7cc5-9c1a-2b3c4d5e6f70",
          "email": "mobile-test@barbersearch.test",
          "role": "Customer",
          "barberProfileId": null,
          "isEmailVerified": true
        }
        """;

    [Fact]
    public async Task GetMeAsync_CurrentUser_ParsesResponse()
    {
        var handler = new StubHandler(HttpStatusCode.OK, MeJson);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        var me = await api.GetMeAsync();

        Assert.Equal("mobile-test@barbersearch.test", me.Email);
        Assert.Equal("Customer", me.Role);
        Assert.Null(me.BarberProfileId);
        Assert.True(me.IsEmailVerified);
        Assert.Equal("/api/v1/auth/me", handler.LastRequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task GetMeAsync_Unauthorized_TurnsIntoException()
    {
        const string problemJson = """
            {
              "status": 401,
              "errorCodes": ["auth.unauthorized"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Unauthorized, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(() => api.GetMeAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.Contains("auth.unauthorized", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task GetMyProfileAsync_FullProfile_ParsesResponse()
    {
        var handler = new StubHandler(HttpStatusCode.OK, ProfileJson(LastLoginJson));
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        var profile = await api.GetMyProfileAsync();

        // Экран профиля читает базу, а не claims: имя, аватар и подтверждения должны приехать
        // из ответа целиком, иначе карточка покажет устаревшие данные из токена.
        Assert.Equal(Guid.Parse(UserId), profile.Id);
        Assert.Equal("mobile-test@barbersearch.test", profile.Email);
        Assert.Equal("Ева", profile.FirstName);
        Assert.Equal("Клиентова", profile.LastName);
        Assert.Null(profile.PhoneNumber);
        Assert.Equal(AvatarUrl, profile.AvatarUrl);
        Assert.Equal(UserRole.Customer, profile.Role);
        Assert.Null(profile.BarberProfileId);
        Assert.True(profile.IsEmailVerified);
        Assert.False(profile.IsPhoneVerified);
        Assert.Equal(new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero), profile.CreatedAt);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 12, 30, 0, TimeSpan.Zero), profile.LastLoginAt);
        Assert.False(profile.IsAvatarBlocked);
        Assert.Equal(PhotoModerationStatus.Approved, profile.AvatarModerationStatus);
        Assert.Null(profile.AvatarRejectionReason);
        Assert.Equal("ivan_barber", profile.TelegramUsername);
        Assert.True(profile.IsTelegramUsernameVerified);
        Assert.Equal("ivan_max", profile.MaxUsername);
        Assert.Equal("/api/v1/users/me", handler.LastRequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task GetMyProfileAsync_NoLastLogin_ParsesNull()
    {
        var handler = new StubHandler(HttpStatusCode.OK, ProfileJson("null"));
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        var profile = await api.GetMyProfileAsync();

        // «Ещё не было» рисуется только по null: 1970-01-01 вместо него показал бы ложную дату.
        Assert.Null(profile.LastLoginAt);
        Assert.Equal("/api/v1/users/me", handler.LastRequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task UpdateProfileAsync_ValidProfile_SendsPutToUserProfilePath()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        await api.UpdateProfileAsync(Guid.Parse(UserId), "Ева", "Клиентова", null, AvatarUrl);

        // Идентификатор в адресе — из профиля: клиент не сохраняет «свой» профиль догадкой.
        Assert.Equal(HttpMethod.Put, handler.LastMethod);
        Assert.Equal($"/api/v1/users/{UserId}/profile", handler.LastRequestUri!.AbsolutePath);

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        Assert.Equal("Ева", root.GetProperty("firstName").GetString());
        Assert.Equal("Клиентова", root.GetProperty("lastName").GetString());
        Assert.Equal(AvatarUrl, root.GetProperty("avatarUrl").GetString());

        // Пустой телефон уходит как null: пустая строка стёрла бы номер иначе, чем «не задан».
        Assert.Equal(JsonValueKind.Null, root.GetProperty("phoneNumber").ValueKind);
        // Имена мессенджеров не переданы — null значит «не менять».
        Assert.Equal(JsonValueKind.Null, root.GetProperty("telegramUsername").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("maxUsername").ValueKind);

        var parsed = JsonSerializer.Deserialize<UpdateUserProfileRequest>(handler.LastBody!, ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Equal("Ева", parsed.FirstName);
        Assert.Equal("Клиентова", parsed.LastName);
        Assert.Null(parsed.PhoneNumber);
        Assert.Equal(AvatarUrl, parsed.AvatarUrl);
    }

    [Fact]
    public async Task UpdateProfileAsync_WithUsernames_SendsFieldsInBody()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        await api.UpdateProfileAsync(
            Guid.Parse(UserId),
            "Ева",
            "Клиентова",
            null,
            AvatarUrl,
            telegramUsername: "new_tg",
            maxUsername: string.Empty);

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        Assert.Equal("new_tg", root.GetProperty("telegramUsername").GetString());
        Assert.Equal(string.Empty, root.GetProperty("maxUsername").GetString());

        var parsed = JsonSerializer.Deserialize<UpdateUserProfileRequest>(handler.LastBody!, ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Equal("new_tg", parsed.TelegramUsername);
        Assert.Equal(string.Empty, parsed.MaxUsername);
    }

    [Fact]
    public async Task UpdateProfileAsync_NullAvatarAndPhone_SucceedsWithoutReadingContent()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        // 204 без тела — нормальный успех: клиент не должен пытаться прочитать JSON.
        await api.UpdateProfileAsync(Guid.Parse(UserId), "Ева", "Клиентова", null, null);

        Assert.Equal(HttpMethod.Put, handler.LastMethod);

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        Assert.Equal(JsonValueKind.Null, root.GetProperty("phoneNumber").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("avatarUrl").ValueKind);
    }

    [Fact]
    public async Task UpdateProfileAsync_ValidationError_ThrowsWithCodeAndStatus()
    {
        const string problemJson = """
            {
              "title": "Validation failed",
              "status": 400,
              "errorCodes": ["user.updateProfile.firstName"],
              "errors": { "firstName": ["Имя обязательно."] }
            }
            """;

        var handler = new StubHandler(HttpStatusCode.BadRequest, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.UpdateProfileAsync(Guid.Parse(UserId), "  ", "Клиентова", null, null));

        // По коду экран подсвечивает поле, а detail с сервера английский и контрактом не является.
        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Contains("user.updateProfile.firstName", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task UpdateProfileAsync_WithExpectedUpdatedAt_SendsVersionInBody()
    {
        var version = new DateTimeOffset(2026, 12, 23, 10, 15, 0, TimeSpan.Zero);
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        // Версия — последний необязательный параметр: именованный аргумент не требует
        // передавать токен отмены, а прежние вызовы без версии продолжают компилироваться.
        await api.UpdateProfileAsync(
            Guid.Parse(UserId),
            "Ева",
            "Клиентова",
            null,
            AvatarUrl,
            expectedUpdatedAt: version);

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        Assert.True(root.TryGetProperty("expectedUpdatedAt", out var expected));
        Assert.Equal(version, expected.GetDateTimeOffset());

        var parsed = JsonSerializer.Deserialize<UpdateUserProfileRequest>(handler.LastBody!, ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Equal(version, parsed.ExpectedUpdatedAt);
    }

    [Fact]
    public async Task UpdateProfileAsync_WithoutExpectedUpdatedAt_KeepsPreviousBody()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        // Именованный токен отмены — прежний способ вызова: новый параметр его не ломает.
        await api.UpdateProfileAsync(
            Guid.Parse(UserId),
            "Ева",
            "Клиентова",
            null,
            AvatarUrl,
            cancellationToken: CancellationToken.None);

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        // Без версии тело совпадает с этапом 2: поля expectedUpdatedAt нет вовсе, а не null.
        Assert.False(root.TryGetProperty("expectedUpdatedAt", out _));
        Assert.Equal(JsonValueKind.Null, root.GetProperty("phoneNumber").ValueKind);
        Assert.Equal(AvatarUrl, root.GetProperty("avatarUrl").GetString());
    }

    [Fact]
    public async Task UpdateProfileAsync_ConflictWithCurrent_ParsesSnapshot()
    {
        const string problemJson = """
            {
              "status": 409,
              "title": "Conflict",
              "detail": "The profile was changed.",
              "errorCodes": ["user.update.concurrencyConflict"],
              "current": {
                "resource": "profile",
                "id": "0199d3b4-1f2c-7cc5-9c1a-2b3c4d5e6f70",
                "updatedAt": "2026-12-23T10:15:00+00:00",
                "data": {
                  "firstName": "Ева",
                  "lastName": "Клиентова",
                  "phoneNumber": null,
                  "avatarUrl": null
                }
              }
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.UpdateProfileAsync(
                Guid.Parse(UserId),
                "Ева",
                "Клиентова",
                null,
                AvatarUrl,
                expectedUpdatedAt: new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero)));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("user.update.concurrencyConflict", exception.ErrorCodes, StringComparer.Ordinal);

        // Расширение не заменяет errorCodes: по коду экран отличает конфликт версии, а снимок
        // нужен синхронизации, чтобы показать человеку актуальные значения.
        var current = exception.Current.GetValueOrDefault();

        Assert.Equal(JsonValueKind.Object, current.ValueKind);
        Assert.Equal("profile", current.GetProperty("resource").GetString());
        Assert.Equal(
            new DateTimeOffset(2026, 12, 23, 10, 15, 0, TimeSpan.Zero),
            current.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal("Ева", current.GetProperty("data").GetProperty("firstName").GetString());
        Assert.Equal(JsonValueKind.Null, current.GetProperty("data").GetProperty("phoneNumber").ValueKind);
    }

    [Fact]
    public async Task UpdateProfileAsync_ConflictWithoutCurrent_LeavesCurrentNull()
    {
        const string problemJson = """
            {
              "status": 409,
              "title": "Conflict",
              "detail": "The profile was changed.",
              "errorCodes": ["user.update.concurrencyConflict"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.UpdateProfileAsync(Guid.Parse(UserId), "Ева", "Клиентова", null, null));

        // Ответ старого сервера: снимка нет, но код конфликта и статус разобраны как раньше.
        Assert.Null(exception.Current);
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("user.update.concurrencyConflict", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ChangePasswordAsync_ValidPasswords_SendsPostWithBody()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        await api.ChangePasswordAsync("old-password", "new-password-1!");

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/auth/change-password", handler.LastRequestUri!.AbsolutePath);

        // Пользователь берётся из токена: в теле только пара паролей, без id и email.
        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        Assert.Equal("old-password", root.GetProperty("currentPassword").GetString());
        Assert.Equal("new-password-1!", root.GetProperty("newPassword").GetString());

        var parsed = JsonSerializer.Deserialize<ChangePasswordRequest>(handler.LastBody!, ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Equal("old-password", parsed.CurrentPassword);
        Assert.Equal("new-password-1!", parsed.NewPassword);
    }

    [Fact]
    public async Task ChangePasswordAsync_InvalidCurrentPassword_ThrowsWithCode()
    {
        const string problemJson = """
            {
              "title": "Bad Request",
              "status": 400,
              "detail": "The current password is invalid.",
              "errorCodes": ["auth.changePassword.invalidCurrentPassword"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.BadRequest, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.ChangePasswordAsync("wrong", "new-password-1!"));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Contains(
            "auth.changePassword.invalidCurrentPassword",
            exception.ErrorCodes,
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task RequestEmailChangeAsync_ValidRequest_SendsPostWithBody()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        await api.RequestEmailChangeAsync("new@barbersearch.test", "current-password");

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/auth/email-change", handler.LastRequestUri!.AbsolutePath);

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        Assert.Equal("new@barbersearch.test", root.GetProperty("newEmail").GetString());
        Assert.Equal("current-password", root.GetProperty("currentPassword").GetString());
    }

    [Fact]
    public async Task RequestEmailChangeAsync_Cooldown_ThrowsWithCodeAndStatus()
    {
        const string problemJson = """
            {
              "title": "Conflict",
              "status": 409,
              "detail": "Email change was requested too recently.",
              "errorCodes": ["auth.emailChange.cooldown"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.RequestEmailChangeAsync("new@barbersearch.test", "current-password"));

        // Кулдаун — не ошибка валидации: экран показывает «попробуйте позже», а не «письмо ушло».
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("auth.emailChange.cooldown", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task RequestEmailVerificationAsync_NoParameters_SendsEmptyPost()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        await api.RequestEmailVerificationAsync();

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/auth/email-verification", handler.LastRequestUri!.AbsolutePath);

        // Адрес сервер берёт из токена: тело запроса не нужно и не должно отправляться.
        Assert.True(string.IsNullOrEmpty(handler.LastBody));
    }

    [Fact]
    public async Task RequestEmailVerificationAsync_Unavailable_ThrowsWithCode()
    {
        const string problemJson = """
            {
              "title": "Conflict",
              "status": 409,
              "errorCodes": ["auth.emailVerification.unavailable"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.RequestEmailVerificationAsync());

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains(
            "auth.emailVerification.unavailable",
            exception.ErrorCodes,
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task UploadAvatarAsync_SendsMultipartFile_AndParsesResponse()
    {
        const string responseJson = """
            {
              "avatarUrl": "/api/media/avatars/0199d3b4-1f2c-7cc5-9c1a-2b3c4d5e6f70/x.jpg",
              "moderationStatus": "Pending"
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Created, responseJson);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);
        byte[] bytes = Encoding.UTF8.GetBytes("avatar-jpeg-bytes");

        var uploaded = await api.UploadAvatarAsync(
            new PortfolioImage(bytes, "avatar.jpg", "image/jpeg"));

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/users/me/avatar", handler.LastRequestUri!.AbsolutePath);

        // Сервер ждёт единственную часть file: имя части, имя файла и байты лежат в теле.
        Assert.Contains("name=file", handler.LastBody, StringComparison.Ordinal);
        Assert.Contains("filename=avatar.jpg", handler.LastBody, StringComparison.Ordinal);
        Assert.Contains(Encoding.UTF8.GetString(bytes), handler.LastBody, StringComparison.Ordinal);

        // Ответ 201 несёт адрес кадра и статус премодерации: без статуса экран не покажет
        // бейдж «На проверке», поэтому поля читаются оба.
        Assert.Equal(
            "/api/media/avatars/0199d3b4-1f2c-7cc5-9c1a-2b3c4d5e6f70/x.jpg",
            uploaded.AvatarUrl);
        Assert.Equal(PhotoModerationStatus.Pending, uploaded.ModerationStatus);
    }

    [Fact]
    public async Task DeleteAvatarAsync_SendsDelete()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        await api.DeleteAvatarAsync();

        // Идемпотентное удаление: пользователь берётся из токена, тело не отправляется.
        Assert.Equal(HttpMethod.Delete, handler.LastMethod);
        Assert.Equal("/api/v1/users/me/avatar", handler.LastRequestUri!.AbsolutePath);
        Assert.True(string.IsNullOrEmpty(handler.LastBody));
    }

    [Fact]
    public async Task UploadAvatarAsync_Error_ThrowsWithCode()
    {
        const string problemJson = """
            {
              "title": "Bad Request",
              "status": 400,
              "detail": "The file is too large.",
              "errorCodes": ["user.uploadAvatar.tooLarge"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.BadRequest, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AccountApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.UploadAvatarAsync(new PortfolioImage([1], "avatar.jpg", "image/jpeg")));

        // Код сохраняется: по нему AvatarErrors выбирает русский текст, а английский detail
        // остаётся только в исключении.
        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Contains("user.uploadAvatar.tooLarge", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("user.uploadAvatar.tooLarge")]
    [InlineData("barberProfile.uploadPhoto.tooLarge")]
    public void DescribeAvatar_TooLargeCode_ReturnsTooLargeText(string code)
    {
        var exception = BarberCabinetApiError.Create(HttpStatusCode.BadRequest, code);

        Assert.Equal(
            "Файл слишком большой. Максимум — 5 МБ.",
            AvatarErrors.Describe(exception));
    }

    [Fact]
    public void DescribeAvatar_UnknownException_ReturnsFallback()
    {
        // Английский текст исключения не показываем: только русский фолбэк.
        Assert.Equal(
            "Не удалось изменить аватар. Попробуйте ещё раз.",
            AvatarErrors.Describe(
                new InvalidOperationException("The API returned an empty avatar response.")));
    }

    /// <summary>
    /// Ответ <c>GET api/users/me</c>: телефон не задан, аватар есть.
    /// </summary>
    /// <param name="lastLogin">JSON-значение последнего входа: инстант либо <c>null</c>.</param>
    private static string ProfileJson(string lastLogin) => $$"""
        {
          "id": "{{UserId}}",
          "email": "mobile-test@barbersearch.test",
          "firstName": "Ева",
          "lastName": "Клиентова",
          "phoneNumber": null,
          "avatarUrl": "{{AvatarUrl}}",
          "role": "Customer",
          "barberProfileId": null,
          "isEmailVerified": true,
          "isPhoneVerified": false,
          "createdAt": "2026-01-10T09:00:00+00:00",
          "lastLoginAt": {{lastLogin}},
          "isAvatarBlocked": false,
          "avatarModerationStatus": "Approved",
          "avatarRejectionReason": null,
          "telegramUsername": "ivan_barber",
          "isTelegramUsernameVerified": true,
          "maxUsername": "ivan_max"
        }
        """;

    /// <summary>
    /// Подменённый обработчик: отдаёт заданный ответ и запоминает метод, адрес и тело.
    /// </summary>
    /// <remarks>
    /// Тело ответа необязательно: у <c>204</c> содержимого нет, и клиент не должен его читать.
    /// </remarks>
    private sealed class StubHandler(HttpStatusCode statusCode, string? body = null, string contentType = "application/json")
        : HttpMessageHandler
    {
        public HttpMethod? LastMethod { get; private set; }

        public Uri? LastRequestUri { get; private set; }

        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastMethod = request.Method;
            LastRequestUri = request.RequestUri;
            LastBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(statusCode)
            {
                Content = body is null ? null : new StringContent(body, Encoding.UTF8, contentType),
            };
        }
    }
}
