using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.ViewModels.Barber;
using BarberSearch.Mobile.Theming;

namespace BarberSearch.Mobile.Views.Barber;

/// <summary>
/// Раздел «Записи» кабинета: лента выбранного дня, полоса дат, «История» и действия над визитом.
/// </summary>
/// <remarks>
/// <para>
/// Раздел — не страница: он живёт внутри <c>BarberCabinetPage</c>, и жизненный цикл ему
/// сообщает страница. Поэтому перед каждым переходом на дочерний экран раздел сам гасит
/// ViewModel (<c>Deactivate</c>): Shell не поднимает <c>OnDisappearing</c> при push, и
/// автоповтор иначе продолжал бы ходить в сеть под чужой страницей.
/// </para>
/// <para>
/// Действия вызывают методы ViewModel напрямую, а не команды: у методов есть параметр
/// строки, а <c>DisplayPrompt</c> «какой причины» — это платформенный диалог и работа
/// экрана. Ошибки действий ViewModel кладёт в саму строку, поэтому второго места для
/// них здесь нет.
/// </para>
/// <para>
/// Пока открыт диалог причины отмены или неявки, страница не запускает тихое обновление:
/// <see cref="IsPromptOpen"/> читает таймер кабинета. Между закрытием диалога и мутацией
/// нет <c>await</c>, поэтому обновление не может встать между ними.
/// </para>
/// </remarks>
public partial class BarberBookingsView : ContentView
{
    /// <summary>
    /// Предел причины отмены на сервере; клиент повторяет его в счётчике и в диалоге.
    /// </summary>
    private const int CancellationReasonMaxLength = 500;

    /// <summary>
    /// Ширина карточки полосы дат; совпадает с <c>WidthRequest</c> в разметке.
    /// </summary>
    private const double DateCardWidth = 58;

    /// <summary>
    /// Зазор между карточками полосы дат; совпадает с <c>Spacing</c> в разметке.
    /// </summary>
    private const double DateCardSpacing = 6;

    private readonly BarberBookingsViewModel _viewModel;
    private readonly TimeProvider _timeProvider;
    private DateOnly _lastSelectedDate;
    private bool _isScrollingDateStrip;
    private bool _isDateStripScrollPending;
    private int _dateStripScrollVersion;

    /// <summary>
    /// Создаёт раздел и подписывается на события ViewModel.
    /// </summary>
    /// <param name="viewModel">Состояние раздела.</param>
    /// <param name="timeProvider">Часы: «следующий клиент» считается по ним.</param>
    public BarberBookingsView(BarberBookingsViewModel viewModel, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(timeProvider);

        InitializeComponent();

        _viewModel = viewModel;
        _timeProvider = timeProvider;
        _lastSelectedDate = viewModel.SelectedDate;

        // DatePicker.Format разбирает строку как формат даты: английское «Calendar» без
        // кавычек читается как день месяца, поэтому подпись всегда берётся в литерал.
        CalendarPicker.Format = QuoteDateFormatLiteral(Loc.T("Календарь"));

        CalendarPicker.HandlerChanged += OnCalendarPickerHandlerChanged;
        CalendarPicker.Loaded += OnCalendarPickerLoaded;

        DateStripScroll.SizeChanged += OnDateStripLayoutChanged;
        DateStripScroll.Loaded += OnDateStripLayoutChanged;
        DateStripContent.SizeChanged += OnDateStripLayoutChanged;

        BindingContext = viewModel;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Items.CollectionChanged += OnItemsChanged;
        _viewModel.DateOptions.CollectionChanged += OnDateOptionsChanged;
        _viewModel.CreateBookingRequested += OnCreateBookingRequested;
        _viewModel.FillGapRequested += OnFillGapRequested;

        UpdateSegments();
        ApplyCalendarPickerChrome();
    }

    /// <summary>
    /// Состояние раздела: странице нужен он для таймера и для общего контракта раздела.
    /// </summary>
    public BarberBookingsViewModel ViewModel => _viewModel;

    /// <summary>
    /// На экране диалог причины отмены или подтверждение неявки.
    /// </summary>
    /// <remarks>
    /// Читает таймер страницы: пока диалог открыт, тихое обновление списка не запускается,
    /// иначе строка под руками могла бы сменить статус из-за ответа, прочитанного до мутации.
    /// </remarks>
    public bool IsPromptOpen { get; private set; }

