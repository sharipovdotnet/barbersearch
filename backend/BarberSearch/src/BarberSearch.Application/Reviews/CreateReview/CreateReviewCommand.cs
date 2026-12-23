using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.Reviews.CreateReview;

/// <summary>
/// Команда создания отзыва.
/// </summary>
/// <remarks>
/// Барбер и клиент в команде не передаются: барбер выводится из брони, а автор отзыва —
/// из токена (<c>ICurrentUser</c>), поэтому привязать отзыв не к тому барберу или оставить
/// его от чужого имени невозможно.
/// </remarks>
/// <param name="BookingId">Идентификатор завершённой брони.</param>
/// <param name="Rating">Оценка от 1 до 5.</param>
/// <param name="Text">Текст отзыва; <c>null</c> — без текста.</param>
/// <param name="IdempotencyKey">
/// Необязательный ключ идемпотентности создания; <c>null</c> — без ключа.
/// </param>
public record CreateReviewCommand(
    Guid BookingId,
    int Rating,
    string? Text,
    string? IdempotencyKey = null) : ICommand;
