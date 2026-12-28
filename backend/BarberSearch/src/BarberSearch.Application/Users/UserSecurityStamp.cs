using BarberSearch.Domain.Users;

namespace BarberSearch.Application.Users;

/// <summary>
/// Узкая проекция учётных данных пользователя: активность, текущий отпечаток и срок
/// подтверждения email.
/// </summary>
/// <remarks>
/// Это всё, что нужно проверке security stamp. Проекция читается одним
/// <c>SELECT is_active, security_stamp, is_email_verified, email_verification_deadline
/// … WHERE id = …</c> — без <c>Include</c>,
/// без отслеживания и без материализации агрегата с избранным (R-11).
/// </remarks>
/// <param name="IsActive">Активен ли пользователь; деактивированный отзывается сразу.</param>
/// <param name="SecurityStamp">Текущий отпечаток состояния учётных данных.</param>
/// <param name="IsEmailVerified">Подтверждён ли email пользователя.</param>
/// <param name="EmailVerificationDeadline">
/// Срок подтверждения email; <c>null</c> — срока нет.
/// </param>
public sealed record UserSecurityStamp(
    bool IsActive,
    string SecurityStamp,
    bool IsEmailVerified,
    DateTimeOffset? EmailVerificationDeadline)
{
    /// <summary>
    /// Закрыт ли доступ к аккаунту из-за неподтверждённого email на момент <paramref name="now"/>.
    /// </summary>
    /// <remarks>
    /// Правило то же, что у агрегата: проверка делегирует
    /// <see cref="User.IsEmailVerificationExpired(bool, DateTimeOffset?, DateTimeOffset)"/>,
    /// чтобы проекция и домен не разошлись.
    /// </remarks>
    /// <param name="now">Текущий момент в UTC.</param>
    public bool IsEmailVerificationExpired(DateTimeOffset now)
        => User.IsEmailVerificationExpired(IsEmailVerified, EmailVerificationDeadline, now);
}
