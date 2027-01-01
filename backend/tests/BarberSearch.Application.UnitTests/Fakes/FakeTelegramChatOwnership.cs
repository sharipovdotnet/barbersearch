using BarberSearch.Application.TelegramNotifications;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.UnitTests.Fakes;

/// <summary>
/// In-memory <see cref="ITelegramChatOwnership"/>: владение чатом задаётся тестом по обеим
/// таблицам привязок сразу, как это делает общий запрос к PostgreSQL.
/// </summary>
public sealed class FakeTelegramChatOwnership : ITelegramChatOwnership
{
    private readonly List<(long ChatId, Guid UserId)> _links = [];

    public List<long> LockedChats { get; } = [];

    public List<(long ChatId, Guid ExceptUserId)> Checks { get; } = [];

    /// <summary>Подмена ошибки advisory-блокировки.</summary>
    public Failure? LockFailure { get; set; }

    /// <summary>Подмена ошибки проверки владения.</summary>
    public Failure? CheckFailure { get; set; }

    /// <summary>Привязывает чат к пользователю в любой из ролей — для проверки «занят».</summary>
    public void Link(long chatId, Guid userId) => _links.Add((chatId, userId));

    public Task<UnitResult<Failure>> AcquireChatLockAsync(
        long chatId,
        CancellationToken cancellationToken = default)
    {
        LockedChats.Add(chatId);

        return Task.FromResult(
            LockFailure is { } failure
                ? UnitResult.Failure(failure)
                : UnitResult.Success<Failure>());
    }

    public Task<Result<bool, Failure>> IsChatLinkedToAnotherUserAsync(
        long chatId,
        Guid exceptUserId,
        CancellationToken cancellationToken = default)
    {
        Checks.Add((chatId, exceptUserId));

        if (CheckFailure is { } failure)
        {
            return Task.FromResult(Result.Failure<bool, Failure>(failure));
        }

        var linked = _links.Any(link =>
            link.ChatId == chatId && link.UserId != exceptUserId);

        return Task.FromResult(Result.Success<bool, Failure>(linked));
    }
}
