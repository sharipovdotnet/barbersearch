using BarberSearch.Domain.SupportRequests;

namespace BarberSearch.Contracts.SupportRequests.Admin;

/// <summary>
/// Сообщение поддержки в админском ответе: с автором.
/// </summary>
/// <param name="Id">Идентификатор сообщения.</param>
/// <param name="Sender">Кто написал: <c>Customer</c> или <c>Operator</c>.</param>
/// <param name="Body">Текст сообщения.</param>
/// <param name="CreatedAt">Когда сообщение создано, в UTC.</param>
/// <param name="Author">
/// Автор сообщения либо <c>null</c>, если аккаунт администратора удалён
/// (<c>ON DELETE SET NULL</c>).
/// </param>
public record AdminSupportMessageResponse(
    Guid Id,
    SupportMessageSender Sender,
    string Body,
    DateTimeOffset CreatedAt,
    AdminSupportMessageAuthorResponse? Author);
