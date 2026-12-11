using Asp.Versioning;
using BarberSearch.Application.Abstractions;
using BarberSearch.Application.QuickSignIn.RegisterQuickSignInDevice;
using BarberSearch.Application.QuickSignIn.RevokeQuickSignInDevice;
using BarberSearch.Application.QuickSignIn.UnlockQuickSignIn;
using BarberSearch.Application.RefreshTokens;
using BarberSearch.Application.RefreshTokens.IssueRefreshToken;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.QuickSignIn.RegisterQuickSignInDevice;
using BarberSearch.Contracts.QuickSignIn.RevokeQuickSignInDevice;
using BarberSearch.Contracts.QuickSignIn.UnlockQuickSignIn;
using BarberSearch.Domain.QuickSignIn;
using BarberSearch.Web.Auth;
using BarberSearch.Web.Common;
using BarberSearch.Web.Deployment;
using BarberSearch.Web.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace BarberSearch.Web.Controllers;

/// <summary>
/// Вход по 4-значному коду: привязка устройства, разблокировка и снятие привязки.
/// </summary>
/// <remarks>
/// <para>
/// В этом режиме на телефоне остаётся только привязка устройства: <c>deviceId</c> (не секрет)
/// и 32-байтный <c>deviceKey</c> в <c>SecureStorage</c>. Пары токенов на диске нет — сервер
/// выдаёт её после проверки кода, поэтому отзыв привязки действительно гасит сессию.
/// </para>
/// <para>
/// Регистрация требует сессии: владелец берётся из <c>ICurrentUser</c>, а не из тела.
/// Разблокировка и отзыв анонимны — иначе быстрый вход требовал бы обычной пары токенов,
/// ради которой он и нужен. Оба анонимных действия идут под политикой <c>auth</c>
/// (10 запросов в минуту на адрес клиента), и это не тратит попытку привязки.
/// </para>
/// <para>
/// Antiforgery-атрибуты здесь не нужны и не добавляются: глобальный фильтр сам пропускает
/// безопасные методы, Bearer-запросы и анонимов, а на регистрацию ставить
/// <c>[SkipCookieAntiforgery]</c> нельзя — иначе cookie-клиент обошёл бы CSRF.
/// </para>
/// </remarks>
[ApiController]
[Route("api/v{version:apiVersion}/auth/quick-sign-in")]
[ApiVersion(ApiVersions.V1)]
public sealed class QuickSignInController : ApiController
{
    /// <summary>
    /// Регистрирует привязку текущего устройства к аккаунту.
    /// </summary>
    /// <remarks>
    /// Повторная регистрация того же устройства заменяет ключ и код и слот не занимает.
    /// Кривой формат кода или ключа — <c>400 quickSignIn.pin.format</c> /
    /// <c>400 quickSignIn.deviceKey.format</c> с <c>invalidField</c>; шестая активная привязка —
    /// <c>409 quickSignIn.device.limit</c>; <c>deviceId</c> чужого аккаунта —
    /// <c>409 quickSignIn.device.taken</c>. Название устройства и платформа принимаются,
    /// но не сохраняются и не журналируются.
    /// </remarks>
    /// <param name="request">Идентификатор устройства, ключ, код и описательные поля.</param>
    /// <param name="handler">Обработчик регистрации.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [Authorize]
    [HttpPost("devices")]
    public async Task<ActionResult> Register(
        [FromBody] RegisterQuickSignInDeviceRequest request,
        [FromServices] ICommandHandler<QuickSignInDevice, RegisterQuickSignInDeviceCommand> handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.Handle(
            new RegisterQuickSignInDeviceCommand(request),
            cancellationToken);

        if (result.IsFailure)
        {
            return FailureProblemDetails.CreateResult(result.Error);
        }

        // 201 с телом устройства, а не ToCreatedResult ({ id }): клиенту нужен момент создания,
        // а идентификатор ресурса ему уже известен — это deviceId.
        return StatusCode(
            StatusCodes.Status201Created,
            new QuickSignInDeviceResponse(result.Value.DeviceId, result.Value.CreatedAt));
    }

