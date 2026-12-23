using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Тексты статуса <c>Conflict</c> и объяснений конфликта: каталог, перевод и неизменность
/// прежних текстов этапа 2.
/// </summary>
public sealed class OutboxConflictTextTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private const string ReviewText = "Отзыв изменился на сервере, пока приложение было без сети.";
    private const string ProfileText = "Профиль изменился на сервере, пока приложение было без сети.";
    private const string BookingText = "Запись изменилась на сервере, пока приложение было без сети.";
    private const string GenericText = "Есть изменения, которые требуют решения.";

    [Theory]
    [InlineData(Locale.Ru, "Нужно решить")]
    [InlineData(Locale.En, "Needs a decision")]
    public void Status_Conflict_ReturnsDecisionText(Locale locale, string expected)
    {
        using var _ = UseLocale(locale);

        Assert.Equal(expected, OutboxText.Status(OutboxOperationStatus.Conflict));
    }

    [Theory]
    [InlineData(OutboxOperationKind.ReviewUpdate, "review.update.concurrencyConflict", ReviewText)]
    [InlineData(OutboxOperationKind.ReviewDelete, "review.delete.concurrencyConflict", ReviewText)]
    [InlineData(OutboxOperationKind.ProfileUpdate, "user.update.concurrencyConflict", ProfileText)]
    [InlineData(OutboxOperationKind.BookingCancel, "booking.cancel.invalidStatus", BookingText)]
    [InlineData(OutboxOperationKind.BookingCancel, "booking.update.concurrencyConflict", BookingText)]
    [InlineData(OutboxOperationKind.ReviewUpdate, "some.unknown.code", GenericText)]
    [InlineData(OutboxOperationKind.ProfileUpdate, "some.unknown.code", GenericText)]
    public void DescribeConflict_KnownCode_RussianTextByResource(
        OutboxOperationKind kind,
        string code,
        string expected)
    {
        using var _ = UseLocale(Locale.Ru);

        var operation = ConflictOperation(kind, code);

        Assert.Equal(expected, OutboxText.DescribeConflict(operation));
    }

    [Fact]
    public void DescribeConflict_NoCode_FallsBackByKind()
    {
        using var _ = UseLocale(Locale.Ru);

        var operation = Operation(OutboxOperationKind.ProfileUpdate, code: null);

        Assert.Equal(ProfileText, OutboxText.DescribeConflict(operation));
    }

    [Fact]
    public void DescribeConflict_UnknownKind_ReturnsGenericText()
    {
        using var _ = UseLocale(Locale.Ru);

        var operation = ConflictOperation(OutboxOperationKind.FavoriteSet, "some.unknown.code");

        Assert.Equal(GenericText, OutboxText.DescribeConflict(operation));
    }

    [Theory]
    [InlineData(OutboxOperationKind.ReviewUpdate, "review.update.concurrencyConflict", "The review changed on the server while the app was offline.")]
    [InlineData(OutboxOperationKind.ProfileUpdate, "user.update.concurrencyConflict", "The profile changed on the server while the app was offline.")]
    [InlineData(OutboxOperationKind.BookingCancel, "booking.cancel.invalidStatus", "The booking changed on the server while the app was offline.")]
    [InlineData(OutboxOperationKind.ReviewUpdate, "some.unknown.code", "There are changes that need a decision.")]
    public void DescribeConflict_English_Translates(
        OutboxOperationKind kind,
        string code,
        string expected)
    {
        using var _ = UseLocale(Locale.En);

        var operation = ConflictOperation(kind, code);

        Assert.Equal(expected, OutboxText.DescribeConflict(operation));
    }

    [Fact]
    public void DescribeFailure_ConflictOperation_StillUsesPreviousFailureRules()
    {
        using var _ = UseLocale(Locale.Ru);

        var operation = Operation(
            OutboxOperationKind.ReviewUpdate,
            "review.update.concurrencyConflict",
            OutboxOperationStatus.Conflict);

        Assert.Equal(
            "Отзыв изменился в другой вкладке — обновите список.",
            OutboxText.DescribeFailure(operation));
    }

    [Theory]
    [InlineData("Нужно решить", "Needs a decision")]
    [InlineData("Есть изменения, которые требуют решения ({0})", "There are changes that need your decision ({0})")]
    [InlineData("Что сохранить?", "What should be kept?")]
    [InlineData("На сервере", "On the server")]
    [InlineData("Ваш вариант", "Your version")]
    [InlineData("Оставить серверное", "Keep the server version")]
    [InlineData("Повторить моё", "Retry mine")]
    [InlineData("Решить", "Resolve")]
    [InlineData("Удалить всё равно", "Delete anyway")]
    [InlineData("Нет изменений, требующих решения.", "No changes need a decision.")]
    [InlineData("Есть изменения, которые требуют решения.", "There are changes that need a decision.")]
    [InlineData("Сервер изменил эти данные, пока приложение было без сети.", "The server changed this data while the app was offline.")]
    [InlineData("Оставить серверное?", "Keep the server version?")]
    [InlineData("Ваши изменения будут удалены.", "Your changes will be discarded.")]
    [InlineData("Повторить ваши изменения поверх серверных?", "Retry your changes over the server version?")]
    [InlineData("Изменение не отправлено из-за конфликта.", "The change was not sent because of a conflict.")]
    public void NewConflictStrings_English_UseCatalog(string source, string expected)
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(expected, Loc.T(source));
    }

    [Theory]
    [InlineData("Ожидает отправки", "Waiting to send")]
    [InlineData("Отправляется…", "Sending…")]
    [InlineData("Не отправлено", "Not sent")]
    public void ExistingStatusTexts_English_RemainUnchanged(string source, string expected)
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(expected, Loc.T(source));
    }

    private static OutboxOperation ConflictOperation(OutboxOperationKind kind, string code) =>
        Operation(kind, code, OutboxOperationStatus.Conflict);

    private static OutboxOperation Operation(
        OutboxOperationKind kind,
        string? code,
        OutboxOperationStatus status = OutboxOperationStatus.Conflict) =>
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
            409,
            code,
            code is null ? [] : [code],
            code is null
                ? null
                : new OutboxConflict(code, "reviews", Guid.NewGuid(), Now, false, "{}"));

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
