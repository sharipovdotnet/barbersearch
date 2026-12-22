using System.Net;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Support;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Экран «Поддержка» с локальным кэшем: активное обращение и лента закрытого обращения
/// читаются из кэша офлайн, помечаются, опрос офлайн не ходит в сеть и не стирает ленту,
/// а отправка, создание и отметка прочитанным остаются онлайн-операциями.
/// </summary>
/// <remarks>
/// Связка проверяется с настоящими <see cref="OfflineReader"/> и кэшем в памяти: важны
/// ключи, срок жизни и запись на успехе, а не подмена ридера. Часы фиксированы, сеть
/// управляется тестом, поэтому результат не зависит от машины и сети.
/// </remarks>
public sealed class SupportPageOfflineTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
    private static readonly string[] QuestionAnswerBodies = ["Вопрос", "Ответ"];
    private static readonly string[] QuestionNewBodies = ["Вопрос", "Новое"];

    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    private static string ActiveKey => CacheKeys.User("support:active");

    private static string RequestKey(Guid requestId) =>
        CacheKeys.User($"support:request:{requestId:D}");

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedActiveRequest_ShowsThreadFromCacheWithNotice()
    {
        using var harness = new Harness(online: false);
        var cached = SupportTestData.Detail(
            SupportTestData.RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
            hasUnread: true,
            messages:
            [
                SupportTestData.Message(
                    SupportTestData.MessageId,
                    "Ответ поддержки",
                    SupportMessageSender.Operator,
                    SupportTestData.FirstMessageAt),
            ],
            lastMessageAt: SupportTestData.FirstMessageAt);

        await harness.Cache.WriteAsync(ActiveKey, cached);

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowThread);
        Assert.Equal("Ответ поддержки", Assert.Single(viewModel.Messages).Body);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Equal(0, harness.Api.ActiveCalls);
        Assert.Empty(harness.Api.MarkReadCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedNullActive_ShowsIntroWithNotice()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync<SupportRequestDetailResponse?>(ActiveKey, null);

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowIntro);
        Assert.False(viewModel.ShowThread);
        Assert.True(viewModel.ShowComposer);
        Assert.True(viewModel.ShowTopicPicker);
        Assert.Empty(viewModel.Messages);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Equal(0, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task PollAsync_OfflineAfterOnlineRead_ServesCachedThreadWithoutRequestAndSetsNotice()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            SupportTestData.RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            hasUnread: true,
            messages:
            [
                SupportTestData.Message(
                    SupportTestData.MessageId,
                    "Вопрос",
                    SupportMessageSender.Customer,
                    SupportTestData.FirstMessageAt),
            ],
            lastMessageAt: SupportTestData.FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Single(harness.Api.MarkReadCalls);

        harness.Connectivity.IsOnline = false;
        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            new InvalidOperationException("Сеть в офлайне звать нельзя."));

        await harness.ViewModel.PollAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowThread);
        Assert.Equal("Вопрос", Assert.Single(viewModel.Messages).Body);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.ActiveCalls);
        Assert.Single(harness.Api.MarkReadCalls);
        Assert.Null(viewModel.LoadError);
    }

    [Fact]
    public async Task PollAsync_OfflineThenOnline_RefreshesCachedThreadAndClearsNotice()
    {
        using var harness = new Harness(online: false);
        var cached = SupportTestData.Detail(
            SupportTestData.RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(
                    SupportTestData.MessageId,
                    "Вопрос",
                    SupportMessageSender.Customer,
                    SupportTestData.FirstMessageAt),
            ],
            lastMessageAt: SupportTestData.FirstMessageAt);

        await harness.Cache.WriteAsync(ActiveKey, cached);

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Clock.Now = Now.AddMinutes(1);
        harness.Connectivity.IsOnline = true;

        var fresh = SupportTestData.Detail(
            SupportTestData.RequestId,
            SupportRequestStatus.AwaitingCustomer,
            SupportTopic.Booking,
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
            lastMessageAt: SupportTestData.SecondMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(fresh);

        await harness.ViewModel.PollAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(1, harness.Api.ActiveCalls);
        Assert.Equal(
            QuestionAnswerBodies,
            viewModel.Messages.Select(item => item.Body));
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);

        var entry = await harness.Cache.ReadAsync<SupportRequestDetailResponse?>(ActiveKey);

        Assert.NotNull(entry);
        Assert.Equal(Now.AddMinutes(1), entry!.SavedAt);
        Assert.NotNull(entry!.Value);
        Assert.Equal(
            QuestionAnswerBodies,
            entry.Value!.Messages.Select(item => item.Body));
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCachedThread_ShowsLoadErrorWithoutRequest()
    {
        using var harness = new Harness(online: false);
        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            new InvalidOperationException("Сеть в офлайне звать нельзя."));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowLoadError);
        Assert.Equal(NetworkText, viewModel.LoadError);
        Assert.False(viewModel.ShowThread);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(0, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithExpiredCachedThread_ShowsLoadErrorWithoutRequest()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(ActiveKey, CachedDetail());
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowLoadError);
        Assert.Equal(NetworkText, viewModel.LoadError);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Equal(0, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task InitializeAsync_UnauthorizedWithCachedThread_EndsSessionWithoutUsingCache()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(ActiveKey, CachedDetail());
        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            SupportTestData.ApiError(HttpStatusCode.Unauthorized));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsSessionExpired);
        Assert.True(viewModel.ShowGate);
        Assert.False(viewModel.IsSignedIn);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.LoadError);
        Assert.Empty(viewModel.Messages);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Equal(1, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task InitializeAsync_NotFoundWithCachedThread_DoesNotShowCachedThread()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(ActiveKey, CachedDetail());
        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            SupportTestData.ApiError(HttpStatusCode.NotFound));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowLoadError);
        Assert.Equal("Обращение не найдено.", viewModel.LoadError);
        Assert.False(viewModel.ShowThread);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Empty(viewModel.Messages);
        Assert.Equal(1, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task InitializeAsync_ServerUnavailableWithCachedThread_ServesCachedThreadWithNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(ActiveKey, CachedDetail());
        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            new HttpRequestException("Connection refused"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowThread);
        Assert.Equal("Вопрос", Assert.Single(viewModel.Messages).Body);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Null(viewModel.LoadError);
        Assert.Equal(1, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task PollAsync_OfflineWithCachedClosedLookupDetail_AppliesDetailFromCacheWithNotice()
    {
        using var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(CachedDetail());

        await harness.ViewModel.InitializeAsync();

        // Активное обращение исчезло, а чтение детали не дошло до сервера: экран сохраняет
        // прежнюю ленту, а в кэш попадает null активного обращения.
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            new HttpRequestException("Connection refused"));

        await harness.ViewModel.PollAsync();

        Assert.True(harness.ViewModel.IsActiveChatOpen);
        Assert.Equal("Вопрос", Assert.Single(harness.ViewModel.Messages).Body);

        harness.Clock.Now = Now.AddMinutes(5);

        var cached = SupportTestData.Detail(
            SupportTestData.RequestId,
            SupportRequestStatus.AwaitingSupport,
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
            lastMessageAt: SupportTestData.SecondMessageAt);
        await harness.Cache.WriteAsync(RequestKey(SupportTestData.RequestId), cached);

        harness.Connectivity.IsOnline = false;
        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            new InvalidOperationException("Сеть в офлайне звать нельзя."));
        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            new InvalidOperationException("Сеть в офлайне звать нельзя."));

        await harness.ViewModel.PollAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(2, harness.Api.ActiveCalls);
        Assert.Single(harness.Api.GetRequestCalls);
        Assert.Equal(
            QuestionAnswerBodies,
            viewModel.Messages.Select(item => item.Body));
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now.AddMinutes(5)), viewModel.OfflineNotice);
        Assert.Empty(harness.Api.MarkReadCalls);
        Assert.Null(viewModel.LoadError);
    }

    [Fact]
    public async Task PollAsync_OfflineWithCachedNullActiveAndNoDetailCache_KeepsThreadSilently()
    {
        using var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(CachedDetail());

        await harness.ViewModel.InitializeAsync();

        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);
        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            new HttpRequestException("Connection refused"));

        await harness.ViewModel.PollAsync();

        Assert.True(harness.ViewModel.IsActiveChatOpen);

        harness.Connectivity.IsOnline = false;
        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            new InvalidOperationException("Сеть в офлайне звать нельзя."));
        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            new InvalidOperationException("Сеть в офлайне звать нельзя."));

        await harness.ViewModel.PollAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(2, harness.Api.ActiveCalls);
        Assert.Single(harness.Api.GetRequestCalls);
        Assert.True(viewModel.ShowThread);
        Assert.Equal("Вопрос", Assert.Single(viewModel.Messages).Body);
        Assert.Null(viewModel.LoadError);
        Assert.False(viewModel.ShowLoadError);
    }

    [Fact]
    public async Task SubmitAsync_OfflineWithCachedThread_FailsWithoutChangingCacheOrThread()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(ActiveKey, CachedDetail());

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        viewModel.Draft = "Новое сообщение";
        harness.Api.Send = (_, _, _) => Task.FromException<SupportMessageResponse>(
            new HttpRequestException("offline"));

        var sent = await viewModel.SubmitAsync();

        Assert.False(sent);
        Assert.Equal("Новое сообщение", viewModel.Draft);
        Assert.Equal(NetworkText, viewModel.MessageError);
        Assert.True(viewModel.CanRetryMessage);
        Assert.Equal("Вопрос", Assert.Single(viewModel.Messages).Body);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Single(harness.Api.SendCalls);

        var entry = await harness.Cache.ReadAsync<SupportRequestDetailResponse?>(ActiveKey);

        Assert.NotNull(entry);
        Assert.Equal(Now, entry!.SavedAt);
        Assert.Equal("Вопрос", Assert.Single(entry!.Value!.Messages).Body);
    }

    [Fact]
    public async Task SubmitAsync_OfflineWithCachedNullActive_FailsWithoutChangingCacheOrIntro()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync<SupportRequestDetailResponse?>(ActiveKey, null);

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        viewModel.Draft = "Новый вопрос";
        harness.Api.Create = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            new HttpRequestException("offline"));

        var sent = await viewModel.SubmitAsync();

        Assert.False(sent);
        Assert.True(viewModel.ShowIntro);
        Assert.False(viewModel.ShowThread);
        Assert.Empty(viewModel.Messages);
        Assert.Equal("Новый вопрос", viewModel.Draft);
        Assert.Equal(NetworkText, viewModel.MessageError);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Single(harness.Api.CreateCalls);

        var entry = await harness.Cache.ReadAsync<SupportRequestDetailResponse?>(ActiveKey);

        Assert.NotNull(entry);
        Assert.Equal(Now, entry!.SavedAt);
        Assert.Null(entry!.Value);
    }

    [Fact]
    public async Task SubmitAsync_OnlineSendSuccess_WritesUpdatedThreadToCache()
    {
        using var harness = new Harness();
        var active = SupportTestData.Detail(
            SupportTestData.RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(
                    SupportTestData.MessageId,
                    "Вопрос",
                    SupportMessageSender.Customer,
                    SupportTestData.FirstMessageAt),
            ],
            lastMessageAt: SupportTestData.FirstMessageAt);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(active);

        await harness.ViewModel.InitializeAsync();

        harness.Clock.Now = Now.AddMinutes(1);
        harness.Api.Send = (_, _, _) => Task.FromResult(SupportTestData.Message(
            SupportTestData.OtherMessageId,
            "Новое",
            SupportMessageSender.Customer,
            SupportTestData.SecondMessageAt));
        harness.ViewModel.Draft = "Новое";

        Assert.True(await harness.ViewModel.SubmitAsync());

        var viewModel = harness.ViewModel;

        Assert.Equal(1, harness.Api.ActiveCalls);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Equal(
            QuestionNewBodies,
            viewModel.Messages.Select(item => item.Body));

        var entry = await harness.Cache.ReadAsync<SupportRequestDetailResponse?>(ActiveKey);

        Assert.NotNull(entry);
        Assert.Equal(Now.AddMinutes(1), entry!.SavedAt);
        Assert.Equal(
            QuestionNewBodies,
            entry!.Value!.Messages.Select(item => item.Body));
        Assert.Equal(SupportRequestStatus.AwaitingSupport, entry!.Value!.Status);
    }

    [Fact]
    public async Task SubmitAsync_OnlineCreateSuccess_WritesCreatedConversationToCache()
    {
        using var harness = new Harness();
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(null);

        await harness.ViewModel.InitializeAsync();

        var created = SupportTestData.Detail(
            SupportTestData.RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Other,
            messages:
            [
                SupportTestData.Message(
                    SupportTestData.MessageId,
                    "Новый вопрос",
                    SupportMessageSender.Customer,
                    SupportTestData.FirstMessageAt),
            ],
            lastMessageAt: SupportTestData.FirstMessageAt);
        harness.Api.Create = (_, _) => Task.FromResult(created);
        harness.ViewModel.Draft = "Новый вопрос";

        Assert.True(await harness.ViewModel.SubmitAsync());

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsActiveChatOpen);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Single(harness.Api.CreateCalls);
        Assert.Equal(1, harness.Api.ActiveCalls);

        var entry = await harness.Cache.ReadAsync<SupportRequestDetailResponse?>(ActiveKey);

        Assert.NotNull(entry);
        Assert.NotNull(entry!.Value);
        Assert.Equal(created.Id, entry!.Value!.Id);
        Assert.Equal("Новый вопрос", Assert.Single(entry!.Value!.Messages).Body);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_IgnoresCachedThreadAndFailsAsBefore()
    {
        using var harness = new Harness(withOffline: false);
        await harness.Cache.WriteAsync(ActiveKey, CachedDetail());
        harness.Api.Active = _ => Task.FromException<SupportRequestDetailResponse?>(
            new HttpRequestException("Connection refused"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowLoadError);
        Assert.Equal(NetworkText, viewModel.LoadError);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.ActiveCalls);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_OnlineSuccessIsNotCached()
    {
        using var harness = new Harness(withOffline: false);
        harness.Api.Active = _ => Task.FromResult<SupportRequestDetailResponse?>(CachedDetail());

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowThread);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.ActiveCalls);
        Assert.Null(await harness.Cache.ReadAsync<SupportRequestDetailResponse?>(ActiveKey));
    }

    [Fact]
    public async Task ApplySignedOutState_AfterCachedRead_ClearsThreadAndNotice()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(ActiveKey, CachedDetail());

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.ViewModel.ApplySignedOutState();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowGate);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Empty(viewModel.Messages);
    }

    private static SupportRequestDetailResponse CachedDetail() =>
        SupportTestData.Detail(
            SupportTestData.RequestId,
            SupportRequestStatus.AwaitingSupport,
            SupportTopic.Booking,
            messages:
            [
                SupportTestData.Message(
                    SupportTestData.MessageId,
                    "Вопрос",
                    SupportMessageSender.Customer,
                    SupportTestData.FirstMessageAt),
            ],
            lastMessageAt: SupportTestData.FirstMessageAt);

    /// <summary>
    /// Собранный экран поддержки: кэш в памяти, ридер, управляемая сеть, часы и сессия.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(bool authenticated = true, bool online = true, bool withOffline = true)
        {
            if (authenticated)
            {
                Store.Tokens = new StoredTokens("access-support-offline", "refresh-support-offline");
            }

            Clock = new FixedClock(Now);
            Cache = new InMemoryLocalCache(Clock);
            Connectivity = new SwitchableConnectivity { IsOnline = online };
            Session = new TokenSession(Store);

            var reader = new OfflineReader(Cache, Connectivity, Clock);
            ViewModel = new MessagesViewModel(Api, Session, withOffline ? reader : null);
        }

        public FakeSupportApi Api { get; } = new();

        public FakeSupportTokenStore Store { get; } = new();

        public FixedClock Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public SwitchableConnectivity Connectivity { get; }

        public TokenSession Session { get; }

        public MessagesViewModel ViewModel { get; }

        public void Dispose() => Session.Dispose();
    }

    /// <summary>
    /// Сетевая подсказка, которой управляет тест.
    /// </summary>
    private sealed class SwitchableConnectivity : IConnectivity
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

    /// <summary>
    /// Часы, которые тест может перевести вперёд, чтобы проверить срок жизни записи.
    /// </summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
