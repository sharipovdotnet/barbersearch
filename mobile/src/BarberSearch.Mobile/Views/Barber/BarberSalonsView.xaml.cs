using System.Globalization;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Views.Barber;

/// <summary>
/// Раздел «Салоны» кабинета мастера: привязанные места и основной салон.
/// </summary>
/// <remarks>
/// <para>
/// Раздел живёт внутри <c>BarberCabinetPage</c> и не имеет собственного жизненного цикла:
/// появление, уход и возврат с дочерних экранов ему сообщает страница.
/// </para>
/// <para>
/// Мобильные действия строки — звонок в салон и карта — собраны здесь, потому что Core не
/// знает платформенных API: <see cref="BarberSalonItem"/> отдаёт телефон, координаты и адрес,
/// а «позвонить» или «открыть карту» — решение экрана. Правка данных салона, его часы работы
/// и состав, как в вебе, живут отдельными страницами: раздел поднимает события, а переход и
/// передачу владельца раздела делает страница кабинета. Форма добавления тоже живёт отдельной
/// страницей «Добавить салон»: у раздела остаётся прочитанный список.
/// </para>
/// </remarks>
public partial class BarberSalonsView : ContentView
{
    private readonly BarberSalonsViewModel _viewModel;

    /// <summary>
    /// Создаёт раздел и привязывает его к ViewModel.
    /// </summary>
    /// <param name="viewModel">Состояние раздела.</param>
    public BarberSalonsView(BarberSalonsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();

        _viewModel = viewModel;

        BindingContext = viewModel;
    }

    /// <summary>
    /// Состояние раздела: странице нужен он как общий контракт раздела кабинета.
    /// </summary>
    public BarberSalonsViewModel ViewModel => _viewModel;

    /// <summary>
    /// Просит страницу открыть правку данных выбранного салона.
    /// </summary>
    /// <remarks>
    /// Событие несёт строку целиком: у неё уже есть всё, чем форма предзаполняется, —
    /// адрес, страна, пояс, координаты и контакты. Отдельный запрос за салоном на переходе
    /// был бы лишним: строка только что прочитана списком.
    /// </remarks>
    public event EventHandler<BarberSalonItem>? EditSalonRequested;

    /// <summary>
    /// Просит страницу открыть часы работы выбранного салона.
    /// </summary>
    /// <remarks>
    /// Событие несёт строку целиком, как и правка данных: название и пояс салона подписывают
    /// страницу, идентификатор задаёт чтение и запись недели, а признак владения уже проверен
    /// до показа кнопки (<see cref="BarberSalonItem.CanEditHours"/>). Саму неделю страница
    /// читает отдельным <c>GET</c>, как и секция часов на правке данных: поле в карточке —
    /// признак доступности действия, а не источник формы.
    /// </remarks>
    public event EventHandler<BarberSalonItem>? SalonHoursRequested;

    /// <summary>
    /// Просит страницу открыть состав выбранного салона.
    /// </summary>
    /// <remarks>
    /// Событие несёт строку, а не только идентификатор: состав подписывается названием
    /// салона, а владелец нужен экрану, чтобы не предлагать убрать его из салона.
    /// </remarks>
    public event EventHandler<BarberSalonItem>? SalonBarbersRequested;

    /// <summary>
    /// Просит страницу открыть форму создания собственного места приёма.
    /// </summary>
    /// <remarks>
    /// Событие без данных: раздел уже знает профиль мастера, а выбор маршрута и передачу
    /// владельца Раздела делает страница кабинета.
    /// </remarks>
    public event EventHandler? CreateSalonRequested;

    /// <summary>
    /// Просит страницу открыть форму добавления салона из публичного каталога.
    /// </summary>
    /// <remarks>
    /// Событие без данных: раздел уже знает профиль мастера и признак «есть салоны»,
    /// а выбор маршрута и передачу владельца раздела делает страница кабинета.
    /// </remarks>
    public event EventHandler? AddSalonRequested;

    /// <summary>
    /// Создаёт собственное место приёма: нажатие поднимает событие странице.
    /// </summary>
    /// <param name="sender">Кнопка «Создать салон».</param>
    /// <param name="e">Аргументы нажатия.</param>
    private void OnCreateSalonClicked(object? sender, EventArgs e) =>
        CreateSalonRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Добавляет существующий салон: нажатие поднимает событие странице.
    /// </summary>
    /// <param name="sender">Кнопка «Добавить салон».</param>
    /// <param name="e">Аргументы нажатия.</param>
    private void OnAddSalonClicked(object? sender, EventArgs e) =>
        AddSalonRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Назначает салон основным: сервер сам снимает признак с прежнего.
    /// </summary>
    private async void OnSetPrimaryClicked(object? sender, EventArgs e)
    {
        if (sender is Button { BindingContext: BarberSalonItem item })
        {
            await _viewModel.SetPrimaryCommand.ExecuteAsync(item);
        }
    }

