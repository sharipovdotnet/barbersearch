using System.Net;
using System.Net.Sockets;
using System.Text;
using BarberSearch.Application.Notifications;
using BarberSearch.Infrastructure.Telegram;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Регистрация Telegram-отправителя: <c>Telegram:ApiIpAddress</c> проверяется на старте и
/// подменяет только TCP-подключение, а без настройки поведение HTTP-клиента остаётся прежним.
/// </summary>
/// <remarks>
/// Настоящий Bot API не вызывается. Проверка IP использует только loopback-сокет.
/// </remarks>
public class TelegramSenderExtensionsTests
{
    [Theory]
    [InlineData("api.telegram.org")]
    [InlineData("149.154.167")]
    [InlineData("999.999.999.999")]
    [InlineData("1.2.3.4:443")]
    [InlineData("not-an-ip")]
    public void Invalid_api_ip_is_rejected_with_key_in_message(string value)
    {
        var services = new ServiceCollection();
        var options = new TelegramOptions { ApiIpAddress = value };

        var exception = Assert.Throws<InvalidOperationException>(
            () => services.AddTelegramSender(options));

        Assert.Contains("Telegram:ApiIpAddress", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("poll")]
    [InlineData("webhooks")]
    [InlineData("true")]
    [InlineData("web hook")]
    public void Invalid_update_mode_is_rejected_with_key_in_message(string value)
    {
        var services = new ServiceCollection();
        var options = new TelegramOptions { UpdateMode = value };

        var exception = Assert.Throws<InvalidOperationException>(
            () => services.AddTelegramSender(options));

        Assert.Contains("Telegram:UpdateMode", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Polling_mode_registers_update_receiver_without_webhook_secret()
    {
        using var provider = BuildProvider(new TelegramOptions
        {
            BotToken = "123456:test",
            BotUsername = "barbersearch_bot",
            UpdateMode = "polling"
        });

        Assert.NotNull(provider.GetRequiredService<ITelegramUpdateReceiver>());
        Assert.NotNull(provider.GetRequiredService<ITelegramSender>());
    }

    [Fact]
    public void Default_update_mode_registers_update_receiver_for_webhook_mode_too()
    {
        using var provider = BuildProvider(new TelegramOptions
        {
            BotToken = "123456:test",
            BotUsername = "barbersearch_bot"
        });

        Assert.NotNull(provider.GetRequiredService<ITelegramUpdateReceiver>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_api_ip_keeps_default_primary_handler(string? value)
    {
        using var provider = BuildProvider(new TelegramOptions { ApiIpAddress = value });

        var factoryOptions = GetFactoryOptions(provider);

        Assert.Empty(factoryOptions.HttpMessageHandlerBuilderActions);
    }

    [Theory]
    [InlineData("149.154.167.220")]
    [InlineData(" 149.154.167.220 ")]
    [InlineData("2001:67c:4e8:f002::a")]
    [InlineData("::ffff:149.154.167.220")]
    public void Configured_api_ip_sets_primary_handler_to_pinned_sockets_handler(string value)
    {
        var builder = CaptureHandlerBuilder(new TelegramOptions { ApiIpAddress = value });

        var handler = Assert.IsType<SocketsHttpHandler>(builder.PrimaryHandler);

        Assert.NotNull(handler.ConnectCallback);

        // Остальное — значения по умолчанию, как у стандартного первичного обработчика.
        Assert.True(handler.AllowAutoRedirect);
        Assert.True(handler.UseCookies);
        Assert.True(handler.UseProxy);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
        Assert.Equal(Timeout.InfiniteTimeSpan, handler.ConnectTimeout);
        Assert.Equal(Timeout.InfiniteTimeSpan, handler.PooledConnectionLifetime);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("149.154.167.220")]
    public void Timeout_is_preserved_with_and_without_api_ip(string? apiIpAddress)
    {
        using var provider = BuildProvider(new TelegramOptions { ApiIpAddress = apiIpAddress });

        var client = provider
            .GetRequiredService<IHttpClientFactory>()
            .CreateClient(TelegramSender.HTTP_CLIENT_NAME);

        Assert.Equal(TelegramSender.REQUEST_TIMEOUT, client.Timeout);
    }

    [Fact]
    public async Task Configured_ip_is_used_for_connection_and_host_stays_api_telegram_org()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var builder = CaptureHandlerBuilder(new TelegramOptions { ApiIpAddress = "127.0.0.1" });
        var handler = Assert.IsType<SocketsHttpHandler>(builder.PrimaryHandler);

        // Прокси из окружения не должен перехватывать loopback-запрос теста.
        handler.UseProxy = false;

        using var serverTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = ServeSingleRequestAsync(listener, serverTimeout.Token);

        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        using var response = await client.GetAsync(
            $"http://api.telegram.org:{port}/bot123:test/sendMessage");
        var hostHeader = await server;

        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal($"api.telegram.org:{port}", hostHeader);
    }

    private static ServiceProvider BuildProvider(TelegramOptions options)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTelegramSender(options);

        return services.BuildServiceProvider();
    }

    private static HttpClientFactoryOptions GetFactoryOptions(IServiceProvider provider)
        => provider
            .GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>()
            .Get(TelegramSender.HTTP_CLIENT_NAME);

    private static CapturingHandlerBuilder CaptureHandlerBuilder(TelegramOptions options)
    {
        using var provider = BuildProvider(options);
        var factoryOptions = GetFactoryOptions(provider);
        var builder = new CapturingHandlerBuilder();

        Assert.Single(factoryOptions.HttpMessageHandlerBuilderActions)(builder);

        return builder;
    }

    private static async Task<string?> ServeSingleRequestAsync(
        TcpListener listener,
        CancellationToken cancellationToken)
    {
        using var tcpClient = await listener.AcceptTcpClientAsync(cancellationToken);
        using var stream = tcpClient.GetStream();
        using var reader = new StreamReader(
            stream,
            Encoding.ASCII,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 1024,
            leaveOpen: true);

        string? hostHeader = null;
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (string.IsNullOrEmpty(line))
            {
                break;
            }

            if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
            {
                hostHeader = line["Host:".Length..].Trim();
            }
        }

        var response = Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(response, cancellationToken);
        await stream.FlushAsync(cancellationToken);

        return hostHeader;
    }

    private sealed class CapturingHandlerBuilder : HttpMessageHandlerBuilder
    {
        public override string Name { get; set; } = string.Empty;

        public override HttpMessageHandler PrimaryHandler { get; set; } = null!;

        public override IList<DelegatingHandler> AdditionalHandlers { get; } = [];

        public override HttpMessageHandler Build()
            => PrimaryHandler ?? throw new InvalidOperationException("Primary handler is not configured.");
    }
}
