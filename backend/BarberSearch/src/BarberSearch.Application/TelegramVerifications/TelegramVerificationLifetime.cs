using BarberSearch.Domain;

namespace BarberSearch.Application.TelegramVerifications;

/// <summary>
/// Сроки одноразового кода подтверждения имени Telegram.
/// </summary>
/// <remarks>
/// Срок совпадает со сроком кода привязки чата: владелец открывает ссылку сразу, а долгоживущий
/// код подтверждения — лишняя возможность успеть подтвердить имя с чужого аккаунта.
/// </remarks>
public static class TelegramVerificationLifetime
{
    /// <summary>
    /// Срок жизни кода подтверждения имени: 10 минут.
    /// </summary>
    public static readonly TimeSpan CODE_LIFETIME =
        TimeSpan.FromMinutes(Constants.TELEGRAM_LINK_CODE_LIFETIME_MINUTES);
}
