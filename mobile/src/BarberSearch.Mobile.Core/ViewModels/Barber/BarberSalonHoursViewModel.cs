using System.ComponentModel;
using BarberSearch.Mobile.Core.Api.Salons;
using BarberSearch.Mobile.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Отдельная страница «Часы работы» салона: недельный график владельца с закреплённым
/// сохранением.
/// </summary>
/// <remarks>
/// <para>
/// Повторяет диалог веба (<c>frontend/src/components/salon/salon-hours-dialog.tsx</c>): те же
/// семь дней, тот же «выходной», та же проверка «конец позже начала» и то же объявление о
/// мастерах, чьи графики вышли за новую рамку. В вебе это модальное окно поверх карточки
/// салона; на телефоне — страница Shell поверх кабинета, как остальные дочерние экраны:
/// возврат оставляет раздел «Салоны» на месте, а кнопка сохранения закреплена внизу и не
/// уезжает под прокруткой недели.
/// </para>
/// <para>
/// Форма — не копия: разметку недели владеет <c>SalonHoursSectionView</c> в приложении, а
/// состояние — <see cref="SalonHoursViewModel"/> в Core. Эта ViewModel только оборачивает
/// секцию страницей: название и пояс для подписи, одна кнопка сохранения и событие
/// <see cref="Saved"/> для баннера раздела. Та же секция стоит на странице правки данных, и
/// обе страницы показывают одну и ту же логику.
/// </para>
/// <para>
/// Часы страница сохраняет с <c>force</c>: на неё приходят именно за рамкой, поэтому нетронутый
/// шаблон будней тоже записывается — как пустой диалог веба. Страница правки данных флаг не
/// передаёт и по-прежнему не пишет шаблон без правки дня.
/// </para>
/// </remarks>
public sealed partial class BarberSalonHoursViewModel : ObservableObject
{
    private Guid _salonId;
    private string _salonName = string.Empty;
    private string _timeZoneId = string.Empty;

    /// <summary>
    /// Создаёт страницу часов: секция живёт столько же, сколько страница.
    /// </summary>
    /// <remarks>
    /// Секция — тот же класс, что на правке данных, поэтому правила «конец позже начала»,
    /// запись семи дней и снятие рамки не разъезжаются между двумя экранами.
    /// </remarks>
    /// <param name="salonsApi">Чтение, запись и снятие часов работы салона.</param>
    public BarberSalonHoursViewModel(ISalonsApi salonsApi)
    {
        ArgumentNullException.ThrowIfNull(salonsApi);

        Hours = new SalonHoursViewModel(salonsApi);
        Hours.PropertyChanged += OnHoursPropertyChanged;
    }

    /// <summary>
    /// Секция «Часы работы»: семь дней, проверка «конец позже начала» и запись рамки.
    /// </summary>
    /// <remarks>
    /// Секция — не второй <c>BindingContext</c>: страница привязывается к этой ViewModel, а
    /// разметка секции получает её объектом <c>BindingContext</c>. Так же устроена правка
    /// данных салона.
    /// </remarks>
    public SalonHoursViewModel Hours { get; }

    /// <summary>
    /// Идентификатор салона; он же адрес чтения и записи недели.
    /// </summary>
    public Guid SalonId => _salonId;

    /// <summary>
    /// Название салона: подписывает страницу в описании недели.
    /// </summary>
    public string SalonName => _salonName;

    /// <summary>
    /// Часовой пояс салона (IANA): время в форме — локальное время салона, а не устройства.
    /// </summary>
    /// <remarks>
    /// Пояс не выбирается здесь: он принадлежит адресу салона и меняется на странице правки
    /// данных. Страница часов только называет его, чтобы человек понимал, чьё это время.
    /// </remarks>
    public string TimeZoneId => _timeZoneId;

    /// <summary>
    /// Описание страницы — слова диалога веба, с поясом салона ровно один раз.
    /// </summary>
    /// <remarks>
    /// Ключ общий со страницей правки данных: одна формулировка на два экрана, и пояс не
    /// повторяется в каждой строке дня.
    /// </remarks>
    public string Description => Loc.T(
        "Салон «{0}»: задайте часы, в которые работают мастера. Время — в поясе салона {1}.",
        SalonName,
        TimeZoneId);

    /// <summary>
    /// Кнопка сохранения доступна: форма прочитана, неделя валидна и запись не идёт.
    /// </summary>
    /// <remarks>
    /// Чтение и его отказ держат кнопку погашенной: пока форма не показана, сохранять нечего, а
    /// нажатие выглядело бы как отправка невидимой недели. Уже идущая запись тоже гасит
    /// кнопку, чтобы одна неделя не ушла дважды.
    /// </remarks>
    public bool IsSaveEnabled => Hours.ShowForm && Hours.IsValid && !Hours.IsBusy;

