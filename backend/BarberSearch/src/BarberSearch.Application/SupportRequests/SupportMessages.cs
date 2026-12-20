using BarberSearch.Domain.SupportRequests;

namespace BarberSearch.Application.SupportRequests;

/// <summary>
/// Тексты действия поддержки: подписи тем и Telegram-пинг оператору.
/// </summary>
/// <remarks>
/// <para>
/// В тексте пинга только факт нового обращения или сообщения, тема и абсолютная ссылка на
/// очередь. Текст сообщения, email, имя и телефон в него не передаются даже параметром —
/// иначе однажды их передадут (152-ФЗ). Тема — русская подпись, как в админке.
/// </para>
/// <para>
/// <c>App:PublicUrl</c> проверяет вызывающий: пустой адрес даёт пропуск пинга, а не битую
/// относительную ссылку.
/// </para>
/// </remarks>
public static class SupportMessages
{
    /// <summary>Путь админской очереди поддержки.</summary>
    public const string ADMIN_SUPPORT_PATH = "/admin/support";

    /// <summary>Русская подпись темы обращения для админки и пинга.</summary>
    /// <param name="topic">Тема обращения.</param>
    public static string TopicLabel(SupportTopic topic)
        => topic switch
        {
            SupportTopic.Booking => "Запись",
            SupportTopic.Payment => "Оплата",
            SupportTopic.Account => "Аккаунт",
            SupportTopic.Other => "Другое",
            _ => "Другое"
        };

    /// <summary>
    /// Абсолютная ссылка на карточку обращения в админке.
    /// </summary>
    /// <param name="publicUrl">Корень приложения из <c>App:PublicUrl</c>.</param>
    /// <param name="requestId">Идентификатор обращения.</param>
    public static string AdminLink(string publicUrl, Guid requestId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicUrl);

        var root = publicUrl.Trim().TrimEnd('/');

        return $"{root}{ADMIN_SUPPORT_PATH}/{requestId:D}";
    }

    /// <summary>Текст Telegram-пинга о новом обращении или новом сообщении клиента.</summary>
    /// <param name="isNewRequest"><c>true</c> — создано обращение; <c>false</c> — новое сообщение.</param>
    /// <param name="topic">Тема обращения.</param>
    /// <param name="link">Абсолютная ссылка на карточку.</param>
    public static string TelegramPing(bool isNewRequest, SupportTopic topic, string link)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(link);

        var headline = isNewRequest
            ? "Новое обращение в поддержку"
            : "Новое сообщение в обращении поддержки";

        return $"{headline}. Тема: {TopicLabel(topic)}. Открыть: {link}";
    }
}
