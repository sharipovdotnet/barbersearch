using System.Collections.ObjectModel;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.ViewModels.Admin;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки строк админской поддержки: обращение очереди, сообщение, синхронизация ленты и
/// последняя бронь клиента.
/// </summary>
/// <remarks>
/// Строки собираются из контрактов API и форматируются <see cref="AdminSupportText"/>,
/// <see cref="SupportText"/> и <see cref="BookingText"/>; пояс передаётся явно, чтобы
/// результат не зависел от пояса машины.
/// </remarks>
public sealed class AdminSupportDisplayItemTests
{
    private static readonly Guid RequestId = Guid.Parse("9e400000-0000-4000-8000-0000000000a1");
    private static readonly Guid MessageId = Guid.Parse("9e400000-0000-4000-8000-0000000000b1");
    private static readonly Guid OtherMessageId = Guid.Parse("9e400000-0000-4000-8000-0000000000b2");
    private static readonly Guid CustomerId = Guid.Parse("9e400000-0000-4000-8000-0000000000a3");
    private static readonly Guid AuthorId = Guid.Parse("9e400000-0000-4000-8000-0000000000a4");
    private static readonly Guid BookingId = Guid.Parse("9e400000-0000-4000-8000-0000000000a5");
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LastMessageAt = new(2026, 12, 10, 10, 5, 0, TimeSpan.Zero);

    private static TimeZoneInfo Moscow => SalonClock.TryResolve("Europe/Moscow")
        ?? throw new InvalidOperationException("Europe/Moscow is unavailable.");

    [Fact]
    public void AdminSupportItem_MapsRowLabelsFlagsPreviewAndWaitingTime()
    {
        var item = new AdminSupportItem(
            Summary(SupportRequestStatus.AwaitingSupport, hasUnread: true),
            Now,
            TimeZoneInfo.Utc);

        Assert.Equal(RequestId, item.Id);
        Assert.Equal("Ева Клиентова", item.CustomerName);
        Assert.Equal("eva@example.com", item.CustomerEmail);
        Assert.Equal("ЕК", item.Initials);
        Assert.Equal("Оплата", item.TopicLabel);
        Assert.Equal("Ожидает ответа поддержки", item.StatusLabel);
        Assert.True(item.IsAwaitingSupport);
        Assert.False(item.IsAwaitingCustomer);
        Assert.False(item.IsClosed);
        Assert.True(item.HasUnread);
        Assert.Equal("Клиент: Не могу отменить запись", item.PreviewText);
        Assert.Equal("ждёт 3 дня", item.TimeText);
        Assert.Equal(
            "Есть непрочитанные сообщения. Ева Клиентова. eva@example.com. Оплата. " +
            "Ожидает ответа поддержки. ждёт 3 дня. Клиент: Не могу отменить запись",
            item.AccessibilityLabel);
    }

    [Theory]
    [InlineData(SupportRequestStatus.AwaitingSupport, true, false, false)]
    [InlineData(SupportRequestStatus.AwaitingCustomer, false, true, false)]
    [InlineData(SupportRequestStatus.Closed, false, false, true)]
    public void AdminSupportItem_StatusFlags_FollowStatus(
        SupportRequestStatus status,
        bool awaitingSupport,
        bool awaitingCustomer,
        bool closed)
    {
        var item = new AdminSupportItem(Summary(status), Now, TimeZoneInfo.Utc);

        Assert.Equal(awaitingSupport, item.IsAwaitingSupport);
        Assert.Equal(awaitingCustomer, item.IsAwaitingCustomer);
        Assert.Equal(closed, item.IsClosed);
    }

    [Fact]
    public void AdminSupportItem_Closed_ShowsUpdatedMomentInGivenZoneAndNoUnreadPrefix()
    {
        var lastMessageAt = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        var item = new AdminSupportItem(
            Summary(
                SupportRequestStatus.Closed,
                hasUnread: false,
                lastMessageAt: lastMessageAt),
            Now,
            TimeZoneInfo.Utc);

        Assert.False(item.HasUnread);
        Assert.Equal("Обновлено 2 дек. 10:00", item.TimeText);
        Assert.Equal(
            "Ева Клиентова. eva@example.com. Оплата. Закрыто. Обновлено 2 дек. 10:00. " +
            "Клиент: Не могу отменить запись",
            item.AccessibilityLabel);
    }

    [Fact]
    public void AdminSupportItem_EmptyPreview_KeepsSenderPrefix()
    {
        var item = new AdminSupportItem(
            Summary(SupportRequestStatus.AwaitingCustomer, preview: string.Empty),
            Now,
            TimeZoneInfo.Utc);

        Assert.Equal("Клиент: ", item.PreviewText);
    }

