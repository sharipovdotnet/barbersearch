using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Admin;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Карточка обращения в поддержку админки с локальным кэшем: онлайн пишет последнюю деталь
/// под ключом обращения, офлайн показывает сохранённую карточку с пометкой, а без записи и
/// при терминальном отказе ведёт себя как раньше.
/// </summary>
/// <remarks>
/// Используются настоящий <see cref="OfflineReader"/> над <see cref="InMemoryLocalCache"/> и
/// управляемая сеть с фиксированными часами: проверяются ключ и срок жизни, то, что ответ,
/// закрытие, переоткрытие и отметка прочтения офлайн не трогают кэш, и прежнее поведение без
/// ридера.
/// </remarks>
public sealed class AdminSupportRequestOfflineTests
{
    private static readonly Guid RequestId = Guid.Parse("9e500000-0000-4000-8000-0000000000a1");
    private static readonly Guid OtherRequestId = Guid.Parse("9e500000-0000-4000-8000-0000000000a2");
    private static readonly Guid CustomerId = Guid.Parse("9e500000-0000-4000-8000-0000000000b1");
    private static readonly Guid MessageId = Guid.Parse("9e500000-0000-4000-8000-0000000000c1");
    private static readonly Guid OperatorMessageId = Guid.Parse("9e500000-0000-4000-8000-0000000000c2");
    private static readonly Guid AuthorId = Guid.Parse("9e500000-0000-4000-8000-0000000000d1");
    private static readonly Guid BookingId = Guid.Parse("9e500000-0000-4000-8000-0000000000e1");

    private static readonly DateTimeOffset Now = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset CreatedAt = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset LastMessageAt = new(2026, 11, 19, 18, 30, 0, TimeSpan.Zero);

    private const string NetworkErrorText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    [Fact]
    public async Task InitializeAsync_OnlineSuccess_WritesDetailToUserCache()
    {
        using var harness = new Harness();
        harness.Api.GetRequest = _ => Task.FromResult(Detail(messages: [Message()]));

        await harness.InitializeAsync();

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);

        var entry = await harness.Cache.ReadAsync<AdminSupportRequestDetailResponse>(
            CacheKey(RequestId));

        Assert.NotNull(entry);
        Assert.Equal(RequestId, entry!.Value.Id);
        Assert.Single(entry.Value.Messages);
        Assert.Equal("Не могу отменить запись", entry.Value.Messages[0].Body);
        Assert.Equal(Now, entry.SavedAt);
        Assert.Null(await harness.Cache.ReadAsync<AdminSupportRequestDetailResponse>(
            CacheKey(OtherRequestId)));
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedDetail_ShowsDetailWithNoticeWithoutNetwork()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(
            CacheKey(RequestId),
            Detail(hasUnread: true, messages: [Message()], bookings: [Booking()]));

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.Equal("Ева Клиентова", viewModel.CustomerName);
        Assert.Equal("Оплата", viewModel.TopicLabel);
        Assert.Equal("Не могу отменить запись", Assert.Single(viewModel.Messages).Body);
        Assert.Equal("Стрижка", Assert.Single(viewModel.RecentBookings).ServiceName);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Equal(0, harness.Api.GetCalls);

