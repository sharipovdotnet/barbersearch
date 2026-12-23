using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Тексты офлайн-брони: статусы ожидания, причины конфликтов, квитанции и безопасные
/// подписи вместо сырых идентификаторов.
/// </summary>
public sealed class BookingOutboxTextTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Status_PendingCreate_ReturnsAwaitingConfirmation()
    {
        using var _ = UseLocale(Locale.Ru);
        var operation = Operation(OutboxOperationKind.CreateBooking, OutboxOperationStatus.Pending);

        Assert.Equal("Ожидает подтверждения", BookingOutboxText.Status(operation));
        Assert.Equal("Ожидает подтверждения", OutboxText.Status(operation));
    }

    [Fact]
    public void Status_PendingReschedule_ReturnsRescheduleAwaitingConfirmation()
    {
        using var _ = UseLocale(Locale.Ru);
        var operation = Operation(
            OutboxOperationKind.RescheduleBooking,
            OutboxOperationStatus.Pending);

        Assert.Equal("Перенос ожидает подтверждения", BookingOutboxText.Status(operation));
        Assert.Equal("Ожидает подтверждения", OutboxText.Status(operation));
    }

    [Fact]
    public void Status_FailedBooking_ReturnsNotSent()
    {
        using var _ = UseLocale(Locale.Ru);
        var operation = Operation(OutboxOperationKind.CreateBooking, OutboxOperationStatus.Failed);

        Assert.Equal("Не отправлено", BookingOutboxText.Status(operation));
    }

    [Theory]
    [InlineData("booking.add.overlap", "Слот уже занят. Выберите другое время.")]
    [InlineData("booking.create.startAt.notASlot", "Это время больше не доступно. Выберите другое.")]
    [InlineData("booking.create.startAt.outsideSchedule", "Это время больше не доступно. Выберите другое.")]
    [InlineData("booking.create.startAt.inPast", "Это время уже прошло. Выберите другое.")]
    [InlineData("booking.create.startAt.tooFar", "Слишком далеко в будущем.")]
    [InlineData("booking.create.priceChanged", "Цена изменилась. Проверьте новую цену.")]
    [InlineData("booking.reschedule.overlap", "Слот уже занят. Выберите другое время.")]
    [InlineData("booking.reschedule.slot", "Слот уже занят. Выберите другое время.")]
    [InlineData("booking.reschedule.status", "Запись больше нельзя перенести.")]
    [InlineData("booking.update.overlap", "Слот уже занят. Выберите другое время.")]
    [InlineData("booking.update.concurrencyConflict", "Запись изменилась на сервере, пока приложение было без сети.")]
    [InlineData("booking.reschedule.startAt.inPast", "Это время уже прошло. Выберите другое.")]
    [InlineData("booking.reschedule.startAt.tooFar", "Слишком далеко в будущем.")]
    public void DescribeConflict_BookingCode_ReturnsHumanReason(string code, string expected)
    {
        using var _ = UseLocale(Locale.Ru);
        var kind = code.Contains("reschedule", StringComparison.Ordinal)
            || code.StartsWith("booking.update", StringComparison.Ordinal)
                ? OutboxOperationKind.RescheduleBooking
                : OutboxOperationKind.CreateBooking;
        var operation = Operation(
            kind,
            OutboxOperationStatus.Conflict,
            code,
            new OutboxConflict(code, "bookings", Guid.NewGuid(), null, false, null));

        Assert.Equal(expected, BookingOutboxText.DescribeConflict(operation));
        Assert.Equal(expected, OutboxText.DescribeConflict(operation));
    }

    [Theory]
    [InlineData(OutboxOperationKind.CreateBooking, "booking.create.idempotencyKeyConflict", "Не удалось создать запись.")]
    [InlineData(OutboxOperationKind.CreateBooking, "booking.create.idempotencyKey.tooLong", "Не удалось создать запись.")]
    [InlineData(OutboxOperationKind.RescheduleBooking, "booking.reschedule.idempotencyConflict", "Не удалось перенести запись.")]
    [InlineData(OutboxOperationKind.RescheduleBooking, "booking.reschedule.idempotencyKey", "Не удалось перенести запись.")]
    public void DescribeFailure_IdempotencyCode_ReturnsBookingFallback(
        OutboxOperationKind kind,
        string code,
        string expected)
    {
        using var _ = UseLocale(Locale.Ru);
        var operation = Operation(kind, OutboxOperationStatus.Failed, code);

        Assert.Equal(expected, BookingOutboxText.DescribeFailure(operation));
    }

    [Theory]
    [InlineData(OutboxOperationKind.CreateBooking, "Не удалось создать запись.")]
    [InlineData(OutboxOperationKind.RescheduleBooking, "Не удалось перенести запись.")]
    public void DescribeFailure_UnknownBookingCode_ReturnsKindFallback(
        OutboxOperationKind kind,
        string expected)
    {
        using var _ = UseLocale(Locale.Ru);
        var operation = Operation(kind, OutboxOperationStatus.Failed, "some.unknown.code");

        Assert.Equal(expected, BookingOutboxText.DescribeFailure(operation));
    }

    [Fact]
    public void Names_OldPayloadWithoutNames_FallBackWithoutGuids()
    {
        using var _ = UseLocale(Locale.Ru);
        var requestId = Guid.NewGuid();
        var payload = new CreateBookingPayload(
            requestId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            Guid.NewGuid(),
            new DateOnly(2026, 12, 20),
            Now,
            null,
            null);

        Assert.Equal("Услуга", BookingOutboxText.ServiceName(payload));
        Assert.Equal("Салон", BookingOutboxText.SalonName(payload));
        Assert.Equal("Мастер", BookingOutboxText.BarberName(payload));
        Assert.DoesNotContain(requestId.ToString(), BookingOutboxText.ServiceName(payload), StringComparison.Ordinal);
        Assert.Equal("Услуга", BookingOutboxText.ServiceName(null));
    }

    [Fact]
    public void Names_PresentValues_AreTrimmedAndShown()
    {
        using var _ = UseLocale(Locale.Ru);
        var payload = new CreateBookingPayload(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            Guid.NewGuid(),
            new DateOnly(2026, 12, 20),
            Now,
            null,
            null,
            BarberName: "  Мастер  ",
            ServiceName: " Стрижка ",
            SalonName: " Салон ");

        Assert.Equal("Мастер", BookingOutboxText.BarberName(payload));
        Assert.Equal("Стрижка", BookingOutboxText.ServiceName(payload));
        Assert.Equal("Салон", BookingOutboxText.SalonName(payload));
    }

    [Fact]
    public void ReceiptText_BookingKinds_ReturnsConfirmationTexts()
    {
        using var _ = UseLocale(Locale.Ru);
        var created = new OutboxReceipt(
            Guid.NewGuid(),
            OutboxOperationKind.CreateBooking,
            "booking-draft:1",
            Guid.NewGuid(),
            Now,
            null);
        var rescheduled = created with { Kind = OutboxOperationKind.RescheduleBooking };

        Assert.Equal("Запись подтверждена.", BookingOutboxText.ReceiptText(created));
        Assert.Equal("Время записи перенесено.", BookingOutboxText.ReceiptText(rescheduled));
    }

    [Theory]
    [InlineData("Ожидает подтверждения", "Awaiting confirmation")]
    [InlineData("Запись ожидает подтверждения", "The booking is awaiting confirmation")]
    [InlineData("Перенос ожидает подтверждения", "The reschedule is awaiting confirmation")]
    [InlineData("Слот уже занят. Выберите другое время.", "This time is already taken. Choose another time.")]
    [InlineData("Цена изменилась. Проверьте новую цену.", "The price has changed. Check the new price.")]
    [InlineData("Не удалось создать запись.", "The booking could not be created.")]
    [InlineData("Запись больше нельзя перенести.", "The booking can no longer be rescheduled.")]
    public void NewBookingTexts_English_UseCatalog(string source, string expected)
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(expected, Loc.T(source));
    }

    private static OutboxOperation Operation(
        OutboxOperationKind kind,
        OutboxOperationStatus status,
        string? code = null,
        OutboxConflict? conflict = null) =>
        new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            kind,
            "entity",
            "{}",
            "key",
            status,
            1,
            Now,
            Now,
            null,
            code is null ? null : 409,
            code,
            code is null ? [] : [code],
            conflict);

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
