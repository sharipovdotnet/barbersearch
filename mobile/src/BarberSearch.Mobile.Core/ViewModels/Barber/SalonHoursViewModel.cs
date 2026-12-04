using System.ComponentModel;
using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;
using BarberSearch.Mobile.Core.Api.Salons;
using BarberSearch.Mobile.Core.Formatting;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Секция «Часы работы» салона: семь дней, проверка конца и запись рамки.
/// </summary>
/// <remarks>
/// <para>
/// Повторяет веб-диалог (<c>frontend/src/components/salon/salon-hours-dialog.tsx</c>): та же
/// неделя с понедельника, тот же переключатель «выходной», та же проверка «конец позже
/// начала» до отправки и то же объявление о мастерах, чьи графики вышли за новую рамку.
/// Часовой пояс в строках не повторяется: он один на салон и подписан выше формой адреса —
/// в описании секции он назван ровно один раз.
/// </para>
/// <para>
/// Секция — не второй <c>BindingContext</c>: страница привязывается к
/// <see cref="BarberSalonEditViewModel.Hours"/> или к <see cref="BarberSalonHoursViewModel.Hours"/>,
/// а секция владеет только днями и их состоянием. Запись идёт одним <c>PUT</c> на семь дней —
/// частично сохранённых часов не бывает, — а <c>DELETE</c> снимает рамку целиком. Одна и та
/// же секция стоит на правке данных и на отдельной странице «Часы работы»; разметку обе
/// страницы берут из общего <c>SalonHoursSectionView</c>.
/// </para>
/// <para>
/// Пустой ответ <c>GET</c> — «часы не заданы», а не «секцию спрятать»: владельцу как раз и
/// нужно их заполнить, поэтому форма показывает шаблон будней 10:00–20:00, как пустой диалог
/// веба. Но шаблон — только предложение: пока владелец не поправил ни одного дня, страница
/// его не записывает, иначе сохранение адреса молча сузило бы слоты всех мастеров. Запись
/// идёт, когда часы уже заданы (их правка) или когда владелец изменил хотя бы один день.
/// Отдельная страница «Часы работы» — исключение: она открыта именно за рамкой и зовёт
/// <see cref="SaveAsync"/> с <c>force</c>, поэтому записывает и нетронутый шаблон.
/// После «Сбросить часы» запись снова пропускается, пока день не поправят, — иначе
/// сохранение контактов вернуло бы только что снятую рамку.
/// </para>
/// </remarks>
public sealed partial class SalonHoursViewModel : ObservableObject
{
    /// <summary>
    /// Порядок дней в форме и в запросе: неделя начинается с понедельника, как на сервере.
    /// </summary>
    private static readonly DayOfWeek[] WeekOrder =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday,
    ];

    private readonly ISalonsApi _salonsApi;
    private readonly SalonHoursDayRow[] _days;

    private Guid _salonId;

    /// <summary>
    /// Идёт предзаполнение: строки меняются программно и не означают правку владельца.
    /// </summary>
    private bool _isPrefilling;

    /// <summary>
    /// Владелец правил хотя бы один день с последнего чтения или снятия часов.
    /// </summary>
    /// <remarks>
    /// Нужен, чтобы пустой ответ «часов нет» не превращал шаблон в сохранённую рамку при
    /// сохранении адреса: пока день не изменён, запись часов не уходит вовсе.
    /// </remarks>
    private bool _hasOwnerEdit;

    /// <summary>
    /// Создаёт пустую секцию: семь строк с шаблоном будней, как у пустого диалога веба.
    /// </summary>
    /// <param name="salonsApi">Запись часов работы салона.</param>
    public SalonHoursViewModel(ISalonsApi salonsApi)
    {
        ArgumentNullException.ThrowIfNull(salonsApi);

        _salonsApi = salonsApi;
        _days = WeekOrder
            .Select(day => IsWeekend(day)
                ? new SalonHoursDayRow(day)
                : new SalonHoursDayRow(day, false, DefaultStart, DefaultEnd))
            .ToArray();

        foreach (var day in _days)
        {
            day.PropertyChanged += OnDayChanged;
        }
    }

    /// <summary>
    /// Дни недели в порядке формы: понедельник первый.
    /// </summary>
    public IReadOnlyList<SalonHoursDayRow> Days => _days;

    /// <summary>
    /// Идёт чтение сохранённых часов: форма ждёт, чтобы не показать шаблон вместо данных.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowForm))]
    [NotifyPropertyChangedFor(nameof(HasNoHours))]
    [NotifyPropertyChangedFor(nameof(CanClear))]
    [NotifyPropertyChangedFor(nameof(ShouldSave))]
    private bool _isLoading;

    /// <summary>
    /// Причина отказа чтения часов; <c>null</c>, когда чтение прошло.
    /// </summary>
    /// <remarks>
    /// При отказе форма прячется: шаблон поверх неизвестных сохранённых часов записался бы при
    /// первой же правке дня — владелец не увидел бы, что переписывает рамку, которую не
    /// прочитали. Владелец видит причину и «Повторить».
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoadError))]
    [NotifyPropertyChangedFor(nameof(ShowForm))]
    [NotifyPropertyChangedFor(nameof(HasNoHours))]
    [NotifyPropertyChangedFor(nameof(CanClear))]
    [NotifyPropertyChangedFor(nameof(ShouldSave))]
    private string? _loadError;

    /// <summary>
    /// Идёт запись: строки и кнопки секции не должны запускать вторую.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanClear))]
    [NotifyPropertyChangedFor(nameof(ShouldSave))]
    private bool _isBusy;

    /// <summary>
    /// У салона сохранены часы: «Сбросить часы» есть что снимать.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoHours))]
    [NotifyPropertyChangedFor(nameof(CanClear))]
    [NotifyPropertyChangedFor(nameof(ShouldSave))]
    private bool _hasHours;

    /// <summary>
    /// Часы сняты в этом сеансе; правка любого дня возвращает флаг.
    /// </summary>
    /// <remarks>
    /// Нужен ровно для одного: сохранение страницы не должно заново записывать шаблон после
    /// <c>DELETE</c>. Как только владелец поправит день, он снова просит часы задать.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShouldSave))]
    private bool _isCleared;

    /// <summary>
    /// Все рабочие дни валидны: конец позже начала.
    /// </summary>
    /// <remarks>
    /// Ошибка стоит под своей строкой, а страница по этому флагу гасит кнопку сохранения:
    /// иначе человек узнал бы о ней только после ответа сервера.
    /// </remarks>
    [ObservableProperty]
    private bool _isValid = true;

    /// <summary>
    /// Причина отказа записи или снятия; <c>null</c>, когда ошибки нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    /// <summary>
    /// Результат уже выполненного действия секции; <c>null</c>, когда показывать нечего.
    /// </summary>
    /// <remarks>
    /// Это только снятие часов: успешное сохранение закрывает страницу, и его объявление
    /// уходит в баннер раздела «Мои салоны».
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string? _statusMessage;

    /// <summary>
    /// Форма видна: чтение закончилось успешно.
    /// </summary>
    public bool ShowForm => !IsLoading && LoadError is null;

    /// <summary>
    /// Есть причина отказа чтения.
    /// </summary>
    public bool HasLoadError => LoadError is not null;

    /// <summary>
    /// Часы не заданы, и форма показывает шаблон.
    /// </summary>
    public bool HasNoHours => ShowForm && !HasHours;

    /// <summary>
    /// Есть что показать об ошибке записи или снятия.
    /// </summary>
    public bool HasError => ErrorMessage is not null;

    /// <summary>
    /// Есть результат выполненного действия.
    /// </summary>
    public bool HasStatus => StatusMessage is not null;

    /// <summary>
    /// Можно снимать часы: они сохранены, форма открыта и запись не идёт.
    /// </summary>
    public bool CanClear => ShowForm && HasHours && !IsBusy;

    /// <summary>
    /// Сохранение страницы должно записать часы.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ложь, пока часы читаются или не прочитались, и после «Сбросить часы», если владелец
    /// с тех пор не поправил ни одного дня.
    /// </para>
    /// <para>
    /// Часов у салона нет и владелец не трогал секцию — тоже ложь: шаблон в форме это
    /// предложение, а не рамка, и сохранение одного адреса не должно молча ограничивать
    /// мастеров. Сохранённые часы (их правка) пишутся всегда, чтобы страница не оставляла
    /// незамеченной правку, которая уже видна в форме.
    /// </para>
    /// </remarks>
    public bool ShouldSave => ShowForm && !IsCleared && (HasHours || _hasOwnerEdit);

    /// <summary>
    /// Читает сохранённые часы и заполняет семь строк.
    /// </summary>
    /// <remarks>
    /// Отказ чтения не бросается наружу: страница открывается ради адреса и контактов, и
    /// сорванное чтение часов не должно её ронять. Причина встаёт в <see cref="LoadError"/>,
    /// а форма прячется до «Повторить».
    /// </remarks>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task LoadAsync(Guid salonId, CancellationToken cancellationToken = default)
    {
        _salonId = salonId;
        IsLoading = true;
        LoadError = null;
        ErrorMessage = null;
        StatusMessage = null;

        try
        {
            var hours = await _salonsApi
                .GetWorkingHoursAsync(salonId, cancellationToken)
                .ConfigureAwait(true);

            Apply(hours);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран ушёл: показывать причину некому, а форма остаётся пустой.
        }
        catch (Exception exception)
        {
            LoadError = SalonHoursText.Error(exception, SalonHoursText.LoadFailed);
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Записывает семь дней одной заменой и возвращает объявление для раздела.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ничего не отправляет, когда писать нечего (<see cref="ShouldSave"/>) или форма
    /// невалидна: кнопка сохранения в этих случаях погашена, а метод остаётся честным для
    /// повторного вызова.
    /// </para>
    /// <para>
    /// <paramref name="force"/> снимает проверку <see cref="ShouldSave"/>, но не проверку
    /// <see cref="IsValid"/>: отдельная страница «Часы работы» существует ровно затем, чтобы
    /// задать рамку, поэтому её «Сохранить» записывает и нетронутый шаблон будней, как пустой
    /// диалог веба. Страница правки данных флаг не передаёт: там сохранение адреса не должно
    /// молча сужать слоты мастеров, и поведение остаётся прежним. Пустая неделя после
    /// «Сбросить часы» с флагом тоже запишется — это осознанное действие на странице, где
    /// владелец пришёл именно к часам.
    /// </para>
    /// <para>
    /// Отказ не бросается: страница уже сохранила адрес и контакты, и ей нужно остаться
    /// открытой с причиной в секции, а не показать общий отказ формы. Отмена страницей —
    /// исключение: её пробрасывают, чтобы вызывающий не объявил ложный успех.
    /// </para>
    /// </remarks>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="force">
    /// Записывать даже нетронутый шаблон: так «Сохранить» на отдельной странице часов задаёт
    /// рамку у салона, где её ещё нет.
    /// </param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>
    /// Готовое объявление: имена и дни мастеров за новой рамкой либо «Часы работы сохранены.».
    /// <c>null</c>, когда часы не записывались.
    /// </returns>
    public async Task<string?> SaveAsync(
        Guid salonId,
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        if ((!force && !ShouldSave) || !IsValid)
        {
            return null;
        }

        _salonId = salonId;
        IsBusy = true;
        ErrorMessage = null;
        StatusMessage = null;

        try
        {
            var affected = await _salonsApi
                .UpdateWorkingHoursAsync(salonId, BuildRequest(), cancellationToken)
                .ConfigureAwait(true);

            HasHours = true;
            IsCleared = false;

            return SalonHoursText.AffectedMessage(affected);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            ErrorMessage = SalonHoursText.Error(exception, SalonHoursText.SaveFailed);

            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Снимает часы салона и возвращает форму к шаблону.
    /// </summary>
    /// <remarks>
    /// Отдельное действие, а не «сохранить пустую форму»: контракт записи всегда ждёт семь
    /// дней, и пустая неделя означала бы «салон закрыт всегда», а не «рамки нет». Поэтому
    /// снятие — это <c>DELETE</c>, а не <c>PUT</c>. Подтверждение спрашивает страница
    /// (<c>DisplayAlert</c>), как и у остальных разрушающих действий: команда остаётся здесь,
    /// чтобы её можно было проверить без разметки.
    /// </remarks>
    [RelayCommand]
    private async Task ClearAsync(CancellationToken cancellationToken)
    {
        if (!CanClear)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        StatusMessage = null;

        try
        {
            await _salonsApi
                .ClearWorkingHoursAsync(_salonId, cancellationToken)
                .ConfigureAwait(true);

            ResetToTemplate();

            StatusMessage = SalonHoursText.Cleared;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран ушёл: показывать нечего.
        }
        catch (Exception exception)
        {
            ErrorMessage = SalonHoursText.Error(exception, SalonHoursText.ClearFailed);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Повторяет чтение часов после отказа: страница остаётся открытой.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены команды.</param>
    [RelayCommand]
    private Task ReloadAsync(CancellationToken cancellationToken) =>
        LoadAsync(_salonId, cancellationToken);

    /// <summary>
    /// Заполняет строки ответом: полная неделя — как есть, иначе шаблон будней.
    /// </summary>
    /// <remarks>
    /// Неполный набор (не семь разных дней) читается как «часы не заданы», ровно как его
    /// читает серверный гард: частичная неделя не должна молча ограничивать мастеров.
    /// </remarks>
    /// <param name="hours">Дни из ответа <c>GET</c>.</param>
    private void Apply(IReadOnlyList<BarberScheduleDayResponse> hours)
    {
        var byDay = new Dictionary<DayOfWeek, BarberScheduleDayResponse>();
        var isFullWeek = hours.Count == _days.Length;

        foreach (var day in hours)
        {
            if (!byDay.TryAdd(day.DayOfWeek, day))
            {
                isFullWeek = false;
            }
        }

        _isPrefilling = true;

        try
        {
            foreach (var row in _days)
            {
                if (isFullWeek && byDay.TryGetValue(row.DayOfWeek, out var day))
                {
                    row.IsDayOff = day.IsDayOff;
                    row.StartTime = day.IsDayOff
                        ? DefaultStart
                        : day.StartTime.ToTimeSpan();
                    row.EndTime = day.IsDayOff
                        ? DefaultEnd
                        : day.EndTime.ToTimeSpan();

                    continue;
                }

                row.IsDayOff = IsWeekend(row.DayOfWeek);
                row.StartTime = DefaultStart;
                row.EndTime = DefaultEnd;
            }
        }
        finally
        {
            _isPrefilling = false;
        }

        // Свежие данные с сервера — не правка владельца: шаблон пустых часов пишется только
        // после того, как человек изменит день, иначе сохранение адреса сузило бы рамку.
        _hasOwnerEdit = false;
        HasHours = isFullWeek;
        IsCleared = false;
        Recalculate();

        // Флаг не наблюдаемый: если HasHours и IsCleared не изменились, привязка иначе не
        // узнала бы, что запись часов больше не нужна.
        OnPropertyChanged(nameof(ShouldSave));
    }

    /// <summary>
    /// Возвращает форму к шаблону пустых часов.
    /// </summary>
    private void ResetToTemplate()
    {
        _isPrefilling = true;

        try
        {
            foreach (var row in _days)
            {
                row.IsDayOff = IsWeekend(row.DayOfWeek);
                row.StartTime = DefaultStart;
                row.EndTime = DefaultEnd;
            }
        }
        finally
        {
            _isPrefilling = false;
        }

        // Снятие — не правка: шаблон после него не пишется, пока владелец не тронет день.
        _hasOwnerEdit = false;
        HasHours = false;
        IsCleared = true;
        Recalculate();
    }

    /// <summary>
    /// Собирает тело записи: семь дней, у выходного время — <see cref="TimeOnly.MinValue"/>.
    /// </summary>
    /// <returns>Запрос замены часов работы.</returns>
    private UpdateSalonWorkingHoursRequest BuildRequest() =>
        new(_days
            .Select(day => day.IsDayOff
                ? new SalonWorkingHoursDayRequest(
                    day.DayOfWeek,
                    true,
                    TimeOnly.MinValue,
                    TimeOnly.MinValue)
                : new SalonWorkingHoursDayRequest(
                    day.DayOfWeek,
                    false,
                    day.StartTimeOnly,
                    day.EndTimeOnly))
            .ToList());

    /// <summary>
    /// Пересчитывает общую валидность формы после правки строки или предзаполнения.
    /// </summary>
    private void Recalculate() => IsValid = _days.All(day => !day.IsInvalid);

    /// <summary>
    /// Строка изменилась: это правка владельца, а не предзаполнение.
    /// </summary>
    /// <remarks>
    /// Обрабатываются только поля, которые владелец действительно меняет в форме. Служебные
    /// уведомления строки (<see cref="SalonHoursDayRow.IsInvalid"/>) не считаются правкой.
    /// </remarks>
    /// <param name="sender">Строка дня.</param>
    /// <param name="e">Изменённое свойство.</param>
    private void OnDayChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isPrefilling
            || e.PropertyName is not (nameof(SalonHoursDayRow.IsDayOff)
                or nameof(SalonHoursDayRow.StartTime)
                or nameof(SalonHoursDayRow.EndTime)))
        {
            return;
        }

        _hasOwnerEdit = true;
        IsCleared = false;
        StatusMessage = null;
        ErrorMessage = null;
        Recalculate();

        // Флаг не наблюдаемый, а от него зависит запись часов: без уведомления страница
        // сохранила бы адрес, не записав только что показанную рамку.
        OnPropertyChanged(nameof(ShouldSave));
    }

    /// <summary>
    /// Шаблон пустого дня: выходные — суббота и воскресенье.
    /// </summary>
    /// <param name="dayOfWeek">День недели.</param>
    /// <returns><c>true</c> для субботы и воскресенья.</returns>
    private static bool IsWeekend(DayOfWeek dayOfWeek) =>
        dayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    /// <summary>
    /// Начало буднего дня по умолчанию.
    /// </summary>
    private static TimeSpan DefaultStart => SalonHoursDayRow.DefaultStartTime;

    /// <summary>
    /// Окончание буднего дня по умолчанию.
    /// </summary>
    private static TimeSpan DefaultEnd => SalonHoursDayRow.DefaultEndTime;
}
