using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Экран «Мастера салона»: поиск и добавление мастера, состав салона и открепление.
/// </summary>
/// <remarks>
/// <para>
/// Страница резолвится из DI фабрикой маршрута, поэтому ViewModel приходит конструктором.
/// Раздел «Салоны» передаёт владельца объектом маршрута <c>owner</c>, а выбранную карточку —
/// <c>salon</c>: без владельца объявлять результат некому, а без карточки неизвестно, чей
/// состав показывать, и страница закрывается.
/// </para>
/// <para>
/// Почему страница, а не диалог. В вебе это модальное окно <c>SalonBarbersDialog</c>; в MAUI
/// модальных диалогов с формой нет, а рисовать своё окно поверх кабинета пришлось бы вручную.
/// Страница Shell повторяет остальные дочерние экраны кабинета: возврат (системный жест или
/// кнопка «назад») и есть закрытие, а раздел «Салоны» остаётся под ней и перечитывает список
/// на Pop. Веб-диалог делится на две половины — добавление и состав, — и страница повторяет
/// обе: карточка поиска стоит над составом, как в вебе после PR #229, чтобы при длинном
/// списке поле не уезжало под него.
/// </para>
/// <para>
/// Почему экран не закрывает себя после действия. Добавление и открепление — не сохранение
/// формы, а правка списка: человек пришёл сюда именно чтобы управлять составом и обычно делает
/// несколько правок подряд (добавил одного, убрал ошибочного, проверил выключенного). Закрытие
/// после каждой записи означало бы заново открывать экран из карточки салона. Поэтому
/// результат («Мастер добавлен: Имя.» / «Мастер откреплён.») уходит в раздел, а страница
/// остаётся: ответ <c>204</c> не несёт строк, и список перечитывается здесь же.
/// </para>
/// <para>
/// Чтение при открытии одно — состав; пустая страница ничего не запрашивает. Оно повторяется
/// само, пока страница видна: <see cref="PageVisibility"/> знает и про уход в фон, где
/// <see cref="Page.OnDisappearing"/> не вызывается. Поэтому <see cref="BarberSalonBarbersViewModel.ActivateAsync"/>
/// и <see cref="BarberSalonBarbersViewModel.Deactivate"/> — это пара «видна/скрыта», а не
/// разовое чтение в <see cref="OnAppearing"/>.
/// </para>
/// </remarks>
public partial class BarberSalonBarbersPage : ContentPage, IQueryAttributable
{
    /// <summary>
    /// Маршрут страницы в Shell.
    /// </summary>
    public const string Route = BarberCabinetRoutes.SalonBarbers;

    private readonly BarberSalonBarbersViewModel _viewModel;

    private BarberSalonsViewModel? _owner;
    private IDisposable? _visibility;
    private bool _queryApplied;

    /// <summary>
    /// Создаёт страницу состава салона.
    /// </summary>
    /// <param name="viewModel">Состояние состава.</param>
    public BarberSalonBarbersPage(BarberSalonBarbersViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();

        _viewModel = viewModel;

        BindingContext = viewModel;
    }