    /// <summary>
    /// Снимает привязку устройства по ключу устройства.
    /// </summary>
    /// <remarks>
    /// Всегда <c>204</c>: неизвестная привязка, чужой ключ, уже отозванная привязка и битый
    /// base64 не различаются, чтобы ответ не работал oracle'ом существования привязки.
    /// PIN не нужен: право даёт ключ из <c>SecureStorage</c> устройства.
    /// </remarks>
    /// <param name="request">Идентификатор устройства и его ключ.</param>
    /// <param name="handler">Обработчик отзыва.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitSettings.AuthPolicyName)]
    [HttpPost("devices/revoke")]
    public async Task<ActionResult> Revoke(
        [FromBody] RevokeQuickSignInDeviceRequest request,
        [FromServices] ICommandHandler<RevokeQuickSignInDeviceCommand> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new RevokeQuickSignInDeviceCommand(request),
            cancellationToken));

    /// <summary>
    /// Разблокирует приложение по коду и выдаёт обычную пару токенов.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Действие анонимное и не использует <c>ICurrentUser</c>: пользователь определяется только
    /// привязкой. Успех — тот же <see cref="TokenResponse"/>, что у входа по паролю, и пара
    /// выдаётся тем же <c>IssueRefreshToken</c>: с теми же правилами ротации.
    /// </para>
    /// <para>
    /// Неверный код, неизвестная привязка и чужой ключ дают один <c>400 quickSignIn.invalid</c>;
    /// <c>attemptsLeft</c> приходит только после совпавшего ключа и неверного кода.
    /// Отозванная привязка — <c>410 quickSignIn.revoked</c>; неактивный аккаунт —
    /// <c>401 auth.login.inactive</c>, при этом привязка не меняется. <c>429</c> от лимитера
    /// приходит до действия и попытку не тратит.
    /// </para>
    /// </remarks>
    /// <param name="request">Идентификатор устройства, ключ устройства и код.</param>
    /// <param name="handler">Обработчик проверки кода.</param>
    /// <param name="issueRefreshToken">Выдача refresh-токена — та же, что при входе по паролю.</param>
    /// <param name="issuer">Выдача access-токена.</param>
    /// <param name="authOptions">Срок жизни refresh-токена.</param>
    /// <param name="timeProvider">Часы для расчёта срока.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitSettings.AuthPolicyName)]
    [HttpPost("unlock")]
    public async Task<ActionResult<TokenResponse>> Unlock(
        [FromBody] QuickSignInUnlockRequest request,
        [FromServices] ICommandHandler<QuickSignInUnlockOutcome, UnlockQuickSignInCommand> handler,
        [FromServices] ICommandHandler<IssuedRefreshToken, IssueRefreshTokenCommand> issueRefreshToken,
        [FromServices] JwtTokenIssuer issuer,
        [FromServices] AuthOptions authOptions,
        [FromServices] TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var result = await handler.Handle(
            new UnlockQuickSignInCommand(request),
            cancellationToken);

        if (result.IsFailure)
        {
            return FailureProblemDetails.CreateResult(result.Error);
        }

        var outcome = result.Value;

        switch (outcome.Status)
        {
            case QuickSignInUnlockStatus.WrongPin:
            case QuickSignInUnlockStatus.Invalid:
                return QuickSignInProblemDetails.CreateInvalidResult(outcome.AttemptsLeft);

            case QuickSignInUnlockStatus.Revoked:
                return QuickSignInProblemDetails.CreateRevokedResult();
        }

        // Success: обработчик уже перечитал пользователя, поэтому SecurityStamp в токене
        // актуальный, а вторая генерация refresh не нужна.
        var user = outcome.User!;

        var refresh = await issueRefreshToken.Handle(
            new IssueRefreshTokenCommand(user.Id, authOptions.RefreshTokenDays),
            cancellationToken);

        if (refresh.IsFailure)
        {
            return FailureProblemDetails.CreateResult(refresh.Error);
        }

        return Ok(TokenResponseFactory.Create(user, refresh.Value, issuer, timeProvider));
    }
}