    [Fact]
    public void AdminSupportItem_BlankName_UsesEmailOnceForNameInitialsAndAccessibilityLabel()
    {
        var customer = new AdminSupportCustomerResponse(
            CustomerId,
            "eva@example.com",
            "   ",
            UserRole.Customer);
        var item = new AdminSupportItem(
            Summary(SupportRequestStatus.AwaitingSupport, customer: customer),
            Now,
            TimeZoneInfo.Utc);

        Assert.Equal("eva@example.com", item.CustomerName);
        Assert.Equal("eva@example.com", item.CustomerEmail);
        Assert.Equal("E", item.Initials);
        Assert.Equal(
            "Есть непрочитанные сообщения. eva@example.com. Оплата. " +
            "Ожидает ответа поддержки. ждёт 3 дня. Клиент: Не могу отменить запись",
            item.AccessibilityLabel);
    }

    [Fact]
    public void AdminSupportMessageItem_Customer_MapsFieldsLabelsAndTime()
    {
        var message = Message();
        var item = new AdminSupportMessageItem(
            message,
            "Ева Клиентова",
            TimeZoneInfo.Utc);

        Assert.Equal(MessageId, item.Id);
        Assert.Equal("Не могу отменить запись", item.Body);
        Assert.True(item.IsCustomer);
        Assert.False(item.IsOperator);
        Assert.Equal("Клиент: Ева Клиентова", item.AuthorLabel);
        Assert.Equal("10 дек. 10:05", item.TimeText);
    }

    [Fact]
    public void AdminSupportMessageItem_Operator_UsesAuthorAndGivenZone()
    {
        var message = Message(
            SupportMessageSender.Operator,
            Author(fullName: "  Админ Поддержки  "));
        var item = new AdminSupportMessageItem(message, "Ева Клиентова", Moscow);

        Assert.False(item.IsCustomer);
        Assert.True(item.IsOperator);
        Assert.Equal("Оператор: Админ Поддержки", item.AuthorLabel);
        Assert.Equal("10 дек. 13:05", item.TimeText);
    }

    [Fact]
    public void AdminSupportMessageItem_DeletedOperator_ShowsPlainOperator()
    {
        var message = Message(SupportMessageSender.Operator, author: null);
        var item = new AdminSupportMessageItem(message, "Ева Клиентова", TimeZoneInfo.Utc);

        Assert.True(item.IsOperator);
        Assert.Equal("Оператор", item.AuthorLabel);
    }

    [Fact]
    public void AdminSupportMessageItem_Matches_ComparesFieldsAndAuthorSnapshot()
    {
        var author = Author();
        var message = Message(SupportMessageSender.Operator, author);
        var item = new AdminSupportMessageItem(message, "Ева Клиентова", TimeZoneInfo.Utc);

        Assert.True(item.Matches(message, "Ева Клиентова"));
        Assert.False(item.Matches(message with { Id = OtherMessageId }, "Ева Клиентова"));
        Assert.False(
            item.Matches(
                message with { Sender = SupportMessageSender.Customer },
                "Ева Клиентова"));
        Assert.False(item.Matches(message with { Body = "Другой текст" }, "Ева Клиентова"));
        Assert.False(
            item.Matches(
                message with { CreatedAt = message.CreatedAt.AddMinutes(1) },
                "Ева Клиентова"));
        Assert.False(item.Matches(message with { Author = null }, "Ева Клиентова"));
        Assert.False(
            item.Matches(
                message with { Author = author with { Id = Guid.NewGuid() } },
                "Ева Клиентова"));
        Assert.False(
            item.Matches(
                message with { Author = author with { Email = "other@example.com" } },
                "Ева Клиентова"));
        Assert.False(
            item.Matches(
                message with { Author = author with { FullName = "Другой Админ" } },
                "Ева Клиентова"));
        Assert.False(item.Matches(message, "Другая Клиентка"));

        var customerMessage = Message();
        var customerItem = new AdminSupportMessageItem(
            customerMessage,
            "Ева Клиентова",
            TimeZoneInfo.Utc);

        Assert.True(customerItem.Matches(customerMessage, "Ева Клиентова"));
        Assert.False(
            customerItem.Matches(customerMessage with { Author = author }, "Ева Клиентова"));
    }

