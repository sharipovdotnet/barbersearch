using System.Net;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Support;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Подменённый клиент поддержки: записывает вызовы, а ответы и сбои задаются делегатами.
/// </summary>
/// <remarks>
/// Тот же приём, что у подменных клиентов других экранов: проверяется поведение
/// ViewModel, а не HTTP. Курсор истории записывается как есть — он непрозрачен.
/// </remarks>
internal sealed class FakeSupportApi : ISupportApi
{
    public int ActiveCalls { get; private set; }

    public List<string?> RequestCursors { get; } = [];

    public List<int> RequestPageSizes { get; } = [];

    public List<Guid> GetRequestCalls { get; } = [];

    public List<CreateSupportRequestRequest> CreateCalls { get; } = [];

    public List<SendSupportCall> SendCalls { get; } = [];

    public List<Guid> MarkReadCalls { get; } = [];

    public Func<CancellationToken, Task<SupportRequestDetailResponse?>> Active { get; set; } =
        _ => Task.FromResult<SupportRequestDetailResponse?>(null);

    public Func<string?, int, CancellationToken, Task<PagedResponse<SupportRequestSummaryResponse>>> Requests
    { get; set; } = (_, _, _) => Task.FromResult(
        new PagedResponse<SupportRequestSummaryResponse>([], null));

    public Func<CreateSupportRequestRequest, CancellationToken, Task<SupportRequestDetailResponse>> Create
    { get; set; } = (_, _) => Task.FromException<SupportRequestDetailResponse>(
        new InvalidOperationException("Создание обращения не задано в тесте."));

    public Func<Guid, CancellationToken, Task<SupportRequestDetailResponse>> Request { get; set; } =
        (_, _) => Task.FromException<SupportRequestDetailResponse>(
            new InvalidOperationException("Чтение обращения не задано в тесте."));

    public Func<Guid, SendSupportMessageRequest, CancellationToken, Task<SupportMessageResponse>> Send
    { get; set; } = (_, _, _) => Task.FromException<SupportMessageResponse>(
        new InvalidOperationException("Отправка сообщения не задана в тесте."));

    public Func<Guid, CancellationToken, Task> MarkRead { get; set; } = (_, _) => Task.CompletedTask;

    public Task<SupportRequestDetailResponse?> GetActiveRequestAsync(
        CancellationToken cancellationToken = default)
    {
        ActiveCalls++;

        return Active(cancellationToken);
    }

    public Task<PagedResponse<SupportRequestSummaryResponse>> GetRequestsAsync(
        string? cursor = null,
        int pageSize = SupportText.HistoryPageSize,
        CancellationToken cancellationToken = default)
    {
        RequestCursors.Add(cursor);
        RequestPageSizes.Add(pageSize);

        return Requests(cursor, pageSize, cancellationToken);
    }

    public Task<SupportRequestDetailResponse> CreateRequestAsync(
        CreateSupportRequestRequest request,
        CancellationToken cancellationToken = default)
    {
        CreateCalls.Add(request);

        return Create(request, cancellationToken);
    }

    public Task<SupportRequestDetailResponse> GetRequestAsync(
        Guid requestId,
        CancellationToken cancellationToken = default)
    {
        GetRequestCalls.Add(requestId);

        return Request(requestId, cancellationToken);
    }

    public Task<SupportMessageResponse> SendMessageAsync(
        Guid requestId,
        SendSupportMessageRequest request,
        CancellationToken cancellationToken = default)
    {
        SendCalls.Add(new SendSupportCall(requestId, request.Body, request.ClientMessageId));

        return Send(requestId, request, cancellationToken);
    }

    public Task MarkReadAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        MarkReadCalls.Add(requestId);

        return MarkRead(requestId, cancellationToken);
    }

    public Task<int> GetUnreadCountAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Счётчик непрочитанных этот экран не читает.");
}

/// <summary>
/// Параметры отправки сообщения, которые запомнил подменённый клиент.
/// </summary>
internal sealed record SendSupportCall(Guid RequestId, string? Body, string? ClientMessageId);

/// <summary>
/// Подменённое хранилище пары токенов.
/// </summary>
internal sealed class FakeSupportTokenStore : ITokenStore
{
    public StoredTokens? Tokens { get; set; }

    public Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Tokens);

    public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
    {
        Tokens = tokens;

        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        Tokens = null;

        return Task.CompletedTask;
    }
}

/// <summary>
/// Данные поддержки для тестов: обращения, сообщения, страницы и ошибки API.
/// </summary>
internal static class SupportTestData
{
    public static readonly Guid RequestId = Guid.Parse("9e400000-0000-4000-8000-0000000000a1");
    public static readonly Guid OtherRequestId = Guid.Parse("9e400000-0000-4000-8000-0000000000a2");
    public static readonly Guid MessageId = Guid.Parse("9e400000-0000-4000-8000-0000000000b1");
    public static readonly Guid OtherMessageId = Guid.Parse("9e400000-0000-4000-8000-0000000000b2");
    public static readonly DateTimeOffset CreatedAt = new(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset FirstMessageAt = new(2026, 12, 10, 10, 5, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset SecondMessageAt = new(2026, 12, 10, 10, 10, 0, TimeSpan.Zero);

    public static BarberSearchApiException ApiError(HttpStatusCode statusCode, params string[] codes) =>
        new(statusCode, "Request failed.", codes, new Dictionary<string, string[]>());

    public static TokenResponse Pair(string suffix) =>
        new($"access-{suffix}", "Bearer", 900, $"refresh-{suffix}", 900);

    public static SupportMessageResponse Message(
        Guid id,
        string body = "Текст сообщения",
        SupportMessageSender sender = SupportMessageSender.Customer,
        DateTimeOffset? createdAt = null) =>
        new(id, sender, body, createdAt ?? FirstMessageAt);

    public static SupportRequestDetailResponse Detail(
        Guid id,
        SupportRequestStatus status = SupportRequestStatus.AwaitingSupport,
        SupportTopic topic = SupportTopic.Booking,
        bool hasUnread = false,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? lastMessageAt = null,
        IReadOnlyList<SupportMessageResponse>? messages = null)
    {
        var created = createdAt ?? CreatedAt;
        var last = lastMessageAt ?? FirstMessageAt;

        return new SupportRequestDetailResponse(
            id,
            topic,
            status,
            hasUnread,
            created,
            last,
            status == SupportRequestStatus.Closed ? last : null,
            messages ?? []);
    }

    public static SupportRequestSummaryResponse Summary(
        Guid id,
        SupportTopic topic = SupportTopic.Payment,
        SupportRequestStatus status = SupportRequestStatus.Closed,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? lastMessageAt = null,
        string preview = "Оплата прошла",
        SupportMessageSender sender = SupportMessageSender.Operator)
    {
        var created = createdAt ?? new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var last = lastMessageAt ?? new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

        return new SupportRequestSummaryResponse(
            id,
            topic,
            status,
            created,
            last,
            status == SupportRequestStatus.Closed ? last.AddHours(1) : null,
            preview,
            sender);
    }

    public static PagedResponse<SupportRequestSummaryResponse> Page(
        IReadOnlyList<SupportRequestSummaryResponse> items,
        string? nextCursor = null) =>
        new(items, nextCursor);
}
