using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.Sync;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.Me;

namespace BarberSearch.Mobile.Core.Api.Sync;

/// <summary>
/// HTTP-клиент delta-эндпоинтов: пять пользовательских ресурсов, только чтение.
/// </summary>
/// <remarks>
/// Владелец определяется сервером по токену, поэтому <c>userId</c> в запросах нет. Курсор
/// непрозрачен для клиента и передаётся обратно без разбора; его отсутствие означает полную
/// синхронизацию. Ответы типизированы контрактами бэкенда, чтобы расхождение полей ломало
/// сборку, а не разбор в рантайме.
/// </remarks>
public interface ISyncApi
{
    /// <summary>
    /// Читает страницу броней текущего пользователя.
    /// </summary>
    /// <param name="cursor">Курсор следующей страницы либо <c>null</c> для полной выдачи.</param>
    /// <param name="limit">Размер страницы; движок просит 100.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Страница изменений броней.</returns>
    Task<SyncPageResponse<BookingResponse>> GetBookingsAsync(
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает страницу избранных мастеров текущего пользователя.
    /// </summary>
    /// <param name="cursor">Курсор следующей страницы либо <c>null</c> для полной выдачи.</param>
    /// <param name="limit">Размер страницы; движок просит 100.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Страница изменений избранного, включая tombstone'ы.</returns>
    Task<SyncPageResponse<FavoriteBarberResponse>> GetFavoritesAsync(
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает страницу собственных отзывов текущего пользователя.
    /// </summary>
    /// <param name="cursor">Курсор следующей страницы либо <c>null</c> для полной выдачи.</param>
    /// <param name="limit">Размер страницы; движок просит 100.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Страница изменений отзывов, включая tombstone'ы.</returns>
    Task<SyncPageResponse<MyReviewResponse>> GetReviewsAsync(
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает страницу профиля текущего пользователя (не более одной строки).
    /// </summary>
    /// <param name="cursor">Курсор следующей страницы либо <c>null</c> для полной выдачи.</param>
    /// <param name="limit">Размер страницы; движок просит 100.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Страница изменений профиля.</returns>
    Task<SyncPageResponse<MyProfileResponse>> GetProfileAsync(
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает страницу обращений поддержки текущего пользователя с лентой сообщений.
    /// </summary>
    /// <param name="cursor">Курсор следующей страницы либо <c>null</c> для полной выдачи.</param>
    /// <param name="limit">Размер страницы; движок просит 100.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Страница изменений обращений поддержки.</returns>
    Task<SyncPageResponse<SupportRequestDetailResponse>> GetSupportAsync(
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default);
}
