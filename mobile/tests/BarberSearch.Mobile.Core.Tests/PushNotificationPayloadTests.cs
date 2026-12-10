using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Push;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки разбора data-payload'а push-сообщений: тип сообщения и цель перехода.
/// </summary>
/// <remarks>
/// Разбор чистый (без MAUI и Shell), поэтому проверяется обычным словарём: ровно те extras,
/// которые кладёт сервер и которые читает <c>MainActivity</c>.
/// </remarks>
public sealed class PushNotificationPayloadTests
{
    private static readonly Guid BookingId = Guid.Parse("9e100000-0000-4000-8000-0000000000b1");

    [Fact]
    public void TryParse_ReminderExtras_OpensBookingsTab()
    {
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = PushNotificationPayload.ReminderType,
            ["bookingId"] = BookingId.ToString("D"),
        };

        var parsed = PushNotificationPayload.TryParse(extras, out var payload);

        Assert.True(parsed);
        Assert.NotNull(payload);
        Assert.Equal(PushNotificationPayload.ReminderType, payload.Type);
        Assert.Equal(BookingId, payload.BookingId);
        Assert.Equal("//bookings", payload.Route);
    }

    [Fact]
    public void TryParse_ReminderWithoutBookingId_StillOpensBookingsTab()
    {
        // Deep link на запись не делается: GET api/bookings/{id} не существует, а список
        // «Записи» и так содержит нужную строку.
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = PushNotificationPayload.ReminderType,
        };

        var parsed = PushNotificationPayload.TryParse(extras, out var payload);

        Assert.True(parsed);
        Assert.Null(payload!.BookingId);
        Assert.Equal("//bookings", payload.Route);
    }

    [Fact]
    public void TryParse_BookingCreatedExtras_OpensBookingsTab()
    {
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = PushNotificationPayload.BookingCreatedType,
            ["bookingId"] = BookingId.ToString("D"),
        };

        var parsed = PushNotificationPayload.TryParse(extras, out var payload);

        Assert.True(parsed);
        Assert.NotNull(payload);
        Assert.Equal(PushNotificationPayload.BookingCreatedType, payload.Type);
        Assert.Equal(BookingId, payload.BookingId);
        Assert.Equal("//bookings", payload.Route);
    }

    [Fact]
    public void TryParse_BookingCreatedWithoutBookingId_StillOpensBookingsTab()
    {
        // Событие создания приходит и без bookingId: и «вы записались», и «вас записали»
        // открывают список «Записи», а не карточку записи.
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = PushNotificationPayload.BookingCreatedType,
        };

        var parsed = PushNotificationPayload.TryParse(extras, out var payload);

        Assert.True(parsed);
        Assert.Null(payload!.BookingId);
        Assert.Equal("//bookings", payload.Route);
    }

    [Fact]
    public void TryParse_BookingConfirmedExtras_OpensBookingsTab()
    {
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = PushNotificationPayload.BookingConfirmedType,
            ["bookingId"] = BookingId.ToString("D"),
        };

        var parsed = PushNotificationPayload.TryParse(extras, out var payload);

        Assert.True(parsed);
        Assert.NotNull(payload);
        Assert.Equal(PushNotificationPayload.BookingConfirmedType, payload.Type);
        Assert.Equal(BookingId, payload.BookingId);
        Assert.Equal("//bookings", payload.Route);
    }

    [Fact]
    public void TryParse_BookingCancelledExtras_OpensBookingsTab()
    {
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = PushNotificationPayload.BookingCancelledType,
            ["bookingId"] = BookingId.ToString("D"),
        };

        var parsed = PushNotificationPayload.TryParse(extras, out var payload);

        Assert.True(parsed);
        Assert.NotNull(payload);
        Assert.Equal(PushNotificationPayload.BookingCancelledType, payload.Type);
        Assert.Equal(BookingId, payload.BookingId);
        Assert.Equal("//bookings", payload.Route);
    }

    [Fact]
    public void TryParse_BookingRescheduledExtras_OpensBookingsTab()
    {
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = PushNotificationPayload.BookingRescheduledType,
            ["bookingId"] = BookingId.ToString("D"),
        };

        var parsed = PushNotificationPayload.TryParse(extras, out var payload);

        Assert.True(parsed);
        Assert.NotNull(payload);
        Assert.Equal(PushNotificationPayload.BookingRescheduledType, payload.Type);
        Assert.Equal(BookingId, payload.BookingId);
        Assert.Equal("//bookings", payload.Route);
    }

    [Fact]
    public void Payload_CustomerCancelled_RoutesToBookings()
    {
        // Отмена клиентом с веба: приложение получает push, потому что само действие
        // происходило не в нём.
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = PushNotificationPayload.BookingCancelledByCustomerType,
            ["bookingId"] = BookingId.ToString("D"),
        };

        var parsed = PushNotificationPayload.TryParse(extras, out var payload);

        Assert.True(parsed);
        Assert.NotNull(payload);
        Assert.Equal(PushNotificationPayload.BookingCancelledByCustomerType, payload.Type);
        Assert.Equal(BookingId, payload.BookingId);
        Assert.Equal("//bookings", payload.Route);
    }

    [Fact]
    public void Payload_CustomerRescheduled_RoutesToBookings()
    {
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = PushNotificationPayload.BookingRescheduledByCustomerType,
            ["bookingId"] = BookingId.ToString("D"),
        };

        var parsed = PushNotificationPayload.TryParse(extras, out var payload);

        Assert.True(parsed);
        Assert.NotNull(payload);
        Assert.Equal(PushNotificationPayload.BookingRescheduledByCustomerType, payload.Type);
        Assert.Equal(BookingId, payload.BookingId);
        Assert.Equal("//bookings", payload.Route);
    }

    [Fact]
    public void TryParse_BarberBookingCreatedExtras_OpensCabinet()
    {
        // Новая запись клиента: событие адресовано мастеру, поэтому ведёт в кабинет,
        // чей раздел по умолчанию — записи клиентов.
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = PushNotificationPayload.BarberBookingCreatedType,
            ["bookingId"] = BookingId.ToString("D"),
        };

        var parsed = PushNotificationPayload.TryParse(extras, out var payload);

        Assert.True(parsed);
        Assert.NotNull(payload);
        Assert.Equal(PushNotificationPayload.BarberBookingCreatedType, payload.Type);
        Assert.Equal(BookingId, payload.BookingId);
        Assert.Equal(BarberCabinetRoutes.Cabinet, payload.Route);
    }

    [Fact]
    public void TryParse_BarberBookingCancelledExtras_OpensCabinet()
    {
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = PushNotificationPayload.BarberBookingCancelledType,
            ["bookingId"] = BookingId.ToString("D"),
        };

        var parsed = PushNotificationPayload.TryParse(extras, out var payload);

        Assert.True(parsed);
        Assert.NotNull(payload);
        Assert.Equal(PushNotificationPayload.BarberBookingCancelledType, payload.Type);
        Assert.Equal(BookingId, payload.BookingId);
        Assert.Equal(BarberCabinetRoutes.Cabinet, payload.Route);
    }

    [Fact]
    public void TryParse_BarberRequestApprovedExtras_OpensProfileTab()
    {
        // Решение по заявке приходит type-only: заявка — не запись, bookingId у неё нет.
        // После одобрения клиент становится мастером и входит заново, поэтому цель —
        // вкладка «Профиль», где живёт кабинет.
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = PushNotificationPayload.BarberRequestApprovedType,
        };

        var parsed = PushNotificationPayload.TryParse(extras, out var payload);

        Assert.True(parsed);
        Assert.NotNull(payload);
        Assert.Equal(PushNotificationPayload.BarberRequestApprovedType, payload.Type);
        Assert.Null(payload.BookingId);
        Assert.Equal("//profile", payload.Route);
    }

    [Fact]
    public void TryParse_BarberRequestRejectedExtras_OpensBarberRequestPage()
    {
        // Отказ тоже type-only: причина видна в самой заявке, а не в карточке записи.
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = PushNotificationPayload.BarberRequestRejectedType,
        };

        var parsed = PushNotificationPayload.TryParse(extras, out var payload);

        Assert.True(parsed);
        Assert.NotNull(payload);
        Assert.Equal(PushNotificationPayload.BarberRequestRejectedType, payload.Type);
        Assert.Null(payload.BookingId);
        Assert.Equal("barber-request", payload.Route);
    }

    [Theory]
    [InlineData(PushNotificationPayload.BarberRequestApprovedType, "//profile")]
    [InlineData(PushNotificationPayload.BarberRequestRejectedType, "barber-request")]
    public void Route_BarberRequestDecisionType_OpensItsOwnRoute(string type, string route)
    {
        // Тип задаёт цель сам: bookingId у решений нет и не появится.
        Assert.Equal(route, new PushNotificationPayload(type, null).Route);
    }

    [Fact]
    public void BarberRequestRoutes_MatchShellRoutes()
    {
        // Core не может читать константу страницы заявки, поэтому строка задана здесь
        // и должна совпадать с BarberRequestPage.Route и вкладкой «Профиль».
        Assert.Equal("barber-request", BarberRequestRoutes.Request);
        Assert.Equal("//profile", BarberRequestRoutes.Profile);
    }

    [Fact]
    public void TryParse_UnknownBarberRequestType_HasNoTarget()
    {
        // Соседний тип из будущего среза не должен открывать заявку только по префиксу.
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = "barberRequest.pending",
        };

        Assert.False(PushNotificationPayload.TryParse(extras, out var payload));
        Assert.Null(payload);
    }

    [Fact]
    public void Route_EveryCustomerType_OpensBookingsTab()
    {
        // Два новых события мастера не должны перетянуть на себя маршрут клиентских
        // уведомлений: все семь по-прежнему открывают «Записи».
        string[] customerTypes =
        [
            PushNotificationPayload.ReminderType,
            PushNotificationPayload.BookingCreatedType,
            PushNotificationPayload.BookingConfirmedType,
            PushNotificationPayload.BookingCancelledType,
            PushNotificationPayload.BookingRescheduledType,
            PushNotificationPayload.BookingCancelledByCustomerType,
            PushNotificationPayload.BookingRescheduledByCustomerType,
        ];

        Assert.All(customerTypes, type =>
            Assert.Equal(
                PushNotificationPayload.BookingsRoute,
                new PushNotificationPayload(type, null).Route));
    }

    [Fact]
    public void TryParse_InvalidBookingId_LeavesBookingIdEmpty()
    {
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = PushNotificationPayload.ReminderType,
            ["bookingId"] = "not-a-guid",
        };

        var parsed = PushNotificationPayload.TryParse(extras, out var payload);

        Assert.True(parsed);
        Assert.Null(payload!.BookingId);
    }

    [Fact]
    public void TryParse_UnknownType_HasNoTarget()
    {
        // Тип из будущего среза: приложение не должно открывать вкладку, которую это
        // уведомление не имело в виду.
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = "booking.something",
            ["bookingId"] = BookingId.ToString("D"),
        };

        Assert.False(PushNotificationPayload.TryParse(extras, out var payload));
        Assert.Null(payload);
    }

    [Fact]
    public void TryParse_MissingType_HasNoTarget()
    {
        var extras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["bookingId"] = BookingId.ToString("D"),
        };

        Assert.False(PushNotificationPayload.TryParse(extras, out var payload));
        Assert.Null(payload);
    }

    [Fact]
    public void TryParse_NullExtras_HasNoTarget()
    {
        Assert.False(PushNotificationPayload.TryParse(null, out var payload));
        Assert.Null(payload);
    }
}
