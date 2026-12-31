using System.Globalization;
using BarberSearch.Application.Notifications;
using BarberSearch.Application.TelegramVerifications;
using BarberSearch.Application.TelegramVerifications.VerifyTelegramUsername;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.Users;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Подтверждение имени Telegram по коду из сообщения боту: идемпотентность по
/// <c>update_id</c>, поиск владельца по хешу, доменная проверка отправителя и срока,
/// сохранение и ответ боту без побочных эффектов при ошибках.
/// </summary>
public class VerifyTelegramUsernameTests
{
    private const string Username = "ivan_barber";

    private const long UpdateId = 501;

    private const long ChatId = 987_654_321;

    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ExpiresAt = Now.AddMinutes(10);

    private static User CreateUser(string? telegramUsername)
        => User.Create(
            $"user-{Guid.NewGuid():N}@example.com",
            "hash",
            "Ivan",
            "Petrov",
            telegramUsername: telegramUsername).Value;

    private static BarberProfile CreateProfile(Guid userId, string? telegramUsername)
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

    private static (User User, string Code) CreateUserWithPendingCode()
    {
        var code = TelegramVerificationCode.Generate();
        var user = CreateUser(Username);

        Assert.True(user.IssueTelegramVerificationCode(
            TelegramVerificationCode.Hash(code),
            ExpiresAt,
            Now).IsSuccess);

        return (user, code);
    }

    private static (BarberProfile Profile, string Code) CreateBarberProfileWithPendingCode()
    {
        var code = TelegramVerificationCode.Generate();
        var profile = CreateProfile(Guid.CreateVersion7(), Username);

        Assert.True(profile.IssueTelegramVerificationCode(
            TelegramVerificationCode.Hash(code),
            ExpiresAt,
            Now).IsSuccess);

        return (profile, code);
    }

    private static VerifyTelegramUsernameHandler CreateHandler(
        FakeTelegramUpdateRepository updates,
        FakeUserRepository users,
        FakeBarberProfileRepository profiles,
        FakeTelegramSender sender,
        TimeProvider? timeProvider = null,
        ILogger<VerifyTelegramUsernameHandler>? logger = null)
        => new(
            updates,
            users,
            profiles,
            sender,
            timeProvider ?? new FakeTimeProvider(Now),
            logger ?? NullLogger<VerifyTelegramUsernameHandler>.Instance);

    private static VerifyTelegramUsernameCommand Command(string code, string? senderUsername)
        => new(UpdateId, ChatId, code, senderUsername);

