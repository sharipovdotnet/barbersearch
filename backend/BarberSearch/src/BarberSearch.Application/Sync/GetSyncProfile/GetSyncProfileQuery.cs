using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.Sync;
using BarberSearch.Contracts.Users.Me;

namespace BarberSearch.Application.Sync.GetSyncProfile;

/// <summary>
/// Delta-запрос профиля текущего пользователя: не больше одной строки, tombstone нет.
/// </summary>
/// <param name="Cursor">Курсор продолжения; <c>null</c> или пустая строка — полная синхронизация.</param>
/// <param name="Limit">Размер страницы; <c>null</c> — 100, допустимо 1..200.</param>
public sealed record GetSyncProfileQuery(string? Cursor, int? Limit)
    : IQuery<SyncPageResponse<MyProfileResponse>>;
