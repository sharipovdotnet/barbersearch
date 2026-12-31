using BarberSearch.Application.TelegramVerifications;
using BarberSearch.Application.TelegramVerifications.RequestBarberProfileTelegramVerification;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.BarberProfiles;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Выдача кода подтверждения имени Telegram профиля барбера: владение профилем, порядок
/// проверок, хранение только хеша и ссылка на бота.
/// </summary>
public class RequestBarberProfileTelegramVerificationTests
{
    private const string Username = "ivan_barber";

    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ExpiresAt = Now.AddMinutes(10);

    private const string ValidHash =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static BarberProfile CreateProfile(Guid userId, string? telegramUsername = null)
        => BarberProfile.Create(
            userId,
            "Master Barber",
            5,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            telegramUsername: telegramUsername).Value;

    private static BarberProfile CreateVerifiedProfile(Guid userId)
    {
        var profile = CreateProfile(userId, Username);
        Assert.True(profile.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);
        Assert.True(profile.VerifyTelegramUsername(Username, Now).IsSuccess);

        return profile;
    }

    private static RequestBarberProfileTelegramVerificationHandler CreateHandler(
        FakeBarberProfileRepository profiles,
        Guid currentUserId,
        FakeTelegramBot? bot = null)
        => new(
            profiles,
            new FakeCurrentUser(currentUserId),
            bot ?? new FakeTelegramBot(),
            new FakeTimeProvider(Now));

    [Fact]
    public async Task Request_ByOwner_StoresOnlyCodeHashAndReturnsDeepLinkWithExpiry()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId, Username);
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var handler = CreateHandler(profiles, ownerId);

        var result = await handler.Handle(
            new RequestBarberProfileTelegramVerificationCommand(profile.Id),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        var response = result.Value;

        Assert.Equal(TelegramVerificationCode.LENGTH, response.Code.Length);
        Assert.StartsWith(TelegramVerificationCode.PREFIX, response.Code, StringComparison.Ordinal);
        Assert.Equal($"https://t.me/barbersearch_bot?start={response.Code}", response.DeepLink);
        Assert.Equal(Now.AddMinutes(10), response.ExpiresAt);

        Assert.Equal(TelegramVerificationCode.Hash(response.Code), profile.TelegramVerificationCodeHash);
        Assert.NotEqual(response.Code, profile.TelegramVerificationCodeHash);
        Assert.Equal(response.ExpiresAt, profile.TelegramVerificationExpiresAt);
        Assert.False(profile.IsTelegramUsernameVerified);
        Assert.Equal(1, profiles.UpdateCallCount);
        Assert.Equal(["root"], profiles.LoadCalls);
    }

    [Fact]
    public async Task Request_ByOwner_ReplacesPreviousPendingHash()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId, Username);
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var handler = CreateHandler(profiles, ownerId);

        var first = await handler.Handle(
            new RequestBarberProfileTelegramVerificationCommand(profile.Id),
            CancellationToken.None);
        Assert.True(first.IsSuccess);
        var firstHash = profile.TelegramVerificationCodeHash;

        var second = await handler.Handle(
            new RequestBarberProfileTelegramVerificationCommand(profile.Id),
            CancellationToken.None);

        Assert.True(second.IsSuccess);
        Assert.NotNull(firstHash);
        Assert.NotEqual(firstHash, profile.TelegramVerificationCodeHash);
        Assert.Equal(
            TelegramVerificationCode.Hash(second.Value.Code),
            profile.TelegramVerificationCodeHash);
        Assert.Equal(2, profiles.UpdateCallCount);
    }

    [Fact]
    public async Task Request_WithoutTelegramUsername_ReturnsValidationFailureBeforeBotCheck()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId);
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var handler = CreateHandler(profiles, ownerId, new FakeTelegramBot(isConfigured: false));

        var result = await handler.Handle(
            new RequestBarberProfileTelegramVerificationCommand(profile.Id),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.telegramVerification.usernameRequired", error.Code);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("telegramUsername", error.InvalidField);
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Equal(0, profiles.UpdateCallCount);
    }

    [Fact]
    public async Task Request_WhenAlreadyVerified_ReturnsConflict()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateVerifiedProfile(ownerId);
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var handler = CreateHandler(profiles, ownerId);

        var result = await handler.Handle(
            new RequestBarberProfileTelegramVerificationCommand(profile.Id),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.BarberProfile.TelegramVerificationAlreadyVerified, error.Code);
        Assert.Equal(ErrorType.CONFLICT, error.Type);
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Equal(0, profiles.UpdateCallCount);
    }

    [Fact]
    public async Task Request_WithoutConfiguredBot_ReturnsConflict()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId, Username);
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var handler = CreateHandler(profiles, ownerId, new FakeTelegramBot(isConfigured: false));

        var result = await handler.Handle(
            new RequestBarberProfileTelegramVerificationCommand(profile.Id),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.Notification.TelegramNotConfigured, error.Code);
        Assert.Equal(ErrorType.CONFLICT, error.Type);
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Equal(0, profiles.UpdateCallCount);
    }

    [Fact]
    public async Task Request_ByStranger_ReturnsForbiddenAndDoesNotChangeProfile()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId, Username);
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var handler = CreateHandler(profiles, Guid.CreateVersion7());

        var result = await handler.Handle(
            new RequestBarberProfileTelegramVerificationCommand(profile.Id),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.Auth.Forbidden, error.Code);
        Assert.Equal(ErrorType.FORBIDDEN, error.Type);
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Equal(0, profiles.UpdateCallCount);
    }

    [Fact]
    public async Task Request_WhenProfileIsMissing_ReturnsNotFound()
    {
        var profiles = new FakeBarberProfileRepository();
        var handler = CreateHandler(profiles, Guid.CreateVersion7());

        var result = await handler.Handle(
            new RequestBarberProfileTelegramVerificationCommand(Guid.CreateVersion7()),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.BarberProfile.NotFound, error.Code);
        Assert.Equal(ErrorType.NOT_FOUND, error.Type);
    }

    [Fact]
    public async Task Request_Anonymous_ReturnsUnauthorized()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId, Username);
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var handler = new RequestBarberProfileTelegramVerificationHandler(
            profiles,
            FakeCurrentUser.Anonymous(),
            new FakeTelegramBot(),
            new FakeTimeProvider(Now));

        var result = await handler.Handle(
            new RequestBarberProfileTelegramVerificationCommand(profile.Id),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.Auth.Unauthorized, error.Code);
        Assert.Equal(ErrorType.UNAUTHORIZED, error.Type);
    }
}
