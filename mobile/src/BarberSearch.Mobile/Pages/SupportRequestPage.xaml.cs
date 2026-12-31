using System.Collections.Specialized;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels.Support;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Обращение поддержки из истории: переписка только для чтения и возврат к предыдущему
/// экрану поддержки — в хаб «Сообщений» у клиента или в историю чата у мастера.
/// </summary>
/// <remarks>
/// <para>
/// Идентификатор приходит из маршрута Shell как <c>?id={guid}</c> — тот же формат, что у
/// остальных карточек. Без валидного идентификатора страница закрывается: открывать нечего.
/// </para>
/// <para>
/// Опроса здесь нет: страница читает обращение при каждом появлении и при возврате
/// приложения из фона, пока экран видим, а отметку прочитанным делает ViewModel.
/// Видимость приходит из <see cref="PageVisibility.Watch"/>: уход в фон не вызывает
/// <c>OnDisappearing</c>, а скрытая страница не должна отмечать обращение прочитанным.
/// Лента прокручивается к последнему сообщению при изменении коллекции и после загрузки.
/// </para>
/// </remarks>
public partial class SupportRequestPage : ContentPage, IQueryAttributable
{
    /// <summary>
    /// Маршрут детали обращения в Shell.
    /// </summary>
    public const string Route = SupportRoutes.Request;

    private readonly SupportRequestViewModel _viewModel;
    private readonly TokenSession _session;
    private readonly ISyncEvents? _syncEvents;

    private IDisposable? _visibility;
    private Guid? _requestId;
    private bool _queryApplied;
    private bool _isAppeared;
    private bool _isAppearing;
    private bool _isVisible;
    private bool _isInitialized;
    private bool _isReloading;
    private bool _isNavigating;
    private bool _scrollScheduled;
    private bool _fromCabinet;

    /// <summary>
    /// Создаёт страницу обращения.
    /// </summary>
    /// <param name="viewModel">Состояние обращения.</param>
    /// <param name="session">Сессия, чьё завершение возвращает гейт входа.</param>
    /// <param name="syncEvents">
    /// События delta-синхронизации: деталь тихо перечитывается по ресурсу <c>support</c>.
    /// Параметр последний и необязательный, чтобы существующие вызовы (DI и тесты) остались
    /// прежними.
    /// </param>
    public SupportRequestPage(
        SupportRequestViewModel viewModel,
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

        _viewModel.Messages.CollectionChanged += OnMessagesChanged;
        RequestMessagesList.Loaded += OnMessagesListLoaded;
    }

    /// <summary>
    /// Принимает идентификатор обращения из маршрута.
    /// </summary>
    /// <remarks>
    /// Без валидного идентификатора открывать нечего: страница сразу закрывается, как
    /// просмотр портфолио без кадров. <c>Dispatcher</c> откладывает переход до готовности
    /// Shell: <c>GoToAsync</c> из обработчика параметров маршрута ещё нельзя.
    /// </remarks>
    /// <param name="query">Параметры маршрута.</param>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (_queryApplied)
        {
            return;
        }

        _fromCabinet = SupportRoutes.IsCabinetSource(query);

        if (_fromCabinet)
        {
            // Мастер пришёл из истории своего чата: возврат ведёт на шаг назад, к истории,
            // а не в клиентский хаб «Сообщений».
            BackButton.Text = Loc.T("Назад к истории");
        }

        if (!query.TryGetValue("id", out var value)
            || value is not string rawId
            || !Guid.TryParse(rawId, out var requestId))
        {
            _queryApplied = true;

            Dispatcher.Dispatch(async () => await Shell.Current.GoToAsync(".."));

            return;
        }

        _queryApplied = true;
        _requestId = requestId;

