using BarberSearch.Domain.Common;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Domain.TelegramNotifications;

/// <summary>
/// Настройки клиентского Telegram-канала — агрегат с ключом <see cref="UserId"/>.
/// </summary>
/// <remarks>
/// <para>
/// Строка одна на пользователя (<c>user_id</c> — первичный ключ): привязанный чат и есть
/// согласие на уведомления, отдельного флага «включено» у клиента нет. Отвязка чата —
/// отказ от канала. По образцу Telegram-части <c>BarberNotificationSettings</c>, но без
/// дайджеста, интервала напоминания и флага <c>IsEnabled</c>.
/// </para>
/// <para>
/// «Сейчас» для привязки и срока кода приходит параметрами: это бизнес-время, его решает
/// Application. Техническая метка <see cref="UpdatedAt"/> ставится системными часами, как
/// в <see cref="Common.Entity"/> (AGENT.md §7.6).
/// </para>
/// </remarks>
public class ClientTelegramSettings
{
    /// <summary>
    /// Публичный код ошибки «пустой идентификатор владельца»; <c>400</c>.
    /// </summary>
    private const string CREATE_USER_ID_CODE = "clientTelegramSettings.create.userId";

    /// <summary>
    /// Публичный код ошибки «некорректный идентификатор чата Telegram»; <c>400</c>.
    /// </summary>
    private const string LINK_CHAT_ID_CODE = "clientTelegramSettings.linkTelegram.chatId";

    /// <summary>
    /// Публичный код ошибки «хеш кода привязки — не SHA-256 в hex»; <c>400</c>.
    /// </summary>
    private const string ISSUE_CODE_HASH_CODE = "clientTelegramSettings.issueTelegramCode.hash";

    /// <summary>
    /// Публичный код ошибки «не задан срок жизни кода привязки»; <c>400</c>.
    /// </summary>
    private const string ISSUE_CODE_EXPIRES_AT_CODE =
        "clientTelegramSettings.issueTelegramCode.expiresAt";

    /// <summary>
    /// Длина SHA-256 в шестнадцатеричной записи.
    /// </summary>
    private const int LINK_CODE_HASH_LENGTH = 64;

    /// <summary>
    /// Владелец настроек и он же первичный ключ.
    /// </summary>
    public Guid UserId { get; private set; }

    /// <summary>
    /// Идентификатор чата Telegram; <c>null</c> — канал не привязан.
    /// </summary>
    /// <remarks>
    /// Наружу это значение не отдаётся: контракт настроек сообщает только
    /// <c>telegramLinked</c>/<c>telegramLinkedAt</c>. Идентификатор чата нужен только
    /// доставке и в лог не попадает.
    /// </remarks>
    public long? TelegramChatId { get; private set; }

    /// <summary>
    /// Момент привязки чата; <c>null</c> — канал не привязан.
    /// </summary>
    public DateTimeOffset? TelegramLinkedAt { get; private set; }

    /// <summary>
    /// SHA-256 (hex, нижний регистр) одноразового кода привязки; открытый код в базе не хранится.
    /// </summary>
    public string? TelegramLinkCodeHash { get; private set; }

    /// <summary>
    /// Срок действия кода привязки; после него код не принимается, даже если хеш ещё в строке.
    /// </summary>
    public DateTimeOffset? TelegramLinkCodeExpiresAt { get; private set; }

    /// <summary>
    /// Техническая метка последнего изменения — системные часы, не бизнес-«сейчас».
    /// </summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// Привязан ли чат Telegram: уведомления клиенту уходят в этот чат.
    /// </summary>
    public bool IsTelegramLinked => TelegramChatId is not null;

    private ClientTelegramSettings()
    {
    }

    /// <summary>
    /// Создаёт настройки по умолчанию при первом запросе кода привязки.
    /// </summary>
    /// <param name="userId">Владелец настроек.</param>
    public static Result<ClientTelegramSettings, Failure> CreateDefault(Guid userId)
    {
        if (userId == Guid.Empty)
        {
            return new Failure(Error.Validation(
                CREATE_USER_ID_CODE,
                "The client Telegram settings owner cannot be empty.",
                nameof(userId)));
        }

        return new ClientTelegramSettings
        {
            UserId = userId,
            UpdatedAt = DateTimeOffset.UtcNow
        };
    }

    /// <summary>
    /// Привязывает чат Telegram и очищает использованный код: повторно тот же код не сработает.
    /// </summary>
    /// <param name="chatId">Идентификатор чата из обновления Telegram.</param>
    /// <param name="now">Момент привязки в UTC — часы передаёт Application.</param>
    public UnitResult<Failure> LinkTelegram(long chatId, DateTimeOffset now)
    {
        if (chatId == 0)
        {
            return DomainErrors.Fail(Error.Validation(
                LINK_CHAT_ID_CODE,
                "The Telegram chat identifier cannot be zero.",
                nameof(chatId)));
        }

        TelegramChatId = chatId;
        TelegramLinkedAt = now;
        TelegramLinkCodeHash = null;
        TelegramLinkCodeExpiresAt = null;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Отвязывает чат Telegram. Идемпотентно: отвязка непривязанного чата — успех без изменений.
    /// </summary>
    public UnitResult<Failure> UnlinkTelegram()
    {
        if (TelegramChatId is null
            && TelegramLinkedAt is null
            && TelegramLinkCodeHash is null
            && TelegramLinkCodeExpiresAt is null)
        {
            return DomainErrors.Ok();
        }

        TelegramChatId = null;
        TelegramLinkedAt = null;
        TelegramLinkCodeHash = null;
        TelegramLinkCodeExpiresAt = null;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Кладёт хеш одноразового кода привязки и его срок. Открытый код остаётся только у клиента:
    /// в базе лежит SHA-256, поэтому утечка таблицы не даёт готовой ссылки.
    /// </summary>
    /// <param name="hash">SHA-256 в hex, нижний регистр.</param>
    /// <param name="expiresAt">Срок действия кода в UTC.</param>
    public UnitResult<Failure> IssueTelegramCode(string hash, DateTimeOffset expiresAt)
    {
        var errors = DomainErrors.Collect();

        if (string.IsNullOrWhiteSpace(hash)
            || hash.Length != LINK_CODE_HASH_LENGTH
            || !hash.All(char.IsAsciiHexDigit))
        {
            errors.Add(Error.Validation(
                ISSUE_CODE_HASH_CODE,
                $"The link code hash must be a {LINK_CODE_HASH_LENGTH}-character hexadecimal string.",
                nameof(hash)));
        }

        if (expiresAt == default)
        {
            errors.Add(Error.Validation(
                ISSUE_CODE_EXPIRES_AT_CODE,
                "The link code expiration time cannot be empty.",
                nameof(expiresAt)));
        }

        if (errors.Count != 0)
        {
            return new Failure(errors);
        }

        TelegramLinkCodeHash = hash;
        TelegramLinkCodeExpiresAt = expiresAt;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Очищает код привязки, сохраняя саму привязку чата. Идемпотентно.
    /// </summary>
    public UnitResult<Failure> ClearTelegramCode()
    {
        if (TelegramLinkCodeHash is null && TelegramLinkCodeExpiresAt is null)
        {
            return DomainErrors.Ok();
        }

        TelegramLinkCodeHash = null;
        TelegramLinkCodeExpiresAt = null;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    private void MarkUpdated() => UpdatedAt = DateTimeOffset.UtcNow;
}
