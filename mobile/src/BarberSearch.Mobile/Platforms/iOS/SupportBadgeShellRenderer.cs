using BarberSearch.Mobile.Core.Support;
using Microsoft.Maui.Controls.Handlers.Compatibility;
using Microsoft.Maui.Controls.Platform.Compatibility;
using UIKit;

namespace BarberSearch.Mobile.Navigation;

/// <summary>
/// iOS-рендерер Shell, который показывает на вкладке «Сообщения» число непрочитанных.
/// </summary>
/// <remarks>
/// У Shell в MAUI 10 нет свойства бейджа вкладки, а у <see cref="UITabBarItem"/> оно есть.
/// Рендерер подменяет трекер оформления нижней полосы: тот получает контроллер вкладок
/// и обновляет <see cref="UITabBarItem.BadgeValue"/> при каждом изменении счётчика.
/// </remarks>
internal sealed class SupportBadgeShellRenderer : ShellRenderer
{
    /// <inheritdoc />
    protected override IShellTabBarAppearanceTracker CreateTabBarAppearanceTracker() =>
        new SupportBadgeTabBarAppearanceTracker();
}

/// <summary>
/// Трекер оформления нижней полосы, который ставит и снимает бейдж вкладки «Сообщения».
/// </summary>
/// <remarks>
/// <para>
/// Счётчик — singleton-сервис, событие которого может прийти с сетевого потока. Трекер
/// переходит на UI-поток, хранит контроллер слабой ссылкой и не трогает уже освобождённый
/// рендерер. Подписка одна на трекер и снимается в <see cref="Dispose(bool)"/>.
/// </para>
/// <para>
/// Слабая ссылка на контроллер нужна, потому что MAUI может не вызвать
/// <see cref="Dispose(bool)"/> у трекера старого Shell после пересборки интерфейса: трекер
/// не должен удерживать устаревший контроллер вкладок.
/// </para>
/// </remarks>
internal sealed class SupportBadgeTabBarAppearanceTracker : ShellTabBarAppearanceTracker
{
    /// <summary>
    /// Цвет заливки бейджа: <c>DestructiveSolid (#CE0000)</c> из <c>Resources/Styles/Colors.xaml</c>.
    /// </summary>
    private static readonly UIColor BadgeBackground = UIColor.FromRGB(206, 0, 0);

    private ISupportUnreadService? _unread;
    private WeakReference<UITabBarController>? _controller;
    private bool _subscribed;
    private bool _disposed;

    /// <inheritdoc />
    public override void ResetAppearance(UITabBarController controller)
    {
        base.ResetAppearance(controller);
        TrackAndApply(controller);
    }

    /// <inheritdoc />
    public override void SetAppearance(UITabBarController controller, ShellAppearance appearance)
    {
        base.SetAppearance(controller, appearance);
        TrackAndApply(controller);
    }

    /// <inheritdoc />
    public override void UpdateLayout(UITabBarController controller)
    {
        base.UpdateLayout(controller);
        TrackAndApply(controller);
    }

    /// <summary>
    /// Запоминает контроллер и применяет текущий счётчик.
    /// </summary>
    /// <param name="controller">Контроллер вкладок текущего ShellItem.</param>
    private void TrackAndApply(UITabBarController controller)
    {
        if (_controller is null ||
            !_controller.TryGetTarget(out var tracked) ||
            !ReferenceEquals(tracked, controller))
        {
            _controller = new WeakReference<UITabBarController>(controller);
        }

        EnsureSubscribed();
        ApplyBadge(controller);
    }

    /// <summary>
    /// Подписывается на изменение счётчика один раз, когда сервис уже доступен.
    /// </summary>
    private void EnsureSubscribed()
    {
        if (_subscribed || _disposed)
        {
            return;
        }

        _unread ??= SupportBadge.ResolveUnreadService();

        if (_unread is null)
        {
            return;
        }

        _unread.Changed += OnUnreadChanged;
        _subscribed = true;
    }

    /// <summary>
    /// Переходит на UI-поток: <see cref="ISupportUnreadService.Changed"/> может прийти с сети.
    /// </summary>
    /// <param name="sender">Источник события.</param>
    /// <param name="e">Аргументы события.</param>
    private void OnUnreadChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(ApplyCurrentBadge);
    }

    /// <summary>
    /// Перерисовывает бейдж контроллера, который ещё жив.
    /// </summary>
    private void ApplyCurrentBadge()
    {
        if (_disposed)
        {
            return;
        }

        if (_controller is null ||
            !_controller.TryGetTarget(out var controller) ||
            controller.Handle == IntPtr.Zero)
        {
            // Контроллер старого Shell уже освобождён: обновлять нечего, а подписка на
            // singleton-сервис удерживала бы трекер до конца жизни приложения.
            Unsubscribe();
            return;
        }

        ApplyBadge(controller);
    }

    /// <summary>
    /// Ставит или снимает бейдж вкладки «Сообщения».
    /// </summary>
    /// <param name="controller">Контроллер вкладок текущего ShellItem.</param>
    private void ApplyBadge(UITabBarController controller)
    {
        if (_disposed || controller.Handle == IntPtr.Zero)
        {
            return;
        }

        var items = controller.TabBar.Items;

        if (items is null)
        {
            return;
        }

        var shellItem = (controller as IShellItemRenderer)?.ShellItem;
        var index = SupportBadge.FindMessagesIndex(shellItem);

        if (index < 0 || index >= items.Length)
        {
            return;
        }

        var item = items[index];

        if (item is null)
        {
            return;
        }

        var badgeText = _unread?.BadgeText;

        if (string.IsNullOrEmpty(badgeText))
        {
            item.BadgeValue = null;
            return;
        }

        item.BadgeValue = badgeText;
        item.BadgeColor = BadgeBackground;
    }

    /// <summary>
    /// Снимает подписку на счётчик и забывает контроллер вкладок.
    /// </summary>
    private void Unsubscribe()
    {
        if (_subscribed && _unread is not null)
        {
            _unread.Changed -= OnUnreadChanged;
        }

        _subscribed = false;
        _unread = null;
        _controller = null;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (disposing)
        {
            Unsubscribe();
        }

        base.Dispose(disposing);
    }
}
