using BarberSearch.Application.Notifications;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.UnitTests.Fakes;

/// <summary>
/// In-memory журнал обработанных обновлений Telegram: повторный <c>update_id</c> возвращает
/// <c>false</c>, как и таблица <c>telegram_updates</c> с уникальным ключом.
/// </summary>
public sealed class FakeTelegramUpdateRepository : ITelegramUpdateRepository
{
    private readonly HashSet<long> _registered = [];

    /// <summary>Идентификаторы, которые уже были обработаны.</summary>
    public IReadOnlyCollection<long> Registered => _registered;

    /// <summary>
    /// Подмена регистрации: тест проверяет, что ошибка репозитория не превращается в успех.
    /// </summary>
    public Func<long, DateTimeOffset, Result<bool, Failure>>? TryRegisterBehavior { get; set; }

    /// <summary>
    /// Заранее помечает обновление обработанным — для сценария повторного вебхука.
    /// </summary>
    public void Register(long updateId) => _registered.Add(updateId);

    public Task<Result<bool, Failure>> TryRegisterAsync(
        long updateId,
        DateTimeOffset receivedAt,
        CancellationToken cancellationToken = default)
    {
        if (TryRegisterBehavior is { } behavior)
        {
            return Task.FromResult(behavior(updateId, receivedAt));
        }

        return Task.FromResult<Result<bool, Failure>>(_registered.Add(updateId));
    }
}
