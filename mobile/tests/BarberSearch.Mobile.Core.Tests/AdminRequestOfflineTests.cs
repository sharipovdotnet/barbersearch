using System.Net;
using BarberSearch.Contracts.BarberRequests.Admin;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.BarberRequests;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Admin;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Карточка заявки «Стать мастером» с локальным кэшем: онлайн пишет последнюю заявку под
/// ключом заявки, офлайн показывает сохранённую карточку с пометкой, а без записи и при
/// терминальном отказе ведёт себя как раньше.
/// </summary>
/// <remarks>
/// Используются настоящий <see cref="OfflineReader"/> над <see cref="InMemoryLocalCache"/> и
/// управляемая сеть с фиксированными часами: проверяются ключ, срок жизни, то, что решения
/// администратора офлайн не трогают кэш и показанную карточку, и прежнее поведение без
/// ридера.
/// </remarks>
public sealed class AdminRequestOfflineTests
{
    private static readonly Guid RequestId = Guid.Parse("9e300000-0000-4000-8000-0000000000b1");
    private static readonly Guid OtherRequestId = Guid.Parse("9e300000-0000-4000-8000-0000000000b2");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    private const string NetworkErrorText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    [Fact]
    public async Task InitializeAsync_OnlineSuccess_WritesRequestToUserCache()
    {
        using var harness = new Harness();
        harness.Api.GetRequest = _ => Task.FromResult(RequestOf(RequestId));

        await harness.InitializeAsync(RequestId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);

        var entry = await harness.Cache.ReadAsync<AdminBarberRequestResponse>(CacheKey(RequestId));

        Assert.NotNull(entry);
        Assert.Equal(RequestId, entry!.Value.Id);
        Assert.Equal("Игорь Мастер", entry.Value.DisplayName);
        Assert.Equal("Игорь Иванов", entry.Value.Applicant.FullName);
        Assert.Equal(Now, entry.SavedAt);
        Assert.Null(await harness.Cache.ReadAsync<AdminBarberRequestResponse>(CacheKey(OtherRequestId)));
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedRequest_ShowsCardWithNoticeWithoutNetwork()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(RequestId), RequestOf(RequestId));

