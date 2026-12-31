using System.ComponentModel;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.ViewModels.Barber;
using BarberSearch.Mobile.Controls;
using BarberSearch.Mobile.Views.Barber;
using BarberBookingsSectionView = BarberSearch.Mobile.Views.Barber.BarberBookingsView;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Кабинет мастера: шапка с личностью мастера и колокольчиком, шесть разделов, нижняя
/// панель вкладок и меню «Ещё».
/// </summary>
/// <remarks>
/// <para>
/// Кабинет — не вкладка, а экран поверх стека «Профиля»: роль мастера редкая, и пятая
/// вкладка занимала бы место у всех остальных. Разделы переключаются внутри страницы,
/// поэтому маршрут у кабинета один, а у каждого раздела — общий <c>ContentView</c>
/// вместо собственной страницы: разделу не нужен свой жизненный цикл, его сообщает
/// страница.
/// </para>
/// <para>
/// Список разделов — единственное место, куда добавляется раздел: запись пары
/// «ключ подписи», «lucide-контур» и «фабрика <c>ContentView</c>». Первые четыре раздела
/// строят вкладки нижней панели, а меню «Ещё» показывает скрытые разделы, «Поддержку» и
/// «Мой кабинет»: поэтому новый раздел появляется одной строкой. Экземпляр создаётся из DI лениво — при
/// первом открытии раздела — и живёт до конца страницы: переключение уже созданного
/// раздела — это только <c>IsVisible</c>. Так гейт не раздувает UI-поток всеми
/// XAML-деревьями сразу: видимый раздел один, остальные появляются, когда их выберут.
/// </para>
/// <para>
/// Жизненный цикл повторяет §5 передачи среза: первый проход — <c>InitializeAsync</c>
/// гейта, возврат на уже готовый гейт — тихий <c>ReloadAsync</c>; затем
/// <c>Initialize(profileId)</c> и <c>ActivateAsync</c> активного раздела. Уход и
/// <c>Window.Stopped</c> — <c>Deactivate</c>. Shell не поднимает <c>OnDisappearing</c>
/// при push, поэтому перед переходом на дочерний экран страница гаснет явно — вместе с
/// видимостью и таймерами, — а возврат снова показывает её.
/// </para>
/// <para>
/// Таймеры живут здесь, потому что время — платформенная сущность MAUI. Тридцатисекундный
/// таймер тихо перечитывает «Главную» или «Записи» — тот раздел, который сейчас активен:
/// он молчит, пока активен другой раздел, пока страница не видна, пока гейт не готов, пока
/// идёт мутация и пока на экране диалог причины отмены. Минутный таймер обновляет счётчик
/// непрочитанных; его сбой тихий по построению ViewModel.
/// </para>
/// </remarks>
public partial class BarberCabinetPage : ContentPage
{
    /// <summary>
    /// Интервал тихого обновления «Главной» и «Записей».
    /// </summary>
    private const int SectionsAutoRefreshSeconds = 30;

    /// <summary>
    /// Интервал обновления счётчика непрочитанных.
    /// </summary>
    private const int UnreadRefreshSeconds = 60;

    /// <summary>
    /// Индекс раздела «Главная»: он обновляется по таймеру.
    /// </summary>
    private const int HomeSectionIndex = BarberCabinetSections.Home;

    /// <summary>
    /// Индекс раздела «Записи»: он обновляется по таймеру.
    /// </summary>
    private const int BookingsSectionIndex = BarberCabinetSections.Bookings;

    /// <summary>
    /// Число разделов, попадающих на нижнюю панель отдельными вкладками: «Главная», «Записи»,
    /// «Статистика» и «Расписание». Остальные разделы открываются из меню «Ещё».
    /// </summary>
    private const int PrimaryTabCount = BarberCabinetSections.Salons;

    /// <summary>
    /// Индекс вкладки «Ещё»: она стоит после четырёх вкладок разделов.
    /// </summary>
    private const int MoreTabIndex = PrimaryTabCount;

    /// <summary>
    /// Индекс раздела «Профиль»: перед ним в меню «Ещё» стоит «Мой кабинет».
    /// </summary>
    private const int ProfileSectionIndex = BarberCabinetSections.Profile;

    private readonly BarberCabinetViewModel _viewModel;
    private readonly SectionEntry[] _sections;
    private readonly List<ContentView?> _sectionViews;
    private readonly List<CabinetTab> _tabs = [];
    private readonly Dictionary<CabinetMenuRow, int> _moreMenuSectionIndices = [];

    /// <summary>
    /// Вкладка «Ещё»: на ней показывается бейдж непрочитанных сообщений поддержки, чтобы
    /// мастер видел ответ, не открывая меню.
    /// </summary>
    private CabinetTab? _moreTab;

    /// <summary>
    /// Строка «Поддержка» в меню «Ещё»: на ней тот же бейдж, что и на вкладке.
    /// </summary>
    private CabinetMenuRow? _supportRow;

    private int _activeIndex;
    private int? _requestedSectionIndex;
    private bool _isVisible;
    private bool _isMoreMenuOpen;
    private bool _isActivating;
    private bool _isActivationPending;
    private int _deactivateVersion;
    private int _sectionLoadingVersion;
    private bool _isShellNavigatedSubscribed;
    private Window? _window;
    private IDispatcherTimer? _sectionsTimer;
    private IDispatcherTimer? _unreadTimer;

    /// <summary>
    /// Создаёт кабинет, строит вкладки нижней панели и меню «Ещё» из списка разделов.
    /// </summary>
    /// <param name="viewModel">Гейт сессии, роли и профиля, плюс счётчик непрочитанных.</param>
    /// <param name="services">Контейнер, из которого лениво резолвятся разделы.</param>
    public BarberCabinetPage(BarberCabinetViewModel viewModel, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(services);

        InitializeComponent();

        _viewModel = viewModel;

        // Одна запись — один раздел: подпись вкладки, её lucide-контур и фабрика
        // содержимого. Порядок обязан совпадать с BarberCabinetSections: первые четыре
        // раздела строят вкладки нижней панели, меню «Ещё» показывает скрытые разделы, а
        // дочерние экраны просят раздел по индексу. Список — единственное место, куда
        // добавляется раздел: «Главная», «Статистика», «Салоны» и «Профиль» разрешаются из
        // DI так же, как «Записи» и «Расписание», а не собираются здесь.
        // Статистика — тот же BarberStatisticsView, что у страницы маршрута: отдельная
        // страница остаётся для прямого открытия, а раздел получает общий с ней вид.
        // Имя раздела совпадает с Core-перечислением BarberBookingsView (вид списка),
        // поэтому тип взят через псевдоним — это разные сущности.
        _sections =
        [
            new SectionEntry(
                "Главная",
                CabinetIcons.House,
                () => CreateHomeView(services)),
            new SectionEntry(
                "Записи",
                CabinetIcons.CalendarCheck,
                () => services.GetRequiredService<BarberBookingsSectionView>()),
            new SectionEntry(
                "Статистика",
                CabinetIcons.Chart,
                () => CreateStatisticsView(services)),
            new SectionEntry(
                "Расписание",
                CabinetIcons.CalendarClock,
                () => services.GetRequiredService<BarberScheduleView>()),
            new SectionEntry("Салоны", CabinetIcons.MapPin, () => CreateSalonsView(services)),
            new SectionEntry(
                "Профиль",
                CabinetIcons.UserRound,
                () => services.GetRequiredService<BarberProfileView>()),
        ];

        _sectionViews = new List<ContentView?>(BarberCabinetSections.Count);

        for (var index = 0; index < _sections.Length; index++)
        {
            _sectionViews.Add(null);
        }

        BindingContext = viewModel;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        BuildTabs();
        BuildMoreMenu();
        UpdateSupportBadge();

        // Меню закрыто: шапка и содержимое не исключены из дерева доступности.
        UpdateMenuBackgroundAccessibility();
    }

