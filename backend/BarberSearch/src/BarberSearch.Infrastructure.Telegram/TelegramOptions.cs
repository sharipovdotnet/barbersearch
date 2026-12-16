using BarberSearch.Application.Notifications;

namespace BarberSearch.Infrastructure.Telegram;

/// <summary>
/// Настройки Telegram-бота — секция конфигурации <c>Telegram</c>.
/// </summary>
/// <remarks>
/// <para>
/// Транспортные настройки Bot API: Application их не видит и знает только порты
/// <see cref="ITelegramBot"/> и <see cref="ITelegramSender"/>. Заполняется композиционным
/// корнем Web и регистрируется синглтоном через <see cref="TelegramSenderExtensions.AddTelegramSender"/>,
/// как <c>EmailOptions</c>. Токен и секрет вебхука — секреты: они приходят из user secrets или
/// переменных окружения и никогда не попадают в ответы API.
/// </para>
/// <para>
/// Пустой токен — нормальное состояние разработки: канал выключен, инбокс работает.
/// Поэтому ни один обработчик не падает без токена (§6.1, критерий приёмки 3).
/// </para>
/// </remarks>
public sealed record TelegramOptions : ITelegramBot
{
    /// <summary>
    /// Имя секции конфигурации: <c>Telegram</c>.
    /// </summary>
    public const string SECTION = "Telegram";

    /// <summary>
    /// Ключ режима получения обновлений: <c>Telegram:UpdateMode</c>.
    /// </summary>
    public const string UPDATE_MODE_KEY = "Telegram:UpdateMode";

    /// <summary>
    /// Значение режима по умолчанию: <c>webhook</c>.
    /// </summary>
    public const string UPDATE_MODE_WEBHOOK = "webhook";

    /// <summary>
    /// Режим исходящего опроса Bot API: <c>polling</c>.
    /// </summary>
    public const string UPDATE_MODE_POLLING = "polling";

    /// <summary>
    /// Токен бота; <c>Telegram:BotToken</c>. Пустой — канал не настроен.
    /// </summary>
    public string? BotToken { get; init; }

    /// <summary>
    /// Имя бота без <c>@</c>; <c>Telegram:BotUsername</c>. Из него собирается ссылка
    /// <c>https://t.me/{bot}?start={code}</c>.
    /// </summary>
    public string? BotUsername { get; init; }

    /// <summary>
    /// Ожидаемое значение заголовка <c>X-Telegram-Bot-Api-Secret-Token</c>; <c>Telegram:WebhookSecret</c>.
    /// </summary>
    public string? WebhookSecret { get; init; }

    /// <summary>
    /// Режим получения обновлений; <c>Telegram:UpdateMode</c>.
    /// </summary>
    /// <remarks>
    /// Пустое или отсутствующее значение — <c>webhook</c>. Допустимы только <c>webhook</c> и
    /// <c>polling</c> (регистр не важен); неверное значение роняет старт с сообщением,
    /// называющим ключ. В polling режиме <see cref="WebhookSecret"/> не требуется: приложение
    /// вызывает <c>deleteWebhook</c> и <c>getUpdates</c> по исходящему HTTPS.
    /// </remarks>
    public string? UpdateMode { get; init; }

    /// <summary>
    /// IP-адрес, на который подключается исходящий HTTP-клиент Bot API; <c>Telegram:ApiIpAddress</c>.
    /// </summary>
    /// <remarks>
    /// Нужен, когда на сервере недоступен адрес, который DNS возвращает для <c>api.telegram.org</c>.
    /// Пустое значение — обычное поведение: адрес определяется через DNS. Если значение задано,
    /// это должен быть корректный IPv4/IPv6-адрес без имени хоста и порта, иначе приложение не
    /// стартует. Имя хоста в запросе, SNI, проверка сертификата и заголовок <c>Host</c> при этом
    /// остаются <c>api.telegram.org</c>.
    /// </remarks>
    public string? ApiIpAddress { get; init; }

    /// <summary>
    /// Настроен ли канал: есть и токен, и имя бота. Клиент видит это как <c>botConfigured</c>
    /// и не показывает рабочую кнопку «Подключить», пока канал не настроен на сервере.
    /// </summary>
    public bool IsConfigured
        => !string.IsNullOrWhiteSpace(BotToken) && !string.IsNullOrWhiteSpace(BotUsername);

    /// <summary>
    /// Разобранный режим получения обновлений с проверкой значения.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Значение не пустое и не <c>webhook</c>/<c>polling</c>; сообщение называет ключ.
    /// </exception>
    public TelegramUpdateMode UpdateModeValue => ParseUpdateMode(UpdateMode);

    /// <summary>
    /// Разбирает значение <c>Telegram:UpdateMode</c>.
    /// </summary>
    /// <param name="value">Значение из конфигурации; пустое — режим по умолчанию.</param>
    /// <returns>Режим получения обновлений.</returns>
    /// <exception cref="InvalidOperationException">
    /// Значение не пустое и не <c>webhook</c>/<c>polling</c>.
    /// </exception>
    public static TelegramUpdateMode ParseUpdateMode(string? value)
    {
        var normalized = value?.Trim();

        if (string.IsNullOrEmpty(normalized)
            || normalized.Equals(UPDATE_MODE_WEBHOOK, StringComparison.OrdinalIgnoreCase))
        {
            return TelegramUpdateMode.Webhook;
        }

        if (normalized.Equals(UPDATE_MODE_POLLING, StringComparison.OrdinalIgnoreCase))
        {
            return TelegramUpdateMode.Polling;
        }

        throw new InvalidOperationException(
            $"The configuration key '{UPDATE_MODE_KEY}' must be '{UPDATE_MODE_WEBHOOK}' or " +
            $"'{UPDATE_MODE_POLLING}', but was '{normalized}'.");
    }

    /// <inheritdoc />
    public string BuildDeepLink(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        var botUsername = BotUsername?.Trim().TrimStart('@');
        if (string.IsNullOrEmpty(botUsername))
        {
            throw new InvalidOperationException(
                "Cannot build a Telegram deep link without the bot username.");
        }

        return $"https://t.me/{botUsername}?start={code}";
    }
}
