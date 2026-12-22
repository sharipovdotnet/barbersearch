using BarberSearch.Application.Common;
using BarberSearch.Contracts.Reviews.Admin;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Reviews.GetReviews;
using BarberSearch.Domain.Reviews;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.Reviews;

/// <summary>
/// Доступ к агрегату <see cref="Review"/>: чтение и запись.
/// </summary>
public interface IReviewRepository
{
    /// <summary>
    /// Отзыв по идентификатору. Сущность отслеживается контекстом.
    /// </summary>
    Task<Result<Review, Failure>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Отзыв конкретной брони. У брони не больше одного отзыва (уникальный индекс в БД).
    /// </summary>
    Task<Result<Review, Failure>> GetByBookingIdAsync(Guid bookingId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Отзыв по ключу идемпотентности в рамках автора; <c>404 review.notFound</c>, если
    /// отзыва с таким ключом у пользователя нет.
    /// </summary>
    /// <remarks>
    /// Ключ скоупится владельцем: чужой отзыв по ключу не читается. Поиск идёт без
    /// отслеживания — обработчику нужны только идентификатор и тело для сверки повтора.
    /// </remarks>
    /// <param name="userId">Автор отзыва.</param>
    /// <param name="idempotencyKey">Нормализованный ключ идемпотентности.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<Review, Failure>> GetByIdempotencyKeyAsync(
        Guid userId,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница отзывов барбера, свежие сверху. Читается без отслеживания.
    /// </summary>
    /// <remarks>
    /// Глубина offset-выдачи ограничена: <c>page * pageSize</c> не может превышать 10 000,
    /// иначе <c>400</c> с кодом <c>review.paging.depth</c>. Проверка глубины выполняется после
    /// проверки параметров, поэтому при недопустимых <c>page</c>/<c>pageSize</c> клиент получает
    /// прежние <c>review.paging.page</c> / <c>review.paging.pageSize</c>.
    /// </remarks>
    /// <param name="onlyPublished">
    /// <c>true</c> — только опубликованные (карточка барбера для клиентов),
    /// <c>false</c> — включая скрытые (модерация).
    /// </param>
    Task<Result<IReadOnlyList<Review>, Failure>> GetByBarberProfileIdAsync(
        Guid barberProfileId,
        int page,
        int pageSize,
        bool onlyPublished = true,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница опубликованных отзывов барбера в порядке <c>created_at DESC, id</c>.
    /// </summary>
    /// <remarks>
    /// Скрытые отзывы в выдачу не попадают. Keyset-условие берётся из
    /// <paramref name="cursor"/>; <paramref name="limit"/> — это pageSize + 1.
    /// Читается без отслеживания и проецируется сразу в <see cref="ReviewResponse"/>,
    /// без навигаций на бронь и пользователя.
    /// </remarks>
    /// <param name="barberProfileId">Идентификатор профиля барбера.</param>
    /// <param name="cursor">Позиция продолжения или <c>null</c> для первой страницы.</param>
    /// <param name="limit">Сколько строк прочитать.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<ReviewResponse>, Failure>> GetPublishedPageAsync(
        Guid barberProfileId,
        ReviewCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Очередь модерации — страница скрытых отзывов всех барберов в порядке
    /// <c>updated_at ASC, id</c> (FIFO: дольше всех ждущие сверху).
    /// </summary>
    /// <remarks>
    /// В выдачу попадают только <c>is_published = false</c>, независимо от барбера: администратор
    /// видит всё, что ждёт решения. Ключ порядка — момент входа в очередь, а не создания:
    /// правка текста опубликованного отзыва возвращает строку в конец, а не в начало, где
    /// она «ждала» бы с даты создания. Порядок обслуживает частичный индекс
    /// <c>ix_reviews_moderation_updated_at_id</c>. Keyset-условие берётся из
    /// <paramref name="cursor"/>; <paramref name="limit"/> — это pageSize + 1.
    /// <paramref name="limit"/> &lt;= 0 — <c>400</c> с кодом <c>review.page.limit</c>, как у
    /// <see cref="GetPublishedPageAsync"/>. Читается без отслеживания и проецируется сразу
    /// в <see cref="ReviewResponse"/>.
    /// </remarks>
    /// <param name="cursor">Позиция продолжения или <c>null</c> для первой страницы.</param>
    /// <param name="limit">Сколько строк прочитать.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<ReviewResponse>, Failure>> GetModerationPageAsync(
        ModerationCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница «мои отзывы» — отзывы одного автора в любом статусе, свежие сверху.
    /// </summary>
    /// <remarks>
    /// Фильтр по автору, а не по барберу: кабинет показывает только собственные отзывы,
    /// поэтому и скрытые, и опубликованные строки попадают в одну выдачу. Порядок
    /// <c>created_at DESC, id</c> обслуживает индекс <c>ix_reviews_user_id_created_at_id</c>.
    /// Keyset-условие берётся из <paramref name="cursor"/>; <paramref name="limit"/> — это
    /// pageSize + 1, поэтому <c>limit &lt;= 0</c> — <c>400 review.page.limit</c>.
    /// </remarks>
    /// <param name="userId">Автор отзыва — текущий пользователь.</param>
    /// <param name="cursor">Позиция продолжения или <c>null</c> для первой страницы.</param>
    /// <param name="limit">Сколько строк прочитать.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<MyReviewResponse>, Failure>> GetMyPageAsync(
        Guid userId,
        ReviewCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Очередь модерации для админского экрана: скрытые отзывы в порядке
    /// <c>updated_at ASC, id</c>.
    /// </summary>
    /// <remarks>
    /// Отдельная проекция от публичного <see cref="ReviewResponse"/>: в ответ входят имя барбера,
    /// клиент и контекст визита. Данные доступны только администратору. Ключ порядка — момент
    /// входа в очередь, поэтому правка опубликованного отзыва встаёт в конец; курсор хранит
    /// пару <c>(updated_at, id)</c>. <paramref name="limit"/> — это pageSize + 1, поэтому
    /// <c>limit &lt;= 0</c> — <c>400 review.page.limit</c>.
    /// </remarks>
    /// <param name="cursor">Позиция продолжения или <c>null</c> для первой страницы.</param>
    /// <param name="limit">Сколько строк прочитать.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<AdminReviewResponse>, Failure>> GetAdminModerationPageAsync(
        ModerationCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Опубликованные отзывы для админского экрана: свежие сверху
    /// (<c>created_at DESC, id</c>).
    /// </summary>
    /// <remarks>
    /// Та же проекция, что у очереди модерации, но другой статус и порядок. Курсор хранит
    /// пару <c>(created_at, id)</c>. <paramref name="limit"/> — это pageSize + 1, поэтому
    /// <c>limit &lt;= 0</c> — <c>400 review.page.limit</c>.
    /// </remarks>
    /// <param name="cursor">Позиция продолжения или <c>null</c> для первой страницы.</param>
    /// <param name="limit">Сколько строк прочитать.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<AdminReviewResponse>, Failure>> GetAdminPublishedPageAsync(
        ReviewCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сколько отзывов ждёт публикации — ровно вкладка «На модерации» (<c>is_published = false</c>).
    /// </summary>
    /// <remarks>
    /// Предикат совпадает с фильтром раздела: в очередь попадают и новые отзывы, и скрытые
    /// администратором — в домене это один флаг, <c>Hide()</c> возвращает отзыв в ту же очередь.
    /// Счётчик не делает join'ов: он отвечает «сколько строк ждёт решения», а контекст визита
    /// нужен только странице очереди. Строка с оборванной ссылкой (сегодня это невозможно)
    /// была бы посчитана, но не показана в списке — то же ограничение внутренних join'ов,
    /// что у админских броней.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<int, Failure>> CountPendingAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Один отзыв любого статуса для админской карточки.
    /// </summary>
    /// <param name="id">Идентификатор отзыва.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<AdminReviewResponse, Failure>> GetAdminByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сводка по опубликованным отзывам барбера — данные для пересчёта
    /// <c>BarberProfile.Rating</c> / <c>ReviewsCount</c> (AGENT.md §12.2).
    /// </summary>
    /// <remarks>
    /// Реализация читает количество и среднее одним агрегирующим SQL-запросом
    /// (R-19): сводка запрашивается под <c>SELECT … FOR UPDATE</c> на профиле,
    /// поэтому лишний round-trip удлинял бы блокировку. Нет опубликованных отзывов —
    /// <see cref="ReviewRatingSummary.AverageRating"/> = <c>null</c>,
    /// <see cref="ReviewRatingSummary.Count"/> = 0.
    /// </remarks>
    Task<Result<ReviewRatingSummary, Failure>> GetRatingSummaryAsync(
        Guid barberProfileId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Добавляет отзыв. Второй отзыв на ту же бронь — <c>Error.Conflict</c>.
    /// </summary>
    Task<UnitResult<Failure>> AddAsync(Review review, CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет изменения отзыва (правка, публикация, скрытие).
    /// </summary>
    Task<UnitResult<Failure>> UpdateAsync(Review review, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет отзыв. Нужно, чтобы клиент мог удалить отзыв и написать новый:
    /// уникальный индекс по брони иначе этого не позволит.
    /// </summary>
    Task<UnitResult<Failure>> DeleteAsync(Review review, CancellationToken cancellationToken = default);
}