        await harness.InitializeAsync(RequestId);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.ShowDecision);
        Assert.Equal("Игорь Мастер", viewModel.DisplayNameText);
        Assert.Equal("Игорь Иванов", viewModel.ApplicantNameText);
        Assert.Equal("Москва", viewModel.CityText);
        Assert.Equal("На рассмотрении", viewModel.StatusText);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.False(viewModel.ShowError);
        Assert.Equal(0, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedRejectedRequest_ShowsRejectionAndHidesDecision()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(
            CacheKey(RequestId),
            RequestOf(
                RequestId,
                status: BarberRequestStatus.Rejected,
                reviewedAt: new DateTimeOffset(2026, 12, 16, 12, 30, 0, TimeSpan.Zero),
                rejectionReason: "Мало опыта"));

        await harness.InitializeAsync(RequestId);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.IsRejected);
        Assert.False(viewModel.ShowDecision);
        Assert.Equal("Мало опыта", viewModel.RejectionReasonText);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(0, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCachedRequest_ShowsPreviousNetworkErrorWithoutNetwork()
    {
        using var harness = new Harness(online: false);

        await harness.InitializeAsync(RequestId);

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.ShowDecision);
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
        await harness.Cache.WriteAsync(CacheKey(RequestId), RequestOf(RequestId));
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);

        await harness.InitializeAsync(RequestId);

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkErrorText, viewModel.ReadError);
        Assert.Equal(0, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_TransportFailureWithCachedRequest_ShowsCachedCardWithNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(RequestId), RequestOf(RequestId));
        harness.Api.GetRequest = _ => Task.FromException<AdminBarberRequestResponse>(
            new HttpRequestException("refused"));

        await harness.InitializeAsync(RequestId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_ServerErrorWithCachedRequest_ShowsCachedCardWithNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(RequestId), RequestOf(RequestId));
        harness.Api.GetRequest = _ => Task.FromException<AdminBarberRequestResponse>(
            ApiError(HttpStatusCode.InternalServerError, "internal.database"));

        await harness.InitializeAsync(RequestId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_OnlineNotFoundWithCachedRequest_ShowsNotFoundWithoutNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(RequestId), RequestOf(RequestId));
        harness.Api.GetRequest = _ => Task.FromException<AdminBarberRequestResponse>(
            ApiError(HttpStatusCode.NotFound, "barberRequest.notFound"));

        await harness.InitializeAsync(RequestId);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowNotFound);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.GetCalls);
        Assert.NotNull(await harness.Cache.ReadAsync<AdminBarberRequestResponse>(CacheKey(RequestId)));
    }

    [Fact]
    public async Task InitializeAsync_OnlineUnauthorizedWithCachedRequest_ClearsSessionWithoutNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(RequestId), RequestOf(RequestId));
        harness.Api.GetRequest = _ => Task.FromException<AdminBarberRequestResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.InitializeAsync(RequestId);

        var viewModel = harness.ViewModel;

        Assert.False(await harness.Session.IsAuthenticatedAsync());
        Assert.Null(harness.Store.Tokens);
        Assert.True(viewModel.ShowSignInRequired);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_OnlineForbiddenWithCachedRequest_ShowsForbiddenWithoutNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(RequestId), RequestOf(RequestId));
        harness.Api.GetRequest = _ => Task.FromException<AdminBarberRequestResponse>(
            ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await harness.InitializeAsync(RequestId);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowForbidden);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_CachedThenFreshOnline_ClearsNoticeAndUpdatesCache()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(
            CacheKey(RequestId),
            RequestOf(RequestId, displayName: "Старое имя"));
        await harness.InitializeAsync(RequestId);

        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal("Старое имя", harness.ViewModel.DisplayNameText);

        harness.Connectivity.IsOnline = true;
        harness.Clock.Now = Now.AddMinutes(5);
        harness.Api.GetRequest = _ => Task.FromResult(RequestOf(RequestId, displayName: "Новое имя"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal("Новое имя", harness.ViewModel.DisplayNameText);
        Assert.Equal(1, harness.Api.GetCalls);

        var entry = await harness.Cache.ReadAsync<AdminBarberRequestResponse>(CacheKey(RequestId));

        Assert.NotNull(entry);
        Assert.Equal("Новое имя", entry!.Value.DisplayName);
        Assert.Equal(harness.Clock.Now, entry.SavedAt);
    }

    [Fact]
    public async Task InitializeAsync_CachedThenNotFound_HidesCardAndClearsNotice()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(RequestId), RequestOf(RequestId));
        await harness.InitializeAsync(RequestId);

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Api.GetRequest = _ => Task.FromException<AdminBarberRequestResponse>(
            ApiError(HttpStatusCode.NotFound, "barberRequest.notFound"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowNotFound);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_DifferentRequestIds_UseDifferentCacheEntries()
    {
        using var first = new Harness();
        first.Api.GetRequest = id => Task.FromResult(RequestOf(id, displayName: "Заявка A"));
        await first.InitializeAsync(RequestId);

        using var second = new Harness(online: false, cache: first.Cache, clock: first.Clock);
        await second.Cache.WriteAsync(
            CacheKey(OtherRequestId),
            RequestOf(OtherRequestId, displayName: "Заявка B"));
        await second.InitializeAsync(OtherRequestId);

        Assert.Equal("Заявка B", second.ViewModel.DisplayNameText);
        Assert.True(second.ViewModel.HasOfflineNotice);
        Assert.Equal(0, second.Api.GetCalls);
        Assert.NotEqual(CacheKey(RequestId), CacheKey(OtherRequestId));

        var firstEntry = await first.Cache.ReadAsync<AdminBarberRequestResponse>(CacheKey(RequestId));
        var secondEntry = await first.Cache.ReadAsync<AdminBarberRequestResponse>(CacheKey(OtherRequestId));

        Assert.NotNull(firstEntry);
        Assert.NotNull(secondEntry);
        Assert.Equal(RequestId, firstEntry!.Value.Id);
        Assert.Equal(OtherRequestId, secondEntry!.Value.Id);
    }

    [Fact]
    public async Task ApproveAsync_OfflineWithCachedRequest_ReturnsNetworkTextAndKeepsCacheAndCard()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(RequestId), RequestOf(RequestId));
        await harness.InitializeAsync(RequestId);
        harness.Api.Approve = _ => Task.FromException(new HttpRequestException("refused"));

        var error = await harness.ViewModel.ApproveAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(NetworkErrorText, error);
        Assert.Equal(NetworkErrorText, viewModel.ActionError);
        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.IsPending);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.False(viewModel.IsActing);
        Assert.Equal(1, harness.Api.ApproveCalls);
        Assert.Equal(RequestId, harness.Api.ApprovedRequestId);

        // Неудачное решение не применяется ни к карточке, ни к сохранённой копии.
        var entry = await harness.Cache.ReadAsync<AdminBarberRequestResponse>(CacheKey(RequestId));

        Assert.NotNull(entry);
        Assert.Equal(BarberRequestStatus.Pending, entry!.Value.Status);
        Assert.Null(entry.Value.RejectionReason);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task RejectAsync_OfflineWithCachedRequest_ReturnsNetworkTextAndKeepsCacheAndCard()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(RequestId), RequestOf(RequestId));
        await harness.InitializeAsync(RequestId);
        harness.ViewModel.StartRejectionCommand.Execute(null);
        harness.ViewModel.RejectionReason = "Мало опыта";
        harness.Api.Reject = (_, _) => Task.FromException(new HttpRequestException("refused"));

        var error = await harness.ViewModel.RejectAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(NetworkErrorText, error);
        Assert.Equal(NetworkErrorText, viewModel.ActionError);
        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.IsPending);
        Assert.True(viewModel.IsRejecting);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.False(viewModel.IsActing);
        Assert.Equal(1, harness.Api.RejectCalls);
        Assert.Equal("Мало опыта", harness.Api.RejectedReason);

        var entry = await harness.Cache.ReadAsync<AdminBarberRequestResponse>(CacheKey(RequestId));

        Assert.NotNull(entry);
        Assert.Equal(BarberRequestStatus.Pending, entry!.Value.Status);
        Assert.Null(entry.Value.RejectionReason);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_IgnoresCacheAndReadsApi()
    {
        using var harness = new Harness(online: false, useOfflineReader: false);
        await harness.Cache.WriteAsync(CacheKey(RequestId), RequestOf(RequestId));
        harness.Api.GetRequest = _ => Task.FromException<AdminBarberRequestResponse>(
            new HttpRequestException("refused"));

        await harness.InitializeAsync(RequestId);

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
        harness.Api.GetRequest = _ => Task.FromResult(RequestOf(RequestId));

        await harness.InitializeAsync(RequestId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.GetCalls);
        Assert.Null(await harness.Cache.ReadAsync<AdminBarberRequestResponse>(CacheKey(RequestId)));
    }

    private static string CacheKey(Guid requestId) =>
        CacheKeys.User($"admin:request:{requestId:D}");

    private static AdminBarberRequestResponse RequestOf(
        Guid id,
        string displayName = "Игорь Мастер",
        string city = "Москва",
        string? about = "Стригу с 2018 года.",
        BarberRequestStatus status = BarberRequestStatus.Pending,
        DateTimeOffset? reviewedAt = null,
        string? rejectionReason = null,
        string? phoneNumber = null) =>
        new(
            id,
            status,
            displayName,
            5,
            city,
            about,
            false,
            new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero),
            reviewedAt,
            rejectionReason,
            null,
            phoneNumber,
            new AdminBarberRequestApplicantResponse(
                Guid.CreateVersion7(),
                "Игорь Иванов",
                "igor@example.com"));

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
    /// Собранная карточка: сессия с парой, подменённый клиент, кэш в памяти и управляемые сеть и часы.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(
            bool online = true,
            bool useOfflineReader = true,
            InMemoryLocalCache? cache = null,
            MutableClock? clock = null)
        {
            Store.Tokens = new StoredTokens("access-admin-request", "refresh-admin-request");
            Connectivity = new SwitchableConnectivity { IsOnline = online };
            Clock = clock ?? new MutableClock(Now);
            Cache = cache ?? new InMemoryLocalCache(Clock);
            Session = new TokenSession(Store);
            ViewModel = new AdminRequestViewModel(
                Api,
                Session,
                Clock,
                FastRetry(),
                useOfflineReader ? new OfflineReader(Cache, Connectivity, Clock) : null);
        }

        public FakeAdminRequestsApi Api { get; } = new();

        public FakeTokenStore Store { get; } = new();

        public SwitchableConnectivity Connectivity { get; }

        public MutableClock Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public TokenSession Session { get; }

        public AdminRequestViewModel ViewModel { get; }

        public async Task InitializeAsync(Guid requestId)
        {
            ViewModel.Initialize(requestId);

            await ViewModel.InitializeAsync();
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
    /// Подменённый клиент заявок: карточка по id и два решения.
    /// </summary>
    private sealed class FakeAdminRequestsApi : IAdminRequestsApi
    {
        public int GetCalls { get; private set; }

        public int ApproveCalls { get; private set; }

        public int RejectCalls { get; private set; }

        public Guid? ApprovedRequestId { get; private set; }

        public string? RejectedReason { get; private set; }

        public Func<Guid, Task<AdminBarberRequestResponse>> GetRequest { get; set; } =
            _ => Task.FromResult(RequestOf(RequestId));

        public Func<Guid, Task> Approve { get; set; } = _ => Task.CompletedTask;

        public Func<Guid, string, Task> Reject { get; set; } = (_, _) => Task.CompletedTask;

        public Task<PagedResponse<AdminBarberRequestResponse>> GetRequestsAsync(
            AdminRequestListFilter filter,
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает очередь.");

        public Task<AdminBarberRequestResponse> GetRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default)
        {
            GetCalls++;

            return GetRequest(requestId);
        }

        public Task ApproveRequestAsync(Guid requestId, CancellationToken cancellationToken = default)
        {
            ApproveCalls++;
            ApprovedRequestId = requestId;

            return Approve(requestId);
        }

        public Task RejectRequestAsync(
            Guid requestId,
            string reason,
            CancellationToken cancellationToken = default)
        {
            RejectCalls++;
            RejectedReason = reason;

            return Reject(requestId, reason);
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
