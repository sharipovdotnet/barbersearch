using System.Collections.Specialized;
using System.ComponentModel;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.ViewModels.Admin;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Карточка обращения в поддержку: шапка клиента, переписка, контекст и ответ оператора.
/// </summary>
/// <remarks>
/// <para>
/// Идентификатор приходит из маршрута Shell как <c>?id={guid}</c> — тот же формат, что у
/// остальных карточек. Без валидного идентификатора открывать нечего: страница сразу
/// закрывается.
/// </para>
/// <para>
/// Страница сама владеет таймером опроса: Core не знает про диспетчер MAUI. Таймер идёт
/// только пока экран видим и приложение на переднем плане, а тик не запускается поверх
/// идущего чтения. Сбой тихого обновления разбирает ViewModel: карточка и черновик остаются
/// на экране. Контекст клиента занимает среднюю зону вместо ленты, поэтому прокрутка к
/// последнему сообщению планируется только пока лента показана; при сворачивании
/// контекста она возвращает оператора к последним сообщениям.
/// </para>
/// <para>
/// Новые сообщения клиента объявляются экранному диктору так же, как в чате поддержки:
/// только пока страница видна и лента загружена, без строк первой загрузки и полной
/// пересборки коллекции.
/// </para>
/// <para>
/// Подписки на события коллекции и свойства ViewModel живут столько же, сколько сама
/// страница, поэтому при уходе с неё не снимаются: страница и её ViewModel transient и
/// создаются на один визит.
/// </para>
/// </remarks>
public partial class AdminSupportRequestPage : ContentPage, IQueryAttributable
{
    /// <summary>
    /// Маршрут карточки обращения в Shell.
    /// </summary>
    public const string Route = AdminRoutes.SupportRequest;

    /// <summary>
    /// Интервал тихого обновления карточки: веб опрашивает открытое обращение раз в 12 секунд.
    /// </summary>
    private const int PollIntervalSeconds = 12;

    private readonly AdminSupportRequestViewModel _viewModel;

    private IDispatcherTimer? _pollTimer;
    private IDisposable? _visibility;
    private bool _queryApplied;
    private bool _isAppearing;
    private bool _isVisible;
    private bool _isInitialized;
    private bool _isPolling;
    private bool _isNavigating;
    private bool _scrollScheduled;
    private bool _suppressAnnouncements;

    /// <summary>
    /// Создаёт карточку обращения.
    /// </summary>
    /// <param name="viewModel">Состояние карточки.</param>
    public AdminSupportRequestPage(AdminSupportRequestViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();

        _viewModel = viewModel;

        BindingContext = viewModel;

        _viewModel.Messages.CollectionChanged += OnMessagesChanged;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        MessagesList.Loaded += OnMessagesListLoaded;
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

        if (!query.TryGetValue("id", out var value)
            || value is not string rawId
            || !Guid.TryParse(rawId, out var requestId))
        {
            Dispatcher.Dispatch(async () => await Shell.Current.GoToAsync(".."));

            return;
        }

        _queryApplied = true;

        _viewModel.Initialize(requestId);
    }

    /// <summary>
    /// Читает карточку при появлении и включает опрос на время показа.
    /// </summary>
    /// <remarks>
    /// Область видимости создаётся до загрузки: уход в фон и возврат приходят через неё,
    /// а <c>OnDisappearing</c> при этом не вызывается. <c>async void</c> здесь —
    /// единственная допустимая форма переопределения.
    /// </remarks>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        _isAppearing = true;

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