    [Fact]
    public void AdminSupportMessageSync_Identical_ReturnsFalseAndKeepsItems()
    {
        var target = new ObservableCollection<AdminSupportMessageItem>();
        var messages = new[]
        {
            Message(),
            Message(id: OtherMessageId, body: "Ответ", author: Author()),
        };

        Assert.True(
            AdminSupportMessageSync.Sync(
                target,
                messages,
                "Ева Клиентова",
                TimeZoneInfo.Utc));

        var first = target[0];
        var second = target[1];

        Assert.False(
            AdminSupportMessageSync.Sync(
                target,
                messages,
                "Ева Клиентова",
                TimeZoneInfo.Utc));
        Assert.Equal(2, target.Count);
        Assert.Same(first, target[0]);
        Assert.Same(second, target[1]);
    }

    [Fact]
    public void AdminSupportMessageSync_Prefix_AppendsNewItemsWithProvidedNameAndZone()
    {
        var target = new ObservableCollection<AdminSupportMessageItem>();
        var first = Message(SupportMessageSender.Operator, Author());
        var second = Message(
            SupportMessageSender.Operator,
            Author(),
            id: OtherMessageId,
            body: "Ответ",
            createdAt: LastMessageAt.AddMinutes(5));

        Assert.True(
            AdminSupportMessageSync.Sync(
                target,
                new[] { first },
                "Ева Клиентова",
                TimeZoneInfo.Utc));

        var existing = target[0];

        Assert.True(
            AdminSupportMessageSync.Sync(
                target,
                new[] { first, second },
                "Ева Клиентова",
                Moscow));

        Assert.Equal(2, target.Count);
        Assert.Same(existing, target[0]);
        Assert.Equal("10 дек. 10:05", target[0].TimeText);
        Assert.Equal("10 дек. 13:10", target[1].TimeText);
        Assert.Equal("Оператор: Админ Поддержки", target[1].AuthorLabel);
    }

    [Fact]
    public void AdminSupportMessageSync_ChangedBody_ResetsCollection()
    {
        var target = new ObservableCollection<AdminSupportMessageItem>();
        var first = Message();
        var second = Message(id: OtherMessageId, body: "Первый текст");
        var changed = second with { Body = "Исправленный текст" };

        Assert.True(
            AdminSupportMessageSync.Sync(
                target,
                new[] { first, second },
                "Ева Клиентова",
                TimeZoneInfo.Utc));

        var before = target[1];

        Assert.True(
            AdminSupportMessageSync.Sync(
                target,
                new[] { first, changed },
                "Ева Клиентова",
                TimeZoneInfo.Utc));

        Assert.Equal(2, target.Count);
        Assert.NotSame(before, target[1]);
        Assert.Equal("Исправленный текст", target[1].Body);
    }

    [Fact]
    public void AdminSupportMessageSync_AuthorChange_ResetsAndUpdatesLabel()
    {
        var target = new ObservableCollection<AdminSupportMessageItem>();
        var original = Message(SupportMessageSender.Operator, Author());
        var renamed = original with { Author = Author(fullName: "Другой Админ") };

        Assert.True(
            AdminSupportMessageSync.Sync(
                target,
                new[] { original },
                "Ева Клиентова",
                TimeZoneInfo.Utc));

        var before = target[0];

        Assert.True(
            AdminSupportMessageSync.Sync(
                target,
                new[] { renamed },
                "Ева Клиентова",
                TimeZoneInfo.Utc));

        Assert.NotSame(before, target[0]);
        Assert.Equal("Оператор: Другой Админ", target[0].AuthorLabel);
    }

    [Fact]
    public void AdminSupportMessageSync_CustomerNameChange_ResetsAndUpdatesLabel()
    {
        var target = new ObservableCollection<AdminSupportMessageItem>();
        var message = Message();

        Assert.True(
            AdminSupportMessageSync.Sync(
                target,
                new[] { message },
                "Ева Клиентова",
                TimeZoneInfo.Utc));

        var before = target[0];

        Assert.True(
            AdminSupportMessageSync.Sync(
                target,
                new[] { message },
                "Другая Клиентка",
                TimeZoneInfo.Utc));

        Assert.NotSame(before, target[0]);
        Assert.Equal("Клиент: Другая Клиентка", target[0].AuthorLabel);
    }

    [Fact]
    public void AdminSupportBookingItem_UsesSalonZoneAndMapsFields()
    {
        var item = new AdminSupportBookingItem(Booking(), TimeZoneInfo.Utc);

        Assert.Equal(BookingId, item.Id);
        Assert.Equal("Стрижка", item.ServiceName);
        Assert.Equal("Игорь Мастер · Салон на Тверской", item.MetaText);
        Assert.Equal("12 дек. 12:00", item.TimeText);
        Assert.Equal("Подтверждена", item.StatusText);
    }

