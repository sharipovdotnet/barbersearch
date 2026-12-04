using BarberSearch.Mobile.Core.Auth.QuickSignIn;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Тексты быстрого входа по биометрии на обоих языках.
/// </summary>
/// <remarks>
/// «Осталась 1 попытка» и «Осталось 2 попытки» отличаются не только существительным, но и
/// глаголом, поэтому проверяются фразой целиком: склейка «Осталось {0}» дала бы
/// «Осталось 1 попытка».
/// </remarks>
public sealed class QuickSignInTextTests
{
    [Fact]
    public void AttemptsLeft_Russian_UsesVerbAndPluralAgreement()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal("Осталась 1 попытка", QuickSignInText.AttemptsLeft(1));
        Assert.Equal("Осталось 2 попытки", QuickSignInText.AttemptsLeft(2));
        Assert.Equal("Осталось 5 попыток", QuickSignInText.AttemptsLeft(5));
    }

    [Fact]
    public void AttemptsLeft_English_TranslatesVerbAndPlural()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("1 attempt left", QuickSignInText.AttemptsLeft(1));
        Assert.Equal("2 attempts left", QuickSignInText.AttemptsLeft(2));
        Assert.Equal("5 attempts left", QuickSignInText.AttemptsLeft(5));
    }

    [Fact]
    public void UnlockButton_Russian_NamesActualBiometry()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal("Войти по Face ID", QuickSignInText.UnlockButton(BiometryKind.Face));
        Assert.Equal(
            "Войти по отпечатку пальца",
            QuickSignInText.UnlockButton(BiometryKind.Fingerprint));
        Assert.Equal("Войти по биометрии", QuickSignInText.UnlockButton(BiometryKind.Unknown));
    }

    [Fact]
    public void UnlockButton_English_NamesActualBiometry()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Sign in with Face ID", QuickSignInText.UnlockButton(BiometryKind.Face));
        Assert.Equal(
            "Sign in with your fingerprint",
            QuickSignInText.UnlockButton(BiometryKind.Fingerprint));
        Assert.Equal(
            "Sign in with biometrics",
            QuickSignInText.UnlockButton(BiometryKind.Unknown));
    }

    [Fact]
    public void Unavailable_Russian_ExplainsWhatToFix()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal(
            "Быстрый вход недоступен на этом устройстве.",
            QuickSignInText.Unavailable(SessionKeyAvailability.NoHardware));
        Assert.Equal(
            "Быстрый вход недоступен: в телефоне не добавлены отпечаток или Face ID.",
            QuickSignInText.Unavailable(SessionKeyAvailability.NothingEnrolled));
        Assert.Equal(
            "Быстрый вход недоступен: в телефоне не задан код-пароль.",
            QuickSignInText.Unavailable(SessionKeyAvailability.NoDeviceCredential));
        Assert.Equal(
            string.Empty,
            QuickSignInText.Unavailable(SessionKeyAvailability.Available));
    }

    [Fact]
    public void Unavailable_English_ExplainsWhatToFix()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(
            "Biometric sign-in is unavailable on this device.",
            QuickSignInText.Unavailable(SessionKeyAvailability.NoHardware));
        Assert.Equal(
            "Biometric sign-in is unavailable: no fingerprint or Face ID is set up on this phone.",
            QuickSignInText.Unavailable(SessionKeyAvailability.NothingEnrolled));
        Assert.Equal(
            "Biometric sign-in is unavailable: this phone has no passcode.",
            QuickSignInText.Unavailable(SessionKeyAvailability.NoDeviceCredential));
        Assert.Equal(
            string.Empty,
            QuickSignInText.Unavailable(SessionKeyAvailability.Available));
    }

    [Fact]
    public void SignedInAs_Russian_InsertsNameFromSettings()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal("Вы вошли как Анна", QuickSignInText.SignedInAs("Анна"));
    }

    [Fact]
    public void SignedInAs_English_InsertsNameFromSettings()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Signed in as Anna", QuickSignInText.SignedInAs("Anna"));
    }

    /// <summary>
    /// Переключает язык интерфейса на время теста и возвращает прежний.
    /// </summary>
    /// <param name="locale">Язык теста.</param>
    /// <returns>Освобождение, возвращающее прежний сервис перевода.</returns>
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

    /// <summary>
    /// Возвращает прежний сервис перевода после теста.
    /// </summary>
    /// <param name="previous">Прежний сервис.</param>
    private sealed class RestoreLocale(ILocalization previous) : IDisposable
    {
        /// <inheritdoc />
        public void Dispose() => Loc.Current = previous;
    }
}
