using System.Globalization;
using BarberSearch.Application.Notifications;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Application.TelegramNotifications.LinkClientTelegramChat;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Domain.TelegramNotifications;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Привязка клиентского чата по <c>/start C…</c>: успех, истёкший код, занятый чат,
/// тот же пользователь в двух ролях, идемпотентность по <c>update_id</c> и сбой сохранения.
/// </summary>
public class TelegramClientLinkHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid UserId = Guid.CreateVersion7();

    private const long ChatId = 4242;

    [Fact]
    public async Task Handle_ValidCode_LinksTheChatAndReplies()
    {
        var context = CreateContext();

        var result = await context.Handler.Handle(
            new LinkClientTelegramChatCommand(1001, ChatId, context.Code),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(context.Settings.TelegramChatId == ChatId);
        Assert.Equal(Now, context.Settings.TelegramLinkedAt);
        Assert.Null(context.Settings.TelegramLinkCodeHash);
        Assert.Null(context.Settings.TelegramLinkCodeExpiresAt);
        Assert.True(context.Settings.IsTelegramLinked);

        Assert.Equal(new[] { ChatId }, context.Ownership.LockedChats);
        var check = Assert.Single(context.Ownership.Checks);
        Assert.Equal(ChatId, check.ChatId);
        Assert.Equal(UserId, check.ExceptUserId);
        Assert.Equal(1, context.UnitOfWork.CommitCount);

        var reply = Assert.Single(context.Telegram.Calls);
        Assert.Equal(ChatId, reply.ChatId);
        Assert.Equal(NotificationMessages.TELEGRAM_CLIENT_LINKED, reply.Text);
        Assert.Contains(1001, context.Updates.Registered);
    }

    [Fact]
    public async Task Handle_ExpiredCode_RepliesWithTheExpiredTextAndKeepsState()
    {
        var context = CreateContext(valid: false);

        var result = await context.Handler.Handle(
            new LinkClientTelegramChatCommand(1002, ChatId, context.Code),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(context.Settings.IsTelegramLinked);
        Assert.Null(context.Settings.TelegramChatId);
        Assert.Equal(new[] { ChatId }, context.Ownership.LockedChats);
        Assert.Empty(context.Ownership.Checks);
        Assert.Equal(0, context.SettingsRepository.UpdateCalls);

        var reply = Assert.Single(context.Telegram.Calls);
        Assert.Equal(NotificationMessages.TELEGRAM_LINK_CODE_EXPIRED, reply.Text);
        Assert.Contains(1002, context.Updates.Registered);
    }

    [Fact]
    public async Task Handle_UnknownCode_RepliesWithTheExpiredText()
    {
        var context = CreateContext(issueCode: false);
        var unknownCode = TelegramClientLinkCode.Generate();

        var result = await context.Handler.Handle(
            new LinkClientTelegramChatCommand(1003, ChatId, unknownCode),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(context.Settings.IsTelegramLinked);
        Assert.Null(context.Settings.TelegramLinkCodeHash);
        Assert.Equal(0, context.SettingsRepository.UpdateCalls);
        Assert.Equal(
            NotificationMessages.TELEGRAM_LINK_CODE_EXPIRED,
            Assert.Single(context.Telegram.Calls).Text);
        Assert.Contains(1003, context.Updates.Registered);
    }

    [Fact]
    public async Task Handle_BusyChat_RepliesAlreadyLinkedAndKeepsTheCode()
    {
        var context = CreateContext();
        context.Ownership.Link(ChatId, Guid.CreateVersion7());

        var result = await context.Handler.Handle(
            new LinkClientTelegramChatCommand(1004, ChatId, context.Code),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(context.Settings.IsTelegramLinked);
        Assert.Null(context.Settings.TelegramChatId);
        Assert.NotNull(context.Settings.TelegramLinkCodeHash);

        var reply = Assert.Single(context.Telegram.Calls);
        Assert.Equal(NotificationMessages.TELEGRAM_CHAT_ALREADY_LINKED, reply.Text);
    }

    [Fact]
    public async Task Handle_SameUserInBothRoles_IsAllowed()
    {
        var context = CreateContext();
        context.Ownership.Link(ChatId, UserId);

        var result = await context.Handler.Handle(
            new LinkClientTelegramChatCommand(1005, ChatId, context.Code),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(context.Settings.TelegramChatId == ChatId);
        Assert.Equal(
            NotificationMessages.TELEGRAM_CLIENT_LINKED,
            Assert.Single(context.Telegram.Calls).Text);
    }

    [Fact]
    public async Task Handle_RepeatedUpdateId_DoesNothing()
    {
        var context = CreateContext();
        context.Updates.Register(1006);

        var result = await context.Handler.Handle(
            new LinkClientTelegramChatCommand(1006, ChatId, context.Code),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(context.Settings.IsTelegramLinked);
        Assert.Empty(context.Telegram.Calls);
        Assert.Empty(context.Ownership.LockedChats);
        Assert.Equal(0, context.UnitOfWork.CommitCount);
    }

    [Fact]
    public async Task Handle_WhenSaveFails_ReturnsFailureWithoutAReply()
    {
        var context = CreateContext();
        context.SettingsRepository.UpdateFailure = new Failure(
            Error.Failure("internal.database", "The chat could not be linked."));

        var result = await context.Handler.Handle(
            new LinkClientTelegramChatCommand(1007, ChatId, context.Code),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("internal.database", result.Error.Errors[0].Code);
        Assert.Equal(1, context.SettingsRepository.UpdateCalls);
        Assert.Empty(context.Telegram.Calls);

        // Транзакция откатилась: строка настроек осталась с прежним кодом и без чата.
        var stored = Assert.Single(context.SettingsRepository.All);
        Assert.Null(stored.TelegramChatId);
        Assert.NotNull(stored.TelegramLinkCodeHash);
    }

    [Fact]
    public async Task Handle_WithNonClientCode_DoesNothing()
    {
        var context = CreateContext();
        var barberCode = new string('A', 32);

        var result = await context.Handler.Handle(
            new LinkClientTelegramChatCommand(1008, ChatId, barberCode),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(context.Settings.IsTelegramLinked);
        Assert.Empty(context.Ownership.LockedChats);
        Assert.Empty(context.Telegram.Calls);
        Assert.Contains(1008, context.Updates.Registered);
    }

    [Fact]
    public async Task Handle_WhenChatLockFails_ReturnsFailureWithoutAReply()
    {
        var context = CreateContext();
        context.Ownership.LockFailure = new Failure(
            Error.Failure("notification.telegram.lockTimeout", "The chat lock was not acquired."));

        var result = await context.Handler.Handle(
            new LinkClientTelegramChatCommand(1009, ChatId, context.Code),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("notification.telegram.lockTimeout", result.Error.Errors[0].Code);
        Assert.Empty(context.Ownership.Checks);
        Assert.Empty(context.Telegram.Calls);
        Assert.False(context.Settings.IsTelegramLinked);
    }

    [Fact]
    public async Task Handle_WhenChatOwnershipCheckFails_ReturnsFailureWithoutAReply()
    {
        var context = CreateContext();
        context.Ownership.CheckFailure = new Failure(
            Error.Failure("internal.database", "The ownership check failed."));

        var result = await context.Handler.Handle(
            new LinkClientTelegramChatCommand(1010, ChatId, context.Code),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("internal.database", result.Error.Errors[0].Code);
        Assert.Empty(context.Telegram.Calls);
        Assert.False(context.Settings.IsTelegramLinked);
    }

    [Fact]
    public async Task Handle_WhenTheBotReplyFails_StillLinksAndLogsOnlyTheCode()
    {
        var context = CreateContext();
        context.Telegram.Result = FakeTelegramSender.ChatUnavailable();

        var result = await context.Handler.Handle(
            new LinkClientTelegramChatCommand(1011, ChatId, context.Code),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(context.Settings.IsTelegramLinked);
        Assert.Equal(ChatId, context.Settings.TelegramChatId);
        var message = Assert.Single(context.Logger.Messages);
        Assert.Contains(
            "notification.telegram.chatUnavailable",
            message,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            ChatId.ToString(CultureInfo.InvariantCulture),
            message,
            StringComparison.Ordinal);
        Assert.DoesNotContain(context.Code, message, StringComparison.Ordinal);
    }

    private static Context CreateContext(bool valid = true, bool issueCode = true)
    {
        var code = TelegramClientLinkCode.Generate();
        var settings = ClientTelegramSettings.CreateDefault(UserId).Value;

        if (issueCode)
        {
            var expiresAt = valid ? Now.AddMinutes(10) : Now.AddMinutes(-1);
            Assert.True(
                settings.IssueTelegramCode(TelegramClientLinkCode.Hash(code), expiresAt).IsSuccess);
        }

        var settingsRepository = new FakeClientTelegramSettingsRepository();
        settingsRepository.Seed(settings);
        var ownership = new FakeTelegramChatOwnership();
        var updates = new FakeTelegramUpdateRepository();
        var unitOfWork = new FakeUnitOfWork(settingsRepository);
        var telegram = new FakeTelegramSender();
        var logger = new RecordingLogger<LinkClientTelegramChatHandler>();
        var handler = new LinkClientTelegramChatHandler(
            updates,
            settingsRepository,
            ownership,
            unitOfWork,
            telegram,
            new FakeTimeProvider(Now),
            logger);

        return new Context(
            handler,
            code,
            settings,
            settingsRepository,
            ownership,
            updates,
            unitOfWork,
            telegram,
            logger);
    }

    private sealed record Context(
        LinkClientTelegramChatHandler Handler,
        string Code,
        ClientTelegramSettings Settings,
        FakeClientTelegramSettingsRepository SettingsRepository,
        FakeTelegramChatOwnership Ownership,
        FakeTelegramUpdateRepository Updates,
        FakeUnitOfWork UnitOfWork,
        FakeTelegramSender Telegram,
        RecordingLogger<LinkClientTelegramChatHandler> Logger);
}
