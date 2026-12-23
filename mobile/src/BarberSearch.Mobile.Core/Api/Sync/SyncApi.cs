using System.Globalization;
using System.Net.Http.Json;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.Sync;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.Me;

namespace BarberSearch.Mobile.Core.Api.Sync;

/// <summary>
/// HTTP-клиент delta-эндпоинтов поверх <see cref="HttpClient"/> с авторизационным обработчиком.
/// </summary>
/// <remarks>
/// <para>
/// Пути строятся только через <see cref="ApiRoutes.Path"/>, чтобы версия API оставалась в одном
/// месте. Курсор непрозрачен и может содержать символы, недопустимые в адресе, поэтому он
/// кодируется целиком; пустая строка не передаётся вовсе, иначе сервер счёл бы её невалидным
/// курсором вместо полной синхронизации.
/// </para>
/// <para>
/// Ошибки разбираются общим механизмом <see cref="BarberSearchApiException"/>: расширение
/// <c>current</c> у <c>409</c> этому клиенту не нужно, и его отсутствие не меняет поведение.
/// </para>
/// </remarks>
public sealed class SyncApi : ISyncApi
{
    private readonly HttpClient _httpClient;

    /// <summary>
    /// Создаёт клиент поверх настроенного <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="httpClient">Клиент с заданным <see cref="HttpClient.BaseAddress"/>.</param>
    public SyncApi(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _httpClient = httpClient;
    }

    /// <inheritdoc />
    public Task<SyncPageResponse<BookingResponse>> GetBookingsAsync(
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default) =>
        GetPageAsync<BookingResponse>("sync/bookings", cursor, limit, cancellationToken);

    /// <inheritdoc />
    public Task<SyncPageResponse<FavoriteBarberResponse>> GetFavoritesAsync(
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default) =>
        GetPageAsync<FavoriteBarberResponse>("sync/favorites", cursor, limit, cancellationToken);

    /// <inheritdoc />
    public Task<SyncPageResponse<MyReviewResponse>> GetReviewsAsync(
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default) =>
        GetPageAsync<MyReviewResponse>("sync/reviews", cursor, limit, cancellationToken);

    /// <inheritdoc />
    public Task<SyncPageResponse<MyProfileResponse>> GetProfileAsync(
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default) =>
        GetPageAsync<MyProfileResponse>("sync/profile", cursor, limit, cancellationToken);

    /// <inheritdoc />
    public Task<SyncPageResponse<SupportRequestDetailResponse>> GetSupportAsync(
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default) =>
        GetPageAsync<SupportRequestDetailResponse>("sync/support", cursor, limit, cancellationToken);

    /// <summary>
    /// Запрашивает страницу ресурса и разбирает её общими настройками JSON.
    /// </summary>
    /// <remarks>
    /// Один помощник на пять методов: маршрут отличается суффиксом, а поведение курсора,
    /// ошибок и разбора ответа обязано совпадать. Пустой ответ — нарушение контракта, а не
    /// пустая страница: такую ошибку движок увидит как невалидное тело.
    /// </remarks>
    private async Task<SyncPageResponse<T>> GetPageAsync<T>(
        string route,
        string? cursor,
        int limit,
        CancellationToken cancellationToken)
        where T : class
    {
        using var response = await _httpClient
            .GetAsync(BuildPath(route, cursor, limit), cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw await BarberSearchApiException
                .FromResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }

        var page = await response.Content
            .ReadFromJsonAsync<SyncPageResponse<T>>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        return page ?? throw new InvalidOperationException("The API returned an empty sync page response.");
    }

    /// <summary>
    /// Собирает адрес страницы: обязательный <c>limit</c> и необязательный курсор.
    /// </summary>
    /// <remarks>
    /// Курсор кодируется один раз и только при непустом значении: <c>Uri.EscapeDataString</c>
    /// не должен применяться к уже собранному адресу, иначе экранирование задвоится.
    /// </remarks>
    private static string BuildPath(string route, string? cursor, int limit)
    {
        var path = string.Concat(
            ApiRoutes.Path(route),
            "?limit=",
            limit.ToString(CultureInfo.InvariantCulture));

        return string.IsNullOrWhiteSpace(cursor)
            ? path
            : string.Concat(path, "&cursor=", Uri.EscapeDataString(cursor));
    }
}
