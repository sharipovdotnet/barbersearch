using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки текстов поддержки: подписи темы, статуса и автора, время сообщения, даты истории
/// и превью строки истории.
/// </summary>
/// <remarks>
/// Строки повторяют веб (<c>frontend/src/components/account/support-chat.tsx</c>,
/// <c>frontend/src/lib/support.ts</c>). Время и даты форматируются культурой выбранного языка,
/// а не телефона, поэтому ожидания не зависят от настроек машины.
/// </remarks>
public sealed class SupportTextTests
{
    /// <summary>
    /// 10 декабря 2026, 10:05 UTC.
    /// </summary>
    private static readonly DateTimeOffset Instant = new(2026, 12, 10, 10, 5, 0, TimeSpan.Zero);

    private static readonly SupportRequestSummaryResponse Summary = new(
        Guid.Parse("9e300000-0000-4000-8000-0000000000a1"),
        SupportTopic.Payment,
        SupportRequestStatus.Closed,
        new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 12, 2, 11, 0, 0, TimeSpan.Zero),
        "Оплата прошла",
        SupportMessageSender.Operator);

    [Theory]
    [InlineData(SupportTopic.Booking, "Запись")]
    [InlineData(SupportTopic.Payment, "Оплата")]
    [InlineData(SupportTopic.Account, "Аккаунт")]
    [InlineData(SupportTopic.Other, "Другое")]
    public void Topic_EveryValue_ShowsRussianCaption(SupportTopic topic, string expected) =>
        Assert.Equal(expected, SupportText.Topic(topic));

    [Theory]
    [InlineData(SupportRequestStatus.AwaitingSupport, "Ожидает ответа поддержки")]
    [InlineData(SupportRequestStatus.AwaitingCustomer, "Ожидает ответа клиента")]
    [InlineData(SupportRequestStatus.Closed, "Закрыто")]
    public void Status_EveryValue_ShowsRussianCaption(
        SupportRequestStatus status,
        string expected) =>
        Assert.Equal(expected, SupportText.Status(status));

    [Theory]
    [InlineData(SupportRequestStatus.AwaitingSupport, "Ожидает ответа поддержки")]
    [InlineData(SupportRequestStatus.AwaitingCustomer, "Ожидает вашего ответа")]
    [InlineData(SupportRequestStatus.Closed, "Закрыто")]
    public void RequesterStatus_EveryValue_ShowsRussianCaption(
        SupportRequestStatus status,
        string expected) =>
        Assert.Equal(expected, SupportText.RequesterStatus(status));

    [Theory]
    [InlineData(SupportMessageSender.Customer, "Вы")]
    [InlineData(SupportMessageSender.Operator, "Поддержка")]
    public void Sender_EveryValue_ShowsRussianCaption(
        SupportMessageSender sender,
        string expected) =>
        Assert.Equal(expected, SupportText.Sender(sender));

    [Fact]
    public void Labels_English_UseWebWording()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Booking", SupportText.Topic(SupportTopic.Booking));
        Assert.Equal("Payment", SupportText.Topic(SupportTopic.Payment));
        Assert.Equal("Account", SupportText.Topic(SupportTopic.Account));
        Assert.Equal("Other", SupportText.Topic(SupportTopic.Other));
        Assert.Equal("Awaiting support reply", SupportText.Status(SupportRequestStatus.AwaitingSupport));
        Assert.Equal("Awaiting customer reply", SupportText.Status(SupportRequestStatus.AwaitingCustomer));
        Assert.Equal("Closed", SupportText.Status(SupportRequestStatus.Closed));
        Assert.Equal("Awaiting your reply", SupportText.RequesterStatus(SupportRequestStatus.AwaitingCustomer));
        Assert.Equal("You", SupportText.Sender(SupportMessageSender.Customer));
        Assert.Equal("Support", SupportText.Sender(SupportMessageSender.Operator));
    }

    [Fact]
    public void MessageTime_NoTimeZone_ShowsUtcClock()
    {
        Assert.Equal("10:05", SupportText.MessageTime(Instant, null));
    }

    [Fact]
    public void MessageTime_WithTimeZone_ShowsLocalClock()
    {
        var moscow = SalonClock.TryResolve("Europe/Moscow");

        Assert.NotNull(moscow);
        Assert.Equal("13:05", SupportText.MessageTime(Instant, moscow));
    }

    [Fact]
    public void ShortDateTime_Russian_ShowsShortDayMonthAndClock() =>
        Assert.Equal("10 дек. 10:05", SupportText.ShortDateTime(Instant, null));

    [Fact]
    public void ShortDateTime_English_ShowsShortDayMonthAndClock()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("10 Dec 10:05", SupportText.ShortDateTime(Instant, null));
    }

    [Fact]
    public void HistoryCreated_ShowsWebPrefixAndMoment() =>
        Assert.Equal("Создано 10 дек. 10:05", SupportText.HistoryCreated(Instant, null));

    [Fact]
    public void HistoryUpdated_ShowsWebPrefixAndMoment() =>
        Assert.Equal("Обновлено 10 дек. 10:05", SupportText.HistoryUpdated(Instant, null));

    [Fact]
    public void HistoryCreatedAndUpdated_English_TranslatePrefixes()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Created 10 Dec 10:05", SupportText.HistoryCreated(Instant, null));
        Assert.Equal("Updated 10 Dec 10:05", SupportText.HistoryUpdated(Instant, null));
    }

    [Theory]
    [InlineData(SupportMessageSender.Customer, "Вы: ")]
    [InlineData(SupportMessageSender.Operator, "Поддержка: ")]
    public void PreviewPrefix_BySender_ShowsAuthorAndColon(
        SupportMessageSender sender,
        string expected) =>
        Assert.Equal(expected, SupportText.PreviewPrefix(sender));

    [Fact]
    public void Preview_Summary_UsesLastMessageSenderAndPreview()
    {
        Assert.Equal("Поддержка: Оплата прошла", SupportText.Preview(Summary));
    }

    [Fact]
    public void Preview_English_TranslatesSender()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Support: Оплата прошла", SupportText.Preview(Summary));
    }

    [Fact]
    public void Constants_MatchDomainAndServerLimits()
    {
        Assert.Equal(2000, SupportText.MessageMaxLength);
        Assert.Equal(10, SupportText.HistoryPageSize);
        Assert.Equal(SupportTopic.Other, SupportText.DefaultTopic);
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(1, "1")]
    [InlineData(99, "99")]
    [InlineData(100, "99+")]
    [InlineData(150, "99+")]
    [InlineData(-5, "0")]
    public void BadgeCount_EveryRange_CapsAbove99(int count, string expected) =>
        Assert.Equal(expected, SupportText.BadgeCount(count));

    /// <summary>
    /// Включает язык на время теста и возвращает прежний: <see cref="Loc"/> — модульный.
    /// </summary>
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
    /// Возвращает прежний модульный перевод после теста.
    /// </summary>
    private sealed class RestoreLocale(ILocalization previous) : IDisposable
    {
        public void Dispose() => Loc.Current = previous;
    }
}
