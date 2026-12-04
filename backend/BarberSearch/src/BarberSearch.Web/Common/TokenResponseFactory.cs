using BarberSearch.Application.RefreshTokens;
using BarberSearch.Application.RefreshTokens.IssueRefreshToken;
using BarberSearch.Application.Users.LoginUser;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Web.Auth;

namespace BarberSearch.Web.Common;

/// <summary>
/// Единственное место сборки пары access/refresh для ответа внешнему клиенту.
/// </summary>
/// <remarks>
/// <para>
/// Access-токен выдаёт <see cref="JwtTokenIssuer"/>, refresh-токен приходит уже сохранённым
/// (<see cref="IssuedRefreshToken"/>), а срок жизни refresh считается от момента выдачи.
/// Пара собирается здесь, потому что её отдают три сценария: вход по паролю, обновление пары
/// и разблокировка по 4-значному коду.
/// </para>
/// <para>
/// Cookie-ветка этим не пользуется: браузер получает refresh в HttpOnly-cookie и тела
/// с токенами не видит.
/// </para>
/// </remarks>
public static class TokenResponseFactory
{
    /// <summary>
    /// Собирает <see cref="TokenResponse"/> из подтверждённого пользователя и refresh-токена.
    /// </summary>
    /// <param name="user">Снимок пользователя для claims.</param>
    /// <param name="refresh">Выданный и сохранённый refresh-токен.</param>
    /// <param name="issuer">Выдача access-токена.</param>
    /// <param name="timeProvider">Часы для срока жизни refresh.</param>
    public static TokenResponse Create(
        AuthenticatedUser user,
        IssuedRefreshToken refresh,
        JwtTokenIssuer issuer,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(refresh);
        ArgumentNullException.ThrowIfNull(issuer);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var access = issuer.Issue(user);
        var refreshSeconds = (int)Math.Max(
            0,
            Math.Round((refresh.ExpiresAt - timeProvider.GetUtcNow()).TotalSeconds));

        return access with
        {
            RefreshToken = refresh.Token,
            RefreshTokenExpiresInSeconds = refreshSeconds
        };
    }
}
