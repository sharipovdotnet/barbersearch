namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Качество профиля: рейтинг, число отзывов, новые отзывы периода и ждущие проверки.
/// </summary>
/// <remarks>
/// <para>
/// <c>rating</c> и <c>reviewsCount</c> — снимки профиля на момент расчёта, а не пересчёт
/// за период; <c>rating</c> округлён до двух знаков и равен <c>null</c>, пока отзывов нет.
/// </para>
/// <para>
/// <c>newReviews</c> — отзывы, созданные в периоде, любого статуса публикации.
/// <c>pendingReviews</c> — снимок: все отзывы мастера, ещё не опубликованные, без
/// ограничения периодом. Это снимки профиля, поэтому при <c>salonId</c> они не сужаются
/// по салону.
/// </para>
/// </remarks>
/// <param name="Rating">Средняя оценка профиля от <c>0</c> до <c>5</c> или <c>null</c>, если отзывов нет.</param>
/// <param name="ReviewsCount">Общее число отзывов профиля на момент расчёта.</param>
/// <param name="NewReviews">Отзывы, созданные в периоде, любого статуса.</param>
/// <param name="PendingReviews">Отзывы профиля, ждущие публикации; снимок.</param>
public sealed record BarberStatisticsQualityResponse(
    decimal? Rating,
    int ReviewsCount,
    int NewReviews,
    int PendingReviews);
