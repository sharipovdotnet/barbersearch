using System.Net;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки текстов раздела «Мои салоны»: правка адреса и контактов и разбор ответов записи.
/// </summary>
/// <remarks>
/// <para>
/// Строки сверяются дословно с таблицей локализации и вебом
/// (<c>frontend/src/lib/salon-form.ts</c>): <c>403</c> на правке — «нет доступа к салону»,
/// а не «к профилю», и запасная строка говорит о сохранении данных, а не о создании салона.
/// </para>
/// <para>
/// Исключения строятся напрямую, без сети: разбор зависит только от статуса и кодов,
/// поэтому проверяется без <see cref="HttpMessageHandler"/>.
/// </para>
/// </remarks>
public sealed class BarberSalonTextTests
{
    [Fact]
    public void EditTexts_RepeatWebWording()
    {
        Assert.Equal("Заполните город и адрес.", BarberSalonText.EditLocationRequired);
        Assert.Equal("Данные салона сохранены.", BarberSalonText.EditSaved);
        Assert.Equal(
            "Не удалось сохранить данные салона. Попробуйте ещё раз.",
            BarberSalonText.EditFailed);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "Сессия истекла — войдите снова.")]
    [InlineData(HttpStatusCode.Forbidden, "Нет доступа к салону.")]
    [InlineData(HttpStatusCode.NotFound, "Салон больше не доступен.")]
    [InlineData(
        HttpStatusCode.TooManyRequests,
        "Слишком много запросов. Подождите минуту и повторите.")]
    [InlineData(
        HttpStatusCode.InternalServerError,
        "Не удалось сохранить данные салона. Попробуйте ещё раз.")]
    [InlineData(
        HttpStatusCode.BadRequest,
        "Не удалось сохранить данные салона. Попробуйте ещё раз.")]
    public void EditError_KnownStatusCode_ShowsReason(
        HttpStatusCode statusCode,
        string expected)
    {
        var exception = BarberCabinetApiError.Create(statusCode, "salon.websiteUrl");

        Assert.Equal(expected, BarberSalonText.EditError(exception));
    }

    [Fact]
    public void EditError_TransportFailure_ShowsConnectionMessage()
    {
        var exception = new HttpRequestException("Connection refused");

        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            BarberSalonText.EditError(exception));
    }

    [Fact]
    public void EditError_CancelledWithoutToken_ShowsConnectionMessage()
    {
        // Таймаут приходит как OperationCanceledException при живом токене: это «нет
        // связи», а отмену страницей ViewModel глушит до вызова этого метода.
        var exception = new OperationCanceledException("timed out");

        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            BarberSalonText.EditError(exception));
    }

    [Fact]
    public void EditError_UnknownException_ShowsSaveFallback()
    {
        Assert.Equal(
            "Не удалось сохранить данные салона. Попробуйте ещё раз.",
            BarberSalonText.EditError(new InvalidOperationException("unexpected")));
    }

    [Fact]
    public void WriteError_Forbidden_KeepsProfileWording()
    {
        // Общий разбор остаётся привязке и смене основного салона: 403 там — чужой профиль.
        var exception = BarberCabinetApiError.Create(HttpStatusCode.Forbidden);

        Assert.Equal(
            "Нет доступа к профилю.",
            BarberSalonText.WriteError(exception, "Не удалось добавить салон."));
    }

    [Theory]
    [InlineData(PlaceKind.Salon, true, "Салон · в каталоге. Тип места задаётся при создании.")]
    [InlineData(PlaceKind.Home, false, "На дому · не в каталоге. Тип места задаётся при создании.")]
    [InlineData(PlaceKind.RentalStudio, true, "Студия · в каталоге. Тип места задаётся при создании.")]
    [InlineData(PlaceKind.Mobile, false, "Выезд · не в каталоге. Тип места задаётся при создании.")]
    public void PlaceKindLine_KindAndListing_UsesWebWording(
        PlaceKind kind,
        bool isListed,
        string expected)
    {
        Assert.Equal(expected, BarberSalonText.PlaceKindLine(kind, isListed));
    }
}
