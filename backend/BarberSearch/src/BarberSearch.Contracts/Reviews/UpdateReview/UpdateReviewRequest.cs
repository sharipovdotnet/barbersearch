namespace BarberSearch.Contracts.Reviews.UpdateReview;

/// <summary>
/// Данные запроса на правку отзыва.
/// </summary>
/// <remarks>
/// Автор и бронь не меняются: правка касается только оценки и текста.
/// <see cref="ExpectedUpdatedAt"/> — необязательная ожидаемая версия (момент последнего
/// изменения, который видел пользователь). <c>null</c> — прежнее безусловное поведение:
/// так работают веб-клиент и старые сборки.
/// </remarks>
public record UpdateReviewRequest(
    int Rating,
    string? Text,
    DateTimeOffset? ExpectedUpdatedAt = null);
