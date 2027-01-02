using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Domain;
using BarberSearch.Domain.TelegramNotifications;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.UnitTests.Fakes;

/// <summary>
/// In-memory <see cref="ITelegramNotificationRepository"/> для тестов обработчиков.
/// </summary>
/// <remarks>
/// <see cref="TryAddAsync"/> повторяет уникальный индекс по тройке
/// <c>(booking_id, kind, start_at)</c>: повтор того же вида для того же визита и того же
/// времени возвращает <c>false</c>. Выборка доставки повторяет фильтр SQL: <c>Pending</c>,
/// не исчерпанный бюджет попыток и наступившее <c>next_attempt_at</c>.
/// </remarks>
public sealed class FakeTelegramNotificationRepository : ITelegramNotificationRepository
{
    private readonly List<TelegramNotification> _items = [];

    public IReadOnlyList<TelegramNotification> Items => _items;

    public int AddCalls { get; private set; }

    public int UpdateCalls { get; private set; }

    public int PendingCalls { get; private set; }

    public int? LastBatchSize { get; private set; }

    public DateTimeOffset? LastPendingNow { get; private set; }

    public DateTimeOffset? LastDeleteCutoff { get; private set; }

    /// <summary>Подмена поведения вставки — для проверки ошибки хранилища.</summary>
    public Func<TelegramNotification, UnitResult<Failure>>? OnAdd { get; set; }

    /// <summary>Подмена ошибки выборки доставки.</summary>
    public Failure? PendingFailure { get; set; }

    /// <summary>Подмена ошибки сохранения перехода доставки.</summary>
    public Failure? UpdateFailure { get; set; }

    /// <summary>Подмена ошибки уборки.</summary>
    public Failure? DeleteFailure { get; set; }

    public void Seed(TelegramNotification notification) => _items.Add(notification);

    public Task<Result<bool, Failure>> TryAddAsync(
        TelegramNotification notification,
        CancellationToken cancellationToken = default)
    {
        AddCalls++;

        if (OnAdd is not null)
        {
            return Task.FromResult(Result.Failure<bool, Failure>(OnAdd(notification).Error));
        }

        if (_items.Any(candidate =>
                candidate.BookingId == notification.BookingId
                && candidate.Kind == notification.Kind
                && candidate.StartAt == notification.StartAt))
        {
            return Task.FromResult(Result.Success<bool, Failure>(false));
        }

        _items.Add(notification);

        return Task.FromResult(Result.Success<bool, Failure>(true));
    }

    public Task<Result<IReadOnlyList<TelegramNotification>, Failure>> GetPendingForDeliveryAsync(
        DateTimeOffset now,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        PendingCalls++;
        LastPendingNow = now;
        LastBatchSize = batchSize;

        if (PendingFailure is { } failure)
        {
            return Task.FromResult(
                Result.Failure<IReadOnlyList<TelegramNotification>, Failure>(failure));
        }

        IReadOnlyList<TelegramNotification> rows = _items
            .Where(notification =>
                notification.Delivery == TelegramNotificationDelivery.Pending
                && notification.DeliveryAttempts < Constants.MAX_NOTIFICATION_DELIVERY_ATTEMPTS
                && (notification.NextAttemptAt is null || notification.NextAttemptAt <= now))
            .OrderBy(notification => notification.CreatedAt)
            .ThenBy(notification => notification.Id)
            .Take(batchSize)
            .ToList();

        return Task.FromResult(
            Result.Success<IReadOnlyList<TelegramNotification>, Failure>(rows));
    }

    public Task<UnitResult<Failure>> UpdateAsync(
        TelegramNotification notification,
        CancellationToken cancellationToken = default)
    {
        UpdateCalls++;

        if (UpdateFailure is { } failure)
        {
            return Task.FromResult(UnitResult.Failure(failure));
        }

        return Task.FromResult(UnitResult.Success<Failure>());
    }

    public Task<Result<int, Failure>> DeleteOlderThanAsync(
        DateTimeOffset cutoff,
        CancellationToken cancellationToken = default)
    {
        LastDeleteCutoff = cutoff;

        if (DeleteFailure is { } failure)
        {
            return Task.FromResult(Result.Failure<int, Failure>(failure));
        }

        var removed = _items.RemoveAll(notification => notification.CreatedAt < cutoff);

        return Task.FromResult(Result.Success<int, Failure>(removed));
    }
}
