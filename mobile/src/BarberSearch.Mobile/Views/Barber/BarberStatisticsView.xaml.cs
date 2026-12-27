using System.ComponentModel;
using System.Globalization;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Views.Barber;

/// <summary>
/// Вид «Статистика» мастера: период, плитки, клиенты, услуги, ритм, отзывы, салоны
/// и «Как считаем».
/// </summary>
/// <remarks>
/// <para>
/// Вид резолвится из DI и получает ViewModel конструктором, поэтому
/// <see cref="BindableObject.BindingContext"/> — один и тот же
/// <see cref="BarberStatisticsViewModel"/> и для страницы маршрута, и для раздела
/// кабинета: страница лишь хостит этот вид, а кабинет показывает его вместо отдельной
/// страницы.
/// </para>
/// <para>
/// Вид не знает ни про Shell-страницу, ни про владельца кабинета: профиль мастера и
/// жизненный цикл ему сообщает тот, кто его показывает. Кнопка «Открыть записи» поднимает
/// событие <see cref="OpenBookingsRequested"/>, а маршрут на форму входа остаётся за самим
/// видом, потому что у статистики нет собственной формы входа.
/// </para>
/// <para>
/// Состояние «Как считаем» — единственное, что живёт здесь: это чистый показ (видимость
/// панели и поворот шеврона), а не данные, и ViewModel о нём не знает.
/// </para>
/// </remarks>
public partial class BarberStatisticsView : ContentView
{
    /// <summary>
    /// Период кнопки пустого состояния: к нему возвращает «30 дней».
    /// </summary>
    private const int EmptyStateDays = 30;

    private readonly BarberStatisticsViewModel _viewModel;

    /// <summary>
    /// Панель «Как считаем» раскрыта: состояние показа, а не данных.
    /// </summary>
    private bool _isHowWeCountOpen;

    /// <summary>
    /// Создаёт вид и привязывает его к ViewModel.
    /// </summary>
    /// <param name="viewModel">Состояние экрана.</param>
    public BarberStatisticsView(BarberStatisticsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();

        _viewModel = viewModel;

        BindingContext = viewModel;

        // Подсветка пресетов зависит от состояния ViewModel, а не от последнего нажатия:
        // период меняют ещё Initialize и «Применить», и кнопка обязана совпадать с ними.
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        ApplyPresetStyles();
    }

    /// <summary>
    /// Состояние экрана: странице нужно оно для жизненного цикла и освобождения,
    /// кабинету — как общий контракт раздела.
    /// </summary>
    public BarberStatisticsViewModel ViewModel => _viewModel;

    /// <summary>
    /// Просит показать «Записи»: переход делает тот, кто показывает вид.
    /// </summary>
    /// <remarks>
    /// Событие без данных: индекс раздела известен стороне, которая показывает вид.
    /// Вид остаётся свободным от Shell и от класса страницы кабинета.
    /// </remarks>
    public event EventHandler? OpenBookingsRequested;

    /// <summary>
    /// Перекрашивает пресеты, когда ViewModel сменила выбранный период.
    /// </summary>
    /// <param name="sender">ViewModel экрана.</param>
    /// <param name="e">Имя изменившегося свойства.</param>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(BarberStatisticsViewModel.SelectedPresetDays))
        {
            return;
        }

        // Свойство мог сменить и цикл автоповтора, а он живёт вне потока разметки: стиль
        // кнопки — это UI, поэтому на чужом потоке сначала переходим на поток вида.
        if (Dispatcher.IsDispatchRequired)
        {
            Dispatcher.Dispatch(ApplyPresetStyles);

            return;
        }

