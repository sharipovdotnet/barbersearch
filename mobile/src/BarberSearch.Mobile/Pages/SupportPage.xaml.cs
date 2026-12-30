using System.Collections.Specialized;
using System.ComponentModel;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Support;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels.Support;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Страница «Поддержка»: чат с поддержкой, вводный экран, закрытое обращение и вход в историю.
/// </summary>
/// <remarks>
/// <para>
/// Страница вложенная: открывается карточкой «Поддержка» из хаба «Сообщения» или строкой
/// «Поддержка» из меню «Ещё» кабинета мастера, поэтому полоса вкладок скрыта, а возврат
/// ведёт в стек, из которого пришли. Сам чат остаётся отдельным экраном, как и на вебе
/// (<c>/account/messages/support</c>).
/// </para>
/// <para>
/// Страница сама владеет таймером опроса: Core не знает про диспетчер MAUI. Таймер идёт
/// только пока экран видим и приложение на переднем плане, а опрос не запускается поверх
/// идущего. Ошибки опроса разбирает ViewModel: тихий сбой не стирает ленту.
/// </para>
/// <para>
/// Подписка на singleton-сессию снимается при уходе со страницы. События коллекции и
/// свойства ViewModel живут столько же, сколько сама страница, поэтому от них не
/// отписываемся.
/// </para>
/// </remarks>
public partial class SupportPage : ContentPage, IQueryAttributable
{
    /// <summary>
    /// Маршрут страницы поддержки в Shell.
    /// </summary>
    public const string Route = SupportRoutes.Support;

    private const int PollIntervalSeconds = 7;

    private readonly MessagesViewModel _viewModel;
    private readonly TokenSession _session;
    private readonly ISupportUnreadService _unread;
    private readonly IOutboxEvents _outboxEvents;
    private readonly ISyncEvents? _syncEvents;

    private IDispatcherTimer? _pollTimer;
    private IDisposable? _visibility;
    private bool _isVisible;
    private bool _isAppearing;
    private bool _isInitialized;
    private bool _isPolling;
    private bool _isNavigating;
    private bool _scrollScheduled;
    private bool _suppressAnnouncements;
    private bool _fromCabinet;

    /// <summary>
    /// Создаёт страницу поддержки.
    /// </summary>
    /// <param name="viewModel">Состояние переписки.</param>
    /// <param name="session">Сессия, чьё завершение возвращает гейт входа.</param>
    /// <param name="unread">Счётчик непрочитанных для бейджа вкладки.</param>
    /// <param name="outboxEvents">События очереди: экран пересчитывает неподтверждённые строки.</param>
    /// <param name="syncEvents">
    /// События delta-синхронизации: экран тихо перечитывает переписку по ресурсу
    /// <c>support</c>. Параметр последний и необязательный, чтобы существующие вызовы (DI и
    /// тесты) остались прежними.
    /// </param>
    public SupportPage(
        MessagesViewModel viewModel,
        TokenSession session,
        ISupportUnreadService unread,
        IOutboxEvents outboxEvents,
        ISyncEvents? syncEvents = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(unread);
        ArgumentNullException.ThrowIfNull(outboxEvents);

        InitializeComponent();

        _viewModel = viewModel;
        _session = session;
        _unread = unread;
        _outboxEvents = outboxEvents;
        _syncEvents = syncEvents;

        BindingContext = viewModel;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Messages.CollectionChanged += OnMessagesChanged;
        MessagesList.Loaded += OnMessagesListLoaded;
    }

    /// <summary>
    /// Запоминает, открыт ли чат из кабинета мастера.
    /// </summary>
    /// <remarks>
    /// Один и тот же чат обслуживает и клиента, и мастера. Источник нужен только для
    /// возврата из истории закрытых обращений: клиентская кнопка там ведёт в хаб
    /// «Сообщений», а мастеру — на шаг назад, к чату и кабинету. Без параметра страница
    /// ведёт себя как клиентская.
    /// </remarks>
    /// <param name="query">Параметры маршрута.</param>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);

