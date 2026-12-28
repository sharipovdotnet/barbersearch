using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Application.Users;
using BarberSearch.Application.Users.LoginUser;
using BarberSearch.Domain.RefreshTokens;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.RefreshTokens.RefreshSession;

/// <summary>
/// Ротирует refresh-токен: старый помечается <c>RevokedAt</c> + <c>ReplacedBy</c>,
/// выдаётся новый. Повторное использование заменённого токена отзывает всю цепочку.
/// </summary>
/// <remarks>
/// Пользователь перечитывается при каждом refresh, поэтому claims нового access-токена
/// отражают актуальную роль и <c>BarberProfileId</c>, а деактивированный пользователь
/// не может продлить сессию даже живым refresh-токеном.
/// </remarks>
public class RefreshSessionHandler : ICommandHandler<RefreshSessionResult, RefreshSessionCommand>
{
    /// <summary>
    /// Текст ошибки «refresh-токен неизвестен или не принадлежит активному пользователю».
    /// </summary>
    private const string INVALID_TOKEN_MESSAGE = "The refresh token is invalid.";

    private readonly IRefreshTokenRepository _refreshTokens;
    private readonly IUserRepository _users;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RefreshSessionHandler> _logger;

    public RefreshSessionHandler(
        IRefreshTokenRepository refreshTokens,
        IUserRepository users,
        TimeProvider timeProvider,
        ILogger<RefreshSessionHandler> logger)
    {
        _refreshTokens = refreshTokens;
        _users = users;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Проверяет токен, отзывает его и выпускает замену.
    /// </summary>
    public async Task<Result<RefreshSessionResult, Failure>> Handle(
        RefreshSessionCommand command,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.RefreshToken))
        {
            return Unauthorized(RefreshTokenErrorCodes.MISSING, Messages.REFRESH_TOKEN_REQUIRED);
        }

        if (RefreshTokenLifetime.Validate(command.LifetimeDays) is { } lifetimeError)
        {
            return lifetimeError;
        }

        var now = _timeProvider.GetUtcNow();
        var hash = RefreshTokenGenerator.ComputeHash(command.RefreshToken.Trim());

        var tokenResult = await _refreshTokens.GetByHashAsync(hash, cancellationToken);
        if (tokenResult.IsFailure)
        {
            _logger.LogInformation("Refresh attempt with an unknown token.");

            return Unauthorized(RefreshTokenErrorCodes.INVALID, INVALID_TOKEN_MESSAGE);
        }

        var current = tokenResult.Value;

        if (current.IsReplaced)
        {
            // Заменённый токен предъявлен повторно: либо украден, либо клиент сохранил старую копию.
            // Безопаснее погасить всю цепочку, чем оставить активным её последний токен.
            var revoked = await _refreshTokens.RevokeChainAsync(current.Id, now, cancellationToken);
            if (revoked.IsFailure)
            {
                _logger.LogError(
                    "Failed to revoke the refresh token chain for user {UserId}: {ErrorCodes}.",
                    current.UserId,
                    string.Join(", ", revoked.Error.Errors.Select(error => error.Code)));
            }

            _logger.LogWarning(
                "Refresh token reuse detected for user {UserId}; the whole chain has been revoked.",
                current.UserId);

            return Unauthorized(
                RefreshTokenErrorCodes.REUSED,
                "The refresh token has already been used. The session has been revoked.");
        }

        if (current.IsRevoked)
        {
            return Unauthorized("auth.refresh.revoked", "The refresh token has been revoked.");
        }

        if (current.ExpiresAt <= now)
        {
            return Unauthorized("auth.refresh.expired", "The refresh token has expired.");
        }

        var userResult = await _users.GetByIdAsync(current.UserId, cancellationToken);
        if (userResult.IsFailure)
        {
            return Unauthorized(RefreshTokenErrorCodes.INVALID, INVALID_TOKEN_MESSAGE);
        }

        var user = userResult.Value;

        if (!user.IsActive)
        {
            var revoked = await _refreshTokens.RevokeAllForUserAsync(user.Id, now, cancellationToken);
            if (revoked.IsFailure)
            {
                _logger.LogError(
                    "Failed to revoke refresh tokens of deactivated user {UserId}: {ErrorCodes}.",
                    user.Id,
                    string.Join(", ", revoked.Error.Errors.Select(error => error.Code)));
            }

            return Unauthorized("auth.refresh.inactive", Messages.ACCOUNT_DEACTIVATED);
        }

        if (user.IsEmailVerificationExpired(now))
        {
            _logger.LogWarning(
                "Refresh attempt for user {UserId} whose email verification deadline has expired.",
                user.Id);

            return Unauthorized(
                RefreshTokenErrorCodes.EmailVerificationExpired,
                "Email address is not verified and access to the account is closed.");
        }

        var rawToken = RefreshTokenGenerator.CreateToken();

        var replacementResult = RefreshToken.Create(
            user.Id,
            RefreshTokenGenerator.ComputeHash(rawToken),
            now.AddDays(command.LifetimeDays),
            now);

        if (replacementResult.IsFailure)
        {
            return replacementResult.Error;
        }

        var replacement = replacementResult.Value;

        var revoke = current.Revoke(now, replacement.Id);
        if (revoke.IsFailure)
        {
            return revoke.Error;
        }

        var rotated = await _refreshTokens.RotateAsync(current, replacement, cancellationToken);
        if (rotated.IsFailure)
        {
            if (IsAlreadyRotated(rotated.Error))
            {
                // Между SELECT и условным UPDATE параллельный запрос успел отозвать этот же
                // токен: строка уже не NULL по revoked_at, замена не сохранена. В базе одна
                // живая цепочка — цепочка победителя. Цепочку здесь не гасим: иначе два
                // легитимных одновременных refresh разлогинили бы клиента. Если проигравший
                // предъявит токен ещё раз, сработает обычная reuse-detection.
                _logger.LogWarning(
                    "Refresh for user {UserId} lost a concurrent rotation; the winning request keeps the session.",
                    user.Id);

                return Unauthorized(
                    RefreshTokenErrorCodes.REUSED,
                    "The refresh token has already been used by a concurrent request.");
            }

            return rotated.Error;
        }

        _logger.LogInformation(
            "Refresh token rotated for user {UserId}; the replacement expires at {ExpiresAt}.",
            user.Id,
            replacement.ExpiresAt);

        return new RefreshSessionResult(
            AuthenticatedUser.From(user),
            rawToken,
            replacement.ExpiresAt);
    }

    private static Failure Unauthorized(string code, string message)
        => new(Error.Unauthorized(code, message));

    /// <summary>
    /// Ротацию проиграла другая параллельная ротация того же токена
    /// (<see cref="IRefreshTokenRepository.AlreadyRotatedErrorCode"/>), а не сбой записи.
    /// </summary>
    private static bool IsAlreadyRotated(Failure failure)
        => failure.Errors.Any(error => string.Equals(
            error.Code,
            IRefreshTokenRepository.AlreadyRotatedErrorCode,
            StringComparison.Ordinal));
}
