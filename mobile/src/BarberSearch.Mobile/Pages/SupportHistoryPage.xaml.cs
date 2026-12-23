using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels.Support;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// История закрытых обращений поддержки: карточки и переход в деталь по нажатию.
/// </summary>
/// <remarks>
/// Страница живёт один визит и открывается поверх страницы «Поддержка». Первая страница
/// перечитывается при каждом появлении, а опроса здесь нет: история не меняется сама.
/// Подписка на singleton-сессию снимается при уходе.
/// </remarks>
public partial class SupportHistoryPage : ContentPage
{
    /// <summary>
    /// Маршрут истории в Shell.
    /// </summary>
    public const string Route = "support-history";

    private readonly SupportHistoryViewModel _viewModel;
    private readonly TokenSession _session;
    private readonly ISyncEvents? _syncEvents;

    private bool _isNavigating;

    /// <summary>
    /// Создаёт страницу истории.
    /// </summary>
    /// <param name="viewModel">Состояние истории.</param>
    /// <param name="session">Сессия, чьё завершение возвращает гейт входа.</param>
    /// <param name="syncEvents">
    /// События delta-синхронизации: история тихо перечитывается по ресурсу <c>support</c>.
    /// Параметр последний и необязательный, чтобы существующие вызовы (DI и тесты) остались
    /// прежними.
    /// </param>
    public SupportHistoryPage(
        SupportHistoryViewModel viewModel,
        TokenSession session,
        ISyncEvents? syncEvents = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _viewModel = viewModel;
        _session = session;
        _syncEvents = syncEvents;

        BindingContext = viewModel;
    }

    /// <summary>
    /// Читает первую страницу истории при появлении экрана.
    /// </summary>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        _session.SessionEnded -= OnSessionEnded;
        _session.SessionEnded += OnSessionEnded;
        _syncEvents?.Changed -= OnSyncChanged;
        _syncEvents?.Changed += OnSyncChanged;

        await _viewModel.InitializeAsync();
    }

    /// <summary>
    /// Снимает подписку на сессию, пока экран не виден.
    /// </summary>
    protected override void OnDisappearing()
    {
        _session.SessionEnded -= OnSessionEnded;
        _syncEvents?.Changed -= OnSyncChanged;

        base.OnDisappearing();
    }

    /// <summary>
    /// Открывает выбранное обращение.
    /// </summary>
    /// <param name="sender">Карточка истории.</param>
    /// <param name="e">Параметр жеста — строка истории.</param>
    private async void OnRequestTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not SupportHistoryItem item || _isNavigating)
        {
            return;
        }

        _isNavigating = true;

        try
        {
            await Shell.Current.GoToAsync(
                string.Concat(SupportRequestPage.Route, "?id=", item.Id.ToString("D")));
        }
        finally
        {
            _isNavigating = false;
        }
    }

    /// <summary>
    /// Уводит на вкладку «Профиль», где стоит форма входа.
    /// </summary>
    /// <param name="sender">Кнопка «Войти».</param>
    /// <param name="e">Аргументы события.</param>
    private async void OnSignInClicked(object? sender, EventArgs e)
    {
        if (_isNavigating)
        {
            return;
        }

        _isNavigating = true;

        try
        {
            await Shell.Current.GoToAsync("//profile");
        }
        finally
        {
            _isNavigating = false;
        }
    }

    /// <summary>
    /// Возвращает гейт входа, когда сессия завершилась без участия экрана.
    /// </summary>
    /// <param name="sender">Источник события.</param>
    /// <param name="e">Аргументы события.</param>
    private void OnSessionEnded(object? sender, EventArgs e) =>
        Dispatcher.Dispatch(_viewModel.ApplySignedOutState);

    /// <summary>
    /// Тихо перечитывает первую страницу истории после события delta на UI-потоке.
    /// </summary>
    /// <param name="sender">Источник события синхронизации.</param>
    /// <param name="e">Какой ресурс изменился.</param>
    private void OnSyncChanged(object? sender, SyncAppliedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnSyncAppliedAsync(e.Resource));
}