    /// <summary>
    /// Подпись кнопки сохранения: «Сохранить» или «Сохраняем…».
    /// </summary>
    public string SaveButtonText => Hours.IsBusy
        ? Loc.T("Сохраняем…")
        : Loc.T("Сохранить");

    /// <summary>
    /// Часы сохранены: страница объявляет сообщение в разделе и закрывается.
    /// </summary>
    /// <remarks>
    /// Аргумент — «Часы работы сохранены.» либо список мастеров, вышедших за новую рамку. При
    /// отказе записи событие не поднимается: страница остаётся открытой с причиной в секции, и
    /// человек сам решает, повторить ли отправку.
    /// </remarks>
    public event EventHandler<string>? Saved;

    /// <summary>
    /// Завершение чтения часов при открытии — тестам, чтобы не ждать сеть.
    /// </summary>
    internal Task LoadCompletion { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Заполняет страницу выбранным салоном и запускает чтение недели.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Название и пояс карточка несёт, поэтому подпись готова сразу, а неделя догружается
    /// отдельным <c>GET</c>, как на правке данных: страница не ждёт сеть, чтобы показать, о
    /// каком салоне речь, а секция сама сменяет индикатор чтения на форму.
    /// </para>
    /// <para>
    /// Свойства без сеттера меняются здесь, а привязка может быть уже установлена: без
    /// уведомлений описание осталось бы от прошлого салона. Чтение хранится в
    /// <see cref="LoadCompletion"/> — тестам не нужно ждать сеть, чтобы увидеть строки.
    /// </para>
    /// </remarks>
    /// <param name="salon">Карточка салона из раздела «Мои салоны».</param>
    public void Initialize(BarberSalonItem salon)
    {
        ArgumentNullException.ThrowIfNull(salon);

        _salonId = salon.SalonId;
        _salonName = salon.Name;
        _timeZoneId = salon.TimeZoneId;

        OnPropertyChanged(nameof(SalonId));
        OnPropertyChanged(nameof(SalonName));
        OnPropertyChanged(nameof(TimeZoneId));
        OnPropertyChanged(nameof(Description));

        LoadCompletion = Hours.LoadAsync(salon.SalonId);
    }

    /// <summary>
    /// Сохраняет всю неделю и объявляет результат разделу.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Запись идёт с <c>force</c>: страница открыта именно за часами, и «Сохранить» задаёт
    /// рамку даже там, где её ещё нет и владелец ничего не менял — как пустой диалог веба.
    /// Невалидный день не уходит: кнопка в этом состоянии погашена (<see cref="IsSaveEnabled"/>),
    /// и команда остаётся честной для прямого вызова.
    /// </para>
    /// <para>
    /// Отказ записи не закрывает страницу и не поднимает <see cref="Saved"/>: причина уже стоит
    /// в <see cref="SalonHoursViewModel.ErrorMessage"/> секции. Отмена страницей — не ошибка:
    /// показывать её некому, и событие тоже не нужно.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены команды.</param>
    [RelayCommand]
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        if (!IsSaveEnabled)
        {
            return;
        }

        string? message;

        try
        {
            message = await Hours
                .SaveAsync(_salonId, force: true, cancellationToken)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран ушёл: ошибку показывать некому, и объявлять успех нечего.
            return;
        }

        if (message is not null)
        {
            Saved?.Invoke(this, message);
        }
    }

    /// <summary>
    /// Состояние секции изменилось: от него зависят кнопка сохранения и её подпись.
    /// </summary>
    /// <remarks>
    /// Слушаются только свойства, которые действительно меняют <see cref="IsSaveEnabled"/> или
    /// <see cref="SaveButtonText"/>: <c>IsBusy</c> — подпись и занятость, <c>IsValid</c> —
    /// доступность, <c>IsLoading</c> и <c>LoadError</c> — видимость формы. Остальные
    /// уведомления секции (дни, статус, причина) кнопку не трогают.
    /// </remarks>
    /// <param name="sender">Секция часов.</param>
    /// <param name="e">Изменённое свойство.</param>
    private void OnHoursPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SalonHoursViewModel.IsBusy)
            or nameof(SalonHoursViewModel.IsValid)
            or nameof(SalonHoursViewModel.IsLoading)
            or nameof(SalonHoursViewModel.LoadError))
        {
            OnPropertyChanged(nameof(IsSaveEnabled));
            OnPropertyChanged(nameof(SaveButtonText));
        }
    }
}
