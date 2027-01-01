using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Application.TelegramNotifications.CreateClientTelegramLink;
using BarberSearch.Application.TelegramNotifications.GetClientTelegramSettings;
using BarberSearch.Application.TelegramNotifications.UnlinkClientTelegram;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain;
using BarberSearch.Domain.TelegramNotifications;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Клиентские команды и запросы Telegram-канала: GET без строки, выдача кода с хешем и
/// сроком, конфликты «бот не настроен»/«чат уже привязан», идемпотентная отвязка и права
/// любого аутентифицированного пользователя.
/// </summary>
public class TelegramClientSettingsHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private const string BotUsername = "barbersearch_bot";

    private static readonly FakeTelegramBot ConfiguredBot = new(botUsername: BotUsername);

    [Fact]
    public async Task Get_WithoutSettings_ReturnsDefaultsAndDoesNotCreateARow()
    {
        var userId = Guid.CreateVersion7();
        var settings = new FakeClientTelegramSettingsRepository();
        var handler = new GetClientTelegramSettingsHandler(
            settings,
            new FakeCurrentUser(userId),
            ConfiguredBot,
            new TelegramNotificationsOptions { Enabled = true });

        var result = await handler.Handle(
            new GetClientTelegramSettingsQuery(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.TelegramLinked);
        Assert.Null(result.Value.TelegramLinkedAt);
        Assert.True(result.Value.BotConfigured);
        Assert.True(result.Value.NotificationsEnabled);
        Assert.Equal(0, settings.AddCalls);
        Assert.Equal(0, settings.UpdateCalls);
        Assert.Empty(settings.All);
    }

    [Fact]
    public async Task Get_ReportsUnconfiguredBotAndDisabledChannel()
    {
        var userId = Guid.CreateVersion7();
        var handler = new GetClientTelegramSettingsHandler(
            new FakeClientTelegramSettingsRepository(),
            new FakeCurrentUser(userId),
            new FakeTelegramBot(isConfigured: false),
            new TelegramNotificationsOptions { Enabled = false });

        var result = await handler.Handle(
            new GetClientTelegramSettingsQuery(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.BotConfigured);
        Assert.False(result.Value.NotificationsEnabled);
    }

    [Fact]
    public async Task Get_WithLinkedChat_ReportsTheLinkAndTheMoment()
    {
        var userId = Guid.CreateVersion7();
        var settings = new FakeClientTelegramSettingsRepository();
        var stored = CreateSettings(userId);
        Assert.True(stored.LinkTelegram(4242, Now).IsSuccess);
        settings.Seed(stored);
        var handler = new GetClientTelegramSettingsHandler(
            settings,
            new FakeCurrentUser(userId),
            ConfiguredBot,
            new TelegramNotificationsOptions { Enabled = false });

        var result = await handler.Handle(
            new GetClientTelegramSettingsQuery(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.TelegramLinked);
        Assert.Equal(Now, result.Value.TelegramLinkedAt);
        Assert.Equal(0, settings.AddCalls);
    }

    [Fact]
    public async Task Get_Anonymous_ReturnsUnauthorized()
    {
        var handler = new GetClientTelegramSettingsHandler(
            new FakeClientTelegramSettingsRepository(),
            FakeCurrentUser.Anonymous(),
            ConfiguredBot,
            new TelegramNotificationsOptions { Enabled = true });

        var result = await handler.Handle(
            new GetClientTelegramSettingsQuery(),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Auth.Unauthorized, result.Error.Errors[0].Code);
        Assert.Equal(ErrorType.UNAUTHORIZED, result.Error.Errors[0].Type);
    }

    [Fact]
    public async Task Get_WhenRepositoryFails_ReturnsFailure()
    {
        var handler = new GetClientTelegramSettingsHandler(
            new FakeClientTelegramSettingsRepository
            {
                FindFailure = new Failure(Error.Failure("internal.database", "Read failed."))
            },
            new FakeCurrentUser(Guid.CreateVersion7()),
            ConfiguredBot,
            new TelegramNotificationsOptions { Enabled = true });

        var result = await handler.Handle(
            new GetClientTelegramSettingsQuery(),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("internal.database", result.Error.Errors[0].Code);
    }

    [Fact]
    public async Task Link_WhenBotIsNotConfigured_ReturnsConflictWithoutCreatingSettings()
    {
        var userId = Guid.CreateVersion7();
        var settings = new FakeClientTelegramSettingsRepository();
        var handler = new CreateClientTelegramLinkHandler(
            settings,
            new FakeCurrentUser(userId),
            new FakeTelegramBot(isConfigured: false),
            new FakeTimeProvider(Now));

        var result = await handler.Handle(
            new CreateClientTelegramLinkCommand(),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(
            ApiErrorCodes.Notification.TelegramNotConfigured,
            result.Error.Errors[0].Code);
        Assert.Equal(ErrorType.CONFLICT, result.Error.Errors[0].Type);
        Assert.Equal(0, settings.AddCalls);
        Assert.Equal(0, settings.UpdateCalls);
        Assert.Empty(settings.All);
    }

    [Fact]
    public async Task Link_IssuesTheClientCodeAndPersistsOnlyTheHash()
    {
        var userId = Guid.CreateVersion7();
        var settings = new FakeClientTelegramSettingsRepository();
        var handler = new CreateClientTelegramLinkHandler(
            settings,
            new FakeCurrentUser(userId),
            ConfiguredBot,
            new FakeTimeProvider(Now));

        var result = await handler.Handle(
            new CreateClientTelegramLinkCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var response = result.Value;
        Assert.Equal(TelegramClientLinkCode.LENGTH, response.Code.Length);
        Assert.Equal(33, response.Code.Length);
        Assert.StartsWith(TelegramClientLinkCode.PREFIX, response.Code, StringComparison.Ordinal);
        Assert.All(
            response.Code[TelegramClientLinkCode.PREFIX.Length..],
            symbol => Assert.Contains(symbol, "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567"));
        Assert.Equal($"https://t.me/{BotUsername}?start={response.Code}", response.DeepLink);
        Assert.Equal(
            Now.AddMinutes(Constants.TELEGRAM_LINK_CODE_LIFETIME_MINUTES),
            response.ExpiresAt);

        var stored = Assert.Single(settings.All);
        Assert.Equal(TelegramClientLinkCode.Hash(response.Code), stored.TelegramLinkCodeHash);
        Assert.Equal(response.ExpiresAt, stored.TelegramLinkCodeExpiresAt);
        Assert.False(stored.IsTelegramLinked);
        Assert.Equal(1, settings.AddCalls);
        Assert.Equal(0, settings.UpdateCalls);
    }

    [Fact]
    public async Task Link_SecondCall_ReusesTheRowAndReplacesTheCode()
    {
        var userId = Guid.CreateVersion7();
        var settings = new FakeClientTelegramSettingsRepository();
        var handler = new CreateClientTelegramLinkHandler(
            settings,
            new FakeCurrentUser(userId),
            ConfiguredBot,
            new FakeTimeProvider(Now));

        var first = await handler.Handle(
            new CreateClientTelegramLinkCommand(),
            CancellationToken.None);
        var second = await handler.Handle(
            new CreateClientTelegramLinkCommand(),
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.Value.Code, second.Value.Code);
        Assert.Equal(1, settings.AddCalls);
        Assert.Equal(1, settings.UpdateCalls);

        var stored = Assert.Single(settings.All);
        Assert.Equal(TelegramClientLinkCode.Hash(second.Value.Code), stored.TelegramLinkCodeHash);
        Assert.Equal(second.Value.ExpiresAt, stored.TelegramLinkCodeExpiresAt);
    }

    [Fact]
    public async Task Link_WhenChatIsAlreadyLinked_ReturnsConflict()
    {
        var userId = Guid.CreateVersion7();
        var settings = new FakeClientTelegramSettingsRepository();
        var stored = CreateSettings(userId);
        Assert.True(stored.LinkTelegram(4242, Now).IsSuccess);
        settings.Seed(stored);
        var handler = new CreateClientTelegramLinkHandler(
            settings,
            new FakeCurrentUser(userId),
            ConfiguredBot,
            new FakeTimeProvider(Now));

        var result = await handler.Handle(
            new CreateClientTelegramLinkCommand(),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(
            ApiErrorCodes.Notification.TelegramAlreadyLinked,
            result.Error.Errors[0].Code);
        Assert.Equal(ErrorType.CONFLICT, result.Error.Errors[0].Type);
        Assert.Equal(0, settings.AddCalls);
        Assert.Equal(0, settings.UpdateCalls);
        Assert.True(stored.IsTelegramLinked);
    }

    [Fact]
    public async Task Link_WhenAddHitsUniqueViolation_ReReadsRowAndUpdatesWithNewCode()
    {
        // Гонка первого запроса: победитель вставил строку между нашим чтением и AddAsync.
        // Проигравший не должен отдавать 409: он перечитывает строку и выдаёт новый код.
        var userId = Guid.CreateVersion7();
        var settings = new FakeClientTelegramSettingsRepository();
        var winner = CreateSettings(userId);
        settings.OnAdd = () => settings.Seed(winner);
        var handler = new CreateClientTelegramLinkHandler(
            settings,
            new FakeCurrentUser(userId),
            ConfiguredBot,
            new FakeTimeProvider(Now));

        var result = await handler.Handle(
            new CreateClientTelegramLinkCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, settings.AddCalls);
        Assert.Equal(1, settings.UpdateCalls);

        var stored = Assert.Single(settings.All);
        Assert.Same(winner, stored);
        Assert.Equal(
            TelegramClientLinkCode.Hash(result.Value.Code),
            stored.TelegramLinkCodeHash);
        Assert.Equal(result.Value.ExpiresAt, stored.TelegramLinkCodeExpiresAt);
        Assert.False(stored.IsTelegramLinked);
        Assert.Equal(
            $"https://t.me/{BotUsername}?start={result.Value.Code}",
            result.Value.DeepLink);
    }

    [Fact]
    public async Task Link_WhenAddHitsUniqueViolationAndRereadRowIsLinked_ReturnsAlreadyLinked()
    {
        var userId = Guid.CreateVersion7();
        var settings = new FakeClientTelegramSettingsRepository();
        var winner = CreateSettings(userId);
        Assert.True(winner.LinkTelegram(4242, Now).IsSuccess);
        settings.OnAdd = () => settings.Seed(winner);
        var handler = new CreateClientTelegramLinkHandler(
            settings,
            new FakeCurrentUser(userId),
            ConfiguredBot,
            new FakeTimeProvider(Now));

        var result = await handler.Handle(
            new CreateClientTelegramLinkCommand(),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(
            ApiErrorCodes.Notification.TelegramAlreadyLinked,
            result.Error.Errors[0].Code);
        Assert.Equal(ErrorType.CONFLICT, result.Error.Errors[0].Type);
        Assert.Equal(1, settings.AddCalls);
        Assert.Equal(0, settings.UpdateCalls);
        Assert.True(winner.IsTelegramLinked);
    }

    [Fact]
    public async Task Link_IsAllowedForAnAdminUser()
    {
        // Роль не участвует в решении: любой аутентифицированный пользователь может получать
        // клиентские уведомления, включая администратора и мастера.
        var userId = Guid.CreateVersion7();
        var settings = new FakeClientTelegramSettingsRepository();
        var handler = new CreateClientTelegramLinkHandler(
            settings,
            new FakeCurrentUser(userId, isAdmin: true),
            ConfiguredBot,
            new FakeTimeProvider(Now));

        var result = await handler.Handle(
            new CreateClientTelegramLinkCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Single(settings.All);
    }

    [Fact]
    public async Task Link_Anonymous_ReturnsUnauthorized()
    {
        var handler = new CreateClientTelegramLinkHandler(
            new FakeClientTelegramSettingsRepository(),
            FakeCurrentUser.Anonymous(),
            ConfiguredBot,
            new FakeTimeProvider(Now));

        var result = await handler.Handle(
            new CreateClientTelegramLinkCommand(),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Auth.Unauthorized, result.Error.Errors[0].Code);
    }

    [Fact]
    public async Task Link_WhenRepositoryFails_ReturnsFailure()
    {
        var userId = Guid.CreateVersion7();
        var settings = new FakeClientTelegramSettingsRepository
        {
            AddFailure = new Failure(Error.Failure("internal.database", "Save failed."))
        };
        var handler = new CreateClientTelegramLinkHandler(
            settings,
            new FakeCurrentUser(userId),
            ConfiguredBot,
            new FakeTimeProvider(Now));

        var result = await handler.Handle(
            new CreateClientTelegramLinkCommand(),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("internal.database", result.Error.Errors[0].Code);
        Assert.Equal(1, settings.AddCalls);
    }

    [Fact]
    public async Task Unlink_WithLinkedChat_ClearsItAndIsIdempotent()
    {
        var userId = Guid.CreateVersion7();
        var settings = new FakeClientTelegramSettingsRepository();
        var stored = CreateSettings(userId);
        Assert.True(stored.LinkTelegram(4242, Now).IsSuccess);
        settings.Seed(stored);
        var handler = new UnlinkClientTelegramHandler(
            settings,
            new FakeCurrentUser(userId));

        var first = await handler.Handle(
            new UnlinkClientTelegramCommand(),
            CancellationToken.None);
        var second = await handler.Handle(
            new UnlinkClientTelegramCommand(),
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Null(stored.TelegramChatId);
        Assert.False(stored.IsTelegramLinked);
        Assert.Equal(2, settings.UpdateCalls);
        Assert.Equal(0, settings.AddCalls);
    }

    [Fact]
    public async Task Unlink_WithoutSettings_IsSuccess()
    {
        var userId = Guid.CreateVersion7();
        var settings = new FakeClientTelegramSettingsRepository();
        var handler = new UnlinkClientTelegramHandler(
            settings,
            new FakeCurrentUser(userId));

        var result = await handler.Handle(
            new UnlinkClientTelegramCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, settings.AddCalls);
        Assert.Equal(0, settings.UpdateCalls);
    }

    [Fact]
    public async Task Unlink_Anonymous_ReturnsUnauthorized()
    {
        var handler = new UnlinkClientTelegramHandler(
            new FakeClientTelegramSettingsRepository(),
            FakeCurrentUser.Anonymous());

        var result = await handler.Handle(
            new UnlinkClientTelegramCommand(),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Auth.Unauthorized, result.Error.Errors[0].Code);
    }

    private static ClientTelegramSettings CreateSettings(Guid userId)
        => ClientTelegramSettings.CreateDefault(userId).Value;
}
