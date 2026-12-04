using BarberSearch.Contracts.Common;
using Microsoft.AspNetCore.Mvc;

namespace BarberSearch.Web.Common;

/// <summary>
/// Ответы входа по 4-значному коду, которых нет в общем маппере ошибок.
/// </summary>
/// <remarks>
/// <para>
/// <c>400 quickSignIn.invalid</c> — не ошибка валидации поля, а отказ проверки: тело ответа
/// должно быть обычным <see cref="ProblemDetails"/> с <c>errorCodes</c>, и только при верном
/// ключе устройства к нему добавляется <c>attemptsLeft</c>. Через
/// <see cref="FailureProblemDetails"/> это не выразить: тот строит
/// <see cref="ValidationProblemDetails"/> для любого <c>400</c> и не умеет произвольные
/// расширения.
/// </para>
/// <para>
/// <c>410 quickSignIn.revoked</c> — отдельный статус: в <c>ErrorType</c> нет <c>GONE</c>,
/// а подменять его на <c>409</c>/<c>404</c> нельзя, клиент по этому коду стирает привязку
/// с диска.
/// </para>
/// <para>
/// Тексты — английские, без кода, ключа устройства и хешей.
/// </para>
/// </remarks>
public static class QuickSignInProblemDetails
{
    /// <summary>
    /// Имя расширения с числом оставшихся попыток; кладётся только при верном ключе.
    /// </summary>
    public const string ATTEMPTS_LEFT_EXTENSION = "attemptsLeft";

    private const string INVALID_TITLE = "The quick sign-in request was rejected.";
    private const string INVALID_DETAIL = "The device key or PIN is incorrect.";
    private const string REVOKED_TITLE = "The quick sign-in device is no longer available.";
    private const string REVOKED_DETAIL =
        "This device binding has been revoked. Register the device again or sign in with a password.";

    /// <summary>
    /// <c>400 quickSignIn.invalid</c>: один ответ на неверный код, неизвестную привязку
    /// и чужой ключ устройства.
    /// </summary>
    /// <param name="attemptsLeft">
    /// Сколько попыток осталось; <c>null</c> — не сообщать (ключ не подтверждён).
    /// </param>
    public static ObjectResult CreateInvalidResult(int? attemptsLeft)
    {
        var problemDetails = new ProblemDetails
        {
            Status = StatusCodes.Status400BadRequest,
            Title = INVALID_TITLE,
            Detail = INVALID_DETAIL
        };

        problemDetails.Extensions[FailureProblemDetails.ERROR_CODES_EXTENSION] =
            new[] { ApiErrorCodes.QuickSignIn.Invalid };

        if (attemptsLeft is not null)
        {
            problemDetails.Extensions[ATTEMPTS_LEFT_EXTENSION] = attemptsLeft.Value;
        }

        return new ObjectResult(problemDetails)
        {
            StatusCode = StatusCodes.Status400BadRequest
        };
    }

    /// <summary>
    /// <c>410 quickSignIn.revoked</c>: привязка отозвана и больше не действует.
    /// </summary>
    public static ObjectResult CreateRevokedResult()
    {
        var problemDetails = new ProblemDetails
        {
            Status = StatusCodes.Status410Gone,
            Title = REVOKED_TITLE,
            Detail = REVOKED_DETAIL
        };

        problemDetails.Extensions[FailureProblemDetails.ERROR_CODES_EXTENSION] =
            new[] { ApiErrorCodes.QuickSignIn.Revoked };

        return new ObjectResult(problemDetails)
        {
            StatusCode = StatusCodes.Status410Gone
        };
    }
}
