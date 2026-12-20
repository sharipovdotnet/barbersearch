using System.ComponentModel;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.ViewModels.Admin;
using BarberSearch.Mobile.Theming;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Очередь обращений в поддержку: четыре фильтра, строки и переход в карточку.
/// </summary>
/// <remarks>
/// <para>
/// Страница открывается строкой хаба и живёт один визит: возврат из карточки после ответа,
/// закрытия или переоткрытия перечитывает очередь в <see cref="OnAppearing"/>, поэтому
/// изменённая строка приходит с сервера без отдельного события. Переход в карточку — здесь,
/// а не во ViewModel: маршруты Shell принадлежат приложению, а Core про Shell не знает.
/// </para>
/// <para>
/// Страница сама владеет таймером опроса: Core не знает про диспетчер MAUI. Таймер идёт
/// только пока экран видим и приложение на переднем плане, а тик не запускается поверх
/// идущего чтения. Сбой тихого обновления разбирает ViewModel: строки остаются на экране.
/// </para>
/// <para>
/// Ошибки чтения объявляются экранному диктору, пока страница видна: первая страница,
/// догрузка и тихое обновление говорят о себе одним и тем же способом. Подписка на
/// ViewModel живёт только пока страница на экране, поэтому повторное появление не
/// плодит обработчиков.
/// </para>
/// <para>
/// Сегменты фильтра красятся через <see cref="SegmentedButtonStyle"/>: цвета берутся из
/// стилей темы, а не запоминаются в code-behind, поэтому смена темы перекрашивает выбранный
/// сегмент на месте. Там же обновляется доступное имя сегмента: выбранный звучит как
/// «{подпись}, выбрано».
/// </para>
/// </remarks>
public partial class AdminSupportRequestsPage : ContentPage
{
    /// <summary>
    /// Маршрут очереди обращений в Shell.
    /// </summary>
    public const string Route = AdminRoutes.Support;

    /// <summary>
    /// Интервал тихого обновления первой страницы: веб опрашивает очередь раз в 30 секунд.
    /// </summary>
    private const int PollIntervalSeconds = 30;

    private readonly AdminSupportRequestsViewModel _viewModel;

    private IDispatcherTimer? _pollTimer;
    private IDisposable? _visibility;
    private bool _isVisible;
    private bool _isAppearing;
    private bool _isInitialized;
    private bool _isPolling;
    private bool _isNavigating;

    /// <summary>
    /// Создаёт очередь обращений.
    /// </summary>
    /// <param name="viewModel">Состояние очереди.</param>
    public AdminSupportRequestsPage(AdminSupportRequestsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();

        _viewModel = viewModel;

        BindingContext = viewModel;

        UpdateSegmentStyles();
    }

    /// <summary>
    /// Читает очередь при появлении и включает опрос на время показа.
    /// </summary>
    /// <remarks>
    /// Область видимости создаётся до первой загрузки: сбой, пришедший из неё, уже может
    /// запустить автоповтор. Старая область закрывается: Shell не поднимает
    /// <c>OnDisappearing</c> у страницы, поверх которой открыли карточку.
    /// <c>async void</c> здесь — единственная допустимая форма переопределения.
    /// </remarks>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        _isAppearing = true;

        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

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

