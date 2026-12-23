using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Sync;

namespace BarberSearch.Application.Sync.GetSyncBookings;

/// <summary>
/// Delta-запрос броней текущего пользователя: все статусы, без tombstone.
/// </summary>
/// <param name="Cursor">Курсор продолжения; <c>null</c> или пустая строка — полная синхронизация.</param>
/// <param name="Limit">Размер страницы; <c>null</c> — 100, допустимо 1..200.</param>
public sealed record GetSyncBookingsQuery(string? Cursor, int? Limit)
    : IQuery<SyncPageResponse<BookingResponse>>;
