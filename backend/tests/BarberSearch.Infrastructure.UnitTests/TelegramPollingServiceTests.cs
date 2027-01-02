using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Notifications;
using BarberSearch.Application.Notifications.LinkTelegramChat;
using BarberSearch.Application.TelegramNotifications.LinkClientTelegramChat;
using BarberSearch.Application.TelegramVerifications.VerifyTelegramUsername;
using BarberSearch.Contracts.Common;
using BarberSearch.Infrastructure.Telegram;
using BarberSearch.Infrastructure.UnitTests.Fakes;
using BarberSearch.Web.Notifications;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shared;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Поведение polling-воркера Telegram без сети и без базы: порт обновлений, scope и
/// обработчик привязки подменены фейками.
/// </summary>
public class TelegramPollingServiceTests
{
    private static readonly string[] DELETE_WEBHOOK_SEQUENCE = ["deleteWebhook"];
    private static readonly long[] EXPECTED_UPDATE_IDS = [4L, 5L, 6L];
    private static readonly long[] EXPECTED_CHAT_IDS = [404L, 505L, 606L];
    private static readonly string?[] EXPECTED_CODES = ["CODE4", "CODE5", "CODE6"];
    private static readonly string[] CONFLICT_SEQUENCE = ["getUpdates", "deleteWebhook"];
    private static readonly string VerificationCode =
        "V" + new string('A', 32);
    private static readonly string LinkCodeWithVerificationPrefix =
        "V" + new string('A', 31);
    private static readonly string ClientLinkCode =
        "C" + new string('A', 32);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("webhook")]
    [InlineData(" WEBHOOK ")]
    public async Task Webhook_mode_is_a_noop_without_network_or_logs(string? mode)
    {
        var receiver = new FakeUpdateReceiver();
        var logger = new RecordingLogger<TelegramPollingService>();
        using var provider = BuildProvider();
        var service = CreateService(
            new TelegramOptions
            {
                BotToken = "123456:test",
                BotUsername = "test_bot",
                UpdateMode = mode
            },
            receiver,
            provider.GetRequiredService<IServiceScopeFactory>(),
            logger);

        Assert.False(service.IsEnabled);

        await service.RunStartupAsync(CancellationToken.None);
        var outcome = await service.PollOnceAsync(CancellationToken.None);

        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        await service.StopAsync(CancellationToken.None);

        Assert.Equal(TelegramPollOutcome.Skipped, outcome);
        Assert.Empty(receiver.GetUpdatesCalls);
        Assert.Equal(0, receiver.DeleteWebhookCalls);
        Assert.Empty(logger.Messages);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("123456:test", null)]
    [InlineData(null, "test_bot")]
    [InlineData(" ", " ")]
    public async Task Polling_mode_without_bot_is_a_noop_without_network_or_logs(
        string? token,
        string? username)
    {
        var receiver = new FakeUpdateReceiver();
        var logger = new RecordingLogger<TelegramPollingService>();
        using var provider = BuildProvider();
        var service = CreateService(
            new TelegramOptions
            {
                BotToken = token,
                BotUsername = username,
                UpdateMode = "polling"
            },
            receiver,
            provider.GetRequiredService<IServiceScopeFactory>(),
            logger);

        Assert.False(service.IsEnabled);

        await service.RunStartupAsync(CancellationToken.None);
        var outcome = await service.PollOnceAsync(CancellationToken.None);

        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        await service.StopAsync(CancellationToken.None);

        Assert.Equal(TelegramPollOutcome.Skipped, outcome);
        Assert.Empty(receiver.GetUpdatesCalls);
        Assert.Equal(0, receiver.DeleteWebhookCalls);
        Assert.Empty(logger.Messages);
    }

    [Fact]
    public async Task Polling_startup_deletes_webhook_before_any_getUpdates()
    {
        var receiver = new FakeUpdateReceiver();
        using var provider = BuildProvider();
        var service = CreateService(
            PollingOptions(),
            receiver,
            provider.GetRequiredService<IServiceScopeFactory>());

        Assert.True(service.IsEnabled);
        Assert.Equal(0, service.Offset);

        await service.RunStartupAsync(CancellationToken.None);

        Assert.Equal(1, receiver.DeleteWebhookCalls);
        Assert.Empty(receiver.GetUpdatesCalls);
        Assert.Equal(DELETE_WEBHOOK_SEQUENCE, receiver.Sequence);
        Assert.Equal(0, service.Offset);
    }

    [Fact]
    public async Task Polling_processing_advances_offset_past_all_updates_in_update_id_order()
    {
        var handler = new FakeLinkHandler
        {
            Respond = command => command.UpdateId switch
            {
                4 => UnitResult.Failure<Failure>(
                    new Failure(Error.Failure("link.failed", "processing failed"))),
                5 => throw new InvalidOperationException("handler crashed"),
                _ => UnitResult.Success<Failure>()
            }
        };

        var receiver = new FakeUpdateReceiver();
        receiver.GetUpdatesResults.Enqueue(
            Result.Success<IReadOnlyList<TelegramBotUpdate>, Failure>(
            [
                // Пришли не по порядку: воркер обязан отсортировать по update_id.
                new TelegramBotUpdate(
                    6,
                    new TelegramBotMessage("/start@test_bot CODE6", new TelegramBotChat(606))),
                new TelegramBotUpdate(
                    1,
                    null),
                new TelegramBotUpdate(
                    2,
                    new TelegramBotMessage("/start NOCHAT", null)),
                new TelegramBotUpdate(
                    3,
                    new TelegramBotMessage("hello", new TelegramBotChat(303))),
                new TelegramBotUpdate(
                    4,
                    new TelegramBotMessage("/start CODE4", new TelegramBotChat(404))),
                new TelegramBotUpdate(
                    5,
                    new TelegramBotMessage("/start CODE5", new TelegramBotChat(505)))
            ]));

        using var provider = BuildProvider(handler);
        var service = CreateService(
            PollingOptions(),
            receiver,
            provider.GetRequiredService<IServiceScopeFactory>());

        var first = await service.PollOnceAsync(CancellationToken.None);

        Assert.Equal(TelegramPollOutcome.Failed, first);
        Assert.Equal(7, service.Offset);
        Assert.Equal(
            EXPECTED_UPDATE_IDS,
            handler.Commands.Select(command => command.UpdateId).ToArray());
        Assert.Equal(
            EXPECTED_CHAT_IDS,
            handler.Commands.Select(command => command.ChatId).ToArray());
        Assert.Equal(
            EXPECTED_CODES,
            handler.Commands.Select(command => command.Code).ToArray());

        var firstCall = Assert.Single(receiver.GetUpdatesCalls);
        Assert.Equal(0, firstCall.Offset);
        Assert.Equal(TelegramPollingService.UPDATES_LIMIT, firstCall.Limit);

        receiver.GetUpdatesResults.Enqueue(
            Result.Success<IReadOnlyList<TelegramBotUpdate>, Failure>(
                Array.Empty<TelegramBotUpdate>()));

        var second = await service.PollOnceAsync(CancellationToken.None);

        Assert.Equal(TelegramPollOutcome.NoUpdates, second);
        Assert.Equal(7, service.Offset);
        Assert.Equal(2, receiver.GetUpdatesCalls.Count);
        Assert.Equal(7, receiver.GetUpdatesCalls[1].Offset);
    }

    [Fact]
    public async Task Polling_409_calls_deleteWebhook_again_and_keeps_offset()
    {
        var receiver = new FakeUpdateReceiver();
        receiver.GetUpdatesResults.Enqueue(
            Result.Failure<IReadOnlyList<TelegramBotUpdate>, Failure>(
                new Failure(Error.Failure(
                    ApiErrorCodes.Notification.TelegramWebhookConflict,
                    "webhook still registered"))));

        using var provider = BuildProvider();
        var service = CreateService(
            PollingOptions(),
            receiver,
            provider.GetRequiredService<IServiceScopeFactory>());

        var outcome = await service.PollOnceAsync(CancellationToken.None);

        Assert.Equal(TelegramPollOutcome.WebhookConflict, outcome);
        Assert.Equal(1, receiver.DeleteWebhookCalls);
        Assert.Equal(0, service.Offset);
        Assert.Equal(
            CONFLICT_SEQUENCE,
            receiver.Sequence);
    }

    [Fact]
    public async Task Polling_routes_verification_codes_to_verification_handler_and_link_codes_to_link_handler()
    {
        var linkHandler = new FakeLinkHandler();
        var verifyHandler = new FakeVerifyHandler();
        var receiver = new FakeUpdateReceiver();
        receiver.GetUpdatesResults.Enqueue(
            Result.Success<IReadOnlyList<TelegramBotUpdate>, Failure>(
            [
                new TelegramBotUpdate(
                    10,
                    new TelegramBotMessage(
                        $"/start {VerificationCode}",
                        new TelegramBotChat(100),
                        new TelegramBotUser("ivan_barber"))),
                new TelegramBotUpdate(
                    11,
                    new TelegramBotMessage(
                        $"/start {LinkCodeWithVerificationPrefix}",
                        new TelegramBotChat(101),
                        new TelegramBotUser("link_barber"))),
                new TelegramBotUpdate(
                    12,
                    new TelegramBotMessage(
                        "/start CODE12",
                        new TelegramBotChat(102),
                        new TelegramBotUser("plain_barber")))
            ]));

        using var provider = BuildProvider(linkHandler, verifyHandler);
        var service = CreateService(
            PollingOptions(),
            receiver,
            provider.GetRequiredService<IServiceScopeFactory>());

        var outcome = await service.PollOnceAsync(CancellationToken.None);

        Assert.Equal(TelegramPollOutcome.Processed, outcome);

        var verification = Assert.Single(verifyHandler.Commands);
        Assert.Equal(10, verification.UpdateId);
        Assert.Equal(100, verification.ChatId);
        Assert.Equal(VerificationCode, verification.Code);
        Assert.Equal("ivan_barber", verification.SenderUsername);

        Assert.Equal([11L, 12L], linkHandler.Commands.Select(command => command.UpdateId));
        Assert.Equal([101L, 102L], linkHandler.Commands.Select(command => command.ChatId));
        Assert.Equal(
            [LinkCodeWithVerificationPrefix, "CODE12"],
            linkHandler.Commands.Select(command => command.Code));
    }

    [Fact]
    public async Task Polling_routes_client_link_codes_to_the_client_handler()
    {
        var linkHandler = new FakeLinkHandler();
        var clientHandler = new FakeClientLinkHandler();
        var receiver = new FakeUpdateReceiver();
        receiver.GetUpdatesResults.Enqueue(
            Result.Success<IReadOnlyList<TelegramBotUpdate>, Failure>(
            [
                new TelegramBotUpdate(
                    20,
                    new TelegramBotMessage(
                        $"/start {ClientLinkCode}",
                        new TelegramBotChat(200),
                        new TelegramBotUser("client_user"))),
                new TelegramBotUpdate(
                    21,
                    new TelegramBotMessage(
                        "/start AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
                        new TelegramBotChat(201),
                        new TelegramBotUser("barber_user")))
            ]));

        using var provider = BuildProvider(linkHandler, clientHandler: clientHandler);
        var service = CreateService(
            PollingOptions(),
            receiver,
            provider.GetRequiredService<IServiceScopeFactory>());

        var outcome = await service.PollOnceAsync(CancellationToken.None);

        Assert.Equal(TelegramPollOutcome.Processed, outcome);

        var client = Assert.Single(clientHandler.Commands);
        Assert.Equal(20, client.UpdateId);
        Assert.Equal(200, client.ChatId);
        Assert.Equal(ClientLinkCode, client.Code);

        var barber = Assert.Single(linkHandler.Commands);
        Assert.Equal(21, barber.UpdateId);
        Assert.Equal(201, barber.ChatId);
        Assert.Equal("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", barber.Code);
    }

    [Fact]
    public async Task Polling_startup_delete_failure_is_logged_and_does_not_throw()
    {
        var receiver = new FakeUpdateReceiver
        {
            DeleteWebhookResult = UnitResult.Failure<Failure>(
                new Failure(Error.Failure(
                    ApiErrorCodes.Notification.TelegramPollingFailed,
                    "deleteWebhook failed")))
        };
        var logger = new RecordingLogger<TelegramPollingService>();
        using var provider = BuildProvider();
        var service = CreateService(
            PollingOptions(),
            receiver,
            provider.GetRequiredService<IServiceScopeFactory>(),
            logger);

        await service.RunStartupAsync(CancellationToken.None);

        Assert.Equal(1, receiver.DeleteWebhookCalls);
        Assert.Single(logger.Messages);
        Assert.Contains(
            ApiErrorCodes.Notification.TelegramPollingFailed,
            logger.Messages[0],
            StringComparison.Ordinal);
    }

    private static TelegramOptions PollingOptions() => new()
    {
        BotToken = "123456:test",
        BotUsername = "test_bot",
        UpdateMode = "polling"
    };

    private static TelegramPollingService CreateService(
        TelegramOptions options,
        ITelegramUpdateReceiver receiver,
        IServiceScopeFactory scopeFactory,
        ILogger<TelegramPollingService>? logger = null)
        => new(
            scopeFactory,
            options,
            receiver,
            new FakeTimeProvider(DateTimeOffset.UtcNow),
            logger ?? NullLogger<TelegramPollingService>.Instance);

    private static ServiceProvider BuildProvider(
        FakeLinkHandler? handler = null,
        FakeVerifyHandler? verificationHandler = null,
        FakeClientLinkHandler? clientHandler = null)
    {
        var services = new ServiceCollection();

        if (handler is not null)
        {
            services.AddSingleton<ICommandHandler<LinkTelegramChatCommand>>(handler);
        }

        if (verificationHandler is not null)
        {
            services.AddSingleton<ICommandHandler<VerifyTelegramUsernameCommand>>(verificationHandler);
        }

        if (clientHandler is not null)
        {
            services.AddSingleton<ICommandHandler<LinkClientTelegramChatCommand>>(clientHandler);
        }

        return services.BuildServiceProvider();
    }

    private sealed class FakeLinkHandler : ICommandHandler<LinkTelegramChatCommand>
    {
        public List<LinkTelegramChatCommand> Commands { get; } = [];

        public Func<LinkTelegramChatCommand, UnitResult<Failure>>? Respond { get; set; }

        public Task<UnitResult<Failure>> Handle(
            LinkTelegramChatCommand command,
            CancellationToken cancellationToken)
        {
            Commands.Add(command);

            return Task.FromResult(
                Respond?.Invoke(command) ?? UnitResult.Success<Failure>());
        }
    }

    private sealed class FakeVerifyHandler : ICommandHandler<VerifyTelegramUsernameCommand>
    {
        public List<VerifyTelegramUsernameCommand> Commands { get; } = [];

        public Func<VerifyTelegramUsernameCommand, UnitResult<Failure>>? Respond { get; set; }

        public Task<UnitResult<Failure>> Handle(
            VerifyTelegramUsernameCommand command,
            CancellationToken cancellationToken)
        {
            Commands.Add(command);

            return Task.FromResult(
                Respond?.Invoke(command) ?? UnitResult.Success<Failure>());
        }
    }

    private sealed class FakeClientLinkHandler : ICommandHandler<LinkClientTelegramChatCommand>
    {
        public List<LinkClientTelegramChatCommand> Commands { get; } = [];

        public Task<UnitResult<Failure>> Handle(
            LinkClientTelegramChatCommand command,
            CancellationToken cancellationToken)
        {
            Commands.Add(command);

            return Task.FromResult(UnitResult.Success<Failure>());
        }
    }

    private sealed class FakeUpdateReceiver : ITelegramUpdateReceiver
    {
        public List<(long Offset, int Limit)> GetUpdatesCalls { get; } = [];

        public List<string> Sequence { get; } = [];

        public Queue<Result<IReadOnlyList<TelegramBotUpdate>, Failure>> GetUpdatesResults { get; } = new();

        public UnitResult<Failure> DeleteWebhookResult { get; set; } = UnitResult.Success<Failure>();

        public int DeleteWebhookCalls { get; private set; }

        public Task<Result<IReadOnlyList<TelegramBotUpdate>, Failure>> GetUpdatesAsync(
            long offset,
            int limit,
            CancellationToken cancellationToken = default)
        {
            GetUpdatesCalls.Add((offset, limit));
            Sequence.Add("getUpdates");

            var result = GetUpdatesResults.Count == 0
                ? Result.Success<IReadOnlyList<TelegramBotUpdate>, Failure>(
                    Array.Empty<TelegramBotUpdate>())
                : GetUpdatesResults.Dequeue();

            return Task.FromResult(result);
        }

        public Task<UnitResult<Failure>> DeleteWebhookAsync(
            CancellationToken cancellationToken = default)
        {
            DeleteWebhookCalls++;
            Sequence.Add("deleteWebhook");

            return Task.FromResult(DeleteWebhookResult);
        }
    }
}
