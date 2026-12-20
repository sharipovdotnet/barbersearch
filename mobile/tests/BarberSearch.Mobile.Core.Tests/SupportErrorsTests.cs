using System.Net;
using BarberSearch.Mobile.Core.Api.Support;
using BarberSearch.Mobile.Core.Localization;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки разбора отказов поддержки: флаги экрана, тексты и признак повтора.
/// </summary>
/// <remarks>
/// Строки повторяют веб (<c>frontend/src/lib/support.ts</c>): английский <c>detail</c> сервера
/// не показывается, а <c>403</c> остаётся общей ошибкой и не раскрывает владельца обращения.
/// </remarks>
public sealed class SupportErrorsTests
{
    private const string Fallback = "Не удалось отправить сообщение.";

    [Fact]
    public void Describe_Unauthorized_RequiresSignInWithoutRetry()
    {
        var failure = Describe(HttpStatusCode.Unauthorized);

        Assert.Equal(SupportFailureKind.RequiresSignIn, failure.Kind);
        Assert.Equal("Сессия истекла — войдите снова.", failure.Message);
        Assert.True(failure.RequiresSignIn);
        Assert.False(failure.IsNotFound);
        Assert.False(failure.AlreadyActive);
        Assert.False(failure.IsClosed);
        Assert.False(failure.CanRetry);
    }

    [Fact]
    public void Describe_NotFound_WithAndWithoutCode_IsNotFoundWithoutRetry()
    {
        foreach (var failure in new[]
        {
            Describe(HttpStatusCode.NotFound),
            Describe(HttpStatusCode.NotFound, "support.request.notFound"),
        })
        {
            Assert.Equal(SupportFailureKind.NotFound, failure.Kind);
            Assert.Equal("Обращение не найдено.", failure.Message);
            Assert.True(failure.IsNotFound);
            Assert.False(failure.CanRetry);
        }
    }

    [Fact]
    public void Describe_AlreadyActive_FlagsExistingConversationWithoutRetry()
    {
        var failure = Describe(HttpStatusCode.Conflict, "support.request.alreadyActive");

        Assert.Equal(SupportFailureKind.AlreadyActive, failure.Kind);
        Assert.Equal("У вас уже есть активное обращение. Открываем его.", failure.Message);
        Assert.True(failure.AlreadyActive);
        Assert.False(failure.IsClosed);
        Assert.False(failure.IsNotFound);
        Assert.False(failure.CanRetry);
    }

    [Fact]
    public void Describe_Closed_FlagsClosedConversationWithoutRetry()
    {
        var failure = Describe(HttpStatusCode.Conflict, "support.request.closed");

        Assert.Equal(SupportFailureKind.Closed, failure.Kind);
        Assert.Equal("Обращение закрыто. Начните новое, чтобы написать снова.", failure.Message);
        Assert.True(failure.IsClosed);
        Assert.False(failure.AlreadyActive);
        Assert.False(failure.CanRetry);
    }

    [Fact]
    public void Describe_InvalidStatus_AsksToRefreshWithoutRetry()
    {
        var failure = Describe(HttpStatusCode.Conflict, "support.request.invalidStatus");

        Assert.Equal(SupportFailureKind.InvalidStatus, failure.Kind);
        Assert.Equal("Обращение уже изменилось. Обновите переписку.", failure.Message);
        Assert.False(failure.CanRetry);
    }

    [Fact]
    public void Describe_Conflict_AsksToRefreshWithoutRetry()
    {
        // Оптимистическая блокировка: строку изменил параллельный запрос, повтор не поможет.
        var failure = Describe(HttpStatusCode.Conflict, "support.request.conflict");

        Assert.Equal(SupportFailureKind.Conflict, failure.Kind);
        Assert.Equal("Обращение уже изменилось. Обновите переписку.", failure.Message);
        Assert.False(failure.CanRetry);
    }

    [Theory]
    [InlineData("support.topic.invalid", SupportFailureKind.TopicInvalid, "Выберите тему обращения.")]
    [InlineData("support.message.empty", SupportFailureKind.MessageEmpty, "Введите сообщение.")]
    [InlineData(
        "support.message.tooLong",
        SupportFailureKind.MessageTooLong,
        "Слишком длинное сообщение: максимум 2000 символов.")]
    [InlineData(
        "support.message.clientMessageId.invalid",
        SupportFailureKind.ClientMessageIdInvalid,
        "Не удалось отправить сообщение. Попробуйте ещё раз.")]
    public void Describe_ValidationCode_ExplainsCauseAndAllowsRetry(
        string code,
        SupportFailureKind kind,
        string message)
    {
        var failure = Describe(HttpStatusCode.BadRequest, code);

        Assert.Equal(kind, failure.Kind);
        Assert.Equal(message, failure.Message);
        Assert.True(failure.CanRetry);
    }

    [Fact]
    public void Describe_TooManyRequests_AllowsRetry()
    {
        var failure = Describe(HttpStatusCode.TooManyRequests);

        Assert.Equal(SupportFailureKind.RateLimited, failure.Kind);
        Assert.Equal("Слишком много запросов. Подождите минуту и повторите.", failure.Message);
        Assert.True(failure.CanRetry);
    }

    [Theory]
    [InlineData("http")]
    [InlineData("timeout")]
    [InlineData("taskCanceled")]
    public void Describe_TransportFailure_ShowsNetworkAndAllowsRetry(string kind)
    {
        Exception exception = kind switch
        {
            "http" => new HttpRequestException("down"),
            "timeout" => new TimeoutException(),
            _ => new TaskCanceledException("timeout"),
        };

        var failure = SupportErrors.Describe(exception, Fallback);

        Assert.Equal(SupportFailureKind.Network, failure.Kind);
        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            failure.Message);
        Assert.True(failure.CanRetry);
    }

    [Fact]
    public void Describe_Forbidden_IsGenericAndDoesNotRevealServerDetail()
    {
        // 403 не должен подсказывать, существует ли обращение и кому оно принадлежит.
        var failure = Describe(HttpStatusCode.Forbidden);

        Assert.Equal(SupportFailureKind.Generic, failure.Kind);
        Assert.Equal(Fallback, failure.Message);
        Assert.True(failure.CanRetry);
        Assert.False(failure.RequiresSignIn);
        Assert.False(failure.IsNotFound);
        Assert.DoesNotContain("Request failed", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_UnknownException_IsGenericFallbackWithRetry()
    {
        var failure = SupportErrors.Describe(new InvalidOperationException("boom"), Fallback);

        Assert.Equal(SupportFailureKind.Generic, failure.Kind);
        Assert.Equal(Fallback, failure.Message);
        Assert.True(failure.CanRetry);
    }

    [Fact]
    public void Describe_EnglishLocale_TranslatesFixedMessageAndFallback()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(
            "Too many requests. Wait a minute and try again.",
            Describe(HttpStatusCode.TooManyRequests).Message);
        Assert.Equal(
            "Could not send the message.",
            SupportErrors.Describe(new InvalidOperationException("boom"), Fallback).Message);
    }

    private static SupportFailure Describe(HttpStatusCode statusCode, params string[] codes) =>
        SupportErrors.Describe(BarberCabinetApiError.Create(statusCode, codes), Fallback);

    /// <summary>
    /// Включает язык на время теста и возвращает прежний: <see cref="Loc"/> — модульный.
    /// </summary>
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
    /// Возвращает прежний модульный перевод после теста.
    /// </summary>
    private sealed class RestoreLocale(ILocalization previous) : IDisposable
    {
        public void Dispose() => Loc.Current = previous;
    }
}
