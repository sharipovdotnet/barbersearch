using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.TelegramNotifications;

/// <summary>
/// Владение чатом Telegram по обеим таблицам привязок: клиентской и барберской.
/// </summary>
/// <remarks>
/// <para>
/// Один Telegram-чат может быть привязан только к одному пользователю сайта. Одному и тому же
/// пользователю разрешено привязать чат и как клиентский, и как барберский: он один человек,
/// и оба потока ему нужны. Проверка идёт по обеим таблицам, чтобы привязка в одной роли не
/// обошла привязку в другой.
/// </para>
/// <para>
/// Проверка выполняется в транзакции под общей transaction-scoped advisory-блокировкой по
/// <c>chat_id</c> (<see cref="AcquireChatLockAsync"/>): оба обработчика привязки берут одну
/// блокировку и проверяют обе таблицы до записи, поэтому второй видит первого. Уникальные
/// индексы по <c>telegram_chat_id</c> в каждой таблице остаются последней линией защиты.
/// </para>
/// </remarks>
public interface ITelegramChatOwnership
{
    /// <summary>
    /// Берёт транзакционную advisory-блокировку по чату; ждёт до конца транзакции
    /// <see cref="Abstractions.IUnitOfWork"/>. Вызывать только внутри транзакции.
    /// </summary>
    /// <param name="chatId">Идентификатор чата из обновления Telegram.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<UnitResult<Failure>> AcquireChatLockAsync(
        long chatId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Привязан ли чат Telegram к другому пользователю в клиентской или барберской таблице.
    /// </summary>
    /// <param name="chatId">Идентификатор чата из обновления Telegram.</param>
    /// <param name="exceptUserId">Пользователь, который привязывает чат; его строки не считаются.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<bool, Failure>> IsChatLinkedToAnotherUserAsync(
        long chatId,
        Guid exceptUserId,
        CancellationToken cancellationToken = default);
}
