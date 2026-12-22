using System.Globalization;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Единственная строка пометки о данных из кэша: местное время, формат и перевод.
/// </summary>
public sealed class OfflineTextTests
{
    private static readonly DateTimeOffset SavedAt =
        new(2026, 11, 15, 18, 30, 0, TimeSpan.FromHours(3));

    [Fact]
    public void Notice_Russian_FormatsLocalSavedMoment()
    {
        using var _ = UseLocale(Locale.Ru);

        var moment = SavedAt
            .ToLocalTime()
            .ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

        Assert.Equal(
            $"Нет доступа к серверу. Показаны сохранённые данные на {moment}.",
            OfflineText.Notice(SavedAt));
    }

    [Fact]
    public void Notice_English_UsesCatalogTranslation()
    {
        using var _ = UseLocale(Locale.En);

        var moment = SavedAt
            .ToLocalTime()
            .ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

        Assert.Equal(
            $"Server unavailable. Showing saved data from {moment}.",
            OfflineText.Notice(SavedAt));
    }

    [Fact]
    public void Notice_ForeignCurrentCulture_StillUsesInvariantDayDotMonthFormat()
    {
        using var _ = UseLocale(Locale.Ru);

        var previous = CultureInfo.CurrentCulture;

        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

            var moment = SavedAt
                .ToLocalTime()
                .ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

            Assert.Equal(
                $"Нет доступа к серверу. Показаны сохранённые данные на {moment}.",
                OfflineText.Notice(SavedAt));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    private static RestoreLocale UseLocale(Locale locale)
    {
        var previous = Loc.Current;

        var localization = new CoreLocalization(
            new InMemoryLocaleStore(locale),
            initialLocale: locale);

        localization.Initialize();
        Loc.Current = localization;

        return new RestoreLocale(previous);
    }

    private sealed class RestoreLocale(ILocalization previous) : IDisposable
    {
        public void Dispose() => Loc.Current = previous;
    }
}