        if (_isAppeared)
        {
            // Параметры пришли после первого появления: второго OnAppearing не будет.
            _ = LoadAfterQueryAsync(requestId);
        }
    }

    /// <summary>
    /// Читает обращение при появлении экрана.
    /// </summary>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        _isAppeared = true;
        _isAppearing = true;

        _session.SessionEnded -= OnSessionEnded;
        _session.SessionEnded += OnSessionEnded;
        _syncEvents?.Changed -= OnSyncChanged;
        _syncEvents?.Changed += OnSyncChanged;

        _visibility?.Dispose();
        _visibility = PageVisibility.Watch(this, OnShown, OnHidden);

        try
        {
            if (_requestId is { } requestId)
            {
                await _viewModel.LoadAsync(requestId);
                _isInitialized = true;
                ScheduleScrollToEnd();
            }
        }
        finally
        {
            _isAppearing = false;
        }
    }

    /// <summary>
    /// Скрывает экран, останавливает прокрутку и снимает подписку на сессию.
    /// </summary>
    protected override void OnDisappearing()
    {
        _visibility?.Dispose();
        _visibility = null;
        _isVisible = false;
        _viewModel.SetVisible(false);
        _session.SessionEnded -= OnSessionEnded;
        _syncEvents?.Changed -= OnSyncChanged;

        base.OnDisappearing();
    }

    /// <summary>
    /// Возвращает к предыдущему экрану: клиенту — в хаб «Сообщений», мастеру — в историю
    /// его чата (и затем к самому чату и кабинету).
    /// </summary>
    /// <param name="sender">Кнопка «Назад к сообщениям».</param>
    /// <param name="e">Аргументы события.</param>
    private async void OnBackClicked(object? sender, EventArgs e)
    {
        if (_isNavigating)
        {
            return;
        }

        _isNavigating = true;

        try
        {
            SuspendVisibility();

            await Shell.Current.GoToAsync(SupportRoutes.RequestBackRoute(_fromCabinet));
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
            SuspendVisibility();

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
    /// Тихо перечитывает обращение после события delta на UI-потоке.
    /// </summary>
    /// <param name="sender">Источник события синхронизации.</param>
    /// <param name="e">Какой ресурс изменился.</param>
    private void OnSyncChanged(object? sender, SyncAppliedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnSyncAppliedAsync(e.Resource));

    /// <summary>
    /// Показывает экран, когда страница или приложение снова видны.
    /// </summary>
    /// <remarks>
    /// После первой загрузки возврат из фона перечитывает обращение: так новое сообщение
    /// поддержки отмечается прочитанным только пока страница действительно на экране.
    /// </remarks>
    private void OnShown()
    {
        _isVisible = true;
        _viewModel.SetVisible(true);

        if (_isInitialized && !_isAppearing && _requestId is { } requestId)
        {
            _ = ReloadAsync(requestId);
        }
    }

    /// <summary>
    /// Прячет экран, когда приложение ушло в фон.
    /// </summary>
    private void OnHidden()
    {
        _isVisible = false;
        _viewModel.SetVisible(false);
    }

    /// <summary>
    /// Снимает видимость перед переходом на другой экран.
    /// </summary>
    /// <remarks>
    /// Shell не поднимает <c>OnDisappearing</c> у страницы, поверх которой открыли
    /// следующую, поэтому область видимости закрывается здесь явно.
    /// </remarks>
    private void SuspendVisibility()
    {
        _syncEvents?.Changed -= OnSyncChanged;
        _visibility?.Dispose();
        _visibility = null;
        _isVisible = false;
        _viewModel.SetVisible(false);
    }

    /// <summary>
    /// Перечитывает обращение после возврата из фона.
    /// </summary>
    /// <param name="requestId">Идентификатор открытого обращения.</param>
    /// <returns>Задача загрузки.</returns>
    private async Task ReloadAsync(Guid requestId)
    {
        if (_isReloading || !_isVisible || _isAppearing)
        {
            return;
        }

        _isReloading = true;

        try
        {
            await _viewModel.LoadAsync(requestId);

            if (_isVisible)
            {
                ScheduleScrollToEnd();
            }
        }
        finally
        {
            _isReloading = false;
        }
    }

    /// <summary>
    /// Загружает обращение, если его идентификатор пришёл после первого появления.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <returns>Задача загрузки.</returns>
    private async Task LoadAfterQueryAsync(Guid requestId)
    {
        await _viewModel.LoadAsync(requestId);
        _isInitialized = true;

        if (_isVisible)
        {
            ScheduleScrollToEnd();
        }
    }

    /// <summary>
    /// Планирует прокрутку к последнему сообщению после изменения ленты.
    /// </summary>
    /// <param name="sender">Коллекция сообщений.</param>
    /// <param name="e">Аргументы изменения.</param>
    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => ScheduleScrollToEnd();

    /// <summary>
    /// Прокручивает ленту после того, как коллекция впервые разложена.
    /// </summary>
    /// <param name="sender">Список сообщений.</param>
    /// <param name="e">Аргументы события.</param>
    private void OnMessagesListLoaded(object? sender, EventArgs e) => ScheduleScrollToEnd();

    /// <summary>
    /// Ставит одну отложенную прокрутку в очередь UI-потока.
    /// </summary>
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
            || !_viewModel.ShowContent
            || _viewModel.Messages.Count == 0
            || RequestMessagesList.Handler is null)
        {
            return;
        }

        try
        {
            RequestMessagesList.ScrollTo(
                _viewModel.Messages[_viewModel.Messages.Count - 1],
                position: ScrollToPosition.End,
                animate: false);
        }
        catch (Exception)
        {
            // Список ещё не разложен: следующий показ или изменение ленты повторит прокрутку.
        }
    }
}
