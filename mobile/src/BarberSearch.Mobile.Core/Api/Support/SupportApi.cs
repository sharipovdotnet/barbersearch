using System.Globalization;
using System.Net.Http.Json;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.Api.Support;

/// <summary>
/// HTTP-клиент чата поддержки: активное обращение, история, создание, сообщения, прочтение и
/// счётчик непрочитанных.
/// </summary>
/// <remarks>
/// <para>
/// Тела запросов собираются из контрактов бэкенда: расхождение с API должно ломать сборку,
/// а не отправку. Успешный <c>204</c> тело не читает. <c>X-CSRF-TOKEN</c> и
/// <c>X-Client-Surface</c> не отправляются: первый не нужен Bearer-клиенту, второй относится
/// только к записям и push-уведомлениям о них.
/// </para>
/// <para>
/// Ошибки не превращаются здесь в текст: ответ API бросает <see cref="BarberSearchApiException"/>,
/// а <see cref="SupportErrors.Describe"/> раскладывает исключение на вид и строку экрана.
/// </para>
/// </remarks>
public sealed class SupportApi : ISupportApi
{
    private readonly HttpClient _httpClient;

    /// <summary>
    /// Создаёт клиент поверх настроенного <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="httpClient">Клиент с заданным <see cref="HttpClient.BaseAddress"/>.</param>
    public SupportApi(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _httpClient = httpClient;
    }

    /// <inheritdoc />
    public async Task<SupportRequestDetailResponse?> GetActiveRequestAsync(
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .GetAsync(ApiRoutes.Path("support/active"), cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var active = await response.Content
            .ReadFromJsonAsync<ActiveSupportRequestResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "The API returned an empty active support response.");

        // request: null — штатное состояние «активного обращения нет», а не ошибка.
        return active.Request;
    }

    /// <inheritdoc />
    public async Task<PagedResponse<SupportRequestSummaryResponse>> GetRequestsAsync(
        string? cursor = null,
        int pageSize = SupportText.HistoryPageSize,
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .GetAsync(BuildRequestsPath(cursor, pageSize), cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        return await response.Content
            .ReadFromJsonAsync<PagedResponse<SupportRequestSummaryResponse>>(
                ApiJson.Options,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "The API returned an empty support history response.");
    }

    /// <inheritdoc />
    public async Task<SupportRequestDetailResponse> CreateRequestAsync(
        CreateSupportRequestRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Post,
            ApiRoutes.Path("support/requests"))
        {
            Content = JsonContent.Create(request, options: ApiJson.Options),
        };

        using var response = await _httpClient
            .SendAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        return await response.Content
            .ReadFromJsonAsync<SupportRequestDetailResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "The API returned an empty created support request.");
    }

    /// <inheritdoc />
    public async Task<SupportRequestDetailResponse> GetRequestAsync(
        Guid requestId,
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .GetAsync(BuildRequestPath(requestId), cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        return await response.Content
            .ReadFromJsonAsync<SupportRequestDetailResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "The API returned an empty support request.");
    }

    /// <inheritdoc />
    public async Task<SupportMessageResponse> SendMessageAsync(
        Guid requestId,
        SendSupportMessageRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Post,
            BuildRequestActionPath(requestId, "messages"))
        {
            Content = JsonContent.Create(request, options: ApiJson.Options),
        };

        using var response = await _httpClient
            .SendAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        return await response.Content
            .ReadFromJsonAsync<SupportMessageResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "The API returned an empty support message.");
    }

    /// <inheritdoc />
    public async Task MarkReadAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        // У отметки прочтения нет тела, поэтому PostAsync, а не PostAsJsonAsync: пустой
        // объект серверу не нужен, а лишнее тело читалось бы как данные.
        using var response = await _httpClient
            .PostAsync(
                BuildRequestActionPath(requestId, "read"),
                content: null,
                cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> GetUnreadCountAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .GetAsync(ApiRoutes.Path("support/unread-count"), cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var payload = await response.Content
            .ReadFromJsonAsync<SupportUnreadCountResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "The API returned an empty support unread count.");

        // Отрицательное число — нарушение контракта, а не «ноль»: бейдж не должен врать.
        return payload.UnreadCount < 0
            ? throw new InvalidOperationException(
                "The API returned a negative support unread count.")
            : payload.UnreadCount;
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

    /// <summary>
    /// Собирает адрес страницы истории.
    /// </summary>
    /// <remarks>
    /// Курсор добавляется только для следующей страницы — отсутствие параметра означает
    /// первую, а пустая строка была бы невалидным курсором. Значение экранируется целиком:
    /// курсор непрозрачен и может содержать символы, недопустимые в адресе.
    /// </remarks>
    private static string BuildRequestsPath(string? cursor, int pageSize)
    {
        var path = string.Concat(
            ApiRoutes.Path("support/requests?pageSize="),
            pageSize.ToString(CultureInfo.InvariantCulture));

        return string.IsNullOrWhiteSpace(cursor)
            ? path
            : string.Concat(path, "&cursor=", Uri.EscapeDataString(cursor));
    }

    /// <summary>
    /// Собирает адрес обращения.
    /// </summary>
    private static string BuildRequestPath(Guid requestId) => string.Concat(
        ApiRoutes.Path("support/requests/"),
        requestId.ToString("D", CultureInfo.InvariantCulture));

    /// <summary>
    /// Собирает адрес действия над обращением.
    /// </summary>
    private static string BuildRequestActionPath(Guid requestId, string action) =>
        string.Concat(BuildRequestPath(requestId), "/", action);
}
