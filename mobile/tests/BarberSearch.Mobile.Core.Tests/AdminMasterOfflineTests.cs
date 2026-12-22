using System.Collections.Concurrent;
using System.Net;
using BarberSearch.Contracts.BarberProfiles.Admin;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Common;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Admin;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Карточка мастера админки с локальным кэшем: онлайн пишет последний профиль под ключом
/// мастера, офлайн показывает сохранённую карточку с пометкой, а без записи и при
/// терминальном отказе ведёт себя как раньше.
/// </summary>
/// <remarks>
/// Используются настоящий <see cref="OfflineReader"/> над <see cref="InMemoryLocalCache"/> и
/// управляемая сеть с фиксированными часами: проверяются ключ, срок жизни, то, что превью
/// не кэшируются и из кэша не загружаются, что решение о подтверждении офлайн не трогает кэш
/// и показанную карточку, и прежнее поведение без ридера.
/// </remarks>
public sealed class AdminMasterOfflineTests
{
    private static readonly Guid MasterId = Guid.Parse("9e200000-0000-4000-8000-0000000000a6");
    private static readonly Guid OtherMasterId = Guid.Parse("9e200000-0000-4000-8000-0000000000a7");
    private static readonly Guid UserId = Guid.Parse("9e200000-0000-4000-8000-0000000000a8");
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    private const string NetworkErrorText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    [Fact]
    public async Task InitializeAsync_OnlineSuccess_WritesDetailToUserCache()
    {
        using var harness = new Harness();
        harness.MastersApi.GetMaster = _ => Task.FromResult(DetailOf(photos: Photos()));
        harness.MediaApi.GetBytes = _ => Task.FromResult(new byte[] { 0x01, 0x02 });

        await harness.ViewModel.InitializeAsync(MasterId);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal("Иван Мастер", viewModel.DisplayName);

        var entry = await harness.Cache.ReadAsync<AdminBarberDetailResponse>(CacheKey(MasterId));

        Assert.NotNull(entry);
        Assert.Equal(MasterId, entry!.Value.Id);
        Assert.Equal("Иван Мастер", entry.Value.DisplayName);
        Assert.Equal("ivan@example.com", entry.Value.Email);
        Assert.Equal(Now, entry.SavedAt);
        Assert.Collection(
            entry.Value.Photos,
            first => Assert.Equal("Стрижка", first.Description),
            second => Assert.Equal("Борода", second.Description));

        // Ключ принадлежит только своему мастеру.
        Assert.Null(await harness.Cache.ReadAsync<AdminBarberDetailResponse>(CacheKey(OtherMasterId)));
        Assert.Equal("user:admin:master:9e200000-0000-4000-8000-0000000000a6", CacheKey(MasterId));

        // Онлайн превью читаются, но в сохранённой карточке их байтов нет.
        await viewModel.PreviewCompletion;
        Assert.False(harness.MediaApi.Urls.IsEmpty);
        Assert.Equal("/api/media/portfolio/work.webp", entry.Value.Photos[0].Url);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedDetail_ShowsProfileWithNoticeWithoutNetwork()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(MasterId), DetailOf(photos: Photos()));

        await harness.ViewModel.InitializeAsync(MasterId);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.Equal("Иван Мастер", viewModel.DisplayName);
        Assert.Equal("ivan@example.com", viewModel.Email);
        Assert.Equal("На проверке", viewModel.StatusText);
        Assert.Equal("6 из 6", viewModel.ReadinessDoneText);
        Assert.True(viewModel.HasPhotos);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.False(viewModel.ShowError);
        Assert.Equal(0, harness.MastersApi.Calls);

