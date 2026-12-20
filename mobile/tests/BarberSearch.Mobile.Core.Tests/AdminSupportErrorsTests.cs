using System.Net;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки разбора отказов админской очереди обращений: тексты списка, карточки и действия,
/// перечитывание после действия и безопасность повтора ответа.
/// </summary>
/// <remarks>
/// Строки повторяют веб (<c>frontend/src/lib/admin-support.ts</c>): английский <c>detail</c>
/// сервера не показывается, а фолбэк приходит уже переведённым и возвращается как есть.
/// </remarks>
public sealed class AdminSupportErrorsTests
{
    private const string Fallback = "Не удалось выполнить действие.";
    private const string Network = "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string SessionExpired = "Сеанс истёк. Войдите заново.";
    private const string Forbidden = "Раздел доступен только администратору";
    private const string TooManyRequests = "Слишком много запросов. Подождите минуту и повторите.";
    private const string ListStale = "Список устарел. Обновите и начните с первой страницы.";
    private const string NotFound = "Обращение не найдено.";
    private const string Closed = "Обращение закрыто. Обновите карточку.";
    private const string AlreadyActive = "У клиента уже есть активное обращение.";
    private const string Changed = "Обращение уже изменилось. Обновите карточку.";
    private const string MessageEmpty = "Введите сообщение.";
    private const string MessageTooLong = "Слишком длинное сообщение: максимум 2000 символов.";
    private const string ClientMessageIdInvalid = "Не удалось отправить сообщение. Попробуйте ещё раз.";