        if (_isVisible)
        {
            ScheduleScrollToEnd();
        }
    }

    /// <summary>
    /// Останавливает опрос и автоповтор, пока экран не виден.
    /// </summary>
    protected override void OnDisappearing()
    {
        _visibility?.Dispose();
        _visibility = null;
        _isVisible = false;
        _viewModel.StopAutoRetry();
        StopPollTimer();

        base.OnDisappearing();
    }

    /// <summary>
    /// Закрывает или переоткрывает обращение.
    /// </summary>
    /// <remarks>
    /// Переоткрытие обратимо и выполняется сразу. Закрытие спрашивает подтверждение:
    /// закрытое обращение не принимает сообщения, и случайное касание не должно обрывать
    /// переписку. После ответа ViewModel сама меняет состояние; при <c>401</c>/<c>403</c>
    /// уходить с экрана не нужно — страница уже показывает вход или отказ.
    /// </remarks>
    /// <param name="sender">Кнопка «Закрыть» или «Переоткрыть».</param>
    /// <param name="e">Аргументы события.</param>
    private async void OnActionClicked(object? sender, EventArgs e)
    {
        if (!_viewModel.CanAct)
        {
            return;
        }

        if (_viewModel.IsClosed)
        {
            await _viewModel.ReopenAsync();

            return;
        }

        var confirmed = await DisplayAlertAsync(
            Loc.T("Закрыть обращение?"),
            Loc.T(
                "Закрытое обращение не принимает сообщения. Переоткройте, чтобы ответить, или клиент начнёт новое."),
            Loc.T("Закрыть"),
            Loc.T("Отмена"));

        if (!confirmed)
        {
            return;
        }

        await _viewModel.CloseAsync();
    }

    /// <summary>
    /// Возвращает к списку обращений по кнопке «К списку».
    /// </summary>
    /// <param name="sender">Кнопка «К списку».</param>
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
            SuspendPolling();

            await Shell.Current.GoToAsync("..");
        }
        finally
        {
            _isNavigating = false;
        }
    }

    /// <summary>
    /// Уводит на вкладку «Профиль», где стоит форма входа.
    /// </summary>
    /// <remarks>
    /// Возврат на предыдущий экран показал бы список, который снова упрётся в истёкшую
    /// сессию; форма входа живёт на «Профиле», поэтому «Войти» ведёт туда же, куда ведёт
    /// чат поддержки.
    /// </remarks>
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
    /// Переносит фокус в поле ответа после вставки шаблона.
    /// </summary>
    /// <remarks>
    /// Команда вставки остаётся на кнопке; обработчик лишь откладывает фокус и курсор на
    /// конец текста до следующего тика диспетчера, когда привязка уже обновила поле.
    /// </remarks>
    /// <param name="sender">Кнопка шаблона.</param>
    /// <param name="e">Аргументы события.</param>
    private void OnTemplateClicked(object? sender, EventArgs e)
    {
        Dispatcher.Dispatch(() =>
        {
            ReplyEditor.Focus();
            ReplyEditor.CursorPosition = ReplyEditor.Text?.Length ?? 0;
            ReplyEditor.SelectionLength = 0;
        });
    }

    /// <summary>
    /// Показывает экран, когда страница или приложение снова видны.
    /// </summary>
    private void OnShown()
    {
        _viewModel.StartAutoRetry();
        _isVisible = true;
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
        _viewModel.StopAutoRetry();
        StopPollTimer();
    }

    /// <summary>
    /// Останавливает опрос и автоповтор перед переходом на другой экран.
    /// </summary>
    /// <remarks>
    /// Shell не поднимает <c>OnDisappearing</c> у страницы, поверх которой открыли
    /// следующую, поэтому область видимости и таймер снимаются здесь явно.
    /// </remarks>
    private void SuspendPolling()
    {
        _visibility?.Dispose();
        _visibility = null;
        _isVisible = false;
        _viewModel.StopAutoRetry();
        StopPollTimer();
    }

    /// <summary>
    /// Тик таймера: тихое обновление карточки.
    /// </summary>
    /// <param name="sender">Таймер.</param>
    /// <param name="e">Аргументы события.</param>
    private async void OnPollTimerTick(object? sender, EventArgs e) => await PollOnceAsync();

    /// <summary>
    /// Один тик опроса без наложения на уже идущий.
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
            await _viewModel.AutoRefreshAsync();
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
    /// Создаёт таймер двенадцатисекундного опроса.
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
    /// Объявляет скринридеру ошибку или объявление, когда они появились.
    /// </summary>
    /// <remarks>
    /// Тихий опрос эти свойства не трогает, поэтому объявление не звучит на каждом тике.
    /// </remarks>
    /// <param name="sender">ViewModel.</param>
    /// <param name="e">Имя изменившегося свойства.</param>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AdminSupportRequestViewModel.IsCustomerContextVisible))
        {
            // Контекст свернули — лента снова видна; возвращаем её к последним сообщениям.
            if (!_viewModel.IsCustomerContextVisible)
            {
                ScheduleScrollToEnd();
            }

            return;
        }

        if (e.PropertyName == nameof(AdminSupportRequestViewModel.ReplyError))
        {
            Announce(_viewModel.ReplyError);
        }
        else if (e.PropertyName == nameof(AdminSupportRequestViewModel.ActionError))
        {
            Announce(_viewModel.ActionError);
        }
        else if (e.PropertyName == nameof(AdminSupportRequestViewModel.Announcement))
        {
            Announce(_viewModel.Announcement);
        }
        else if (e.PropertyName == nameof(AdminSupportRequestViewModel.RefreshError))
        {
            Announce(_viewModel.RefreshError);
        }
    }

    /// <summary>
    /// Озвучивает непустой текст, пока экран видим.
    /// </summary>
    /// <param name="text">Текст ошибки или объявления.</param>
    private void Announce(string? text)
    {
        if (_isVisible && !string.IsNullOrWhiteSpace(text))
        {
            SemanticScreenReader.Default.Announce(text);
        }
    }

    /// <summary>
    /// Объявляет новое сообщение клиента и планирует прокрутку ленты.
    /// </summary>
    /// <param name="sender">Коллекция сообщений.</param>
    /// <param name="e">Аргументы изменения.</param>
    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        AnnounceIfNeeded(e);
        ScheduleScrollToEnd();
    }

    /// <summary>
    /// Озвучивает одно новое сообщение клиента, пока лента загружена и страница видна.
    /// </summary>
    /// <remarks>
    /// Ответы оператора и строки первой загрузки не объявляются. Полная пересборка
    /// коллекции (Reset) взводит запрет до конца текущей синхронной синхронизации: строки,
    /// добавленные сразу после неё, не звучат пачкой. Как и в чате поддержки, это не
    /// зависит от того, открыта ли сейчас сама лента: новое сообщение клиента важно
    /// услышать и в раскрытом контексте.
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
            || !_viewModel.ShowContent
            || _suppressAnnouncements
            || e.Action != NotifyCollectionChangedAction.Add
            || e.NewItems is not { Count: 1 }
            || e.NewItems[0] is not AdminSupportMessageItem { IsCustomer: true } message)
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
        if (!_isVisible
            || !_viewModel.ShowContent
            || _viewModel.IsCustomerContextVisible
            || _scrollScheduled)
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
            || _viewModel.IsCustomerContextVisible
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
            // Список ещё не разложен: следующий показ или изменение ленты повторит прокрутку.
        }
    }
}
