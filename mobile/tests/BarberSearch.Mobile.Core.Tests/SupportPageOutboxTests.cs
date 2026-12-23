using System.Collections.ObjectModel;
using System.Net;
using System.Text.Json;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Support;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Экран «Поддержка» с очередью: временные сообщения, статусы, повтор и удаление, создание
/// обращения, подтверждение сервером и отсутствие конфликта с офлайн-чтением этапа 1.
/// </summary>
/// <remarks>
/// Очередь настоящая — сервис поверх хранилища в памяти. Синхронизация подменена: она должна
/// получить правильный триггер, а не сходить в сеть. Подтверждение и отказ сервера тест
/// приносит событиями очереди, как это делает страница.
/// </remarks>
public sealed class SupportPageOutboxTests
{
    private static readonly Guid OwnerId = Guid.Parse("9e500000-0000-4000-8000-0000000000f1");
    private static readonly Guid RequestId = SupportTestData.RequestId;
    private static readonly Guid OtherRequestId = SupportTestData.OtherRequestId;
    private static readonly Guid MessageId = SupportTestData.MessageId;
    private static readonly Guid OtherMessageId = SupportTestData.OtherMessageId;
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private const string WaitingText = "Ожидает отправки";
    private const string SendingText = "Отправляется…";
    private const string NotSentText = "Не отправлено";
    private const string ClosedFailureText = "Обращение закрыто. Начните новое, чтобы написать снова.";
    private const string CreateFailureText = "Не удалось отправить обращение.";
    private const string AlreadyActiveNotice = "У вас уже есть активное обращение.";

    [Fact]
    public async Task SubmitAsync_ActiveRequest_EnqueuesMessageAndShowsPendingTail()
    {
        var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            Detail(ServerMessage(MessageId, "Ответ", SupportMessageSender.Operator, SupportTestData.FirstMessageAt)));
        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.Draft = "  Привет  ";

        Assert.True(await harness.ViewModel.SubmitAsync());

        var operation = Assert.Single(
            await harness.Outbox.GetOperationsAsync(OutboxOperationKind.SupportMessageSend));
        var payload = JsonSerializer.Deserialize<SupportMessageSendPayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Equal(OutboxEntityKeys.SupportRequest(RequestId), operation.EntityKey);
        Assert.False(string.IsNullOrWhiteSpace(operation.IdempotencyKey));
        Assert.NotNull(payload);
        Assert.Equal(RequestId, payload!.RequestId);
        Assert.Equal("Привет", payload.Body);
        Assert.Empty(harness.Api.SendCalls);