        // Превью — медиа: оно не кэшируется и из сохранённой карточки не загружается.
        Assert.Empty(harness.MediaApi.Urls);
        Assert.Null(viewModel.AvatarImageBytes);
        Assert.Collection(
            viewModel.Photos,
            first =>
            {
                Assert.Equal("Стрижка", first.Caption);
                Assert.Null(first.ImageBytes);
                Assert.False(first.ImageFailed);
            },
            second =>
            {
                Assert.Equal("Борода", second.Caption);
                Assert.Null(second.ImageBytes);
                Assert.False(second.ImageFailed);
            });
    }

    [Fact]
    public async Task InitializeAsync_OfflineAppearingAgain_KeepsCachedDetailAndNotice()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(MasterId), DetailOf());

        await harness.ViewModel.InitializeAsync(MasterId);
        await harness.ViewModel.InitializeAsync(MasterId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.Equal("Иван Мастер", harness.ViewModel.DisplayName);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(0, harness.MastersApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCachedDetail_ShowsPreviousNetworkErrorWithoutNetwork()
    {
        using var harness = new Harness(online: false);

        await harness.ViewModel.InitializeAsync(MasterId);

        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.LoadErrorText);
        Assert.Equal(0, harness.MastersApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithExpiredCache_ShowsPreviousNetworkError()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(MasterId), DetailOf());
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);

        await harness.ViewModel.InitializeAsync(MasterId);

        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.LoadErrorText);
        Assert.Equal(0, harness.MastersApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithOnlyOtherMastersCache_ShowsNetworkError()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(
            CacheKey(OtherMasterId),
            DetailOf(id: OtherMasterId, displayName: "Другой мастер"));

        await harness.ViewModel.InitializeAsync(MasterId);

        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.LoadErrorText);
        Assert.Equal(string.Empty, harness.ViewModel.DisplayName);
        Assert.Equal(0, harness.MastersApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_TransportFailureWithCachedDetail_ShowsCachedProfileWithNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(MasterId), DetailOf());
        harness.MastersApi.GetMaster = _ => Task.FromException<AdminBarberDetailResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync(MasterId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal(1, harness.MastersApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OnlineNotFoundWithCachedDetail_ShowsNotFoundWithoutNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(MasterId), DetailOf());
        harness.MastersApi.GetMaster = _ => Task.FromException<AdminBarberDetailResponse>(
            ApiError(HttpStatusCode.NotFound, "barberProfile.notFound"));

        await harness.ViewModel.InitializeAsync(MasterId);

        Assert.True(harness.ViewModel.IsNotFound);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.MastersApi.Calls);
        Assert.NotNull(await harness.Cache.ReadAsync<AdminBarberDetailResponse>(CacheKey(MasterId)));
    }

    [Fact]
    public async Task InitializeAsync_OnlineUnauthorizedWithCachedDetail_ClearsSessionWithoutNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(MasterId), DetailOf());
        harness.MastersApi.GetMaster = _ => Task.FromException<AdminBarberDetailResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.InitializeAsync(MasterId);

        Assert.True(harness.ViewModel.ShowSignInRequired);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.MastersApi.Calls);
        Assert.Null(harness.Store.Tokens);
        Assert.False(await harness.Session.IsAuthenticatedAsync());
    }

    [Fact]
    public async Task InitializeAsync_OnlineForbiddenWithCachedDetail_ShowsForbiddenWithoutNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(MasterId), DetailOf());
        harness.MastersApi.GetMaster = _ => Task.FromException<AdminBarberDetailResponse>(
            ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await harness.ViewModel.InitializeAsync(MasterId);

        Assert.True(harness.ViewModel.ShowForbidden);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.MastersApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_CachedThenFreshOnline_ClearsOfflineNoticeAndRefreshesCache()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(MasterId), DetailOf(displayName: "Старое имя"));
        await harness.ViewModel.InitializeAsync(MasterId);

        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal("Старое имя", harness.ViewModel.DisplayName);

        harness.Connectivity.IsOnline = true;
        harness.Clock.Now = Now.AddMinutes(5);
        harness.MastersApi.GetMaster = _ => Task.FromResult(DetailOf(displayName: "Новое имя"));

        await harness.ViewModel.RetryCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal("Новое имя", harness.ViewModel.DisplayName);
        Assert.Equal(1, harness.MastersApi.Calls);

        var entry = await harness.Cache.ReadAsync<AdminBarberDetailResponse>(CacheKey(MasterId));

        Assert.NotNull(entry);
        Assert.Equal("Новое имя", entry!.Value.DisplayName);
        Assert.Equal(Now.AddMinutes(5), entry.SavedAt);
    }

    [Fact]
    public async Task InitializeAsync_DifferentMasterIds_UseDifferentCacheEntries()
    {
        using var first = new Harness();
        first.MastersApi.GetMaster = id => Task.FromResult(
            DetailOf(id: id, displayName: id == MasterId ? "Первый мастер" : "Второй мастер"));
        await first.ViewModel.InitializeAsync(MasterId);

        first.Connectivity.IsOnline = false;
        using var second = new Harness(
            cache: first.Cache,
            clock: first.Clock,
            connectivity: first.Connectivity);
        await second.Cache.WriteAsync(
            CacheKey(OtherMasterId),
            DetailOf(id: OtherMasterId, displayName: "Второй мастер"));

        await second.ViewModel.InitializeAsync(OtherMasterId);

        Assert.Equal("Второй мастер", second.ViewModel.DisplayName);
        Assert.True(second.ViewModel.HasOfflineNotice);
        Assert.Equal(0, second.MastersApi.Calls);

        var firstEntry = await first.Cache.ReadAsync<AdminBarberDetailResponse>(CacheKey(MasterId));
        var secondEntry = await first.Cache.ReadAsync<AdminBarberDetailResponse>(CacheKey(OtherMasterId));

        Assert.NotNull(firstEntry);
        Assert.NotNull(secondEntry);
        Assert.Equal(MasterId, firstEntry!.Value.Id);
        Assert.Equal(OtherMasterId, secondEntry!.Value.Id);
        Assert.NotEqual(CacheKey(MasterId), CacheKey(OtherMasterId));
    }

    [Fact]
    public async Task VerifyAsync_OfflineWithCachedDetail_KeepsCacheAndShownState()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(MasterId), DetailOf());
        await harness.ViewModel.InitializeAsync(MasterId);
        harness.MastersApi.Verify = _ => Task.FromException(new HttpRequestException("refused"));

        var error = await harness.ViewModel.VerifyAsync();

        Assert.Equal(NetworkErrorText, error);
        Assert.Equal(NetworkErrorText, harness.ViewModel.ActionErrorText);
        Assert.True(harness.ViewModel.HasActionError);
        Assert.True(harness.ViewModel.ShowContent);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.False(harness.ViewModel.IsVerified);
        Assert.False(harness.ViewModel.IsBusy);
        Assert.Equal(1, harness.MastersApi.VerifyCalls);

        // Неудачное действие не меняет ни показанную карточку, ни сохранённую копию.
        var entry = await harness.Cache.ReadAsync<AdminBarberDetailResponse>(CacheKey(MasterId));

        Assert.NotNull(entry);
        Assert.False(entry!.Value.IsVerified);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task ConfirmUnverifyAsync_OfflineWithCachedDetail_KeepsCacheAndShownState()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(MasterId), DetailOf(isVerified: true));
        await harness.ViewModel.InitializeAsync(MasterId);
        harness.ViewModel.OpenUnverifyPanelCommand.Execute(null);
        harness.MastersApi.Unverify = _ => Task.FromException(new HttpRequestException("refused"));

        var error = await harness.ViewModel.ConfirmUnverifyAsync();

        Assert.Equal(NetworkErrorText, error);
        Assert.Equal(NetworkErrorText, harness.ViewModel.ActionErrorText);
        Assert.True(harness.ViewModel.ShowContent);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.True(harness.ViewModel.IsVerified);
        Assert.True(harness.ViewModel.IsUnverifyPanelOpen);
        Assert.False(harness.ViewModel.IsBusy);
        Assert.Equal(1, harness.MastersApi.UnverifyCalls);

        var entry = await harness.Cache.ReadAsync<AdminBarberDetailResponse>(CacheKey(MasterId));

        Assert.NotNull(entry);
        Assert.True(entry!.Value.IsVerified);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_IgnoresCachedDetailAndReadsApi()
    {
        using var harness = new Harness(online: false, useOfflineReader: false);
        await harness.Cache.WriteAsync(CacheKey(MasterId), DetailOf());
        harness.MastersApi.GetMaster = _ => Task.FromException<AdminBarberDetailResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync(MasterId);

        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.LoadErrorText);
        Assert.Equal(1, harness.MastersApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_OnlineSuccess_WritesNoCacheAndShowsNoNotice()
    {
        using var harness = new Harness(useOfflineReader: false);
        harness.MastersApi.GetMaster = _ => Task.FromResult(DetailOf());

        await harness.ViewModel.InitializeAsync(MasterId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.MastersApi.Calls);
        Assert.Null(await harness.Cache.ReadAsync<AdminBarberDetailResponse>(CacheKey(MasterId)));
    }

    private static string CacheKey(Guid masterId) =>
        CacheKeys.User($"admin:master:{masterId:D}");

    private static AdminBarberDetailResponse DetailOf(
        Guid? id = null,
        string displayName = "Иван Мастер",
        bool isActive = true,
        bool isVerified = false,
        IReadOnlyList<BarberProfilePhotoResponse>? photos = null) =>
        new(
            id ?? MasterId,
            UserId,
            displayName,
            "ivan@example.com",
            "+7 900 000-00-00",
            "/api/media/avatars/ivan.webp",
            Grade.MiddleBarber,
            "Стригу с 2015 года.",
            9,
            4.8m,
            12,
            isActive,
            isVerified,
            new AdminBarberReadinessResponse(
                true,
                true,
                3,
                1,
                5,
                photos?.Count ?? 0),
            new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 15, 12, 30, 0, TimeSpan.Zero),
            photos ?? [],
            false,
            PhotoModerationStatus.Approved,
            null);

    private static IReadOnlyList<BarberProfilePhotoResponse> Photos() =>
    [
        PhotoOf("Стрижка"),
        PhotoOf("Борода"),
    ];

    private static BarberProfilePhotoResponse PhotoOf(string? description) =>
        new(
            Guid.CreateVersion7(),
            "/api/media/portfolio/work.webp",
            "/api/media/portfolio/work.webp?size=md",
            description,
            0,
            true,
            false,
            PhotoModerationStatus.Approved,
            null);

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
    /// Собранная карточка: сессия, подменённый клиент, кэш в памяти и управляемые сеть и часы.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(
            bool online = true,
            bool useOfflineReader = true,
            InMemoryLocalCache? cache = null,
            MutableClock? clock = null,
            SwitchableConnectivity? connectivity = null)
        {
            Store.Tokens = new StoredTokens("access-admin-master", "refresh-admin-master");
            Connectivity = connectivity ?? new SwitchableConnectivity { IsOnline = online };
            Clock = clock ?? new MutableClock(Now);
            Cache = cache ?? new InMemoryLocalCache(Clock);
            Session = new TokenSession(Store);
            ViewModel = new AdminMasterViewModel(
                MastersApi,
                ApiOptions,
                Session,
                Clock,
                FastRetry(),
                MediaApi,
                useOfflineReader ? new OfflineReader(Cache, Connectivity, Clock) : null);
        }

        public BarberSearchApiOptions ApiOptions { get; } =
            BarberSearchApiOptions.FromBaseAddress("http://localhost:5243");

        public FakeAdminMastersApi MastersApi { get; } = new();

        public FakeAdminMediaApi MediaApi { get; } = new();

        public FakeTokenStore Store { get; } = new();

        public SwitchableConnectivity Connectivity { get; }

        public MutableClock Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public TokenSession Session { get; }

        public AdminMasterViewModel ViewModel { get; }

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
    /// Подменённый клиент мастеров: карточка и записи подтверждения.
    /// </summary>
    private sealed class FakeAdminMastersApi : IAdminMastersApi
    {
        public int Calls { get; private set; }

        public int VerifyCalls { get; private set; }

        public int UnverifyCalls { get; private set; }

        public Func<Guid, Task<AdminBarberDetailResponse>> GetMaster { get; set; } =
            _ => Task.FromResult(DetailOf());

        public Func<Guid, Task> Verify { get; set; } = _ => Task.CompletedTask;

        public Func<Guid, Task> Unverify { get; set; } = _ => Task.CompletedTask;

        public Task<PagedResponse<AdminBarberResponse>> GetMastersAsync(
            AdminMasterFilter filter,
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает очередь.");

        public Task<AdminBarberDetailResponse> GetMasterAsync(
            Guid masterId,
            CancellationToken cancellationToken = default)
        {
            Calls++;

            return GetMaster(masterId);
        }

        public Task VerifyMasterAsync(Guid barberProfileId, CancellationToken cancellationToken = default)
        {
            VerifyCalls++;

            return Verify(barberProfileId);
        }

        public Task UnverifyMasterAsync(Guid barberProfileId, CancellationToken cancellationToken = default)
        {
            UnverifyCalls++;

            return Unverify(barberProfileId);
        }
    }

    /// <summary>
    /// Подменённый клиент превью: отдаёт байты по адресу и запоминает запросы.
    /// </summary>
    private sealed class FakeAdminMediaApi : IAdminMediaApi
    {
        public ConcurrentQueue<string> Urls { get; } = new();

        public Func<string, Task<byte[]>> GetBytes { get; set; } =
            _ => Task.FromResult(new byte[] { 0x01 });

        public Task<byte[]> GetBytesAsync(string url, CancellationToken cancellationToken = default)
        {
            Urls.Enqueue(url);

            return GetBytes(url);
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