    /// <summary>
    /// Вид или выбранный день сменились: перекрашиваются сегменты, пересчитывается
    /// «следующий клиент» и полоса дат подводит выбранную карточку в зону видимости.
    /// </summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BarberBookingsViewModel.View))
        {
            UpdateSegments();
            UpdateNextClient();

            if (_viewModel.IsSchedule)
            {
                ScheduleDateStripScroll();
            }

            return;
        }

        if (e.PropertyName == nameof(BarberBookingsViewModel.SelectedDate))
        {
            UpdateNextClient();

            if (_viewModel.SelectedDate != _lastSelectedDate)
            {
                _lastSelectedDate = _viewModel.SelectedDate;
                ScheduleDateStripScroll();
            }
        }
    }

    /// <summary>
    /// Строки пересобраны: первый будущий визит дня получает бейдж «Следующий клиент».
    /// </summary>
    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        UpdateNextClient();

    /// <summary>
    /// Полоса дат пересобрана: выбранная карточка снова должна быть в зоне видимости.
    /// </summary>
    private void OnDateOptionsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleDateStripScroll();

    /// <summary>
    /// Полоса дат получила размер: теперь смещение выбранной карточки можно посчитать.
    /// </summary>
    private void OnDateStripLayoutChanged(object? sender, EventArgs e) =>
        ScheduleDateStripScroll();

    /// <summary>
    /// Красит выбранный вид записей стилем <c>SegmentButtonSelected</c>.
    /// </summary>
    private void UpdateSegments()
    {
        SegmentedButtonStyle.Apply(ScheduleButton, _viewModel.IsSchedule);
        SegmentedButtonStyle.Apply(PastButton, _viewModel.IsPast);
    }

    /// <summary>
    /// Ставит бейдж «Следующий клиент» первой будущей строке ленты выбранного дня.
    /// </summary>
    /// <remarks>
    /// Признак — принадлежность ленте «Записей»: в «Истории» бейджа нет, а отменённая
    /// запись следующим клиентом не считается. У выбранного будущего дня лента уже
    /// отсортирована по началу визита, поэтому первый подходящий визит и есть ближайший
    /// клиент этого дня — то же правило, по которому ViewModel строит <c>NextClientText</c>.
    /// Строки у видов общие, поэтому признак снимается со всех, а не только с прошлой
    /// отмеченной.
    /// </remarks>
    private void UpdateNextClient()
    {
        var now = _timeProvider.GetUtcNow();
        BarberBookingItem? next = null;

        if (_viewModel.IsSchedule)
        {
            foreach (var item in _viewModel.Items)
            {
                if (!item.IsGap
                    && item.EndAt > now
                    && item.Status is BookingStatus.Pending or BookingStatus.Confirmed)
                {
                    next = item;

                    break;
                }
            }
        }

        foreach (var item in _viewModel.Items)
        {
            item.IsNextClient = ReferenceEquals(item, next);
        }
    }

    /// <summary>
    /// Переключает на «Записи»: ленту выбранного дня.
    /// </summary>
    private async void OnScheduleClicked(object? sender, EventArgs e) =>
        await _viewModel.SelectScheduleCommand.ExecuteAsync(null);

    /// <summary>
    /// Переключает на «Историю».
    /// </summary>
    private async void OnPastClicked(object? sender, EventArgs e) =>
        await _viewModel.SelectPastCommand.ExecuteAsync(null);

    /// <summary>
    /// Выбирает дату в нативном календаре: лента переходит на выбранный день.
    /// </summary>
    /// <remarks>
    /// <c>DatePicker</c> привязан к <c>CalendarDate</c> в одну сторону. Программная
    /// смена даты (тап по карточке полосы) тоже поднимает <c>DateSelected</c> с уже
    /// выбранной датой — такое событие игнорируется, иначе день выбирался бы дважды.
    /// Два разных выбора подряд не отбрасываются: ViewModel сам сериализует догрузку
    /// страниц и оставляет последний выбор.
    /// </remarks>
    private async void OnCalendarDateSelected(object? sender, DateChangedEventArgs e)
    {
        if (e.NewDate is not { } date
            || DateOnly.FromDateTime(date) == _viewModel.SelectedDate)
        {
            return;
        }

        await _viewModel.SelectCalendarDateAsync(date);
    }

    /// <summary>
    /// Убирает нативную подчёркивающую линию поля даты: внутри пилюли она лишняя.
    /// </summary>
    /// <remarks>
    /// Платформенный <c>DatePicker</c> на Android — <c>AppCompatEditText</c> с фоном
    /// <c>layer-list</c>, который рисует линию. Фон снимается у самого нативного поля;
    /// обработчик нажатия остаётся, и системный календарь открывается как прежде.
    /// Вызывается и на <c>HandlerChanged</c>, и на <c>Loaded</c>: после пересоздания
    /// handler'а платформа возвращает заводской фон.
    /// </remarks>
    private void ApplyCalendarPickerChrome()
    {
#if ANDROID
        if (CalendarPicker.Handler?.PlatformView is Android.Widget.EditText field)
        {
            field.Background = null;
        }
#endif
    }

    /// <summary>
    /// Платформа создала или пересоздала поле даты: снова снимаем нативный фон.
    /// </summary>
    private void OnCalendarPickerHandlerChanged(object? sender, EventArgs e) =>
        ApplyCalendarPickerChrome();

    /// <summary>
    /// Повторяет настройку после раскладки: платформа могла вернуть заводской фон.
    /// </summary>
    private void OnCalendarPickerLoaded(object? sender, EventArgs e) =>
        ApplyCalendarPickerChrome();

    /// <summary>
    /// Планирует прокрутку полосы к выбранной карточке после ближайшего кадра раскладки.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>BindableLayout</c> строит карточки после привязки и меняет размер содержимого
    /// асинхронно, поэтому смещение считается по номеру карточки и её ширине, а не по
    /// дочерним представлениям. Пока полоса не измерена, запрос ничего не делает:
    /// <c>SizeChanged</c> и <c>Loaded</c> повторят его, когда размер появится.
    /// </para>
    /// <para>
    /// Версия отбрасывает устаревшие запросы, если дату успели сменить ещё раз; пока идёт
    /// анимация, следующий запрос ставится в очередь и выполняется после её конца.
    /// </para>
    /// </remarks>
    private void ScheduleDateStripScroll()
    {
        if (!_viewModel.IsSchedule)
        {
            return;
        }

        var version = ++_dateStripScrollVersion;

        Dispatcher.Dispatch(async () =>
        {
            if (version == _dateStripScrollVersion)
            {
                await ScrollSelectedDateIntoViewAsync(version);
            }
        });
    }

    /// <summary>
    /// Доводит полосу до выбранной карточки, если та не помещается в окно.
    /// </summary>
    /// <param name="version">Номер запроса: устаревший запрос ничего не двигает.</param>
    /// <returns>Задача анимации прокрутки или её отсутствия.</returns>
    private async Task ScrollSelectedDateIntoViewAsync(int version)
    {
        if (version != _dateStripScrollVersion)
        {
            return;
        }

        var options = _viewModel.DateOptions;

        if (options.Count == 0
            || DateStripScroll.Width <= 0
            || DateStripContent.Width <= 0)
        {
            return;
        }

        var selectedIndex = -1;

        for (var index = 0; index < options.Count; index++)
        {
            if (options[index].IsSelected)
            {
                selectedIndex = index;

                break;
            }
        }

        if (selectedIndex < 0)
        {
            return;
        }

        var viewport = DateStripScroll.Width;
        var cardStart = selectedIndex * (DateCardWidth + DateCardSpacing);
        var cardEnd = cardStart + DateCardWidth;
        var scrollX = DateStripScroll.ScrollX;

        if (cardStart >= scrollX && cardEnd <= scrollX + viewport)
        {
            return;
        }

        var contentWidth = (options.Count * DateCardWidth)
            + ((options.Count - 1) * DateCardSpacing);
        var maxOffset = Math.Max(0, contentWidth - viewport);
        var target = Math.Clamp(
            cardStart - ((viewport - DateCardWidth) / 2),
            0,
            maxOffset);

        if (_isScrollingDateStrip)
        {
            _isDateStripScrollPending = true;

            return;
        }

        _isScrollingDateStrip = true;

        try
        {
            await DateStripScroll.ScrollToAsync(target, DateStripScroll.ScrollY, animated: true);
        }
        finally
        {
            _isScrollingDateStrip = false;
        }

        if (_isDateStripScrollPending)
        {
            _isDateStripScrollPending = false;
            ScheduleDateStripScroll();
        }
    }

    /// <summary>
    /// Оборачивает подпись календаря в литерал формата даты.
    /// </summary>
    /// <remarks>
    /// <c>DatePicker.Format</c> разбирает строку как формат даты: английское «Calendar»
    /// без кавычек превратилось бы в «Calen24ar», потому что <c>d</c> — число дня.
    /// Кавычки делают подпись литералом в обоих языках, остальные символы экранируются.
    /// </remarks>
    private static string QuoteDateFormatLiteral(string caption) =>
        "'" + caption.Replace("'", "\\'", StringComparison.Ordinal) + "'";

    /// <summary>
    /// Подтверждает запись: сервер отвечает <c>204</c>, строка меняет статус на месте.
    /// </summary>
    private async void OnConfirmClicked(object? sender, EventArgs e)
    {
        if (sender is Button { BindingContext: BarberBookingItem item })
        {
            await _viewModel.ConfirmAsync(item);
        }
    }

    /// <summary>
    /// Завершает визит: строка уходит из ленты дня в историю.
    /// </summary>
    private async void OnCompleteClicked(object? sender, EventArgs e)
    {
        if (sender is Button { BindingContext: BarberBookingItem item })
        {
            await _viewModel.CompleteAsync(item);
        }
    }

    /// <summary>
    /// Отмечает неявку после подтверждения: действие необратимо.
    /// </summary>
    private async void OnNoShowClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: BarberBookingItem item })
        {
            return;
        }

        bool accepted;

        try
        {
            IsPromptOpen = true;

            accepted = await ConfirmAsync(
                Loc.T("Отметить неявку?"),
                Loc.T("Запись закроется со статусом «Неявка». Вернуть её или завершить визит после этого нельзя."),
                Loc.T("Отметить неявку"),
                Loc.T("Не отмечать"));
        }
        finally
        {
            IsPromptOpen = false;
        }

        if (!accepted)
        {
            return;
        }

        await _viewModel.MarkNoShowAsync(item);
    }

    /// <summary>
    /// Отменяет запись: причина обязательна и ограничена пятьюстами символами.
    /// </summary>
    /// <remarks>
    /// Механизм тот же, что у клиентской вкладки «Записи»: нативные диалоги платформы.
    /// Пустая причина не отправляется — диалог открывается снова с объяснением, а отмена
    /// самого диалога означает «не отменять запись».
    /// </remarks>
    private async void OnCancelClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: BarberBookingItem item })
        {
            return;
        }

        var page = DialogPage;

        if (page is null)
        {
            return;
        }

        try
        {
            IsPromptOpen = true;

            while (true)
            {
                var answer = await page.DisplayPromptAsync(
                    Loc.T("Отменить запись?"),
                    Loc.T("Укажите причину отмены. Отмена необратима: слот освободится, и время сможет занять другой клиент."),
                    Loc.T("Отменить запись"),
                    Loc.T("Не отменять"),
                    Loc.T("Например: мастер заболел"),
                    CancellationReasonMaxLength,
                    Keyboard.Text);

                if (answer is null)
                {
                    return;
                }

                if (!string.IsNullOrWhiteSpace(answer))
                {
                    await _viewModel.CancelAsync(item, answer.Trim());

                    return;
                }

                await page.DisplayAlertAsync(
                    Loc.T("Причина отмены"),
                    Loc.T("Укажите причину отмены."),
                    Loc.T("Понятно"));
            }
        }
        finally
        {
            IsPromptOpen = false;
        }
    }

    /// <summary>
    /// Меняет цену визита: сумма вводится числом, проверяется локально.
    /// </summary>
    private async void OnPriceClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: BarberBookingItem item })
        {
            return;
        }

        var page = DialogPage;

        if (page is null)
        {
            return;
        }

        try
        {
            IsPromptOpen = true;

            while (true)
            {
                var initial = item.Price.ToString("0.##", Loc.Culture);

                var answer = await page.DisplayPromptAsync(
                    Loc.T("Цена визита"),
                    Loc.T("Новая цена визита."),
                    Loc.T("Сохранить"),
                    Loc.T("Отмена"),
                    null,
                    32,
                    Keyboard.Numeric,
                    initial);

                if (answer is null)
                {
                    return;
                }

                if (TryParsePrice(answer, out var price))
                {
                    await _viewModel.ChangePriceAsync(item, price);

                    return;
                }

                await page.DisplayAlertAsync(
                    Loc.T("Цена визита"),
                    Loc.T("Укажите цену числом."),
                    Loc.T("Понятно"));
            }
        }
        finally
        {
            IsPromptOpen = false;
        }
    }

    /// <summary>
    /// Открывает экран заметки: параметры <c>item</c> и <c>owner</c> — как в §5 среза.
    /// </summary>
    private async void OnNoteClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: BarberBookingItem item })
        {
            return;
        }

        _viewModel.Deactivate();

        await Shell.Current.GoToAsync(
            BarberCabinetRoutes.BookingNote,
            new Dictionary<string, object>
            {
                ["item"] = item,
                ["owner"] = _viewModel,
            });
    }

    /// <summary>
    /// Открывает экран переноса: параметры <c>item</c> и <c>owner</c>.
    /// </summary>
    private async void OnRescheduleClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: BarberBookingItem item })
        {
            return;
        }

        _viewModel.Deactivate();

        await Shell.Current.GoToAsync(
            BarberCabinetRoutes.RescheduleBooking,
            new Dictionary<string, object>
            {
                ["item"] = item,
                ["owner"] = _viewModel,
            });
    }

    /// <summary>
    /// Занимает окно между визитами: та же форма записи, но с готовым временем начала.
    /// </summary>
    private void OnFillGapClicked(object? sender, EventArgs e)
    {
        if (sender is Button { BindingContext: BarberBookingItem item } && item.IsGap)
        {
            _viewModel.FillGapCommand.Execute(item);
        }
    }

    /// <summary>
    /// Звонит клиенту: телефон в строке — единственное место, где PII становится ссылкой.
    /// </summary>
    private async void OnPhoneClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: BarberBookingItem item } || !item.HasPhone)
        {
            return;
        }

        try
        {
            await Launcher.Default.OpenAsync(item.PhoneUri);
        }
        catch (Exception)
        {
            // Набор номера не открылся: экран остаётся как был, причина не блокирует работу.
        }
    }

    /// <summary>
    /// Мастер нажал «Записать клиента».
    /// </summary>
    private async void OnCreateBookingRequested(object? sender, EventArgs e) =>
        await OpenCreateAsync(startAt: null);

    /// <summary>
    /// Мастер нажал «Занять» в окне: форма откроется с этим временем.
    /// </summary>
    private async void OnFillGapRequested(object? sender, BarberGapRequest request) =>
        await OpenCreateAsync(request.StartAt);

    /// <summary>
    /// Открывает форму записи клиента с параметром <c>owner</c> и, если есть, временем начала.
    /// </summary>
    private async Task OpenCreateAsync(DateTimeOffset? startAt)
    {
        _viewModel.Deactivate();

        var parameters = new Dictionary<string, object> { ["owner"] = _viewModel };

        if (startAt is { } moment)
        {
            parameters["preferredStartAt"] = moment;
        }

        await Shell.Current.GoToAsync(BarberCabinetRoutes.CreateBooking, parameters);
    }

    /// <summary>
    /// Разбирает цену в языке интерфейса: «2 400,50» и «2400.50» равны.
    /// </summary>
    private static bool TryParsePrice(string text, out decimal price)
    {
        var cleaned = text
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("\u00A0", string.Empty, StringComparison.Ordinal)
            .Replace("\u202F", string.Empty, StringComparison.Ordinal);

        return decimal.TryParse(
            cleaned,
            NumberStyles.Number,
            Loc.Culture,
            out price) && price >= 0m;
    }

    /// <summary>
    /// Страница, на которой показывается диалог: активная страница Shell.
    /// </summary>
    private static Page? DialogPage =>
        Shell.Current?.CurrentPage ?? (Page?)Shell.Current;

    /// <summary>
    /// Показывает нативное подтверждение и возвращает выбор.
    /// </summary>
    private static async Task<bool> ConfirmAsync(
        string title,
        string message,
        string accept,
        string cancel)
    {
        var page = DialogPage;

        return page is not null && await page.DisplayAlertAsync(title, message, accept, cancel);
    }
}
