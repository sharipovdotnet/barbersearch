using BarberSearch.Application.Common;
using BarberSearch.Contracts.Common;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests;

/// <summary>
/// Курсор keyset-пагинации поддержки: последняя пара <c>(last_message_at, id)</c> страницы
/// вместе с областью фильтра.
/// </summary>
/// <remarks>
/// <para>
/// Очередь <c>awaiting</c> читается <c>last_message_at ASC, id ASC</c>, остальные очереди и
/// история клиента — <c>last_message_at DESC, id DESC</c>. Направление задаёт область, а не
/// содержимое строки. Область входит в полезную нагрузку: курсор из одной очереди нельзя
/// применить к другой — такой запрос получает <c>400 support.cursor.invalid</c>.
/// </para>
/// <para>
/// Формат: <c>version|lastMessageAt|id|scope</c>. Время в UTC, invariant culture; содержимое —
/// деталь реализации, клиент передаёт строку обратно как есть.
/// </para>
/// </remarks>
/// <param name="LastMessageAt">Время последнего сообщения последней строки страницы.</param>
/// <param name="Id">Идентификатор последней строки страницы.</param>
/// <param name="Scope">Область фильтра, к которой относится курсор.</param>
public sealed record SupportRequestCursor(DateTimeOffset LastMessageAt, Guid Id, string Scope)
{
    /// <summary>Область истории закрытых обращений клиента.</summary>
    public const string SCOPE_CLIENT = "client";

    /// <summary>Область очереди «Ждут ответа».</summary>
    public const string SCOPE_AWAITING = "awaiting";

    /// <summary>Область очереди «Ждёт клиента».</summary>
    public const string SCOPE_WAITING = "waiting";

    /// <summary>Область очереди «Закрыто».</summary>
    public const string SCOPE_CLOSED = "closed";

    /// <summary>Область списка «Все».</summary>
    public const string SCOPE_ALL = "all";

    private const int PART_COUNT = 4;

    /// <summary>Кодирует курсор в непрозрачную строку.</summary>
    public string Encode()
        => CursorCodec.Encode(
            CursorCodec.VERSION,
            CursorCodec.Format(LastMessageAt),
            Id.ToString(CursorCodec.GUID_FORMAT),
            Scope);

    /// <summary>
    /// Декодирует курсор и проверяет, что он принадлежит ожидаемой области. Битый или чужой
    /// курсор — <c>400 support.cursor.invalid</c>.
    /// </summary>
    /// <param name="cursor">Строка курсора из query string.</param>
    /// <param name="expectedScope">Область фильтра текущего запроса.</param>
    public static Result<SupportRequestCursor, Failure> Decode(
        string cursor,
        string expectedScope)
    {
        var partsResult = CursorCodec.Decode(
            cursor,
            PART_COUNT,
            ApiErrorCodes.Support.CursorInvalid);
        if (partsResult.IsFailure)
        {
            return partsResult.Error;
        }

        var parts = partsResult.Value;

        if (parts[0] != CursorCodec.VERSION
            || !CursorCodec.TryParseTimestamp(parts[1], out var lastMessageAt)
            || !Guid.TryParseExact(parts[2], CursorCodec.GUID_FORMAT, out var id)
            || id == Guid.Empty
            || !string.Equals(parts[3], expectedScope, StringComparison.Ordinal))
        {
            return Invalid();
        }

        return new SupportRequestCursor(lastMessageAt.ToUniversalTime(), id, parts[3]);
    }

    private static Failure Invalid()
        => new(Error.Validation(
            ApiErrorCodes.Support.CursorInvalid,
            Messages.CURSOR_INVALID,
            "cursor"));
}
