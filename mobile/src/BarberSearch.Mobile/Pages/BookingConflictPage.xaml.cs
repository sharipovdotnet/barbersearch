using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Экран решения конфликта офлайн-брони: вариант пользователя, серверный снимок и выбор времени.
/// </summary>
/// <remarks>
/// <para>
/// Подтверждения — нативные диалоги: новых модальных окон и иконок нет. «Оставить серверное»
/// и «Повторить моё» сначала спрашивают человека, затем передают действие ViewModel'и. Ошибка
/// остаётся на экране строкой под действиями, успех закрывает экран.
/// </para>
/// <para>
/// Идентификатор операции приходит query-параметром <c>id</c>. Подписка на события очереди
/// снимается при уходе со страницы; событие приходит с фонового потока, поэтому обработчик
/// сразу переходит в UI-поток.
/// </para>
/// </remarks>
public partial class BookingConflictPage : ContentPage, IQueryAttributable
{
    /// <summary>
    /// Маршрут экрана в Shell.
    /// </summary>
    public const string Route = OfflineRoutes.BookingConflict;

    private readonly BookingConflictViewModel _viewModel;
    private readonly IOutboxEvents _outboxEvents;

    private Guid? _operationId;
    private bool _isSubscribed;
    private bool _isNavigating;

    /// <summary>
    /// Создаёт экран конфликта брони.
    /// </summary>
    /// <param name="viewModel">Состояние экрана.</param>
    /// <param name="outboxEvents">События очереди для пересчёта состояния.</param>
    public BookingConflictPage(BookingConflictViewModel viewModel, IOutboxEvents outboxEvents)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(outboxEvents);

        InitializeComponent();

        _viewModel = viewModel;
        _outboxEvents = outboxEvents;

        BindingContext = viewModel;

        _viewModel.CloseRequested += OnCloseRequested;
    }

    /// <summary>
    /// Принимает идентификатор операции из маршрута.
    /// </summary>
    /// <param name="query">Параметры маршрута.</param>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (!query.TryGetValue(OfflineRoutes.BookingConflictQuery, out var value))
        {
            return;
        }

        _operationId = value switch
        {
            Guid id => id,
            _ => Guid.TryParse(value?.ToString(), out var parsed) ? parsed : null,
        };

        if (_isSubscribed && _operationId is { } operationId)
        {
            _ = _viewModel.InitializeAsync(operationId);
        }
    }

    /// <summary>
    /// Читает операцию при появлении и подписывается на события очереди.
    /// </summary>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        _outboxEvents.Changed -= OnOutboxChanged;
        _outboxEvents.Changed += OnOutboxChanged;

        _isSubscribed = true;

        await _viewModel.InitializeAsync(_operationId ?? Guid.Empty);
    }

    /// <summary>
    /// Снимает подписку, пока страница не на экране.
    /// </summary>
    protected override void OnDisappearing()
    {
        _outboxEvents.Changed -= OnOutboxChanged;
        _isSubscribed = false;

        base.OnDisappearing();
    }

    /// <summary>
    /// Оставляет серверное после подтверждения.
    /// </summary>
    private async void OnKeepServerClicked(object? sender, EventArgs e)
    {
        var isCreate = _viewModel.IsCreate;

        var accepted = await DisplayAlertAsync(
            Loc.T(isCreate ? "Отменить запись?" : "Оставить серверное?"),
            Loc.T("Ваши изменения будут удалены."),
            Loc.T(isCreate ? "Отменить" : "Оставить серверное"),
            Loc.T("Отмена"));

        if (accepted)
        {
            await _viewModel.KeepServerCommand.ExecuteAsync(null);
        }
    }

    /// <summary>
    /// Повторяет перенос с серверной версией после подтверждения.
    /// </summary>
    private async void OnRetryMineClicked(object? sender, EventArgs e)
    {
        var accepted = await DisplayAlertAsync(
            Loc.T("Повторить моё"),
            Loc.T("Повторить ваши изменения поверх серверных?"),
            Loc.T("Повторить моё"),
            Loc.T("Отмена"));

        if (accepted)
        {
            await _viewModel.RetryMineCommand.ExecuteAsync(null);
        }
    }

    /// <summary>
    /// Закрывает экран из состояния «конфликта больше нет».
    /// </summary>
    private void OnCloseClicked(object? sender, EventArgs e) =>
        _viewModel.CloseCommand.Execute(null);

    /// <summary>
    /// Пересчитывает состояние на UI-потоке после изменения очереди.
    /// </summary>
    private void OnOutboxChanged(object? sender, OutboxChangedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnOutboxChangedAsync(e));

    /// <summary>
    /// Закрывает экран по запросу ViewModel'и.
    /// </summary>
    private void OnCloseRequested(object? sender, EventArgs e) =>
        Dispatcher.Dispatch(async () => await CloseAsync());

    /// <summary>
    /// Возвращает предыдущий экран.
    /// </summary>
    private async Task CloseAsync()
    {
        if (_isNavigating)
        {
            return;
        }

        _isNavigating = true;

        try
        {
            await Shell.Current.GoToAsync("..");
        }
        finally
        {
            _isNavigating = false;
        }
    }
}
