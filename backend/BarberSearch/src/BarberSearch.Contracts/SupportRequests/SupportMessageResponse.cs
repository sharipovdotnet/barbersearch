using BarberSearch.Domain.SupportRequests;

namespace BarberSearch.Contracts.SupportRequests;

/// <summary>
/// Сообщение поддержки в клиентском ответе.
/// </summary>
/// <remarks>
/// Автор-администратор клиенту не раскрывается: у операторского сообщения подпись всегда
/// «Поддержка». Идентификатор автора и его данные остаются в админском контракте.
/// </remarks>
/// <param name="Id">Идентификатор сообщения.</param>
/// <param name="Sender">Кто написал: <c>Customer</c> или <c>Operator</c>.</param>
/// <param name="Body">Текст сообщения.</param>
/// <param name="CreatedAt">Когда сообщение создано, в UTC.</param>
public record SupportMessageResponse(
    Guid Id,
    SupportMessageSender Sender,
    string Body,
    DateTimeOffset CreatedAt);
