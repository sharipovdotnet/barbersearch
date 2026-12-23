using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels.Support;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// События delta-синхронизации на экранах «Сообщения» и поддержки: активный чат, история и
/// деталь обращения тихо перечитываются, pending-хвост и дедупликация сохраняются, а сбой
/// чтения не стирает показанные данные.
/// </summary>
/// <remarks>
/// Очередь настоящая — поверх хранилища в памяти; синхронизация подменена и только
/// записывает запрошенные триггеры. События delta ViewModel получает напрямую, как это
/// делает страница после перехода на UI-поток. Сеть, кэш и часы управляются тестом.
/// </remarks>
public sealed class SupportSyncTests
{
    private static readonly Guid OwnerId = Guid.Parse("9e700000-0000-4000-8000-0000000000f1");
    private static readonly Guid HistoryFirst = Guid.Parse("9e700000-0000-4000-8000-0000000000d1");
    private static readonly Guid HistorySecond = Guid.Parse("9e700000-0000-4000-8000-0000000000d2");
    private static readonly Guid HistoryThird = Guid.Parse("9e700000-0000-4000-8000-0000000000d3");
    private static readonly Guid HistoryFourth = Guid.Parse("9e700000-0000-4000-8000-0000000000d4");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly string[] QuestionAnswerBodies = new[] { "Вопрос", "Ответ" };
    private static readonly string[] PendingTailBodies = new[] { "Вопрос", "Ответ", "Ждёт отправки" };
    private static readonly string[] HistoryRequestCursors = new[] { string.Empty, "cursor-1", string.Empty };
    private const string ActiveCacheKey = "user:support:active";
    private const string HistoryCacheKey = "user:support:history";

    [Fact]
    public async Task OnSyncAppliedAsync_SupportResource_ReloadsActiveThread()
    {
        var harness = new MessagesSyncHarness(withOutbox: false);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            ActiveThread(SupportTestData.Message(
                SupportTestData.MessageId,
                "Вопрос",
                SupportMessageSender.Customer,
                SupportTestData.FirstMessageAt)));

        await harness.ViewModel.InitializeAsync();

