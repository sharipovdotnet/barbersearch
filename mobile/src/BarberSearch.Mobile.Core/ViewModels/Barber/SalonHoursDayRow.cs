using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Один день недели в секции «Часы работы» салона: выходной и его часы.
/// </summary>
/// <remarks>
/// <para>
/// Часы хранятся как <see cref="TimeSpan"/>, а не <see cref="TimeOnly"/>: <c>TimePicker.Time</c>
/// в MAUI привязан именно к <see cref="TimeSpan"/>, и конвертер в разметке не нужен — так же
/// устроен день редактора расписания.
/// </para>
/// <para>
/// У выходного дня часы остаются осмысленными 10:00–20:00, а не <c>00:00</c>: если владелец
/// включит день обратно, поля не начнутся с невалидного «00:00–00:00». На сервер для
/// выходного всё равно уходит <see cref="TimeOnly.MinValue"/> — контракт его время не смотрит.
/// </para>
/// <para>
/// <see cref="IsInvalid"/> — рабочего дня, кончающегося не позже, чем он начинается: та же
/// проверка, что у веба и у сервера, но показанная до отправки.
/// </para>
/// </remarks>
public sealed class SalonHoursDayRow : ObservableObject
{
    /// <summary>
    /// Начало рабочего дня по умолчанию: 10:00 — шаблон будней из веба.
    /// </summary>
    public static readonly TimeSpan DefaultStartTime = TimeSpan.FromHours(10);

    /// <summary>
    /// Окончание рабочего дня по умолчанию: 20:00 — шаблон будней из веба.
    /// </summary>
    public static readonly TimeSpan DefaultEndTime = TimeSpan.FromHours(20);

    private bool _isDayOff;
    private TimeSpan _startTime;
    private TimeSpan _endTime;

    /// <summary>
    /// Создаёт выходной день с шаблоном будней в полях времени.
    /// </summary>
    /// <param name="dayOfWeek">День недели.</param>
    public SalonHoursDayRow(DayOfWeek dayOfWeek)
        : this(dayOfWeek, true, DefaultStartTime, DefaultEndTime)
    {
    }

    /// <summary>
    /// Создаёт день недели с заданными значениями.
    /// </summary>
    /// <param name="dayOfWeek">День недели.</param>
    /// <param name="isDayOff">Салона в этот день не работает.</param>
    /// <param name="startTime">Начало работы; для выходного хранится как есть.</param>
    /// <param name="endTime">Окончание работы; для выходного хранится как есть.</param>
    public SalonHoursDayRow(
        DayOfWeek dayOfWeek,
        bool isDayOff,
        TimeSpan startTime,
        TimeSpan endTime)
    {
        DayOfWeek = dayOfWeek;
        _isDayOff = isDayOff;
        _startTime = Clamp(startTime);
        _endTime = Clamp(endTime);
    }

    /// <summary>
    /// День недели из ответа API.
    /// </summary>
    public DayOfWeek DayOfWeek { get; }

    /// <summary>
    /// Подпись дня: «Понедельник»… «Воскресенье».
    /// </summary>
    public string DayLabel => BarberScheduleText.Weekday(DayOfWeek);

    /// <summary>
    /// Салон в этот день не работает: переключатель «Выходной» в строке.
    /// </summary>
    public bool IsDayOff
    {
        get => _isDayOff;
        set
        {
            if (!SetProperty(ref _isDayOff, value))
            {
                return;
            }

            OnPropertyChanged(nameof(ShowTimes));
            OnPropertyChanged(nameof(IsInvalid));
        }
    }

    /// <summary>
    /// Показывать поля времени: у выходного их нет.
    /// </summary>
    public bool ShowTimes => !_isDayOff;

    /// <summary>
    /// Начало работы для <c>TimePicker.Time</c>.
    /// </summary>
    public TimeSpan StartTime
    {
        get => _startTime;
        set
        {
            if (SetProperty(ref _startTime, Clamp(value)))
            {
                OnPropertyChanged(nameof(IsInvalid));
            }
        }
    }

    /// <summary>
    /// Окончание работы для <c>TimePicker.Time</c>.
    /// </summary>
    public TimeSpan EndTime
    {
        get => _endTime;
        set
        {
            if (SetProperty(ref _endTime, Clamp(value)))
            {
                OnPropertyChanged(nameof(IsInvalid));
            }
        }
    }

    /// <summary>
    /// Рабочий день кончается не позже, чем начинается.
    /// </summary>
    public bool IsInvalid => !_isDayOff && _endTime <= _startTime;

    /// <summary>
    /// Подпись начала работы для скринридера: «Начало работы, Понедельник».
    /// </summary>
    /// <remarks>
    /// Поле времени отдельной видимой подписи не имеет: день назван в строке выше, и зрячий
    /// человек связывает их взглядом, а скринридер — только этой подписью. Та же подпись у
    /// веба (<c>aria-label</c> у <c>input type="time"</c>).
    /// </remarks>
    public string StartTimeLabel => Loc.T("Начало работы, {0}", DayLabel);

    /// <summary>
    /// Подпись окончания работы для скринридера: «Окончание работы, Понедельник».
    /// </summary>
    public string EndTimeLabel => Loc.T("Окончание работы, {0}", DayLabel);

    /// <summary>
    /// Начало для контракта запроса: только часы и минуты, без секунд.
    /// </summary>
    public TimeOnly StartTimeOnly => new(_startTime.Hours, _startTime.Minutes);

    /// <summary>
    /// Окончание для контракта запроса: только часы и минуты, без секунд.
    /// </summary>
    public TimeOnly EndTimeOnly => new(_endTime.Hours, _endTime.Minutes);

    /// <summary>
    /// Приводит время из <c>TimePicker</c> к суткам без секунд.
    /// </summary>
    /// <remarks>
    /// <c>TimePicker.Time</c> на разных платформах может прийти с секундами или с лишним днём
    /// (например, <c>1.00:00:00</c> вместо полуночи). Секунды отбрасываются, а значение
    /// зажимается в 00:00–23:59, чтобы <see cref="TimeOnly"/> строился без исключения.
    /// </remarks>
    /// <param name="value">Время из привязки.</param>
    /// <returns>Время в пределах суток.</returns>
    private static TimeSpan Clamp(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        return value >= TimeSpan.FromDays(1)
            ? new TimeSpan(23, 59, 0)
            : new TimeSpan(value.Hours, value.Minutes, 0);
    }
}
