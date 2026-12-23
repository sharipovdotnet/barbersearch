using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Sync;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.Sync;

/// <summary>
/// Общий сценарий delta-запроса: владелец из <c>ICurrentUser</c>, проверка лимита,
/// разбор курсора, чтение страницы <c>limit + 1</c> и сборка ответа.
/// </summary>
internal static class SyncQueryRunner
{
    public static async Task<Result<SyncPageResponse<T>, Failure>> RunAsync<T>(
        ICurrentUser currentUser,
        SyncOptions options,
        TimeProvider timeProvider,
        string resource,
        string? rawCursor,
        int? limit,
        Func<Guid, SyncCursor?, int, CancellationToken, Task<SyncPage<T>>> read,
        CancellationToken cancellationToken) where T : class
    {
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(read);

        var userIdResult = currentUser.RequireUserId();
        if (userIdResult.IsFailure)
        {
            return userIdResult.Error;
        }

        if (SyncPaging.ValidateLimit(limit, out var effectiveLimit) is { } limitError)
        {
            return limitError;
        }

        var cursorResult = SyncQuerySupport.DecodeCursor(
            rawCursor,
            options.CurrentEpoch,
            userIdResult.Value,
            resource);
        if (cursorResult.IsFailure)
        {
            return cursorResult.Error;
        }

        // Tombstone живут только retention-окно: более старый курсор мог бы пропустить
        // уже удалённые tombstone и «воскресить» строку на клиенте. Такой курсор — не
        // ошибка данных, а принудительный сброс на полную синхронизацию. Пустой курсор
        // (полная выдача без tombstone) сюда не доходит.
        if (cursorResult.Value is { } cursor
            && cursor.At < timeProvider.GetUtcNow()
                - TimeSpan.FromDays(options.TombstoneRetentionDays))
        {
            return new Failure(Error.Conflict(
                ApiErrorCodes.Sync.CursorReset,
                "The sync cursor is older than the tombstone retention window."));
        }

        var page = await read(
            userIdResult.Value,
            cursorResult.Value,
            effectiveLimit + 1,
            cancellationToken);

        return SyncPageBuilder.Build(
            page,
            effectiveLimit,
            options.CurrentEpoch,
            userIdResult.Value,
            resource);
    }
}
