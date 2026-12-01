using BarberSearch.Contracts.Addresses.SuggestAddresses;
using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Экран «Правка салона»: правка адреса и контактов карточки владельцем.
/// </summary>
/// <remarks>
/// <para>
/// Страница резолвится из DI фабрикой маршрута, поэтому ViewModel приходит конструктором.
/// Раздел «Салоны» передаёт владельца объектом маршрута <c>owner</c>, а выбранную карточку —
/// <c>salon</c>: без владельца объявлять результат некому, а без карточки форму нечем
/// предзаполнить, и страница закрывается.
/// </para>
/// <para>
/// Это страница Shell поверх кабинета, а не модальное окно веба. В браузере правка адреса и
/// правка контактов — два отдельных диалога с двумя кнопками; на телефоне это один экран с
/// теми же двумя блоками и одной кнопкой сохранения. Так человек видит обе половины данных
/// сразу и не закрывает окно дважды, а отправка всё равно идёт двумя <c>PUT</c> по порядку,
/// потому что и на сервере это два независимых запроса: адрес (город, улица, страна, пояс,
/// координаты) и контакты (телефон, сайт). Порядок тот же, что в вебе: сначала адрес — если
/// он не сохранился, контакты не отправляются, иначе телефон и сайт применились бы к старому
/// адресу, и человек не понял бы, какая половина формы сработала.
/// </para>
/// <para>
/// Координаты здесь не показываются и не редактируются: интерактивной карты на телефоне нет,
/// а введённые вручную <c>0, 0</c> затёрли бы настоящую точку салона и сломали поиск «на
/// карте» и сортировку по расстоянию. Форма получает широту и долготу из карточки салона и
/// отправляет их без изменений — правка адреса не должна обнулять координаты.
/// </para>
/// <para>
/// Чтений при открытии нет: форма предзаполнена карточкой, а подсказки города и адреса —
/// это запросы на ввод, а не загрузка экрана. Списки открываются только набором, поэтому
/// автоповтора здесь не заводится, и <c>OnAppearing</c> ничего не запускает. Возврат —
/// единственная отмена: отдельной кнопки «Отмена» нет, как и у остальных дочерних экранов
/// кабинета. Список «Мои салоны» раздел перечитывает сам на Pop.
/// </para>
/// </remarks>
public partial class BarberSalonEditPage : ContentPage, IQueryAttributable
{
    /// <summary>
    /// Маршрут страницы в Shell.
    /// </summary>
    public const string Route = BarberCabinetRoutes.EditSalon;

    private readonly BarberSalonEditViewModel _viewModel;

    private BarberSalonsViewModel? _owner;
    private bool _queryApplied;

    /// <summary>
    /// Создаёт форму правки данных салона.
    /// </summary>
    /// <param name="viewModel">Состояние формы.</param>
    public BarberSalonEditPage(BarberSalonEditViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();

        _viewModel = viewModel;

        BindingContext = viewModel;
    }

    /// <summary>
    /// Принимает раздел «Салоны» владельцем, а карточку салона — данными формы.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Нужны оба параметра: владелец объявляет результат в баннере раздела, карточка
    /// заполняет поля. Shell создаёт страницу раньше, чем становится известно содержимое,
    /// поэтому при неполных параметрах единственный разумный выход — сразу закрыться, а не
    /// показывать пустую форму, которая отправила бы пустой адрес.
    /// </para>
    /// <para>
    /// Инициализация одна на страницу: повторный вызов не должен затирать уже набранные
    /// поля значениями из карточки. Подписка на <see cref="BarberSalonEditViewModel.Saved"/>
    /// ставится здесь же, до первой отправки, — команда кнопки живёт в ViewModel и до
    /// появления страницы недоступна.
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
    /// Подставляет город из выбранной подсказки и убирает клавиатуру.
    /// </summary>
    /// <param name="sender">Распознаватель нажатия строки.</param>
    /// <param name="e">Параметр строки — сама подсказка города.</param>
    private void OnCitySuggestionTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not CitySuggestionResponse suggestion)
        {
            return;
        }

        _viewModel.UseCitySuggestionCommand.Execute(suggestion);

        CityEntry.Unfocus();
    }

    /// <summary>
    /// Подставляет улицу и почтовый индекс из выбранной подсказки и убирает клавиатуру.
    /// </summary>
    /// <remarks>
    /// Координаты салона не меняются: страница правки их не показывает и не редактирует,
    /// поэтому подставленная провайдером точка не должна затирать сохранённую.
    /// </remarks>
    /// <param name="sender">Распознаватель нажатия строки.</param>
    /// <param name="e">Параметр строки — сама подсказка адреса.</param>
    private void OnAddressSuggestionTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not AddressSuggestionResponse suggestion)
        {
            return;
        }

        _viewModel.UseAddressSuggestionCommand.Execute(suggestion);

        AddressEntry.Unfocus();
    }

    /// <summary>
    /// Объявляет результат в разделе «Салоны» и закрывает экран.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Обработчик снимает подписку первым делом: запись не повторяется, а второй успех снял бы
    /// уже другую страницу с того же экземпляра формы. Список раздел перечитает сам на Pop —
    /// отдельный вызов <see cref="BarberSalonsViewModel.ActivateAsync"/> здесь был бы лишним
    /// запросом.
    /// </para>
    /// <para>
    /// Если сохранён только адрес, а контакты не прошли, событие не поднимается вовсе: форма
    /// остаётся открытой с причиной отказа, и человек сам решает, повторить ли отправку.
    /// </para>
    /// <para>
    /// Если человек уже ушёл с экрана, пока запрос был в полёте, закрывать нечего: сообщение
    /// всё равно пишется в раздел, а второй <c>Pop</c> снял бы сам кабинет.
    /// </para>
    /// </remarks>
    /// <param name="sender">ViewModel формы.</param>
    /// <param name="message">«Данные салона сохранены.».</param>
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
