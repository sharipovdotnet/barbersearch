using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Support;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Деталь обращения поддержки с локальным кэшем: онлайн пишет последнюю деталь под ключом
/// обращения, офлайн показывает сохранённую переписку с пометкой, а без записи и при
/// терминальном отказе ведёт себя как раньше.
/// </summary>
/// <remarks>
/// Используются настоящий <see cref="OfflineReader"/> над <see cref="InMemoryLocalCache"/> и
/// управляемая сеть с фиксированными часами: проверяется ключ, срок жизни и то, что отметка
/// прочтения не уходит при показе кэша. Без ридера экран не должен ни читать, ни писать кэш.
/// </remarks>
public sealed class SupportRequestOfflineTests
{
    private static readonly Guid RequestId = SupportTestData.RequestId;
    private static readonly Guid OtherRequestId = SupportTestData.OtherRequestId;
    private static readonly Guid MessageId = SupportTestData.MessageId;
    private static readonly DateTimeOffset FirstMessageAt = SupportTestData.FirstMessageAt;
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    [Fact]
    public async Task LoadAsync_OnlineSuccess_WritesDetailToUserCacheAndMarksRead()
    {
        using var harness = new Harness();
        var detail = Detail(RequestId, hasUnread: true, body: "Ответ оператора");
        harness.Api.Request = (_, _) => Task.FromResult(detail);

        await harness.ViewModel.LoadAsync(RequestId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal("Ответ оператора", Assert.Single(harness.ViewModel.Messages).Body);
        Assert.Equal(RequestId, Assert.Single(harness.Api.MarkReadCalls));

        var entry = await harness.Cache.ReadAsync<SupportRequestDetailResponse>(CacheKey(RequestId));

        Assert.NotNull(entry);
        Assert.Equal(RequestId, entry!.Value.Id);
        Assert.Equal("Ответ оператора", Assert.Single(entry.Value.Messages).Body);
        Assert.Equal(Now, entry.SavedAt);
        Assert.Null(await harness.Cache.ReadAsync<SupportRequestDetailResponse>(CacheKey(OtherRequestId)));
    }

    [Fact]
    public async Task LoadAsync_OfflineWithCachedDetail_ShowsConversationWithNoticeWithoutNetwork()
    {
        using var harness = new Harness(online: false);
        var detail = Detail(RequestId, hasUnread: true, body: "Ответ оператора");
        await harness.Cache.WriteAsync(CacheKey(RequestId), detail);

        await harness.ViewModel.LoadAsync(RequestId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.True(harness.ViewModel.IsSignedIn);
        Assert.Equal("Оплата", harness.ViewModel.TopicLabel);
        Assert.Equal("Ожидает ответа клиента", harness.ViewModel.StatusLabel);
        Assert.Equal("Ответ оператора", Assert.Single(harness.ViewModel.Messages).Body);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Empty(harness.Api.GetRequestCalls);
        Assert.Empty(harness.Api.MarkReadCalls);
    }

    [Fact]
    public async Task LoadAsync_OfflineWithCachedClosedRequest_ShowsClosedConversationWithNotice()
    {
        using var harness = new Harness(online: false);
        var detail = Detail(
            RequestId,
            status: SupportRequestStatus.Closed,
            topic: SupportTopic.Account,
            body: "Вопрос закрыт");
        await harness.Cache.WriteAsync(CacheKey(RequestId), detail);

        await harness.ViewModel.LoadAsync(RequestId);

        Assert.True(harness.ViewModel.IsClosed);
        Assert.Equal("Закрыто", harness.ViewModel.StatusLabel);
        Assert.Equal("Аккаунт", harness.ViewModel.TopicLabel);
        Assert.True(harness.ViewModel.ShowContent);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Empty(harness.Api.GetRequestCalls);
        Assert.Empty(harness.Api.MarkReadCalls);
    }

    [Fact]
    public async Task LoadAsync_OfflineWithoutCachedDetail_ShowsPreviousNetworkError()
    {
        using var harness = new Harness(online: false);

        await harness.ViewModel.LoadAsync(RequestId);

        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.True(harness.ViewModel.ShowError);
        Assert.True(harness.ViewModel.ShowRetry);
        Assert.Equal(NetworkText, harness.ViewModel.LoadError);
        Assert.False(harness.ViewModel.IsNotFound);
        Assert.Empty(harness.Api.GetRequestCalls);
        Assert.Empty(harness.Api.MarkReadCalls);
    }

    [Fact]
    public async Task LoadAsync_OnlineNotFoundWithCachedDetail_ShowsNotFoundWithoutNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(RequestId), Detail(RequestId));
        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            SupportTestData.ApiError(HttpStatusCode.NotFound, ApiErrorCodes.Support.NotFound));

