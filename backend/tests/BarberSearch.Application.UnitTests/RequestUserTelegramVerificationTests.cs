using BarberSearch.Application.TelegramVerifications;
using BarberSearch.Application.TelegramVerifications.RequestUserTelegramVerification;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Users;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Выдача кода подтверждения имени Telegram текущему пользователю: порядок проверок,
/// хранение только хеша, срок из <see cref="TimeProvider"/> и ссылка на бота.
/// </summary>
public class RequestUserTelegramVerificationTests
{
    private const string Username = "ivan_barber";

    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ExpiresAt = Now.AddMinutes(10);

    private const string ValidHash =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static User CreateUser(string? telegramUsername = null)
        => User.Create(
            $"user-{Guid.NewGuid():N}@example.com",
            "hash",
            "Ivan",
            "Petrov",
            telegramUsername: telegramUsername).Value;

    private static User CreateVerifiedUser()
    {
        var user = CreateUser(Username);
        Assert.True(user.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);
        Assert.True(user.VerifyTelegramUsername(Username, Now).IsSuccess);

        return user;
    }

    private static RequestUserTelegramVerificationHandler CreateHandler(
        FakeUserRepository users,
        Guid userId,
        FakeTelegramBot? bot = null)
        => new(
            users,
            new FakeCurrentUser(userId),
            bot ?? new FakeTelegramBot(),
            new FakeTimeProvider(Now));

    [Fact]
    public async Task Request_StoresOnlyCodeHashAndReturnsDeepLinkWithExpiry()
    {
        var user = CreateUser(Username);
        var users = new FakeUserRepository();
        users.Add(user);
        var handler = CreateHandler(users, user.Id);

        var result = await handler
            .Handle(new RequestUserTelegramVerificationCommand(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        var response = result.Value;

        Assert.Equal(TelegramVerificationCode.LENGTH, response.Code.Length);
        Assert.StartsWith(TelegramVerificationCode.PREFIX, response.Code, StringComparison.Ordinal);
        Assert.Equal($"https://t.me/barbersearch_bot?start={response.Code}", response.DeepLink);
        Assert.Equal(Now.AddMinutes(10), response.ExpiresAt);

        Assert.Equal(TelegramVerificationCode.Hash(response.Code), user.TelegramVerificationCodeHash);
        Assert.NotEqual(response.Code, user.TelegramVerificationCodeHash);
        Assert.Equal(response.ExpiresAt, user.TelegramVerificationExpiresAt);
        Assert.False(user.IsTelegramUsernameVerified);
        Assert.Equal(1, users.UpdateCallCount);
    }

    [Fact]
    public async Task Request_ReplacesPreviousPendingHash()
    {
        var user = CreateUser(Username);
        var users = new FakeUserRepository();
        users.Add(user);
        var handler = CreateHandler(users, user.Id);

        var first = await handler
            .Handle(new RequestUserTelegramVerificationCommand(), CancellationToken.None);
        Assert.True(first.IsSuccess);
        var firstHash = user.TelegramVerificationCodeHash;

        var second = await handler
            .Handle(new RequestUserTelegramVerificationCommand(), CancellationToken.None);

        Assert.True(second.IsSuccess);
        Assert.NotNull(firstHash);
        Assert.NotEqual(firstHash, user.TelegramVerificationCodeHash);
        Assert.Equal(
            TelegramVerificationCode.Hash(second.Value.Code),
            user.TelegramVerificationCodeHash);
        Assert.Equal(2, users.UpdateCallCount);
    }

    [Fact]
    public async Task Request_WithoutTelegramUsername_ReturnsValidationFailureBeforeBotCheck()
    {
        var user = CreateUser();
        var users = new FakeUserRepository();
        users.Add(user);
        var handler = CreateHandler(users, user.Id, new FakeTelegramBot(isConfigured: false));

        var result = await handler
            .Handle(new RequestUserTelegramVerificationCommand(), CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("user.telegramVerification.usernameRequired", error.Code);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("telegramUsername", error.InvalidField);
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Equal(0, users.UpdateCallCount);
    }

    [Fact]
    public async Task Request_WhenAlreadyVerified_ReturnsConflict()
    {
        var user = CreateVerifiedUser();
        var users = new FakeUserRepository();
        users.Add(user);
        var handler = CreateHandler(users, user.Id);

        var result = await handler
            .Handle(new RequestUserTelegramVerificationCommand(), CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.User.TelegramVerificationAlreadyVerified, error.Code);
        Assert.Equal(ErrorType.CONFLICT, error.Type);
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Equal(0, users.UpdateCallCount);
    }

    [Fact]
    public async Task Request_WithoutConfiguredBot_ReturnsConflict()
    {
        var user = CreateUser(Username);
        var users = new FakeUserRepository();
        users.Add(user);
        var handler = CreateHandler(users, user.Id, new FakeTelegramBot(isConfigured: false));

        var result = await handler
            .Handle(new RequestUserTelegramVerificationCommand(), CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.Notification.TelegramNotConfigured, error.Code);
        Assert.Equal(ErrorType.CONFLICT, error.Type);
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Equal(0, users.UpdateCallCount);
    }

    [Fact]
    public async Task Request_WhenUserIsMissing_ReturnsNotFound()
    {
        var users = new FakeUserRepository();
        var handler = CreateHandler(users, Guid.CreateVersion7());

        var result = await handler
            .Handle(new RequestUserTelegramVerificationCommand(), CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.User.NotFound, error.Code);
        Assert.Equal(ErrorType.NOT_FOUND, error.Type);
    }

    [Fact]
    public async Task Request_Anonymous_ReturnsUnauthorized()
    {
        var users = new FakeUserRepository();
        var handler = new RequestUserTelegramVerificationHandler(
            users,
            FakeCurrentUser.Anonymous(),
            new FakeTelegramBot(),
            new FakeTimeProvider(Now));

        var result = await handler
            .Handle(new RequestUserTelegramVerificationCommand(), CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.Auth.Unauthorized, error.Code);
        Assert.Equal(ErrorType.UNAUTHORIZED, error.Type);
    }
}
