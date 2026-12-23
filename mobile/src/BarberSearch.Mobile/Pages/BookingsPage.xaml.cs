using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Location;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Вкладка «Записи»: предстоящие визиты и история, отмена, перенос, маршрут к салону и отзыв.
/// </summary>
/// <remarks>
/// <para>
/// Страница создаётся заново вместе с Shell (смена языка пересобирает интерфейс), поэтому
/// подписка на singleton-сессию снимается при уходе со страницы. События ViewModel живут
/// столько же, сколько сама страница, — их источник ей и принадлежит.
/// </para>
/// <para>
/// Два таймера страницы: раз в минуту пересчитывается обратный отсчёт и доступность переноса
/// без сети, раз в 30 секунд первая страница активного списка перечитывается молча. ViewModel
/// этого делать не может, потому что таймер — платформенная сущность MAUI. Отдельной кнопки
/// «Обновить» нет: список обновляют таймер, свайп, появление вкладки и действия. Таймеры
/// останавливаются, когда вкладка уходит с экрана и когда приложение уходит в фон: сеть
/// в невидимом окне не опрашивается.
/// </para>
/// <para>
/// Автоповтор ошибки первой страницы живёт по тем же правилам видимости: он включается в
/// <see cref="OnAppearing"/> до загрузки, а выключается при уходе с вкладки и при уходе
/// приложения в фон. Это тот же <c>_isVisible</c>, а не второй механизм: две подписки на окно
/// разошлись бы в том, когда именно страница считается видимой. Навигация к экранам переноса
/// и отзыва тоже здесь: Core не знает ни про Shell, ни про маршруты.
/// </para>
/// </remarks>
public partial class BookingsPage : ContentPage
{
    private const int RecomputeIntervalSeconds = 60;
    private const int AutoRefreshIntervalSeconds = 30;

    private readonly BookingsViewModel _viewModel;
    private readonly TokenSession _session;
    private readonly IAddressGeocoder _geocoder;
    private readonly IOutboxEvents _outboxEvents;
    private readonly ISyncEvents? _syncEvents;

    private IDispatcherTimer? _timeTimer;
    private IDispatcherTimer? _refreshTimer;
    private bool _isVisible;
    private bool _isNavigating;

    /// <summary>
    /// Создаёт вкладку и подписывается на сессию и события ViewModel.
    /// </summary>
    /// <param name="viewModel">Состояние экрана.</param>
    /// <param name="session">Сессия, чьё завершение возвращает гейт входа.</param>
    /// <param name="geocoder">Перевод адреса салона в точку для маршрута.</param>
    /// <param name="outboxEvents">
    /// События очереди: по ним строки пересчитывают неподтверждённое состояние.
    /// </param>
    /// <param name="syncEvents">
    /// События delta-слоя: по ним экран тихо перечитывает активную вкладку. Параметр
    /// необязательный и стоит последним, чтобы DI и старые вызовы конструирования не менялись.
    /// </param>
    public BookingsPage(
        BookingsViewModel viewModel,
        TokenSession session,
        IAddressGeocoder geocoder,
        IOutboxEvents outboxEvents,
        ISyncEvents? syncEvents = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(geocoder);
        ArgumentNullException.ThrowIfNull(outboxEvents);

        InitializeComponent();

        _viewModel = viewModel;
        _session = session;
        _geocoder = geocoder;
        _outboxEvents = outboxEvents;
        _syncEvents = syncEvents;

        BindingContext = viewModel;

        _viewModel.RescheduleRequested += OnRescheduleRequested;
        _viewModel.ReviewRequested += OnReviewRequested;
        _viewModel.SignInRequested += OnSignInRequested;
        _viewModel.SearchRequested += OnSearchRequested;
        _viewModel.ResolveConflictRequested += OnResolveConflictRequested;
        _viewModel.BookingConflictRequested += OnBookingConflictRequested;
    }

