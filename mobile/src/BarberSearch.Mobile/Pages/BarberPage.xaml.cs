using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Search;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels;
using Microsoft.Maui.Accessibility;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Карточка мастера и запись: услуга, салон, дата, слот и подтверждение.
/// </summary>
/// <remarks>
/// <para>
/// Страница резолвится из DI фабрикой маршрута (<c>PageRouteFactory</c>), поэтому ViewModel
/// приходит конструктором. Код-behind держит только то, что Core знать не может: разбор
/// параметра маршрута, события выбора, переход на вкладку «Профиль» и прокрутку к секции —
/// навигация и вёрстка живут в приложении.
/// </para>
/// <para>
/// Подписка на смену страницы отзывов живёт между <c>OnAppearing</c> и <c>OnDisappearing</c>:
/// карточка остаётся в стеке и возвращается, поэтому подписка в конструкторе пережила бы
/// первый уход, а снятие при уходе без повторной подписки сломало бы прокрутку после возврата.
/// </para>
/// <para>
/// Подписка на события очереди живёт по тому же правилу: пока карточка на экране, она
/// пересчитывает неотправленное состояние избранного, а после возврата подписывается снова.
/// </para>
/// </remarks>
public partial class BarberPage : ContentPage, IQueryAttributable
{
    /// <summary>
    /// Маршрут карточки в Shell.
    /// </summary>
    public const string Route = "barber";

    private readonly BarberCardViewModel _viewModel;
    private readonly IOutboxEvents _outboxEvents;
    private readonly ISyncEvents? _syncEvents;

    private Guid? _barberId;
    private bool _queryApplied;
    private bool _isAppeared;
    private bool _isNavigating;

    /// <summary>
    /// Область «страница видна»: из неё растёт автоповтор, пока экран на виду.
    /// </summary>
    private IDisposable? _visibility;

    /// <summary>
    /// Создаёт карточку.
    /// </summary>
    /// <param name="viewModel">Состояние экрана.</param>
    /// <param name="outboxEvents">Источник событий очереди исходящих операций.</param>
    /// <param name="syncEvents">
    /// Поток изменений канонического слоя: событие избранного тихо перечитывает сердечко;
    /// <c>null</c> — страница не подписывается на delta-события.
    /// </param>
    public BarberPage(
        BarberCardViewModel viewModel,
        IOutboxEvents outboxEvents,
        ISyncEvents? syncEvents = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(outboxEvents);

        InitializeComponent();

        _viewModel = viewModel;
        _outboxEvents = outboxEvents;
        _syncEvents = syncEvents;

        BindingContext = viewModel;
    }

    /// <summary>
    /// Принимает параметры маршрута <c>id</c> и необязательный <c>prefill</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Битая ссылка — не ошибка сети: <c>null</c> остаётся, и экран покажет «не найден»
    /// без запроса. Значение приходит строкой, поэтому разбирается явно.
    /// </para>
    /// <para>
    /// <c>prefill</c> — контекст выполненного поиска (<see cref="BookingPrefill"/>): день, время
    /// и услуга одной строкой. Он передаётся ViewModel до первой загрузки; повторное применение
    /// параметров Shell на возврате из стека ViewModel игнорирует, поэтому выбор клиента не
    /// сбрасывается.
    /// </para>
    /// <para>
    /// Shell может применить параметры и до, и после первого <c>OnAppearing</c>, поэтому
    /// загрузку запускает тот из двух шагов, который случился вторым: так карточка всегда
    /// грузится ровно один раз и не показывает «не найден», пока параметр ещё в пути.
    /// </para>
    /// </remarks>
    /// <param name="query">Параметры маршрута.</param>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);

        _barberId = query.TryGetValue("id", out var raw)
            && raw is string text
            && Guid.TryParse(text, out var id)
                ? id
                : null;

        _viewModel.SetBookingPrefill(
            query.TryGetValue("prefill", out var rawPrefill) && rawPrefill is string encoded
                ? BookingPrefill.Decode(encoded)
                : BookingPrefill.Empty);

        _queryApplied = true;

