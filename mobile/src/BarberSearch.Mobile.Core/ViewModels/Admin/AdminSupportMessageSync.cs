using System.Collections.ObjectModel;
using BarberSearch.Contracts.SupportRequests.Admin;

namespace BarberSearch.Mobile.Core.ViewModels.Admin;

/// <summary>
/// Обновляет наблюдаемую ленту админской переписки минимальным изменением коллекции.
/// </summary>
/// <remarks>
/// Повторяет <see cref="Support.SupportMessageSync"/>: страница прокручивается на каждое
/// изменение <c>CollectionChanged</c>, поэтому неизменный опрос не должен пересобирать
/// ленту, а новый ответ — добавлять только новые сообщения. Полная замена остаётся на
/// случай, если сервер вернул другую ленту (удаление, правка текста или смена автора).
/// Имя клиента и пояс передаются во все новые строки; прежние строки остаются как есть,
/// чтобы неизменное не мигало.
/// </remarks>
internal static class AdminSupportMessageSync
{
    /// <summary>
    /// Синхронизирует ленту с новым ответом сервера.
    /// </summary>
    /// <param name="target">Лента экрана.</param>
    /// <param name="messages">Сообщения нового ответа сервера.</param>
    /// <param name="customerName">Имя клиента для подписей новых строк.</param>
    /// <param name="timeZone">Пояс показа новых строк; <c>null</c> — пояс устройства.</param>
    /// <returns><c>true</c>, если коллекция изменилась.</returns>
    public static bool Sync(
        ObservableCollection<AdminSupportMessageItem> target,
        IReadOnlyList<AdminSupportMessageResponse> messages,
        string customerName,
        TimeZoneInfo? timeZone = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(messages);

        if (target.Count == messages.Count
            && HasSamePrefix(target, messages, customerName, target.Count))
        {
            return false;
        }

        var common = 0;

        while (common < target.Count
            && common < messages.Count
            && target[common].Matches(messages[common], customerName))
        {
            common++;
        }

        if (common == target.Count)
        {
            for (var index = common; index < messages.Count; index++)
            {
                target.Add(new AdminSupportMessageItem(
                    messages[index],
                    customerName,
                    timeZone));
            }

            return true;
        }

        target.Clear();

        foreach (var message in messages)
        {
            target.Add(new AdminSupportMessageItem(message, customerName, timeZone));
        }

        return true;
    }

    /// <summary>
    /// Проверяет, что первые <paramref name="count"/> строк совпадают с ответом.
    /// </summary>
    private static bool HasSamePrefix(
        ObservableCollection<AdminSupportMessageItem> target,
        IReadOnlyList<AdminSupportMessageResponse> messages,
        string customerName,
        int count)
    {
        for (var index = 0; index < count; index++)
        {
            if (!target[index].Matches(messages[index], customerName))
            {
                return false;
            }
        }

        return true;
    }
}
