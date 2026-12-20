using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки текстов админской очереди обращений: фильтры, клиент, автор сообщения,
/// контекст клиента и шаблоны ответа.
/// </summary>
/// <remarks>
/// Строки повторяют веб (<c>frontend/src/lib/admin-support.ts</c> и компоненты
/// <c>frontend/src/components/admin/support-*.tsx</c>). Ветка «Обновлено» показывает момент в
/// поясе устройства, поэтому её моменты строятся с <see cref="DateTimeKind.Local"/>: ожидание
/// не зависит от пояса машины, как в <see cref="AdminTextTests"/>.
/// </remarks>
public sealed class AdminSupportTextTests
{
    private static readonly Guid RequestId = Guid.Parse("9e400000-0000-4000-8000-0000000000a1");
    private static readonly Guid CustomerId = Guid.Parse("9e400000-0000-4000-8000-0000000000a3");
    private static readonly Guid AuthorId = Guid.Parse("9e400000-0000-4000-8000-0000000000a4");
    private static readonly Guid MessageId = Guid.Parse("9e400000-0000-4000-8000-0000000000b1");
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(AdminSupportFilter.Awaiting, "Ждут ответа")]
    [InlineData(AdminSupportFilter.Waiting, "Ждёт клиента")]
    [InlineData(AdminSupportFilter.Closed, "Закрыто")]
    [InlineData(AdminSupportFilter.All, "Все")]
    public void FilterLabel_EveryValue_ShowsWebCaption(
        AdminSupportFilter filter,
        string expected) =>
        Assert.Equal(expected, AdminSupportText.FilterLabel(filter));

    [Theory]
    [InlineData("Ева Клиентова", "eva@example.com", "Ева Клиентова")]
    [InlineData("  Ева Клиентова  ", "eva@example.com", "Ева Клиентова")]
    [InlineData("", " eva@example.com ", "eva@example.com")]
    [InlineData("   ", "eva@example.com", "eva@example.com")]
    [InlineData(null, "eva@example.com", "eva@example.com")]
    [InlineData("   ", "   ", "")]
    [InlineData(null, null, "")]
    public void CustomerName_UsesTrimmedNameOrEmail(
        string? fullName,
        string? email,
        string expected) =>
        Assert.Equal(expected, AdminSupportText.CustomerName(fullName, email));

    [Theory]
    [InlineData("Ева Клиентова", "eva@example.com", "ЕК")]
    [InlineData("  Ева  ", "eva@example.com", "Е")]
    [InlineData("", "eva@example.com", "E")]
    [InlineData("   ", "   ", "?")]
    public void CustomerInitials_UsesCustomerName(
        string? fullName,
        string? email,
        string expected) =>
        Assert.Equal(expected, AdminSupportText.CustomerInitials(fullName, email));

    [Theory]
    [InlineData(SupportMessageSender.Customer, "Клиент")]
    [InlineData(SupportMessageSender.Operator, "Оператор")]
    public void SenderLabel_KnownValue_ShowsRussianCaption(
        SupportMessageSender sender,
        string expected) =>
        Assert.Equal(expected, AdminSupportText.SenderLabel(sender));

    [Fact]
    public void SenderLabel_UnknownValue_ShowsValueAsIs() =>
        Assert.Equal("42", AdminSupportText.SenderLabel((SupportMessageSender)42));

    [Theory]
    [InlineData(SupportMessageSender.Customer, "Клиент: ")]
    [InlineData(SupportMessageSender.Operator, "Оператор: ")]
    public void PreviewPrefix_BySender_ShowsAuthorAndColon(
        SupportMessageSender sender,
        string expected) =>
        Assert.Equal(expected, AdminSupportText.PreviewPrefix(sender));

    [Fact]
    public void TimeLabel_AwaitingSupport_ShowsWaitingSinceLastMessage()
    {
        var summary = Summary(SupportRequestStatus.AwaitingSupport, Now.AddDays(-3));

        Assert.Equal("ждёт 3 дня", AdminSupportText.TimeLabel(summary, Now));
    }

    [Theory]
    [InlineData(SupportRequestStatus.AwaitingCustomer)]
    [InlineData(SupportRequestStatus.Closed)]
    public void TimeLabel_NotAwaitingSupport_ShowsUpdatedMomentInDeviceZone(
        SupportRequestStatus status)
    {
        var lastMessageAt = new DateTimeOffset(
            new DateTime(2026, 12, 10, 10, 5, 0, DateTimeKind.Local));
        var summary = Summary(status, lastMessageAt);

        Assert.Equal(
            "Обновлено 10 дек. 10:05",
            AdminSupportText.TimeLabel(summary, Now));
    }

    [Fact]
    public void MessageAuthorLabel_Customer_UsesCustomerName()
    {
        var message = Message(SupportMessageSender.Customer, author: null);

        Assert.Equal(
            "Клиент: Ева Клиентова",
            AdminSupportText.MessageAuthorLabel(message, "Ева Клиентова"));
    }

    [Fact]
    public void MessageAuthorLabel_Operator_UsesTrimmedAuthorFullName()
    {
        var message = Message(
            SupportMessageSender.Operator,
            new AdminSupportMessageAuthorResponse(
                AuthorId,
                "admin@example.com",
                "  Админ Поддержки  ",
                UserRole.Admin));

        Assert.Equal(
            "Оператор: Админ Поддержки",
            AdminSupportText.MessageAuthorLabel(message, "Ева Клиентова"));
    }

    [Fact]
    public void MessageAuthorLabel_DeletedOperator_ShowsPlainOperator()
    {
        var message = Message(SupportMessageSender.Operator, author: null);

        Assert.Equal(
            "Оператор",
            AdminSupportText.MessageAuthorLabel(message, "Ева Клиентова"));
    }

    [Fact]
    public void MessageAuthorLabel_BlankFullName_UsesAuthorEmail()
    {
        var message = Message(
            SupportMessageSender.Operator,
            new AdminSupportMessageAuthorResponse(
                AuthorId,
                "admin@example.com",
                "   ",
                UserRole.Admin));

        Assert.Equal(
            "Оператор: admin@example.com",
            AdminSupportText.MessageAuthorLabel(message, "Ева Клиентова"));
    }

    [Fact]
    public void MessageAuthorLabel_BlankFullNameAndEmail_ShowsPlainOperator()
    {
        var message = Message(
            SupportMessageSender.Operator,
            new AdminSupportMessageAuthorResponse(
                AuthorId,
                "   ",
                "   ",
                UserRole.Admin));

        Assert.Equal(
            "Оператор",
            AdminSupportText.MessageAuthorLabel(message, "Ева Клиентова"));
    }

    [Theory]
    [InlineData("Игорь Мастер", "Салон на Тверской", "Игорь Мастер · Салон на Тверской")]
    [InlineData("  Игорь Мастер  ", "  Салон на Тверской  ", "Игорь Мастер · Салон на Тверской")]
    [InlineData("Игорь Мастер", null, "Игорь Мастер · ")]
    [InlineData(null, null, " · ")]
    public void BookingMeta_TrimsNamesAndKeepsPattern(
        string? barberName,
        string? salonName,
        string expected) =>
        Assert.Equal(expected, AdminSupportText.BookingMeta(barberName, salonName));

    [Theory]
    [InlineData(true, "Да")]
    [InlineData(false, "Нет")]
    public void EmailVerifiedText_FollowsFlag(bool verified, string expected) =>
        Assert.Equal(expected, AdminSupportText.EmailVerifiedText(verified));

    [Theory]
    [InlineData(true, "Активен")]
    [InlineData(false, "Заблокирован")]
    public void AccessText_FollowsFlag(bool isActive, string expected) =>
        Assert.Equal(expected, AdminSupportText.AccessText(isActive));

    [Theory]
    [InlineData(UserRole.Customer, "Клиент")]
    [InlineData(UserRole.Barber, "Мастер")]
    [InlineData(UserRole.Admin, "Администратор")]
    public void RoleText_MatchesAccountText(UserRole role, string expected) =>
        Assert.Equal(expected, AdminSupportText.RoleText(role));

    [Fact]
    public void ReplyTemplates_ThreeWebTemplatesInOrder()
    {
        var templates = AdminSupportText.ReplyTemplates();

        Assert.Equal(3, templates.Count);
        Assert.Equal("greeting", templates[0].Id);
        Assert.Equal("Приветствие", templates[0].Label);
        Assert.Equal(
            "Здравствуйте! Уточните, пожалуйста, детали вопроса — проверим и вернёмся с ответом.",
            templates[0].Text);
        Assert.Equal("checking", templates[1].Id);
        Assert.Equal("Проверяю", templates[1].Label);
        Assert.Equal(
            "Проверяю информацию по вашему вопросу. Вернусь с ответом в этом чате.",
            templates[1].Text);
        Assert.Equal("closing", templates[2].Id);
        Assert.Equal("Закрытие", templates[2].Label);
        Assert.Equal(
            "Вопрос решён. Закрываю обращение — если что-то останется, напишите новое.",
            templates[2].Text);
    }

    /// <summary>
    /// Строка очереди с клиентом Евой и заданным статусом.
    /// </summary>
    /// <param name="status">Статус обращения.</param>
    /// <param name="lastMessageAt">Время последнего сообщения; по умолчанию трое суток назад.</param>
    /// <returns>Краткий ответ API.</returns>
    private static AdminSupportRequestSummaryResponse Summary(
        SupportRequestStatus status,
        DateTimeOffset lastMessageAt) => new(
        RequestId,
        SupportTopic.Payment,
        status,
        Now.AddDays(-5),
        lastMessageAt,
        HasUnread: true,
        LastMessagePreview: "Не могу отменить запись",
        LastMessageSender: SupportMessageSender.Customer,
        Customer: new AdminSupportCustomerResponse(
            CustomerId,
            "eva@example.com",
            "Ева Клиентова",
            UserRole.Customer));

    /// <summary>
    /// Сообщение с заданным автором-отправителем и автором-аккаунтом.
    /// </summary>
    /// <param name="sender">Кто написал.</param>
    /// <param name="author">Аккаунт автора; <c>null</c> — аккаунт удалён.</param>
    /// <returns>Сообщение админского контракта.</returns>
    private static AdminSupportMessageResponse Message(
        SupportMessageSender sender,
        AdminSupportMessageAuthorResponse? author) =>
        new(MessageId, sender, "Текст сообщения", Now, author);
}