        _fromCabinet = SupportRoutes.IsCabinetSource(query);
    }

    /// <summary>
    /// Читает активное обращение при появлении и запускает опрос, пока экран видим.
    /// </summary>
    /// <remarks>
    /// Область видимости создаётся до загрузки: уход в фон и возврат приходят через неё,
    /// а <see cref="OnDisappearing"/> при этом не вызывается. <c>async void</c> здесь —
    /// единственная допустимая форма переопределения.
    /// </remarks>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        _isAppearing = true;

        _session.SessionEnded -= OnSessionEnded;
        _session.SessionEnded += OnSessionEnded;
        _outboxEvents.Changed -= OnOutboxChanged;
        _outboxEvents.Changed += OnOutboxChanged;
        _syncEvents?.Changed -= OnSyncChanged;
        _syncEvents?.Changed += OnSyncChanged;

        _visibility?.Dispose();
        _visibility = PageVisibility.Watch(this, OnShown, OnHidden);

        try
        {
            await _viewModel.InitializeAsync();
            _isInitialized = true;
        }
        finally
        {
            _isAppearing = false;
        }

        // Вход в чат мог изменить число непрочитанных; тихо перечитываем его, чтобы при
        // возврате хаб показал актуальный бейдж. Сервис сам гасит ошибки и не бросает.
        _ = _unread.RefreshAsync();

        if (_isVisible)
        {
            ScheduleScrollToEnd();
        }
    }

    /// <summary>
    /// Останавливает опрос и снимает подписки, пока экран не виден.
    /// </summary>
    protected override void OnDisappearing()
    {
        SuspendPolling();

        _session.SessionEnded -= OnSessionEnded;
        _syncEvents?.Changed -= OnSyncChanged;

        base.OnDisappearing();
    }

    /// <summary>
    /// Останавливает опрос перед переходом на дочерний экран.
    /// </summary>
    /// <remarks>
    /// Shell не поднимает <c>OnDisappearing</c> у страницы, поверх которой открыли
    /// следующую, поэтому видимость области снимается здесь явно. На возврате
    /// <see cref="OnAppearing"/> создаёт её заново.
    /// </remarks>
    private void SuspendPolling()
    {
        _outboxEvents.Changed -= OnOutboxChanged;
        _syncEvents?.Changed -= OnSyncChanged;
        _visibility?.Dispose();
        _visibility = null;
        _isVisible = false;
        _viewModel.SetVisible(false);
        StopPollTimer();
    }

    /// <summary>
    /// Открывает историю закрытых обращений.
    /// </summary>
    /// <remarks>
    /// Создание страницы истории занимает заметное время, поэтому поверх кнопки
    /// проявляется слой в цвете кнопки с вращающимся индикатором: он подтверждает
    /// нажатие и закрывает переход второму тапу через <see cref="_isNavigating"/>.
    /// Кнопка остаётся видимой и в раскладке, поэтому шапка не прыгает при смене
    /// состояния. Слой проявляется анимацией, и это даёт индикатору отрисоваться до
    /// того, как Shell займёт UI созданием страницы, — <c>Task.Yield</c> этого не
    /// гарантирует. Кнопка блокируется только после того, как слой полностью её
    /// закрыл, чтобы недоступный вид не мелькал под анимацией. Слой, индикатор,
    /// блокировка кнопки и флаг сбрасываются в <c>finally</c>, поэтому сбой навигации
    /// или возврат на экран не оставляют экран с индикатором навсегда. Видимость
    /// группы привязана к входу, поэтому сброс только возвращает кнопке отзывчивость:
    /// при выходе из сессии группу прячет привязка.
    /// </remarks>
    /// <param name="sender">Кнопка «История».</param>
    /// <param name="e">Аргументы события.</param>
    private async void OnHistoryClicked(object? sender, EventArgs e)
    {
        if (_isNavigating)
        {
            return;
        }

        _isNavigating = true;

        try
        {
            SuspendPolling();

            HistorySpinner.IsRunning = true;
            HistoryLoading.Opacity = 0;
            HistoryLoading.IsVisible = true;

            await HistoryLoading.FadeToAsync(1, 120, Easing.CubicOut);

            // Блокируем кнопку, когда слой уже полностью её закрыл: так недоступный
            // вид кнопки не мелькает под анимацией.
            HistoryButton.IsEnabled = false;

            await Shell.Current.GoToAsync(SupportRoutes.HistoryUri(_fromCabinet));
        }
        finally
        {
            // Сброс в finally: сбой навигации или возврат на экран не оставляют кнопку
            // с индикатором навсегда.
            HistorySpinner.IsRunning = false;
            HistoryLoading.IsVisible = false;
            HistoryLoading.Opacity = 0;
            HistoryButton.IsEnabled = true;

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
            SuspendPolling();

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
    /// Пересчитывает неподтверждённые строки на UI-потоке.
    /// </summary>
    /// <param name="sender">Источник события очереди.</param>
    /// <param name="e">Что изменилось в очереди.</param>
    private void OnOutboxChanged(object? sender, OutboxChangedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnOutboxChangedAsync(e));

    /// <summary>
    /// Тихо перечитывает переписку после события delta на UI-потоке.
    /// </summary>
    /// <param name="sender">Источник события синхронизации.</param>
    /// <param name="e">Какой ресурс изменился.</param>
    private void OnSyncChanged(object? sender, SyncAppliedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnSyncAppliedAsync(e.Resource));

    /// <summary>
    /// Удаляет неотправленное сообщение после нативного подтверждения.
    /// </summary>
    /// <remarks>
    /// Диалог задан общими строками этапа 2: удаление неотправленного текста необратимо и
    /// без подтверждения могло бы потерять набранное сообщение одним касанием.
    /// </remarks>
    /// <param name="sender">Кнопка «Удалить» во временной строке.</param>
    /// <param name="e">Аргументы нажатия.</param>
    private async void OnDeletePendingClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: SupportMessageItem item }
            || !item.ShowPendingActions)
        {
            return;
        }

        var accepted = await DisplayAlertAsync(
            Loc.T("Удалить неотправленное изменение?"),
            Loc.T("Изменение не отправлено на сервер и будет потеряно."),
            Loc.T("Удалить"),
            Loc.T("Отмена"));

        if (!accepted)
        {
            return;
        }

        await item.DeletePendingCommand.ExecuteAsync(null);
    }

    /// <summary>
    /// Показывает экран, когда страница или приложение снова видны.
    /// </summary>
    private void OnShown()
    {
        _isVisible = true;
        _viewModel.SetVisible(true);
        StartPollTimer();

        if (_isInitialized && !_isAppearing)
        {
            _ = PollOnceAsync();
        }
    }

    /// <summary>
    /// Прячет экран и останавливает опрос, когда приложение ушло в фон.
    /// </summary>
    private void OnHidden()
    {
        _isVisible = false;
        _viewModel.SetVisible(false);
        StopPollTimer();
    }

    /// <summary>
    /// Тик таймера: тихий опрос активного чата.
    /// </summary>
    /// <param name="sender">Таймер.</param>
    /// <param name="e">Аргументы события.</param>
    private async void OnPollTimerTick(object? sender, EventArgs e) => await PollOnceAsync();

    /// <summary>
    /// Один опрос без наложения на уже идущий.
    /// </summary>
    private async Task PollOnceAsync()
    {
        if (!_isVisible || !_isInitialized || _isPolling)
        {
            return;
        }

        _isPolling = true;

        try
        {
            await _viewModel.PollAsync();
        }
        finally
        {
            _isPolling = false;
        }
    }

    /// <summary>
    /// Запускает таймер опроса, создавая его при первом запуске.
    /// </summary>
    private void StartPollTimer()
    {
        _pollTimer ??= CreatePollTimer();
        _pollTimer.Start();
    }

    /// <summary>
    /// Останавливает таймер опроса, не выбрасывая его.
    /// </summary>
    private void StopPollTimer() => _pollTimer?.Stop();

    /// <summary>
    /// Создаёт таймер семисекундного опроса.
    /// </summary>
    /// <returns>Таймер страницы.</returns>
    private IDispatcherTimer CreatePollTimer()
    {
        var timer = Dispatcher.CreateTimer();

        timer.Interval = TimeSpan.FromSeconds(PollIntervalSeconds);
        timer.Tick += OnPollTimerTick;

        return timer;
    }

    /// <summary>
    /// Объявляет ошибку отправки скринридеру, не забирая фокус у поля ввода.
    /// </summary>
    /// <param name="sender">ViewModel.</param>
    /// <param name="e">Имя изменившегося свойства.</param>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MessagesViewModel.MessageError)
            && _viewModel.MessageError is { Length: > 0 } error)
        {
            SemanticScreenReader.Default.Announce(error);
        }
    }

    /// <summary>
    /// Планирует прокрутку и объявляет новое сообщение поддержки после изменения ленты.
    /// </summary>
    /// <param name="sender">Коллекция сообщений.</param>
    /// <param name="e">Аргументы изменения.</param>
    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        AnnounceIfNeeded(e);
        ScheduleScrollToEnd();
    }

    /// <summary>
    /// Озвучивает одно новое сообщение поддержки, пока экран видим.
    /// </summary>
    /// <remarks>
    /// Свои сообщения и полные замены ленты не озвучиваются: первая загрузка и очистка
    /// перед новой перепиской добавляют строки пачкой. Сброс коллекции взводит запрет до
    /// конца текущей синхронной синхронизации, а <c>IsLoading</c> закрывает загрузку
    /// с индикатором.
    /// </remarks>
    /// <param name="e">Аргументы изменения коллекции.</param>
    private void AnnounceIfNeeded(NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            _suppressAnnouncements = true;

            Dispatcher.Dispatch(() => _suppressAnnouncements = false);

            return;
        }

        if (!_isVisible
            || !_isInitialized
            || _viewModel.IsLoading
            || _suppressAnnouncements
            || e.Action != NotifyCollectionChangedAction.Add
            || e.NewItems is not { Count: 1 }
            || e.NewItems[0] is not SupportMessageItem { IsCustomer: false } message)
        {
            return;
        }

        SemanticScreenReader.Default.Announce(string.Concat(message.AuthorLabel, ": ", message.Body));
    }

    /// <summary>
    /// Прокручивает ленту после того, как коллекция впервые разложена.
    /// </summary>
    /// <param name="sender">Список сообщений.</param>
    /// <param name="e">Аргументы события.</param>
    private void OnMessagesListLoaded(object? sender, EventArgs e) => ScheduleScrollToEnd();

    /// <summary>
    /// Ставит одну отложенную прокрутку в очередь UI-потока.
    /// </summary>
    /// <remarks>
    /// Несколько добавлений подряд (первая загрузка ленты) сливаются в один вызов.
    /// Неизменный опрос не меняет коллекцию, поэтому прокрутки не будет.
    /// </remarks>
    private void ScheduleScrollToEnd()
    {
        if (!_isVisible || _scrollScheduled)
        {
            return;
        }

        _scrollScheduled = true;

        Dispatcher.Dispatch(() =>
        {
            _scrollScheduled = false;

            ScrollToEnd();
        });
    }

    /// <summary>
    /// Прокручивает ленту к последнему сообщению, если она уже разложена.
    /// </summary>
    private void ScrollToEnd()
    {
        if (!_isVisible
            || !_viewModel.ShowThread
            || _viewModel.Messages.Count == 0
            || MessagesList.Handler is null)
        {
            return;
        }

        try
        {
            MessagesList.ScrollTo(
                _viewModel.Messages[_viewModel.Messages.Count - 1],
                position: ScrollToPosition.End,
                animate: false);
        }
        catch (Exception)
        {
            // Список ещё не разложен: следующая загрузка или изменение ленты повторит прокрутку.
        }
    }
}
