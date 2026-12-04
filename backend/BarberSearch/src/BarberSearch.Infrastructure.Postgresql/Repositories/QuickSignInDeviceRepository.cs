using BarberSearch.Application.QuickSignIn;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.QuickSignIn;
using BarberSearch.Infrastructure.Postgresql.Audit;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Shared;

namespace BarberSearch.Infrastructure.Postgresql.Repositories;

/// <summary>
/// Репозиторий привязок устройств для входа по 4-значному коду.
/// </summary>
/// <remarks>
/// <para>
/// Транзакцию держит <c>IUnitOfWork</c> обработчика: репозиторий не открывает и не фиксирует
/// её сам (R-15). Все вызовы внутри операции идут по тому же scoped <c>DbContext</c>.
/// </para>
/// <para>
/// Разблокировка и отзыв читают строку <c>FOR UPDATE</c>: без блокировки параллельные неудачи
/// прочитали бы одно и то же значение счётчика и оставили <c>1</c> вместо трёх.
/// Регистрация сериализуется advisory-блокировкой пользователя, потому что строки может
/// ещё не быть.
/// </para>
/// <para>
/// Ключ устройства, код и хеши в журнал не попадают: в сообщениях есть только
/// <c>device_id</c>.
/// </para>
/// </remarks>
public sealed class QuickSignInDeviceRepository
    : RepositoryBase<QuickSignInDevice>, IQuickSignInDeviceRepository
{
    /// <summary>
    /// Префикс кода ошибки обновления привязки; к нему добавляется суффикс из фабрик базы.
    /// </summary>
    private const string UPDATE_PREFIX = "quickSignIn.device.update";

    public QuickSignInDeviceRepository(
        ApplicationDbContext context,
        AuditTrail? auditTrail = null)
        : base(context, auditTrail)
    {
    }

    /// <inheritdoc />
    public async Task<Result<QuickSignInDevice?, Failure>> FindByDeviceIdAsync(
        Guid deviceId,
        CancellationToken cancellationToken = default)
        => await Context.QuickSignInDevices
            .FirstOrDefaultAsync(device => device.DeviceId == deviceId, cancellationToken);

    /// <inheritdoc />
    public async Task<Result<QuickSignInDevice?, Failure>> FindByDeviceIdForUpdateAsync(
        Guid deviceId,
        CancellationToken cancellationToken = default)
        // Сырой SQL намеренно не композируется с LINQ: FOR UPDATE должен остаться в конце
        // запроса, а EF Core добавил бы свои условия после него.
        => await Context.QuickSignInDevices
            .FromSqlInterpolated(
                $"SELECT * FROM quick_sign_in_devices WHERE device_id = {deviceId} FOR UPDATE")
            .FirstOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<Result<int, Failure>> CountActiveByUserAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
        => await Context.QuickSignInDevices
            .CountAsync(
                device => device.UserId == userId && device.RevokedAt == null,
                cancellationToken);

    /// <inheritdoc />
    public async Task<UnitResult<Failure>> AddAsync(
        QuickSignInDevice device,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);

        try
        {
            await Context.QuickSignInDevices.AddAsync(device, cancellationToken);
            await Context.SaveChangesAsync(cancellationToken);

            return UnitResult.Success<Failure>();
        }
        catch (PostgresException exception)
            when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // Гонка двух пользователей на один device_id: advisory-блокировка взята по user_id,
            // поэтому решает глобальный уникальный индекс ux_quick_sign_in_devices_device_id.
            Context.ChangeTracker.Clear();

            return UnitResult.Failure(new Failure(Error.Conflict(
                ApiErrorCodes.QuickSignIn.DeviceTaken,
                "The device is already registered to another account.")));
        }
        catch (DbUpdateException exception)
        {
            Context.ChangeTracker.Clear();

            return UnitResult.Failure(exception.InnerException is PostgresException postgres
                ? MapPostgresError(postgres, UPDATE_PREFIX)
                : new Failure(Error.Failure(
                    ApiErrorCodes.InternalDatabaseError,
                    "The quick sign-in device could not be saved.")));
        }
    }

    /// <inheritdoc />
    public async Task<UnitResult<Failure>> UpdateAsync(
        QuickSignInDevice device,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);

        return await SaveGraphAsync(device, UPDATE_PREFIX, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<UnitResult<Failure>> RevokeAllForUserAsync(
        Guid userId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var devices = await Context.QuickSignInDevices
            .Where(device => device.UserId == userId && device.RevokedAt == null)
            .ToListAsync(cancellationToken);

        foreach (var device in devices)
        {
            // Revoke идемпотентен: уже отозванные строки сюда не попадают по условию выше.
            var revoked = device.Revoke(now);
            if (revoked.IsFailure)
            {
                return revoked.Error;
            }
        }

        return await SaveChangesAsync(UPDATE_PREFIX, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<UnitResult<Failure>> AcquireUserLockAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        // Транзакционная блокировка по стабильному хешу пользователя: две параллельные
        // регистрации одного аккаунта выполняются по очереди, поэтому проверка предела
        // активных привязок не проигрывает гонку. Блокировка живёт до конца транзакции
        // IUnitOfWork — репозиторий её не открывает и не закрывает (R-15).
        await Context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({userId}::text, 0))",
            cancellationToken);

        return UnitResult.Success<Failure>();
    }
}