    /// <summary>
    /// Активный раздел; <c>null</c>, пока его View не создан.
    /// </summary>
    private IBarberCabinetSection? ActiveSection =>
        _sectionViews[_activeIndex]?.BindingContext as IBarberCabinetSection;

    /// <summary>
    /// Раздел «Записи»: его таймеру нужно знать, открыт ли диалог причины отмены.
    /// </summary>
    private BarberBookingsSectionView? BookingsSection =>
        _sectionViews[BookingsSectionIndex] as BarberBookingsSectionView;

    /// <summary>
    /// Раздел «Главная»: ему принадлежит таймер тихого обновления сводки.
    /// </summary>
    private BarberHomeView? HomeSection =>
        _sectionViews[HomeSectionIndex] as BarberHomeView;

    /// <summary>
    /// Появление страницы: гейт, затем первый раздел.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>async void</c> — единственная допустимая форма переопределения. Автоповтор гейта
    /// включается до чтения: сбой, пришедший из него, уже может его запустить.
    /// </para>
    /// <para>
    /// Shell поднимает <c>Appearing</c> и после возврата с дочернего экрана. Готовый гейт
    /// в этом случае перечитывается тихо: <see cref="BarberCabinetViewModel.InitializeAsync"/>
    /// сбросил бы <c>IsReady</c>, и открытые разделы на мгновение исчезли бы. Первый проход
    /// по-прежнему идёт через <c>InitializeAsync</c>.
    /// </para>
    /// </remarks>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        _isVisible = true;

        SubscribeWindowLifecycle();
        SubscribeShellNavigated();

        StartTimers();

        _viewModel.StartAutoRetry();

        if (_viewModel.IsReady)
        {
            await _viewModel.ReloadAsync();
        }
        else
        {
            await _viewModel.InitializeAsync();
        }

        if (_viewModel.IsReady)
        {
            InitializeSections();
        }

        await ApplyRequestedSectionAsync(TakeRequestedSection());