    [Theory]
    [InlineData("Unknown/Zone")]
    [InlineData("")]
    public void AdminSupportBookingItem_UnresolvedSalonZone_UsesFallbackZone(
        string salonTimeZoneId)
    {
        var fallback = TimeZoneInfo.CreateCustomTimeZone(
            "Test+3",
            TimeSpan.FromHours(3),
            "Test+3",
            "Test+3");
        var item = new AdminSupportBookingItem(
            Booking(salonTimeZoneId),
            fallback);

        Assert.Equal("12 дек. 12:00", item.TimeText);
    }

    [Fact]
    public void AdminSupportBookingItem_UnresolvedSalonZoneWithoutFallback_UsesUtc()
    {
        var item = new AdminSupportBookingItem(Booking("Unknown/Zone"));

        Assert.Equal("12 дек. 09:00", item.TimeText);
    }

    [Fact]
    public void AdminSupportBookingItem_Matches_ComparesAllFields()
    {
        var booking = Booking();
        var item = new AdminSupportBookingItem(booking, TimeZoneInfo.Utc);

        Assert.True(item.Matches(booking));
        Assert.False(item.Matches(booking with { Id = Guid.NewGuid() }));
        Assert.False(item.Matches(booking with { StartAt = booking.StartAt.AddMinutes(1) }));
        Assert.False(item.Matches(booking with { Status = BookingStatus.Cancelled }));
        Assert.False(item.Matches(booking with { ServiceName = "Борода" }));
        Assert.False(item.Matches(booking with { BarberName = "Другой Мастер" }));
        Assert.False(item.Matches(booking with { SalonName = "Другой Салон" }));
        Assert.False(item.Matches(booking with { SalonTimeZoneId = "UTC" }));
    }

    /// <summary>
    /// Строка очереди с клиентом Евой и заданными полями.
    /// </summary>
    /// <param name="status">Статус обращения.</param>
    /// <param name="hasUnread">Есть ли непрочитанные сообщения клиента.</param>
    /// <param name="preview">Превью последнего сообщения.</param>
    /// <param name="lastMessageAt">Время последнего сообщения; по умолчанию трое суток назад.</param>
    /// <param name="customer">Клиент обращения; по умолчанию Ева.</param>
    /// <returns>Краткий ответ API.</returns>
    private static AdminSupportRequestSummaryResponse Summary(
        SupportRequestStatus status,
        bool hasUnread = true,
        string preview = "Не могу отменить запись",
        DateTimeOffset? lastMessageAt = null,
        AdminSupportCustomerResponse? customer = null) => new(
        RequestId,
        SupportTopic.Payment,
        status,
        Now.AddDays(-5),
        lastMessageAt ?? Now.AddDays(-3),
        hasUnread,
        preview,
        SupportMessageSender.Customer,
        customer ?? Customer());

    private static AdminSupportCustomerResponse Customer() => new(
        CustomerId,
        "eva@example.com",
        "Ева Клиентова",
        UserRole.Customer);

    /// <summary>
    /// Сообщение с заданными полями; по умолчанию — сообщение клиента без автора-аккаунта.
    /// </summary>
    /// <param name="sender">Кто написал.</param>
    /// <param name="author">Аккаунт автора; <c>null</c> — аккаунт удалён.</param>
    /// <param name="id">Идентификатор сообщения.</param>
    /// <param name="body">Текст сообщения.</param>
    /// <param name="createdAt">Момент создания.</param>
    /// <returns>Сообщение админского контракта.</returns>
    private static AdminSupportMessageResponse Message(
        SupportMessageSender sender = SupportMessageSender.Customer,
        AdminSupportMessageAuthorResponse? author = null,
        Guid? id = null,
        string body = "Не могу отменить запись",
        DateTimeOffset? createdAt = null) => new(
        id ?? MessageId,
        sender,
        body,
        createdAt ?? LastMessageAt,
        author);

    private static AdminSupportMessageAuthorResponse Author(
        string fullName = "Админ Поддержки",
        string email = "admin@example.com") => new(
        AuthorId,
        email,
        fullName,
        UserRole.Admin);

    private static AdminSupportRecentBookingResponse Booking(string salonTimeZoneId = "Europe/Moscow") =>
        new(
            BookingId,
            new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero),
            BookingStatus.Confirmed,
            "Стрижка",
            "Игорь Мастер",
            "Салон на Тверской",
            salonTimeZoneId);
}
