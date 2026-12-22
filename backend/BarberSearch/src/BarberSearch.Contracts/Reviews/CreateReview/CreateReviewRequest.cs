namespace BarberSearch.Contracts.Reviews.CreateReview;

/// <summary>
/// Данные запроса на создание отзыва.
/// </summary>
/// <remarks>
/// Ни барбер, ни автор в запросе не передаются: барбер выводится из брони
/// <see cref="BookingId"/>, а автор — из токена. Поэтому привязать отзыв не к тому барберу
/// или оставить его от чужого имени невозможно.
/// </remarks>
/// <param name="BookingId">Идентификатор завершённой брони.</param>
/// <param name="Rating">Оценка от 1 до 5.</param>
/// <param name="Text">Текст отзыва; <c>null</c> — без текста.</param>
/// <param name="IdempotencyKey">
/// Ключ идемпотентности создания отзыва; пусто/пробелы — как отсутствие, 1..128 символов.
/// Повтор с тем же ключом и тем же телом возвращает существующий отзыв.
/// </param>
public record CreateReviewRequest(
    Guid BookingId,
    int Rating,
    string? Text,
    string? IdempotencyKey = null);
