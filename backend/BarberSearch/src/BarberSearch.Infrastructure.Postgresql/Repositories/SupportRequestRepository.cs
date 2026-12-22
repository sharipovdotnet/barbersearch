using BarberSearch.Application.Common;
using BarberSearch.Application.SupportRequests;
using BarberSearch.Application.SupportRequests.Admin;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Infrastructure.Postgresql.Audit;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using Shared;

namespace BarberSearch.Infrastructure.Postgresql.Repositories;

/// <summary>
/// Репозиторий агрегата <see cref="SupportRequest"/>.
/// </summary>
/// <remarks>
/// <para>
/// Запись идёт через доменные методы и <c>SaveChanges</c>: ограничения БД (частичный
/// уникальный индекс активного обращения, уникальность <c>client_message_id</c>, check-длины)
/// превращаются в <see cref="Failure"/> силами <see cref="RepositoryBase"/>.
/// </para>
/// <para>
/// Обращения и сообщения <b>не</b> входят в allowlist <c>audit_log</c>: переписка — PII,
/// дублировать её в журнал нельзя. <see cref="AuditTrail"/> передаётся только ради чужих
/// изменений в том же <c>SaveChanges</c> и поддержку не аудирует.
/// </para>
/// </remarks>
public sealed class SupportRequestRepository
    : RepositoryBase<SupportRequest>, ISupportRequestRepository
{
    public SupportRequestRepository(
        ApplicationDbContext context,
        AuditTrail? auditTrail = null)
        : base(context, auditTrail)
    {
    }

    /// <inheritdoc />
    public async Task<Result<SupportRequest, Failure>> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var request = await Context.SupportRequests
            .Include(x => x.Messages)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (request is null)
        {
            return new Failure(Error.NotFound(
                ApiErrorCodes.Support.NotFound,
                $"Support request '{id}' was not found.",
                id));
        }

        return request;
    }

    /// <inheritdoc />
    public async Task<Result<SupportRequest, Failure>> GetByIdempotencyKeyAsync(
        Guid userId,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var key = SupportRequest.NormalizeIdempotencyKey(idempotencyKey);

        // Поиск скоупится владельцем: чужое обращение по ключу не читается. Сообщения нужны
        // для сверки первого сообщения при повторе; закрытое обращение тоже возвращается.
        var request = await Context.SupportRequests
            .AsNoTracking()
            .Include(x => x.Messages)
            .FirstOrDefaultAsync(
                x => x.UserId == userId && x.IdempotencyKey == key,
                cancellationToken);

        if (request is null)
        {
            return new Failure(Error.NotFound(
                ApiErrorCodes.Support.NotFound,
                $"Support request with idempotency key was not found for user '{userId}'."));
        }

        return request;
    }

    /// <inheritdoc />
    public async Task<Result<SupportRequest?, Failure>> GetActiveByUserAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var request = await Context.SupportRequests
            .AsNoTracking()
            .Include(x => x.Messages)
            .Where(x => x.UserId == userId && x.Status != SupportRequestStatus.Closed)
            .FirstOrDefaultAsync(cancellationToken);

        return Result.Success<SupportRequest?, Failure>(request);
    }

    /// <inheritdoc />
    public async Task<Result<bool, Failure>> HasActiveAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        // Частичный индекс ux_support_requests_active_user обслуживает ровно этот предикат.
        var exists = await Context.SupportRequests
            .AsNoTracking()
            .AnyAsync(
                x => x.UserId == userId && x.Status != SupportRequestStatus.Closed,
                cancellationToken);

        return exists;
    }

    /// <inheritdoc />
    public async Task<Result<int, Failure>> CountUnreadForCustomerAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var count = await Context.SupportMessages
            .AsNoTracking()
            .Where(message =>
                message.Sender == SupportMessageSender.Operator
                && message.Request.UserId == userId
                && (message.Request.CustomerLastReadAt == null
                    || message.CreatedAt > message.Request.CustomerLastReadAt.Value))
            .CountAsync(cancellationToken);

        return count;
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<SupportRequestSummaryResponse>, Failure>> GetClientPageAsync(
        Guid userId,
        SupportRequestCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            return new Failure(Error.Validation(
                ApiErrorCodes.Support.PageLimitInvalid,
                Messages.PAGE_LIMIT_NOT_POSITIVE,
                nameof(limit)));
        }

        var query = Context.SupportRequests
            .AsNoTracking()
            .Where(request =>
                request.UserId == userId
                && request.Status == SupportRequestStatus.Closed);

        if (cursor is { } position)
        {
            query = query.Where(request =>
                request.LastMessageAt < position.LastMessageAt
                || (request.LastMessageAt == position.LastMessageAt
                    && request.Id.CompareTo(position.Id) < 0));
        }

        var rows = await query
            .OrderByDescending(request => request.LastMessageAt)
            .ThenByDescending(request => request.Id)
            .Take(limit)
            .Select(request => new ClientSummaryRow(
                request.Id,
                request.Topic,
                request.Status,
                request.CreatedAt,
                request.LastMessageAt,
                request.ClosedAt,
                request.Messages
                    .OrderByDescending(message => message.CreatedAt)
                    .ThenByDescending(message => message.Id)
                    .Select(message => message.Body)
                    .FirstOrDefault(),
                request.Messages
                    .OrderByDescending(message => message.CreatedAt)
                    .ThenByDescending(message => message.Id)
                    .Select(message => (SupportMessageSender?)message.Sender)
                    .FirstOrDefault()))
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(row => new SupportRequestSummaryResponse(
                row.Id,
                row.Topic,
                row.Status,
                row.CreatedAt,
                row.LastMessageAt,
                row.ClosedAt,
                SupportRequestMapper.Preview(row.LastMessageBody),
                row.LastMessageSender ?? SupportMessageSender.Customer))
            .ToList();

        return Result.Success<IReadOnlyList<SupportRequestSummaryResponse>, Failure>(items);
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<AdminSupportRequestSummaryResponse>, Failure>> GetAdminPageAsync(
        AdminSupportRequestStatus status,
        SupportRequestCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            return new Failure(Error.Validation(
                ApiErrorCodes.Support.PageLimitInvalid,
                Messages.PAGE_LIMIT_NOT_POSITIVE,
                nameof(limit)));
        }

        var ascending = status == AdminSupportRequestStatus.Awaiting;

        var query = Context.SupportRequests.AsNoTracking();

        query = status switch
        {
            AdminSupportRequestStatus.Awaiting =>
                query.Where(request => request.Status == SupportRequestStatus.AwaitingSupport),
            AdminSupportRequestStatus.Waiting =>
                query.Where(request => request.Status == SupportRequestStatus.AwaitingCustomer),
            AdminSupportRequestStatus.Closed =>
                query.Where(request => request.Status == SupportRequestStatus.Closed),
            _ => query
        };

        if (cursor is { } position)
        {
            query = ascending
                ? query.Where(request =>
                    request.LastMessageAt > position.LastMessageAt
                    || (request.LastMessageAt == position.LastMessageAt
                        && request.Id.CompareTo(position.Id) > 0))
                : query.Where(request =>
                    request.LastMessageAt < position.LastMessageAt
                    || (request.LastMessageAt == position.LastMessageAt
                        && request.Id.CompareTo(position.Id) < 0));
        }

        var ordered = ascending
            ? query.OrderBy(request => request.LastMessageAt).ThenBy(request => request.Id)
            : query.OrderByDescending(request => request.LastMessageAt)
                .ThenByDescending(request => request.Id);

        var customers = Context.Users
            .AsNoTracking()
            .Select(user => new
            {
                user.Id,
                user.FirstName,
                user.LastName,
                Email = (string)user.Email,
                user.Role
            });

        var rows = await (
                from request in ordered
                join customer in customers on request.UserId equals customer.Id
                select new
                {
                    Request = request,
                    customer.Id,
                    customer.FirstName,
                    customer.LastName,
                    customer.Email,
                    customer.Role,
                    LastMessageBody = request.Messages
                        .OrderByDescending(message => message.CreatedAt)
                        .ThenByDescending(message => message.Id)
                        .Select(message => message.Body)
                        .FirstOrDefault(),
                    LastMessageSender = request.Messages
                        .OrderByDescending(message => message.CreatedAt)
                        .ThenByDescending(message => message.Id)
                        .Select(message => (SupportMessageSender?)message.Sender)
                        .FirstOrDefault(),
                    LastCustomerMessageAt = request.Messages
                        .Where(message => message.Sender == SupportMessageSender.Customer)
                        .Max(message => (DateTimeOffset?)message.CreatedAt)
                })
            .Take(limit)
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(row =>
            {
                var hasUnread = row.LastCustomerMessageAt is { } lastCustomerMessageAt
                    && (row.Request.OperatorLastReadAt is null
                        || lastCustomerMessageAt > row.Request.OperatorLastReadAt.Value);

                return new AdminSupportRequestSummaryResponse(
                    row.Request.Id,
                    row.Request.Topic,
                    row.Request.Status,
                    row.Request.CreatedAt,
                    row.Request.LastMessageAt,
                    hasUnread,
                    SupportRequestMapper.Preview(row.LastMessageBody),
                    row.LastMessageSender ?? SupportMessageSender.Customer,
                    new AdminSupportCustomerResponse(
                        row.Id,
                        row.Email,
                        SupportRequestAdminMapper.FullName(
                            row.FirstName,
                            row.LastName,
                            row.Email),
                        row.Role));
            })
            .ToList();

        return Result.Success<IReadOnlyList<AdminSupportRequestSummaryResponse>, Failure>(items);
    }

    /// <inheritdoc />
    public async Task<Result<int, Failure>> CountAwaitingAsync(
        CancellationToken cancellationToken = default)
    {
        var count = await Context.SupportRequests
            .AsNoTracking()
            .CountAsync(
                request => request.Status == SupportRequestStatus.AwaitingSupport,
                cancellationToken);

        return count;
    }

    /// <inheritdoc />
    public async Task<UnitResult<Failure>> AddAsync(
        SupportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await Context.SupportRequests.AddAsync(request, cancellationToken);

        // Гонка двух POST ловится частичным индексом ux_support_requests_active_user:
        // обработчик переводит support.add.uniqueViolation в support.request.alreadyActive.
        return await SaveChangesAsync(ApiErrorCodes.Support.AddPrefix, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<UnitResult<Failure>> UpdateAsync(
        SupportRequest request,
        CancellationToken cancellationToken = default)
        => await SaveGraphAsync(request, ApiErrorCodes.Support.UpdatePrefix, cancellationToken);

    /// <inheritdoc />
    public async Task<int> DeleteClosedBeforeAsync(
        DateTimeOffset cutoff,
        CancellationToken cancellationToken = default)
    {
        // ExecuteDelete идёт мимо change tracker; сообщения уходят каскадом на уровне БД.
        // Снимаем ровно те обращения, что попали под предикат cutoff.
        var deleted = await Context.SupportRequests
            .Where(request =>
                request.Status == SupportRequestStatus.Closed
                && request.ClosedAt != null
                && request.ClosedAt < cutoff)
            .ExecuteDeleteAsync(cancellationToken);

        DetachTracked(request =>
            request.Status == SupportRequestStatus.Closed
            && request.ClosedAt != null
            && request.ClosedAt < cutoff);

        return deleted;
    }

    private sealed record ClientSummaryRow(
        Guid Id,
        SupportTopic Topic,
        SupportRequestStatus Status,
        DateTimeOffset CreatedAt,
        DateTimeOffset LastMessageAt,
        DateTimeOffset? ClosedAt,
        string? LastMessageBody,
        SupportMessageSender? LastMessageSender);
}