        var viewModel = harness.ViewModel;
        var pending = viewModel.Messages[^1];

        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.Equal(2, viewModel.Messages.Count);
        Assert.True(viewModel.HasPendingOperation);
        Assert.Equal(WaitingText, viewModel.PendingStatusText);
        Assert.Equal<Guid?>(operation.Id, pending.PendingOperationId);
        Assert.Equal("Привет", pending.Body);
        Assert.True(pending.HasPendingOperation);
        Assert.Equal(WaitingText, pending.PendingStatusText);
        Assert.False(pending.HasPendingFailure);
        Assert.False(pending.ShowPendingActions);
        Assert.Contains(OutboxSyncTrigger.Enqueue, harness.Sync.Triggers);
    }

    [Fact]
    public async Task InitializeAsync_PendingMessage_AppendsWaitingTailToServerThread()
    {
        var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            Detail(ServerMessage(MessageId, "Вопрос", SupportMessageSender.Customer, SupportTestData.FirstMessageAt)));
        var operation = await harness.EnqueueMessageAsync("Ждёт отправки");

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(2, viewModel.Messages.Count);
        Assert.Equal("Вопрос", viewModel.Messages[0].Body);

        var pending = viewModel.Messages[^1];

        Assert.Equal<Guid?>(operation.Id, pending.PendingOperationId);
        Assert.Equal("Ждёт отправки", pending.Body);
        Assert.Equal(WaitingText, pending.PendingStatusText);
        Assert.False(pending.HasPendingFailure);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Contains(OutboxSyncTrigger.PullToRefresh, harness.Sync.Triggers);
    }

    [Fact]
    public async Task InitializeAsync_InFlightMessage_ShowsSendingStatus()
    {
        var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(Detail());
        var operation = await harness.EnqueueMessageAsync("В пути");
        await harness.ClaimAsync(operation.Id);

        await harness.ViewModel.InitializeAsync();

        var pending = Assert.Single(harness.ViewModel.Messages);

        Assert.Equal(SendingText, pending.PendingStatusText);
        Assert.False(pending.HasPendingFailure);
        Assert.False(pending.ShowPendingActions);
    }

    [Fact]
    public async Task InitializeAsync_FailedMessage_ShowsReasonRetryAndDelete()
    {
        var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(Detail());
        var operation = await harness.EnqueueMessageAsync("Закрытое");
        await harness.MarkFailedAsync(
            operation.Id,
            ApiErrorCodes.Support.Closed,
            httpStatus: (int)HttpStatusCode.Conflict);

        await harness.ViewModel.InitializeAsync();

        var pending = Assert.Single(harness.ViewModel.Messages);

        Assert.Equal(NotSentText, pending.PendingStatusText);
        Assert.True(pending.HasPendingFailure);
        Assert.Equal(ClosedFailureText, pending.PendingFailureText);
        Assert.True(pending.ShowPendingActions);
        Assert.True(pending.RetryPendingCommand.CanExecute(null));
        Assert.True(pending.DeletePendingCommand.CanExecute(null));
    }

    [Fact]
    public async Task RetryPendingCommand_FailedMessage_ReturnsToPendingAndRequestsManualRetry()
    {
        var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(Detail());
        var operation = await harness.EnqueueMessageAsync("Повтор");
        await harness.MarkFailedAsync(operation.Id, "support.request.closed", 409);
        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(harness.ViewModel.Messages);

        harness.Sync.Triggers.Clear();

        await item.RetryPendingCommand.ExecuteAsync(null);

        var retried = Assert.Single(
            await harness.Outbox.GetOperationsAsync(OutboxOperationKind.SupportMessageSend));

        Assert.Equal(OutboxOperationStatus.Pending, retried.Status);
        Assert.Contains(OutboxSyncTrigger.ManualRetry, harness.Sync.Triggers);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Retrying, retried));

        var refreshed = Assert.Single(harness.ViewModel.Messages);

        Assert.Equal(WaitingText, refreshed.PendingStatusText);
        Assert.False(refreshed.HasPendingFailure);
        Assert.False(refreshed.ShowPendingActions);
    }

    [Fact]
    public async Task DeletePendingCommand_FailedMessage_RemovesOperationAndKeepsServerMessage()
    {
        var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            Detail(ServerMessage(MessageId, "Вопрос", SupportMessageSender.Customer, SupportTestData.FirstMessageAt)));
        var operation = await harness.EnqueueMessageAsync("Лишнее");
        var failed = await harness.MarkFailedAsync(operation.Id, "unexpected.error");
        await harness.ViewModel.InitializeAsync();

        var item = harness.ViewModel.Messages[^1];

        await item.DeletePendingCommand.ExecuteAsync(null);

        Assert.Empty(await harness.Outbox.GetOperationsAsync());
        Assert.NotNull(failed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Deleted, failed!));

        var viewModel = harness.ViewModel;

        Assert.Equal("Вопрос", Assert.Single(viewModel.Messages).Body);
        Assert.False(viewModel.HasPendingOperation);
        Assert.Null(viewModel.PendingStatusText);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedMessage_LoadsServerThreadBeforeDroppingPending()
    {
        var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            Detail(ServerMessage(MessageId, "Старое", SupportMessageSender.Operator, SupportTestData.FirstMessageAt)));
        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.Draft = "Новое";

        Assert.True(await harness.ViewModel.SubmitAsync());

        var operation = Assert.Single(
            await harness.Outbox.GetOperationsAsync(OutboxOperationKind.SupportMessageSend));
        var completed = await harness.Rows.CompleteAsync(OwnerId, operation.Id);

        Assert.NotNull(completed);

        var gate = new TaskCompletionSource<SupportRequestDetailResponse?>();
        harness.Api.Active = _ => gate.Task;

        var reload = harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, completed!));

        // Серверный ответ ещё не пришёл: временное сообщение остаётся на месте и не мигает.
        Assert.True(harness.ViewModel.Messages[^1].HasPendingOperation);
        Assert.Equal("Новое", harness.ViewModel.Messages[^1].Body);

        gate.SetResult(Detail(
            ServerMessage(MessageId, "Старое", SupportMessageSender.Operator, SupportTestData.FirstMessageAt),
            ServerMessage(OtherMessageId, "Новое", SupportMessageSender.Customer, SupportTestData.SecondMessageAt)));

        await reload;

        var viewModel = harness.ViewModel;

        Assert.Equal(2, viewModel.Messages.Count);
        Assert.DoesNotContain(viewModel.Messages, item => item.HasPendingOperation);
        Assert.Equal(OtherMessageId, viewModel.Messages[^1].Id);
        Assert.False(viewModel.HasPendingOperation);
    }

    [Fact]
    public async Task SubmitAsync_NoActiveRequest_CreatesPendingRequestWithTopicAndMessage()
    {
        var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        viewModel.SelectTopic(SupportTopic.Payment);
        viewModel.Draft = "Первый вопрос";

        Assert.True(await viewModel.SubmitAsync());

        var operation = Assert.Single(
            await harness.Outbox.GetOperationsAsync(OutboxOperationKind.SupportRequestCreate));
        var payload = JsonSerializer.Deserialize<SupportRequestCreatePayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.Equal(OutboxEntityKeys.NewSupportRequest, operation.EntityKey);
        Assert.NotNull(payload);
        Assert.Equal(SupportTopic.Payment, payload!.Topic);
        Assert.Equal("Первый вопрос", payload.Message);

        var pending = Assert.Single(viewModel.Messages);

        Assert.Equal<Guid?>(operation.Id, pending.PendingOperationId);
        Assert.Equal("Первый вопрос", pending.Body);
        Assert.True(pending.IsCustomer);
        Assert.Equal(WaitingText, pending.PendingStatusText);
        Assert.True(viewModel.ShowThread);
        Assert.False(viewModel.ShowIntro);
        Assert.False(viewModel.ShowComposer);
        Assert.False(viewModel.ShowTopicPicker);
        Assert.True(viewModel.HasConversation);
        Assert.Equal("Оплата", viewModel.VisibleTopicLabel);
        Assert.Equal(WaitingText, viewModel.VisibleStatusLabel);
        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.Empty(harness.Api.CreateCalls);
        Assert.Empty(harness.Api.SendCalls);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedCreate_ShowsServerConversation()
    {
        var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.SelectTopic(SupportTopic.Payment);
        harness.ViewModel.Draft = "Первый вопрос";
        Assert.True(await harness.ViewModel.SubmitAsync());

        var operation = Assert.Single(
            await harness.Outbox.GetOperationsAsync(OutboxOperationKind.SupportRequestCreate));
        var completed = await harness.Rows.CompleteAsync(OwnerId, operation.Id);

        Assert.NotNull(completed);

        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            SupportTestData.Detail(
                RequestId,
                SupportRequestStatus.AwaitingSupport,
                SupportTopic.Payment,
                messages:
                [
                    ServerMessage(MessageId, "Первый вопрос", SupportMessageSender.Customer, SupportTestData.FirstMessageAt),
                ],
                lastMessageAt: SupportTestData.FirstMessageAt));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, completed!));

        var viewModel = harness.ViewModel;
        var message = Assert.Single(viewModel.Messages);

        Assert.True(viewModel.IsActiveChatOpen);
        Assert.True(viewModel.ShowThread);
        Assert.True(viewModel.ShowComposer);
        Assert.False(viewModel.ShowIntro);
        Assert.Equal("Оплата", viewModel.VisibleTopicLabel);
        Assert.Equal("Ожидает ответа поддержки", viewModel.VisibleStatusLabel);
        Assert.Equal("Первый вопрос", message.Body);
        Assert.False(message.HasPendingOperation);
        Assert.False(viewModel.HasPendingOperation);
        Assert.Equal(2, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_FailedCreateAlreadyActive_ShowsNoticeAndReloadsActive()
    {
        var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.SelectTopic(SupportTopic.Account);
        harness.ViewModel.Draft = "Вопрос";
        Assert.True(await harness.ViewModel.SubmitAsync());

        var operation = Assert.Single(
            await harness.Outbox.GetOperationsAsync(OutboxOperationKind.SupportRequestCreate));
        var failed = await harness.MarkFailedAsync(
            operation.Id,
            ApiErrorCodes.Support.AlreadyActive,
            httpStatus: (int)HttpStatusCode.Conflict);

        var existing = SupportTestData.Detail(
            OtherRequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Account,
            messages:
            [
                ServerMessage(MessageId, "Уже есть", SupportMessageSender.Customer, SupportTestData.FirstMessageAt),
            ],
            lastMessageAt: SupportTestData.FirstMessageAt);
        var callsBefore = harness.Api.ActiveCalls;

        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(existing);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed));

        var viewModel = harness.ViewModel;

        Assert.Equal(AlreadyActiveNotice, viewModel.Notice);
        Assert.Equal(callsBefore + 1, harness.Api.ActiveCalls);
        Assert.True(viewModel.IsActiveChatOpen);
        Assert.Equal("Аккаунт", viewModel.VisibleTopicLabel);
        Assert.Equal("Уже есть", Assert.Single(viewModel.Messages).Body);
        Assert.False(viewModel.Messages[0].HasPendingOperation);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_FailedCreate_ShowsReasonAndDeleteReturnsToIntro()
    {
        var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.Draft = "Вопрос";
        Assert.True(await harness.ViewModel.SubmitAsync());

        var operation = Assert.Single(
            await harness.Outbox.GetOperationsAsync(OutboxOperationKind.SupportRequestCreate));
        var failed = await harness.MarkFailedAsync(operation.Id, "unexpected.error");

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed));

        var viewModel = harness.ViewModel;
        var pending = Assert.Single(viewModel.Messages);

        Assert.Equal(NotSentText, pending.PendingStatusText);
        Assert.True(pending.HasPendingFailure);
        Assert.Equal(CreateFailureText, pending.PendingFailureText);
        Assert.True(pending.ShowPendingActions);
        Assert.False(viewModel.ShowComposer);

        await pending.DeletePendingCommand.ExecuteAsync(null);

        Assert.Empty(await harness.Outbox.GetOperationsAsync());

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Deleted, failed));

        Assert.True(viewModel.ShowIntro);
        Assert.True(viewModel.ShowComposer);
        Assert.True(viewModel.ShowTopicPicker);
        Assert.Empty(viewModel.Messages);
    }

    [Fact]
    public async Task SubmitAsync_OfflineWithCachedNullActive_QueuesCreateAndShowsPending()
    {
        var harness = new Harness(online: false, withOffline: true);

        await harness.Cache.WriteAsync<SupportRequestDetailResponse?>(
            CacheKeys.User("support:active"),
            null);

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowIntro);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(0, harness.Api.ActiveCalls);

        viewModel.SelectTopic(SupportTopic.Payment);
        viewModel.Draft = "Офлайн вопрос";

        Assert.True(await viewModel.SubmitAsync());

        var operation = Assert.Single(
            await harness.Outbox.GetOperationsAsync(OutboxOperationKind.SupportRequestCreate));
        var payload = JsonSerializer.Deserialize<SupportRequestCreatePayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal(SupportTopic.Payment, payload!.Topic);
        Assert.True(viewModel.ShowThread);
        Assert.False(viewModel.ShowIntro);
        Assert.False(viewModel.ShowComposer);
        Assert.Equal("Оплата", viewModel.VisibleTopicLabel);
        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.Equal(
            "Офлайн вопрос",
            Assert.Single(viewModel.Messages).Body);
        Assert.Equal(WaitingText, viewModel.Messages[0].PendingStatusText);
        Assert.Equal(0, harness.Api.ActiveCalls);
        Assert.Empty(harness.Api.CreateCalls);
    }

    [Fact]
    public async Task PollAsync_WithPendingMessage_RequestsScreenTimerAndUpdatesStatus()
    {
        var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            Detail(ServerMessage(MessageId, "Вопрос", SupportMessageSender.Customer, SupportTestData.FirstMessageAt)));
        await harness.ViewModel.InitializeAsync();

        var operation = await harness.EnqueueMessageAsync("Ждёт");
        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Enqueued, operation));
        await harness.ClaimAsync(operation.Id);

        harness.Sync.Triggers.Clear();

        await harness.ViewModel.PollAsync();

        Assert.Contains(OutboxSyncTrigger.ScreenTimer, harness.Sync.Triggers);
        Assert.Equal(SendingText, harness.ViewModel.Messages[^1].PendingStatusText);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithPendingMessage_KeepsPendingTailAndOfflineNotice()
    {
        var harness = new Harness(online: false, withOffline: true);

        await harness.Cache.WriteAsync(
            CacheKeys.User("support:active"),
            Detail(ServerMessage(MessageId, "Вопрос", SupportMessageSender.Customer, SupportTestData.FirstMessageAt)));
        var operation = await harness.EnqueueMessageAsync("Офлайн");

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(0, harness.Api.ActiveCalls);
        Assert.Equal(2, viewModel.Messages.Count);
        Assert.Equal<Guid?>(operation.Id, viewModel.Messages[^1].PendingOperationId);
        Assert.Equal(WaitingText, viewModel.Messages[^1].PendingStatusText);

        await viewModel.PollAsync();

        Assert.Equal(0, harness.Api.ActiveCalls);
        Assert.Equal(2, viewModel.Messages.Count);
        Assert.True(viewModel.Messages[^1].HasPendingOperation);
        Assert.True(viewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_ShowsGateAndKeepsOutboxQueue()
    {
        var harness = new Harness();
        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            SupportTestData.ApiError(HttpStatusCode.Unauthorized));
        await harness.EnqueueMessageAsync("Текст");

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.IsSignedIn);
        Assert.True(viewModel.IsSessionExpired);
        Assert.True(viewModel.ShowGate);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Single(await harness.Outbox.GetOperationsAsync());
    }

    [Fact]
    public async Task InitializeAsync_MarksReadOnlineWithoutQueueing()
    {
        var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            SupportTestData.Detail(
                RequestId,
                SupportRequestStatus.AwaitingCustomer,
                SupportTopic.Booking,
                hasUnread: true,
                messages:
                [
                    ServerMessage(MessageId, "Ответ", SupportMessageSender.Operator, SupportTestData.FirstMessageAt),
                ],
                lastMessageAt: SupportTestData.FirstMessageAt));

        await harness.ViewModel.InitializeAsync();

        Assert.Equal(RequestId, Assert.Single(harness.Api.MarkReadCalls));
        Assert.Empty(await harness.Outbox.GetOperationsAsync());
    }

    [Fact]
    public async Task SubmitAsync_WithoutOutbox_SendsDirectlyAndShowsNoPending()
    {
        var harness = new Harness(withOutbox: false);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(
            Detail(ServerMessage(MessageId, "Ответ", SupportMessageSender.Operator, SupportTestData.FirstMessageAt)));
        harness.Api.Send = (_, request, _) => Task.FromResult(
            ServerMessage(OtherMessageId, request.Body ?? string.Empty, SupportMessageSender.Customer, SupportTestData.SecondMessageAt));
        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.Draft = "Привет";

        Assert.True(await harness.ViewModel.SubmitAsync());

        var call = Assert.Single(harness.Api.SendCalls);

        Assert.Equal(RequestId, call.RequestId);
        Assert.Equal("Привет", call.Body);
        Assert.Equal(2, harness.ViewModel.Messages.Count);
        Assert.False(harness.ViewModel.Messages[^1].HasPendingOperation);
        Assert.False(harness.ViewModel.HasPendingOperation);
        Assert.Empty(await harness.Outbox.GetOperationsAsync());
    }

    [Fact]
    public void SupportMessageSync_PendingTail_IsPreservedAndServerMessagesDeduplicated()
    {
        var target = new ObservableCollection<SupportMessageItem>
        {
            new(ServerMessage(MessageId, "Старое", SupportMessageSender.Customer, SupportTestData.FirstMessageAt), TimeZoneInfo.Local),
        };
        var operation = PendingOperation(Guid.NewGuid(), "Новое");
        var pending = SupportMessageItem.CreatePending(operation, "Новое", outbox: null);

        target.Add(pending);

        var duplicate = ServerMessage(MessageId, "Старое", SupportMessageSender.Customer, SupportTestData.FirstMessageAt);
        var second = ServerMessage(OtherMessageId, "Второе", SupportMessageSender.Customer, SupportTestData.SecondMessageAt);

        Assert.True(SupportMessageSync.Sync(target, [duplicate, duplicate, second]));

        Assert.Equal(3, target.Count);
        Assert.Equal(MessageId, target[0].Id);
        Assert.Equal(OtherMessageId, target[1].Id);
        Assert.Equal<Guid?>(operation.Id, target[2].PendingOperationId);
        Assert.True(target[2].HasPendingOperation);
    }

    [Fact]
    public void SupportMessageSync_ChangedServerFeed_KeepsPendingTail()
    {
        var target = new ObservableCollection<SupportMessageItem>
        {
            new(ServerMessage(MessageId, "Старое", SupportMessageSender.Customer, SupportTestData.FirstMessageAt), TimeZoneInfo.Local),
        };
        var operation = PendingOperation(Guid.NewGuid(), "Новое");

        target.Add(SupportMessageItem.CreatePending(operation, "Новое", outbox: null));

        Assert.True(SupportMessageSync.Sync(
            target,
            [ServerMessage(MessageId, "Изменено", SupportMessageSender.Customer, SupportTestData.FirstMessageAt)]));

        Assert.Equal(2, target.Count);
        Assert.Equal("Изменено", target[0].Body);
        Assert.Equal<Guid?>(operation.Id, target[1].PendingOperationId);
        Assert.True(target[1].HasPendingOperation);
    }

    [Fact]
    public void SupportMessageSync_SyncPending_ReplacesTailWithoutTouchingServerMessages()
    {
        var target = new ObservableCollection<SupportMessageItem>
        {
            new(ServerMessage(MessageId, "Вопрос", SupportMessageSender.Customer, SupportTestData.FirstMessageAt), TimeZoneInfo.Local),
        };
        var pendingId = Guid.NewGuid();
        var waiting = SupportMessageItem.CreatePending(
            PendingOperation(pendingId, "Ответ"),
            "Ответ",
            outbox: null);

        target.Add(waiting);
        Assert.True(SupportMessageSync.SyncPending(
            target,
            [SupportMessageItem.CreatePending(PendingOperation(pendingId, "Ответ", OutboxOperationStatus.InFlight), "Ответ", outbox: null)]));

        Assert.Equal(2, target.Count);
        Assert.Equal(MessageId, target[0].Id);
        Assert.Equal(SendingText, target[1].PendingStatusText);
    }

    private static SupportMessageResponse ServerMessage(
        Guid id,
        string body,
        SupportMessageSender sender,
        DateTimeOffset createdAt) =>
        SupportTestData.Message(id, body, sender, createdAt);

    private static SupportRequestDetailResponse Detail(params SupportMessageResponse[] messages) =>
        Detail(SupportRequestStatus.AwaitingSupport, SupportTopic.Booking, messages);

    private static SupportRequestDetailResponse Detail(
        SupportRequestStatus status,
        SupportTopic topic,
        params SupportMessageResponse[] messages) =>
        SupportTestData.Detail(
            RequestId,
            status,
            topic,
            hasUnread: false,
            messages: messages,
            lastMessageAt: messages.Length == 0
                ? SupportTestData.FirstMessageAt
                : messages[^1].CreatedAt);

    private static OutboxOperation PendingOperation(
        Guid id,
        string body,
        OutboxOperationStatus status = OutboxOperationStatus.Pending) =>
        new(
            id,
            OwnerId,
            OutboxOperationKind.SupportMessageSend,
            OutboxEntityKeys.SupportRequest(RequestId),
            JsonSerializer.Serialize(
                new SupportMessageSendPayload(RequestId, body),
                ApiJson.Options),
            "key-" + id.ToString("N"),
            status,
            0,
            Now,
            Now,
            null,
            null,
            null,
            []);

    /// <summary>
    /// Собранный экран с настоящей очередью поверх хранилища в памяти и подменённой
    /// синхронизацией.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(
            bool authenticated = true,
            bool online = true,
            bool withOutbox = true,
            bool withOffline = false)
        {
            TokenStore = new FakeSupportTokenStore
            {
                Tokens = authenticated ? new StoredTokens("access-support", "refresh-support") : null,
            };
            Session = new TokenSession(TokenStore);
            Clock = new FixedTimeProvider(Now);
            Cache = new InMemoryLocalCache(Clock);
            Connectivity = new FakeConnectivity { IsOnline = online };
            Offline = new OfflineReader(Cache, Connectivity, Clock);
            Rows = new InMemoryOutboxStore();
            Events = new OutboxEvents();
            Sync = new FakeSync();
            Outbox = new OutboxService(
                Rows,
                new FixedOwnerProvider(OwnerId),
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

        public FakeSupportTokenStore TokenStore { get; }

        public TokenSession Session { get; }

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public FakeConnectivity Connectivity { get; }

        public OfflineReader Offline { get; }

        public InMemoryOutboxStore Rows { get; }

        public OutboxEvents Events { get; }

        public FakeSync Sync { get; }

        public OutboxService Outbox { get; }

        public MessagesViewModel ViewModel { get; }

        public async Task<OutboxOperation> EnqueueMessageAsync(string body, Guid? requestId = null)
        {
            var result = await Outbox.EnqueueAsync(
                OutboxOperations.SendSupportMessage(requestId ?? RequestId, body));

            Assert.Equal(OutboxOperationOutcome.Enqueued, result.Outcome);
            Assert.NotNull(result.Operation);

            return result.Operation!;
        }

        public async Task<OutboxOperation?> ClaimAsync(Guid operationId) =>
            await Rows.ClaimAsync(OwnerId, operationId, Now);

        public async Task<OutboxOperation> MarkFailedAsync(
            Guid operationId,
            string errorCode,
            int httpStatus = (int)HttpStatusCode.InternalServerError)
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

    private sealed class FixedOwnerProvider(Guid? owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(owner);
    }

    private sealed class FakeSync : IOutboxSync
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

    private sealed class FakeConnectivity : IConnectivity
    {
        private bool _isOnline;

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

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
