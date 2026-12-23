using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Экран «Профиль» кабинета: карточка email, личные данные и служебные данные аккаунта.
/// </summary>
/// <remarks>
/// <para>
/// Страница живёт один визит: открывается поверх стека «Профиля» и закрывается возвратом.
/// Поэтому подписка на <see cref="TokenSession.SessionEnded"/> снимается при уходе со
/// страницы — singleton-сессия не должна держать её экземпляр.
/// </para>
/// <para>
/// Секундный таймер здесь, а не во ViewModel: кулдаун отправки письма — это «часы экрана»,
/// а платформенный таймер Core не знает. Тик только уменьшает счётчик — сеть не трогается.
/// </para>
/// <para>
/// Подписка на события очереди живёт только пока страница на экране: singleton-источник не
/// должен держать её экземпляр после ухода. Событие приходит с фонового потока, поэтому
/// обработчик сразу переходит в UI-поток.
/// </para>
/// <para>
/// Страница открывается и в обычном режиме, и из конфликта по query-параметру
/// <c>conflictOperationId</c>: тогда ViewModel заполняет форму из payload конфликтной
/// операции, а сохранение идёт через резолвер. Подписка на delta живёт только на время
/// видимости страницы; событие профиля тихо перечитывает <c>/me</c>.
/// </para>
/// </remarks>
public partial class AccountProfilePage : ContentPage, IQueryAttributable
{
    /// <summary>
    /// Маршрут экрана в Shell.
    /// </summary>
    public const string Route = "account-profile";

    private readonly AccountProfileViewModel _viewModel;
    private readonly TokenSession _session;
    private readonly IOutboxEvents _outboxEvents;
    private readonly ISyncEvents? _syncEvents;

    private IDispatcherTimer? _cooldownTimer;
    private bool _isNavigating;
    private bool _isConfirmingDelete;
    private Guid? _conflictOperationId;

    /// <summary>
    /// Область «страница видна»: из неё растёт автоповтор, пока страница на виду.
    /// </summary>
    private IDisposable? _visibility;

    /// <summary>
    /// Создаёт экран профиля кабинета.
    /// </summary>
    /// <param name="viewModel">Состояние экрана.</param>
    /// <param name="session">Сессия, чьё завершение возвращает на вкладку «Профиль».</param>
    /// <param name="outboxEvents">События очереди: по ним экран пересчитывает неподтверждённое
    /// сохранение и после подтверждения тихо перечитывает профиль.</param>
    /// <param name="syncEvents">
    /// События delta: по ним экран тихо перечитывает профиль. Необязательный параметр стоит
    /// последним, чтобы прежние вызовы и DI без источника событий не менялись.
    /// </param>
    public AccountProfilePage(
        AccountProfileViewModel viewModel,
        TokenSession session,
        IOutboxEvents outboxEvents,
        ISyncEvents? syncEvents = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(outboxEvents);

        InitializeComponent();

        _viewModel = viewModel;
        _session = session;
        _outboxEvents = outboxEvents;
        _syncEvents = syncEvents;

        BindingContext = viewModel;

        _viewModel.ResolveConflictRequested += OnResolveConflictRequested;
        _viewModel.ConflictResolved += OnConflictResolved;
    }

    /// <summary>
    /// Принимает идентификатор конфликтной операции из маршрута.
    /// </summary>
    /// <remarks>
    /// Обычный режим не содержит этого параметра: тогда страница ведёт себя как раньше.
    /// Значение может прийти <see cref="Guid"/> или строкой из URL.
    /// </remarks>
    /// <param name="query">Параметры маршрута.</param>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);

