using System.Net;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки текстов страницы «Мастера салона»: подписи строк и разбор ошибок по коду.
/// </summary>
/// <remarks>
/// Строки сверяются дословно с вебом (<c>frontend/src/lib/salon-barbers.ts</c>,
/// <c>salon-barbers-dialog.tsx</c>): одна копия текста на два клиента. Публичный код важнее
/// статуса, поэтому коды проверяются отдельно от ответов без кода: <c>409</c> без кода
/// значит гонку, а <c>409 salon.barbers.owner</c> — попытку убрать владельца.
/// </remarks>
public sealed class SalonBarberTextTests
{
    /// <summary>
    /// Транспортный сбой: до ответа сервера дело не дошло.
    /// </summary>
    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    [Theory]
    [InlineData(SalonBarberText.DuplicateCode, "Этот мастер уже работает в салоне.")]
    [InlineData(
        SalonBarberText.BarberNotFoundCode,
        "Мастер не найден — возможно, профиль удалён.")]
    [InlineData(
        SalonBarberText.InactiveCode,
        "Профиль мастера выключен: его нельзя прикрепить к салону.")]
    [InlineData(
        SalonBarberText.OwnerCode,
        "Владельца салона нельзя убрать из его салона.")]
    [InlineData(
        SalonBarberText.RemovedCode,
        "Этот мастер уже не работает в салоне.")]
    [InlineData(SalonBarberText.SalonNotFoundCode, "Салон больше не доступен.")]
    [InlineData(SalonBarberText.ForbiddenCode, "Нет доступа к салону.")]
    public void ActionError_KnownCode_ExplainsReasonWithoutStatus(string code, string expected)
    {
        var exception = BarberCabinetApiError.Create(HttpStatusCode.Conflict, code);

        Assert.Equal(
            expected,
            SalonBarberText.ActionError(exception, SalonBarberText.ActionFailed));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "Сессия истекла — войдите снова.")]
    [InlineData(HttpStatusCode.Forbidden, "Нет доступа к салону.")]
    [InlineData(HttpStatusCode.NotFound, "Салон больше не доступен.")]
    [InlineData(
        HttpStatusCode.Conflict,
        "Состав салона изменился. Обновите список и попробуйте снова.")]
    [InlineData(
        HttpStatusCode.TooManyRequests,
        "Слишком много запросов. Подождите минуту и повторите.")]
    public void ActionError_StatusWithoutCode_ExplainsReason(
        HttpStatusCode statusCode,
        string expected)
    {
        var exception = BarberCabinetApiError.Create(statusCode);

        Assert.Equal(
            expected,
            SalonBarberText.ActionError(exception, SalonBarberText.ActionFailed));
    }

    [Fact]
    public void ActionError_UnknownAnswer_ReturnsFallback()
    {
        var exception = BarberCabinetApiError.Create(HttpStatusCode.BadRequest);

        Assert.Equal(
            SalonBarberText.ActionFailed,
            SalonBarberText.ActionError(exception, SalonBarberText.ActionFailed));
    }

    [Fact]
    public void ActionError_Transport_ReturnsNetworkText()
    {
        Assert.Equal(
            NetworkText,
            SalonBarberText.ActionError(
                new HttpRequestException("offline"),
                SalonBarberText.ActionFailed));
    }

    [Fact]
    public void ReadError_Transport_ReturnsNetworkTextEvenWithoutApiException()
    {
        var exception = new OperationCanceledException();

        Assert.Equal(
            NetworkText,
            SalonBarberText.ReadError(
                exception,
                ApiFailureKind.Transport,
                SalonBarberText.LoadFailed));
    }

    [Fact]
    public void ReadError_Forbidden_ReturnsAccessText()
    {
        var exception = BarberCabinetApiError.Create(HttpStatusCode.Forbidden);

        Assert.Equal(
            "Нет доступа к салону.",
            SalonBarberText.ReadError(
                exception,
                ApiFailureKind.Terminal,
                SalonBarberText.LoadFailed));
    }

    [Fact]
    public void ReadError_UnknownFailure_ReturnsFallback()
    {
        var exception = new InvalidOperationException("broken");

        Assert.Equal(
            SalonBarberText.LoadFailed,
            SalonBarberText.ReadError(
                exception,
                ApiFailureKind.Terminal,
                SalonBarberText.LoadFailed));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.Conflict, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    public void IsStale_OnlyMissingAndConflictMeanStaleList(
        HttpStatusCode statusCode,
        bool expected)
    {
        var exception = BarberCabinetApiError.Create(statusCode);

        Assert.Equal(expected, SalonBarberText.IsStale(exception));
    }

    [Fact]
    public void IsStale_TransportIsNotStale()
    {
        Assert.False(SalonBarberText.IsStale(new HttpRequestException("offline")));
    }

    [Fact]
    public void Texts_Russian_UseWebWording()
    {
        Assert.Equal("Мастер прикреплён.", SalonBarberText.Attached);
        Assert.Equal("Мастер откреплён.", SalonBarberText.Detached);
        Assert.Equal("Владелец", SalonBarberText.OwnerBadge);
        Assert.Equal("Выключен", SalonBarberText.Disabled);
        Assert.Equal("Не подтверждён", SalonBarberText.NotVerified);
        Assert.Equal("Введите хотя бы 3 символа.", SalonBarberText.SearchTooShort);
        Assert.Equal("Мастера не найдены.", SalonBarberText.NoCandidates);
        Assert.Equal("Не удалось загрузить мастеров салона.", SalonBarberText.LoadFailed);
        Assert.Equal(
            "Не удалось изменить состав салона. Попробуйте ещё раз.",
            SalonBarberText.ActionFailed);
    }

    [Fact]
    public void Texts_English_UseWebWording()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Owner", SalonBarberText.OwnerBadge);
        Assert.Equal("Disabled", SalonBarberText.Disabled);
        Assert.Equal("Not verified", SalonBarberText.NotVerified);
        Assert.Equal("Barber attached.", SalonBarberText.Attached);
        Assert.Equal("Barber detached.", SalonBarberText.Detached);
        Assert.Equal("Type at least 3 characters.", SalonBarberText.SearchTooShort);
        Assert.Equal("No barbers found.", SalonBarberText.NoCandidates);
        Assert.Equal("Could not load the salon barbers.", SalonBarberText.LoadFailed);
        Assert.Equal(
            "This barber already works in the salon.",
            SalonBarberText.ActionError(
                BarberCabinetApiError.Create(
                    HttpStatusCode.Conflict,
                    SalonBarberText.DuplicateCode),
                SalonBarberText.ActionFailed));
    }

    /// <summary>
    /// Переключает язык интерфейса на время теста и возвращает прежний.
    /// </summary>
    /// <param name="locale">Язык теста.</param>
    /// <returns>Освобождение, возвращающее прежний сервис перевода.</returns>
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
    /// Возвращает прежний сервис перевода после теста.
    /// </summary>
    /// <param name="previous">Прежний сервис.</param>
    private sealed class RestoreLocale(ILocalization previous) : IDisposable
    {
        /// <inheritdoc />
        public void Dispose() => Loc.Current = previous;
    }
}
