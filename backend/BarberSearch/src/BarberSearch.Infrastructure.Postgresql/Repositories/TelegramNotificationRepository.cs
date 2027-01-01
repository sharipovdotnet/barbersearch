using System.Data;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain;
using BarberSearch.Domain.TelegramNotifications;
using BarberSearch.Infrastructure.Postgresql.Audit;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Shared;

namespace BarberSearch.Infrastructure.Postgresql.Repositories;

/// <summary>
/// Репозиторий очереди Telegram-уведомлений: вставка с дедупликацией, пачка доставки и уборка.
/// </summary>
/// <remarks>
/// <para>
/// Вставка идёт сырым <c>INSERT … ON CONFLICT DO NOTHING</c>: дедупликацию держит уникальный
/// индекс <c>ux_telegram_notifications_booking_id</c> по тройке <c>(booking_id, kind, start_at)</c>,
/// а EF Core не умеет выразить «не падать на конфликте». Метод возвращает <c>false</c>, если
/// такое уведомление уже есть.
/// </para>
/// <para>
/// Пачка доставки <b>забирается</b> условным <c>UPDATE … RETURNING</c> с
/// <c>FOR UPDATE SKIP LOCKED</c>: строки получают аренду, и второй экземпляр приложения их
/// уже не выберет. Строки меняются обработчиком и сохраняются <see cref="UpdateAsync"/>,
/// который перезаписывает аренду результатом перехода.
/// </para>
/// </remarks>
public sealed class TelegramNotificationRepository
    : RepositoryBase<TelegramNotification>, ITelegramNotificationRepository
{
    /// <summary>
    /// Префикс кодов вставки строки очереди.
    /// </summary>
    private const string ADD_ERROR_PREFIX = "telegramNotification.add";

    /// <summary>
    /// Префикс кодов изменения строки очереди.
    /// </summary>
    private const string UPDATE_ERROR_PREFIX = "telegramNotification.update";

    /// <summary>
    /// Аренда захваченной строки доставки: пять минут — запас на медленную сеть и паузу GC.
    /// </summary>
    internal static readonly TimeSpan CLAIM_LEASE = TimeSpan.FromMinutes(5);

    public TelegramNotificationRepository(
        ApplicationDbContext context,
        AuditTrail? auditTrail = null)
        : base(context, auditTrail)
    {
    }

    /// <inheritdoc />
    public async Task<Result<bool, Failure>> TryAddAsync(
        TelegramNotification notification,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);

        try
        {
            var inserted = await Context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                 INSERT INTO telegram_notifications (
                     id, user_id, kind, booking_id, start_at, salon_name, barber_name,
                     service_name, salon_time_zone_id, delivery, delivery_attempts,
                     next_attempt_at, last_error, created_at, updated_at)
                 VALUES (
                     {notification.Id}, {notification.UserId}, {notification.Kind.ToString()},
                     {notification.BookingId}, {notification.StartAt},
                     {notification.SalonName}, {notification.BarberName},
                     {notification.ServiceName}, {notification.SalonTimeZoneId},
                     {notification.Delivery.ToString()}, {notification.DeliveryAttempts},
                     {notification.NextAttemptAt}, {notification.LastError},
                     {notification.CreatedAt}, {notification.UpdatedAt})
                 ON CONFLICT DO NOTHING
                 """,
                cancellationToken);

            return inserted > 0;
        }
        catch (PostgresException exception)
        {
            return MapPostgresError(exception, ADD_ERROR_PREFIX);
        }
        catch (NpgsqlException)
        {
            // Текст исключения Npgsql может содержать параметры команды, а в них — снимок
            // салона и мастера; наружу отдаём стабильный внутренний код.
            return new Failure(Error.Failure(
                ApiErrorCodes.InternalDatabaseError,
                "The Telegram notification could not be saved."));
        }
    }

    /// <inheritdoc />
    public Task<UnitResult<Failure>> UpdateAsync(
        TelegramNotification notification,
        CancellationToken cancellationToken = default)
        => SaveGraphAsync(notification, UPDATE_ERROR_PREFIX, cancellationToken);

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<TelegramNotification>, Failure>> GetPendingForDeliveryAsync(
        DateTimeOffset now,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        var limit = batchSize > 0
            ? batchSize
            : TelegramNotificationsOptions.DEFAULT_BATCH_SIZE;
        var leaseUntil = now.Add(CLAIM_LEASE);

        var ids = await ClaimBatchAsync(now, leaseUntil, limit, cancellationToken);

        if (ids.Count == 0)
        {
            return Array.Empty<TelegramNotification>();
        }

        var rows = await Context.TelegramNotifications
            .Where(notification => ids.Contains(notification.Id))
            .OrderBy(notification => notification.CreatedAt)
            .ThenBy(notification => notification.Id)
            .ToListAsync(cancellationToken);

        return rows;
    }

    /// <inheritdoc />
    public async Task<Result<int, Failure>> DeleteOlderThanAsync(
        DateTimeOffset cutoff,
        CancellationToken cancellationToken = default)
    {
        var deleted = await Context.TelegramNotifications
            .Where(notification => notification.CreatedAt < cutoff)
            .ExecuteDeleteAsync(cancellationToken);

        DetachTracked(notification => notification.CreatedAt < cutoff);

        return deleted;
    }

    /// <summary>
    /// Захватывает пачку ожидающих строк и возвращает их идентификаторы.
    /// </summary>
    private async Task<List<Guid>> ClaimBatchAsync(
        DateTimeOffset now,
        DateTimeOffset leaseUntil,
        int limit,
        CancellationToken cancellationToken)
    {
        var connection = Context.Database.GetDbConnection();

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE telegram_notifications
            SET next_attempt_at = @lease_until,
                updated_at = @now
            WHERE id IN (
                SELECT id
                FROM telegram_notifications
                WHERE delivery = @pending
                  AND delivery_attempts < @max_attempts
                  AND (next_attempt_at IS NULL OR next_attempt_at <= @now)
                ORDER BY created_at
                LIMIT @batch_size
                FOR UPDATE SKIP LOCKED)
            RETURNING id
            """;

        command.Parameters.Add(new NpgsqlParameter<string>(
            "pending",
            TelegramNotificationDelivery.Pending.ToString()));
        command.Parameters.Add(new NpgsqlParameter<int>(
            "max_attempts",
            Constants.MAX_NOTIFICATION_DELIVERY_ATTEMPTS));
        command.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("now", now));
        command.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("lease_until", leaseUntil));
        command.Parameters.Add(new NpgsqlParameter<int>("batch_size", limit));

        var ids = new List<Guid>(limit);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }
}
