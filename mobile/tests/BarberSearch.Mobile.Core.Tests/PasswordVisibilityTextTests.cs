using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;
using Xunit;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Подписи кнопки-глаза в поле пароля.
/// </summary>
public sealed class PasswordVisibilityTextTests
{
    [Fact]
    public void Description_Russian_NamesTheAction()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal("Показать пароль", PasswordVisibilityText.Show);
        Assert.Equal("Скрыть пароль", PasswordVisibilityText.Hide);
    }

    [Fact]
    public void Description_HiddenPassword_OffersToShow()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal("Показать пароль", PasswordVisibilityText.Description(false));
    }

    [Fact]
    public void Description_VisiblePassword_OffersToHide()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal("Скрыть пароль", PasswordVisibilityText.Description(true));
    }

    [Fact]
    public void Description_English_TranslatesBothStates()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Show password", PasswordVisibilityText.Description(false));
        Assert.Equal("Hide password", PasswordVisibilityText.Description(true));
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
