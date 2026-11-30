using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.ViewModels;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки вариантов фильтра «Тип заведения»: порядок, подписи и подсказки веба.
/// </summary>
/// <remarks>
/// Список повторяет веб (<c>frontend/src/components/home/search-form.tsx</c> и
/// <c>frontend/src/lib/salon-type.ts</c>): «Любой тип» первым, затем четыре формата в порядке
/// <c>SALON_TYPE_ORDER</c>. Подписи и подсказки — те же, что у
/// <see cref="BarberSalonTypeOption"/>: второго словаря строк нет.
/// </remarks>
public sealed class SearchSalonTypeOptionTests
{
    [Fact]
    public void CreateAll_ReturnsAnyTypeFirstThenWebOrder()
    {
        var options = SearchSalonTypeOption.CreateAll();

        // «Любой тип» — отсутствие фильтра: null только у первого варианта.
        Assert.Equal(5, options.Count);
        Assert.Equal(
            [null, SalonType.Barbershop, SalonType.HairdressingSalon, SalonType.ColorStudio, SalonType.BeautySalon],
            options.Select(option => option.Type));
        Assert.Null(options[0].Type);
        Assert.DoesNotContain(options.Skip(1), option => option.Type is null);
    }

    [Fact]
    public void CreateAll_ReturnsWebLabels()
    {
        var options = SearchSalonTypeOption.CreateAll();

        Assert.Equal(
            ["Любой тип", "Барбершоп", "Парикмахерская", "Студия колористики", "Салон красоты"],
            options.Select(option => option.Label));
    }

    [Fact]
    public void CreateAll_ReturnsWebHints()
    {
        var options = SearchSalonTypeOption.CreateAll();

        Assert.Equal(
            [
                "Формат заведения, где принимает мастер.",
                "Стрижки и борода, мужской формат.",
                "Классические стрижки, укладка и уход.",
                "Окрашивание, блонд и тонирование.",
                "Волосы, ногти и косметология в одном месте.",
            ],
            options.Select(option => option.Hint));
    }
}
