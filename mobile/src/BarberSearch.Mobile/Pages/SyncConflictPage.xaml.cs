using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Sync;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Экран сравнения конфликта: серверный снимок, вариант пользователя и решение.
/// </summary>
/// <remarks>
/// <para>
/// Подтверждения — нативные диалоги: новых модальных окон и иконок нет. Решение принимает
/// человек, поэтому «Оставить серверное», «Повторить моё» и «Удалить всё равно» сначала
/// спрашивают подтверждение, а затем передают действие ViewModel'и. Ошибка остаётся на
/// экране строкой под сравнением, успех закрывает экран.
/// </para>
/// <para>
/// Идентификатор операции приходит query-параметром <c>id</c>. Подписка на события очереди
/// снимается при уходе со страницы; событие приходит с фонового потока, поэтому обработчик
/// сразу переходит в UI-поток.
/// </para>
/// </remarks>
public partial class SyncConflictPage : ContentPage, IQueryAttributable
{
    /// <summary>
    /// Маршрут экрана в Shell.
    /// </summary>
    public const string Route = SyncRoutes.Conflict;

    private readonly SyncConflictViewModel _viewModel;
    private readonly IOutboxEvents _outboxEvents;

    private Guid? _operationId;
    private bool _isSubscribed;
    private bool _isNavigating;

    /// <summary>
    /// Создаёт экран сравнения конфликта.
    /// </summary>
    /// <param name="viewModel">Состояние экрана.</param>
    /// <param name="outboxEvents">События очереди для пересчёта состояния.</param>
    public SyncConflictPage(SyncConflictViewModel viewModel, IOutboxEvents outboxEvents)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(outboxEvents);

        InitializeComponent();

        _viewModel = viewModel;
        _outboxEvents = outboxEvents;

        BindingContext = viewModel;

        _viewModel.EditRequested += OnEditRequested;
        _viewModel.CloseRequested += OnCloseRequested;
        _viewModel.BookingConflictRequested += OnBookingConflictRequested;
    }

    /// <summary>
    /// Принимает идентификатор операции из маршрута.
    /// </summary>
    /// <param name="query">Параметры маршрута.</param>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (!query.TryGetValue(SyncRoutes.ConflictIdQuery, out var value))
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
        var accepted = await DisplayAlertAsync(
            Loc.T("Оставить серверное?"),
            Loc.T("Ваши изменения будут удалены."),
            Loc.T("Оставить серверное"),
            Loc.T("Отмена"));

        if (accepted)
        {
            await _viewModel.KeepServerCommand.ExecuteAsync(null);
        }
    }

    /// <summary>
    /// Повторяет пользовательский вариант поверх серверного после подтверждения.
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
    /// Открывает штатную форму правки отзыва или профиля.
    /// </summary>
    private void OnEditClicked(object? sender, EventArgs e) =>
        _viewModel.EditCommand.Execute(null);

    /// <summary>
    /// Открывает экран решения конфликта брони этапа 4.
    /// </summary>
    private void OnOpenBookingConflictClicked(object? sender, EventArgs e) =>
        _viewModel.OpenBookingConflictCommand.Execute(null);

    /// <summary>
    /// Удаляет отзыв поверх серверной версии после подтверждения.
    /// </summary>
    private async void OnDeleteAnywayClicked(object? sender, EventArgs e)
    {
        var accepted = await DisplayAlertAsync(
            Loc.T("Удалить всё равно"),
            Loc.T("Ваши изменения будут удалены."),
            Loc.T("Удалить всё равно"),
            Loc.T("Отмена"));

        if (accepted)
        {
            await _viewModel.DeleteAnywayCommand.ExecuteAsync(null);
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
    /// Переходит на экран решения брони по запросу ViewModel'и.
    /// </summary>
    private void OnBookingConflictRequested(object? sender, SyncConflictResolveRequest request) =>
        Dispatcher.Dispatch(async () => await OpenBookingConflictAsync(request));

    /// <summary>
    /// Открывает штатную форму для операции по запросу ViewModel'и.
    /// </summary>
    private void OnEditRequested(object? sender, SyncConflictEditRequest request) =>
        Dispatcher.Dispatch(async () => await OpenEditAsync(request));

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

    /// <summary>
    /// Переходит на отдельный экран решения конфликта брони.
    /// </summary>
    /// <param name="request">Адрес экрана и идентификатор операции.</param>
    private async Task OpenBookingConflictAsync(SyncConflictResolveRequest request)
    {
        if (_isNavigating)
        {
            return;
        }

        _isNavigating = true;

        try
        {
            await Shell.Current.GoToAsync(request.Location);
        }
        finally
        {
            _isNavigating = false;
        }
    }

    /// <summary>
    /// Переходит в форму, передавая идентификатор конфликтной операции.
    /// </summary>
    /// <param name="request">Вид операции и её идентификатор.</param>
    private static async Task OpenEditAsync(SyncConflictEditRequest request)
    {
        var route = request.Kind switch
        {
            OutboxOperationKind.ReviewUpdate => EditReviewPage.Route,
            OutboxOperationKind.ProfileUpdate => AccountProfilePage.Route,
            _ => null,
        };

        if (route is null)
        {
            return;
        }

        await Shell.Current.GoToAsync(
            SyncRoutes.WithConflictOperationId(route, request.OperationId));
    }
}
