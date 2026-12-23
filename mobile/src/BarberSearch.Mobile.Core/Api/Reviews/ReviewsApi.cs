using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Json;
using System.Text.Json;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Reviews.CreateReview;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Reviews.UpdateReview;

namespace BarberSearch.Mobile.Core.Api.Reviews;

/// <summary>
/// HTTP-клиент отзывов: создание, «мои отзывы», правка и удаление.
/// </summary>
/// <remarks>
/// Тело собирается из контрактов бэкенда, чтобы расхождение ломало сборку, а не отправку.
/// Ответ <c>201</c> несёт только идентификатор: остальные поля отзыва экрану не нужны, он
/// закрывается сразу после успеха. <c>204</c> у удаления тело не читает — успех это статус.
/// </remarks>
public sealed class ReviewsApi : IReviewsApi
{
    private readonly HttpClient _httpClient;

    /// <summary>
    /// Создаёт клиент поверх настроенного <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="httpClient">Клиент с заданным <see cref="HttpClient.BaseAddress"/>.</param>
    public ReviewsApi(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _httpClient = httpClient;
    }

    /// <inheritdoc />
    [SuppressMessage(
        "Design",
        "CA1068",
        Justification = "Ключ идемпотентности идёт после токена отмены, чтобы сохранить прежние позиционные вызовы; именованный аргумент outbox.")]
    public async Task<Guid> CreateReviewAsync(
        Guid bookingId,
        int rating,
        string? text,
        CancellationToken cancellationToken = default,
        string? idempotencyKey = null)
    {
        var request = new CreateReviewRequest(bookingId, rating, text, idempotencyKey);

        using var response = await _httpClient
            .PostAsJsonAsync(ApiRoutes.Path("reviews"), request, ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw await BarberSearchApiException
                .FromResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }

        var created = await response.Content
            .ReadFromJsonAsync<CreatedResourceResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        // Идентификатор генерирует домен: пустой Guid означает нарушение контракта сервером.
        return created is null || created.Id == Guid.Empty
            ? throw new InvalidOperationException("The API returned an empty review response.")
            : created.Id;
    }

    /// <inheritdoc />
    public async Task<PagedResponse<MyReviewResponse>> GetMyReviewsAsync(
        string? cursor,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .GetAsync(BuildMyReviewsPath(cursor, pageSize), cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw await BarberSearchApiException
                .FromResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }

        var page = await response.Content
            .ReadFromJsonAsync<PagedResponse<MyReviewResponse>>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        return page ?? throw new InvalidOperationException("The API returned an empty reviews response.");
    }

    /// <inheritdoc />
    [SuppressMessage(
        "Design",
        "CA1068",
        Justification = "Ожидаемая версия идёт после токена отмены, чтобы сохранить прежние позиционные вызовы; именованный аргумент outbox.")]
    public async Task<UpdateReviewResponse> UpdateReviewAsync(
        Guid reviewId,
        int rating,
        string? text,
        CancellationToken cancellationToken = default,
        DateTimeOffset? expectedUpdatedAt = null)
    {
        // Версия нормализуется в UTC: сравнение на сервере идёт по инстанту, а единый
        // пояс не даёт разным смещениям выглядеть разными версиями в логах и тестах.
        var request = new UpdateReviewRequest(rating, text, expectedUpdatedAt?.ToUniversalTime());

        using var content = CreateUpdateContent(request);

        using var response = await _httpClient
            .PutAsync(BuildReviewPath(reviewId), content, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw await BarberSearchApiException
                .FromResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }

        var updated = await response.Content
            .ReadFromJsonAsync<UpdateReviewResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        return updated ?? throw new InvalidOperationException("The API returned an empty review update response.");
    }

    /// <inheritdoc />
    [SuppressMessage(
        "Design",
        "CA1068",
        Justification = "Ожидаемая версия идёт после токена отмены, чтобы сохранить прежние позиционные вызовы; именованный аргумент outbox.")]
    public async Task DeleteReviewAsync(
        Guid reviewId,
        CancellationToken cancellationToken = default,
        DateTimeOffset? expectedUpdatedAt = null)
    {
        // Версия уходит query-параметром: тело у DELETE могут срезать прокси. Без версии
        // адрес не меняется вовсе — старые вызовы и серверы видят прежний запрос.
        var path = BuildDeleteReviewPath(reviewId, expectedUpdatedAt);

        using var response = await _httpClient
            .DeleteAsync(path, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw await BarberSearchApiException
                .FromResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Собирает адрес списка своих отзывов.
    /// </summary>
    /// <remarks>
    /// Пустой курсор не передаётся вовсе: сервер трактует отсутствие параметра как первую
    /// страницу, а пустая строка была бы невалидным курсором. Курсор кодируется целиком:
    /// он непрозрачен и может содержать символы, недопустимые в адресе.
    /// </remarks>
    private static string BuildMyReviewsPath(string? cursor, int pageSize)
    {
        var path = string.Concat(
            ApiRoutes.Path("reviews/mine?pageSize="),
            pageSize.ToString(CultureInfo.InvariantCulture));

        return string.IsNullOrWhiteSpace(cursor)
            ? path
            : string.Concat(path, "&cursor=", Uri.EscapeDataString(cursor));
    }

    /// <summary>
    /// Собирает адрес одного отзыва.
    /// </summary>
    private static string BuildReviewPath(Guid reviewId) => string.Concat(
        ApiRoutes.Path("reviews/"),
        reviewId.ToString("D", CultureInfo.InvariantCulture));

    /// <summary>
    /// Собирает адрес удаления отзыва.
    /// </summary>
    /// <remarks>
    /// <c>expectedUpdatedAt</c> нормализуется в UTC и пишется в ISO 8601, затем экранируется
    /// целиком: неэкранированный «+» в строке запроса превратился бы в пробел, и сервер
    /// получил бы другую версию. При <c>null</c> параметр не добавляется — адрес совпадает
    /// с прежним.
    /// </remarks>
    private static string BuildDeleteReviewPath(Guid reviewId, DateTimeOffset? expectedUpdatedAt) =>
        expectedUpdatedAt is { } version
            ? string.Concat(
                BuildReviewPath(reviewId),
                "?expectedUpdatedAt=",
                Uri.EscapeDataString(
                    version.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)))
            : BuildReviewPath(reviewId);

    /// <summary>
    /// Собирает тело правки отзыва.
    /// </summary>
    /// <remarks>
    /// Тело строится из контракта бэкенда, чтобы расхождение полей ломало сборку. Сериализатор
    /// пишет <c>null</c>-расширения явно, а этап 3 требует прежний JSON у вызовов без версии:
    /// поэтому отсутствующая <c>expectedUpdatedAt</c> удаляется из уже собранного тела.
    /// </remarks>
    private static JsonContent CreateUpdateContent(UpdateReviewRequest request)
    {
        var body = JsonSerializer.SerializeToNode(request, ApiJson.Options)?.AsObject()
            ?? throw new InvalidOperationException("The review update request could not be serialized.");

        if (request.ExpectedUpdatedAt is null)
        {
            body.Remove("expectedUpdatedAt");
        }

        return JsonContent.Create(body, options: ApiJson.Options);
    }
}
