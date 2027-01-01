using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.TelegramNotifications;
using BarberSearch.Infrastructure.Postgresql.Audit;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Shared;

namespace BarberSearch.Infrastructure.Postgresql.Repositories;

/// <summary>
/// Репозиторий настроек клиентского Telegram-чата: чтение, поиск по коду привязки и сохранение.
/// </summary>
/// <remarks>
/// <para>
/// Все чтения идут с отслеживанием: обработчик меняет найденный агрегат и вызывает
/// <see cref="UpdateAsync"/>. Ключ агрегата — <c>user_id</c>, а не <c>Entity.Id</c>, поэтому
/// репозиторий не наследует <c>RepositoryBase</c> и имеет свою копию перевода ошибок, как
/// репозиторий настроек барбера.
/// </para>
/// <para>
    /// Конфликт первичного ключа при создании — не <c>500</c>, а <c>409</c> с кодом
    /// <c>clientTelegramSettings.add.uniqueViolation</c>: два первых запроса кода одного
    /// пользователя могут прийти одновременно, и обработчик проигравшего перечитывает строку
    /// победителя и выдаёт новый код.
/// </para>
/// </remarks>
public sealed class ClientTelegramSettingsRepository : IClientTelegramSettingsRepository
{
    private readonly ApplicationDbContext _context;
    private readonly AuditTrail? _auditTrail;

    public ClientTelegramSettingsRepository(
        ApplicationDbContext context,
        AuditTrail? auditTrail = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;
        _auditTrail = auditTrail;
    }

    /// <inheritdoc />
    public async Task<Result<ClientTelegramSettings?, Failure>> FindByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var settings = await _context.ClientTelegramSettings
            .FirstOrDefaultAsync(candidate => candidate.UserId == userId, cancellationToken);

        return settings;
    }

    /// <inheritdoc />
    public async Task<Result<ClientTelegramSettings?, Failure>> FindByTelegramLinkCodeHashAsync(
        string codeHash,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(codeHash))
        {
            return (ClientTelegramSettings?)null;
        }

        // Срок проверяется здесь, а не в вебхуке: поиск по хешу — единственный вход, и
        // просроченный код не должен вернуть настройки, которые можно привязать.
        var settings = await _context.ClientTelegramSettings
            .FirstOrDefaultAsync(
                candidate => candidate.TelegramLinkCodeHash == codeHash
                             && candidate.TelegramLinkCodeExpiresAt != null
                             && candidate.TelegramLinkCodeExpiresAt > now,
                cancellationToken);

        return settings;
    }

    /// <inheritdoc />
    public async Task<UnitResult<Failure>> AddAsync(
        ClientTelegramSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await _context.ClientTelegramSettings.AddAsync(settings, cancellationToken);

        return await SaveChangesAsync(
            ApiErrorCodes.ClientTelegramSettings.AddPrefix,
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<UnitResult<Failure>> UpdateAsync(
        ClientTelegramSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (_context.Entry(settings).State == EntityState.Detached)
        {
            _context.ClientTelegramSettings.Update(settings);
        }

        return await SaveChangesAsync(
            ApiErrorCodes.ClientTelegramSettings.UpdatePrefix,
            cancellationToken);
    }

    /// <summary>
    /// Сохраняет изменения и переводит ошибки ограничений в доменные коды.
    /// </summary>
    private async Task<UnitResult<Failure>> SaveChangesAsync(
        string errorCode,
        CancellationToken cancellationToken)
    {
        _auditTrail?.Capture(_context);

        try
        {
            await _context.SaveChangesAsync(cancellationToken);

            return UnitResult.Success<Failure>();
        }
        catch (DbUpdateConcurrencyException exception)
        {
            _context.ChangeTracker.Clear();

            return UnitResult.Failure(new Failure(Error.Conflict(
                ApiErrorCodes.ConcurrencyConflict(errorCode),
                exception.Message)));
        }
        catch (PostgresException exception)
        {
            _context.ChangeTracker.Clear();

            return UnitResult.Failure(MapPostgresError(exception, errorCode));
        }
        catch (DbUpdateException exception)
        {
            _context.ChangeTracker.Clear();

            return UnitResult.Failure(new Failure(Error.Failure(
                ApiErrorCodes.InternalDatabaseError,
                exception.Message)));
        }
    }

    /// <summary>
    /// Переводит SQLSTATE PostgreSQL в доменную ошибку.
    /// </summary>
    private static Failure MapPostgresError(PostgresException postgres, string errorCode)
        => postgres.SqlState switch
        {
            PostgresErrorCodes.UniqueViolation => new Failure(Error.Conflict(
                ApiErrorCodes.UniqueViolation(errorCode),
                $"Client Telegram settings with the same unique values already exist ({postgres.ConstraintName}).")),

            PostgresErrorCodes.ForeignKeyViolation => new Failure(Error.Conflict(
                ApiErrorCodes.ForeignKeyViolation(errorCode),
                $"A referenced record does not exist ({postgres.ConstraintName}).")),

            PostgresErrorCodes.CheckViolation => new Failure(Error.Validation(
                ApiErrorCodes.CheckViolation(errorCode),
                $"The database rejected the values ({postgres.ConstraintName}).",
                postgres.ColumnName)),

            PostgresErrorCodes.NotNullViolation => new Failure(Error.Validation(
                ApiErrorCodes.NotNullViolation(errorCode),
                $"A required value is missing ({postgres.ColumnName}).",
                postgres.ColumnName)),

            _ => new Failure(Error.Failure(ApiErrorCodes.InternalDatabaseError, postgres.MessageText))
        };
}
