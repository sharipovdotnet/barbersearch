using System.Net.Http.Json;
using BarberSearch.Contracts.Notifications;
using BarberSearch.Contracts.Notifications.CreateTelegramLink;
using BarberSearch.Mobile.Core.Api.Telegram;

namespace BarberSearch.Mobile.Core.Api.Account;

/// <summary>
/// HTTP-клиент привязки Telegram-чата клиента.
/// </summary>
/// <remarks>
/// <para>
/// <c>GET</c> отвечает <c>ClientTelegramSettingsResponse</c> и разбирается прямо в
/// <see cref="TelegramLinkState"/>: имена полей совпадают с контрактом, а лишние поля
/// (например, будущий <c>chatId</c>) игнорируются — клиент их не показывает.
/// </para>
/// <para>
/// <c>POST .../link</c> отвечает <c>200</c> с кодом и deep link, <c>POST .../unlink</c> —
/// <c>204</c> без тела. Ошибки <c>409 alreadyLinked</c>/<c>notConfigured</c> и <c>429</c>
/// приходят как <see cref="BarberSearchApiException"/> с публичными кодами.
/// </para>
/// </remarks>
public sealed class ClientTelegramApi : IClientTelegramApi
{
    private static readonly string TelegramPath = ApiRoutes.Path("users/me/telegram");

    private readonly HttpClient _httpClient;

    /// <summary>
    /// Создаёт клиент поверх настроенного <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="httpClient">
    /// Клиент с заданным <see cref="HttpClient.BaseAddress"/> и обработчиком авторизации.
    /// </param>
    public ClientTelegramApi(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _httpClient = httpClient;
    }

    /// <inheritdoc />
    public async Task<TelegramLinkState> GetStateAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .GetAsync(TelegramPath, cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var settings = await response.Content
            .ReadFromJsonAsync<ClientTelegramSettingsResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        return TelegramLinkState.FromClientSettings(
            settings ?? throw new InvalidOperationException(
                "The API returned an empty Telegram settings response."));
    }

    /// <inheritdoc />
    public async Task<TelegramLinkResponse> CreateLinkAsync(
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .PostAsync(
                string.Concat(TelegramPath, "/link"),
                content: null,
                cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var link = await response.Content
            .ReadFromJsonAsync<TelegramLinkResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        return link ?? throw new InvalidOperationException(
            "The API returned an empty Telegram link response.");
    }

    /// <inheritdoc />
    public async Task UnlinkAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .PostAsync(
                string.Concat(TelegramPath, "/unlink"),
                content: null,
                cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Бросает <see cref="BarberSearchApiException"/>, если ответ неуспешный.
    /// </summary>
    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw await BarberSearchApiException
                .FromResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
