using System.Globalization;
using System.Net.Http.Json;
using BarberSearch.Contracts.Users.Favorites;

namespace BarberSearch.Mobile.Core.Api.Favorites;

/// <summary>
/// HTTP-клиент избранного: один список и две записи без тела.
/// </summary>
/// <remarks>
/// <para>
/// Адреса повторяют контроллер пользователей: чтение — <c>api/v1/users/me/favorites</c> без
/// параметров, записи — <c>api/v1/users/{userId}/favorites/{barberProfileId}</c>. Тело записей
/// не собирается: сервер берёт всё из маршрута и токена.
/// </para>
/// <para>
/// <c>204</c> тело не читает: успех — это отсутствие ошибки. Ответ чтения разбирается по
/// контракту бэкенда (<see cref="MyFavoritesResponse"/>), поэтому расхождение полей ломает
/// сборку, а не экран.
/// </para>
/// </remarks>
public sealed class FavoritesApi : IFavoritesApi
{
    private readonly HttpClient _httpClient;

    /// <summary>
    /// Создаёт клиент поверх настроенного <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="httpClient">Клиент с заданным <see cref="HttpClient.BaseAddress"/>.</param>
    public FavoritesApi(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _httpClient = httpClient;
    }

    /// <inheritdoc />
    public async Task<MyFavoritesResponse> GetFavoritesAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .GetAsync(ApiRoutes.Path("users/me/favorites"), cancellationToken)
            .ConfigureAwait(false);

        await ThrowIfFailedAsync(response, cancellationToken).ConfigureAwait(false);

        var favorites = await response.Content
            .ReadFromJsonAsync<MyFavoritesResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        return favorites ?? throw new InvalidOperationException(
            "The API returned an empty favourites response.");
    }

    /// <inheritdoc />
    public async Task AddFavoriteAsync(
        Guid userId,
        Guid barberProfileId,
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .PostAsync(BuildFavoritePath(userId, barberProfileId), content: null, cancellationToken)
            .ConfigureAwait(false);

        await ThrowIfFailedAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task RemoveFavoriteAsync(
        Guid userId,
        Guid barberProfileId,
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .DeleteAsync(BuildFavoritePath(userId, barberProfileId), cancellationToken)
            .ConfigureAwait(false);

        await ThrowIfFailedAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Собирает адрес пары «пользователь — профиль мастера».
    /// </summary>
    /// <remarks>
    /// Идентификаторы форматируются инвариантно: адрес не должен зависеть от культуры
    /// телефона. Пустые значения отсекаются на входе — сервер ответил бы <c>404</c>,
    /// а это выглядело бы как «мастер не найден» вместо ошибки клиента.
    /// </remarks>
    private static string BuildFavoritePath(Guid userId, Guid barberProfileId)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("The user identifier must not be empty.", nameof(userId));
        }

        if (barberProfileId == Guid.Empty)
        {
            throw new ArgumentException(
                "The barber profile identifier must not be empty.",
                nameof(barberProfileId));
        }

        return string.Concat(
            ApiRoutes.Path("users/"),
            userId.ToString("D", CultureInfo.InvariantCulture),
            "/favorites/",
            barberProfileId.ToString("D", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Бросает разобранную ошибку, если ответ неуспешный.
    /// </summary>
    /// <remarks>
    /// Общая проверка для трёх запросов: <c>204</c> не читается, а тело ошибки разбирается
    /// только в исключении, поэтому коды <c>user.addFavorite.duplicate</c> и
    /// <c>user.removeFavorite.notFound</c> доходят до экрана.
    /// </remarks>
    private static async Task ThrowIfFailedAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        throw await BarberSearchApiException
            .FromResponseAsync(response, cancellationToken)
            .ConfigureAwait(false);
    }
}
