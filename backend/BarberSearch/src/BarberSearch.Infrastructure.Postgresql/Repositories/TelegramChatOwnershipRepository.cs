using System.Globalization;
using BarberSearch.Application.TelegramNotifications;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using Shared;

namespace BarberSearch.Infrastructure.Postgresql.Repositories;

/// <summary>
/// Общая проверка владения чатом Telegram по клиентской и барберской таблицам привязок.
/// </summary>
/// <remarks>
/// <para>
/// Оба обработчика привязки (барберский и клиентский) берут одну transaction-scoped
/// advisory-блокировку по <c>chat_id</c> и проверяют обе таблицы до записи: второй видит
/// первый, поэтому один чат не может одновременно привязаться к двум пользователям ни в одной
/// из ролей. Уникальные индексы по <c>telegram_chat_id</c> остаются последней линией защиты.
/// </para>
/// <para>
/// Ключ блокировки строится из стабильного префикса и <c>chat_id</c>: он одинаков в обоих
/// обработчиках и не зависит от того, в какую таблицу идёт запись.
/// </para>
/// </remarks>
public sealed class TelegramChatOwnershipRepository : ITelegramChatOwnership
{
    /// <summary>
    /// Префикс ключа advisory-блокировки чата.
    /// </summary>
    private const string LOCK_KEY_PREFIX = "barbersearch.telegram.chat:";

    private readonly ApplicationDbContext _context;

    public TelegramChatOwnershipRepository(ApplicationDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;
    }

    /// <inheritdoc />
    public async Task<UnitResult<Failure>> AcquireChatLockAsync(
        long chatId,
        CancellationToken cancellationToken = default)
    {
        var key = LOCK_KEY_PREFIX + chatId.ToString(CultureInfo.InvariantCulture);

        // pg_advisory_xact_lock держит блокировку до конца транзакции IUnitOfWork; внутри
        // неё же идут поиск кода, проверка владения и запись привязки.
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))",
            cancellationToken);

        return UnitResult.Success<Failure>();
    }

    /// <inheritdoc />
    public async Task<Result<bool, Failure>> IsChatLinkedToAnotherUserAsync(
        long chatId,
        Guid exceptUserId,
        CancellationToken cancellationToken = default)
    {
        var linkedToBarber = await _context.BarberNotificationSettings
            .AsNoTracking()
            .AnyAsync(
                candidate => candidate.TelegramChatId == chatId
                             && candidate.UserId != exceptUserId,
                cancellationToken);
        if (linkedToBarber)
        {
            return true;
        }

        var linkedToClient = await _context.ClientTelegramSettings
            .AsNoTracking()
            .AnyAsync(
                candidate => candidate.TelegramChatId == chatId
                             && candidate.UserId != exceptUserId,
                cancellationToken);

        return linkedToClient;
    }
}
