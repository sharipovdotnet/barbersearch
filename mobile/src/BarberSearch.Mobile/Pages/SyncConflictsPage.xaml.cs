using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Sync;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Экран списка конфликтов outbox: операции, которым нужно решение человека.
/// </summary>
/// <remarks>
/// <para>
/// Страница только показывает строки и открывает экран решения: для видов брони этапа 4 это
/// <c>booking-conflict</c>, для прежних видов — <see cref="SyncConflictPage"/>. Список
/// пересчитывается по событиям очереди. Подписка живёт, пока страница на экране, и снимается
/// при уходе, чтобы singleton-источник событий не держал экземпляр.
/// </para>
/// <para>
/// Событие приходит с фонового потока, поэтому обработчик сразу переходит в UI-поток.
/// </para>
/// </remarks>
public partial class SyncConflictsPage : ContentPage
{
    /// <summary>
    /// Маршрут экрана в Shell.
    /// </summary>
    public const string Route = SyncRoutes.Conflicts;

    private readonly SyncConflictsViewModel _viewModel;
    private readonly IOutboxEvents _outboxEvents;

    /// <summary>
    /// Создаёт экран списка конфликтов.
    /// </summary>
    /// <param name="viewModel">Состояние экрана.</param>
    /// <param name="outboxEvents">События очереди для пересчёта списка.</param>
    public SyncConflictsPage(SyncConflictsViewModel viewModel, IOutboxEvents outboxEvents)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(outboxEvents);

        InitializeComponent();

        _viewModel = viewModel;
        _outboxEvents = outboxEvents;

        BindingContext = viewModel;

        _viewModel.ResolveRequested += OnResolveRequested;
    }

    /// <summary>
    /// Читает конфликты при появлении и подписывается на события очереди.
    /// </summary>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        _outboxEvents.Changed -= OnOutboxChanged;
        _outboxEvents.Changed += OnOutboxChanged;

        await _viewModel.InitializeAsync();
    }

    /// <summary>
    /// Снимает подписку, пока страница не на экране.
    /// </summary>
    protected override void OnDisappearing()
    {
        _outboxEvents.Changed -= OnOutboxChanged;

        base.OnDisappearing();
    }

    /// <summary>
    /// Открывает сравнение для выбранной строки.
    /// </summary>
    private void OnResolveClicked(object? sender, EventArgs e)
    {
        if (sender is Button button && button.BindingContext is SyncConflictItem item)
        {
            _viewModel.ResolveCommand.Execute(item);
        }
    }

    /// <summary>
    /// Переходит на экран решения по адресу из запроса строки: виды брони этапа 4 ведут на
    /// <c>booking-conflict</c>, прежние виды — на <c>sync-conflict</c>.
    /// </summary>
    private async void OnResolveRequested(object? sender, SyncConflictResolveRequest request)
    {
        await Shell.Current.GoToAsync(request.Location);
    }

    /// <summary>
    /// Пересчитывает список на UI-потоке после изменения очереди.
    /// </summary>
    private void OnOutboxChanged(object? sender, OutboxChangedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnOutboxChangedAsync(e));
}