    /// <summary>
    /// Запускает таймеры отсчёта и тихого обновления и тихо обновляет активную вкладку.
    /// </summary>
    /// <remarks>
    /// Обновление при каждом появлении — это и есть «попробовать ещё раз» после возврата с
    /// другого экрана; ViewModel сам решает, показывать индикатор или обновить молча.
    /// Автоповтор ошибки первой страницы включается до загрузки: сбой, пришедший из неё, уже
    /// может его запустить. <c>async void</c> здесь — единственная допустимая форма
    /// переопределения.
    /// </remarks>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        _isVisible = true;

        _session.SessionEnded -= OnSessionEnded;
        _session.SessionEnded += OnSessionEnded;

        _outboxEvents.Changed -= OnOutboxChanged;
        _outboxEvents.Changed += OnOutboxChanged;

        if (_syncEvents is not null)
        {
            _syncEvents.Changed -= OnSyncChanged;
            _syncEvents.Changed += OnSyncChanged;
        }

        SubscribeWindowLifecycle();
        StartTimers();

        _viewModel.StartAutoRetry();

        await _viewModel.InitializeAsync();
    }

    /// <summary>
    /// Останавливает таймеры и автоповтор, пока вкладка не видна.
    /// </summary>
    protected override void OnDisappearing()
    {
        _isVisible = false;

        StopTimers();
        UnsubscribeWindowLifecycle();

        _viewModel.StopAutoRetry();

        _session.SessionEnded -= OnSessionEnded;
        _outboxEvents.Changed -= OnOutboxChanged;

        if (_syncEvents is not null)
        {
            _syncEvents.Changed -= OnSyncChanged;
        }

        base.OnDisappearing();
    }

    /// <summary>
    /// Возвращает гейт входа, когда сессия завершилась без участия этого экрана.
    /// </summary>
    /// <remarks>
    /// <see cref="TokenSession.SessionEnded"/> приходит с сетевого потока, а ViewModel меняет
    /// привязанные свойства — переключение на UI-поток и есть работа страницы.
    /// </remarks>
    private void OnSessionEnded(object? sender, EventArgs e) =>
        Dispatcher.Dispatch(_viewModel.ApplySignedOutState);

    /// <summary>
    /// Пересчитывает неподтверждённое состояние строк по событию очереди в UI-потоке.
    /// </summary>
    /// <remarks>
    /// Событие приходит с фонового потока синхронизации, а ViewModel меняет привязанные
    /// свойства; переход на UI-поток — работа страницы.
    /// </remarks>
    private void OnOutboxChanged(object? sender, OutboxChangedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnOutboxChangedAsync(e));

    /// <summary>
    /// Тихо перечитывает активную вкладку по событию delta-слоя в UI-потоке.
    /// </summary>
    /// <remarks>
    /// Событие приходит с фонового потока синхронизации, а ViewModel меняет привязанные
    /// свойства; экран не подписывается на сеть — только перечитывает свой список штатным путём.
    /// </remarks>
    private void OnSyncChanged(object? sender, SyncAppliedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnSyncAppliedAsync(e.Resource));

    /// <summary>
    /// Открывает экран переноса для выбранной строки.
    /// </summary>
    /// <remarks>
    /// Данные передаются объектами, а не идентификатором: <c>GET api/bookings/{id}</c> нет,
    /// а строка уже содержит и бронь, и загруженную карточку мастера.
    /// </remarks>
    private async void OnRescheduleRequested(object? sender, BookingListItem item)
    {
        await Shell.Current.GoToAsync(
            RescheduleBookingPage.Route,
            new Dictionary<string, object>
            {
                ["booking"] = item,
                ["owner"] = _viewModel,
            });
    }

    /// <summary>
    /// Открывает экран отзыва для выбранной строки.
    /// </summary>
    private async void OnReviewRequested(object? sender, BookingListItem item)
    {
        await Shell.Current.GoToAsync(
            ReviewBookingPage.Route,
            new Dictionary<string, object>
            {
                ["booking"] = item,
                ["owner"] = _viewModel,
            });
    }

    /// <summary>
    /// Открывает экран сравнения для конфликтной операции очереди.
    /// </summary>
    /// <remarks>
    /// Маршрут знает только страница: Core передаёт идентификатор операции событием. Это
    /// относится к конфликтам отмены и отзыва; конфликты брони ведёт отдельный обработчик.
    /// </remarks>
    private async void OnResolveConflictRequested(object? sender, Guid operationId) =>
        await NavigateToConflictAsync(SyncRoutes.ConflictLocation(operationId));

    /// <summary>
    /// Открывает выбор времени и цены для конфликта создания или переноса брони.
    /// </summary>
    /// <param name="sender">Источник события.</param>
    /// <param name="operationId">Идентификатор конфликтной операции.</param>
    private async void OnBookingConflictRequested(object? sender, Guid operationId) =>
        await NavigateToConflictAsync(string.Concat(
            OfflineRoutes.BookingConflict,
            "?",
            OfflineRoutes.BookingConflictQuery,
            "=",
            operationId.ToString("D")));

    /// <summary>
    /// Переходит к экрану решения конфликта, не запуская второй переход поверх первого.
    /// </summary>
    /// <param name="route">Маршрут Shell с идентификатором операции.</param>
    private async Task NavigateToConflictAsync(string route)
    {
        if (_isNavigating)
        {
            return;
        }

        _isNavigating = true;

        try
        {
            await Shell.Current.GoToAsync(route);
        }
        finally
        {
            _isNavigating = false;
        }
    }

    /// <summary>
    /// Уводит на вкладку «Профиль» вместо отдельной формы входа.
    /// </summary>
    private async void OnSignInRequested(object? sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("//profile");
    }

    /// <summary>
    /// Возвращает к поиску мастера.
    /// </summary>
    private async void OnSearchRequested(object? sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("//search");
    }

    /// <summary>
    /// Пересчитывает время, отсчёт и доступность переноса раз в минуту.
    /// </summary>
    private void OnTimeTimerTick(object? sender, EventArgs e) => _viewModel.RecomputeTimes();

    /// <summary>
    /// Тихо перечитывает активный список раз в 30 секунд.
    /// </summary>
    /// <remarks>
    /// ViewModel сам пропускает тик, когда список занят: идёт действие, свайп или загрузка.
    /// Ошибку обновления он тоже показывает сам, поэтому обработчику остаётся только вызов.
    /// </remarks>
    private async void OnRefreshTimerTick(object? sender, EventArgs e) =>
        await _viewModel.AutoRefreshAsync();

    /// <summary>
    /// Отменяет запись после нативного подтверждения.
    /// </summary>
    /// <remarks>
    /// Текст диалога повторяет веб: отмена необратима. Ошибку показывает ViewModel текстом,
    /// а страница лишь выводит её в том же нативном диалоге: так экран не придумывает своих
    /// формулировок для <c>429</c>, сети и остальных сбоев.
    /// </remarks>
    private async void OnCancelClicked(object? sender, EventArgs e)
    {
        if (sender is not Button button || button.BindingContext is not BookingListItem item)
        {
            return;
        }

        var accepted = await DisplayAlertAsync(
            Loc.T("Отменить запись?"),
            Loc.T(
                "Отмена необратима. Вернуть запись нельзя — придётся записываться заново. Время может занять другой клиент."),
            Loc.T("Отменить запись"),
            Loc.T("Не отменять"));

        if (!accepted)
        {
            return;
        }

        var error = await _viewModel.CancelBookingAsync(item);

        if (error is not null)
        {
            await DisplayAlertAsync(Loc.T("Отмена записи"), error, Loc.T("Понятно"));
        }
    }

    /// <summary>
    /// Просит ViewModel открыть экран переноса для строки карточки.
    /// </summary>
    private void OnRescheduleClicked(object? sender, EventArgs e)
    {
        if (sender is Button button && button.BindingContext is BookingListItem item)
        {
            _viewModel.RequestRescheduleCommand.Execute(item);
        }
    }

    /// <summary>
    /// Просит ViewModel открыть экран отзыва для строки карточки.
    /// </summary>
    private void OnReviewClicked(object? sender, EventArgs e)
    {
        if (sender is Button button && button.BindingContext is BookingListItem item)
        {
            _viewModel.RequestReviewCommand.Execute(item);
        }
    }

    /// <summary>
    /// Повторяет отклонённую операцию очереди по строке.
    /// </summary>
    private async void OnRetryPendingClicked(object? sender, EventArgs e)
    {
        if (sender is Button { BindingContext: BookingListItem item })
        {
            await _viewModel.RetryPendingAsync(item);
        }
    }

    /// <summary>
    /// Открывает сравнение для конфликтной отмены по кнопке «Решить».
    /// </summary>
    private void OnResolveConflictClicked(object? sender, EventArgs e)
    {
        if (sender is Button { BindingContext: BookingListItem item })
        {
            _viewModel.ResolveConflictCommand.Execute(item);
        }
    }

    /// <summary>
    /// Удаляет неотправленную операцию очереди по строке.
    /// </summary>
    /// <remarks>
    /// Для отзыва спрашивается подтверждение: это текст человека, и удаление из очереди
    /// означает, что он не уйдёт на сервер и будет потерян. Отмена записи текста не несёт,
    /// поэтому удаляется без дополнительного вопроса.
    /// </remarks>
    private async void OnDeletePendingClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: BookingListItem item })
        {
            return;
        }

        if (item.PendingOperationKind == OutboxOperationKind.ReviewCreate)
        {
            var accepted = await DisplayAlertAsync(
                Loc.T("Удалить неотправленное изменение?"),
                Loc.T("Изменение не отправлено на сервер и будет потеряно."),
                Loc.T("Удалить"),
                Loc.T("Отмена"));

            if (!accepted)
            {
                return;
            }
        }

        await _viewModel.DeletePendingAsync(item);
    }

    /// <summary>
    /// Звонит мастеру: телефон строки собирается в <c>tel:</c> без пробелов и скобок.
    /// </summary>
    /// <remarks>
    /// Набор номера не открылся — экран остаётся как был: сбой системного приложения не должен
    /// блокировать работу с записями, поэтому причина не показывается.
    /// </remarks>
    private async void OnCallClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: BookingListItem item } || !item.HasBarberPhone)
        {
            return;
        }

        try
        {
            await Launcher.Default.OpenAsync(item.BarberPhoneUri);
        }
        catch (Exception)
        {
            // Набор номера не открылся: экран остаётся как был, причина не блокирует работу.
        }
    }

    /// <summary>
    /// Открывает салон записи в 2ГИС с маршрутом от текущего места.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Публичная карточка мастера отдаёт салон без координат, поэтому адрес строки переводится
    /// в точку геокодером платформы уже на нажатие. Начало маршрута в ссылку не входит: 2ГИС
    /// берёт его из геопозиции телефона сам, и кнопка не поднимает диалог разрешения на
    /// «Записях». Свежий фикс приложения всё равно был бы старше точки, которую 2ГИС читает
    /// в момент открытия.
    /// </para>
    /// <para>
    /// Сначала открывается приложение по схеме <c>dgis:</c>, затем та же веб-ссылка: её понимают
    /// и браузер, и установленный 2ГИС. Если точку получить не удалось, открывается поиск по
    /// адресу — салон виден на карте, маршрут человек достраивает в приложении. Неудача всех
    /// попыток не показывается: карта — подсказка, а не данные экрана, и сбой системного
    /// приложения не должен блокировать работу с записями.
    /// </para>
    /// </remarks>
    private async void OnMapClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: BookingListItem item } || !item.HasSalonAddress)
        {
            return;
        }

        var position = await _geocoder.GetPositionAsync(item.CityAddress);

        if (position is null)
        {
            await TryOpenAsync(TwoGisRoute.BuildSearch(item.CityAddress));
            return;
        }

        if (!await TryOpenAsync(TwoGisRoute.BuildDeepLink(position.Value)))
        {
            await TryOpenAsync(TwoGisRoute.BuildWeb(position.Value));
        }
    }

    /// <summary>
    /// Пытается открыть ссылку системным обработчиком.
    /// </summary>
    /// <returns><c>true</c>, если ссылка открылась.</returns>
    private static async Task<bool> TryOpenAsync(Uri uri)
    {
        try
        {
            return await Launcher.Default.OpenAsync(uri);
        }
        catch (Exception)
        {
            // Схема не зарегистрирована или обработчик ответил ошибкой: решает вызывающий.
            return false;
        }
    }

    /// <summary>
    /// Запускает таймеры отсчёта и тихого обновления.
    /// </summary>
    private void StartTimers()
    {
        _timeTimer ??= CreateTimeTimer();
        _timeTimer.Start();

        _refreshTimer ??= CreateRefreshTimer();
        _refreshTimer.Start();
    }

    /// <summary>
    /// Останавливает оба таймера, не выбрасывая их.
    /// </summary>
    private void StopTimers()
    {
        _timeTimer?.Stop();
        _refreshTimer?.Stop();
    }

    /// <summary>
    /// Подписывается на переход приложения в фон и обратно.
    /// </summary>
    /// <remarks>
    /// Уход приложения в фон не вызывает <see cref="OnDisappearing"/>: вкладка остаётся
    /// «появившейся», и без этой подписки таймер продолжал бы ходить в сеть из невидимого окна.
    /// </remarks>
    private void SubscribeWindowLifecycle()
    {
        if (Window is null)
        {
            return;
        }

        Window.Stopped -= OnWindowStopped;
        Window.Stopped += OnWindowStopped;
        Window.Resumed -= OnWindowResumed;
        Window.Resumed += OnWindowResumed;
    }

    /// <summary>
    /// Снимает подписку на жизненный цикл окна при уходе со вкладки.
    /// </summary>
    private void UnsubscribeWindowLifecycle()
    {
        if (Window is null)
        {
            return;
        }

        Window.Stopped -= OnWindowStopped;
        Window.Resumed -= OnWindowResumed;
    }

    /// <summary>
    /// Останавливает таймеры и автоповтор, когда приложение ушло в фон.
    /// </summary>
    private void OnWindowStopped(object? sender, EventArgs e)
    {
        StopTimers();
        _viewModel.StopAutoRetry();
    }

    /// <summary>
    /// Возвращает таймеры, когда приложение снова на экране, и пересчитывает время.
    /// </summary>
    /// <remarks>
    /// Проверка <see cref="_isVisible"/> закрывает случай, когда окно ожило уже после ухода
    /// с вкладки: подписка снимается в <see cref="OnDisappearing"/>, но событие могло быть
    /// поставлено в очередь раньше. Время пересчитывается сразу: пока приложение было в фоне,
    /// минутный таймер молчал, и отсчёт в строках иначе остался бы старым до следующего тика.
    /// </remarks>
    private void OnWindowResumed(object? sender, EventArgs e)
    {
        if (!_isVisible)
        {
            return;
        }

        StartTimers();
        _viewModel.StartAutoRetry();
        _viewModel.RecomputeTimes();
    }

    /// <summary>
    /// Создаёт таймер пересчёта времени.
    /// </summary>
    private IDispatcherTimer CreateTimeTimer()
    {
        var timer = Dispatcher.CreateTimer();

        timer.Interval = TimeSpan.FromSeconds(RecomputeIntervalSeconds);
        timer.Tick += OnTimeTimerTick;

        return timer;
    }

    /// <summary>
    /// Создаёт таймер тихого обновления списка.
    /// </summary>
    private IDispatcherTimer CreateRefreshTimer()
    {
        var timer = Dispatcher.CreateTimer();

        timer.Interval = TimeSpan.FromSeconds(AutoRefreshIntervalSeconds);
        timer.Tick += OnRefreshTimerTick;

        return timer;
    }
}