        UpdateTimers();
    }

    /// <summary>
    /// Уход со страницы: раздел, таймеры и автоповтор гаснут, данные остаются.
    /// </summary>
    protected override void OnDisappearing()
    {
        SuspendActivity();

        UnsubscribeWindowLifecycle();
        UnsubscribeShellNavigated();

        base.OnDisappearing();
    }

    /// <summary>
    /// Системный «назад» сначала закрывает меню «Ещё»; закрытое меню отдаёт жест Shell.
    /// </summary>
    /// <returns><c>true</c>, если меню обработало жест и страницу убирать не нужно.</returns>
    protected override bool OnBackButtonPressed()
    {
        if (_isMoreMenuOpen)
        {
            CloseMoreMenu();

            return true;
        }

        return base.OnBackButtonPressed();
    }

    /// <summary>
    /// Строит вкладки нижней панели: четыре раздела из списка и «Ещё». Lucide-контур,
    /// подпись и равная доля ширины — как у TabBar AppShell; у «Ещё» вместо контура три точки.
    /// </summary>
    private void BuildTabs()
    {
        TabBar.ColumnDefinitions.Clear();
        TabBar.Children.Clear();
        _tabs.Clear();

        for (var index = 0; index < PrimaryTabCount; index++)
        {
            AddTab(index, _sections[index].TitleKey, _sections[index].IconData);
        }

        // «Ещё» — не раздел, а вход в меню: у неё нет записи в _sections, но она занимает
        // такую же долю панели и идёт последней, чтобы четыре раздела остались слева.
        // SVG-контура у неё нет: три точки рисует вариант IsEllipsis вкладки.
        AddTab(MoreTabIndex, "Ещё", isEllipsis: true);
        _moreTab = _tabs[MoreTabIndex];

        UpdateTabSelection();
    }

    /// <summary>
    /// Добавляет вкладку в нижнюю панель на заданную долю.
    /// </summary>
    /// <param name="index">Номер доли и индекс вкладки в <c>_tabs</c>.</param>
    /// <param name="titleKey">Русская строка — ключ каталога подписи.</param>
    /// <param name="iconData">
    /// SVG-путь lucide на холсте 24×24; <c>null</c> — у вкладки знак-вариант
    /// (<paramref name="isEllipsis"/>).
    /// </param>
    /// <param name="isEllipsis">Рисовать ли три точки «Ещё» вместо SVG-контура.</param>
    private void AddTab(int index, string titleKey, string? iconData = null, bool isEllipsis = false)
    {
        TabBar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

        var tab = new CabinetTab
        {
            Title = Loc.T(titleKey),
            IconData = iconData ?? string.Empty,
            IsEllipsis = isEllipsis,
        };

        tab.Clicked += OnTabClicked;

        Grid.SetColumn(tab, index);

        TabBar.Children.Add(tab);
        _tabs.Add(tab);
    }

    /// <summary>
    /// Строит меню «Ещё»: разделы вне нижней панели в их порядке, «Поддержку» и «Мой кабинет»
    /// перед «Профилем».
    /// </summary>
    /// <remarks>
    /// <para>
    /// Подписи берутся из тех же ключей, что у вкладок, поэтому язык меняется вместе со
    /// страницей, а новый скрытый раздел появляется в меню одной записью. Разделы, уже
    /// стоящие на нижней панели, в меню не повторяются. «Мой кабинет» наследует знак
    /// <c>house</c> убранной пилюли шапки: это возврат в корень аккаунта, а не ещё один
    /// раздел мастера. «Поддержка» — переход к общему чату, поэтому она тоже не раздел, а
    /// строка-действие со знаком <c>life_buoy</c>.
    /// </para>
    /// <para>
    /// Строки — <see cref="CabinetMenuRow"/>: высота 48 pt, одна нативная цель на строку и
    /// подпись для диктора. Ссылки на разделы запоминаются по строке, а не по номеру в
    /// визуальном дереве, чтобы вставка «Мой кабинет» не сдвигала индексы.
    /// </para>
    /// </remarks>
    private void BuildMoreMenu()
    {
        MoreMenuRows.Children.Clear();
        _moreMenuSectionIndices.Clear();
        _supportRow = null;

        for (var index = PrimaryTabCount; index < _sections.Length; index++)
        {
            if (index == ProfileSectionIndex)
            {
                // «Поддержка» — не раздел кабинета, а переход к общему чату поддержки.
                // Строка стоит перед выходом в «Мой кабинет»: сначала помощь, затем
                // возврат в корень аккаунта и профиль.
                _supportRow = AddMoreMenuRow(
                    "Поддержка",
                    CabinetIcons.LifeBuoy,
                    OnSupportClicked,
                    null);

                AddMoreMenuRow("Мой кабинет", CabinetIcons.House, OnExitToAccountClicked, null);
            }

            AddMoreMenuRow(
                _sections[index].TitleKey,
                _sections[index].IconData,
                OnMoreSectionClicked,
                index);
        }
    }

    /// <summary>
    /// Добавляет строку в меню «Ещё» и, если она ведёт в раздел, запоминает её индекс.
    /// </summary>
    /// <param name="titleKey">Русская строка — ключ подписи.</param>
    /// <param name="iconData">SVG-путь lucide на холсте 24×24.</param>
    /// <param name="handler">Обработчик нажатия строки.</param>
    /// <param name="sectionIndex">
    /// Индекс раздела; <c>null</c> — строка-действие («Поддержка» или «Мой кабинет»).
    /// </param>
    private CabinetMenuRow AddMoreMenuRow(
        string titleKey,
        string iconData,
        EventHandler handler,
        int? sectionIndex)
    {
        var row = new CabinetMenuRow
        {
            Title = Loc.T(titleKey),
            IconData = iconData,
        };

        row.Clicked += handler;

        if (sectionIndex is { } index)
        {
            _moreMenuSectionIndices[row] = index;
        }

        MoreMenuRows.Children.Add(row);

        return row;
    }

    /// <summary>
    /// Показывает на вкладке «Ещё» и на строке «Поддержка» одно и то же число
    /// непрочитанных сообщений поддержки.
    /// </summary>
    /// <remarks>
    /// Оба элемента созданы кодом, поэтому привязка к ViewModel не нужна: страница уже
    /// слушает его <c>PropertyChanged</c> и раздаёт подпись бейджа двум целям. Тот же
    /// счётчик читает клиентская вкладка «Сообщения», поэтому мастер и клиент видят
    /// согласованное число.
    /// </remarks>
    private void UpdateSupportBadge()
    {
        var badge = _viewModel.SupportUnreadBadgeText;

        if (_moreTab is not null)
        {
            _moreTab.BadgeText = badge;
        }

        if (_supportRow is not null)
        {
            _supportRow.BadgeText = badge;
        }
    }

    /// <summary>
    /// Переключает раздел: гасит прежний, создаёт и показывает новый, затем активирует его.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Раздел, открываемый впервые, раздувается здесь: активация получает готовый
    /// <c>ContentView</c>, а ещё не открытые разделы остаются <c>null</c> до своей вкладки.
    /// </para>
    /// <para>
    /// Сборка первого открытия синхронная и заметная, поэтому перед ней показывается плашка
    /// «Загружаем раздел…» и отдаётся кадр: тап подтверждён, а не выглядит мёртвым. Плашка
    /// скрывается до активации, чтобы первый индикатор чтения показал уже сам раздел. Если за
    /// время кадра страницу погасили, гейт перестал быть готов или выбрали другой раздел,
    /// сборка не начинается: плашку гасит и работа достаётся более новому выбору.
    /// </para>
    /// </remarks>
    /// <param name="index">Индекс раздела в списке.</param>
    /// <returns>Задача активации.</returns>
    private async Task SelectSectionAsync(int index)
    {
        if (index < 0 || index >= _sections.Length)
        {
            return;
        }

        // Выбор раздела из меню «Ещё» закрывает его: меню — навигационный слой, а не
        // второй экран. Это же гасит меню, если раздел попросил дочерний экран.
        CloseMoreMenu();

        if (index == _activeIndex)
        {
            return;
        }

        DeactivateActive();

        _activeIndex = index;

        UpdateSectionVisibility();
        UpdateTabSelection();
        UpdateTimers();

        if (!_viewModel.IsReady)
        {
            HideSectionLoading();

            return;
        }

        if (_sectionViews[index] is null)
        {
            var loadingVersion = ShowSectionLoading();

            try
            {
                await Task.Delay(16);

                if (loadingVersion != _sectionLoadingVersion
                    || index != _activeIndex
                    || !_viewModel.IsReady
                    || !_isVisible)
                {
                    return;
                }

                InitializeSections();
            }
            finally
            {
                // Устаревший запрос не гасит плашку более нового: её скроет его владелец.
                if (loadingVersion == _sectionLoadingVersion)
                {
                    HideSectionLoading();
                }
            }
        }
        else
        {
            InitializeSections();
        }

        await ActivateActiveAsync();
    }

    /// <summary>
    /// Показывает плашку сборки раздела и делает запрос её владельцем.
    /// </summary>
    /// <returns>Версия запроса: устаревший запрос не трогает чужую плашку.</returns>
    private int ShowSectionLoading()
    {
        SectionLoading.IsVisible = true;
        SectionLoadingIndicator.IsRunning = true;

        return ++_sectionLoadingVersion;
    }

    /// <summary>
    /// Скрывает плашку сборки раздела: дальше показывается индикатор чтения самого раздела.
    /// </summary>
    private void HideSectionLoading()
    {
        SectionLoadingIndicator.IsRunning = false;
        SectionLoading.IsVisible = false;
    }

    /// <summary>
    /// Гасит плашку и отменяет ожидающий её запрос: страница погашена или гейт не готов.
    /// </summary>
    private void CancelSectionLoading()
    {
        _sectionLoadingVersion++;

        HideSectionLoading();
    }

    /// <summary>
    /// Создаёт и привязывает к профилю только активный раздел; остальные ждут своего открытия.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Метод можно звать после каждого перечитывания <c>/me</c> и при каждом переключении:
    /// для уже созданного раздела повторный вызов ничего не создаёт. Невидимые разделы здесь
    /// не трогаются — иначе гейт снова раздувал бы все шесть XAML-деревьев на UI-потоке.
    /// </para>
    /// <para>
    /// Привязка идёт только при смене профиля: контракт раздела обещает идемпотентность, но
    /// «Профиль» внутри <c>Initialize</c> очищает карточку, и повторный вызов с тем же
    /// профилем сбросил бы показанное в первый скелетон. Поэтому метод можно звать после
    /// каждого перечитывания <c>/me</c> — в том числе после онбординга, когда профиль появился.
    /// </para>
    /// </remarks>
    private void InitializeSections()
    {
        if (_viewModel.BarberProfileId is null)
        {
            return;
        }

        EnsureSectionView(_activeIndex);

        UpdateSectionVisibility();
        UpdateTabSelection();
    }

    /// <summary>
    /// Создаёт раздел по индексу, если его ещё нет, и сразу привязывает его к профилю.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Раздел поднимается из DI при первом открытии: его <c>ContentView</c> — это XAML-дерево
    /// в сотни строк, и создание всех шести на гейте (тысячи строк XAML) заметно
    /// блокировало UI-поток, хотя виден ровно один раздел. Поэтому невидимый раздел создаётся
    /// только когда его выберут, а в <see cref="SectionsHost"/> лежит столько разделов,
    /// сколько человек уже открыл.
    /// </para>
    /// <para>
    /// Привязка выполняется только при смене профиля: контракт раздела обещает
    /// идемпотентность, но «Профиль» внутри <c>Initialize</c> очищает карточку, и
    /// повторный вызов с тем же профилем сбросил бы показанное в первый скелетон.
    /// Смена профиля (выход, другой аккаунт, онбординг) — новый id, и раздел
    /// инициализируется заново.
    /// </para>
    /// </remarks>
    /// <param name="index">Индекс раздела в списке.</param>
    private void EnsureSectionView(int index)
    {
        if (_sectionViews[index] is not { } view)
        {
            view = _sections[index].CreateView();

            view.IsVisible = index == _activeIndex;

            _sectionViews[index] = view;

            SectionsHost.Children.Add(view);
        }

        if (_viewModel.BarberProfileId is { } profileId
            && view.BindingContext is IBarberCabinetSection section
            && section.BarberProfileId != profileId)
        {
            section.Initialize(profileId);
        }
    }

    /// <summary>
    /// Активирует активный раздел; вызов во время активации повторяет её после текущей.
    /// </summary>
    /// <remarks>
    /// Пока идёт чтение, человек может выбрать другой раздел, а инбокс уведомлений —
    /// попросить «Записи». Такой вызов не отбрасывается: он запоминается, и если за время
    /// чтения активным стал другой раздел или прежний был погашен, активация повторяется.
    /// Повтор того же раздела после непрерывного чтения не нужен: оно уже идёт.
    /// </remarks>
    /// <returns>Задача чтения раздела.</returns>
    private async Task ActivateActiveAsync()
    {
        if (!_viewModel.IsReady)
        {
            return;
        }

        if (_isActivating)
        {
            _isActivationPending = true;

            return;
        }

        _isActivating = true;

        try
        {
            int activatedIndex;
            int activatedVersion;

            do
            {
                _isActivationPending = false;

                activatedIndex = _activeIndex;
                activatedVersion = _deactivateVersion;

                InitializeSections();

                if (ActiveSection is { } section)
                {
                    await section.ActivateAsync();
                }
            }
            while (_isActivationPending
                && (activatedIndex != _activeIndex || activatedVersion != _deactivateVersion));
        }
        finally
        {
            _isActivating = false;
        }
    }

    /// <summary>
    /// Активирует раздел, который попросил дочерний экран, либо текущий.
    /// </summary>
    /// <param name="requestedIndex">Индекс раздела из просьбы; <c>null</c> — просьбы нет.</param>
    /// <returns>Задача чтения раздела.</returns>
    private async Task ApplyRequestedSectionAsync(int? requestedIndex)
    {
        if (requestedIndex is { } requested && requested != _activeIndex)
        {
            await SelectSectionAsync(requested);

            return;
        }

        await ActivateActiveAsync();
    }

    /// <summary>
    /// Забирает просьбу дочернего экрана: она относится к одному возврату.
    /// </summary>
    /// <returns>Индекс раздела либо <c>null</c>, если просьбы нет.</returns>
    private int? TakeRequestedSection()
    {
        var requested = _requestedSectionIndex;

        _requestedSectionIndex = null;

        return requested;
    }

    /// <summary>
    /// Гасит страницу: видимость, таймеры, активный раздел и автоповтор гейта.
    /// </summary>
    /// <remarks>
    /// Shell не поднимает <c>OnDisappearing</c> при push, поэтому те же действия нужны
    /// перед уходом на дочерний экран и по событию <c>Push</c> для переходов из разделов.
    /// Открытое меню «Ещё» тоже гасится: оно принадлежит этому экрану, а не следующему.
    /// </remarks>
    private void SuspendActivity()
    {
        _isVisible = false;

        CloseMoreMenu();

        CancelSectionLoading();

        StopTimers();
        DeactivateActive();

        _viewModel.StopAutoRetry();
    }

    /// <summary>
    /// Гасит активный раздел: автоповтор и таймеры раздела останавливаются.
    /// </summary>
    private void DeactivateActive()
    {
        if (ActiveSection is { } section)
        {
            _deactivateVersion++;

            section.Deactivate();
        }
    }

    /// <summary>
    /// Показывает ровно один раздел; остальные остаются в дереве, но невидимы.
    /// </summary>
    private void UpdateSectionVisibility()
    {
        for (var index = 0; index < _sectionViews.Count; index++)
        {
            if (_sectionViews[index] is { } view)
            {
                view.IsVisible = index == _activeIndex;
            }
        }
    }

    /// <summary>
    /// Переключает визуальные состояния вкладок: выбранная красится состояниями
    /// <c>Selected</c>/<c>Unselected</c> в <see cref="CabinetTab"/>, а не цветами из кода.
    /// «Ещё» выбрана, пока открыто меню или пока активен раздел вне первых четырёх
    /// вкладок; при открытом меню вкладки разделов не выбраны, чтобы выбранной оставалась
    /// одна цель.
    /// </summary>
    private void UpdateTabSelection()
    {
        for (var index = 0; index < _tabs.Count; index++)
        {
            _tabs[index].IsSelected = index == MoreTabIndex
                ? _isMoreMenuOpen || _activeIndex >= PrimaryTabCount
                : !_isMoreMenuOpen && index == _activeIndex;
        }
    }

    /// <summary>
    /// Открывает или закрывает меню «Ещё» по нажатию вкладки.
    /// </summary>
    /// <remarks>
    /// До готовности гейта меню не открывается: вкладка в это время скрыта, а первое
    /// появление страницы не должно показывать меню раньше содержимого.
    /// </remarks>
    private void ToggleMoreMenu()
    {
        if (_isMoreMenuOpen)
        {
            CloseMoreMenu();

            return;
        }

        if (!_viewModel.IsReady)
        {
            return;
        }

        _isMoreMenuOpen = true;

        MoreMenuOverlay.IsVisible = true;

        UpdateMenuBackgroundAccessibility();
        UpdateTabSelection();
    }

    /// <summary>
    /// Закрывает меню «Ещё»: нажатием вкладки, затемнения, выбором раздела или уходом со
    /// страницы.
    /// </summary>
    private void CloseMoreMenu()
    {
        if (!_isMoreMenuOpen)
        {
            return;
        }

        _isMoreMenuOpen = false;

        MoreMenuOverlay.IsVisible = false;

        UpdateMenuBackgroundAccessibility();
        UpdateTabSelection();
    }

    /// <summary>
    /// Пока меню «Ещё» открыто, шапка и содержимое под затемнением исключены из дерева
    /// доступности вместе с потомками; после закрытия — возвращены. Нижняя панель вкладок,
    /// затемнение и строки меню не исключаются: панель остаётся рабочей, а меню — читаемым.
    /// </summary>
    private void UpdateMenuBackgroundAccessibility()
    {
        AutomationProperties.SetExcludedWithChildren(HeaderHost, _isMoreMenuOpen);
        AutomationProperties.SetExcludedWithChildren(ContentHost, _isMoreMenuOpen);

#if ANDROID
        // MAUI 10 на Android снимает ExcludedWithChildren без возврата нативного значения:
        // маппер пишет NoHideDescendants только для true, а для false оставляет как есть
        // (dotnet/maui#24628). После закрытия меню возвращаем Auto сами; на iOS MAUI
        // снимает и возвращает AccessibilityElementsHidden сам.
        if (!_isMoreMenuOpen)
        {
            RestoreImportantForAccessibility(HeaderHost);
            RestoreImportantForAccessibility(ContentHost);
        }
#endif
    }