        if (_isAppeared)
        {
            _ = _viewModel.InitializeAsync(_barberId);
        }
    }

    /// <summary>
    /// Открывает карточку при каждом появлении экрана.
    /// </summary>
    /// <remarks>
    /// Возврат с вкладки «Профиль» или из просмотра фото не перезагружает карточку: ViewModel
    /// сам решает, что уже загружено, и только перечитывает признак входа. Подписка на смену
    /// страницы отзывов восстанавливается здесь же — страница живёт в стеке и возвращается.
    /// Область видимости создаётся до загрузки: сбой, пришедший из неё, уже может запустить
    /// автоповтор.
    /// </remarks>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        _isAppeared = true;

        _viewModel.Reviews.PageChanged -= OnReviewsPageChanged;
        _viewModel.Reviews.PageChanged += OnReviewsPageChanged;

        _outboxEvents.Changed -= OnOutboxChanged;
        _outboxEvents.Changed += OnOutboxChanged;

        if (_syncEvents is not null)
        {
            _syncEvents.Changed -= OnSyncChanged;
            _syncEvents.Changed += OnSyncChanged;
        }

        _visibility?.Dispose();
        _visibility = PageVisibility.Watch(
            this,
            _viewModel.StartAutoRetry,
            _viewModel.StopAutoRetry);

        if (_queryApplied)
        {
            await _viewModel.InitializeAsync(_barberId);
        }

        // Возврат с экрана услуги: подсказка о времени уже на экране, объявляем её, не
        // перехватывая фокус. Это аналог aria-live, а не диалог.
        if (_viewModel.HasServiceChangeNotice)
        {
            SemanticScreenReader.Default.Announce(_viewModel.ServiceChangeNoticeText);
        }
    }

    /// <summary>
    /// Снимает подписку на смену страницы отзывов, пока страница не на экране.
    /// </summary>
    /// <remarks>
    /// <see cref="IDisposable.Dispose"/> области видимости сам сообщает «скрыта» и снимает
    /// подписку на окно, поэтому отдельного вызова <c>StopAutoRetry</c> здесь нет.
    /// </remarks>
    protected override void OnDisappearing()
    {
        _visibility?.Dispose();
        _visibility = null;

        _viewModel.Reviews.PageChanged -= OnReviewsPageChanged;

        _outboxEvents.Changed -= OnOutboxChanged;
        _syncEvents?.Changed -= OnSyncChanged;

        base.OnDisappearing();
    }

    /// <summary>
    /// Открывает экран выбора услуги.
    /// </summary>
    /// <remarks>
    /// В MAUI у <c>Picker</c> нет <c>optgroup</c>, поэтому «Услуга» — поле с переходом на
    /// <see cref="BarberCardServiceSelectPage"/>. Экран получает ту же ViewModel, чтобы выбранная
    /// строка сразу применялась к карточке и перезапрашивала слоты. Пока переход идёт,
    /// повторный тап игнорируется.
    /// </remarks>
    /// <param name="sender">Жест тапа по полю услуги.</param>
    /// <param name="e">Пустые аргументы жеста.</param>
    private async void OnServiceFilterTapped(object? sender, TappedEventArgs e)
    {
        if (_isNavigating)
        {
            return;
        }

        _isNavigating = true;

        try
        {
            await Shell.Current.GoToAsync(
                BarberCardServiceSelectPage.Route,
                new Dictionary<string, object> { ["owner"] = _viewModel });
        }
        finally
        {
            _isNavigating = false;
        }
    }

    /// <summary>
    /// Передаёт выбранный салон: меняются пояс, «сегодня» и сетка.
    /// </summary>
    private async void OnSalonChanged(object? sender, EventArgs e)
    {
        if (sender is Picker picker)
        {
            await _viewModel.SelectSalonAsync(picker.SelectedItem as BarberSalonOption);
        }
    }

    /// <summary>
    /// Передаёт выбранную дату: сетка перезапрашивается.
    /// </summary>
    private async void OnDateSelected(object? sender, DateChangedEventArgs e)
    {
        if (e.NewDate is { } date)
        {
            await _viewModel.SelectDateAsync(date);
        }
    }

    /// <summary>
    /// Открывает полноэкранный просмотр с выбранного кадра.
    /// </summary>
    /// <remarks>
    /// Индекс считается здесь, потому что навигация — дело приложения, а не Core. Просмотр
    /// получает кадры и номер объектами маршрута: отдельного эндпоинта «фото по id» нет.
    /// </remarks>
    private async void OnPhotoTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not BarberPhotoOption photo)
        {
            return;
        }

        var index = _viewModel.Photos.IndexOf(photo);

        if (index < 0)
        {
            return;
        }

        await Shell.Current.GoToAsync(
            PortfolioPhotoPage.Route,
            new Dictionary<string, object>
            {
                ["photos"] = _viewModel.Photos,
                ["index"] = index,
            });
    }

    /// <summary>
    /// Передаёт тап по чипу специализации во ViewModel: там решается, что открыть и закрыть.
    /// </summary>
    /// <remarks>
    /// На телефоне hover нет, поэтому веб-подсказка открывается тапом. Решение об открытии,
    /// переключении и закрытии принимает ViewModel: страница только передаёт пункт, как
    /// <see cref="OnPhotoTapped"/> передаёт кадр.
    /// </remarks>
    private void OnSpecializationTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is BarberSpecializationOption specialization)
        {
            _viewModel.ToggleSpecializationCommand.Execute(specialization);
        }
    }

    /// <summary>
    /// Возвращает карточку к заголовку «Отзывы» после смены страницы.
    /// </summary>
    private void OnReviewsPageChanged(object? sender, EventArgs e) =>
        Dispatcher.Dispatch(async () =>
            await PageScroll.ScrollToAsync(ReviewsSection, ScrollToPosition.Start, true));

    /// <summary>
    /// Передаёт событие очереди на UI-поток: Core про диспетчер MAUI не знает.
    /// </summary>
    /// <param name="sender">Источник событий очереди.</param>
    /// <param name="e">Изменение очереди.</param>
    private void OnOutboxChanged(object? sender, OutboxChangedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnOutboxChangedAsync(e));

    /// <summary>
    /// Передаёт событие delta-синхронизации на UI-поток: Core про диспетчер MAUI не знает.
    /// </summary>
    /// <remarks>
    /// Подписка живёт между <c>OnAppearing</c> и <c>OnDisappearing</c>: карточка остаётся в
    /// стеке и возвращается, поэтому скрытый экран не перечитывает избранное по чужому событию.
    /// </remarks>
    /// <param name="sender">Источник событий синхронизации.</param>
    /// <param name="e">Применённые изменения ресурса.</param>
    private void OnSyncChanged(object? sender, SyncAppliedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnSyncAppliedAsync(e.Resource));

    /// <summary>
    /// Уводит на вкладку «Профиль» вместо отдельной формы входа.
    /// </summary>
    /// <remarks>
    /// Стек вкладки «Поиск» сохраняется при переключении вкладок, поэтому выбранный слот
    /// переживает вход и после возврата «Записаться» уже доступна.
    /// </remarks>
    private async void OnSignInClicked(object? sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("//profile");
    }

    /// <summary>
    /// Открывает список записей: там видны и подтверждённые, и незавершённые заявки.
    /// </summary>
    /// <remarks>
    /// Нужен для отклонённой заявки, которую нельзя показать подтверждённой на карточке:
    /// исход и действия по операции живут в разделе «Записи».
    /// </remarks>
    private async void OnBookingsClicked(object? sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("//bookings");
    }

    /// <summary>
    /// Открывает экран решения конфликта для текущей конфликтной операции.
    /// </summary>
    /// <remarks>
    /// Маршрут и имя query-параметра берутся из <see cref="OfflineRoutes"/>: экран
    /// регистрируется координатором, а строки маршрута не дублируются на странице.
    /// </remarks>
    private async void OnConflictClicked(object? sender, EventArgs e)
    {
        if (_viewModel.ConflictOperationId is not { } operationId)
        {
            return;
        }

        await Shell.Current.GoToAsync(
            string.Concat(
                OfflineRoutes.BookingConflict,
                "?",
                OfflineRoutes.BookingConflictQuery,
                "=",
                operationId.ToString("D")));
    }
}
