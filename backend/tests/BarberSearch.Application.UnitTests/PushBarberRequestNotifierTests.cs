using BarberSearch.Application.Push;
using BarberSearch.Application.Push.BarberRequest;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Domain.BarberRequests;
using BarberSearch.Domain.Push;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Постановка в очередь уведомления о решении по заявке на мастера: гейт канала, отображение
/// статуса в вид, предмет строки и дедупликация по паре <c>(barber_request_id, kind)</c>.
/// </summary>
/// <remarks>
/// Уведомитель не читает ни пользователя, ни каталог: получатель и предмет уже есть в заявке,
/// поэтому тест проверяет только строку очереди. Тексты проверяет <c>PushMessageTests</c>.
/// </remarks>
public class PushBarberRequestNotifierTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Notify_WhenDisabled_DoesNothing()
    {
        var context = CreateContext(enabled: false);
        var request = CreateDecidedRequest(approved: true);

        var result = await context.Notifier.NotifyDecisionAsync(
            request,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, context.Notifications.AddCalls);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Notify_WhenApproved_EnqueuesTheApprovedRequestSubject()
    {
        var context = CreateContext();
        var request = CreateDecidedRequest(approved: true);

        var result = await context.Notifier.NotifyDecisionAsync(
            request,
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(PushNotificationKind.BarberRequestApproved, notification.Kind);
        Assert.Equal(request.UserId, notification.UserId);
        Assert.Equal(request.Id, notification.BarberRequestId);
        Assert.Null(notification.BookingId);
        Assert.Null(notification.StartAt);
        Assert.Null(notification.SalonName);
        Assert.Null(notification.BarberName);
        Assert.Null(notification.ServiceName);
        Assert.Null(notification.CustomerName);
        Assert.Equal(PushDelivery.Pending, notification.Delivery);
        Assert.Equal(1, context.Notifications.AddCalls);
    }

    [Fact]
    public async Task Notify_WhenRejected_EnqueuesTheRejectedRequestSubject()
    {
        var context = CreateContext();
        var request = CreateDecidedRequest(approved: false);

        var result = await context.Notifier.NotifyDecisionAsync(
            request,
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(PushNotificationKind.BarberRequestRejected, notification.Kind);
        Assert.Equal(request.Id, notification.BarberRequestId);
        Assert.Null(notification.BookingId);
        Assert.Null(notification.StartAt);
    }

    [Fact]
    public async Task Notify_WhenTheSameDecisionAlreadyExists_DoesNotAddASecondRow()
    {
        var context = CreateContext();
        var request = CreateDecidedRequest(approved: true);

        var first = await context.Notifier.NotifyDecisionAsync(
            request,
            CancellationToken.None);
        var second = await context.Notifier.NotifyDecisionAsync(
            request,
            CancellationToken.None);

        // Уникальный индекс (barber_request_id, kind) и ON CONFLICT DO NOTHING: повтор
        // того же решения — успешный no-op, а не дубль.
        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(2, context.Notifications.AddCalls);
        Assert.Single(context.Notifications.Items);
    }

    [Fact]
    public async Task Notify_ForAnotherRequest_EnqueuesASeparateRow()
    {
        var context = CreateContext();
        var first = CreateDecidedRequest(approved: true);
        var second = CreateDecidedRequest(approved: true);

        await context.Notifier.NotifyDecisionAsync(first, CancellationToken.None);
        await context.Notifier.NotifyDecisionAsync(second, CancellationToken.None);

        // Ключ — пара (заявка, вид), а не вид: решения по разным заявкам не схлопываются.
        Assert.Equal(2, context.Notifications.Items.Count);
    }

    [Fact]
    public async Task Notify_WhenRepositoryFails_ReturnsFailureAndWritesNothing()
    {
        var context = CreateContext();
        context.Notifications.OnAdd = _ => new Failure(
            Error.Failure("internal.database", "The push notification could not be saved."));

        var result = await context.Notifier.NotifyDecisionAsync(
            CreateDecidedRequest(approved: false),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("internal.database", result.Error.Errors[0].Code);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Notify_WhenTheRequestIsStillPending_ThrowsInsteadOfGuessingAKind()
    {
        var context = CreateContext();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            context.Notifier.NotifyDecisionAsync(
                CreatePendingRequest(),
                CancellationToken.None));

        Assert.Empty(context.Notifications.Items);
    }

    private static BarberRequest CreatePendingRequest()
        => BarberRequest.Create(
            Guid.CreateVersion7(),
            "Алексей Смирнов",
            7,
            "Москва",
            "Стригу с 2015 года.",
            hasSalon: false,
            Now.AddDays(-1),
            "9991234567").Value;

    private static BarberRequest CreateDecidedRequest(bool approved)
    {
        var request = CreatePendingRequest();
        var adminId = Guid.CreateVersion7();

        var decided = approved
            ? request.Approve(adminId, Now.AddHours(-1))
            : request.Reject(adminId, "Мало подтверждённого опыта", Now.AddHours(-1));

        Assert.True(decided.IsSuccess);

        return request;
    }

    private static Context CreateContext(bool enabled = true)
    {
        var notifications = new FakePushNotificationRepository();
        var notifier = new BarberRequestPushNotifier(
            notifications,
            new PushOptions { Enabled = enabled });

        return new Context(notifier, notifications);
    }

    private sealed record Context(
        BarberRequestPushNotifier Notifier,
        FakePushNotificationRepository Notifications);
}
