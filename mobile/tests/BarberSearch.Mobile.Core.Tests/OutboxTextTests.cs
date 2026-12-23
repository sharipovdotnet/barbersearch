using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Тексты статусов и причин отказа outbox: существующие строки каталога, перевод и
/// отсутствие английского <c>detail</c>.
/// </summary>
public sealed class OutboxTextTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(OutboxOperationStatus.Pending, "Ожидает отправки")]
    [InlineData(OutboxOperationStatus.InFlight, "Отправляется…")]
    [InlineData(OutboxOperationStatus.Failed, "Не отправлено")]
    [InlineData(OutboxOperationStatus.Conflict, "Нужно решить")]
    public void Status_Russian_ReturnsSharedStatusText(OutboxOperationStatus status, string expected)
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal(expected, OutboxText.Status(status));
    }

    [Theory]
    [InlineData(OutboxOperationStatus.Pending, "Waiting to send")]
    [InlineData(OutboxOperationStatus.InFlight, "Sending…")]
    [InlineData(OutboxOperationStatus.Failed, "Not sent")]
    [InlineData(OutboxOperationStatus.Conflict, "Needs a decision")]
    public void Status_English_TranslatesStatus(OutboxOperationStatus status, string expected)
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(expected, OutboxText.Status(status));
    }

    [Theory]
    [InlineData(OutboxOperationKind.FavoriteSet, "user.addFavorite.barberProfileNotFound", "Мастер больше недоступен.")]
    [InlineData(OutboxOperationKind.FavoriteSet, "user.addFavorite.self", "Свой профиль нельзя добавить в избранное.")]
    [InlineData(OutboxOperationKind.BookingCancel, "booking.cancel.invalidStatus", "Запись уже нельзя отменить.")]
    [InlineData(OutboxOperationKind.BookingCancel, "booking.notFound", "Запись не найдена.")]
    [InlineData(OutboxOperationKind.ReviewCreate, "review.add.uniqueViolation", "По этой записи уже есть отзыв — второй оставить нельзя.")]
    [InlineData(OutboxOperationKind.ReviewCreate, "review.create.bookingNotCompleted", "Отзыв можно оставить только после завершённого визита.")]
    [InlineData(OutboxOperationKind.ReviewCreate, "auth.forbidden", "Оставить отзыв может только клиент этой записи.")]
    [InlineData(OutboxOperationKind.ReviewUpdate, "review.update.concurrencyConflict", "Отзыв изменился в другой вкладке — обновите список.")]
    [InlineData(OutboxOperationKind.ReviewDelete, "review.notFound", "Отзыв больше не существует.")]
    [InlineData(OutboxOperationKind.SupportMessageSend, "support.request.closed", "Обращение закрыто. Начните новое, чтобы написать снова.")]
    [InlineData(OutboxOperationKind.SupportMessageSend, "support.request.notFound", "Обращение не найдено.")]
    [InlineData(OutboxOperationKind.SupportRequestCreate, "support.request.alreadyActive", "У вас уже есть активное обращение.")]
    [InlineData(OutboxOperationKind.CreateBooking, "booking.create.idempotencyKeyConflict", "Не удалось создать запись.")]
    [InlineData(OutboxOperationKind.RescheduleBooking, "booking.reschedule.idempotencyConflict", "Не удалось перенести запись.")]
    public void DescribeFailure_KnownCode_MapsToExistingRussianText(
        OutboxOperationKind kind,
        string code,
        string expected)
    {
        using var _ = UseLocale(Locale.Ru);

        var operation = Operation(kind, code, [code], httpStatus: 409);

        Assert.Equal(expected, OutboxText.DescribeFailure(operation));
    }

    [Fact]
    public void DescribeFailure_FirstCodeFromList_IsUsed()
    {
        using var _ = UseLocale(Locale.Ru);

        var operation = Operation(
            OutboxOperationKind.ReviewUpdate,
            "auth.forbidden",
            ["review.update.concurrencyConflict", "auth.forbidden"],
            httpStatus: 409);

        Assert.Equal(
            "Отзыв изменился в другой вкладке — обновите список.",
            OutboxText.DescribeFailure(operation));
    }

    [Theory]
    [InlineData(OutboxOperationKind.FavoriteSet, "Не удалось изменить избранное.")]
    [InlineData(OutboxOperationKind.BookingCancel, "Не удалось отменить запись.")]
    [InlineData(OutboxOperationKind.ReviewCreate, "Не удалось сохранить отзыв.")]
    [InlineData(OutboxOperationKind.ReviewUpdate, "Не удалось сохранить отзыв.")]
    [InlineData(OutboxOperationKind.ReviewDelete, "Не удалось удалить отзыв.")]
    [InlineData(OutboxOperationKind.SupportMessageSend, "Не удалось отправить сообщение.")]
    [InlineData(OutboxOperationKind.SupportRequestCreate, "Не удалось отправить обращение.")]
    [InlineData(OutboxOperationKind.ProfileUpdate, "Не удалось сохранить профиль.")]
    [InlineData(OutboxOperationKind.CreateBooking, "Не удалось создать запись.")]
    [InlineData(OutboxOperationKind.RescheduleBooking, "Не удалось перенести запись.")]
    public void DescribeFailure_UnknownCode_FallsBackByOperationKind(
        OutboxOperationKind kind,
        string expected)
    {
        using var _ = UseLocale(Locale.Ru);

        var operation = Operation(kind, "some.unknown.code", ["some.unknown.code"], httpStatus: 400);

        Assert.Equal(expected, OutboxText.DescribeFailure(operation));
    }

    [Fact]
    public void DescribeFailure_Transport_ReturnsRetryText()
    {
        using var _ = UseLocale(Locale.Ru);

        var operation = Operation(OutboxOperationKind.FavoriteSet, "transport", ["transport"]);

        Assert.Equal("Изменение не отправлено. Повторите попытку.", OutboxText.DescribeFailure(operation));
    }

    [Fact]
    public void DescribeFailure_EnglishDetail_IsNeverShown()
    {
        using var _ = UseLocale(Locale.Ru);

        var operation = Operation(
            OutboxOperationKind.ReviewCreate,
            "review.add.uniqueViolation",
            ["review.add.uniqueViolation"],
            httpStatus: 409);

        var text = OutboxText.DescribeFailure(operation);

        Assert.DoesNotContain("already exists", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("По этой записи уже есть отзыв — второй оставить нельзя.", text);
    }

    [Theory]
    [InlineData("Ожидает отправки", "Waiting to send")]
    [InlineData("Отправляется…", "Sending…")]
    [InlineData("Не отправлено", "Not sent")]
    [InlineData("Не отправлено — повторить", "Not sent — retry")]
    [InlineData("Изменение не отправлено. Повторите попытку.", "The change was not sent. Try again.")]
    [InlineData("Запись уже нельзя отменить.", "This booking can no longer be cancelled.")]
    [InlineData("Мастер больше недоступен.", "This barber is no longer available.")]
    [InlineData("Свой профиль нельзя добавить в избранное.", "You cannot add your own profile to favourites.")]
    [InlineData("У вас уже есть активное обращение.", "You already have an active request.")]
    [InlineData("Есть неотправленные изменения ({0}). Если выйти из аккаунта, они будут потеряны.", "There are unsent changes ({0}). If you log out, they will be lost.")]
    [InlineData("Удалить неотправленное изменение?", "Delete the unsent change?")]
    [InlineData("Изменение не отправлено на сервер и будет потеряно.", "The change was not sent to the server and will be lost.")]
    public void SharedTexts_English_UseStageTwoCatalog(string source, string expected)
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(expected, Loc.T(source));
    }

    private static OutboxOperation Operation(
        OutboxOperationKind kind,
        string? code,
        IReadOnlyList<string> codes,
        int? httpStatus = null) =>
        new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            kind,
            "entity",
            "{}",
            "key",
            OutboxOperationStatus.Failed,
            1,
            Now,
            Now,
            null,
            httpStatus,
            code,
            codes);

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
