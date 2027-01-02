using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Controls;

/// <summary>
/// Карточка привязки Telegram: общий вид для «Безопасности» клиента и «Уведомлений» мастера.
/// </summary>
/// <remarks>
/// <para>
/// Данные и команды приходят из <see cref="TelegramLinkViewModel"/> через
/// <c>BindingContext</c> карточки: страница привязывает его к свойству <c>Telegram</c>
/// своего ViewModel. Без этого состояния карточка скрыта целиком, поэтому страница не
/// обязана знать, есть ли у неё вообще зависимость привязки.
/// </para>
/// <para>
/// Ссылку на бота открывает платформа: Core не знает про <c>Launcher</c>. Схему и хост
/// проверяем сами — приложение открывает только <c>https://t.me</c>, а не произвольный адрес
/// из ответа сервера. Сбой открытия глушится: карточка остаётся, и код можно ввести в бота
/// вручную.
/// </para>
/// </remarks>
public partial class TelegramLinkView : ContentView
{
    private const string TelegramHost = "t.me";

    /// <summary>
    /// Создаёт карточку; до появления состояния она скрыта.
    /// </summary>
    public TelegramLinkView()
    {
        InitializeComponent();

        IsVisible = false;
    }

    /// <summary>
    /// Скрывает карточку, пока в <c>BindingContext</c> нет состояния привязки.
    /// </summary>
    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();

        IsVisible = BindingContext is TelegramLinkViewModel;
    }

    /// <summary>
    /// Открывает Telegram по deep link, полученному от сервера.
    /// </summary>
    /// <param name="sender">Кнопка «Открыть Telegram».</param>
    /// <param name="e">Событие нажатия.</param>
    private async void OnOpenTelegramClicked(object? sender, EventArgs e)
    {
        if (BindingContext is not TelegramLinkViewModel { DeepLink: { Length: > 0 } deepLink }
            || !Uri.TryCreate(deepLink, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.Host, TelegramHost, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            await Launcher.OpenAsync(uri);
        }
        catch (Exception)
        {
            // Система не смогла открыть ссылку — это не отменяет привязку: код остаётся на
            // экране, и его можно ввести в бота вручную.
        }
    }
}
