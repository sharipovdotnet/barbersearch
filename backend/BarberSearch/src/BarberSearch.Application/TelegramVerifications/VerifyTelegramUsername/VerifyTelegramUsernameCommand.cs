using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.TelegramVerifications.VerifyTelegramUsername;

/// <summary>
/// Команда вебхука Telegram: подтвердить владение именем Telegram по коду из сообщения боту.
/// </summary>
/// <remarks>
/// <para>
/// Идентификатор обновления передаётся вместе с данными, потому что идемпотентность — часть
/// операции: повторный <c>update_id</c> не должен повторно подтверждать имя и отправлять ответ.
/// Код может отсутствовать или не иметь формата кода подтверждения: тогда операция — no-op,
/// как и у обычного сообщения боту.
/// </para>
/// <para>
/// Имя отправителя берётся из сообщения, а не из кода: именно оно доказывает, что команду
/// отправили с аккаунта, чьё имя подтверждается. Команду вызывает Web после проверки секрета
/// вебхука; Application ничего не знает ни про HTTP, ни про заголовок
/// <c>X-Telegram-Bot-Api-Secret-Token</c>.
/// </para>
/// </remarks>
/// <param name="UpdateId">Идентификатор обновления Bot API.</param>
/// <param name="ChatId">Чат, из которого пришло сообщение.</param>
/// <param name="Code">Код из команды <c>/start</c> или <c>null</c>, если его нет.</param>
/// <param name="SenderUsername">Имя отправителя из <c>message.from.username</c> или <c>null</c>.</param>
public sealed record VerifyTelegramUsernameCommand(
    long UpdateId,
    long ChatId,
    string? Code,
    string? SenderUsername) : ICommand;
