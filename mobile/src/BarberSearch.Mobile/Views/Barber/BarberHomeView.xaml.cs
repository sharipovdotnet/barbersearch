using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Views.Barber;

/// <summary>
/// Раздел «Главная» кабинета мастера: приветствие, ближайший визит, сводка дня,
/// напоминания и быстрые действия.
/// </summary>
/// <remarks>
/// <para>
/// Раздел живёт внутри <c>BarberCabinetPage</c> и не имеет собственного жизненного цикла:
/// появление, уход и возврат с дочерних экранов ему сообщает страница.
/// </para>
/// <para>
/// Кнопки и строки блока «Требуют внимания» поднимают события, а маршруты, владелец
/// раздела «Записи» и передача формы записи клиента — дело страницы: Core не знает ни
/// Shell, ни <c>owner</c>. Так раздел остаётся показом сводки, а навигация — в одном
/// месте страницы.
/// </para>
/// </remarks>
public partial class BarberHomeView : ContentView
{
    private readonly BarberHomeViewModel _viewModel;

    /// <summary>
    /// Создаёт раздел и привязывает его к ViewModel.
    /// </summary>
    /// <param name="viewModel">Состояние раздела.</param>
    public BarberHomeView(BarberHomeViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();

        _viewModel = viewModel;

        BindingContext = viewModel;
    }

    /// <summary>
    /// Состояние раздела: странице нужен он как общий контракт раздела кабинета.
    /// </summary>
    public BarberHomeViewModel ViewModel => _viewModel;

    /// <summary>
    /// Просит страницу открыть форму записи клиента.
    /// </summary>
    /// <remarks>
    /// Событие без данных: владельца формы — раздел «Записи» — страница находит и
    /// создаёт сама, чтобы созданная запись объявилась его списку.
    /// </remarks>
    public event EventHandler? CreateBookingRequested;

    /// <summary>
    /// Просит страницу переключить кабинет на раздел «Записи».
    /// </summary>
    /// <remarks>
    /// Событие без данных: индекс раздела известен странице из
    /// <see cref="BarberCabinetSections.Bookings"/>.
    /// </remarks>
    public event EventHandler? OpenBookingsRequested;

    /// <summary>
    /// Записать клиента: нажатие поднимает событие странице.
    /// </summary>
    /// <param name="sender">Кнопка «Записать клиента».</param>
    /// <param name="e">Аргументы нажатия.</param>
    private void OnCreateBookingClicked(object? sender, EventArgs e) =>
        CreateBookingRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Открыть записи: нажатие поднимает событие странице.
    /// </summary>
    /// <param name="sender">Кнопка «Открыть записи».</param>
    /// <param name="e">Аргументы нажатия.</param>
    private void OnOpenBookingsClicked(object? sender, EventArgs e) =>
        OpenBookingsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Строка блока «Требуют внимания»: нажатие ведёт в раздел «Записи».
    /// </summary>
    /// <param name="sender">Прозрачная кнопка строки.</param>
    /// <param name="e">Аргументы нажатия.</param>
    private void OnOpenBookingsTapped(object? sender, EventArgs e) =>
        OpenBookingsRequested?.Invoke(this, EventArgs.Empty);
}
