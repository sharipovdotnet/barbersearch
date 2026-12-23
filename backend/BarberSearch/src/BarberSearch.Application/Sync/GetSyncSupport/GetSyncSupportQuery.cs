using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.Sync;

namespace BarberSearch.Application.Sync.GetSyncSupport;

/// <summary>
/// Delta-запрос обращений пользователя в поддержку с полной лентой сообщений.
/// </summary>
/// <param name="Cursor">Курсор продолжения; <c>null</c> или пустая строка — полная синхронизация.</param>
/// <param name="Limit">Размер страницы; <c>null</c> — 100, допустимо 1..200.</param>
public sealed record GetSyncSupportQuery(string? Cursor, int? Limit)
    : IQuery<SyncPageResponse<SupportRequestDetailResponse>>;