    /// <summary>
    /// Принимает раздел «Салоны» владельцем, а карточку салона — предметом чтения.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Нужны оба параметра: владелец объявляет результат в баннере раздела, карточка задаёт
    /// салон и его владельца — по владельцу строки помечаются бейджем и теряют кнопку
    /// открепления. Shell создаёт страницу раньше, чем становится известно содержимое,
    /// поэтому при неполных параметрах единственный разумный выход — сразу закрыться, а не
    /// показывать пустой список, который выглядел бы как салон без мастеров.
    /// </para>
    /// <para>
    /// Инициализация одна на страницу: повторный вызов сбросил бы уже прочитанный состав и
    /// набранную строку поиска. Подписка на <see cref="BarberSalonBarbersViewModel.Changed"/>
    /// ставится здесь же, до первого действия: команды строк живут во ViewModel, и событие
    /// приходит только после записи.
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
        SubscribeChanged();
    }

    /// <summary>
    /// Подписывается на видимость страницы: чтение состава и поиск идут, только пока она видна.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Подписка не ждёт <see cref="ApplyQueryAttributes"/>: Shell не гарантирует, что
    /// параметры маршрута придут раньше появления, а окно нужно слушать с первого кадра.
    /// Неинициализированная ViewModel просто не начинает чтение.
    /// </para>
    /// <para>
    /// <see cref="PageVisibility.Watch"/> ждёт пару <see cref="Action"/>, а
    /// <see cref="BarberSalonBarbersViewModel.ActivateAsync"/> возвращает
    /// <see cref="Task"/>, поэтому запуск идёт без ожидания: «видна» — это не команда, а
    /// состояние, и ошибки чтения ViewModel разбирает сам, превращая их в
    /// <see cref="BarberSalonBarbersViewModel.ErrorMessage"/>. Ожидание внутри обработчика
    /// окна ничего бы не изменило: держать экран в ожидании ему нечем.
    /// </para>
    /// </remarks>
    protected override void OnAppearing()
    {
        base.OnAppearing();

        _visibility?.Dispose();
        _visibility = PageVisibility.Watch(
            this,
            () => _ = _viewModel.ActivateAsync(),
            _viewModel.Deactivate);

        SubscribeChanged();
    }

    /// <summary>
    /// Сообщает ViewModel, что страница скрыта, и снимает подписку на результат.
    /// </summary>
    /// <remarks>
    /// <see cref="IDisposable.Dispose"/> сам сообщает «скрыта» и снимает подписку на окно,
    /// поэтому отдельного вызова <see cref="BarberSalonBarbersViewModel.Deactivate"/>
    /// здесь нет. Подписка на <see cref="BarberSalonBarbersViewModel.Changed"/> тоже
    /// снимается: экран ушёл, объявление больше некуда писать, а раздел под ним всё равно
    /// перечитает список на Pop. Следующее появление подпишет экран снова — команда уже
    /// начатого действия могла завершиться и после ухода, и её объявление потерялось бы
    /// вместе с подпиской.
    /// </remarks>
    protected override void OnDisappearing()
    {
        _viewModel.Changed -= OnChanged;

        _visibility?.Dispose();
        _visibility = null;

        base.OnDisappearing();
    }

    /// <summary>
    /// Подписывает страницу на результат действия ровно один раз.
    /// </summary>
    /// <remarks>
    /// Пара «снять и подписать» делает подписку одной на страницу: <see cref="ApplyQueryAttributes"/>
    /// вызывается один раз, а <see cref="OnAppearing"/> повторяется после каждого возврата, и
    /// двойной обработчик написал бы одно и то же объявление дважды.
    /// </remarks>
    private void SubscribeChanged()
    {
        _viewModel.Changed -= OnChanged;
        _viewModel.Changed += OnChanged;
    }

    /// <summary>
    /// Открепляет мастера после нативного подтверждения.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Открепление необратимо: после него к мастеру в этом салоне нельзя записаться, и хотя
    /// вернуть его можно тем же поиском выше, расписание пары уходит вместе с привязкой.
    /// Поэтому диалог повторяет предупреждение веб-диалога (<c>SalonBarbersDialog</c>):
    /// расписание остаётся историей, новые записи становятся недоступны.
    /// </para>
    /// <para>
    /// Подтверждение спрашивает страница, а не ViewModel: <c>DisplayAlert</c> — платформенный
    /// диалог, и разметка задаёт вопрос до записи, оставляя команду во ViewModel. Так же
    /// подтверждаются удаление отзыва, отмена записи и неявка.
    /// </para>
    /// </remarks>
    /// <param name="sender">Кнопка «Открепить» строки состава.</param>
    /// <param name="e">Аргументы события.</param>
    private async void OnDetachClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: SalonBarberItem item })
        {
            return;
        }

        var accepted = await DisplayAlertAsync(
            Loc.T("Открепить мастера?"),
            Loc.T(
                "{0} больше не будет работать в этом салоне. Его расписание останется историей, но новые записи станут недоступны.",
                item.DisplayName),
            Loc.T("Открепить"),
            Loc.T("Отмена"));

        if (!accepted)
        {
            return;
        }

        await _viewModel.DetachCommand.ExecuteAsync(item);
    }

    /// <summary>
    /// Объявляет результат действия в разделе «Салоны», оставляя страницу открытой.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Пишется только баннер раздела: список он перечитает сам на Pop, а отдельный вызов
    /// <see cref="BarberSalonsViewModel.ActivateAsync"/> здесь был бы лишним запросом к
    /// скрытому разделу. Подписка не снимается: человек продолжает управлять составом, и
    /// следующее действие должно объявиться так же.
    /// </para>
    /// <para>
    /// Экран не закрывается осознанно: открепление — правка списка, а не сохранение формы, и
    /// после одной правки обычно идёт вторая. Причина отказа живёт в
    /// <see cref="BarberSalonBarbersViewModel.ActionError"/> и объявлением не считается.
    /// </para>
    /// </remarks>
    /// <param name="sender">ViewModel состава.</param>
    /// <param name="message">«Мастер добавлен: Имя.» или «Мастер откреплён.».</param>
    private void OnChanged(object? sender, string message)
    {
        if (_owner is { } owner)
        {
            owner.Announcement = message;
        }
    }
}
