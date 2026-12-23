using System.Diagnostics.CodeAnalysis;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Reviews.UpdateReview;

namespace BarberSearch.Mobile.Core.Api.Reviews;

/// <summary>
/// Отзывы клиента: создание, список своих отзывов, правка и удаление.
/// </summary>
/// <remarks>
/// Ходит через клиент с <c>AuthenticatedHttpHandler</c>: автора сервер берёт из токена, а
/// мастера — из брони, поэтому в запросе их нет. Отзыв создаётся скрытым и уходит на
/// модерацию: рейтинг мастера меняется только после публикации.
/// </remarks>
public interface IReviewsApi
{
    /// <summary>
    /// Создаёт отзыв о визите.
    /// </summary>
    /// <remarks>
    /// Один отзыв на бронь: повтор сервер отвергает <c>409 review.add.uniqueViolation</c>.
    /// Пустой комментарий отправляется как <c>null</c>, а не пустой строкой.
    /// </remarks>
    /// <param name="bookingId">Бронь, к которой относится отзыв.</param>
    /// <param name="rating">Оценка от 1 до 5.</param>
    /// <param name="text">Комментарий не длиннее 2000 символов либо <c>null</c>.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <param name="idempotencyKey">
    /// Ключ идемпотентности создания либо <c>null</c>; при повторе с тем же ключом и телом
    /// сервер возвращает существующий отзыв (<c>200</c>) вместо второго.
    /// </param>
    /// <returns>Идентификатор созданного отзыва.</returns>
    /// <exception cref="BarberSearchApiException">Визит не завершён, отзыв уже есть или API ответил ошибкой.</exception>
    [SuppressMessage(
        "Design",
        "CA1068",
        Justification = "Ключ идемпотентности идёт после токена отмены, чтобы сохранить прежние позиционные вызовы; именованный аргумент outbox.")]
    Task<Guid> CreateReviewAsync(
        Guid bookingId,
        int rating,
        string? text,
        CancellationToken cancellationToken = default,
        string? idempotencyKey = null);

    /// <summary>
    /// Читает страницу собственных отзывов автора.
    /// </summary>
    /// <remarks>
    /// <para>
    /// В строке есть всё для списка — оценка, текст, статус, мастер и визит: догружать
    /// карточку мастера или бронь не нужно, поэтому экран обходится одним запросом.
    /// </para>
    /// <para>
    /// Курсор непрозрачен: он возвращается на сервер как есть и не разбирается. Пустой
    /// курсор в адрес не попадает — так первая страница запрашивается без него.
    /// </para>
    /// </remarks>
    /// <param name="cursor">Курсор следующей страницы либо <c>null</c> для первой.</param>
    /// <param name="pageSize">Размер страницы, 1..100.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Страница отзывов и курсор следующей либо <c>null</c>.</returns>
    Task<PagedResponse<MyReviewResponse>> GetMyReviewsAsync(
        string? cursor,
        int pageSize,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Меняет оценку и текст отзыва.
    /// </summary>
    /// <remarks>
    /// Правило «правка текста снимает с публикации» клиент не повторяет: статус берётся из
    /// ответа (<c>isPublished</c>), иначе строка «Опубликован» врала бы до перезагрузки.
    /// </remarks>
    /// <param name="reviewId">Отзыв; сервер отклонит чужой идентификатор.</param>
    /// <param name="rating">Оценка от 1 до 5.</param>
    /// <param name="text">Комментарий либо <c>null</c>, чтобы стереть его.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <param name="expectedUpdatedAt">
    /// Версия, которую пользователь видел перед правкой, либо <c>null</c> для прежнего
    /// безусловного поведения. При расхождении сервер отвечает <c>409</c> с расширением
    /// <c>current</c>, а при уже применённых данных — успехом без новой записи.
    /// </param>
    /// <returns>Новый статус публикации и время правки.</returns>
    [SuppressMessage(
        "Design",
        "CA1068",
        Justification = "Ожидаемая версия идёт после токена отмены, чтобы сохранить прежние позиционные вызовы; именованный аргумент outbox.")]
    Task<UpdateReviewResponse> UpdateReviewAsync(
        Guid reviewId,
        int rating,
        string? text,
        CancellationToken cancellationToken = default,
        DateTimeOffset? expectedUpdatedAt = null);

    /// <summary>
    /// Удаляет отзыв автора.
    /// </summary>
    /// <remarks>
    /// Ответ <c>204</c> несёт только успех; <c>404</c> означает, что отзыв уже удалён
    /// (в том числе другим устройством), и для списка это тот же результат.
    /// Ожидаемая версия уходит query-параметром <c>expectedUpdatedAt</c>, а не телом:
    /// тело у <c>DELETE</c> могут срезать прокси. <c>null</c> не добавляет параметр вовсе,
    /// поэтому прежние вызовы шлют тот же адрес.
    /// </remarks>
    /// <param name="reviewId">Удаляемый отзыв.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <param name="expectedUpdatedAt">
    /// Версия, которую пользователь видел перед удалением, либо <c>null</c> для прежнего
    /// безусловного поведения. Расхождение — <c>409 review.delete.concurrencyConflict</c>
    /// с расширением <c>current</c>.
    /// </param>
    [SuppressMessage(
        "Design",
        "CA1068",
        Justification = "Ожидаемая версия идёт после токена отмены, чтобы сохранить прежние позиционные вызовы; именованный аргумент outbox.")]
    Task DeleteReviewAsync(
        Guid reviewId,
        CancellationToken cancellationToken = default,
        DateTimeOffset? expectedUpdatedAt = null);
}
