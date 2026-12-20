using System.Globalization;
using System.Net.Http.Json;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;

namespace BarberSearch.Mobile.Core.Api.Admin;

/// <summary>
/// HTTP-клиент администраторской очереди обращений в поддержку.
/// </summary>
/// <remarks>
/// <para>
/// Тело ответа собирается из контракта бэкенда: расхождение ломает сборку, а не отправку.
/// Карточка и сообщение разбираются целиком — экран показывает переписку, клиента и автора
/// ответа. У отметки прочтения тела нет, а закрытие и переоткрытие возвращают обновлённую
/// карточку, поэтому их ответ читается, а у отметки — нет.
/// </para>
/// <para>
/// Курсор непрозрачен и кодируется целиком: он может содержать символы, недопустимые в
/// адресе. Размер страницы пишется в инвариантной культуре, чтобы адрес не зависел от
/// настроек телефона.
/// </para>
/// </remarks>
public sealed class AdminSupportApi : IAdminSupportApi
{
    private readonly HttpClient _httpClient;

    /// <summary>
    /// Создаёт клиент поверх настроенного <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="httpClient">Клиент с заданным <see cref="HttpClient.BaseAddress"/>.</param>
    public AdminSupportApi(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _httpClient = httpClient;
    }

    /// <inheritdoc />
    public async Task<PagedResponse<AdminSupportRequestSummaryResponse>> GetRequestsAsync(
        AdminSupportFilter filter,
        string? cursor,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .GetAsync(BuildRequestsPath(filter, cursor, pageSize), cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw await BarberSearchApiException
                .FromResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }

        var page = await response.Content
            .ReadFromJsonAsync<PagedResponse<AdminSupportRequestSummaryResponse>>(
                ApiJson.Options,
                cancellationToken)
            .ConfigureAwait(false);

        return page ?? throw new InvalidOperationException(
            "The API returned an empty admin support requests response.");
    }

    /// <inheritdoc />
    public async Task<AdminSupportRequestDetailResponse> GetRequestAsync(
        Guid requestId,
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .GetAsync(BuildRequestPath(requestId), cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw await BarberSearchApiException
                .FromResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }

        var detail = await response.Content
            .ReadFromJsonAsync<AdminSupportRequestDetailResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        return detail ?? throw new InvalidOperationException(
            "The API returned an empty admin support request.");
    }

    /// <inheritdoc />
    public async Task<AdminSupportMessageResponse> SendMessageAsync(
        Guid requestId,
        string body,
        string clientMessageId,
        CancellationToken cancellationToken = default)
    {
        var request = new SendSupportMessageRequest(body, clientMessageId);

        using var response = await _httpClient
            .PostAsJsonAsync(
                BuildRequestActionPath(requestId, "messages"),
                request,
                ApiJson.Options,
                cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw await BarberSearchApiException
                .FromResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }

        var message = await response.Content
            .ReadFromJsonAsync<AdminSupportMessageResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        return message ?? throw new InvalidOperationException(
            "The API returned an empty admin support message.");
    }

    /// <inheritdoc />
    public async Task MarkReadAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        // У отметки прочтения нет тела, поэтому PostAsync с content: null, а не пустой JSON:
        // серверу нечего читать, а лишнее тело выглядело бы как данные запроса.
        using var response = await _httpClient
            .PostAsync(
                BuildRequestActionPath(requestId, "read"),
                content: null,
                cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw await BarberSearchApiException
                .FromResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<AdminSupportRequestDetailResponse> CloseRequestAsync(
        Guid requestId,
        CancellationToken cancellationToken = default) =>
        PostDetailActionAsync(requestId, "close", cancellationToken);

    /// <inheritdoc />
    public Task<AdminSupportRequestDetailResponse> ReopenRequestAsync(
        Guid requestId,
        CancellationToken cancellationToken = default) =>
        PostDetailActionAsync(requestId, "reopen", cancellationToken);

    /// <summary>
    /// Отправляет действие без тела и читает обновлённую карточку обращения.
    /// </summary>
    /// <remarks>
    /// Закрытие и переоткрытие отвечают карточкой, поэтому тело читается; отметка прочтения
    /// отвечает <c>204</c> и идёт мимо этого помощника.
    /// </remarks>
    private async Task<AdminSupportRequestDetailResponse> PostDetailActionAsync(
        Guid requestId,
        string action,
        CancellationToken cancellationToken)
    {
        using var response = await _httpClient
            .PostAsync(BuildRequestActionPath(requestId, action), content: null, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw await BarberSearchApiException
                .FromResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }

        var detail = await response.Content
            .ReadFromJsonAsync<AdminSupportRequestDetailResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        return detail ?? throw new InvalidOperationException(
            "The API returned an empty admin support request.");
    }

    /// <summary>
    /// Собирает адрес страницы очереди.
    /// </summary>
    /// <remarks>
    /// Курсор добавляется только для следующей страницы: отсутствие параметра — первая
    /// страница, а пустая строка была бы невалидным курсором. Значение экранируется целиком:
    /// курсор непрозрачен и может содержать символы, недопустимые в адресе.
    /// </remarks>
    private static string BuildRequestsPath(
        AdminSupportFilter filter,
        string? cursor,
        int pageSize)
    {
        var path = string.Concat(
            ApiRoutes.Path("admin/support/requests?status="),
            StatusValue(filter),
            "&pageSize=",
            pageSize.ToString(CultureInfo.InvariantCulture));

        return string.IsNullOrWhiteSpace(cursor)
            ? path
            : string.Concat(path, "&cursor=", Uri.EscapeDataString(cursor));
    }

    /// <summary>
    /// Переводит фильтр экрана в значение параметра <c>status</c>.
    /// </summary>
    private static string StatusValue(AdminSupportFilter filter) => filter switch
    {
        AdminSupportFilter.Waiting => "waiting",
        AdminSupportFilter.Closed => "closed",
        AdminSupportFilter.All => "all",
        _ => "awaiting",
    };

    /// <summary>
    /// Собирает адрес обращения.
    /// </summary>
    private static string BuildRequestPath(Guid requestId) => string.Concat(
        ApiRoutes.Path("admin/support/requests/"),
        requestId.ToString("D", CultureInfo.InvariantCulture));

    /// <summary>
    /// Собирает адрес действия над обращением.
    /// </summary>
    private static string BuildRequestActionPath(Guid requestId, string action) =>
        string.Concat(BuildRequestPath(requestId), "/", action);
}
