using CoreConnectivity = BarberSearch.Mobile.Core.Offline.IConnectivity;

namespace BarberSearch.Mobile.Devices;

/// <summary>
/// Подсказка о сети из платформы для офлайн-чтения.
/// </summary>
/// <remarks>
/// <c>Local</c> и <c>ConstrainedInternet</c> считаются онлайном: сервер может быть доступен
/// в локальной сети без выхода в интернет. <c>Unknown</c> и <c>None</c> — офлайн, в том числе
/// в эмуляторе без сети. Это лишь подсказка: при ложном «онлайн» ридер всё равно упадёт в
/// кэш после сетевой ошибки. Событие поднимается только при смене значения — подписчики не
/// должны получать поток однотипных уведомлений.
/// </remarks>
public sealed class MauiConnectivity : CoreConnectivity, IDisposable
{
    private volatile bool _isOnline;
    private bool _subscribed;

    /// <summary>
    /// Читает текущее состояние сети и подписывается на его изменения.
    /// </summary>
    public MauiConnectivity()
    {
        _isOnline = IsOnlineAccess(Connectivity.Current.NetworkAccess);
        Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
        _subscribed = true;
    }

    /// <inheritdoc />
    public bool IsOnline => _isOnline;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <summary>
    /// Отписывается от платформенного события.
    /// </summary>
    /// <remarks>
    /// Сервис живёт столько же, сколько приложение, поэтому на практике метод нужен только
    /// контейнеру и тестам: подписка на статический <c>Connectivity.Current</c> иначе держала
    /// бы экземпляр живым.
    /// </remarks>
    public void Dispose()
    {
        if (!_subscribed)
        {
            return;
        }

        Connectivity.Current.ConnectivityChanged -= OnConnectivityChanged;
        _subscribed = false;
    }

    private static bool IsOnlineAccess(NetworkAccess access) =>
        access is NetworkAccess.Internet or NetworkAccess.ConstrainedInternet or NetworkAccess.Local;

    private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e)
    {
        var isOnline = IsOnlineAccess(e.NetworkAccess);
        var changed = _isOnline != isOnline;

        _isOnline = isOnline;

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
