using BarberSearch.Domain.Common;
using Entity = BarberSearch.Domain.Common.Entity;

namespace BarberSearch.Domain.SupportRequests;

/// <summary>
/// Сообщение в обращении в поддержку — неизменяемая дочерняя сущность
/// <see cref="SupportRequest"/>.
/// </summary>
/// <remarks>
/// <para>
/// Сообщение создаётся только методами агрегата: собственного публичного конструктора нет.
/// Автор сообщения сохраняется в <see cref="AuthorUserId"/>; у клиентского это владелец
/// обращения, у операторского — администратор. При удалении администратора внешний ключ
/// обнуляет ссылку, поэтому она nullable.
/// </para>
/// <para>
/// Текст — персональные данные, поэтому сущность не входит в allowlist <c>audit_log</c>.
/// </para>
/// </remarks>
public class SupportMessage : Entity
{
    /// <summary>Обращение, которому принадлежит сообщение.</summary>
    public Guid RequestId { get; private set; }

    /// <summary>Кто написал сообщение: клиент или оператор.</summary>
    public SupportMessageSender Sender { get; private set; }

    /// <summary>
    /// Автор сообщения: владелец обращения у клиентского, администратор у операторского.
    /// <c>null</c> только после удаления аккаунта администратора (FK <c>ON DELETE SET NULL</c>).
    /// </summary>
    public Guid? AuthorUserId { get; private set; }

    /// <summary>Текст сообщения после обрезки пробелов; 1..2000 символов.</summary>
    public string Body { get; private set; } = null!;

    /// <summary>
    /// Ключ идемпотентности сообщения внутри обращения; 1..64 символа. Уникален в пределах
    /// обращения: повтор с тем же ключом не создаёт дубль.
    /// </summary>
    public string ClientMessageId { get; private set; } = null!;

    /// <summary>Навигация внутри агрегата (ребёнок — родитель): нужна EF Core для связи.</summary>
    public SupportRequest Request { get; private set; } = null!;

    private SupportMessage()
    {
    }

    private SupportMessage(
        Guid requestId,
        SupportMessageSender sender,
        Guid authorUserId,
        string body,
        string clientMessageId,
        DateTimeOffset now)
    {
        RequestId = requestId;
        Sender = sender;
        AuthorUserId = authorUserId;
        Body = body;
        ClientMessageId = clientMessageId;

        // CreatedAt — бизнес-метка ленты сообщений, поэтому берётся из Application, а не из
        // системных часов базовой сущности. UpdatedAt сообщение не использует (неизменяемо)
        // и в таблице не хранится.
        CreatedAt = now;
        UpdatedAt = now;
    }

    /// <summary>
    /// Создаёт сообщение от имени автора. Вызывается только агрегатом после валидации текста
    /// и ключа идемпотентности.
    /// </summary>
    internal static SupportMessage Create(
        Guid requestId,
        SupportMessageSender sender,
        Guid authorUserId,
        string body,
        string clientMessageId,
        DateTimeOffset now)
        => new(requestId, sender, authorUserId, body, clientMessageId, now);
}
