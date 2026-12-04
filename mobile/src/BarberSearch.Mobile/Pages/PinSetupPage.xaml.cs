using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Экран задания кода: первый набор, повтор и сохранение на сервере.
/// </summary>
/// <remarks>
/// <para>
/// Страница открывается тумблером карточки «Код-пароль» и предложением восстановить быстрый
/// вход на «Профиле». Она живёт поверх стека того экрана, который её открыл: возврат оставляет
/// загруженный профиль на месте. Владелец приходит объектом маршрута — тот же экземпляр
/// <see cref="SecurityViewModel"/> или <see cref="ProfileViewModel"/>, который открыл страницу,
/// поэтому после сохранения тумблер и строка состояния обновляются прямо в нём.
/// </para>
/// <para>
/// После успеха страница закрывается через <c>..</c>, то есть снимается со стека: «назад» с
/// «Безопасности» ведёт в «Профиль», а не обратно в набор кода. «Отмена» и системный «назад»
/// ничего не меняют — привязка не тронута, настройки не записаны.
/// </para>
/// </remarks>
public partial class PinSetupPage : ContentPage, IQueryAttributable
{
    /// <summary>
    /// Маршрут страницы в Shell.
    /// </summary>
    public const string Route = "pin-setup";

    private readonly PinSetupViewModel _viewModel;

    private bool _queryApplied;
    private bool _isNavigating;

    /// <summary>
    /// Создаёт экран задания кода.
    /// </summary>
    /// <param name="viewModel">Состояние страницы.</param>
    public PinSetupPage(PinSetupViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();

        _viewModel = viewModel;

        BindingContext = viewModel;
    }

    /// <summary>
    /// Подписывается на успешное сохранение при появлении экрана.
    /// </summary>
    /// <remarks>
    /// Подписка живёт один визит: если системный «назад» снял страницу, пока сохранение ещё
    /// шло, поздний успех не должен снять с стека уже «Безопасность».
    /// </remarks>
    protected override void OnAppearing()
    {
        base.OnAppearing();

        _viewModel.Completed -= OnCompleted;
        _viewModel.Completed += OnCompleted;
    }

    /// <summary>
    /// Снимает подписку на сохранение, пока страница не на экране.
    /// </summary>
    protected override void OnDisappearing()
    {
        _viewModel.Completed -= OnCompleted;

        base.OnDisappearing();
    }

    /// <summary>
    /// Принимает экран-владелец, которому отдаётся готовый код.
    /// </summary>
    /// <remarks>
    /// Без владельца код некуда сохранять: страница сразу закрывается, вместо того чтобы
    /// показывать набор, который ничего не изменит.
    /// </remarks>
    /// <param name="query">Параметры маршрута.</param>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (_queryApplied)
        {
            return;
        }

        if (!query.TryGetValue("owner", out var ownerValue)
            || ownerValue is not IPinSetupOwner owner)
        {
            Dispatcher.Dispatch(async () => await CloseAsync());

            return;
        }

        _queryApplied = true;

        _viewModel.Initialize(owner);
    }

    /// <summary>
    /// Закрывает страницу после успешного сохранения.
    /// </summary>
    private void OnCompleted(object? sender, EventArgs e) =>
        Dispatcher.Dispatch(async () => await CloseAsync());

    /// <summary>
    /// Закрывает страницу без сохранения.
    /// </summary>
    private async void OnCancelClicked(object? sender, EventArgs e) => await CloseAsync();

    /// <summary>
    /// Снимает страницу со стека, не открывая второй переход поверх первого.
    /// </summary>
    /// <remarks>
    /// <c>..</c> не просто скрывает страницу, а убирает её из стека: после успеха повторный
    /// «назад» не вернёт набор кода. Повторное нажатие гасится флагом — двойной тап по
    /// «Отмене» или завершение сохранения не должны снять лишний экран.
    /// </remarks>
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
