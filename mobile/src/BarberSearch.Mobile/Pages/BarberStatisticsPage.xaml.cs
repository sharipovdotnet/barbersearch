using System.ComponentModel;
using System.Globalization;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Экран «Статистика» мастера: период, плитки, клиенты, услуги, ритм, отзывы, салоны
/// и «Как считаем».
/// </summary>
/// <remarks>
/// <para>
/// Страница резолвится из DI фабрикой маршрута, поэтому ViewModel приходит конструктором.
/// Профиль мастера передаёт кабинет параметром <c>barberProfileId</c>: чужую статистику
/// прочитать нечем, сервер берёт профиль из claim. Он же передаёт и себя (<c>owner</c>) —
/// чтобы кнопка «Открыть записи» могла попросить у кабинета нужный раздел перед возвратом.
/// </para>
/// <para>
/// Экран — страница поверх кабинета, а не пятый раздел: кабинет остаётся
/// четырёхсекционным, а возврат оставляет выбранный раздел на месте. Поэтому
/// <c>Shell.TabBarIsVisible="False"</c>, а системный back просто снимает страницу.
/// </para>
/// <para>
/// Чтения повторяются сами, пока страница видна: <see cref="PageVisibility.Watch"/> сообщает
/// и уход приложения в фон, где <c>OnDisappearing</c> не вызывается. Записей на этом экране
/// нет, поэтому повторяются только чтения, и никакого таймера здесь не заводится.
/// </para>
/// <para>
/// Освобождение ViewModel идёт в <see cref="OnNavigatedFrom"/> по типу навигации, а не в
/// <c>OnDisappearing</c>: исчезновение страницы бывает и без ухода из стека, и отмена
/// источника отмены там отняла бы у экрана идущее чтение. Уход из стека — <c>Pop</c>,
/// <c>PopToRoot</c> или <c>Remove</c>.
/// </para>
/// <para>
/// Состояние «Как считаем» — единственное, что живёт на странице: это чистый показ
/// (видимость панели и поворот шеврона), а не данные, и ViewModel о нём не знает.
/// </para>
/// </remarks>
public partial class BarberStatisticsPage : ContentPage, IQueryAttributable
{
    /// <summary>
    /// Индекс раздела «Записи» в списке разделов кабинета.
    /// </summary>
    private const int BookingsSectionIndex = 0;

    /// <summary>
    /// Период кнопки пустого состояния: к нему возвращает «30 дней».
    /// </summary>
    private const int EmptyStateDays = 30;

    private readonly BarberStatisticsViewModel _viewModel;

    private BarberCabinetPage? _owner;
    private bool _queryApplied;
    private bool _viewModelDisposed;

    /// <summary>
    /// Область «страница видна»: из неё растёт автоповтор упавшего чтения.
    /// </summary>
    private IDisposable? _visibility;

    /// <summary>
    /// Панель «Как считаем» раскрыта: состояние показа, а не данных.
    /// </summary>
    private bool _isHowWeCountOpen;

    /// <summary>
    /// Создаёт экран статистики.
    /// </summary>
    /// <param name="viewModel">Состояние экрана.</param>
    public BarberStatisticsPage(BarberStatisticsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();

        _viewModel = viewModel;

        BindingContext = viewModel;

        // Подсветка пресетов зависит от состояния ViewModel, а не от последнего нажатия:
        // период меняют ещё Initialize и «Применить», и кнопка обязана совпадать с ними.
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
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

        ApplyPresetStyles();

        if (_queryApplied)
        {
            await _viewModel.ActivateAsync();
        }
    }

    /// <summary>
    /// Останавливает автоповтор, пока экран не виден.
    /// </summary>
    /// <remarks>
    /// <see cref="IDisposable.Dispose"/> сам сообщает «скрыта» и снимает подписку на окно,
    /// поэтому отдельного вызова <c>StopAutoRetry</c> здесь нет.
    /// </remarks>
    protected override void OnDisappearing()
    {
        _visibility?.Dispose();
        _visibility = null;

        base.OnDisappearing();
    }

    /// <summary>
    /// Освобождает ViewModel, когда экран уходит из стека.
    /// </summary>
    /// <remarks>
    /// ViewModel зарегистрирован transient и живёт ровно один визит на экран. Тип навигации,
    /// а не <c>OnDisappearing</c>: исчезновение страницы бывает и без закрытия (например,
    /// приложение ушло в фон), и там освобождать ещё нечего. <see cref="IDisposable.Dispose"/>
    /// ViewModel отменяет идущее чтение и отписывается от цикла автоповтора.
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

            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

            _viewModel.Dispose();
        }
    }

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
        // кнопки — это UI, поэтому на чужом потоке сначала переходим на поток страницы.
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
    /// Просит кабинет показать «Записи» и закрывает статистику.
    /// </summary>
    /// <remarks>
    /// Открыть раздел сразу нельзя: между нажатием и возвратом экран статистики ещё показан,
    /// а кабинет применит просьбу на возврате, когда снова активирует раздел. Тот же приём,
    /// что у инбокса уведомлений.
    /// </remarks>
    /// <param name="sender">Кнопка «Открыть записи».</param>
    /// <param name="e">Аргументы нажатия.</param>
    private async void OnOpenBookingsClicked(object? sender, EventArgs e)
    {
        _owner?.RequestSectionAfterPop(BookingsSectionIndex);

        await Shell.Current.GoToAsync("..");
    }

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
    /// Поворот — единственное, что страница делает с шевроном: высоту строк не анимируем,
    /// потому что дешёвой анимации высоты в MAUI нет, а твин <c>HeightRequest</c> дерётся
    /// с разметкой. Ошибку поворота глотаем: страницу могли закрыть, пока стрелка ехала.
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
            // Страница закрылась во время анимации: показывать нечего.
        }
    }
}