#if ANDROID
    /// <summary>
    /// Возвращает нативному контейнеру обычную доступность после снятия исключения:
    /// обход ошибки MAUI, из-за которой <c>ExcludedWithChildren=false</c> на Android не
    /// отменяет <c>NoHideDescendants</c>.
    /// </summary>
    /// <param name="host">Шапка или содержимое страницы.</param>
    private static void RestoreImportantForAccessibility(Element host)
    {
        if (host.Handler?.PlatformView is Android.Views.View view)
        {
            view.ImportantForAccessibility = Android.Views.ImportantForAccessibility.Auto;
        }
    }
#endif

    /// <summary>
    /// Ограничивает высоту списка меню областью над панелью вкладок.
    /// </summary>
    /// <remarks>
    /// В альбомной ориентации строки меню могут не поместиться над панелью вкладок:
    /// без предела нижние пункты обрезались бы. Предел считается по фактической высоте
    /// области меню: 48 pt оставлены видимым затемнением над списком, 12 pt — отступ
    /// панели от нижнего края (Margin в XAML). Волосяной линии у панели больше нет, а
    /// отступы строк входят в высоту списка. В портретной ориентации строки помещаются
    /// целиком, и прокрутки нет.
    /// </remarks>
    /// <param name="sender">Область меню.</param>
    /// <param name="e">Аргументы изменения размера.</param>
    private void OnMoreMenuOverlaySizeChanged(object? sender, EventArgs e)
    {
        if (MoreMenuOverlay.Height <= 0)
        {
            return;
        }

        MoreMenuScroll.MaximumHeightRequest = Math.Max(0, MoreMenuOverlay.Height - 60);
    }

    /// <summary>
    /// Создаёт таймеры страницы.
    /// </summary>
    private void StartTimers()
    {
        _sectionsTimer ??= CreateSectionsTimer();
        _unreadTimer ??= CreateUnreadTimer();

        UpdateTimers();
    }

    /// <summary>
    /// Останавливает оба таймера, не выбрасывая их.
    /// </summary>
    private void StopTimers()
    {
        _sectionsTimer?.Stop();
        _unreadTimer?.Stop();
    }

    /// <summary>
    /// Запускает или останавливает таймеры по состоянию страницы и раздела.
    /// </summary>
    private void UpdateTimers()
    {
        if (_sectionsTimer is { } sectionsTimer)
        {
            if (ShouldAutoRefreshSections())
            {
                sectionsTimer.Start();
            }
            else
            {
                sectionsTimer.Stop();
            }
        }

        if (_unreadTimer is { } unreadTimer)
        {
            if (_isVisible && _viewModel.IsReady)
            {
                unreadTimer.Start();
            }
            else
            {
                unreadTimer.Stop();
            }
        }
    }

    /// <summary>
    /// Тихое обновление раздела уместно: активна «Главная» или «Записи», страница видна,
    /// гейт готов и нет диалога причины отмены.
    /// </summary>
    /// <returns><c>true</c>, если таймер может тикать.</returns>
    private bool ShouldAutoRefreshSections() =>
        _isVisible
        && _viewModel.IsReady
        && (_activeIndex == HomeSectionIndex || _activeIndex == BookingsSectionIndex)
        && BookingsSection is not { IsPromptOpen: true };

    /// <summary>
    /// Создаёт таймер тихого обновления «Главной» и «Записей».
    /// </summary>
    /// <returns>Таймер с тридцатисекундным интервалом.</returns>
    private IDispatcherTimer CreateSectionsTimer()
    {
        var timer = Dispatcher.CreateTimer();

        timer.Interval = TimeSpan.FromSeconds(SectionsAutoRefreshSeconds);
        timer.Tick += OnSectionsTimerTick;

        return timer;
    }

    /// <summary>
    /// Создаёт таймер счётчика непрочитанных.
    /// </summary>
    /// <returns>Таймер с минутным интервалом.</returns>
    private IDispatcherTimer CreateUnreadTimer()
    {
        var timer = Dispatcher.CreateTimer();

        timer.Interval = TimeSpan.FromSeconds(UnreadRefreshSeconds);
        timer.Tick += OnUnreadTimerTick;

        return timer;
    }

    /// <summary>
    /// Тихо перечитывает активный раздел — «Главную» или «Записи» — но только когда это
    /// разрешено состоянием экрана.
    /// </summary>
    /// <remarks>
    /// У «Записей» время пересчитывается до запроса: «Завершить» и «Неявка» появляются после
    /// начала визита, и тик — единственный момент, когда это видно без действия человека.
    /// «Главная» просто перечитывает сегодняшнюю сводку.
    /// </remarks>
    private async void OnSectionsTimerTick(object? sender, EventArgs e)
    {
        if (!ShouldAutoRefreshSections())
        {
            return;
        }

        if (_activeIndex == HomeSectionIndex)
        {
            if (HomeSection?.ViewModel is { } home)
            {
                await home.AutoRefreshAsync();
            }

            return;
        }

        if (BookingsSection?.ViewModel is not { } bookings)
        {
            return;
        }

        bookings.RecomputeTimes();

        await bookings.AutoRefreshAsync();
    }

    /// <summary>
    /// Тихо обновляет счётчик непрочитанных; сбой съедает сам ViewModel.
    /// </summary>
    private async void OnUnreadTimerTick(object? sender, EventArgs e)
    {
        if (!_isVisible || !_viewModel.IsReady)
        {
            return;
        }

        await _viewModel.RefreshUnreadAsync();
    }

    /// <summary>
    /// Нажатие вкладки нижней панели: «Ещё» переключает меню, остальные — раздел.
    /// </summary>
    private async void OnTabClicked(object? sender, EventArgs e)
    {
        if (sender is not CabinetTab tab)
        {
            return;
        }

        var index = _tabs.IndexOf(tab);

        if (index < 0)
        {
            return;
        }

        if (index == MoreTabIndex)
        {
            ToggleMoreMenu();

            return;
        }

        await SelectSectionAsync(index);
    }

    /// <summary>
    /// Нажатие на личность мастера в шапке: переключает кабинет на раздел «Профиль».
    /// </summary>
    /// <remarks>
    /// Новую страницу не открываем: «Профиль» — уже существующий раздел кабинета, и
    /// <see cref="SelectSectionAsync"/> сам закрывает меню «Ещё», гасит прежний раздел,
    /// запоминает выбор и активирует «Профиль». До готовности гейта ничего не делаем:
    /// разделам ещё не из чего строиться.
    /// </remarks>
    /// <param name="sender">Прозрачная кнопка шапки.</param>
    /// <param name="e">Аргументы нажатия.</param>
    private async void OnIdentityClicked(object? sender, EventArgs e)
    {
        if (!_viewModel.IsReady)
        {
            return;
        }

        await SelectSectionAsync(ProfileSectionIndex);
    }

    /// <summary>
    /// Переключает кабинет на раздел, выбранный строкой меню «Ещё».
    /// </summary>
    /// <remarks>
    /// Индекс берётся из словаря, собранного вместе со строками: «Поддержка» и «Мой кабинет»
    /// не являются разделами и в нём отсутствуют, поэтому нажатие на них сюда не попадает.
    /// </remarks>
    /// <param name="sender">Строка меню.</param>
    /// <param name="e">Аргументы нажатия.</param>
    private async void OnMoreSectionClicked(object? sender, EventArgs e)
    {
        if (sender is not CabinetMenuRow row
            || !_moreMenuSectionIndices.TryGetValue(row, out var index))
        {
            return;
        }

        await SelectSectionAsync(index);
    }

    /// <summary>
    /// Закрывает меню «Ещё» нажатием по затемнению.
    /// </summary>
    /// <param name="sender">Затемнение.</param>
    /// <param name="e">Аргументы жеста.</param>
    private void OnMoreMenuScrimTapped(object? sender, TappedEventArgs e) =>
        CloseMoreMenu();

    /// <summary>
    /// Возврат на форму входа в «Профиле»: у кабинета нет собственной формы входа.
    /// </summary>
    private async void OnSignInClicked(object? sender, EventArgs e) =>
        await Shell.Current.GoToAsync("//profile");

    /// <summary>
    /// Возвращает в «Мой кабинет»: корень «Профиля», открытый под кабинетом.
    /// </summary>
    /// <remarks>
    /// Это та же точка возврата, что была у убранной стрелки «назад» панели навигации
    /// Shell, только теперь она живёт строкой меню «Ещё». Меню, таймеры и активный раздел
    /// останавливаются до перехода, чтобы работа страницы не продолжалась, пока Shell
    /// переключает экраны.
    /// </remarks>
    private async void OnExitToAccountClicked(object? sender, EventArgs e)
    {
        SuspendActivity();

        await Shell.Current.GoToAsync("..");
    }

    /// <summary>
    /// Открывает общий чат поддержки поверх кабинета.
    /// </summary>
    /// <remarks>
    /// Чат, история и переписка закрытого обращения — те же страницы, что у клиента:
    /// отдельного экрана поддержки для мастера нет. Источник передаётся строкой запроса,
    /// чтобы возврат из истории закрытого обращения не уводил мастера в клиентскую
    /// вкладку «Сообщения», а оставлял в стеке кабинета. Перед переходом страница гаснет,
    /// как и перед остальными дочерними экранами: Shell не поднимает <c>OnDisappearing</c>
    /// при push.
    /// </remarks>
    /// <param name="sender">Строка «Поддержка» в меню «Ещё».</param>
    /// <param name="e">Аргументы нажатия.</param>
    private async void OnSupportClicked(object? sender, EventArgs e)
    {
        SuspendActivity();

        await Shell.Current.GoToAsync(SupportRoutes.SupportUri(fromCabinet: true));
    }

    /// <summary>
    /// Открывает онбординг, когда роль есть, а профиля мастера ещё нет.
    /// </summary>
    private async void OnCreateProfileClicked(object? sender, EventArgs e)
    {
        SuspendActivity();

        await Shell.Current.GoToAsync(BarberCabinetRoutes.Onboarding);
    }

    /// <summary>
    /// Открывает инбокс уведомлений и передаёт ему профиль мастера.
    /// </summary>
    /// <remarks>
    /// Профиль нужен инбоксу, чтобы прочитать счётчик и список: собственного <c>/me</c>
    /// у него нет. Себя страница передаёт как <c>owner</c>, чтобы инбокс мог попросить
    /// «Записи» на возврате. Страница гаснет до перехода — Shell не поднимает
    /// <c>OnDisappearing</c> при push, и таймеры иначе тикали бы под чужой страницей.
    /// </remarks>
    private async void OnBellTapped(object? sender, EventArgs e)
    {
        // Инбокс читает список по профилю мастера: до готовности гейта профиля нет,
        // и открывать страницу, которая сразу закроется, незачем.
        if (_viewModel.BarberProfileId is not { } profileId)
        {
            return;
        }

        SuspendActivity();

        // Профиль нужен инбоксу для чтения, а сама страница — чтобы попросить «Записи»
        // на возврате: строка уведомления ведёт именно туда.
        await Shell.Current.GoToAsync(
            BarberCabinetRoutes.Notifications,
            new Dictionary<string, object>
            {
                ["owner"] = this,
                ["barberProfileId"] = profileId,
            });
    }

    /// <summary>
    /// Просит кабинет открыть раздел после возврата с дочернего экрана.
    /// </summary>
    /// <remarks>
    /// Нужен инбоксу уведомлений: нажатие на строку ведёт в «Записи», но открыть их сразу
    /// нельзя — между нажатием и возвратом экран уведомлений ещё показан, а кабинет
    /// применяет просьбу на возврате, когда гейт уже прочитан. Поэтому просьба
    /// запоминается здесь, а исполняется в <see cref="OnShellNavigated"/> или
    /// <see cref="OnAppearing"/>. Индекс вне списка игнорируется: разделов ровно столько,
    /// сколько в списке.
    /// </remarks>
    /// <param name="index">Индекс раздела в списке разделов кабинета.</param>
    public void RequestSectionAfterPop(int index)
    {
        if (index >= 0 && index < _sections.Length)
        {
            _requestedSectionIndex = index;
        }
    }

    /// <summary>
    /// Гейт пересчитался: открывает или гасит разделы вместе с ним.
    /// </summary>
    private async void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BarberCabinetViewModel.SupportUnreadBadgeText))
        {
            UpdateSupportBadge();

            return;
        }

        if (e.PropertyName != nameof(BarberCabinetViewModel.IsReady))
        {
            return;
        }

        if (!_viewModel.IsReady)
        {
            CloseMoreMenu();

            CancelSectionLoading();

            DeactivateActive();
            UpdateTimers();

            return;
        }

        InitializeSections();
        UpdateTimers();

        await ApplyRequestedSectionAsync(TakeRequestedSection());
    }

    /// <summary>
    /// Переход Shell: уход на дочерний экран гасит страницу, возврат — снова показывает.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Shell не поднимает <c>OnDisappearing</c> при push, поэтому видимость и таймеры
    /// снимаются здесь — в том числе для переходов из разделов. Иначе после возврата
    /// из фона под дочерним экраном 30-секундный и минутный таймеры продолжили бы тикать.
    /// </para>
    /// <para>
    /// Гаснет страница только на push <em>поверх</em> кабинета. Событие приходит и на
    /// переход, который открыл сам кабинет (<c>BarberCabinetRoutes.IsCabinetLocation</c>),
    /// и на нём гашение оставило бы страницу «скрытой», хотя она только что появилась:
    /// таймеры не запустились бы до первого возврата с дочернего экрана, а лента дня
    /// перестала бы перечитываться сама.
    /// </para>
    /// <para>
    /// На <c>Pop</c> страница снова видима, а гейт и раздел перечитывает
    /// <c>OnAppearing</c>, который Shell поднимает на этом же возврате. Просьба инбокса
    /// уведомлений исполняется один раз: она относится к конкретному возврату.
    /// </para>
    /// </remarks>
    private async void OnShellNavigated(object? sender, ShellNavigatedEventArgs e)
    {
        if (e.Source == ShellNavigationSource.Push)
        {
            // Переход, который открыл сам кабинет, — не уход со страницы: состояние уже
            // указывает на кабинет, и гасить его на собственном появлении нельзя. Иначе
            // `_isVisible` остаётся false, `UpdateTimers` не запускает тридцатисекундное
            // обновление «Записей» (и минутный счётчик непрочитанных), и день перестаёт
            // перечитываться до первого возврата с дочернего экрана.
            if (!BarberCabinetRoutes.IsCabinetLocation(e.Current?.Location?.OriginalString))
            {
                SuspendActivity();
            }

            return;
        }

        if (e.Source != ShellNavigationSource.Pop)
        {
            return;
        }

        _isVisible = true;

        StartTimers();

        _viewModel.StartAutoRetry();

        if (!_viewModel.IsReady)
        {
            // Гейт ещё читается: просьбу применит OnAppearing после его готовности.
            return;
        }

        await ApplyRequestedSectionAsync(TakeRequestedSection());
    }

    /// <summary>
    /// Подписывается на переход приложения в фон и обратно.
    /// </summary>
    private void SubscribeWindowLifecycle()
    {
        if (Window is not { } window)
        {
            return;
        }

        _window = window;

        window.Stopped -= OnWindowStopped;
        window.Stopped += OnWindowStopped;
        window.Resumed -= OnWindowResumed;
        window.Resumed += OnWindowResumed;
    }

    /// <summary>
    /// Снимает подписку на жизненный цикл окна.
    /// </summary>
    private void UnsubscribeWindowLifecycle()
    {
        if (_window is not { } window)
        {
            return;
        }

        window.Stopped -= OnWindowStopped;
        window.Resumed -= OnWindowResumed;

        _window = null;
    }

    /// <summary>
    /// Подписывается на навигацию Shell: возврат с дочернего экрана.
    /// </summary>
    private void SubscribeShellNavigated()
    {
        if (_isShellNavigatedSubscribed || Shell.Current is not { } shell)
        {
            return;
        }

        shell.Navigated += OnShellNavigated;
        _isShellNavigatedSubscribed = true;
    }

    /// <summary>
    /// Снимает подписку на навигацию Shell.
    /// </summary>
    private void UnsubscribeShellNavigated()
    {
        if (!_isShellNavigatedSubscribed || Shell.Current is not { } shell)
        {
            return;
        }

        shell.Navigated -= OnShellNavigated;
        _isShellNavigatedSubscribed = false;
    }

    /// <summary>
    /// Приложение ушло в фон: меню, раздел и таймеры гаснут, сеть не опрашивается.
    /// </summary>
    private void OnWindowStopped(object? sender, EventArgs e)
    {
        CloseMoreMenu();

        StopTimers();
        DeactivateActive();
        _viewModel.StopAutoRetry();
    }

    /// <summary>
    /// Приложение снова на экране: таймеры возвращаются, раздел активируется заново.
    /// </summary>
    private async void OnWindowResumed(object? sender, EventArgs e)
    {
        if (!_isVisible)
        {
            return;
        }

        StartTimers();

        _viewModel.StartAutoRetry();

        await _viewModel.RefreshUnreadAsync();

        await ActivateActiveAsync();
    }

    /// <summary>
    /// Создаёт раздел «Главная» и подписывается на его два действия: форму записи
    /// клиента и переход к «Записям» по строкам «Требуют внимания».
    /// </summary>
    /// <remarks>
    /// Подписка живёт столько же, сколько раздел: он создаётся один раз и до конца
    /// страницы, поэтому отписка не нужна — событие уходит вместе с экземпляром.
    /// </remarks>
    /// <param name="services">Контейнер, из которого резолвится раздел.</param>
    /// <returns>Раздел «Главная».</returns>
    private BarberHomeView CreateHomeView(IServiceProvider services)
    {
        var view = services.GetRequiredService<BarberHomeView>();

        view.CreateBookingRequested += OnHomeCreateBookingRequested;
        view.OpenBookingsRequested += OnHomeOpenBookingsRequested;

        return view;
    }

    /// <summary>
    /// Переключает кабинет на раздел «Записи» по строкам «Требуют внимания» на «Главной».
    /// </summary>
    /// <remarks>
    /// Раздел уже создан или будет создан обычным путём переключения; владелец формы здесь
    /// не нужен, потому что форма не открывается. Возврат на «Главную» снова активирует её
    /// и перечитает сводку.
    /// </remarks>
    /// <param name="sender">Раздел «Главная».</param>
    /// <param name="e">Аргументы события раздела.</param>
    private async void OnHomeOpenBookingsRequested(object? sender, EventArgs e) =>
        await SelectSectionAsync(BookingsSectionIndex);

    /// <summary>
    /// Создаёт раздел «Статистика» и подписывается на его кнопку «Открыть записи».
    /// </summary>
    /// <remarks>
    /// Подписка живёт столько же, сколько раздел: он создаётся один раз и до конца
    /// страницы, поэтому отписка не нужна — событие уходит вместе с экземпляром. Вид
    /// резолвится из DI и получает собственный transient ViewModel, как и страница маршрута.
    /// </remarks>
    /// <param name="services">Контейнер, из которого резолвится раздел.</param>
    /// <returns>Раздел «Статистика».</returns>
    private BarberStatisticsView CreateStatisticsView(IServiceProvider services)
    {
        var view = services.GetRequiredService<BarberStatisticsView>();

        view.OpenBookingsRequested += OnStatisticsOpenBookingsRequested;

        return view;
    }

    /// <summary>
    /// Переключает кабинет на раздел «Записи» по кнопке «Открыть записи» в статистике.
    /// </summary>
    /// <remarks>
    /// В отличие от страницы маршрута, статистика здесь — раздел кабинета, поэтому переход
    /// не толкает и не снимает страницу Shell: кабинет просто меняет видимый раздел.
    /// </remarks>
    /// <param name="sender">Раздел «Статистика».</param>
    /// <param name="e">Аргументы события раздела.</param>
    private async void OnStatisticsOpenBookingsRequested(object? sender, EventArgs e) =>
        await SelectSectionAsync(BookingsSectionIndex);

    /// <summary>
    /// Открывает форму записи клиента по кнопке «Записать клиента» на «Главной» и передаёт
    /// ей владельца — раздел «Записи» кабинета.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Раздел «Записи» создаётся до перехода, даже если человек ещё не открывал его:
    /// форма объявляет созданную запись владельцу, и без раздела результат потерялся бы.
    /// Владелец остаётся скрытым: на время формы кабинет гаснет, а на возврате видимой
    /// снова становится активная «Главная».
    /// </para>
    /// <para>
    /// Если владельца получить нельзя, форма не открывается: без него она закрылась бы
    /// сразу, а запись некуда было бы объявить. Страница гаснет до перехода по той же
    /// причине, что и у остальных дочерних экранов: Shell не поднимает
    /// <c>OnDisappearing</c> при push, и таймеры иначе тикали бы под чужой страницей.
    /// </para>
    /// </remarks>
    /// <param name="sender">Раздел «Главная».</param>
    /// <param name="e">Аргументы события раздела.</param>
    private async void OnHomeCreateBookingRequested(object? sender, EventArgs e)
    {
        EnsureSectionView(BookingsSectionIndex);

        if (BookingsSection?.ViewModel is not { } bookings)
        {
            return;
        }

        SuspendActivity();

        await Shell.Current.GoToAsync(
            BarberCabinetRoutes.CreateBooking,
            new Dictionary<string, object>
            {
                ["owner"] = bookings,
            });
    }

    /// <summary>
    /// Создаёт раздел «Салоны» и подписывается на его переходы: к правке данных салона, его
    /// составу, часам работы, к форме создания собственного места и к форме добавления из
    /// каталога.
    /// </summary>
    /// <remarks>
    /// Подписка живёт столько же, сколько раздел: он создаётся один раз и до конца
    /// страницы, поэтому отписка не нужна — событие уходит вместе с экземпляром.
    /// </remarks>
    /// <param name="services">Контейнер, из которого резолвится раздел.</param>
    /// <returns>Раздел «Салоны».</returns>
    private BarberSalonsView CreateSalonsView(IServiceProvider services)
    {
        var view = services.GetRequiredService<BarberSalonsView>();

        view.EditSalonRequested += OnSalonsEditRequested;
        view.SalonBarbersRequested += OnSalonsBarbersRequested;
        view.SalonHoursRequested += OnSalonsHoursRequested;
        view.CreateSalonRequested += OnSalonsCreateRequested;
        view.AddSalonRequested += OnSalonsAddRequested;

        return view;
    }

    /// <summary>
    /// Открывает правку данных салона и передаёт ей раздел «Салоны» владельцем.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Владелец нужен, чтобы форма объявила результат в баннере раздела и закрылась:
    /// «Данные салона сохранены.» увидит человек на возврате. Сама строка салона едет
    /// объектом маршрута: в ней уже есть всё для предзаполнения, и второй запрос за тем же
    /// салоном на переходе был бы лишним.
    /// </para>
    /// <para>
    /// <c>ActivateAsync</c> здесь не зовётся: кабинет перечитывает активный раздел на Pop
    /// (<c>OnAppearing</c> → <c>ApplyRequestedSectionAsync</c> → <c>ActivateActiveAsync</c>),
    /// и второй вызов был бы вторым запросом за одно возвращение.
    /// </para>
    /// </remarks>
    /// <param name="sender">Раздел «Салоны».</param>
    /// <param name="salon">Строка салона, которую правят.</param>
    private async void OnSalonsEditRequested(object? sender, BarberSalonItem salon)
    {
        if (sender is not BarberSalonsView view)
        {
            return;
        }

        SuspendActivity();

        await Shell.Current.GoToAsync(
            BarberCabinetRoutes.EditSalon,
            new Dictionary<string, object>
            {
                ["owner"] = view.ViewModel,
                ["salon"] = salon,
            });
    }

    /// <summary>
    /// Открывает состав салона и передаёт ему раздел «Салоны» владельцем.
    /// </summary>
    /// <remarks>
    /// Состав меняется на отдельном экране, поэтому после действия раздел перечитывает
    /// список сам — на Pop, как и после формы добавления; объявление о результате
    /// («Мастер откреплён.») пишется прямо в раздел.
    /// </remarks>
    /// <param name="sender">Раздел «Салоны».</param>
    /// <param name="salon">Строка салона, чей состав открывают.</param>
    private async void OnSalonsBarbersRequested(object? sender, BarberSalonItem salon)
    {
        if (sender is not BarberSalonsView view)
        {
            return;
        }

        SuspendActivity();

        await Shell.Current.GoToAsync(
            BarberCabinetRoutes.SalonBarbers,
            new Dictionary<string, object>
            {
                ["owner"] = view.ViewModel,
                ["salon"] = salon,
            });
    }

    /// <summary>
    /// Открывает часы работы салона и передаёт ему раздел «Салоны» владельцем.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Владелец нужен по той же причине, что и на правке данных: страница объявляет результат
    /// («Часы работы сохранены.» или список мастеров за новой рамкой) в баннере раздела и
    /// закрывается. Строка салона едет объектом маршрута: в ней есть название, пояс и
    /// идентификатор, а неделю страница читает сама.
    /// </para>
    /// <para>
    /// <c>ActivateAsync</c> здесь не зовётся: кабинет перечитывает активный раздел на Pop,
    /// и второй вызов был бы вторым запросом за одно возвращение.
    /// </para>
    /// </remarks>
    /// <param name="sender">Раздел «Салоны».</param>
    /// <param name="salon">Строка салона, чьи часы открывают.</param>
    private async void OnSalonsHoursRequested(object? sender, BarberSalonItem salon)
    {
        if (sender is not BarberSalonsView view)
        {
            return;
        }

        SuspendActivity();

        await Shell.Current.GoToAsync(
            BarberCabinetRoutes.SalonHours,
            new Dictionary<string, object>
            {
                ["owner"] = view.ViewModel,
                ["salon"] = salon,
            });
    }

    /// <summary>
    /// Открывает форму создания салона и передаёт ей раздел «Салоны» владельцем.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Владелец нужен, чтобы форма объявила результат в баннере раздела и закрылась:
    /// «Салон отправлен на проверку.» или «Место приёма создано.» увидит человек на
    /// возврате. Профиль мастера передаётся рядом — форма без него закрывается сама.
    /// </para>
    /// <para>
    /// <c>ActivateAsync</c> здесь не зовётся: кабинет перечитывает активный раздел на Pop
    /// (<c>OnAppearing</c> → <c>ApplyRequestedSectionAsync</c> → <c>ActivateActiveAsync</c>),
    /// и второй вызов был бы вторым запросом за одно возвращение.
    /// </para>
    /// </remarks>
    /// <param name="sender">Раздел «Салоны».</param>
    /// <param name="e">Аргументы события раздела.</param>
    private async void OnSalonsCreateRequested(object? sender, EventArgs e)
    {
        if (sender is not BarberSalonsView { ViewModel.BarberProfileId: { } profileId } view)
        {
            return;
        }

        SuspendActivity();

        await Shell.Current.GoToAsync(
            BarberCabinetRoutes.CreateSalon,
            new Dictionary<string, object>
            {
                ["owner"] = view.ViewModel,
                ["barberProfileId"] = profileId,
            });
    }

    /// <summary>
    /// Открывает форму добавления салона из каталога и передаёт ей раздел владельцем.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Владелец нужен, чтобы форма объявила результат в баннере раздела и закрылась:
    /// «Салон добавлен.» увидит человек на возврате. Профиль мастера и признак «есть
    /// салоны» форма берёт у владельца, поэтому отдельных параметров маршрута нет.
    /// </para>
    /// <para>
    /// <c>ActivateAsync</c> здесь не зовётся: кабинет перечитывает активный раздел на Pop
    /// (<c>OnAppearing</c> → <c>ApplyRequestedSectionAsync</c> → <c>ActivateActiveAsync</c>),
    /// и второй вызов был бы вторым запросом за одно возвращение.
    /// </para>
    /// </remarks>
    /// <param name="sender">Раздел «Салоны».</param>
    /// <param name="e">Аргументы события раздела.</param>
    private async void OnSalonsAddRequested(object? sender, EventArgs e)
    {
        if (sender is not BarberSalonsView { ViewModel.BarberProfileId: not null } view)
        {
            return;
        }

        SuspendActivity();

        await Shell.Current.GoToAsync(
            BarberCabinetRoutes.AddSalon,
            new Dictionary<string, object>
            {
                ["owner"] = view.ViewModel,
            });
    }

    /// <summary>
    /// Один раздел кабинета: подпись вкладки, её lucide-контур и фабрика содержимого.
    /// </summary>
    /// <param name="TitleKey">Русская строка — ключ каталога подписи вкладки.</param>
    /// <param name="IconData">SVG-путь lucide на холсте 24×24.</param>
    /// <param name="CreateView">Фабрика раздела; вызывается один раз.</param>
    private sealed record SectionEntry(string TitleKey, string IconData, Func<ContentView> CreateView);
}