    [Fact]
    public async Task DuplicateUpdate_IsIdempotentAndHasNoSideEffects()
    {
        var (user, code) = CreateUserWithPendingCode();
        var users = new FakeUserRepository();
        users.Add(user);
        var profiles = new FakeBarberProfileRepository();
        var updates = new FakeTelegramUpdateRepository();
        updates.Register(UpdateId);
        var sender = new FakeTelegramSender();
        var handler = CreateHandler(updates, users, profiles, sender);

        var result = await handler.Handle(Command(code, Username), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(user.IsTelegramUsernameVerified);
        Assert.Equal(TelegramVerificationCode.Hash(code), user.TelegramVerificationCodeHash);
        Assert.Equal(0, users.FindByTelegramVerificationCodeHashCallCount);
        Assert.Equal(0, profiles.FindByTelegramVerificationCodeHashCallCount);
        Assert.Equal(0, users.UpdateCallCount);
        Assert.Empty(sender.Calls);
    }

    [Fact]
    public async Task ValidCodeFromMatchingSender_VerifiesUserAndClearsPendingHash()
    {
        var (user, code) = CreateUserWithPendingCode();
        var users = new FakeUserRepository();
        users.Add(user);
        var profiles = new FakeBarberProfileRepository();
        var updates = new FakeTelegramUpdateRepository();
        var sender = new FakeTelegramSender();
        var handler = CreateHandler(updates, users, profiles, sender);

        var result = await handler.Handle(Command(code, "@Ivan_Barber"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(user.IsTelegramUsernameVerified);
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Null(user.TelegramVerificationExpiresAt);
        Assert.Equal(1, users.UpdateCallCount);
        Assert.Equal(0, profiles.FindByTelegramVerificationCodeHashCallCount);
        Assert.Contains(UpdateId, updates.Registered);

        var reply = Assert.Single(sender.Calls);
        Assert.Equal(ChatId, reply.ChatId);
        Assert.Equal(NotificationMessages.TELEGRAM_USERNAME_VERIFIED, reply.Text);
    }

    [Fact]
    public async Task ValidCodeFromMatchingSender_VerifiesBarberProfileAndClearsPendingHash()
    {
        var (profile, code) = CreateBarberProfileWithPendingCode();
        var users = new FakeUserRepository();
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var updates = new FakeTelegramUpdateRepository();
        var sender = new FakeTelegramSender();
        var handler = CreateHandler(updates, users, profiles, sender);

        var result = await handler.Handle(Command(code, Username), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(profile.IsTelegramUsernameVerified);
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Null(profile.TelegramVerificationExpiresAt);
        Assert.Equal(1, users.FindByTelegramVerificationCodeHashCallCount);
        Assert.Equal(1, profiles.FindByTelegramVerificationCodeHashCallCount);
        Assert.Equal(1, profiles.UpdateCallCount);

        var reply = Assert.Single(sender.Calls);
        Assert.Equal(NotificationMessages.TELEGRAM_USERNAME_VERIFIED, reply.Text);
    }

    [Fact]
    public async Task WrongSender_KeepsUserCodeAndUnverified()
    {
        var (user, code) = CreateUserWithPendingCode();
        var pendingHash = user.TelegramVerificationCodeHash;
        var users = new FakeUserRepository();
        users.Add(user);
        var profiles = new FakeBarberProfileRepository();
        var updates = new FakeTelegramUpdateRepository();
        var sender = new FakeTelegramSender();
        var handler = CreateHandler(updates, users, profiles, sender);

        var result = await handler.Handle(Command(code, "another_barber"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(user.IsTelegramUsernameVerified);
        Assert.Equal(pendingHash, user.TelegramVerificationCodeHash);
        Assert.Equal(ExpiresAt, user.TelegramVerificationExpiresAt);
        Assert.Equal(0, users.UpdateCallCount);

        var reply = Assert.Single(sender.Calls);
        Assert.Equal(NotificationMessages.TELEGRAM_USERNAME_VERIFICATION_FAILED, reply.Text);
    }

    [Fact]
    public async Task WrongSender_KeepsBarberProfileCodeAndUnverified()
    {
        var (profile, code) = CreateBarberProfileWithPendingCode();
        var pendingHash = profile.TelegramVerificationCodeHash;
        var users = new FakeUserRepository();
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var updates = new FakeTelegramUpdateRepository();
        var sender = new FakeTelegramSender();
        var handler = CreateHandler(updates, users, profiles, sender);

        var result = await handler.Handle(Command(code, "another_barber"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(profile.IsTelegramUsernameVerified);
        Assert.Equal(pendingHash, profile.TelegramVerificationCodeHash);
        Assert.Equal(ExpiresAt, profile.TelegramVerificationExpiresAt);
        Assert.Equal(0, profiles.UpdateCallCount);

        var reply = Assert.Single(sender.Calls);
        Assert.Equal(NotificationMessages.TELEGRAM_USERNAME_VERIFICATION_FAILED, reply.Text);
    }

    [Fact]
    public async Task ExpiredCode_DoesNotVerifyAndKeepsPendingCode()
    {
        var (user, code) = CreateUserWithPendingCode();
        var pendingHash = user.TelegramVerificationCodeHash;
        var users = new FakeUserRepository();
        users.Add(user);
        var profiles = new FakeBarberProfileRepository();
        var updates = new FakeTelegramUpdateRepository();
        var sender = new FakeTelegramSender();
        var handler = CreateHandler(
            updates,
            users,
            profiles,
            sender,
            new FakeTimeProvider(ExpiresAt));

        var result = await handler.Handle(Command(code, Username), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(user.IsTelegramUsernameVerified);
        Assert.Equal(pendingHash, user.TelegramVerificationCodeHash);
        Assert.Equal(ExpiresAt, user.TelegramVerificationExpiresAt);
        Assert.Equal(0, users.UpdateCallCount);
        Assert.Equal(
            NotificationMessages.TELEGRAM_USERNAME_VERIFICATION_FAILED,
            Assert.Single(sender.Calls).Text);
    }

    [Fact]
    public async Task UnknownCode_RepliesExpiredAndSucceeds()
    {
        var users = new FakeUserRepository();
        var profiles = new FakeBarberProfileRepository();
        var updates = new FakeTelegramUpdateRepository();
        var sender = new FakeTelegramSender();
        var handler = CreateHandler(updates, users, profiles, sender);

        var result = await handler.Handle(
            Command(TelegramVerificationCode.Generate(), Username),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, users.FindByTelegramVerificationCodeHashCallCount);
        Assert.Equal(1, profiles.FindByTelegramVerificationCodeHashCallCount);
        Assert.Equal(0, users.UpdateCallCount);
        Assert.Equal(0, profiles.UpdateCallCount);
        Assert.Equal(
            NotificationMessages.TELEGRAM_USERNAME_VERIFICATION_CODE_EXPIRED,
            Assert.Single(sender.Calls).Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-verification-code")]
    [InlineData("VAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task CodeWithoutVerificationFormat_IsANoOp(string? code)
    {
        var users = new FakeUserRepository();
        var profiles = new FakeBarberProfileRepository();
        var updates = new FakeTelegramUpdateRepository();
        var sender = new FakeTelegramSender();
        var handler = CreateHandler(updates, users, profiles, sender);

        var result = await handler.Handle(Command(code!, Username), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, users.FindByTelegramVerificationCodeHashCallCount);
        Assert.Equal(0, profiles.FindByTelegramVerificationCodeHashCallCount);
        Assert.Empty(sender.Calls);
    }

    [Fact]
    public async Task ReplyFailure_DoesNotUndoVerificationAndLogsOnlyStableCode()
    {
        var (user, code) = CreateUserWithPendingCode();
        var users = new FakeUserRepository();
        users.Add(user);
        var profiles = new FakeBarberProfileRepository();
        var updates = new FakeTelegramUpdateRepository();
        var sender = new FakeTelegramSender
        {
            Result = FakeTelegramSender.TemporaryFailure()
        };
        var logger = new RecordingLogger<VerifyTelegramUsernameHandler>();
        var handler = CreateHandler(updates, users, profiles, sender, logger: logger);

        var result = await handler.Handle(Command(code, Username), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(user.IsTelegramUsernameVerified);
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Equal(1, users.UpdateCallCount);

        var logged = string.Join(" ", logger.Messages);
        Assert.Contains(ApiErrorCodes.Notification.TelegramSendFailed, logged, StringComparison.Ordinal);
        Assert.DoesNotContain(Username, logged, StringComparison.Ordinal);
        Assert.DoesNotContain(code, logged, StringComparison.Ordinal);
        Assert.DoesNotContain(
            ChatId.ToString(CultureInfo.InvariantCulture),
            logged,
            StringComparison.Ordinal);
    }
}
