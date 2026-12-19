using BarberSearch.Application.Notifications;
using BarberSearch.Application.SupportRequests;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Domain.SupportRequests;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Telegram-пинг операторам поддержки: гейты настроек, текст без ПДн, best-effort ошибки.
/// </summary>
public class SupportTelegramNotifierTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private const string SECRET_BODY = "Секретный текст сообщения клиента";

    [Fact]
    public async Task Notify_WhenConfigured_SendsShortPingWithTopicAndAbsoluteLink()
    {
        var sender = new FakeTelegramSender();
        var logger = new RecordingLogger<SupportTelegramNotifier>();
        var notifier = CreateNotifier(
            sender,
            new SupportOptions { TelegramChatId = -1001234567890 },
            new AppOptions { PublicUrl = "https://app.example/" },
            logger);
        var request = CreateRequest(SupportTopic.Booking);

        await notifier.NotifyNewCustomerMessageAsync(
            request,
            isNewRequest: true,
            CancellationToken.None);

        var call = Assert.Single(sender.Calls);
        Assert.Equal(-1001234567890, call.ChatId);
        var link = $"https://app.example/admin/support/{request.Id:D}";
        Assert.Equal(
            $"Новое обращение в поддержку. Тема: Запись. Открыть: {link}",
            call.Text);
        Assert.DoesNotContain(SECRET_BODY, call.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("@", call.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Иван", call.Text, StringComparison.Ordinal);
        Assert.Empty(logger.Messages);
    }

    [Fact]
    public async Task Notify_ForNewCustomerMessage_UsesMessageTextAndTopic()
    {
        var sender = new FakeTelegramSender();
        var notifier = CreateNotifier(
            sender,
            new SupportOptions { TelegramChatId = -42 },
            new AppOptions { PublicUrl = "https://app.example" },
            new RecordingLogger<SupportTelegramNotifier>());
        var request = CreateRequest(SupportTopic.Payment);

        await notifier.NotifyNewCustomerMessageAsync(
            request,
            isNewRequest: false,
            CancellationToken.None);

        var call = Assert.Single(sender.Calls);
        Assert.Equal(-42, call.ChatId);
        Assert.StartsWith(
            "Новое сообщение в обращении поддержки. Тема: Оплата. Открыть: ",
            call.Text,
            StringComparison.Ordinal);
        Assert.EndsWith($"/admin/support/{request.Id:D}", call.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(SECRET_BODY, call.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Notify_WhenChatIdIsZero_IsDisabled()
    {
        var sender = new FakeTelegramSender();
        var logger = new RecordingLogger<SupportTelegramNotifier>();
        var notifier = CreateNotifier(
            sender,
            new SupportOptions { TelegramChatId = 0 },
            new AppOptions { PublicUrl = "https://app.example" },
            logger);

        await notifier.NotifyNewCustomerMessageAsync(
            CreateRequest(),
            isNewRequest: true,
            CancellationToken.None);

        Assert.Empty(sender.Calls);
        Assert.Empty(logger.Messages);
    }

    [Fact]
    public async Task Notify_WithoutPublicUrl_SkipsAndLogsRequestIdOnly()
    {
        var sender = new FakeTelegramSender();
        var logger = new RecordingLogger<SupportTelegramNotifier>();
        var notifier = CreateNotifier(
            sender,
            new SupportOptions { TelegramChatId = -42 },
            new AppOptions { PublicUrl = "   " },
            logger);
        var request = CreateRequest();

        await notifier.NotifyNewCustomerMessageAsync(
            request,
            isNewRequest: true,
            CancellationToken.None);

        Assert.Empty(sender.Calls);
        var log = Assert.Single(logger.Messages);
        Assert.Contains(request.Id.ToString("D"), log, StringComparison.Ordinal);
        Assert.Contains("App:PublicUrl", log, StringComparison.Ordinal);
        Assert.DoesNotContain(SECRET_BODY, log, StringComparison.Ordinal);
        Assert.DoesNotContain("Иван", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Notify_WhenTransportReturnsFailure_LogsRequestIdAndCodeWithoutBody()
    {
        var sender = new FakeTelegramSender { Result = FakeTelegramSender.ChatUnavailable() };
        var logger = new RecordingLogger<SupportTelegramNotifier>();
        var notifier = CreateNotifier(
            sender,
            new SupportOptions { TelegramChatId = -42 },
            new AppOptions { PublicUrl = "https://app.example" },
            logger);
        var request = CreateRequest();

        await notifier.NotifyNewCustomerMessageAsync(
            request,
            isNewRequest: true,
            CancellationToken.None);

        Assert.Single(sender.Calls);
        var log = Assert.Single(logger.Messages);
        Assert.Contains(request.Id.ToString("D"), log, StringComparison.Ordinal);
        Assert.Contains(
            "notification.telegram.chatUnavailable",
            log,
            StringComparison.Ordinal);
        Assert.DoesNotContain(SECRET_BODY, log, StringComparison.Ordinal);
        Assert.DoesNotContain("Иван", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Notify_WhenTransportThrows_SwallowsAndLogsTypeOnly()
    {
        var logger = new RecordingLogger<SupportTelegramNotifier>();
        var notifier = CreateNotifier(
            new ThrowingTelegramSender(new InvalidOperationException(SECRET_BODY)),
            new SupportOptions { TelegramChatId = -42 },
            new AppOptions { PublicUrl = "https://app.example" },
            logger);
        var request = CreateRequest();

        await notifier.NotifyNewCustomerMessageAsync(
            request,
            isNewRequest: true,
            CancellationToken.None);

        var log = Assert.Single(logger.Messages);
        Assert.Contains(request.Id.ToString("D"), log, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", log, StringComparison.Ordinal);
        Assert.DoesNotContain(SECRET_BODY, log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Notify_WhenTransportTimesOut_SwallowsCancellation()
    {
        var logger = new RecordingLogger<SupportTelegramNotifier>();
        var notifier = CreateNotifier(
            new ThrowingTelegramSender(new OperationCanceledException()),
            new SupportOptions { TelegramChatId = -42 },
            new AppOptions { PublicUrl = "https://app.example" },
            logger);
        var request = CreateRequest();

        await notifier.NotifyNewCustomerMessageAsync(
            request,
            isNewRequest: true,
            CancellationToken.None);

        var log = Assert.Single(logger.Messages);
        Assert.Contains(request.Id.ToString("D"), log, StringComparison.Ordinal);
        Assert.Contains("timed out or was cancelled", log, StringComparison.Ordinal);
        Assert.DoesNotContain(SECRET_BODY, log, StringComparison.Ordinal);
    }

    private static SupportRequest CreateRequest(SupportTopic topic = SupportTopic.Other)
    {
        var userId = Guid.Parse("11111111-1111-1111-1111-111111111111");

        var result = SupportRequest.Create(
            userId,
            topic,
            SECRET_BODY,
            "c-1",
            Now);

        Assert.True(result.IsSuccess);

        return result.Value;
    }

    private static SupportTelegramNotifier CreateNotifier(
        ITelegramSender sender,
        SupportOptions supportOptions,
        AppOptions appOptions,
        RecordingLogger<SupportTelegramNotifier> logger)
        => new(sender, supportOptions, appOptions, logger);

    private sealed class ThrowingTelegramSender : ITelegramSender
    {
        private readonly Exception _exception;

        public ThrowingTelegramSender(Exception exception) => _exception = exception;

        public Task<UnitResult<Failure>> SendMessageAsync(
            long chatId,
            string text,
            CancellationToken cancellationToken = default)
            => throw _exception;
    }
}
