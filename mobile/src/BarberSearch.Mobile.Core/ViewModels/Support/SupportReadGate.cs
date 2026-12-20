using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Domain.SupportRequests;

namespace BarberSearch.Mobile.Core.ViewModels.Support;

/// <summary>
/// Решает, когда видимое обращение нужно отметить прочитанным.
/// </summary>
/// <remarks>
/// <para>
/// Отметка отправляется только при <c>hasUnread</c> и не чаще одного раза на одно и то же
/// состояние переписки: пока запрос в полёте, повторный тик опроса его не дублирует, а
/// запоздавший ответ сервера с тем же «непрочитано» после успешной отметки не вызывает
/// второй <c>POST …/read</c>. Новое сообщение оператора меняет момент последнего сообщения
/// (или его идентификатор) и снова разрешает отметку.
/// </para>
/// <para>
/// Ошибка отметки не запоминается: следующий опрос попробует снова. Очистка при смене
/// аккаунта забывает всё, чтобы старые идентификаторы не влияли на новую переписку.
/// </para>
/// </remarks>
internal sealed class SupportReadGate
{
    private readonly HashSet<Guid> _inFlight = [];
    private readonly Dictionary<Guid, ReadSignature> _marked = [];

    /// <summary>
    /// Начинает отметку прочтения, если она нужна и ещё не идёт.
    /// </summary>
    /// <param name="detail">Видимое обращение.</param>
    /// <returns><c>true</c>, если нужно вызвать <c>MarkReadAsync</c>.</returns>
    public bool TryBegin(SupportRequestDetailResponse detail)
    {
        ArgumentNullException.ThrowIfNull(detail);

        if (!detail.HasUnread)
        {
            return false;
        }

        if (!_inFlight.Add(detail.Id))
        {
            return false;
        }

        var signature = SignatureOf(detail);

        if (_marked.TryGetValue(detail.Id, out var marked) && marked == signature)
        {
            _inFlight.Remove(detail.Id);

            return false;
        }

        return true;
    }

    /// <summary>
    /// Запоминает успешную отметку и освобождает обращение.
    /// </summary>
    /// <param name="detail">Обращение, которое отметили прочитанным.</param>
    public void Complete(SupportRequestDetailResponse detail)
    {
        ArgumentNullException.ThrowIfNull(detail);

        _marked[detail.Id] = SignatureOf(detail);
        _inFlight.Remove(detail.Id);
    }

    /// <summary>
    /// Освобождает обращение после неудачной или отменённой отметки.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    public void Release(Guid requestId) => _inFlight.Remove(requestId);

    /// <summary>
    /// Забывает все отметки при смене аккаунта или выходе.
    /// </summary>
    public void Clear()
    {
        _inFlight.Clear();
        _marked.Clear();
    }

    private static ReadSignature SignatureOf(SupportRequestDetailResponse detail) =>
        new(
            detail.LastMessageAt,
            detail.Messages.Count == 0
                ? null
                : detail.Messages[^1].Id);

    private readonly record struct ReadSignature(DateTimeOffset LastMessageAt, Guid? LastMessageId);
}