        Assert.Equal(1, harness.Api.ActiveCalls);

        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            ActiveThread(
                SupportTestData.Message(
                    SupportTestData.MessageId,
                    "Вопрос",
                    SupportMessageSender.Customer,
                    SupportTestData.FirstMessageAt),
                SupportTestData.Message(
                    SupportTestData.OtherMessageId,
                    "Ответ",
                    SupportMessageSender.Operator,
                    SupportTestData.SecondMessageAt)));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        var viewModel = harness.ViewModel;

        Assert.Equal(2, harness.Api.ActiveCalls);
        Assert.Equal(
            QuestionAnswerBodies,
            viewModel.Messages.Select(item => item.Body));
        Assert.True(viewModel.ShowThread);
        Assert.Null(viewModel.LoadError);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_OtherResource_DoesNotReloadActiveThread()
    {
        var harness = new MessagesSyncHarness(withOutbox: false);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            ActiveThread(SupportTestData.Message(
                SupportTestData.MessageId,
                "Вопрос",
                SupportMessageSender.Customer,
                SupportTestData.FirstMessageAt)));

        await harness.ViewModel.InitializeAsync();

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings);

        Assert.Equal(1, harness.Api.ActiveCalls);
        Assert.Equal("Вопрос", Assert.Single(harness.ViewModel.Messages).Body);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_SupportResource_KeepsPendingTailAndDeduplicates()
    {
        var harness = new MessagesSyncHarness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            ActiveThread(SupportTestData.Message(
                SupportTestData.MessageId,
                "Вопрос",
                SupportMessageSender.Customer,
                SupportTestData.FirstMessageAt)));

        await harness.ViewModel.InitializeAsync();

        var operation = await harness.EnqueueMessageAsync("Ждёт отправки");
        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Enqueued, operation));
        Assert.Equal(2, harness.ViewModel.Messages.Count);

        // Сервер вернул ответ оператора и повтор уже известного сообщения: лента не должна
        // задвоиться, а pending-строка остаётся хвостом до подтверждения очереди.
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            ActiveThread(
                SupportTestData.Message(
                    SupportTestData.MessageId,
                    "Вопрос",
                    SupportMessageSender.Customer,
                    SupportTestData.FirstMessageAt),
                SupportTestData.Message(
                    SupportTestData.MessageId,
                    "Вопрос",
                    SupportMessageSender.Customer,
                    SupportTestData.FirstMessageAt),
                SupportTestData.Message(
                    SupportTestData.OtherMessageId,
                    "Ответ",
                    SupportMessageSender.Operator,
                    SupportTestData.SecondMessageAt)));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        var viewModel = harness.ViewModel;

        Assert.Equal(3, viewModel.Messages.Count);
        Assert.Equal(
            PendingTailBodies,
            viewModel.Messages.Select(item => item.Body));
        Assert.Equal(3, viewModel.Messages.Select(item => item.Id).Distinct().Count());

        var pending = viewModel.Messages[^1];

        Assert.True(pending.HasPendingOperation);
        Assert.Equal<Guid?>(operation.Id, pending.PendingOperationId);
        Assert.Equal("Ожидает отправки", pending.PendingStatusText);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_FailedPendingMessage_KeepsFailedState()
    {
        var harness = new MessagesSyncHarness();
        var operation = await harness.EnqueueMessageAsync("Закрытое");
        await harness.MarkFailedAsync(
            operation.Id,
            ApiErrorCodes.Support.Closed,
            httpStatus: (int)HttpStatusCode.Conflict);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            ActiveThread(SupportTestData.Message(
                SupportTestData.MessageId,
                "Вопрос",
                SupportMessageSender.Customer,
                SupportTestData.FirstMessageAt)));

        await harness.ViewModel.InitializeAsync();

        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            ActiveThread(SupportTestData.Message(
                SupportTestData.MessageId,
                "Вопрос",
                SupportMessageSender.Customer,
                SupportTestData.FirstMessageAt)));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        var pending = harness.ViewModel.Messages[^1];

        Assert.True(pending.HasPendingOperation);
        Assert.True(pending.HasPendingFailure);
        Assert.True(pending.ShowPendingActions);
        Assert.Equal("Не отправлено", pending.PendingStatusText);
        Assert.Equal(
            "Обращение закрыто. Начните новое, чтобы написать снова.",
            pending.PendingFailureText);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_ReadFailure_KeepsThread()
    {
        var harness = new MessagesSyncHarness(withOutbox: false);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            ActiveThread(SupportTestData.Message(
                SupportTestData.MessageId,
                "Вопрос",
                SupportMessageSender.Customer,
                SupportTestData.FirstMessageAt)));

        await harness.ViewModel.InitializeAsync();

        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            new HttpRequestException("Connection refused"));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        var viewModel = harness.ViewModel;

        Assert.Equal(2, harness.Api.ActiveCalls);
        Assert.Equal("Вопрос", Assert.Single(viewModel.Messages).Body);
        Assert.True(viewModel.ShowThread);
        Assert.Null(viewModel.LoadError);
        Assert.False(viewModel.ShowLoadError);
        Assert.False(viewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_OfflineAfterOnlineRead_KeepsCachedThreadAndNotice()
    {
        var harness = new MessagesSyncHarness(withOutbox: false, withOffline: true);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            ActiveThread(SupportTestData.Message(
                SupportTestData.MessageId,
                "Вопрос",
                SupportMessageSender.Customer,
                SupportTestData.FirstMessageAt)));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = false;
        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            new InvalidOperationException("Сеть в офлайне звать нельзя."));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        var viewModel = harness.ViewModel;

        Assert.Equal(1, harness.Api.ActiveCalls);
        Assert.Equal("Вопрос", Assert.Single(viewModel.Messages).Body);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Null(viewModel.LoadError);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_Unauthorized_EndsSession()
    {
        var harness = new MessagesSyncHarness(withOutbox: false);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            ActiveThread(SupportTestData.Message(
                SupportTestData.MessageId,
                "Вопрос",
                SupportMessageSender.Customer,
                SupportTestData.FirstMessageAt)));

        await harness.ViewModel.InitializeAsync();

        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            SupportTestData.ApiError(HttpStatusCode.Unauthorized));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsSessionExpired);
        Assert.True(viewModel.ShowGate);
        Assert.False(viewModel.IsSignedIn);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Empty(viewModel.Messages);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_Cancelled_KeepsThread()
    {
        var harness = new MessagesSyncHarness(withOutbox: false);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            ActiveThread(SupportTestData.Message(
                SupportTestData.MessageId,
                "Вопрос",
                SupportMessageSender.Customer,
                SupportTestData.FirstMessageAt)));

        await harness.ViewModel.InitializeAsync();

        harness.Api.Active = ct =>
        {
            ct.ThrowIfCancellationRequested();

            return Task.FromResult<SupportRequestDetailResponse?>(
                ActiveThread(SupportTestData.Message(
                    SupportTestData.OtherMessageId,
                    "Ответ",
                    SupportMessageSender.Operator,
                    SupportTestData.SecondMessageAt)));
        };

        await harness.ViewModel.OnSyncAppliedAsync(
            SyncResource.Support,
            new CancellationToken(canceled: true));

        Assert.Equal("Вопрос", Assert.Single(harness.ViewModel.Messages).Body);
        Assert.True(harness.ViewModel.ShowThread);
        Assert.Null(harness.ViewModel.LoadError);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_UnreadOperatorMessage_MarksReadOnline()
    {
        var harness = new MessagesSyncHarness(withOutbox: false);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            ActiveThread(SupportTestData.Message(
                SupportTestData.MessageId,
                "Вопрос",
                SupportMessageSender.Customer,
                SupportTestData.FirstMessageAt)));

        await harness.ViewModel.InitializeAsync();

        Assert.Empty(harness.Api.MarkReadCalls);

        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            SupportTestData.Detail(
                SupportTestData.RequestId,
                SupportRequestStatus.AwaitingCustomer,
                SupportTopic.Booking,
                hasUnread: true,
                messages:
                [
                    SupportTestData.Message(
                        SupportTestData.MessageId,
                        "Вопрос",
                        SupportMessageSender.Customer,
                        SupportTestData.FirstMessageAt),
                    SupportTestData.Message(
                        SupportTestData.OtherMessageId,
                        "Ответ",
                        SupportMessageSender.Operator,
                        SupportTestData.SecondMessageAt),
                ],
                lastMessageAt: SupportTestData.SecondMessageAt));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        Assert.Equal(SupportTestData.RequestId, Assert.Single(harness.Api.MarkReadCalls));
        Assert.Equal(2, harness.ViewModel.Messages.Count);
        Assert.Empty(await harness.Outbox.GetOperationsAsync());
    }

    [Fact]
    public async Task PollAsync_AfterSyncApplied_StillReloadsThread()
    {
        var harness = new MessagesSyncHarness(withOutbox: false);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            ActiveThread(SupportTestData.Message(
                SupportTestData.MessageId,
                "Вопрос",
                SupportMessageSender.Customer,
                SupportTestData.FirstMessageAt)));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            ActiveThread(
                SupportTestData.Message(
                    SupportTestData.MessageId,
                    "Вопрос",
                    SupportMessageSender.Customer,
                    SupportTestData.FirstMessageAt),
                SupportTestData.Message(
                    SupportTestData.OtherMessageId,
                    "Ответ",
                    SupportMessageSender.Operator,
                    SupportTestData.SecondMessageAt)));

        await harness.ViewModel.PollAsync();

        Assert.Equal(3, harness.Api.ActiveCalls);
        Assert.Equal(
            QuestionAnswerBodies,
            harness.ViewModel.Messages.Select(item => item.Body));
    }

    [Fact]
    public async Task OnSyncAppliedAsync_SupportResource_ReloadsHistoryAndKeepsLoadedPages()
    {
        var harness = new SyncHistoryHarness(withOffline: true);
        harness.Api.Requests = (cursor, _, _) => cursor is null
            ? Task.FromResult(SupportTestData.Page(
                [HistorySummary(HistoryFirst, "Первое"), HistorySummary(HistorySecond, "Второе")],
                "cursor-1"))
            : Task.FromResult(SupportTestData.Page(
                [HistorySummary(HistoryThird, "Третье")],
                "cursor-2"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal("cursor-2", harness.ViewModel.NextCursor);

        harness.Api.Requests = (_, _, _) => Task.FromResult(SupportTestData.Page(
            [HistorySummary(HistoryFourth, "Новое"), HistorySummary(HistoryFirst, "Первое")],
            "cursor-3"));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        var viewModel = harness.ViewModel;

        Assert.Equal(
            new[] { HistoryFourth, HistoryFirst, HistorySecond, HistoryThird },
            viewModel.Items.Select(item => item.Id));
        Assert.Equal("cursor-2", viewModel.NextCursor);
        Assert.Equal(
            HistoryRequestCursors,
            harness.Api.RequestCursors.Select(cursor => cursor ?? string.Empty));

        var entry = await harness.Cache.ReadAsync<SupportHistorySnapshot>(HistoryCacheKey);

        Assert.NotNull(entry);
        Assert.Equal(
            new[] { HistoryFourth, HistoryFirst, HistorySecond, HistoryThird },
            entry!.Value.Items.Select(item => item.Id));
        Assert.Equal("cursor-2", entry.Value.NextCursor);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_OtherResource_DoesNotReloadHistory()
    {
        var harness = new SyncHistoryHarness();
        harness.Api.Requests = (_, _, _) => Task.FromResult(SupportTestData.Page(
            [HistorySummary(HistoryFirst, "Первое")],
            "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Reviews);

        Assert.Single(harness.Api.RequestCursors);
        Assert.Equal(HistoryFirst, Assert.Single(harness.ViewModel.Items).Id);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_HistoryReadFailure_KeepsHistory()
    {
        var harness = new SyncHistoryHarness();
        harness.Api.Requests = (_, _, _) => Task.FromResult(SupportTestData.Page(
            [HistorySummary(HistoryFirst, "Первое")],
            "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        harness.Api.Requests = (_, _, _) => Task.FromException<PagedResponse<SupportRequestSummaryResponse>>(
            new HttpRequestException("Connection refused"));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        var viewModel = harness.ViewModel;

        Assert.Equal(2, harness.Api.RequestCursors.Count);
        Assert.Equal(HistoryFirst, Assert.Single(viewModel.Items).Id);
        Assert.Equal("cursor-1", viewModel.NextCursor);
        Assert.Null(viewModel.LoadError);
        Assert.False(viewModel.ShowError);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_HistoryUnauthorized_EndsSession()
    {
        var harness = new SyncHistoryHarness();
        harness.Api.Requests = (_, _, _) => Task.FromResult(SupportTestData.Page(
            [HistorySummary(HistoryFirst, "Первое")],
            "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        harness.Api.Requests = (_, _, _) => Task.FromException<PagedResponse<SupportRequestSummaryResponse>>(
            SupportTestData.ApiError(HttpStatusCode.Unauthorized));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        Assert.True(harness.ViewModel.IsSessionExpired);
        Assert.True(harness.ViewModel.ShowGate);
        Assert.False(harness.Session.IsAuthenticated);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_HistoryCancelled_KeepsRows()
    {
        var harness = new SyncHistoryHarness();
        harness.Api.Requests = (_, _, _) => Task.FromResult(SupportTestData.Page(
            [HistorySummary(HistoryFirst, "Первое")],
            "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        harness.Api.Requests = (_, _, ct) =>
        {
            ct.ThrowIfCancellationRequested();

            return Task.FromResult(SupportTestData.Page(
                [HistorySummary(HistorySecond, "Второе")],
                null));
        };

        await harness.ViewModel.OnSyncAppliedAsync(
            SyncResource.Support,
            new CancellationToken(canceled: true));

        Assert.Equal(HistoryFirst, Assert.Single(harness.ViewModel.Items).Id);
        Assert.Equal("cursor-1", harness.ViewModel.NextCursor);
        Assert.Null(harness.ViewModel.LoadError);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_SupportResource_ReloadsDetailAndDeduplicates()
    {
        var harness = new DetailSyncHarness();
        harness.Api.Request = (_, _) => Task.FromResult(DetailThread(SupportTestData.Message(
            SupportTestData.MessageId,
            "Вопрос",
            SupportMessageSender.Customer,
            SupportTestData.FirstMessageAt)));

        await harness.ViewModel.LoadAsync(SupportTestData.RequestId);

        harness.Api.Request = (_, _) => Task.FromResult(DetailThread(
            SupportTestData.Message(
                SupportTestData.MessageId,
                "Вопрос",
                SupportMessageSender.Customer,
                SupportTestData.FirstMessageAt),
            SupportTestData.Message(
                SupportTestData.MessageId,
                "Вопрос",
                SupportMessageSender.Customer,
                SupportTestData.FirstMessageAt),
            SupportTestData.Message(
                SupportTestData.OtherMessageId,
                "Ответ",
                SupportMessageSender.Operator,
                SupportTestData.SecondMessageAt)));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        var viewModel = harness.ViewModel;

        Assert.Equal(2, harness.Api.GetRequestCalls.Count);
        Assert.Equal(2, viewModel.Messages.Count);
        Assert.Equal(
            new[] { SupportTestData.MessageId, SupportTestData.OtherMessageId },
            viewModel.Messages.Select(item => item.Id));
        Assert.True(viewModel.ShowContent);
        Assert.Null(viewModel.LoadError);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_OtherResource_DoesNotReloadDetail()
    {
        var harness = new DetailSyncHarness();
        harness.Api.Request = (_, _) => Task.FromResult(DetailThread(SupportTestData.Message(
            SupportTestData.MessageId,
            "Вопрос",
            SupportMessageSender.Customer,
            SupportTestData.FirstMessageAt)));

        await harness.ViewModel.LoadAsync(SupportTestData.RequestId);

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Profile);

        Assert.Single(harness.Api.GetRequestCalls);
        Assert.Equal("Вопрос", Assert.Single(harness.ViewModel.Messages).Body);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_DetailReadFailure_KeepsMessages()
    {
        var harness = new DetailSyncHarness();
        harness.Api.Request = (_, _) => Task.FromResult(DetailThread(SupportTestData.Message(
            SupportTestData.MessageId,
            "Вопрос",
            SupportMessageSender.Customer,
            SupportTestData.FirstMessageAt)));

        await harness.ViewModel.LoadAsync(SupportTestData.RequestId);

        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            new HttpRequestException("Connection refused"));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        var viewModel = harness.ViewModel;

        Assert.Equal(2, harness.Api.GetRequestCalls.Count);
        Assert.Equal("Вопрос", Assert.Single(viewModel.Messages).Body);
        Assert.True(viewModel.ShowContent);
        Assert.Null(viewModel.LoadError);
        Assert.False(viewModel.IsNotFound);
        Assert.False(viewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_DetailUnauthorized_EndsSession()
    {
        var harness = new DetailSyncHarness();
        harness.Api.Request = (_, _) => Task.FromResult(DetailThread(SupportTestData.Message(
            SupportTestData.MessageId,
            "Вопрос",
            SupportMessageSender.Customer,
            SupportTestData.FirstMessageAt)));

        await harness.ViewModel.LoadAsync(SupportTestData.RequestId);

        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            SupportTestData.ApiError(HttpStatusCode.Unauthorized));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Support);

        Assert.True(harness.ViewModel.IsSessionExpired);
        Assert.True(harness.ViewModel.ShowGate);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Empty(harness.ViewModel.Messages);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_DetailCancelled_KeepsMessages()
    {
        var harness = new DetailSyncHarness();
        harness.Api.Request = (_, _) => Task.FromResult(DetailThread(SupportTestData.Message(
            SupportTestData.MessageId,
            "Вопрос",
            SupportMessageSender.Customer,
            SupportTestData.FirstMessageAt)));

        await harness.ViewModel.LoadAsync(SupportTestData.RequestId);

        harness.Api.Request = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();

            return Task.FromResult(DetailThread(SupportTestData.Message(
                SupportTestData.OtherMessageId,
                "Ответ",
                SupportMessageSender.Operator,
                SupportTestData.SecondMessageAt)));
        };

        await harness.ViewModel.OnSyncAppliedAsync(
            SyncResource.Support,
            new CancellationToken(canceled: true));

        Assert.Equal("Вопрос", Assert.Single(harness.ViewModel.Messages).Body);
        Assert.True(harness.ViewModel.ShowContent);
        Assert.Null(harness.ViewModel.LoadError);
    }

    private static SupportRequestDetailResponse ActiveThread(params SupportMessageResponse[] messages) =>
        SupportTestData.Detail(
            SupportTestData.RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            hasUnread: false,
            messages: messages,
            lastMessageAt: messages.Length == 0
                ? SupportTestData.FirstMessageAt
                : messages[^1].CreatedAt);

    private static SupportRequestDetailResponse DetailThread(params SupportMessageResponse[] messages) =>
        SupportTestData.Detail(
            SupportTestData.RequestId,
            SupportRequestStatus.Closed,
            SupportTopic.Booking,
            hasUnread: false,
            messages: messages,
            lastMessageAt: messages.Length == 0
                ? SupportTestData.FirstMessageAt
                : messages[^1].CreatedAt);

    private static SupportRequestSummaryResponse HistorySummary(Guid id, string preview) =>
        SupportTestData.Summary(id, preview: preview);

    /// <summary>
    /// Собранный экран сообщений: настоящая очередь поверх хранилища в памяти.
    /// </summary>
    private sealed class MessagesSyncHarness : IDisposable
    {
        public MessagesSyncHarness(bool withOutbox = true, bool withOffline = false)
        {
            TokenStore.Tokens = new StoredTokens("access-support-sync", "refresh-support-sync");
            Session = new TokenSession(TokenStore);
            Clock = new FixedTimeProvider(Now);
            Cache = new InMemoryLocalCache(Clock);
            Connectivity = new TestConnectivity();
            Offline = new OfflineReader(Cache, Connectivity, Clock);
            Rows = new InMemoryOutboxStore();
            Events = new OutboxEvents();
            Sync = new RecordingOutboxSync();
            Outbox = new OutboxService(
                Rows,
                new TestOwnerProvider(OwnerId),
                Events,
                Sync,
                Clock);
            ViewModel = new MessagesViewModel(
                Api,
                Session,
                withOffline ? Offline : null,
                withOutbox ? Outbox : null,
                withOutbox ? Sync : null);
        }

        public FakeSupportApi Api { get; } = new();

        public FakeSupportTokenStore TokenStore { get; } = new();

        public TokenSession Session { get; }

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public TestConnectivity Connectivity { get; }

        public OfflineReader Offline { get; }

        public InMemoryOutboxStore Rows { get; }

        public OutboxEvents Events { get; }

        public RecordingOutboxSync Sync { get; }

        public OutboxService Outbox { get; }

        public MessagesViewModel ViewModel { get; }

        public async Task<OutboxOperation> EnqueueMessageAsync(string body)
        {
            var result = await Outbox.EnqueueAsync(
                OutboxOperations.SendSupportMessage(SupportTestData.RequestId, body));

            Assert.Equal(OutboxOperationOutcome.Enqueued, result.Outcome);
            Assert.NotNull(result.Operation);

            return result.Operation!;
        }

        public async Task<OutboxOperation> MarkFailedAsync(Guid operationId, string errorCode, int httpStatus)
        {
            var claimed = await Rows.ClaimAsync(OwnerId, operationId, Now);

            Assert.NotNull(claimed);

            var failed = await Rows.MarkAsync(
                OwnerId,
                operationId,
                OutboxOperationStatus.Failed,
                httpStatus,
                errorCode,
                [errorCode],
                nextAttemptAt: null,
                Now);

            Assert.NotNull(failed);

            return failed!;
        }

        public void Dispose() => Session.Dispose();
    }

    /// <summary>
    /// Собранная история обращений: кэш в памяти и управляемая сеть.
    /// </summary>
    private sealed class SyncHistoryHarness : IDisposable
    {
        public SyncHistoryHarness(bool withOffline = false)
        {
            TokenStore.Tokens = new StoredTokens("access-support-sync", "refresh-support-sync");
            Session = new TokenSession(TokenStore);
            Clock = new FixedTimeProvider(Now);
            Cache = new InMemoryLocalCache(Clock);
            Connectivity = new TestConnectivity();
            Offline = new OfflineReader(Cache, Connectivity, Clock);
            ViewModel = new SupportHistoryViewModel(Api, Session, withOffline ? Offline : null);
        }

        public FakeSupportApi Api { get; } = new();

        public FakeSupportTokenStore TokenStore { get; } = new();

        public TokenSession Session { get; }

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public TestConnectivity Connectivity { get; }

        public OfflineReader Offline { get; }

        public SupportHistoryViewModel ViewModel { get; }

        public void Dispose() => Session.Dispose();
    }

    /// <summary>
    /// Собранная деталь обращения: чтение и отметка прочтения без кэша.
    /// </summary>
    private sealed class DetailSyncHarness : IDisposable
    {
        public DetailSyncHarness()
        {
            TokenStore.Tokens = new StoredTokens("access-support-sync", "refresh-support-sync");
            Session = new TokenSession(TokenStore);
            ViewModel = new SupportRequestViewModel(Api, Session);
        }

        public FakeSupportApi Api { get; } = new();

        public FakeSupportTokenStore TokenStore { get; } = new();

        public TokenSession Session { get; }

        public SupportRequestViewModel ViewModel { get; }

        public void Dispose() => Session.Dispose();
    }

    private sealed class TestOwnerProvider(Guid owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<Guid?>(owner);
    }

    private sealed class RecordingOutboxSync : IOutboxSync
    {
        public List<OutboxSyncTrigger> Triggers { get; } = [];

        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default)
        {
            Triggers.Add(trigger);

            return Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));
        }

        public void RequestSync(OutboxSyncTrigger trigger) => Triggers.Add(trigger);
    }

    private sealed class TestConnectivity : IConnectivity
    {
        private bool _isOnline = true;

        public bool IsOnline
        {
            get => _isOnline;
            set
            {
                if (_isOnline == value)
                {
                    return;
                }

                _isOnline = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public event EventHandler? Changed;
    }
}