    [Theory]
    [InlineData("http")]
    [InlineData("timeout")]
    [InlineData("canceled")]
    public void ReadList_TransportKind_ReturnsNetworkText(string transport)
    {
        Assert.Equal(
            Network,
            AdminSupportErrors.ReadList(
                TransportException(transport),
                ApiFailureKind.Transport,
                Fallback));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "", SessionExpired)]
    [InlineData(HttpStatusCode.Forbidden, "", Forbidden)]
    [InlineData(HttpStatusCode.BadRequest, "auth.forbidden", Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests, "", TooManyRequests)]
    [InlineData(HttpStatusCode.BadRequest, "support.cursor.invalid", ListStale)]
    [InlineData(HttpStatusCode.InternalServerError, "", Fallback)]
    [InlineData(HttpStatusCode.BadRequest, "support.request.closed", Fallback)]
    public void ReadList_ApiError_SelectsText(HttpStatusCode statusCode, string code, string expected)
    {
        Assert.Equal(
            expected,
            AdminSupportErrors.ReadList(ApiError(statusCode, code), ApiFailureKind.Terminal, Fallback));
    }

    [Fact]
    public void ReadList_NonApiException_ReturnsFallbackUnchanged()
    {
        Assert.Equal(
            Fallback,
            AdminSupportErrors.ReadList(
                new InvalidOperationException("boom"),
                ApiFailureKind.Terminal,
                Fallback));
    }

    [Fact]
    public void ReadList_TransportExceptionWithTerminalKind_ReturnsFallback()
    {
        // Решает вид сбоя, а не тип исключения: не транспорт — значит фолбэк раздела.
        Assert.Equal(
            Fallback,
            AdminSupportErrors.ReadList(
                new HttpRequestException("down"),
                ApiFailureKind.Terminal,
                Fallback));
    }

    [Theory]
    [InlineData("http")]
    [InlineData("timeout")]
    [InlineData("canceled")]
    public void ReadDetail_TransportKind_ReturnsNetworkText(string transport)
    {
        Assert.Equal(
            Network,
            AdminSupportErrors.ReadDetail(
                TransportException(transport),
                ApiFailureKind.Transport,
                Fallback));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "", SessionExpired)]
    [InlineData(HttpStatusCode.Forbidden, "", Forbidden)]
    [InlineData(HttpStatusCode.BadRequest, "auth.forbidden", Forbidden)]
    [InlineData(HttpStatusCode.NotFound, "", NotFound)]
    [InlineData(HttpStatusCode.BadRequest, "support.request.notFound", NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests, "", TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError, "", Fallback)]
    [InlineData(HttpStatusCode.BadRequest, "support.message.empty", Fallback)]
    public void ReadDetail_ApiError_SelectsText(HttpStatusCode statusCode, string code, string expected)
    {
        Assert.Equal(
            expected,
            AdminSupportErrors.ReadDetail(ApiError(statusCode, code), ApiFailureKind.Terminal, Fallback));
    }

    [Fact]
    public void ReadDetail_NonApiException_ReturnsFallbackUnchanged()
    {
        Assert.Equal(
            Fallback,
            AdminSupportErrors.ReadDetail(
                new InvalidOperationException("boom"),
                ApiFailureKind.Terminal,
                Fallback));
    }

    [Theory]
    [InlineData("http")]
    [InlineData("timeout")]
    [InlineData("canceled")]
    public void Action_TransportFailure_ReturnsNetworkText(string transport)
    {
        Assert.Equal(
            Network,
            AdminSupportErrors.Action(TransportException(transport), Fallback));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "", SessionExpired)]
    [InlineData(HttpStatusCode.Forbidden, "", Forbidden)]
    [InlineData(HttpStatusCode.BadRequest, "auth.forbidden", Forbidden)]
    [InlineData(HttpStatusCode.NotFound, "", NotFound)]
    [InlineData(HttpStatusCode.BadRequest, "support.request.notFound", NotFound)]
    [InlineData(HttpStatusCode.Conflict, "support.request.closed", Closed)]
    [InlineData(HttpStatusCode.Conflict, "support.request.alreadyActive", AlreadyActive)]
    [InlineData(HttpStatusCode.Conflict, "support.request.invalidStatus", Changed)]
    [InlineData(HttpStatusCode.Conflict, "support.request.conflict", Changed)]
    [InlineData(HttpStatusCode.BadRequest, "support.message.empty", MessageEmpty)]
    [InlineData(HttpStatusCode.BadRequest, "support.message.tooLong", MessageTooLong)]
    [InlineData(
        HttpStatusCode.BadRequest,
        "support.message.clientMessageId.invalid",
        ClientMessageIdInvalid)]
    [InlineData(HttpStatusCode.TooManyRequests, "", TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError, "", Fallback)]
    [InlineData(HttpStatusCode.BadRequest, "support.cursor.invalid", Fallback)]
    public void Action_ApiError_SelectsText(HttpStatusCode statusCode, string code, string expected)
    {
        Assert.Equal(expected, AdminSupportErrors.Action(ApiError(statusCode, code), Fallback));
    }

    [Fact]
    public void Action_NonApiException_ReturnsFallbackUnchanged()
    {
        Assert.Equal(
            Fallback,
            AdminSupportErrors.Action(new InvalidOperationException("boom"), Fallback));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "")]
    [InlineData(HttpStatusCode.Conflict, "")]
    [InlineData(HttpStatusCode.BadRequest, "support.request.notFound")]
    [InlineData(HttpStatusCode.BadRequest, "support.request.closed")]
    [InlineData(HttpStatusCode.BadRequest, "support.request.invalidStatus")]
    [InlineData(HttpStatusCode.BadRequest, "support.request.conflict")]
    public void ShouldReloadAfterAction_StaleState_ReturnsTrue(
        HttpStatusCode statusCode,
        string code)
    {
        Assert.True(AdminSupportErrors.ShouldReloadAfterAction(ApiError(statusCode, code)));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "")]
    [InlineData(HttpStatusCode.Unauthorized, "")]
    [InlineData(HttpStatusCode.Forbidden, "")]
    [InlineData(HttpStatusCode.TooManyRequests, "")]
    [InlineData(HttpStatusCode.InternalServerError, "")]
    [InlineData(HttpStatusCode.BadRequest, "support.request.alreadyActive")]
    [InlineData(HttpStatusCode.BadRequest, "support.message.empty")]
    [InlineData(HttpStatusCode.BadRequest, "support.cursor.invalid")]
    public void ShouldReloadAfterAction_OtherApiError_ReturnsFalse(
        HttpStatusCode statusCode,
        string code)
    {
        Assert.False(AdminSupportErrors.ShouldReloadAfterAction(ApiError(statusCode, code)));
    }

    [Theory]
    [InlineData("http")]
    [InlineData("timeout")]
    [InlineData("canceled")]
    public void ShouldReloadAfterAction_TransportException_ReturnsFalse(string transport)
    {
        Assert.False(AdminSupportErrors.ShouldReloadAfterAction(TransportException(transport)));
    }

    [Fact]
    public void ShouldReloadAfterAction_NonApiException_ReturnsFalse()
    {
        Assert.False(
            AdminSupportErrors.ShouldReloadAfterAction(new InvalidOperationException("boom")));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    public void CanRetryReply_ApiClientError_ReturnsFalse(HttpStatusCode statusCode)
    {
        Assert.False(AdminSupportErrors.CanRetryReply(ApiError(statusCode)));
    }

    [Fact]
    public void CanRetryReply_NoHttpStatus_ReturnsTrue()
    {
        Assert.True(AdminSupportErrors.CanRetryReply(ApiError((HttpStatusCode)0)));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public void CanRetryReply_RetryableStatus_ReturnsTrue(HttpStatusCode statusCode)
    {
        Assert.True(AdminSupportErrors.CanRetryReply(ApiError(statusCode)));
    }

    [Theory]
    [InlineData("http")]
    [InlineData("timeout")]
    [InlineData("canceled")]
    public void CanRetryReply_TransportException_ReturnsTrue(string transport)
    {
        Assert.True(AdminSupportErrors.CanRetryReply(TransportException(transport)));
    }

    [Fact]
    public void CanRetryReply_NonApiException_ReturnsTrue()
    {
        Assert.True(AdminSupportErrors.CanRetryReply(new InvalidOperationException("boom")));
    }

    /// <summary>
    /// Транспортное исключение по виду сбоя: сеть, таймаут или отмена клиента.
    /// </summary>
    /// <param name="transport">Вид транспорта: <c>http</c>, <c>timeout</c> или <c>canceled</c>.</param>
    private static Exception TransportException(string transport) => transport switch
    {
        "http" => new HttpRequestException("down"),
        "timeout" => new TimeoutException(),
        _ => new TaskCanceledException("timeout"),
    };

    /// <summary>
    /// Доменная ошибка API с кодом — так её строит настоящий клиент из ProblemDetails.
    /// </summary>
    /// <param name="statusCode">Код ответа.</param>
    /// <param name="code">Доменный код либо пустая строка, когда кода нет.</param>
    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string code = "") =>
        code.Length == 0
            ? BarberCabinetApiError.Create(statusCode)
            : BarberCabinetApiError.Create(statusCode, code);
}
