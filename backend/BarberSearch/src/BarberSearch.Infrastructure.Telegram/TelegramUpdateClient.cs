using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using BarberSearch.Application.Notifications;
using BarberSearch.Contracts.Common;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Infrastructure.Telegram;

/// <summary>
/// Опрос обновлений Telegram Bot API через исходящий HTTPS (<c>getUpdates</c>/<c>deleteWebhook</c>).
/// </summary>
/// <remarks>
/// <para>
/// Использует тот же именованный <c>HttpClient</c> <see cref="TelegramSender.HTTP_CLIENT_NAME"/>,
/// что и отправка сообщений: настройка <c>Telegram:ApiIpAddress</c> закрепляет TCP-подключение
/// и для этих методов, имя хоста, SNI и проверка сертификата остаются <c>api.telegram.org</c>.
/// Токен не попадает ни в лог, ни в сообщение ошибки, ни в ответ.
/// </para>
/// <para>
/// <c>getUpdates</c> идёт коротким опросом: <c>timeout=0</c>, <c>allowed_updates=["message"]</c>,
/// смещение и лимит передаются полями формы. Ответы Bot API разбираются только в нужную
/// привязке часть; текст сообщения и идентификатор чата в журнал не пишутся.
/// </para>
/// </remarks>
public sealed class TelegramUpdateClient : ITelegramUpdateReceiver
{
    private const string API_ROOT = "https://api.telegram.org/bot";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TelegramOptions _options;
    private readonly ILogger<TelegramUpdateClient> _logger;

    public TelegramUpdateClient(
        IHttpClientFactory httpClientFactory,
        TelegramOptions options,
        ILogger<TelegramUpdateClient> logger)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _httpClientFactory = httpClientFactory;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<UnitResult<Failure>> DeleteWebhookAsync(
        CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured)
        {
            return NotConfigured();
        }

        var url = API_ROOT + _options.BotToken + "/deleteWebhook";

