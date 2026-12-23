using System.Collections.ObjectModel;
using BarberSearch.Contracts.SupportRequests;

namespace BarberSearch.Mobile.Core.ViewModels.Support;

/// <summary>
/// Обновляет наблюдаемую ленту сообщений минимальным изменением коллекции.
/// </summary>
/// <remarks>
/// <para>
/// Страница прокручивается на каждое изменение <c>CollectionChanged</c>, поэтому неизменный
/// опрос не должен пересобирать ленту, а новый ответ — добавлять только новые сообщения.
/// Полная замена остаётся на случай, если сервер вернул другую ленту (удаление или правка).
/// </para>
/// <para>
/// Временные сообщения из очереди всегда стоят хвостом ленты. Серверное обновление их не
/// очищает: подтверждение операции приходит отдельно, и до свежей ленты временная строка
/// должна оставаться на месте, иначе сообщение мигнёт или пропадёт. Серверные сообщения
/// дедуплицируются по идентификатору: повтор в ответе не создаёт второй строки.
/// </para>
/// </remarks>
internal static class SupportMessageSync
{
    /// <summary>
    /// Обновляет серверную часть ленты, сохраняя хвостовые временные строки.
    /// </summary>
    /// <param name="target">Лента экрана.</param>
    /// <param name="messages">Сообщения нового ответа сервера.</param>
    /// <returns><c>true</c>, если коллекция изменилась.</returns>
    public static bool Sync(
        ObservableCollection<SupportMessageItem> target,
        IReadOnlyList<SupportMessageResponse> messages)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(messages);

        var pendingStart = PendingStart(target);
        var unique = Deduplicate(messages);
        var common = 0;

        while (common < pendingStart
            && common < unique.Count
            && target[common].Matches(unique[common]))
        {
            common++;
        }

        if (common == pendingStart && common == unique.Count)
        {
            return false;
        }

        if (common == pendingStart)
        {
            for (var index = common; index < unique.Count; index++)
            {
                target.Insert(index, new SupportMessageItem(unique[index], TimeZoneInfo.Local));
            }

            return true;
        }

        // Серверная часть изменилась (другая лента, удаление или правка): убираем только её,
        // не трогая хвостовые временные строки.
        for (var index = pendingStart - 1; index >= 0; index--)
        {
            target.RemoveAt(index);
        }

        for (var index = 0; index < unique.Count; index++)
        {
            target.Insert(index, new SupportMessageItem(unique[index], TimeZoneInfo.Local));
        }

        return true;
    }

    /// <summary>
    /// Заменяет хвостовые временные строки ленты актуальным состоянием очереди.
    /// </summary>
    /// <param name="target">Лента экрана.</param>
    /// <param name="pending">Временные строки в порядке <c>seq</c>.</param>
    /// <returns><c>true</c>, если коллекция изменилась.</returns>
    public static bool SyncPending(
        ObservableCollection<SupportMessageItem> target,
        IReadOnlyList<SupportMessageItem> pending)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(pending);

        var start = PendingStart(target);
        var count = target.Count - start;

        if (count == pending.Count && HasSamePending(target, pending, start))
        {
            return false;
        }

        for (var index = target.Count - 1; index >= start; index--)
        {
            target.RemoveAt(index);
        }

        foreach (var item in pending)
        {
            target.Add(item);
        }

        return true;
    }

    /// <summary>
    /// Индекс первой хвостовой временной строки.
    /// </summary>
    private static int PendingStart(ObservableCollection<SupportMessageItem> target)
    {
        var start = target.Count;

        while (start > 0 && target[start - 1].HasPendingOperation)
        {
            start--;
        }

        return start;
    }

    /// <summary>
    /// Серверные сообщения без повторов по идентификатору, в порядке ответа.
    /// </summary>
    private static List<SupportMessageResponse> Deduplicate(
        IReadOnlyList<SupportMessageResponse> messages)
    {
        var unique = new List<SupportMessageResponse>(messages.Count);
        var seen = new HashSet<Guid>();

        foreach (var message in messages)
        {
            if (seen.Add(message.Id))
            {
                unique.Add(message);
            }
        }

        return unique;
    }

    private static bool HasSamePending(
        ObservableCollection<SupportMessageItem> target,
        IReadOnlyList<SupportMessageItem> pending,
        int start)
    {
        for (var index = 0; index < pending.Count; index++)
        {
            if (!target[start + index].MatchesPending(pending[index]))
            {
                return false;
            }
        }

        return true;
    }
}
