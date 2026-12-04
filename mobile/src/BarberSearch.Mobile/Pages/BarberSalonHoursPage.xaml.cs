using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Экран «Часы работы» салона: недельный график владельца и закреплённое сохранение.
/// </summary>
/// <remarks>
/// <para>
/// Страница резолвится из DI фабрикой маршрута, поэтому ViewModel приходит конструктором.
/// Раздел «Салоны» передаёт владельца объектом маршрута <c>owner</c>, а выбранную карточку —
/// <c>salon</c>: без владельца объявлять результат некому, а без карточки неизвестно, чьи
/// часы показывать, и страница закрывается.
/// </para>
/// <para>
/// Это страница Shell поверх кабинета, а не модальное окно веба: возврат и есть отмена,
/// поэтому отдельной кнопки «Отмена» нет, как и у остальных дочерних экранов кабинета. Сами
/// часы страница не рисует — их рисует общий <c>SalonHoursSectionView</c>, который стоит и на
/// правке данных; здесь только описание салона и закреплённая кнопка сохранения.
/// </para>
/// <para>
/// Страница сохраняет и нетронутый шаблон будней: она открыта именно за часами, поэтому
/// «Сохранить» задаёт рамку даже у салона, где её ещё нет. Страница правки данных такого не
/// делает, и её поведение не меняется.
/// </para>
/// </remarks>
public partial class BarberSalonHoursPage : ContentPage, IQueryAttributable
{
    /// <summary>
    /// Маршрут страницы в Shell.
    /// </summary>
    public const string Route = BarberCabinetRoutes.SalonHours;

    private readonly BarberSalonHoursViewModel _viewModel;

    private BarberSalonsViewModel? _owner;
    private bool _queryApplied;

    /// <summary>
    /// Создаёт страницу часов салона.
    /// </summary>
    /// <param name="viewModel">Состояние страницы.</param>
    public BarberSalonHoursPage(BarberSalonHoursViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();

        _viewModel = viewModel;

        BindingContext = viewModel;
    }

    /// <summary>
    /// Принимает раздел «Салоны» владельцем, а карточку салона — предметом правки.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Нужны оба параметра: владелец объявляет результат в баннере раздела, карточка задаёт
    /// название, пояс и идентификатор салона. Shell создаёт страницу раньше, чем становится
    /// известно содержимое, поэтому при неполных параметрах единственный разумный выход —
    /// сразу закрыться, а не показывать часы неизвестного салона.
    /// </para>
    /// <para>
    /// Инициализация одна на страницу: повторный вызов заново прочитал бы неделю и затёр бы
    /// уже набранные дни. Подписка на <see cref="BarberSalonHoursViewModel.Saved"/> ставится
    /// здесь же, до первой отправки, — команда кнопки живёт во ViewModel и до появления
    /// страницы недоступна.
    /// </para>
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
            || ownerValue is not BarberSalonsViewModel owner
            || !query.TryGetValue("salon", out var salonValue)
            || salonValue is not BarberSalonItem salon)
        {
            Dispatcher.Dispatch(async () => await Shell.Current.GoToAsync(".."));

            return;
        }

        _owner = owner;
        _queryApplied = true;

        _viewModel.Initialize(salon);
        _viewModel.Saved += OnSaved;
    }

    /// <summary>
    /// Объявляет результат в разделе «Салоны» и закрывает экран.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Обработчик снимает подписку первым делом: запись не повторяется, а второй успех снял бы
    /// уже другую страницу с того же экземпляра ViewModel. Список раздел перечитает сам на
    /// Pop — отдельный вызов <see cref="BarberSalonsViewModel.ActivateAsync"/> здесь был бы
    /// лишним запросом.
    /// </para>
    /// <para>
    /// Если человек уже ушёл с экрана, пока запрос был в полёте, закрывать нечего: сообщение
    /// всё равно пишется в раздел, а второй <c>Pop</c> снял бы сам кабинет.
    /// </para>
    /// </remarks>
    /// <param name="sender">ViewModel страницы.</param>
    /// <param name="message">
    /// Сообщение для баннера раздела: «Часы работы сохранены.» или список мастеров, вышедших
    /// за новую рамку.
    /// </param>
    private async void OnSaved(object? sender, string message)
    {
        _viewModel.Saved -= OnSaved;

        if (_owner is { } owner)
        {
            owner.Announcement = message;
        }

        if (!ReferenceEquals(Shell.Current.CurrentPage, this))
        {
            return;
        }

        await Shell.Current.GoToAsync("..");
    }
}
