using System.Net;
using System.Text;
using BarberSearch.Mobile.Core.Api;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Разбор <c>ProblemDetails</c>: расширение <c>attemptsLeft</c> из ответа проверки кода.
/// </summary>
/// <remarks>
/// Счётчик попыток — серверный, поэтому клиент обязан читать расширение, а не считать сам.
/// Отсутствие расширения — не ноль, а «попытка не считалась»: так выглядит ответ
/// «привязки нет», и экран не должен показывать остаток.
/// </remarks>
public sealed class BarberSearchApiExceptionTests
{
    [Fact]
    public async Task FromResponseAsync_AttemptsLeftExtension_ReadsCount()
    {
        const string problemJson = """
            {
              "status": 400,
              "detail": "Incorrect code.",
              "errorCodes": ["quickSignIn.invalid"],
              "attemptsLeft": 2
            }
            """;

        var exception = await ParseAsync(HttpStatusCode.BadRequest, problemJson);

        Assert.Equal(2, exception.AttemptsLeft);
        Assert.Contains("quickSignIn.invalid", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task FromResponseAsync_NoAttemptsLeft_LeavesNull()
    {
        const string problemJson = """
            {
              "status": 400,
              "detail": "Incorrect code.",
              "errorCodes": ["quickSignIn.invalid"]
            }
            """;

        var exception = await ParseAsync(HttpStatusCode.BadRequest, problemJson);

        Assert.Null(exception.AttemptsLeft);
    }

    private static async Task<BarberSearchApiException> ParseAsync(
        HttpStatusCode statusCode,
        string problemJson)
    {
        using var response = new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(problemJson, Encoding.UTF8, "application/problem+json"),
        };

        return await BarberSearchApiException.FromResponseAsync(
            response,
            CancellationToken.None);
    }
}