        _conflictOperationId = query.TryGetValue(SyncRoutes.ConflictOperationIdQuery, out var value)
            ? value switch
            {
                Guid id => id,
                _ => Guid.TryParse(value?.ToString(), out var parsed) ? parsed : null,
            }
            : null;
    }

    /// <summary>
    /// Читает профиль, запускает таймер кулдауна и подписывается на сессию, очередь и delta.
    /// </summary>
    /// <remarks>
    /// Область видимости создаётся до первой загрузки: сбой, пришедший из неё, уже может
    /// запустить автоповтор.
    /// </remarks>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        _session.SessionEnded -= OnSessionEnded;
        _session.SessionEnded += OnSessionEnded;

        _outboxEvents.Changed -= OnOutboxChanged;
        _outboxEvents.Changed += OnOutboxChanged;

        _visibility?.Dispose();
        _visibility = PageVisibility.Watch(
            this,
            _viewModel.StartAutoRetry,
            _viewModel.StopAutoRetry);

        _cooldownTimer ??= CreateCooldownTimer();
        _cooldownTimer.Start();

        if (_conflictOperationId is { } conflictOperationId)
        {
            await _viewModel.InitializeConflictAsync(conflictOperationId);
        }
        else
        {
            await _viewModel.InitializeAsync();
        }

        // Подписка на delta создаётся после первого чтения: событие профиля не должно
        // запускать второе чтение параллельно начальной загрузке экрана.
        if (_syncEvents is not null)
        {
            _syncEvents.Changed -= OnSyncChanged;
            _syncEvents.Changed += OnSyncChanged;
        }

        if (!_viewModel.IsAuthenticated)
        {
            await ReturnToProfileAsync();
        }
    }

    /// <summary>
    /// Останавливает таймер и автоповтор и снимает подписку, пока страница не на экране.
    /// </summary>
    /// <remarks>
    /// <see cref="IDisposable.Dispose"/> сам сообщает «скрыта» и снимает подписку на окно,
    /// поэтому отдельного вызова <c>StopAutoRetry</c> здесь нет.
    /// </remarks>
    protected override void OnDisappearing()
    {
        _visibility?.Dispose();
        _visibility = null;

        _cooldownTimer?.Stop();

        _session.SessionEnded -= OnSessionEnded;
        _outboxEvents.Changed -= OnOutboxChanged;

        if (_syncEvents is not null)
        {
            _syncEvents.Changed -= OnSyncChanged;
        }

        base.OnDisappearing();
    }

    /// <summary>
    /// Возвращает на вкладку «Профиль» после завершения сессии.
    /// </summary>
    /// <remarks>
    /// Событие приходит с сетевого потока: навигация и привязки — работа UI-потока.
    /// </remarks>
    private void OnSessionEnded(object? sender, EventArgs e) =>
        Dispatcher.Dispatch(async () => await ReturnToProfileAsync());

    /// <summary>
    /// Передаёт событие очереди ViewModel в UI-потоке.
    /// </summary>
    /// <remarks>
    /// Событие приходит с того потока, где изменилась очередь (часто фонового); привязки и
    /// перечитывание профиля должны идти в UI-потоке. Задача не ожидается: подтверждённый
    /// успех и ошибки чтения ViewModel обрабатывает сам, а страница не должна блокироваться.
    /// </remarks>
    private void OnOutboxChanged(object? sender, OutboxChangedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnOutboxChangedAsync(e));

    /// <summary>
    /// Передаёт событие delta ViewModel в UI-потоке.
    /// </summary>
    /// <remarks>
    /// Событие приходит с потока синхронизации; ViewModel сам отсеивает чужие ресурсы,
    /// тихо перечитывает профиль и не запускает второе чтение поверх идущего.
    /// </remarks>
    /// <param name="sender">Источник событий.</param>
    /// <param name="e">Применённые изменения ресурса.</param>
    private void OnSyncChanged(object? sender, SyncAppliedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnSyncAppliedAsync(e.Resource));

    /// <summary>
    /// Открывает экран сравнения для конфликтной операции в UI-потоке.
    /// </summary>
    /// <param name="sender">ViewModel.</param>
    /// <param name="operationId">Идентификатор операции.</param>
    private void OnResolveConflictRequested(object? sender, Guid operationId) =>
        Dispatcher.Dispatch(async () => await OpenConflictAsync(operationId));

    /// <summary>
    /// Возвращает на предыдущий экран после сохранения конфликтной правки.
    /// </summary>
    /// <param name="sender">ViewModel.</param>
    /// <param name="e">Аргументы события.</param>
    private void OnConflictResolved(object? sender, EventArgs e) =>
        Dispatcher.Dispatch(async () => await CloseAsync());

    /// <summary>
    /// Удаляет неотправленное сохранение после подтверждения потери правок.
    /// </summary>
    /// <remarks>
    /// Диалог спрашивает страница, а не ViewModel: <c>DisplayAlertAsync</c> — платформенный
    /// вызов, а Core про MAUI не знает. После удаления ViewModel сам возвращает серверные
    /// значения профиля.
    /// </remarks>
    private async void OnDeletePendingClicked(object? sender, EventArgs e)
    {
        if (_isConfirmingDelete)
        {
            return;
        }

        _isConfirmingDelete = true;

        try
        {
            var accepted = await DisplayAlertAsync(
                Loc.T("Удалить неотправленное изменение?"),
                Loc.T("Изменение не отправлено на сервер и будет потеряно."),
                Loc.T("Удалить"),
                Loc.T("Отмена"));

            if (!accepted)
            {
                return;
            }

            await _viewModel.DeletePendingCommand.ExecuteAsync(null);
        }
        finally
        {
            _isConfirmingDelete = false;
        }
    }

    /// <summary>
    /// Закрывает стек кабинета и открывает вкладку «Профиль».
    /// </summary>
    /// <remarks>
    /// Флаг не даёт двум путям (событию сессии и проверке при появлении) запустить
    /// навигацию дважды — повторный <c>GoToAsync</c> на тот же маршрут ломает стек.
    /// </remarks>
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

    /// <summary>
    /// Открывает экран сравнения для конфликтной операции.
    /// </summary>
    /// <param name="operationId">Идентификатор операции.</param>
    private async Task OpenConflictAsync(Guid operationId)
    {
        if (_isNavigating)
        {
            return;
        }

        _isNavigating = true;

        try
        {
            await Shell.Current.GoToAsync(SyncRoutes.ConflictLocation(operationId));
        }
        finally
        {
            _isNavigating = false;
        }
    }

    /// <summary>
    /// Возвращает назад после сохранения конфликтной правки.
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
    /// Уменьшает кулдаун раз в секунду.
    /// </summary>
    private void OnCooldownTimerTick(object? sender, EventArgs e) => _viewModel.TickCooldown();

    /// <summary>
    /// Создаёт секундный таймер кулдауна.
    /// </summary>
    private IDispatcherTimer CreateCooldownTimer()
    {
        var timer = Dispatcher.CreateTimer();

        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += OnCooldownTimerTick;

        return timer;
    }
}