        UpdateSegmentStyles();
    }

    /// <summary>
    /// Останавливает опрос, автоповтор и снимает подписку на окно.
    /// </summary>
    protected override void OnDisappearing()
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _visibility?.Dispose();
        _visibility = null;
        _isVisible = false;
        _viewModel.StopAutoRetry();
        StopPollTimer();

        base.OnDisappearing();
    }

    /// <summary>
    /// Переключает фильтр на обращения, ждущие ответа поддержки.
    /// </summary>
    /// <param name="sender">Сегмент «Ждут ответа».</param>
    /// <param name="e">Аргументы события.</param>
    private async void OnAwaitingFilterClicked(object? sender, EventArgs e) =>
        await SelectFilterAsync(AdminSupportFilter.Awaiting);

    /// <summary>
    /// Переключает фильтр на обращения, ждущие ответа клиента.
    /// </summary>
    /// <param name="sender">Сегмент «Ждёт клиента».</param>
    /// <param name="e">Аргументы события.</param>
    private async void OnWaitingFilterClicked(object? sender, EventArgs e) =>
        await SelectFilterAsync(AdminSupportFilter.Waiting);

    /// <summary>
    /// Переключает фильтр на закрытые обращения.
    /// </summary>
    /// <param name="sender">Сегмент «Закрыто».</param>
    /// <param name="e">Аргументы события.</param>
    private async void OnClosedFilterClicked(object? sender, EventArgs e) =>
        await SelectFilterAsync(AdminSupportFilter.Closed);

    /// <summary>
    /// Переключает фильтр на все обращения.
    /// </summary>
    /// <param name="sender">Сегмент «Все».</param>
    /// <param name="e">Аргументы события.</param>
    private async void OnAllFilterClicked(object? sender, EventArgs e) =>
        await SelectFilterAsync(AdminSupportFilter.All);

    /// <summary>
    /// Меняет фильтр и перекрашивает сегменты под новую выборку.
    /// </summary>
    /// <param name="filter">Выбранная выборка.</param>
    /// <returns>Задача чтения новой страницы.</returns>
    private async Task SelectFilterAsync(AdminSupportFilter filter)
    {
        if (_viewModel.Filter == filter)
        {
            return;
        }

        var button = FilterButton(filter);

        // Команда меняет Filter синхронно до первого ожидания сети, поэтому подсветку
        // и доступное имя можно обновить сразу, не дожидаясь ответа сервера.
        var selection = _viewModel.SelectFilterCommand.ExecuteAsync(filter);

        UpdateSegmentStyles();

        if (_isVisible && !string.IsNullOrEmpty(button.Text))
        {
            SemanticScreenReader.Default.Announce(Loc.T("{0}, выбрано", button.Text));
        }

        await selection;

        UpdateSegmentStyles();
    }

    /// <summary>
    /// Открывает карточку обращения, которую принесла нажатая строка.
    /// </summary>
    /// <remarks>
    /// Опрос останавливается до перехода: Shell не поднимает <c>OnDisappearing</c> у страницы,
    /// поверх которой открыли следующую, и таймер продолжал бы читать очередь под карточкой.
    /// </remarks>
    /// <param name="sender">Строка списка.</param>
    /// <param name="e">Обращение в параметре жеста.</param>
    private async void OnRequestTapped(object? sender, TappedEventArgs e)
    {
        if (_isNavigating || e.Parameter is not AdminSupportItem item)
        {
            return;
        }

        _isNavigating = true;

        try
        {
            SuspendPolling();

            await Shell.Current.GoToAsync(
                string.Concat(AdminSupportRequestPage.Route, "?id=", item.Id.ToString("D")));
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
            SuspendPolling();

            await Shell.Current.GoToAsync("//profile");
        }
        finally
        {
            _isNavigating = false;
        }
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
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _visibility?.Dispose();
        _visibility = null;
        _isVisible = false;
        _viewModel.StopAutoRetry();
        StopPollTimer();
    }

    /// <summary>
    /// Тик таймера: тихое обновление первой страницы.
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
    /// Создаёт таймер тридцатисекундного опроса.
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
    /// Объявляет экранному диктору ошибку чтения, когда она появилась.
    /// </summary>
    /// <remarks>
    /// Тихий сбой не меняет строки и не показывает индикатор, поэтому без объявления
    /// человек с диктором не узнал бы о неудачном обновлении. Ошибки первой страницы,
    /// догрузки и тихого обновления приходят отдельными свойствами; повтор одного текста
    /// не звучит — <c>SetProperty</c> не поднимает событие для равного значения.
    /// </remarks>
    /// <param name="sender">ViewModel.</param>
    /// <param name="e">Имя изменившегося свойства.</param>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AdminSupportRequestsViewModel.Filter))
        {
            UpdateSegmentStyles();
        }
        else if (e.PropertyName == nameof(AdminSupportRequestsViewModel.ErrorMessage))
        {
            Announce(_viewModel.ErrorMessage);
        }
        else if (e.PropertyName == nameof(AdminSupportRequestsViewModel.LoadMoreError))
        {
            Announce(_viewModel.LoadMoreError);
        }
        else if (e.PropertyName == nameof(AdminSupportRequestsViewModel.RefreshError))
        {
            Announce(_viewModel.RefreshError);
        }
    }

    /// <summary>
    /// Озвучивает непустой текст, пока экран видим.
    /// </summary>
    /// <param name="text">Текст ошибки.</param>
    private void Announce(string? text)
    {
        if (_isVisible && !string.IsNullOrWhiteSpace(text))
        {
            SemanticScreenReader.Default.Announce(text);
        }
    }

    /// <summary>
    /// Подсвечивает выбранный сегмент фильтра и обновляет его доступное имя.
    /// </summary>
    private void UpdateSegmentStyles()
    {
        ApplySegment(AwaitingFilterButton, _viewModel.IsAwaitingFilter);
        ApplySegment(WaitingFilterButton, _viewModel.IsWaitingFilter);
        ApplySegment(ClosedFilterButton, _viewModel.IsClosedFilter);
        ApplySegment(AllFilterButton, _viewModel.IsAllFilter);
    }

    /// <summary>
    /// Красит сегмент и меняет его подпись для экранного диктора.
    /// </summary>
    /// <param name="button">Кнопка сегмента.</param>
    /// <param name="isSelected"><c>true</c> — выбранный сегмент.</param>
    private static void ApplySegment(Button button, bool isSelected)
    {
        SegmentedButtonStyle.Apply(button, isSelected);

        var label = button.Text;

        if (string.IsNullOrEmpty(label))
        {
            return;
        }

        SemanticProperties.SetDescription(
            button,
            isSelected ? Loc.T("{0}, выбрано", label) : label);
    }

    /// <summary>
    /// Возвращает кнопку сегмента выбранного фильтра.
    /// </summary>
    /// <param name="filter">Фильтр.</param>
    /// <returns>Кнопка этого фильтра.</returns>
    private Button FilterButton(AdminSupportFilter filter) => filter switch
    {
        AdminSupportFilter.Waiting => WaitingFilterButton,
        AdminSupportFilter.Closed => ClosedFilterButton,
        AdminSupportFilter.All => AllFilterButton,
        _ => AwaitingFilterButton,
    };
}
