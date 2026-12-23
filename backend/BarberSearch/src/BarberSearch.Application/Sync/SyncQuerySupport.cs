using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.Sync;

/// <summary>
/// Общая разборка необязательного курсора delta для обработчиков запросов.
/// </summary>
public static class SyncQuerySupport
{
    /// <summary>
    /// Пустая строка и <c>null</c> — полная синхронизация; непустая строка разбирается
    /// кодеком и проверяется на владельца, ресурс и эпоху.
    /// </summary>
    /// <param name="raw">Курсор из query-параметра.</param>
    /// <param name="epoch">Текущая эпоха синхронизации.</param>
    /// <param name="userId">Текущий пользователь.</param>
    /// <param name="resource">Запрошенный ресурс delta.</param>
    public static Result<SyncCursor?, Failure> DecodeCursor(
        string? raw,
        int epoch,
        Guid userId,
        string resource)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Result.Success<SyncCursor?, Failure>(null);
        }

        var decoded = SyncCursorCodec.Decode(raw, epoch, userId, resource);

        return decoded.IsFailure
            ? Result.Failure<SyncCursor?, Failure>(decoded.Error)
            : Result.Success<SyncCursor?, Failure>(decoded.Value);
    }
}
