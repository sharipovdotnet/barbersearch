namespace BarberSearch.Contracts.SupportRequests.SendSupportMessage;

/// <summary>
/// Данные запроса на отправку сообщения в обращение поддержки.
/// </summary>
/// <remarks>
/// <c>clientMessageId</c> обязателен для каждого сообщения: повтор с тем же ключом возвращает
/// уже созданное сообщение и не создаёт дубль.
/// </remarks>
/// <param name="Body">Текст сообщения; 1..2000 символов после обрезки пробелов.</param>
/// <param name="ClientMessageId">Ключ идемпотентности сообщения; 1..64 символа.</param>
public record SendSupportMessageRequest(
    string? Body,
    string? ClientMessageId);
