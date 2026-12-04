using BarberSearch.Mobile.Core.Auth.QuickSignIn;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Тексты входа по 4-значному коду на обоих языках.
/// </summary>
/// <remarks>
/// «Осталась 1 попытка» и «Осталось 2 попытки» отличаются и глаголом, и существительным,
/// поэтому фраза проверяется целиком: склейка «Осталось {0}» дала бы «Осталось 1 попытка».
/// Плюрализация — общая с биометрией (<see cref="PluralKey.Attempts"/>), а не вторая копия.
/// </remarks>
public sealed class PinSignInTextTests
{
    [Fact]
    public void WrongCode_Russian_ShowsServerAttemptsLeft()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal("Неверный код. Осталось 2 попытки", PinSignInText.WrongCode(2));
        Assert.Equal("Неверный код. Осталась 1 попытка", PinSignInText.WrongCode(1));
        Assert.Equal("Неверный код. Осталось 5 попыток", PinSignInText.WrongCode(5));
    }

    [Fact]
    public void WrongCode_Russian_WithoutAttemptsLeft_OmitsCount()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal("Неверный код.", PinSignInText.WrongCode(null));
    }

    [Fact]
    public void WrongCode_English_TranslatesCodeAndAttempts()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Incorrect code. 2 attempts left", PinSignInText.WrongCode(2));
        Assert.Equal("Incorrect code. 1 attempt left", PinSignInText.WrongCode(1));
        Assert.Equal("Incorrect code.", PinSignInText.WrongCode(null));
    }

    [Fact]
    public void Blocked_Russian_ExplainsThreeFailedAttempts()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal(
            "Код-пароль отключён после трёх неудачных попыток. Войдите по паролю — включить его снова можно в «Безопасности».",
            PinSignInText.Blocked);
    }

    [Fact]
    public void Blocked_English_ExplainsThreeFailedAttempts()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(
            "The 4-digit code was turned off after three failed attempts. Sign in with your password; you can turn it on again in Security.",
            PinSignInText.Blocked);
    }

    [Fact]
    public void Network_Russian_ExplainsNoConnection()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            PinSignInText.Network);
    }

    [Fact]
    public void Network_English_ExplainsNoConnection()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(
            "No connection to the server. Check your connection and try again.",
            PinSignInText.Network);
    }

    [Fact]
    public void TooMany_Russian_AsksToWait()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal(
            "Слишком много запросов. Подождите минуту и повторите.",
            PinSignInText.TooMany);
    }

    [Fact]
    public void TooMany_English_AsksToWait()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(
            "Too many requests. Wait a minute and try again.",
            PinSignInText.TooMany);
    }

    [Fact]
    public void Digit_Russian_NamesKeyForScreenReader()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal("Цифра 7", PinSignInText.Digit(7));
        Assert.Equal("Цифра 0", PinSignInText.Digit(0));
    }

    [Fact]
    public void Digit_English_NamesKeyForScreenReader()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Digit 7", PinSignInText.Digit(7));
        Assert.Equal("Digit 0", PinSignInText.Digit(0));
    }

    [Fact]
    public void AttemptsLeft_Russian_ReusesBiometricPlural()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal(QuickSignInText.AttemptsLeft(2), PinSignInText.AttemptsLeft(2));
        Assert.Equal("Осталось 2 попытки", PinSignInText.AttemptsLeft(2));
        Assert.Equal("Осталась 1 попытка", PinSignInText.AttemptsLeft(1));
    }

    [Fact]
    public void AttemptsLeft_English_ReusesBiometricPlural()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(QuickSignInText.AttemptsLeft(1), PinSignInText.AttemptsLeft(1));
        Assert.Equal("2 attempts left", PinSignInText.AttemptsLeft(2));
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
