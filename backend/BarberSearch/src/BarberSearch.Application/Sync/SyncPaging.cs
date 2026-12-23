using BarberSearch.Contracts.Common;
using Shared;

namespace BarberSearch.Application.Sync;

/// <summary>
/// Проверка лимита страницы delta: по умолчанию 100, допустимо 1..200.
/// </summary>
public static class SyncPaging
{
    /// <summary>
    /// Возвращает ошибку <c>400 sync.limit.invalid</c> либо <c>null</c> и фактический лимит.
    /// </summary>
    /// <param name="limit">Значение из query-параметра или <c>null</c>.</param>
    /// <param name="effective">Фактический размер страницы.</param>
    public static Failure? ValidateLimit(int? limit, out int effective)
    {
        effective = limit ?? SyncOptions.DEFAULT_PAGE_LIMIT;

        if (effective is < SyncOptions.MIN_PAGE_LIMIT or > SyncOptions.MAX_PAGE_LIMIT)
        {
            return new Failure(Error.Validation(
                ApiErrorCodes.Sync.LimitInvalid,
                $"Limit must be between {SyncOptions.MIN_PAGE_LIMIT} and {SyncOptions.MAX_PAGE_LIMIT}.",
                nameof(limit)));
        }

        return null;
    }
}
