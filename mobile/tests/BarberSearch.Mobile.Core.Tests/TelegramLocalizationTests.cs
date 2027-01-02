using BarberSearch.Mobile.Core.Localization;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Английские строки карточки привязки Telegram из отдельного файла <c>telegram.en.json</c>.
/// </summary>
/// <remarks>
/// Новый срез не правит общий <c>en.json</c>: его строки лежат встроенным ресурсом рядом и
/// объединяются при загрузке. Тест проверяет обе стороны объединения — новые ключи
/// переводятся, а прежний каталог не потерян.
/// </remarks>
public sealed class TelegramLocalizationTests
{
    [Fact]
    public void TelegramTexts_English_AreTranslated()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Telegram notifications", Loc.T("Уведомления в Telegram"));
        Assert.Equal(
            "Receive booking notifications in Telegram.",
            Loc.T("Присылать уведомления о записях в Telegram."));
        Assert.Equal(
            "Telegram receives the time, service, salon and barber. Your phone number, notes and the cancellation reason are never sent.",
            Loc.T("В Telegram приходят время, услуга, салон и мастер. Телефон, заметка и причина отмены не отправляются."));
        Assert.Equal(
            "Telegram is not configured on the server.",
            Loc.T("Telegram не настроен на сервере."));
        Assert.Equal(
            "Telegram notifications are temporarily disabled.",
            Loc.T("Уведомления в Telegram временно отключены."));
    }

    [Fact]
    public void TelegramActions_English_UseShortLabels()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Connected", Loc.T("Подключён"));
        Assert.Equal("Not connected", Loc.T("Не подключён"));
        Assert.Equal("Connect", Loc.T("Подключить"));
        Assert.Equal("Disconnect", Loc.T("Отключить"));
        Assert.Equal("Check", Loc.T("Проверить"));
        Assert.Equal("Open Telegram", Loc.T("Открыть Telegram"));
        Assert.Equal("Code: CABC123", Loc.T("Код: {0}", "CABC123"));
        Assert.Equal(
            "Open the bot and tap “Open Telegram”. The code is valid for 10 minutes.",
            Loc.T("Откройте бота и нажмите «Открыть Telegram». Код действует 10 минут."));
    }

    [Fact]
    public void TelegramErrors_English_AreTranslated()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(
            "Could not load Telegram settings.",
            Loc.T("Не удалось загрузить настройки Telegram."));
        Assert.Equal(
            "Could not connect Telegram.",
            Loc.T("Не удалось подключить Telegram."));
        Assert.Equal(
            "Could not disconnect Telegram.",
            Loc.T("Не удалось отключить Telegram."));
        Assert.Equal(
            "Telegram is already connected. Refresh the status.",
            Loc.T("Telegram уже подключён. Обновите состояние."));
    }

    [Fact]
    public void TelegramTexts_Russian_ReturnSource()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal("Уведомления в Telegram", Loc.T("Уведомления в Telegram"));
        Assert.Equal("Код: CABC123", Loc.T("Код: {0}", "CABC123"));
    }

    [Fact]
    public void ExistingCatalog_StillWorksNextToTelegramFile()
    {
        using var _ = UseLocale(Locale.En);

        // Общий каталог остаётся частью перевода: объединение не должно его потерять.
        Assert.Equal("Search", Loc.T("Поиск"));
        Assert.Equal("Telegram", Loc.T("Telegram"));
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
