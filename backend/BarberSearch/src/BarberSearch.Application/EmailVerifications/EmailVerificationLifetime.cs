namespace BarberSearch.Application.EmailVerifications;

/// <summary>
/// Сроки одноразового токена подтверждения email.
/// </summary>
/// <remarks>
/// Именованные константы вместо магических чисел: TTL письма, кулдаун переотправки и
/// ретенция уборки — три разных срока, и каждый живёт в одном месте.
/// </remarks>
public static class EmailVerificationLifetime
{
    /// <summary>
    /// Срок жизни ссылки из письма: 24 часа.
    /// </summary>
    public static readonly TimeSpan TOKEN_LIFETIME = TimeSpan.FromHours(24);

    /// <summary>
    /// Сколько времени с момента регистрации даётся пользователю на подтверждение email: 3 дня.
    /// </summary>
    /// <remarks>
    /// После этого срока неподтверждённый аккаунт закрыт: обработчики входа, refresh-токена
    /// и быстрого входа отвечают <c>401</c>, а проверка security stamp на каждом запросе
    /// отклоняет уже выданные JWT и cookie. Блокировка вычисляется по сроку
    /// <see cref="BarberSearch.Domain.Users.User.EmailVerificationDeadline"/>, без фонового
    /// воркера, и снимается сразу после подтверждения адреса.
    /// </remarks>
    public static readonly TimeSpan GRACE_PERIOD = TimeSpan.FromDays(3);

    /// <summary>
    /// Кулдаун повторной отправки: 60 секунд с момента выдачи активного токена.
    /// </summary>
    public static readonly TimeSpan RESEND_COOLDOWN = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Сколько хранить истёкшие и использованные строки: 30 дней после срока или потребления.
    /// </summary>
    public static readonly TimeSpan TOKEN_RETENTION = TimeSpan.FromDays(30);
}
