using BarberSearch.Mobile.Core.Support;

namespace BarberSearch.Mobile.Navigation;

/// <summary>
/// Общие для платформ сведения о бейдже вкладки «Сообщения».
/// </summary>
/// <remarks>
/// <para>
/// Вкладка ищется по маршруту <c>ShellContent</c> из <c>AppShell.xaml</c>, а не по номеру:
/// после смены языка Shell пересобирается, и полоса вкладок состоит из новых экземпляров,
/// но маршруты остаются прежними. Тот же ключ уже использует <see cref="TabHints"/>.
/// </para>
/// <para>
/// Сервис счётчика живёт в контейнере приложения, а рендерер Shell и его трекер оформления
/// создаются платформой без конструкторной инъекции, поэтому здесь — единственное место,
/// где сервис достаётся из контейнера.
/// </para>
/// </remarks>
internal static class SupportBadge
{
    /// <summary>
    /// Маршрут <c>ShellContent</c> вкладки «Сообщения» из <c>AppShell.xaml</c>.
    /// </summary>
    private const string MessagesRoute = "messages";

    /// <summary>
    /// Ищет индекс вкладки «Сообщения» в разделах полосы вкладок.
    /// </summary>
    /// <param name="shellItem">ShellItem полосы вкладок.</param>
    /// <returns>Индекс раздела или <c>-1</c>, если вкладка не найдена.</returns>
    public static int FindMessagesIndex(ShellItem? shellItem)
    {
        if (shellItem is null)
        {
            return -1;
        }

        var sections = shellItem.Items;

        for (var index = 0; index < sections.Count; index++)
        {
            var section = sections[index];

            if (section.Route == MessagesRoute)
            {
                return index;
            }

            foreach (var content in section.Items)
            {
                if (content.Route == MessagesRoute)
                {
                    return index;
                }
            }
        }

        return -1;
    }

    /// <summary>
    /// Достаёт сервис счётчика непрочитанных из контейнера приложения.
    /// </summary>
    /// <returns>Сервис или <c>null</c>, пока контейнер недоступен.</returns>
    public static ISupportUnreadService? ResolveUnreadService()
    {
        var services = IPlatformApplication.Current?.Services
            ?? Application.Current?.Handler?.MauiContext?.Services;

        if (services is null)
        {
            return null;
        }

        return services.GetService<ISupportUnreadService>();
    }
}
