using BarberSearch.Contracts.Reviews.UpdateReview;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Экран «Изменить отзыв»: оценка, комментарий и сохранение.
/// </summary>
/// <remarks>
/// <para>
/// Страница резолвится из DI фабрикой маршрута, а строку списка и её ViewModel получает
/// объектами маршрута: эндпоинта «получить отзыв по id» нет. Успех применяется к строке
/// владельца здесь же — только список знает, как заменить статус и показать баннер.
/// В режиме «Изменить» из конфликта вместо строки передаётся идентификатор операции
/// <c>conflictOperationId</c>: форма заполняется из payload очереди, а сохранение идёт
/// через резолвер конфликтов.
/// </para>
/// <para>
/// Подписка на <see cref="TokenSession.SessionEnded"/> снимается при уходе со страницы,
/// чтобы singleton-сессия не держала её экземпляр.
/// </para>
/// </remarks>
public partial class EditReviewPage : ContentPage, IQueryAttributable
{
    /// <summary>
    /// Маршрут экрана в Shell.
    /// </summary>
    public const string Route = "review-edit";

    private readonly EditReviewViewModel _viewModel;
    private readonly TokenSession _session;
    private readonly IOutboxEvents? _outboxEvents;

    private MyReviewListItem? _item;
    private MyReviewsViewModel? _owner;
    private bool _queryApplied;
    private bool _isNavigating;

    /// <summary>
    /// Создаёт экран правки отзыва.
    /// </summary>
    /// <param name="viewModel">Состояние экрана.</param>
    /// <param name="session">Сессия, чьё завершение возвращает на вкладку «Профиль».</param>
    /// <param name="outboxEvents">
    /// События очереди; <c>null</c> — экран без очереди.
    /// </param>
    public EditReviewPage(
        EditReviewViewModel viewModel,
        TokenSession session,
        IOutboxEvents? outboxEvents = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _viewModel = viewModel;
        _session = session;
        _outboxEvents = outboxEvents;

        BindingContext = viewModel;
    }

    /// <summary>
    /// Принимает строку списка и её ViewModel либо идентификатор конфликтной операции.
    /// </summary>
    /// <remarks>
    /// В обычном режиме без строки или её ViewModel заполнять форму нечем: страница сразу
    /// закрывается, вместо того чтобы править неизвестно какой отзыв. Конфликтный режим
    /// читает операцию из очереди по <c>conflictOperationId</c> и не требует строки списка.
    /// </remarks>
    /// <param name="query">Параметры маршрута.</param>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (_queryApplied)
        {
            return;
        }

        if (TryReadConflictOperationId(query, out var conflictOperationId))
        {
            // «Изменить» из конфликта: строка списка и её ViewModel не передаются, операция
            // читается из очереди по идентификатору, а сохранение идёт через резолвер.
            _queryApplied = true;

            _viewModel.Saved += OnSaved;
            _viewModel.Queued += OnQueued;

            Dispatcher.Dispatch(async () => await _viewModel.InitializeConflictAsync(conflictOperationId));

            return;
        }

        if (!query.TryGetValue("review", out var reviewValue)
            || reviewValue is not MyReviewListItem item
            || !query.TryGetValue("owner", out var ownerValue)
            || ownerValue is not MyReviewsViewModel owner)
        {
            Dispatcher.Dispatch(async () => await Shell.Current.GoToAsync(".."));

            return;
        }

        _item = item;
        _owner = owner;
        _queryApplied = true;

        _viewModel.Initialize(item);
        _viewModel.Saved += OnSaved;
        _viewModel.Queued += OnQueued;
    }

    /// <summary>
    /// Читает идентификатор конфликтной операции из query-параметра маршрута.
    /// </summary>
    /// <remarks>
    /// Shell передаёт параметры строкой, а прямая навигация с объектами — готовым
    /// <see cref="Guid"/>; оба вида равноправны. Пустое значение параметром не считается.
    /// </remarks>
    private static bool TryReadConflictOperationId(
        IDictionary<string, object> query,
        out Guid operationId)
    {
        operationId = Guid.Empty;

        if (!query.TryGetValue(SyncRoutes.ConflictOperationIdQuery, out var value))
        {
            return false;
        }

        switch (value)
        {
            case Guid guid when guid != Guid.Empty:
                operationId = guid;

                return true;
            case string text when Guid.TryParse(text, out var parsed) && parsed != Guid.Empty:
                operationId = parsed;

                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Подписывается на завершение сессии при появлении экрана.
    /// </summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();

        _session.SessionEnded -= OnSessionEnded;
        _session.SessionEnded += OnSessionEnded;

        _outboxEvents?.Changed -= OnOutboxChanged;
        _outboxEvents?.Changed += OnOutboxChanged;
    }

    /// <summary>
    /// Снимает подписки, пока страница не на экране.
    /// </summary>
    protected override void OnDisappearing()
    {
        _session.SessionEnded -= OnSessionEnded;
        _outboxEvents?.Changed -= OnOutboxChanged;

        base.OnDisappearing();
    }

    /// <summary>
    /// Применяет ответ к строке владельца и закрывает экран.
    /// </summary>
    private void OnSaved(object? sender, UpdateReviewResponse response)
    {
        var item = _item;
        var owner = _owner;

        if (item is null || owner is null)
        {
            return;
        }

        owner.ApplyUpdated(item, response, _viewModel.Rating, _viewModel.NormalizedText);

        Dispatcher.Dispatch(async () => await Shell.Current.GoToAsync(".."));
    }

    /// <summary>
    /// Закрывает экран после постановки правки в очередь.
    /// </summary>
    /// <remarks>
    /// Ответа сервера ещё нет: список владельца пересчитает pending-состояние при возврате.
    /// </remarks>
    private void OnQueued(object? sender, EventArgs e) =>
        Dispatcher.Dispatch(async () => await Shell.Current.GoToAsync(".."));

    /// <summary>
    /// Закрывает экран без сохранения.
    /// </summary>
    private async void OnCancelClicked(object? sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("..");
    }

    /// <summary>
    /// Возвращает на вкладку «Профиль» после завершения сессии.
    /// </summary>
    private void OnSessionEnded(object? sender, EventArgs e) =>
        Dispatcher.Dispatch(async () => await ReturnToProfileAsync());

    /// <summary>
    /// Передаёт изменение очереди ViewModel на UI-потоке.
    /// </summary>
    private void OnOutboxChanged(object? sender, OutboxChangedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnOutboxChangedAsync(e));

    /// <summary>
    /// Закрывает стек кабинета и открывает вкладку «Профиль».
    /// </summary>
    private async Task ReturnToProfileAsync()
    {
        if (_isNavigating)
        {
            return;
        }

        _isNavigating = true;

        try
        {
            await Shell.Current.GoToAsync("//profile");
        }
        finally
        {
            _isNavigating = false;
        }
    }
}
