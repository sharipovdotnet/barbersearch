using BarberSearch.Mobile.Core.ViewModels.Barber;
using BarberSearch.Mobile.Views.Barber;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Страница маршрута barber-statistics: тонкая оболочка над <see cref="BarberStatisticsView"/>.
/// </summary>
/// <remarks>
/// <para>
/// Вид резолвится из DI и приносит с собой ViewModel, поэтому у страницы нет ни разметки
/// статистики, ни обработчиков периода: она только добавляет вид в дерево, принимает
/// профиль мастера и кабинет из параметров маршрута и ведёт жизненный цикл.
/// </para>
/// <para>
/// Экран — страница поверх кабинета: <c>Shell.TabBarIsVisible="False"</c>, а системный
/// back просто снимает страницу. Профиль мастера приходит параметром
/// <c>barberProfileId</c>: чужую статистику прочитать нечем, сервер берёт профиль из
/// claim. Необязательный <c>owner</c> нужен кнопке «Открыть записи»: без него статистика
/// работает, просто возврат оставит прежний раздел.
/// </para>
/// <para>
/// Чтения повторяются сами, пока страница видна: <see cref="PageVisibility.Watch"/> сообщает
/// и уход приложения в фон, где <c>OnDisappearing</c> не вызывается. Событие
/// <see cref="BarberStatisticsView.OpenBookingsRequested"/> вид поднимает сам, а страница
/// просит кабинет открыть «Записи» на возврате и закрывает экран; навигацию на форму входа
/// вид тоже выполняет сам, потому что у статистики нет собственной формы.
/// </para>
/// <para>
/// Освобождение ViewModel идёт в <see cref="OnNavigatedFrom"/> по типу навигации, а не в
/// <c>OnDisappearing</c>: исчезновение страницы бывает и без ухода из стека, и отмена
/// источника отмены там отняла бы у экрана идущее чтение. Уход из стека — <c>Pop</c>,
/// <c>PopToRoot</c> или <c>Remove</c>.
/// </para>
/// </remarks>
public partial class BarberStatisticsPage : ContentPage, IQueryAttributable
{
    private readonly BarberStatisticsView _view;
    private readonly BarberStatisticsViewModel _viewModel;

    private BarberCabinetPage? _owner;
    private bool _queryApplied;
    private bool _viewModelDisposed;

    /// <summary>
    /// Область «страница видна»: из неё растёт автоповтор упавшего чтения.
    /// </summary>
    private IDisposable? _visibility;

    /// <summary>
    /// Создаёт страницу маршрута и кладёт в неё готовый вид статистики.
    /// </summary>
    /// <param name="view">Вид статистики с собственной ViewModel.</param>
    public BarberStatisticsPage(BarberStatisticsView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        InitializeComponent();

        _view = view;
        _viewModel = view.ViewModel;

        // Событие «Открыть записи» ведёт в раздел кабинета: сам вид о кабинете не знает.
        _view.OpenBookingsRequested += OnOpenBookingsRequested;

        StatisticsHost.Children.Add(view);
    }

    /// <summary>
    /// Принимает профиль мастера и кабинет, который открыл статистику.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Без профиля читать нечего: Shell создаёт страницу раньше, чем становится известно
    /// содержимое, поэтому единственный разумный выход — сразу закрыться. Кабинет
    /// необязателен: без него статистика работает, просто «Открыть записи» вернёт прежний
    /// раздел.
    /// </para>
    /// <para>
    /// Инициализация одна на страницу: повторный вызов не должен сбрасывать уже прочитанный
    /// период, когда Shell повторно применяет параметры маршрута.
    /// </para>
    /// </remarks>
    /// <param name="query">Параметры маршрута.</param>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (_queryApplied)
        {
            return;
        }

        if (!query.TryGetValue("barberProfileId", out var profileValue)
            || profileValue is not Guid profileId
            || profileId == Guid.Empty)
        {
            Dispatcher.Dispatch(async () => await Shell.Current.GoToAsync(".."));

            return;
        }

        _queryApplied = true;

        if (query.TryGetValue("owner", out var ownerValue) && ownerValue is BarberCabinetPage owner)
        {
            _owner = owner;
        }

        _viewModel.Initialize(profileId);
    }

    /// <summary>
    /// Включает автоповтор и читает период при появлении.
    /// </summary>
    /// <remarks>
    /// Область видимости создаётся до чтения: сбой, пришедший из него, уже может запустить
    /// цикл. Без применённых параметров маршрута читать нечего, поэтому ожидание
    /// <see cref="ApplyQueryAttributes"/> — условие первого чтения, а не гонка.
    /// <c>async void</c> — единственная допустимая форма переопределения.
    /// </remarks>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        // Освобождённый ViewModel не оживает: страница, вернувшаяся после закрытия, — это
        // другой экземпляр, а этот уже снят со стека.
        if (_viewModelDisposed)
        {
            return;
        }

        _visibility?.Dispose();
        _visibility = PageVisibility.Watch(
            this,
            _viewModel.StartAutoRetry,
            _viewModel.StopAutoRetry);

        if (_queryApplied)
        {
            await _viewModel.ActivateAsync();
        }
    }

    /// <summary>
    /// Останавливает автоповтор, пока страница не видна.
    /// </summary>
    /// <remarks>
    /// <see cref="IDisposable.Dispose"/> сам сообщает «скрыта» и снимает подписку на окно,
    /// поэтому отдельного вызова <see cref="BarberStatisticsViewModel.StopAutoRetry"/>
    /// здесь нет.
    /// </remarks>
    protected override void OnDisappearing()
    {
        _visibility?.Dispose();
        _visibility = null;

        base.OnDisappearing();
    }

    /// <summary>
    /// Освобождает ViewModel, когда страница уходит из стека.
    /// </summary>
    /// <remarks>
    /// ViewModel зарегистрирован transient и живёт ровно один визит на страницу. Тип
    /// навигации, а не <c>OnDisappearing</c>: исчезновение страницы бывает и без закрытия
    /// (например, приложение ушло в фон), и там освобождать ещё нечего.
    /// <see cref="IDisposable.Dispose"/> ViewModel отменяет идущее чтение и отписывается от
    /// цикла автоповтора. Событие вида снимается здесь же: страница больше не владеет
    /// кнопкой «Открыть записи».
    /// </remarks>
    /// <param name="args">Тип навигации: закрытие экрана — <c>Pop</c>, <c>PopToRoot</c> или <c>Remove</c>.</param>
    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        base.OnNavigatedFrom(args);

        // Один раз на страницу: Shell может поднять событие и для Pop, и для Remove.
        if (!_viewModelDisposed
            && (args.NavigationType is NavigationType.Pop
                or NavigationType.PopToRoot
                or NavigationType.Remove))
        {
            _viewModelDisposed = true;

            _view.OpenBookingsRequested -= OnOpenBookingsRequested;

            _viewModel.Dispose();
        }
    }

    /// <summary>
    /// Просит кабинет показать «Записи» и закрывает статистику.
    /// </summary>
    /// <remarks>
    /// Открыть раздел сразу нельзя: между нажатием и возвратом экран статистики ещё показан,
    /// а кабинет применит просьбу на возврате, когда снова активирует раздел. Тот же приём,
    /// что у инбокса уведомлений.
    /// </remarks>
    /// <param name="sender">Вид статистики.</param>
    /// <param name="e">Событие без данных.</param>
    private async void OnOpenBookingsRequested(object? sender, EventArgs e)
    {
        _owner?.RequestSectionAfterPop(BarberCabinetSections.Bookings);

        await Shell.Current.GoToAsync("..");
    }
}