    /// <summary>
    /// Звонит в салон: телефон строки собирается в <c>tel:</c> без пробелов и скобок.
    /// </summary>
    private async void OnCallClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: BarberSalonItem item }
            || !item.HasPhoneNumber)
        {
            return;
        }

        var number = new string(
            item.PhoneNumber!
                .Where(character => char.IsDigit(character) || character == '+')
                .ToArray());

        if (number.Length == 0)
        {
            return;
        }

        try
        {
            await Launcher.Default.OpenAsync(new Uri(string.Concat("tel:", number)));
        }
        catch (Exception)
        {
            // Набор номера не открылся: экран остаётся как был, причина не блокирует работу.
        }
    }

    /// <summary>
    /// Открывает салон на карте: точка по координатам, иначе поиск по адресу.
    /// </summary>
    /// <remarks>
    /// <c>geo:</c> — схема Android; iOS её не знает, поэтому при отказе открывается
    /// веб-ссылка карт, которую понимают обе платформы. Неудача не показывается: карта —
    /// подсказка, а не данные раздела.
    /// </remarks>
    private async void OnMapClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: BarberSalonItem item }
            || (!item.HasAddress && !item.HasCoordinates))
        {
            return;
        }

        var query = item.HasCoordinates
            ? string.Concat(
                item.Latitude.ToString("0.######", CultureInfo.InvariantCulture),
                ",",
                item.Longitude.ToString("0.######", CultureInfo.InvariantCulture))
            : item.FullAddress;

        var geo = item.HasCoordinates
            ? new Uri(
                string.Concat(
                    "geo:",
                    query,
                    "?q=",
                    query,
                    "(",
                    Uri.EscapeDataString(item.Name),
                    ")"))
            : new Uri(string.Concat("geo:0,0?q=", Uri.EscapeDataString(query)));

        try
        {
            if (await Launcher.Default.OpenAsync(geo))
            {
                return;
            }
        }
        catch (Exception)
        {
            // Схема geo: не зарегистрирована: пробуем ссылку ниже.
        }

        try
        {
            await Launcher.Default.OpenAsync(
                new Uri(
                    string.Concat(
                        "https://www.google.com/maps/search/?api=1&query=",
                        Uri.EscapeDataString(query))));
        }
        catch (Exception)
        {
            // Карта не открылась: экран остаётся как был.
        }
    }

    /// <summary>
    /// Просит страницу открыть правку данных салона.
    /// </summary>
    /// <param name="sender">Кнопка «Изменить данные».</param>
    /// <param name="e">Аргументы нажатия.</param>
    private void OnEditSalonClicked(object? sender, EventArgs e)
    {
        if (sender is Button { BindingContext: BarberSalonItem item })
        {
            EditSalonRequested?.Invoke(this, item);
        }
    }

    /// <summary>
    /// Просит страницу открыть состав салона.
    /// </summary>
    /// <param name="sender">Кнопка «Мастера салона».</param>
    /// <param name="e">Аргументы нажатия.</param>
    private void OnSalonBarbersClicked(object? sender, EventArgs e)
    {
        if (sender is Button { BindingContext: BarberSalonItem item })
        {
            SalonBarbersRequested?.Invoke(this, item);
        }
    }

    /// <summary>
    /// Просит страницу открыть часы работы салона.
    /// </summary>
    /// <remarks>
    /// Кнопка видна только владельцу и только когда бэкенд прислал поле
    /// (<see cref="BarberSalonItem.CanEditHours"/>), поэтому отдельной проверки здесь нет:
    /// событие повторяет нажатие, а маршрут и владельца раздела передаёт страница кабинета.
    /// </remarks>
    /// <param name="sender">Кнопка «Часы работы».</param>
    /// <param name="e">Аргументы нажатия.</param>
    private void OnSalonHoursClicked(object? sender, EventArgs e)
    {
        if (sender is Button { BindingContext: BarberSalonItem item })
        {
            SalonHoursRequested?.Invoke(this, item);
        }
    }
}
