using System.Globalization;
using BarberSearch.Mobile.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Карточка даты в полосе над записями выбранного дня.
/// </summary>
/// <remarks>
/// <para>
/// Карточка хранит только календарную дату и готовые подписи: месяц, число и день недели.
/// Форматирование идёт через культуру выбранного языка, поэтому частые в кабинете
/// английские и русские подписи строятся одним правилом, а не списком названий.
/// </para>
/// <para>
/// <see cref="IsSelected"/> и <see cref="HasBookings"/> меняет раздел «Записи»: выбор
/// переносит подсветку без пересоздания полосы, а точка «есть записи» появляется после
/// загрузки очередной страницы. Оба свойства наблюдаемые, потому что их читает XAML.
/// </para>
/// </remarks>
public sealed partial class BookingDateOption : ObservableObject
{
    /// <summary>
    /// Создаёт карточку даты с подписями текущего языка.
    /// </summary>
    /// <param name="date">Календарная дата дня в поясе устройства.</param>
    /// <param name="isSelected">Дата выбрана при построении полосы.</param>
    public BookingDateOption(DateOnly date, bool isSelected = false)
    {
        Date = date;
        _isSelected = isSelected;

        var month = date.ToString("MMM", Loc.Culture).TrimEnd('.');

        // Русская карточка показывает месяц строчными, как в «15 нояб.», а английская —
        // заглавными, как в макете дат: «NOV». Правило одно для обоих клиентов.
        MonthText = Loc.Locale == Locale.En ? month.ToUpperInvariant() : month;
        DayText = date.Day.ToString(CultureInfo.InvariantCulture);
        WeekdayText = date.ToString("ddd", Loc.Culture).ToUpperInvariant();
    }

    /// <summary>
    /// Календарная дата карточки в поясе устройства.
    /// </summary>
    public DateOnly Date { get; }

    /// <summary>
    /// Сокращённый месяц: «нояб» или «NOV».
    /// </summary>
    public string MonthText { get; }

    /// <summary>
    /// Число месяца без ведущего нуля: «15».
    /// </summary>
    public string DayText { get; }

    /// <summary>
    /// День недели заглавными: «ЧТ» или «THU».
    /// </summary>
    public string WeekdayText { get; }

    /// <summary>
    /// Карточка показывает выбранную дату.
    /// </summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>
    /// На эту дату уже загружены живые записи «Ближайших».
    /// </summary>
    [ObservableProperty]
    private bool _hasBookings;
}
