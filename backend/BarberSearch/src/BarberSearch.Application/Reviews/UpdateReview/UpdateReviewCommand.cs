using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.Reviews.UpdateReview;

/// <summary>
/// Команда правки отзыва.
/// </summary>
/// <param name="ReviewId">Идентификатор отзыва.</param>
/// <param name="Rating">Новая оценка.</param>
/// <param name="Text">Новый текст либо <c>null</c>.</param>
/// <param name="ExpectedUpdatedAt">
/// Ожидаемая версия, которую видел пользователь; <c>null</c> — прежнее безусловное поведение
/// для веба и старых сборок.
/// </param>
public record UpdateReviewCommand(
    Guid ReviewId,
    int Rating,
    string? Text,
    DateTimeOffset? ExpectedUpdatedAt = null) : ICommand;
