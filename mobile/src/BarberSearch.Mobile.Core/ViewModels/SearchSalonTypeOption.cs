using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.ViewModels.Barber;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Вариант фильтра «Тип заведения»: формат заведения, подпись и подсказка.
/// </summary>
/// <remarks>
/// <para>
/// Повторяет веб (<c>frontend/src/components/home/search-form.tsx</c> и
/// <c>frontend/src/lib/salon-type.ts</c>): «Любой тип» первым, затем четыре формата
/// в порядке <c>SALON_TYPE_ORDER</c>. Подписи и подсказки берутся из единственного словаря
/// <see cref="BarberSalonTypeOption"/>: второго switch с теми же строками быть не должно.
/// </para>
/// <para>
/// Строки вычисляются в конструкторе, а не кэшируются в статике: при смене языка приложение
/// пересобирает Shell и создаёт ViewModel заново, поэтому замороженная подпись пережила бы
/// переключение.
/// </para>
/// </remarks>
public sealed partial class SearchSalonTypeOption : ObservableObject
{
    /// <summary>
    /// Создаёт вариант формата заведения с локализованными подписью и подсказкой.
    /// </summary>
    /// <param name="type">
    /// Формат заведения; <c>null</c> — «Любой тип», фильтр не отправляется.
    /// </param>
    public SearchSalonTypeOption(SalonType? type)
    {
        Type = type;
        Label = type is { } labelType
            ? BarberSalonTypeOption.LabelFor(labelType)
            : Loc.T("Любой тип");
        Hint = type is { } hintType
            ? BarberSalonTypeOption.HintFor(hintType)
            : Loc.T("Формат заведения, где принимает мастер.");
    }

    /// <summary>
    /// Формат заведения для запроса; <c>null</c> — «Любой тип», фильтра нет.
    /// </summary>
    public SalonType? Type { get; }

    /// <summary>
    /// Подпись чипа: «Любой тип», «Барбершоп», «Парикмахерская», «Студия колористики»
    /// или «Салон красоты».
    /// </summary>
    public string Label { get; }

    /// <summary>
    /// Подсказка выбранного формата — строка под чипами.
    /// </summary>
    public string Hint { get; }

    /// <summary>
    /// Выбран ли этот чип в группе «Тип заведения».
    /// </summary>
    /// <remarks>
    /// Пять вариантов рисуются <c>BindableLayout</c>, поэтому подсветка чипа привязана к самому
    /// варианту, а не к отдельному индексу в форме. Флаг ведёт
    /// <see cref="SearchViewModel.SelectedSalonTypeOption"/>: в группе он всегда ровно у одного
    /// варианта.
    /// </remarks>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>
    /// Варианты фильтра в порядке веба: «Любой тип», затем четыре формата.
    /// </summary>
    /// <returns>
    /// Пять вариантов; список создаётся на каждый вызов, чтобы подписи соответствовали
    /// текущему языку.
    /// </returns>
    public static IReadOnlyList<SearchSalonTypeOption> CreateAll() =>
    [
        new(null),
        new(SalonType.Barbershop),
        new(SalonType.HairdressingSalon),
        new(SalonType.ColorStudio),
        new(SalonType.BeautySalon),
    ];
}