        try
        {
            using var client = _httpClientFactory.CreateClient(TelegramSender.HTTP_CLIENT_NAME);

            // Явно false: ожидающие обновления (например, /start) должны остаться в очереди.
            using var content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("drop_pending_updates", "false")
            ]);

            using var response = await client
                .PostAsync(url, content, cancellationToken)
                .ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                return UnitResult.Success<Failure>();
            }

            var status = (int)response.StatusCode;

            _logger.LogWarning(
                "Telegram deleteWebhook failed with HTTP {Status}.",
                status);

            return UnitResult.Failure(PollingFailure(
                $"Telegram deleteWebhook failed (HTTP {status})."));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Telegram deleteWebhook timed out.");

            return UnitResult.Failure(PollingFailure("Telegram deleteWebhook timed out."));
        }
        catch (HttpRequestException)
        {
            _logger.LogWarning("Telegram is unreachable while deleting the webhook.");

            return UnitResult.Failure(PollingFailure("Telegram is unreachable."));
        }
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<TelegramBotUpdate>, Failure>> GetUpdatesAsync(
        long offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        if (!_options.IsConfigured)
        {
            return Result.Failure<IReadOnlyList<TelegramBotUpdate>, Failure>(NotConfigured());
        }

        var url = API_ROOT + _options.BotToken + "/getUpdates";

        try
        {
            using var client = _httpClientFactory.CreateClient(TelegramSender.HTTP_CLIENT_NAME);

            using var content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>(
                    "offset",
                    offset.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>(
                    "limit",
                    limit.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("timeout", "0"),
                new KeyValuePair<string, string>("allowed_updates", "[\"message\"]")
            ]);

            using var response = await client
                .PostAsync(url, content, cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                _logger.LogWarning(
                    "Telegram getUpdates reported an active webhook (HTTP 409).");

                return Result.Failure<IReadOnlyList<TelegramBotUpdate>, Failure>(
                    new Failure(Error.Failure(
                        ApiErrorCodes.Notification.TelegramWebhookConflict,
                        "Telegram still has a webhook registered.")));
            }

            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;

                _logger.LogWarning(
                    "Telegram getUpdates failed with HTTP {Status}.",
                    status);

                return Result.Failure<IReadOnlyList<TelegramBotUpdate>, Failure>(
                    PollingFailure($"Telegram getUpdates failed (HTTP {status})."));
            }

            await using var stream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);

            var payload = await JsonSerializer.DeserializeAsync<TelegramGetUpdatesResponse>(
                    stream,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (payload is null)
            {
                return Result.Failure<IReadOnlyList<TelegramBotUpdate>, Failure>(
                    PollingFailure("Telegram getUpdates returned an empty response."));
            }

            if (!payload.Ok)
            {
                if (payload.ErrorCode == 409)
                {
                    _logger.LogWarning(
                        "Telegram getUpdates reported an active webhook (error_code 409).");

                    return Result.Failure<IReadOnlyList<TelegramBotUpdate>, Failure>(
                        new Failure(Error.Failure(
                            ApiErrorCodes.Notification.TelegramWebhookConflict,
                            "Telegram still has a webhook registered.")));
                }

                _logger.LogWarning(
                    "Telegram getUpdates returned an error (error_code {ErrorCode}).",
                    payload.ErrorCode);

                return Result.Failure<IReadOnlyList<TelegramBotUpdate>, Failure>(
                    PollingFailure("Telegram getUpdates returned an error."));
            }

            var updates = Map(payload.Result);

            return Result.Success<IReadOnlyList<TelegramBotUpdate>, Failure>(updates);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Telegram getUpdates timed out.");

            return Result.Failure<IReadOnlyList<TelegramBotUpdate>, Failure>(
                PollingFailure("Telegram getUpdates timed out."));
        }
        catch (HttpRequestException)
        {
            _logger.LogWarning("Telegram is unreachable while polling updates.");

            return Result.Failure<IReadOnlyList<TelegramBotUpdate>, Failure>(
                PollingFailure("Telegram is unreachable."));
        }
        catch (JsonException)
        {
            _logger.LogWarning("Telegram getUpdates returned malformed JSON.");

            return Result.Failure<IReadOnlyList<TelegramBotUpdate>, Failure>(
                PollingFailure("Telegram getUpdates returned malformed JSON."));
        }
    }

    private static List<TelegramBotUpdate> Map(
        IEnumerable<TelegramUpdatePayload>? payloads)
    {
        if (payloads is null)
        {
            return [];
        }

        var updates = new List<TelegramBotUpdate>();

        foreach (var payload in payloads)
        {
            var message = payload.Message is null
                ? null
                : new TelegramBotMessage(
                    payload.Message.Text,
                    payload.Message.Chat is null
                        ? null
                        : new TelegramBotChat(payload.Message.Chat.Id),
                    payload.Message.From is null
                        ? null
                        : new TelegramBotUser(payload.Message.From.Username));

            updates.Add(new TelegramBotUpdate(payload.UpdateId, message));
        }

        return updates;
    }

    private static Failure PollingFailure(string message)
        => new(Error.Failure(
            ApiErrorCodes.Notification.TelegramPollingFailed,
            message));

    private static Failure NotConfigured()
        => PollingFailure("Telegram is not configured on the server.");

    private sealed record TelegramGetUpdatesResponse(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("result")] List<TelegramUpdatePayload>? Result,
        [property: JsonPropertyName("error_code")] int? ErrorCode);

    private sealed record TelegramUpdatePayload(
        [property: JsonPropertyName("update_id")] long UpdateId,
        [property: JsonPropertyName("message")] TelegramUpdateMessagePayload? Message);

    private sealed record TelegramUpdateMessagePayload(
        [property: JsonPropertyName("text")] string? Text,
        [property: JsonPropertyName("chat")] TelegramUpdateChatPayload? Chat,
        [property: JsonPropertyName("from")] TelegramUpdateUserPayload? From);

    private sealed record TelegramUpdateChatPayload(
        [property: JsonPropertyName("id")] long Id);

    private sealed record TelegramUpdateUserPayload(
        [property: JsonPropertyName("username")] string? Username);
}
