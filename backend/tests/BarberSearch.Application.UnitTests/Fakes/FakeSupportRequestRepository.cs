using System.Reflection;
using BarberSearch.Application.SupportRequests;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.UnitTests.Fakes;

/// <summary>
/// In-memory <see cref="ISupportRequestRepository"/> для тестов обработчиков поддержки.
/// </summary>
/// <remarks>
/// Повторяет то, что важно обработчикам: NotFound при отсутствии, одно активное обращение
/// (частичный индекс), уникальность сообщения при гонке, keyset-порядок очередей, счётчики и
/// удаление по ретенции. Админские строки списка задаются тестом, как у заявок в барберы.
/// </remarks>
public sealed class FakeSupportRequestRepository
    : ISupportRequestRepository, IFakeTransactionParticipant
{
    private readonly Dictionary<Guid, SupportRequest> _requests = [];
    private readonly List<AdminSupportRequestSummaryResponse> _adminRows = [];
    private Dictionary<Guid, SupportRequest>? _snapshot;

    public IReadOnlyCollection<SupportRequest> Requests => _requests.Values;

    public int AddCallCount { get; private set; }

    public int UpdateCallCount { get; private set; }

    public Func<SupportRequest, UnitResult<Failure>>? AddBehavior { get; set; }

    public Func<SupportRequest, UnitResult<Failure>>? UpdateBehavior { get; set; }

    /// <summary>
    /// Подмена чтения по ключу идемпотентности — тест задаёт разные ответы до и после
    /// проигранной вставки.
    /// </summary>
    public Func<Guid, string, Result<SupportRequest, Failure>>? OnGetByIdempotencyKey { get; set; }

    /// <summary>Ответ <see cref="CountAwaitingAsync"/>: сколько обращений ждёт ответа.</summary>
    public int AwaitingCount { get; set; }

    public Failure? CountAwaitingFailure { get; set; }

    public int CountAwaitingCallCount { get; private set; }

    public Action? BeforeCountAwaiting { get; set; }

    public AdminSupportRequestStatus? LastAdminStatus { get; private set; }

    public SupportRequestCursor? LastAdminCursor { get; private set; }

    public int? LastAdminLimit { get; private set; }

    public SupportRequestCursor? LastClientCursor { get; private set; }

    public int? LastClientLimit { get; private set; }

    public DateTimeOffset? LastDeleteCutoff { get; private set; }

    public int DeleteCallCount { get; private set; }

    public void Add(SupportRequest request) => _requests[request.Id] = request;

    public void AddAdminRow(AdminSupportRequestSummaryResponse row) => _adminRows.Add(row);

    public void BeginTransaction()
        => _snapshot = _requests.ToDictionary(entry => entry.Key, entry => Clone(entry.Value));

    public void CommitTransaction() => _snapshot = null;

    public void RollbackTransaction()
    {
        if (_snapshot is null)
        {
            return;
        }

        _requests.Clear();

        foreach (var entry in _snapshot)
        {
            _requests[entry.Key] = entry.Value;
        }

        _snapshot = null;
    }

    public Task<Result<SupportRequest, Failure>> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
        => Task.FromResult<Result<SupportRequest, Failure>>(
            _requests.TryGetValue(id, out var request)
                ? request
                : new Failure(Error.NotFound(
                    ApiErrorCodes.Support.NotFound,
                    $"Support request '{id}' was not found.",
                    id)));

    public Task<Result<SupportRequest, Failure>> GetByIdempotencyKeyAsync(
        Guid userId,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        if (OnGetByIdempotencyKey is { } read)
        {
            return Task.FromResult(read(userId, idempotencyKey));
        }

        var key = SupportRequest.NormalizeIdempotencyKey(idempotencyKey);
        var request = _requests.Values.FirstOrDefault(
            x => x.UserId == userId && x.IdempotencyKey == key);

        if (request is null)
        {
            return Task.FromResult<Result<SupportRequest, Failure>>(new Failure(Error.NotFound(
                ApiErrorCodes.Support.NotFound,
                $"Support request with idempotency key was not found for user '{userId}'.")));
        }

        return Task.FromResult<Result<SupportRequest, Failure>>(request);
    }

    public Task<Result<SupportRequest?, Failure>> GetActiveByUserAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var request = _requests.Values
            .Where(x => x.UserId == userId && x.Status != SupportRequestStatus.Closed)
            .OrderByDescending(x => x.LastMessageAt)
            .ThenByDescending(x => x.Id)
            .FirstOrDefault();

        return Task.FromResult<Result<SupportRequest?, Failure>>(
            Result.Success<SupportRequest?, Failure>(request));
    }

    public Task<Result<bool, Failure>> HasActiveAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
        => Task.FromResult<Result<bool, Failure>>(
            _requests.Values.Any(x =>
                x.UserId == userId && x.Status != SupportRequestStatus.Closed));

    public Task<Result<int, Failure>> CountUnreadForCustomerAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var count = _requests.Values
            .Where(request => request.UserId == userId)
            .SelectMany(request => request.Messages
                .Where(message =>
                    message.Sender == SupportMessageSender.Operator
                    && (request.CustomerLastReadAt is null
                        || message.CreatedAt > request.CustomerLastReadAt.Value))
                .Select(_ => 1))
            .Sum();

        return Task.FromResult<Result<int, Failure>>(count);
    }

    public Task<Result<IReadOnlyList<SupportRequestSummaryResponse>, Failure>> GetClientPageAsync(
        Guid userId,
        SupportRequestCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        LastClientCursor = cursor;
        LastClientLimit = limit;

        if (limit <= 0)
        {
            return Task.FromResult<Result<IReadOnlyList<SupportRequestSummaryResponse>, Failure>>(
                new Failure(Error.Validation(
                    ApiErrorCodes.Support.PageLimitInvalid,
                    "Page limit must be positive.",
                    nameof(limit))));
        }

        IEnumerable<SupportRequest> query = _requests.Values
            .Where(request =>
                request.UserId == userId && request.Status == SupportRequestStatus.Closed);

        if (cursor is { } position)
        {
            query = query.Where(request =>
                request.LastMessageAt < position.LastMessageAt
                || (request.LastMessageAt == position.LastMessageAt
                    && request.Id.CompareTo(position.Id) < 0));
        }

        var rows = query
            .OrderByDescending(request => request.LastMessageAt)
            .ThenByDescending(request => request.Id)
            .Take(limit)
            .Select(request =>
            {
                var lastMessage = request.LastMessage();

                return new SupportRequestSummaryResponse(
                    request.Id,
                    request.Topic,
                    request.Status,
                    request.CreatedAt,
                    request.LastMessageAt,
                    request.ClosedAt,
                    SupportRequestMapper.Preview(lastMessage?.Body),
                    lastMessage?.Sender ?? SupportMessageSender.Customer);
            })
            .ToList();

        return Task.FromResult<Result<IReadOnlyList<SupportRequestSummaryResponse>, Failure>>(rows);
    }

    public Task<Result<IReadOnlyList<AdminSupportRequestSummaryResponse>, Failure>> GetAdminPageAsync(
        AdminSupportRequestStatus status,
        SupportRequestCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        LastAdminStatus = status;
        LastAdminCursor = cursor;
        LastAdminLimit = limit;

        if (limit <= 0)
        {
            return Task.FromResult<Result<IReadOnlyList<AdminSupportRequestSummaryResponse>, Failure>>(
                new Failure(Error.Validation(
                    ApiErrorCodes.Support.PageLimitInvalid,
                    "Page limit must be positive.",
                    nameof(limit))));
        }

        IEnumerable<AdminSupportRequestSummaryResponse> query = _adminRows;

        query = status switch
        {
            AdminSupportRequestStatus.Awaiting =>
                query.Where(row => row.Status == SupportRequestStatus.AwaitingSupport),
            AdminSupportRequestStatus.Waiting =>
                query.Where(row => row.Status == SupportRequestStatus.AwaitingCustomer),
            AdminSupportRequestStatus.Closed =>
                query.Where(row => row.Status == SupportRequestStatus.Closed),
            _ => query
        };

        var ascending = status == AdminSupportRequestStatus.Awaiting;

        if (cursor is { } position)
        {
            query = ascending
                ? query.Where(row =>
                    row.LastMessageAt > position.LastMessageAt
                    || (row.LastMessageAt == position.LastMessageAt
                        && row.Id.CompareTo(position.Id) > 0))
                : query.Where(row =>
                    row.LastMessageAt < position.LastMessageAt
                    || (row.LastMessageAt == position.LastMessageAt
                        && row.Id.CompareTo(position.Id) < 0));
        }

        var rows = (ascending
                ? query.OrderBy(row => row.LastMessageAt).ThenBy(row => row.Id)
                : query.OrderByDescending(row => row.LastMessageAt)
                    .ThenByDescending(row => row.Id))
            .Take(limit)
            .ToList();

        return Task.FromResult<
            Result<IReadOnlyList<AdminSupportRequestSummaryResponse>, Failure>>(rows);
    }

    public Task<Result<int, Failure>> CountAwaitingAsync(
        CancellationToken cancellationToken = default)
    {
        CountAwaitingCallCount++;
        BeforeCountAwaiting?.Invoke();

        return Task.FromResult(CountAwaitingFailure is { } failure
            ? Result.Failure<int, Failure>(failure)
            : Result.Success<int, Failure>(AwaitingCount));
    }

    public Task<UnitResult<Failure>> AddAsync(
        SupportRequest request,
        CancellationToken cancellationToken = default)
    {
        AddCallCount++;

        if (AddBehavior is { } behavior)
        {
            return Task.FromResult(behavior(request));
        }

        // Аналог частичного уникального индекса ux_support_requests_active_user.
        var duplicateKey = request.IdempotencyKey is not null
            && _requests.Values.Any(other =>
                other.Id != request.Id
                && other.UserId == request.UserId
                && other.IdempotencyKey == request.IdempotencyKey);

        if (duplicateKey
            || _requests.Values.Any(other =>
                other.Id != request.Id
                && other.UserId == request.UserId
                && other.Status != SupportRequestStatus.Closed))
        {
            return Task.FromResult(UnitResult.Failure<Failure>(new Failure(Error.Conflict(
                ApiErrorCodes.Support.AddUniqueViolation,
                "An active support request already exists for this user."))));
        }

        _requests[request.Id] = request;

        return Task.FromResult(UnitResult.Success<Failure>());
    }

    public Task<UnitResult<Failure>> UpdateAsync(
        SupportRequest request,
        CancellationToken cancellationToken = default)
    {
        UpdateCallCount++;

        if (UpdateBehavior is { } behavior)
        {
            return Task.FromResult(behavior(request));
        }

        _requests[request.Id] = request;

        return Task.FromResult(UnitResult.Success<Failure>());
    }

    public Task<int> DeleteClosedBeforeAsync(
        DateTimeOffset cutoff,
        CancellationToken cancellationToken = default)
    {
        DeleteCallCount++;
        LastDeleteCutoff = cutoff;

        var toDelete = _requests.Values
            .Where(request =>
                request.Status == SupportRequestStatus.Closed
                && request.ClosedAt != null
                && request.ClosedAt < cutoff)
            .Select(request => request.Id)
            .ToList();

        foreach (var id in toDelete)
        {
            _requests.Remove(id);
        }

        return Task.FromResult(toDelete.Count);
    }

    private static SupportRequest Clone(SupportRequest request)
    {
        var memberwiseClone = typeof(object).GetMethod(
            "MemberwiseClone",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        var clone = (SupportRequest)memberwiseClone.Invoke(request, null)!;
        var messagesField = typeof(SupportRequest).GetField(
            "_messages",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var messages = (List<SupportMessage>)messagesField.GetValue(request)!;
        messagesField.SetValue(clone, new List<SupportMessage>(messages));

        return clone;
    }
}
