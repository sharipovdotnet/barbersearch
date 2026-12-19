namespace BarberSearch.Application.SupportRequests;

/// <summary>
/// Результат отправки сообщения: само сообщение и признак нового.
/// </summary>
/// <remarks>
/// Нужен контроллеру, чтобы отличить <c>201</c> для нового сообщения от <c>200</c> для
/// идемпотентного повтора по <c>clientMessageId</c>; в тело ответа признак не попадает.
/// </remarks>
/// <typeparam name="TResponse">Контракт сообщения — клиентский или админский.</typeparam>
/// <param name="Message">Сообщение в контракте ответа.</param>
/// <param name="IsNew"><c>true</c> — сообщение создано этим запросом; <c>false</c> — повтор.</param>
public sealed record SupportMessageSendResult<TResponse>(TResponse Message, bool IsNew);
