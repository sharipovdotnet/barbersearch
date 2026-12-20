using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.ViewModels.Support;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки строк поддержки: сообщение, строка истории и чип темы.
/// </summary>
/// <remarks>
/// Строки собираются из контрактов API и форматируются <see cref="SupportText"/>;
/// пояс передаётся явно, чтобы результат не зависел от пояса машины.
/// </remarks>
public sealed class SupportDisplayItemTests
{
    [Fact]
    public void SupportMessageItem_MapsFieldsAndFormatsTimeInGivenZone()
    {
        var instant = new DateTimeOffset(2026, 12, 10, 10, 5, 0, TimeSpan.Zero);
        var message = SupportTestData.Message(
            SupportTestData.MessageId,
            "Здравствуйте",
            SupportMessageSender.Customer,
            instant);
        var moscow = SalonClock.TryResolve("Europe/Moscow");

        Assert.NotNull(moscow);

        var item = new SupportMessageItem(message, moscow);

        Assert.Equal(SupportTestData.MessageId, item.Id);
        Assert.Equal("Здравствуйте", item.Body);
        Assert.Equal("Вы", item.AuthorLabel);
        Assert.Equal("13:05", item.TimeText);
        Assert.True(item.IsCustomer);
    }

    [Fact]
    public void SupportMessageItem_Operator_IsNotCustomer()
    {
        var message = SupportTestData.Message(
            SupportTestData.MessageId,
            "Ответ",
            SupportMessageSender.Operator,
            SupportTestData.FirstMessageAt);

        var item = new SupportMessageItem(message, TimeZoneInfo.Utc);

        Assert.Equal("Поддержка", item.AuthorLabel);
        Assert.Equal("10:05", item.TimeText);
        Assert.False(item.IsCustomer);
    }

    [Fact]
    public void SupportHistoryItem_MapsLabelsDatesAndPreview()
    {
        var summary = SupportTestData.Summary(
            SupportTestData.RequestId,
            SupportTopic.Payment,
            SupportRequestStatus.Closed,
            new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero),
            "Оплата прошла",
            SupportMessageSender.Operator);

        var item = new SupportHistoryItem(summary, TimeZoneInfo.Utc);

        Assert.Equal(SupportTestData.RequestId, item.Id);
        Assert.Equal("Оплата", item.TopicLabel);
        Assert.Equal("Закрыто", item.StatusLabel);
        Assert.Equal(SupportText.HistoryCreated(summary.CreatedAt, TimeZoneInfo.Utc), item.CreatedText);
        Assert.Equal(SupportText.HistoryUpdated(summary.LastMessageAt, TimeZoneInfo.Utc), item.UpdatedText);
        Assert.Equal("Поддержка: Оплата прошла", item.PreviewText);
    }

    [Fact]
    public void SupportTopicOption_StartsWithUnselectedStateAndLocalizedLabel()
    {
        var option = new SupportTopicOption(SupportTopic.Account);

        Assert.Equal(SupportTopic.Account, option.Topic);
        Assert.Equal("Аккаунт", option.Label);
        Assert.False(option.IsSelected);

        option.IsSelected = true;

        Assert.True(option.IsSelected);
    }

    [Fact]
    public void SupportTopicOption_AccessibleLabel_IncludesSelectedStateAndNotifies()
    {
        var option = new SupportTopicOption(SupportTopic.Booking);
        var changed = new List<string?>();
        option.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.Equal("Запись", option.AccessibleLabel);

        option.IsSelected = true;

        Assert.Equal("Запись, выбрано", option.AccessibleLabel);
        Assert.Contains(nameof(SupportTopicOption.AccessibleLabel), changed);

        option.IsSelected = false;

        Assert.Equal("Запись", option.AccessibleLabel);
    }

    [Fact]
    public void SupportTopicOption_AccessibleLabel_English_UsesSelectedSuffix()
    {
        using var _ = UseLocale(Locale.En);
        var option = new SupportTopicOption(SupportTopic.Booking);

        Assert.Equal("Booking", option.AccessibleLabel);

        option.IsSelected = true;

        Assert.Equal("Booking, selected", option.AccessibleLabel);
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
