using System.Collections.ObjectModel;
using BarberSearch.Contracts.SupportRequests;

namespace BarberSearch.Mobile.Core.ViewModels.Support;

/// <summary>
/// Обновляет наблюдаемую ленту сообщений минимальным изменением коллекции.
/// </summary>
/// <remarks>
/// Страница прокручивается на каждое изменение <c>CollectionChanged</c>, поэтому неизменный
/// опрос не должен пересобирать ленту, а новый ответ — добавлять только новые сообщения.
/// Полная замена остаётся на случай, если сервер вернул другую ленту (удаление или правка).
/// </remarks>
internal static class SupportMessageSync
{
    /// <param name="target">Лента экрана.</param>
    /// <param name="messages">Сообщения нового ответа сервера.</param>
    /// <returns><c>true</c>, если коллекция изменилась.</returns>
    public static bool Sync(
        ObservableCollection<SupportMessageItem> target,
        IReadOnlyList<SupportMessageResponse> messages)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(messages);

        if (target.Count == messages.Count && HasSamePrefix(target, messages, target.Count))
        {
            return false;
        }

        var common = 0;

        while (common < target.Count
            && common < messages.Count
            && target[common].Matches(messages[common]))
        {
            common++;
        }

        if (common == target.Count)
        {
            for (var index = common; index < messages.Count; index++)
            {
                target.Add(new SupportMessageItem(messages[index], TimeZoneInfo.Local));
            }

            return true;
        }

        target.Clear();

        foreach (var message in messages)
        {
            target.Add(new SupportMessageItem(message, TimeZoneInfo.Local));
        }

        return true;
    }

    private static bool HasSamePrefix(
        ObservableCollection<SupportMessageItem> target,
        IReadOnlyList<SupportMessageResponse> messages,
        int count)
    {
        for (var index = 0; index < count; index++)
        {
            if (!target[index].Matches(messages[index]))
            {
                return false;
            }
        }

        return true;
    }
}
