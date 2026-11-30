using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Вариант «Тип заведения» в форме создания салона: торговый формат, подпись и подсказка.
/// </summary>
/// <remarks>
/// <para>
/// Повторяет веб (<c>frontend/src/lib/salon-type.ts</c>): те же четыре формата в том же
/// порядке, те же подписи «Барбершоп», «Парикмахерская», «Студия колористики», «Салон
/// красоты» и те же короткие подсказки. Подписи берутся через <see cref="Loc.T(string)"/>
/// при создании варианта и не кэшируются в статических полях: при смене языка приложение
/// пересобирает Shell и создаёт ViewModel заново, поэтому замороженная строка пережила бы
/// переключение.
/// </para>
/// <para>
/// Формат ортогонален <see cref="PlaceKind"/>: вид места отвечает «как устроен приём»,
/// формат — «что это за заведение». Тип задаётся только при создании и дальше не меняется.
/// </para>
/// </remarks>
public sealed partial class BarberSalonTypeOption : ObservableObject
{
    /// <summary>
    /// Создаёт вариант формата заведения с локализованными подписью и подсказкой.
    /// </summary>
    /// <param name="type">Торговый формат заведения.</param>
    public BarberSalonTypeOption(SalonType type)
    {
        Type = type;
        Label = LabelFor(type);
        Hint = HintFor(type);
    }

    /// <summary>
    /// Формат заведения, который уходит в API именем перечисления.
    /// </summary>
    public SalonType Type { get; }

    /// <summary>
    /// Подпись варианта: «Барбершоп», «Парикмахерская», «Студия колористики», «Салон красоты».
    /// </summary>
    public string Label { get; }

    /// <summary>
    /// Подсказка под подписью: одна строка, объясняющая, чем формат отличается.
    /// </summary>
    public string Hint { get; }

    /// <summary>
    /// Выбран ли этот вариант в радио-группе «Тип заведения».
    /// </summary>
    /// <remarks>
    /// Четыре варианта рисуются <c>BindableLayout</c>, поэтому подсветка выбранной карточки
    /// привязана к самому варианту, а не к отдельному индексу в форме. Флаг ведёт
    /// <see cref="BarberSalonCreateViewModel.SelectedTypeOption"/>: в группе он всегда ровно
    /// у одного варианта.
    /// </remarks>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>
    /// Форматы заведения в порядке радио-группы: от мужского формата к общему салону.
    /// </summary>
    /// <returns>
    /// Четыре варианта; массив создаётся на каждый вызов, чтобы подписи соответствовали
    /// текущему языку.
    /// </returns>
    public static IReadOnlyList<BarberSalonTypeOption> CreateAll() =>
    [
        new(SalonType.Barbershop),
        new(SalonType.HairdressingSalon),
        new(SalonType.ColorStudio),
        new(SalonType.BeautySalon),
    ];

    /// <summary>
    /// Подпись формата заведения — исходная русская строка каталога.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Единственный источник подписи: её переиспользует строка каталога
    /// <see cref="BarberSalonCatalogItem.TypeText"/>, поэтому второй switch заводить нельзя.
    /// </para>
    /// <para>
    /// Неизвестное и отсутствующее значение (<c>0</c>) подписывается «Барбершоп»: это
    /// серверный дефолт исторических строк, а не догадка клиента.
    /// </para>
    /// </remarks>
    /// <param name="type">Формат заведения из выбора или ответа API.</param>
    /// <returns>Подпись для карточки.</returns>
    public static string LabelFor(SalonType type) => Loc.T(type switch
    {
        SalonType.HairdressingSalon => "Парикмахерская",
        SalonType.ColorStudio => "Студия колористики",
        SalonType.BeautySalon => "Салон красоты",
        _ => "Барбершоп",
    });

    /// <summary>
    /// Подсказка формата заведения — исходная русская строка каталога.
    /// </summary>
    /// <remarks>
    /// Единственный источник подсказки: её переиспользует вариант фильтра поиска
    /// <see cref="SearchSalonTypeOption"/>, поэтому второй switch с теми же строками заводить
    /// нельзя. Неизвестное и отсутствующее значение (<c>0</c>) подсказывается как барбершоп —
    /// серверный дефолт исторических строк, а не догадка клиента.
    /// </remarks>
    /// <param name="type">Формат заведения.</param>
    /// <returns>Одна строка, объясняющая формат.</returns>
    public static string HintFor(SalonType type) => Loc.T(type switch
    {
        SalonType.HairdressingSalon => "Классические стрижки, укладка и уход.",
        SalonType.ColorStudio => "Окрашивание, блонд и тонирование.",
        SalonType.BeautySalon => "Волосы, ногти и косметология в одном месте.",
        _ => "Стрижки и борода, мужской формат.",
    });
}
