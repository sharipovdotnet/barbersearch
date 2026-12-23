using System.Text;
using System.Text.Json;
using BarberSearch.Contracts.Common;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.Sync;

/// <summary>
/// Непрозрачный курсор delta-выдачи: base64url от JSON <c>v/e/u/r/t/id</c>.
/// </summary>
/// <remarks>
/// <para>
/// <c>v</c> — версия формата курсора, <c>e</c> — эпоха синхронизации, <c>u</c> — владелец,
/// <c>r</c> — ресурс, <c>t</c> — момент строки в UTC, <c>id</c> — её идентификатор.
/// Полный курсор в логи не попадает: в нём идентификатор пользователя.
/// </para>
/// <para>
/// Битый base64/JSON/формат — <c>400 sync.cursor.invalid</c>; неизвестная версия, чужой
/// владелец, другой ресурс или эпоха — <c>409 sync.cursor.reset</c>. Второе — не ошибка
/// данных, а сигнал клиенту начать полную синхронизацию: чужим курсором данные не открываются.
/// </para>
/// </remarks>
public static class SyncCursorCodec
{
    /// <summary>Текущая версия формата курсора.</summary>
    public const int CURRENT_VERSION = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false
    };

    /// <summary>
    /// Кодирует позицию страницы в непрозрачный курсор.
    /// </summary>
    /// <param name="epoch">Текущая эпоха синхронизации.</param>
    /// <param name="userId">Владелец ресурса.</param>
    /// <param name="resource">Имя ресурса delta.</param>
    /// <param name="at">Момент строки; приводится к UTC.</param>
    /// <param name="id">Идентификатор строки.</param>
    public static string Encode(
        int epoch,
        Guid userId,
        string resource,
        DateTimeOffset at,
        Guid id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);

        var payload = new CursorPayload(
            CURRENT_VERSION,
            epoch,
            userId.ToString("D"),
            resource,
            at.ToUniversalTime(),
            id);

        var json = JsonSerializer.Serialize(payload, SerializerOptions);
        var bytes = Encoding.UTF8.GetBytes(json);

        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    /// <summary>
    /// Разбирает и проверяет курсор: владелец, ресурс и эпоха должны совпасть.
    /// </summary>
    /// <param name="raw">Курсор из query-параметра (непустой).</param>
    /// <param name="epoch">Текущая эпоха синхронизации.</param>
    /// <param name="userId">Текущий пользователь.</param>
    /// <param name="resource">Запрошенный ресурс delta.</param>
    public static Result<SyncCursor, Failure> Decode(
        string raw,
        int epoch,
        Guid userId,
        string resource)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(raw);
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);

        CursorPayload? payload;

        try
        {
            var bytes = DecodeBase64Url(raw);
            payload = JsonSerializer.Deserialize<CursorPayload>(bytes, SerializerOptions);
        }
        catch (Exception exception) when (
            exception is FormatException
                or JsonException
                or NotSupportedException
                or ArgumentException)
        {
            return InvalidCursor();
        }

        if (payload is null)
        {
            return InvalidCursor();
        }

        // Версия, владелец, ресурс и эпоха — сначала: это сброс, а не ошибка формата.
        // Неизвестная версия не значит, что остальные поля можно читать по-старому.
        if (payload.V != CURRENT_VERSION)
        {
            return ResetCursor("The sync cursor format version is not supported.");
        }

        if (payload.E != epoch)
        {
            return ResetCursor("The sync cursor belongs to another sync epoch.");
        }

        if (!Guid.TryParse(payload.U, out var cursorUserId) || cursorUserId != userId)
        {
            return ResetCursor("The sync cursor belongs to another user.");
        }

        if (!string.Equals(payload.R, resource, StringComparison.Ordinal))
        {
            return ResetCursor("The sync cursor belongs to another resource.");
        }

        if (payload.T is not { } at || payload.Id is not { } id || id == Guid.Empty)
        {
            return InvalidCursor();
        }

        return new SyncCursor(cursorUserId, resource, at.ToUniversalTime(), id);
    }

    private static byte[] DecodeBase64Url(string raw)
    {
        var normalized = raw.Replace('-', '+').Replace('_', '/');
        var padding = normalized.Length % 4;

        if (padding != 0)
        {
            normalized = normalized.PadRight(normalized.Length + (4 - padding), '=');
        }

        return Convert.FromBase64String(normalized);
    }

    private static Result<SyncCursor, Failure> InvalidCursor()
        => Result.Failure<SyncCursor, Failure>(new Failure(Error.Validation(
            ApiErrorCodes.Sync.CursorInvalid,
            "The sync cursor is malformed.",
            "cursor")));

    private static Result<SyncCursor, Failure> ResetCursor(string message)
        => Result.Failure<SyncCursor, Failure>(new Failure(Error.Conflict(
            ApiErrorCodes.Sync.CursorReset,
            message)));

    private sealed record CursorPayload(
        int V,
        int E,
        string? U,
        string? R,
        DateTimeOffset? T,
        Guid? Id);
}