        await harness.ViewModel.LoadAsync(RequestId);

        Assert.True(harness.ViewModel.IsNotFound);
        Assert.True(harness.ViewModel.ShowNotFound);
        Assert.False(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal("Обращение не найдено.", harness.ViewModel.LoadError);
        Assert.Empty(harness.ViewModel.Messages);
        Assert.Equal(RequestId, Assert.Single(harness.Api.GetRequestCalls));
        Assert.NotNull(await harness.Cache.ReadAsync<SupportRequestDetailResponse>(CacheKey(RequestId)));
    }

    [Fact]
    public async Task LoadAsync_OnlineUnauthorizedWithCachedDetail_ShowsSignInGate()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(RequestId), Detail(RequestId));
        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            SupportTestData.ApiError(HttpStatusCode.Unauthorized));

        await harness.ViewModel.LoadAsync(RequestId);

        Assert.False(harness.ViewModel.IsSignedIn);
        Assert.True(harness.ViewModel.IsSessionExpired);
        Assert.True(harness.ViewModel.ShowGate);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Equal(RequestId, Assert.Single(harness.Api.GetRequestCalls));
    }

    [Fact]
    public async Task LoadAsync_DifferentRequestIds_UseDifferentCacheEntries()
    {
        using var harness = new Harness();
        harness.Api.Request = (id, _) => Task.FromResult(
            Detail(id, body: id == RequestId ? "Ответ A" : "Ответ B"));

        await harness.ViewModel.LoadAsync(RequestId);
        await harness.ViewModel.LoadAsync(OtherRequestId);

        var first = await harness.Cache.ReadAsync<SupportRequestDetailResponse>(CacheKey(RequestId));
        var second = await harness.Cache.ReadAsync<SupportRequestDetailResponse>(CacheKey(OtherRequestId));

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(RequestId, first!.Value.Id);
        Assert.Equal(OtherRequestId, second!.Value.Id);
        Assert.NotEqual(CacheKey(RequestId), CacheKey(OtherRequestId));

        harness.Connectivity.IsOnline = false;

        await harness.ViewModel.LoadAsync(RequestId);

        Assert.Equal("Ответ A", Assert.Single(harness.ViewModel.Messages).Body);
        Assert.True(harness.ViewModel.HasOfflineNotice);

        await harness.ViewModel.LoadAsync(OtherRequestId);

        Assert.Equal("Ответ B", Assert.Single(harness.ViewModel.Messages).Body);
        Assert.True(harness.ViewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task LoadAsync_CachedThenFreshOnline_RemovesOfflineNotice()
    {
        using var harness = new Harness();
        harness.Api.Request = (_, _) => Task.FromResult(Detail(RequestId, body: "Первое сообщение"));

        await harness.ViewModel.LoadAsync(RequestId);
        Assert.False(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.LoadAsync(RequestId);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal("Первое сообщение", Assert.Single(harness.ViewModel.Messages).Body);

        harness.Connectivity.IsOnline = true;
        harness.Clock.Now = Now.AddMinutes(5);
        harness.Api.Request = (_, _) => Task.FromResult(
            SupportTestData.Detail(
                RequestId,
                SupportRequestStatus.AwaitingCustomer,
                SupportTopic.Payment,
                hasUnread: false,
                messages:
                [
                    SupportTestData.Message(
                        MessageId,
                        "Первое сообщение",
                        SupportMessageSender.Customer,
                        FirstMessageAt),
                    SupportTestData.Message(
                        SupportTestData.OtherMessageId,
                        "Второе сообщение",
                        SupportMessageSender.Operator,
                        FirstMessageAt.AddMinutes(1)),
                ],
                lastMessageAt: FirstMessageAt.AddMinutes(1)));

        await harness.ViewModel.LoadAsync(RequestId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Collection(
            harness.ViewModel.Messages,
            first => Assert.Equal("Первое сообщение", first.Body),
            second => Assert.Equal("Второе сообщение", second.Body));
    }

    [Fact]
    public async Task LoadAsync_OfflineWithExpiredCachedDetail_ShowsPreviousNetworkError()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(RequestId), Detail(RequestId));
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);

        await harness.ViewModel.LoadAsync(RequestId);

        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkText, harness.ViewModel.LoadError);
        Assert.Empty(harness.Api.GetRequestCalls);
    }

    [Fact]
    public async Task LoadAsync_WithoutOfflineReader_IgnoresCachedDetailAndShowsPreviousError()
    {
        using var harness = new Harness(online: false, useOfflineReader: false);
        await harness.Cache.WriteAsync(CacheKey(RequestId), Detail(RequestId));
        harness.Api.Request = (_, _) => Task.FromException<SupportRequestDetailResponse>(
            new HttpRequestException("Сеть недоступна."));

        await harness.ViewModel.LoadAsync(RequestId);

        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkText, harness.ViewModel.LoadError);
        Assert.Equal(RequestId, Assert.Single(harness.Api.GetRequestCalls));
    }

    [Fact]
    public async Task LoadAsync_WithoutOfflineReader_OnlineSuccess_WritesNoCacheAndShowsNoNotice()
    {
        using var harness = new Harness(useOfflineReader: false);
        harness.Api.Request = (_, _) => Task.FromResult(Detail(RequestId));

        await harness.ViewModel.LoadAsync(RequestId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(RequestId, Assert.Single(harness.Api.GetRequestCalls));
        Assert.Null(await harness.Cache.ReadAsync<SupportRequestDetailResponse>(CacheKey(RequestId)));
    }

    private static string CacheKey(Guid requestId) =>
        CacheKeys.User($"support:request:{requestId:D}");

    private static SupportRequestDetailResponse Detail(
        Guid id,
        SupportRequestStatus status = SupportRequestStatus.AwaitingCustomer,
        SupportTopic topic = SupportTopic.Payment,
        bool hasUnread = false,
        string body = "Вопрос",
        DateTimeOffset? lastMessageAt = null)
    {
        var last = lastMessageAt ?? FirstMessageAt;

        return SupportTestData.Detail(
            id,
            status,
            topic,
            hasUnread,
            messages:
            [
                SupportTestData.Message(MessageId, body, SupportMessageSender.Customer, FirstMessageAt),
            ],
            lastMessageAt: last);
    }

    /// <summary>
    /// Собранный экран: сессия, подменённый клиент, кэш в памяти и управляемые сеть и часы.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(bool online = true, bool useOfflineReader = true)
        {
            Store.Tokens = new StoredTokens("access-support-request", "refresh-support-request");
            Connectivity = new SwitchableConnectivity { IsOnline = online };
            Clock = new MutableClock(Now);
            Cache = new InMemoryLocalCache(Clock);
            Session = new TokenSession(Store);
            ViewModel = new SupportRequestViewModel(
                Api,
                Session,
                useOfflineReader ? new OfflineReader(Cache, Connectivity, Clock) : null);
        }

        public FakeSupportApi Api { get; } = new();

        public FakeSupportTokenStore Store { get; } = new();

        public SwitchableConnectivity Connectivity { get; }

        public MutableClock Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public TokenSession Session { get; }

        public SupportRequestViewModel ViewModel { get; }

        public void Dispose() => Session.Dispose();
    }

    /// <summary>
    /// Сетевая подсказка, которой управляет тест.
    /// </summary>
    private sealed class SwitchableConnectivity : IConnectivity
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

    /// <summary>
    /// Часы теста: их можно перевести вперёд, чтобы кэш стал устаревшим.
    /// </summary>
    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
