using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Экран «Избранное»: сохранённые мастера и переход в их карточки.
/// </summary>
/// <remarks>
/// <para>
/// Страница открывается кнопкой из «Профиля» и живёт один визит: список принадлежит
/// аккаунту, поэтому после выхода он сразу заменяется карточкой входа, а не переходом на
/// вкладку — человек не теряет место, где был.
/// </para>
/// <para>
/// Подписка на singleton-сессию снимается при уходе со страницы: Shell пересобирается при
/// смене языка, и старая страница не должна держать сессию. Автоповтор чтения живёт в
/// области видимости, как на остальных экранах.
/// </para>
/// </remarks>
public partial class FavoritesPage : ContentPage
{
    /// <summary>
    /// Маршрут экрана в Shell.
    /// </summary>
    public const string Route = "favorites";

    private readonly FavoritesViewModel _viewModel;
    private readonly TokenSession _session;
    private readonly IOutboxEvents _outboxEvents;
    private readonly ISyncEvents? _syncEvents;

    /// <summary>
    /// Область «страница видна»: из неё растёт автоповтор, пока экран на виду.
    /// </summary>
    private IDisposable? _visibility;

    private bool _isNavigating;

    /// <summary>
    /// Создаёт экран избранного.
    /// </summary>
    /// <param name="viewModel">Состояние экрана.</param>
    /// <param name="session">Сессия, чьё завершение возвращает карточку входа.</param>
    /// <param name="outboxEvents">Поток изменений очереди для пересчёта пометок строк.</param>
    /// <param name="syncEvents">
    /// Поток изменений канонического слоя: событие избранного тихо перечитывает список;
    /// <c>null</c> — страница не подписывается на delta-события.
    /// </param>
    public FavoritesPage(
        FavoritesViewModel viewModel,
        TokenSession session,
        IOutboxEvents outboxEvents,
        ISyncEvents? syncEvents = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(outboxEvents);

        InitializeComponent();

        _viewModel = viewModel;
        _session = session;
        _outboxEvents = outboxEvents;
        _syncEvents = syncEvents;

        BindingContext = viewModel;
    }

    /// <summary>
    /// Читает список при появлении, подписывается на завершение сессии и сообщает о видимости.
    /// </summary>
    /// <remarks>
    /// Область видимости создаётся до первой загрузки: сбой, пришедший из неё, уже может
    /// запустить автоповтор. Она же слушает уход приложения в фон — <c>OnDisappearing</c>
    /// там не вызывается.
    /// </remarks>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        _session.SessionEnded -= OnSessionEnded;
        _session.SessionEnded += OnSessionEnded;

        _outboxEvents.Changed -= OnOutboxChanged;
        _outboxEvents.Changed += OnOutboxChanged;

        if (_syncEvents is not null)
        {
            _syncEvents.Changed -= OnSyncChanged;
            _syncEvents.Changed += OnSyncChanged;
        }

        _visibility?.Dispose();
        _visibility = PageVisibility.Watch(
            this,
            _viewModel.StartAutoRetry,
            _viewModel.StopAutoRetry);

        // Первый визит читает список, возврат с карточки обновляет его молча: мастер,
        // убранный там из избранного, не должен оставаться строкой в списке.
        await _viewModel.AppearAsync();
    }

    /// <summary>
    /// Останавливает автоповтор и снимает подписку, пока страница не на экране.
    /// </summary>
    protected override void OnDisappearing()
    {
        _visibility?.Dispose();
        _visibility = null;

        _outboxEvents.Changed -= OnOutboxChanged;
        _syncEvents?.Changed -= OnSyncChanged;
        _session.SessionEnded -= OnSessionEnded;

        base.OnDisappearing();
    }

    /// <summary>
    /// Открывает карточку мастера по строке списка.
    /// </summary>
    /// <remarks>
    /// Повторное нажатие во время перехода игнорируется: двойной тап по строке не должен
    /// положить вторую карточку на стек.
    /// </remarks>
    /// <param name="sender">Жест тапа.</param>
    /// <param name="e">Параметр жеста — строка избранного.</param>
    private async void OnBarberTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not FavoriteBarberItem item || _isNavigating)
        {
            return;
        }

        _isNavigating = true;

        try
        {
            await Shell.Current.GoToAsync(
                string.Concat(BarberPage.Route, "?id=", item.BarberProfileId.ToString("D")));
        }
        finally
        {
            _isNavigating = false;
        }
    }

    /// <summary>
    /// Уводит на вкладку «Профиль» из карточки входа.
    /// </summary>
    private async void OnSignInClicked(object? sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("//profile");
    }

    /// <summary>
    /// Возвращает карточку входа, когда сессия завершилась без участия экрана.
    /// </summary>
    /// <remarks>
    /// Переход на UI-поток — работа страницы: событие приходит с сетевого потока, а Core
    /// про диспетчер MAUI не знает.
    /// </remarks>
    private void OnSessionEnded(object? sender, EventArgs e) =>
        Dispatcher.Dispatch(() => _viewModel.ApplySignedOutState());

    /// <summary>
    /// Передаёт событие очереди во ViewModel на UI-поток.
    /// </summary>
    /// <remarks>
    /// Событие поднимается на том потоке, где изменилась очередь (часто фоновом). Переход —
    /// работа страницы: Core про диспетчер MAUI не знает.
    /// </remarks>
    /// <param name="sender">Источник события.</param>
    /// <param name="e">Что изменилось в очереди.</param>
    private void OnOutboxChanged(object? sender, OutboxChangedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnOutboxChangedAsync(e));

    /// <summary>
    /// Передаёт событие delta-синхронизации во ViewModel на UI-поток.
    /// </summary>
    /// <remarks>
    /// Событие приходит с фонового потока, где delta применила изменения. Переход на UI-поток —
    /// работа страницы: Core про диспетчер MAUI не знает. Подписка живёт только пока страница
    /// видна, поэтому скрытый экран не перечитывает данные по событию.
    /// </remarks>
    /// <param name="sender">Источник события.</param>
    /// <param name="e">Применённые изменения ресурса.</param>
    private void OnSyncChanged(object? sender, SyncAppliedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnSyncAppliedAsync(e.Resource));
}