        // Отметка прочтения — сетевая запись: офлайн-карточка её не отправляет.
        Assert.Equal(0, harness.Api.MarkReadCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCachedDetail_ShowsPreviousNetworkErrorWithoutNetwork()
    {
        using var harness = new Harness(online: false);

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkErrorText, viewModel.ReadError);
        Assert.Equal(0, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithExpiredCache_ShowsPreviousNetworkError()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(RequestId), Detail(messages: [Message()]));
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkErrorText, viewModel.ReadError);
        Assert.Equal(0, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_TransportFailureWithCachedDetail_ShowsCachedCardWithNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(RequestId), Detail(messages: [Message()]));
        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            new HttpRequestException("refused"));

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.False(viewModel.ShowError);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_OnlineNotFoundWithCachedDetail_ShowsNotFoundWithoutNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(RequestId), Detail(messages: [Message()]));
        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            ApiError(HttpStatusCode.NotFound, "support.request.notFound"));

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowNotFound);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.GetCalls);

        // Терминальный отказ не стирает сохранённую копию.
        Assert.NotNull(await harness.Cache.ReadAsync<AdminSupportRequestDetailResponse>(
            CacheKey(RequestId)));
    }

    [Fact]
    public async Task InitializeAsync_OnlineUnauthorizedWithCachedDetail_ClearsSessionWithoutNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(RequestId), Detail(messages: [Message()]));
        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.Session.EnsureLoadedAsync();
        Assert.True(harness.Session.IsAuthenticated);

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowSignInRequired);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_OnlineForbiddenWithCachedDetail_ShowsForbiddenWithoutNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(RequestId), Detail(messages: [Message()]));
        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowForbidden);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_CachedThenFreshOnline_ClearsOfflineNotice()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(
            CacheKey(RequestId),
            Detail(fullName: "Старый Клиент", messages: [Message()]));
        await harness.InitializeAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal("Старый Клиент", harness.ViewModel.CustomerName);

        harness.Connectivity.IsOnline = true;
        harness.Clock.Now = Now.AddMinutes(5);
        harness.Api.GetRequest = _ => Task.FromResult(
            Detail(fullName: "Новый Клиент", messages: [Message()]));

        await harness.ViewModel.AutoRefreshAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal("Новый Клиент", viewModel.CustomerName);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task AutoRefreshAsync_OfflineWithCachedDetail_KeepsContentAndShowsNotice()
    {
        using var harness = new Harness();
        await harness.InitializeWithDetailAsync(Detail(messages: [Message()], bookings: [Booking()]));

        var viewModel = harness.ViewModel;
        var message = Assert.Single(viewModel.Messages);
        var booking = Assert.Single(viewModel.RecentBookings);

        harness.Connectivity.IsOnline = false;

        await viewModel.AutoRefreshAsync();

        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.False(viewModel.HasRefreshError);
        Assert.Null(viewModel.RefreshError);
        Assert.False(viewModel.ShowError);
        Assert.Equal(1, harness.Api.GetCalls);
        Assert.Same(message, Assert.Single(viewModel.Messages));
        Assert.Same(booking, Assert.Single(viewModel.RecentBookings));
    }

    [Fact]
    public async Task AutoRefreshAsync_OfflineWithoutCache_KeepsContentAndShowsRefreshError()
    {
        using var harness = new Harness();
        await harness.InitializeWithDetailAsync(Detail(messages: [Message()]));

        var viewModel = harness.ViewModel;

        await harness.Cache.RemoveAsync(CacheKey(RequestId));
        harness.Connectivity.IsOnline = false;

        await viewModel.AutoRefreshAsync();

        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.True(viewModel.HasRefreshError);
        Assert.Equal(NetworkErrorText, viewModel.RefreshError);
        Assert.False(viewModel.ShowError);
        Assert.Single(viewModel.Messages);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task Send_OfflineWithCachedDetail_KeepsCacheAndShownState()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(
            CacheKey(RequestId),
            Detail(hasUnread: true, messages: [Message()]));
        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;
        viewModel.Draft = "Ответ клиенту";
        harness.Api.Send = (_, _, _) => Task.FromException<AdminSupportMessageResponse>(
            new HttpRequestException("refused"));

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(NetworkErrorText, viewModel.ReplyError);
        Assert.True(viewModel.HasReplyError);
        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal("Ответ клиенту", viewModel.Draft);
        Assert.False(viewModel.IsSending);
        Assert.Null(viewModel.Announcement);
        Assert.Equal(1, harness.Api.SendCalls);
        Assert.Equal(0, harness.Api.GetCalls);

        // Неудачная отправка не меняет ни показанную ленту, ни сохранённую копию.
        Assert.Equal("Не могу отменить запись", Assert.Single(viewModel.Messages).Body);
        var entry = await harness.Cache.ReadAsync<AdminSupportRequestDetailResponse>(
            CacheKey(RequestId));

        Assert.NotNull(entry);
        Assert.Single(entry!.Value.Messages);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task Close_OfflineWithCachedDetail_KeepsCacheAndShownState()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(RequestId), Detail(messages: [Message()]));
        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;
        harness.Api.Close = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            new HttpRequestException("refused"));

        await viewModel.CloseAsync();

        Assert.Equal(NetworkErrorText, viewModel.ActionError);
        Assert.True(viewModel.HasActionError);
        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.False(viewModel.IsClosed);
        Assert.True(viewModel.IsAwaitingSupport);
        Assert.Null(viewModel.Announcement);
        Assert.False(viewModel.IsActing);
        Assert.Equal(1, harness.Api.CloseCalls);
        Assert.Equal(0, harness.Api.GetCalls);

        var entry = await harness.Cache.ReadAsync<AdminSupportRequestDetailResponse>(
            CacheKey(RequestId));

        Assert.NotNull(entry);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, entry!.Value.Status);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task Close_OnlineSuccess_UpdatesCachedSnapshotAndClearsNotice()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(RequestId), Detail(messages: [Message()]));
        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.HasOfflineNotice);

        var changedAt = Now.AddHours(1);

        harness.Connectivity.IsOnline = true;
        harness.Clock.Now = changedAt;
        harness.Api.Close = _ => Task.FromResult(
            Detail(status: SupportRequestStatus.Closed, messages: [Message()]));

        await viewModel.CloseAsync();

        Assert.True(viewModel.IsClosed);
        Assert.Equal("Обращение закрыто.", viewModel.Announcement);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(0, harness.Api.GetCalls);

        var entry = await harness.Cache.ReadAsync<AdminSupportRequestDetailResponse>(
            CacheKey(RequestId));

        Assert.NotNull(entry);
        Assert.Equal(SupportRequestStatus.Closed, entry!.Value.Status);
        Assert.Equal(changedAt, entry.SavedAt);
    }

    [Fact]
    public async Task Reopen_OnlineSuccess_UpdatesCachedSnapshotAndClearsNotice()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(
            CacheKey(RequestId),
            Detail(status: SupportRequestStatus.Closed, messages: [Message()]));
        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsClosed);
        Assert.True(viewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Api.Reopen = _ => Task.FromResult(
            Detail(status: SupportRequestStatus.AwaitingSupport, messages: [Message()]));

        await viewModel.ReopenAsync();

        Assert.False(viewModel.IsClosed);
        Assert.True(viewModel.IsAwaitingSupport);
        Assert.Equal("Обращение переоткрыто.", viewModel.Announcement);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(0, harness.Api.GetCalls);

        var entry = await harness.Cache.ReadAsync<AdminSupportRequestDetailResponse>(
            CacheKey(RequestId));

        Assert.NotNull(entry);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, entry!.Value.Status);
    }

    [Fact]
    public async Task Send_OnlineSuccess_ReloadsAndWritesUpdatedCache()
    {
        using var harness = new Harness();
        await harness.InitializeWithDetailAsync(Detail(messages: [Message()]));

        var viewModel = harness.ViewModel;
        viewModel.Draft = "Привет клиенту";
        harness.Api.Send = (_, body, _) => Task.FromResult(Message(
            id: OperatorMessageId,
            sender: SupportMessageSender.Operator,
            body: body,
            author: Author()));
        harness.Api.GetRequest = _ => Task.FromResult(Detail(
            status: SupportRequestStatus.AwaitingCustomer,
            messages:
            [
                Message(),
                Message(
                    id: OperatorMessageId,
                    sender: SupportMessageSender.Operator,
                    body: "Привет клиенту",
                    author: Author()),
            ]));

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.Equal("Ответ отправлен.", viewModel.Announcement);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Equal(2, harness.Api.GetCalls);

        var entry = await harness.Cache.ReadAsync<AdminSupportRequestDetailResponse>(
            CacheKey(RequestId));

        Assert.NotNull(entry);
        Assert.Equal(SupportRequestStatus.AwaitingCustomer, entry!.Value.Status);
        Assert.Collection(
            entry.Value.Messages,
            first => Assert.Equal("Не могу отменить запись", first.Body),
            second => Assert.Equal("Привет клиенту", second.Body));
    }

    [Fact]
    public async Task InitializeAsync_CachedUnreadDetail_DoesNotMarkReadUntilFreshOnlineRead()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(
            CacheKey(RequestId),
            Detail(hasUnread: true, messages: [Message()]));
        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(0, harness.Api.MarkReadCalls);

        harness.Connectivity.IsOnline = true;
        harness.Api.GetRequest = _ => Task.FromResult(
            Detail(hasUnread: true, messages: [Message()]));

        await viewModel.AutoRefreshAsync();

        Assert.Equal(1, harness.Api.MarkReadCalls);
        Assert.Equal(RequestId, Assert.Single(harness.Api.MarkReadIds));
        Assert.False(viewModel.HasOfflineNotice);
        Assert.True(viewModel.ShowContent);
    }

    [Fact]
    public async Task InitializeAsync_DifferentRequestIds_UseDifferentCacheEntries()
    {
        using var harness = new Harness();
        harness.Api.GetRequest = _ => Task.FromResult(Detail(messages: [Message()]));

        await harness.InitializeAsync();

        Assert.NotNull(await harness.Cache.ReadAsync<AdminSupportRequestDetailResponse>(
            CacheKey(RequestId)));

        harness.Connectivity.IsOnline = false;
        harness.ViewModel.Initialize(OtherRequestId);

        await harness.ViewModel.InitializeAsync();

        // Сохранённой копии другого обращения нет: экран показывает прежнюю ошибку, а не
        // карточку первого обращения.
        Assert.False(harness.ViewModel.ShowContent);
        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.ReadError);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.GetCalls);
        Assert.Equal(RequestId, harness.Api.GetIds[0]);
        Assert.Null(await harness.Cache.ReadAsync<AdminSupportRequestDetailResponse>(
            CacheKey(OtherRequestId)));
        Assert.NotEqual(CacheKey(RequestId), CacheKey(OtherRequestId));
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_OfflineFailure_ShowsPreviousErrorWithoutNotice()
    {
        using var harness = new Harness(online: false, useOfflineReader: false);
        await harness.Cache.WriteAsync(CacheKey(RequestId), Detail(messages: [Message()]));
        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            new HttpRequestException("refused"));

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkErrorText, viewModel.ReadError);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_OnlineSuccess_WritesNoCacheAndShowsNoNotice()
    {
        using var harness = new Harness(useOfflineReader: false);
        harness.Api.GetRequest = _ => Task.FromResult(Detail(messages: [Message()]));

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.GetCalls);
        Assert.Null(await harness.Cache.ReadAsync<AdminSupportRequestDetailResponse>(
            CacheKey(RequestId)));
    }

    private static string CacheKey(Guid requestId) =>
        CacheKeys.User($"admin:support-request:{requestId:D}");

    private static AdminSupportRequestDetailResponse Detail(
        Guid? id = null,
        SupportRequestStatus status = SupportRequestStatus.AwaitingSupport,
        bool hasUnread = false,
        string fullName = "Ева Клиентова",
        string email = "eva@example.com",
        UserRole role = UserRole.Customer,
        bool isActive = true,
        bool isEmailVerified = true,
        SupportTopic topic = SupportTopic.Payment,
        IReadOnlyList<AdminSupportMessageResponse>? messages = null,
        IReadOnlyList<AdminSupportRecentBookingResponse>? bookings = null,
        DateTimeOffset? createdAt = null) => new(
        id ?? RequestId,
        topic,
        status,
        hasUnread,
        createdAt ?? CreatedAt,
        LastMessageAt,
        status == SupportRequestStatus.Closed ? LastMessageAt : null,
        new AdminSupportCustomerDetailResponse(
            CustomerId,
            email,
            fullName,
            role,
            isActive,
            isEmailVerified,
            CreatedAt),
        bookings ?? [],
        messages ?? []);

    private static AdminSupportMessageResponse Message(
        Guid? id = null,
        SupportMessageSender sender = SupportMessageSender.Customer,
        string body = "Не могу отменить запись",
        AdminSupportMessageAuthorResponse? author = null,
        DateTimeOffset? createdAt = null) => new(
        id ?? MessageId,
        sender,
        body,
        createdAt ?? LastMessageAt,
        author);

    private static AdminSupportMessageAuthorResponse Author(
        string fullName = "Админ Поддержки",
        string email = "admin@example.com") => new(
        AuthorId,
        email,
        fullName,
        UserRole.Admin);

    private static AdminSupportRecentBookingResponse Booking(
        string salonTimeZoneId = "Europe/Moscow",
        BookingStatus status = BookingStatus.Confirmed,
        Guid? id = null) => new(
        id ?? BookingId,
        new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero),
        status,
        "Стрижка",
        "Игорь Мастер",
        "Салон на Тверской",
        salonTimeZoneId);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Цикл с мгновенной паузой: секунды расписания в тесте не тратятся.
    /// </summary>
    private static AutoRetryLoop FastRetry() =>
        new(
            static (_, _) => Task.CompletedTask,
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Собранная карточка: сессия с парой, подменённый клиент, кэш в памяти и управляемые
    /// сеть и часы.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(
            bool online = true,
            bool useOfflineReader = true,
            InMemoryLocalCache? cache = null,
            MutableClock? clock = null)
        {
            Store.Tokens = new StoredTokens("access-admin-support", "refresh-admin-support");
            Connectivity = new SwitchableConnectivity { IsOnline = online };
            Clock = clock ?? new MutableClock(Now);
            Cache = cache ?? new InMemoryLocalCache(Clock);
            Session = new TokenSession(Store);
            ViewModel = new AdminSupportRequestViewModel(
                Api,
                Session,
                Clock,
                FastRetry(),
                useOfflineReader ? new OfflineReader(Cache, Connectivity, Clock) : null);
        }

        public FakeAdminSupportApi Api { get; } = new();

        public FakeTokenStore Store { get; } = new();

        public SwitchableConnectivity Connectivity { get; }

        public MutableClock Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public TokenSession Session { get; }

        public AdminSupportRequestViewModel ViewModel { get; }

        public async Task InitializeAsync()
        {
            ViewModel.Initialize(RequestId);

            await ViewModel.InitializeAsync();
        }

        public async Task InitializeWithDetailAsync(AdminSupportRequestDetailResponse detail)
        {
            Api.GetRequest = _ => Task.FromResult(detail);

            await InitializeAsync();
        }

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

    /// <summary>
    /// Подменённый клиент админской поддержки: чтение карточки, ответ, отметка прочтения,
    /// закрытие и переоткрытие.
    /// </summary>
    private sealed class FakeAdminSupportApi : IAdminSupportApi
    {
        public int GetCalls { get; private set; }

        public List<Guid> GetIds { get; } = [];

        public Func<Guid, Task<AdminSupportRequestDetailResponse>> GetRequest { get; set; } =
            _ => Task.FromResult(Detail());

        public int SendCalls { get; private set; }

        public Func<Guid, string, string, Task<AdminSupportMessageResponse>> Send { get; set; } =
            (_, body, _) => Task.FromResult(Message(
                id: OperatorMessageId,
                sender: SupportMessageSender.Operator,
                body: body,
                author: Author()));

        public int MarkReadCalls { get; private set; }

        public List<Guid> MarkReadIds { get; } = [];

        public Func<Guid, Task> MarkRead { get; set; } = _ => Task.CompletedTask;

        public int CloseCalls { get; private set; }

        public Func<Guid, Task<AdminSupportRequestDetailResponse>> Close { get; set; } =
            _ => Task.FromResult(Detail(status: SupportRequestStatus.Closed));

        public int ReopenCalls { get; private set; }

        public Func<Guid, Task<AdminSupportRequestDetailResponse>> Reopen { get; set; } =
            _ => Task.FromResult(Detail());

        public Task<PagedResponse<AdminSupportRequestSummaryResponse>> GetRequestsAsync(
                AdminSupportFilter filter,
                string? cursor,
                int pageSize,
                CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает очередь.");

        public Task<AdminSupportRequestDetailResponse> GetRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default)
        {
            GetCalls++;
            GetIds.Add(requestId);

            return GetRequest(requestId);
        }

        public Task<AdminSupportMessageResponse> SendMessageAsync(
            Guid requestId,
            string body,
            string clientMessageId,
            CancellationToken cancellationToken = default)
        {
            SendCalls++;

            return Send(requestId, body, clientMessageId);
        }

        public Task MarkReadAsync(Guid requestId, CancellationToken cancellationToken = default)
        {
            MarkReadCalls++;
            MarkReadIds.Add(requestId);

            return MarkRead(requestId);
        }

        public Task<AdminSupportRequestDetailResponse> CloseRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default)
        {
            CloseCalls++;

            return Close(requestId);
        }

        public Task<AdminSupportRequestDetailResponse> ReopenRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default)
        {
            ReopenCalls++;

            return Reopen(requestId);
        }
    }

    /// <summary>
    /// Подменённое хранилище пары.
    /// </summary>
    private sealed class FakeTokenStore : ITokenStore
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
}
