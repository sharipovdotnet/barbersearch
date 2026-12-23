using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Sync;

namespace BarberSearch.Application.Sync.GetSyncReviews;

/// <summary>
/// Delta-запрос своих отзывов текущего пользователя: любой статус и tombstone-удаления.
/// </summary>
/// <param name="Cursor">Курсор продолжения; <c>null</c> или пустая строка — полная синхронизация.</param>
/// <param name="Limit">Размер страницы; <c>null</c> — 100, допустимо 1..200.</param>
public sealed record GetSyncReviewsQuery(string? Cursor, int? Limit)
    : IQuery<SyncPageResponse<MyReviewResponse>>;