        ApplyPresetStyles();
    }

    /// <summary>
    /// Подсвечивает применённый период: один пресет или «Свои даты».
    /// </summary>
    /// <remarks>
    /// <para>
    /// Стиль выбирается здесь, а не в XAML: <c>DataTrigger</c> с <c>Setter</c> на
    /// <c>BackgroundColor</c> оставляет локальное значение после возврата условия, и кнопка
    /// осталась бы залитой (та же причина, по которой сегменты кабинета красит
    /// <c>SegmentedButtonStyle</c> из code-behind).
    /// </para>
    /// <para>
    /// Подсвечено ровно то, за какой период посчитаны числа: при своих датах
    /// <c>SelectedPresetDays</c> равен <c>null</c>, и тогда залита кнопка панели. Само
    /// раскрытие панели подсветкой не считается — раскрытые поля видны и без неё.
    /// </para>
    /// </remarks>
    private void ApplyPresetStyles()
    {
        var selectedDays = _viewModel.SelectedPresetDays;

        ApplyPresetStyle(PresetWeekButton, selectedDays == 7);
        ApplyPresetStyle(PresetMonthButton, selectedDays == 30);
        ApplyPresetStyle(PresetQuarterButton, selectedDays == 90);
        ApplyPresetStyle(PresetYearButton, selectedDays == 365);
        ApplyPresetStyle(CustomDatesButton, selectedDays is null);
    }

    /// <summary>
    /// Ставит кнопке стиль выбранного или обычного пресета.
    /// </summary>
    /// <param name="button">Кнопка пресета.</param>
    /// <param name="isSelected">Пресет выбран.</param>
    private void ApplyPresetStyle(Button button, bool isSelected)
    {
        var key = isSelected ? "PresetButtonSelected" : "PresetButton";

        if (Resources.TryGetValue(key, out var value) && value is Style style)
        {
            button.Style = style;
        }
    }

    /// <summary>
    /// Запускает пресет периода из нажатой кнопки: 7, 30, 90 или 365 дней.
    /// </summary>
    /// <remarks>
    /// Один обработчик на четыре кнопки: параметр приходит строкой из XAML, поэтому
    /// разбирается здесь. Неизвестный параметр — не жест, а ошибка разметки, и ничего
    /// не загружается.
    /// </remarks>
    /// <param name="sender">Нажатая кнопка с <c>CommandParameter</c>.</param>
    /// <param name="e">Аргументы нажатия.</param>
    private async void OnPresetClicked(object? sender, EventArgs e)
    {
        if (sender is not Button button
            || !int.TryParse(
                button.CommandParameter?.ToString(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var days))
        {
            return;
        }

        // Пресет — это не свои даты: панель закрывается, и подсвеченной остаётся одна
        // кнопка. Иначе выбранный пресет и открытая панель светились бы вместе.
        _viewModel.IsCustomPeriodOpen = false;

        await _viewModel.SelectPresetAsync(days);
    }

    /// <summary>
    /// Раскрывает или прячет панель своих дат.
    /// </summary>
    /// <param name="sender">Кнопка «Свои даты».</param>
    /// <param name="e">Аргументы нажатия.</param>
    private void OnCustomDatesTapped(object? sender, EventArgs e) =>
        _viewModel.IsCustomPeriodOpen = !_viewModel.IsCustomPeriodOpen;

    /// <summary>
    /// Применяет свои даты: ViewModel проверяет границы и загружает период.
    /// </summary>
    /// <param name="sender">Кнопка «Применить».</param>
    /// <param name="e">Аргументы нажатия.</param>
    private async void OnApplyCustomPeriodClicked(object? sender, EventArgs e) =>
        await _viewModel.ApplyCustomPeriodAsync();

    /// <summary>
    /// Передаёт тумблер «Сравнить с прошлым периодом» ViewModel.
    /// </summary>
    /// <remarks>
    /// Привязка <c>IsToggled</c> односторонняя: положение приходит от ViewModel, а действие
    /// запускается только когда тумблер сдвинул человек. Событие, поднятое самой привязкой,
    /// отличается тем, что новое положение уже совпадает с состоянием ViewModel, — его и
    /// пропускаем, иначе каждая загрузка периода начинала бы вторую по кругу.
    /// </remarks>
    /// <param name="sender">Тумблер сравнения.</param>
    /// <param name="e">Новое положение тумблера.</param>
    private async void OnCompareToggled(object? sender, ToggledEventArgs e)
    {
        if (_viewModel.Compare == e.Value)
        {
            return;
        }

        await _viewModel.SetCompareAsync(e.Value);
    }

    /// <summary>
    /// Возвращает к пресету «30 дней» из пустого состояния.
    /// </summary>
    /// <param name="sender">Кнопка «30 дней».</param>
    /// <param name="e">Аргументы нажатия.</param>
    private async void OnEmptyMonthClicked(object? sender, EventArgs e)
    {
        // Тот же пресет, что и в панели периода: свои даты при этом закрываются.
        _viewModel.IsCustomPeriodOpen = false;

        await _viewModel.SelectPresetAsync(EmptyStateDays);
    }

    /// <summary>
    /// Просит показать «Записи»: событие принимает сторона, которая показывает вид.
    /// </summary>
    /// <param name="sender">Кнопка «Открыть записи».</param>
    /// <param name="e">Аргументы нажатия.</param>
    private void OnOpenBookingsClicked(object? sender, EventArgs e) =>
        OpenBookingsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Возврат на форму входа в «Профиле»: у статистики нет собственной формы входа.
    /// </summary>
    /// <param name="sender">Кнопка «Войти».</param>
    /// <param name="e">Аргументы нажатия.</param>
    private async void OnSignInClicked(object? sender, EventArgs e) =>
        await Shell.Current.GoToAsync("//profile");

    /// <summary>
    /// Раскрывает или сворачивает «Как считаем» и поворачивает шеврон.
    /// </summary>
    /// <remarks>
    /// Поворот — единственное, что вид делает с шевроном: высоту строк не анимируем,
    /// потому что дешёвой анимации высоты в MAUI нет, а твин <c>HeightRequest</c> дерётся
    /// с разметкой. Ошибку поворота глотаем: вид могли закрыть, пока стрелка ехала.
    /// </remarks>
    /// <param name="sender">Строка-заголовок блока.</param>
    /// <param name="e">Аргументы нажатия.</param>
    private async void OnHowWeCountTapped(object? sender, TappedEventArgs e)
    {
        _isHowWeCountOpen = !_isHowWeCountOpen;

        HowWeCountPanel.IsVisible = _isHowWeCountOpen;

        try
        {
            await HowWeCountChevron.RotateToAsync(_isHowWeCountOpen ? 90 : 0, 160, Easing.CubicOut);
        }
        catch (Exception)
        {
            // Вид закрылся во время анимации: показывать нечего.
        }
    }
}
