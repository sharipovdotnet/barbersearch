using System.Net;
using BarberSearch.Contracts.Admin;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Common;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Admin;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-чтения экрана «Фотографии»: два независимых снимка, курсор, пометка и решения.
/// </summary>
/// <remarks>
/// Кэш в памяти и фиксированные часы: проверяется поведение очередей, а не файловая система.
/// Сетевую подсказку переключает тест, а ридер настоящий — экран не должен знать о сети сам.
/// </remarks>
public sealed class AdminPhotosOfflineTests
{
    private const string AvatarsKey = "user:admin:photos:avatars";
    private const string PortfolioKey = "user:admin:photos:portfolio";
    private const string NetworkErrorText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid AvatarUserId = Guid.Parse("9e100000-0000-4000-8000-0000000000a1");
    private static readonly Guid BarberProfileId = Guid.Parse("9e100000-0000-4000-8000-0000000000b1");
    private static readonly Guid PhotoId = Guid.Parse("9e100000-0000-4000-8000-0000000000b2");
    private static readonly DateTimeOffset SubmittedAt =
        new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly byte[] PreviewBytes = [0xFF, 0xD8, 0xFF, 0xE0];

    [Fact]
    public async Task InitializeAsync_OnlineAvatars_WritesSnapshotUnderUserKey()
    {
        var harness = new OfflineHarness();
        harness.Api.GetAvatars = (_, _) => Task.FromResult(AvatarPage(
            [AvatarOf(), AvatarOf(id: Guid.CreateVersion7(), lastName: "Петров")],
            "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.False(harness.ViewModel.Avatars.HasOfflineNotice);
        Assert.Equal(AvatarsKey, CacheKeys.User("admin:photos:avatars"));

        var entry = await harness.Cache.ReadAsync<PagedResponse<AdminAvatarPhotoResponse>>(AvatarsKey);

        Assert.NotNull(entry);
        Assert.Collection(
            entry!.Value.Items,
            first => Assert.Equal(AvatarUserId, first.UserId),
            second => Assert.Equal("Петров", second.LastName));
        Assert.Equal("cursor-1", entry.Value.NextCursor);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task InitializeAsync_OnlinePortfolio_WritesIndependentSnapshotUnderItsKey()
    {
        var harness = new OfflineHarness();
        harness.Api.GetAvatars = (_, _) => Task.FromResult(AvatarPage([AvatarOf()], "avatar-cursor"));
        harness.Api.GetPortfolio = (_, _) => Task.FromResult(
            PortfolioPage([PortfolioOf()], "portfolio-cursor"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.ShowPortfolioCommand.ExecuteAsync(null);

        Assert.Equal(PortfolioKey, CacheKeys.User("admin:photos:portfolio"));

        var avatars = await harness.Cache.ReadAsync<PagedResponse<AdminAvatarPhotoResponse>>(AvatarsKey);
        var portfolio = await harness.Cache.ReadAsync<PagedResponse<AdminPortfolioPhotoResponse>>(PortfolioKey);

        Assert.NotNull(avatars);
        Assert.Single(avatars!.Value.Items);
        Assert.Equal("avatar-cursor", avatars.Value.NextCursor);
        Assert.NotNull(portfolio);
        Assert.Single(portfolio!.Value.Items);
        Assert.Equal("portfolio-cursor", portfolio.Value.NextCursor);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithSnapshot_RestoresItemsCursorAndNoticeWithoutPreviews()
    {
        var online = new OfflineHarness();
        online.Api.GetAvatars = (_, _) => Task.FromResult(AvatarPage(
            [AvatarOf(), AvatarOf(id: Guid.CreateVersion7(), lastName: "Петров")],
            "cursor-1"));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.True(offline.ViewModel.IsAvatarsSelected);
        Assert.True(offline.ViewModel.Avatars.ShowContent);
        Assert.True(offline.ViewModel.Avatars.Items.Count == 2);
        Assert.Equal("Артём Соколов", offline.ViewModel.Avatars.Items[0].OwnerName);
        Assert.Equal("Артём Петров", offline.ViewModel.Avatars.Items[1].OwnerName);
        Assert.True(offline.ViewModel.Avatars.CanLoadMore);
        Assert.True(offline.ViewModel.Avatars.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), offline.ViewModel.Avatars.OfflineNotice);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), offline.ViewModel.OfflineNotice);
        Assert.False(offline.ViewModel.Avatars.ShowError);
        Assert.Equal(0, offline.Api.AvatarCalls);
        Assert.Equal(0, offline.Api.PortfolioCalls);

        // Медиа не кэшируется: сохранённые строки показываются с подложкой и без похода в сеть.
        Assert.Empty(offline.Media.Requests);
        Assert.Null(offline.ViewModel.Avatars.Items[0].ImageBytes);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithPortfolioSnapshot_RestoresItemsAndNotice()
    {
        var online = new OfflineHarness();
        online.Api.GetAvatars = (_, _) => Task.FromResult(AvatarPage([AvatarOf()], "avatar-cursor"));
        online.Api.GetPortfolio = (_, _) => Task.FromResult(
            PortfolioPage([PortfolioOf()], "portfolio-cursor"));
        await online.ViewModel.InitializeAsync();
        await online.ViewModel.ShowPortfolioCommand.ExecuteAsync(null);

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);

        await offline.ViewModel.InitializeAsync();
        await offline.ViewModel.ShowPortfolioCommand.ExecuteAsync(null);

        Assert.True(offline.ViewModel.IsPortfolioSelected);
        var item = Assert.Single(offline.ViewModel.Portfolio.Items);
        Assert.Equal("Артём Соколов", item.OwnerName);
        Assert.True(offline.ViewModel.Portfolio.CanLoadMore);
        Assert.True(offline.ViewModel.Portfolio.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), offline.ViewModel.Portfolio.OfflineNotice);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), offline.ViewModel.OfflineNotice);
        Assert.False(offline.ViewModel.Portfolio.ShowError);
        Assert.Equal(0, offline.Api.AvatarCalls);
        Assert.Equal(0, offline.Api.PortfolioCalls);
        Assert.Empty(offline.Media.Requests);
    }

    [Fact]
    public async Task LoadMoreAsync_Online_AppendsPageAndRewritesSnapshot()
    {
        var harness = new OfflineHarness();
        harness.Api.GetAvatars = (cursor, _) => Task.FromResult(cursor is null
            ? AvatarPage([AvatarOf(lastName: "Первый")], "cursor-1")
            : AvatarPage([AvatarOf(id: Guid.CreateVersion7(), lastName: "Второй")], null));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.Avatars.LoadMoreCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.Avatars.Items.Count == 2);
        Assert.Equal("Артём Первый", harness.ViewModel.Avatars.Items[0].OwnerName);
        Assert.Equal("Артём Второй", harness.ViewModel.Avatars.Items[1].OwnerName);
        Assert.False(harness.ViewModel.Avatars.CanLoadMore);

        var entry = await harness.Cache.ReadAsync<PagedResponse<AdminAvatarPhotoResponse>>(AvatarsKey);

        Assert.NotNull(entry);
        Assert.Collection(
            entry!.Value.Items,
            first => Assert.Equal("Первый", first.LastName),
            second => Assert.Equal("Второй", second.LastName));
        Assert.Null(entry.Value.NextCursor);

        // Холодный старт без сети восстанавливает уже обе страницы и их курсор.
        harness.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(harness.Cache, harness.Clock, harness.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.True(offline.ViewModel.Avatars.Items.Count == 2);
        Assert.False(offline.ViewModel.Avatars.CanLoadMore);
        Assert.True(offline.ViewModel.Avatars.HasOfflineNotice);
        Assert.Equal(0, offline.Api.AvatarCalls);
    }

    [Fact]
    public async Task LoadMoreAsync_OfflineWithSnapshot_KeepsRowsAndShowsExistingError()
    {
        var harness = new OfflineHarness();
        harness.Api.GetAvatars = (_, _) => Task.FromResult(AvatarPage(
            [AvatarOf(), AvatarOf(id: Guid.CreateVersion7(), lastName: "Петров")],
            "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.Avatars.LoadMoreCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.Avatars.Items.Count == 2);
        Assert.True(harness.ViewModel.Avatars.CanLoadMore);
        Assert.True(harness.ViewModel.Avatars.ShowLoadMoreError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.Avatars.LoadMoreError);
        Assert.False(harness.ViewModel.Avatars.HasOfflineNotice);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.AvatarCalls);

        var entry = await harness.Cache.ReadAsync<PagedResponse<AdminAvatarPhotoResponse>>(AvatarsKey);

        Assert.NotNull(entry);
        Assert.True(entry!.Value.Items.Count == 2);
        Assert.Equal("cursor-1", entry.Value.NextCursor);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutSnapshot_ShowsPreviousNetworkError()
    {
        var harness = new OfflineHarness();
        harness.Connectivity.IsOnline = false;
        harness.Api.GetAvatars = (_, _) => Task.FromResult(AvatarPage([AvatarOf()], null));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.Avatars.ShowError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.Avatars.ErrorMessage);
        Assert.True(harness.Session.IsAuthenticated);
        Assert.Empty(harness.ViewModel.Avatars.Items);
        Assert.False(harness.ViewModel.Avatars.HasOfflineNotice);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(0, harness.Api.AvatarCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithExpiredSnapshot_ShowsNetworkError()
    {
        var harness = new OfflineHarness();
        harness.Api.GetAvatars = (_, _) => Task.FromResult(AvatarPage([AvatarOf()], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);
        var offline = new OfflineHarness(harness.Cache, harness.Clock, harness.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.True(offline.ViewModel.Avatars.ShowError);
        Assert.Equal(NetworkErrorText, offline.ViewModel.Avatars.ErrorMessage);
        Assert.Empty(offline.ViewModel.Avatars.Items);
        Assert.False(offline.ViewModel.Avatars.HasOfflineNotice);
        Assert.Equal(0, offline.Api.AvatarCalls);
    }

    [Fact]
    public async Task RefreshAsync_RetryableServerFailureWithSnapshot_ShowsCachedWithNotice()
    {
        var harness = new OfflineHarness();
        harness.Api.GetAvatars = (_, _) => Task.FromResult(
            AvatarPage([AvatarOf(lastName: "Сохранённый")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Api.GetAvatars = (_, _) => Task.FromException<PagedResponse<AdminAvatarPhotoResponse>>(
            ApiError(HttpStatusCode.InternalServerError, "internal.database"));

        await harness.ViewModel.Avatars.RefreshCommand.ExecuteAsync(null);

        var item = Assert.Single(harness.ViewModel.Avatars.Items);

        Assert.Equal("Артём Сохранённый", item.OwnerName);
        Assert.True(harness.ViewModel.Avatars.CanLoadMore);
        Assert.True(harness.ViewModel.Avatars.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.Avatars.OfflineNotice);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.False(harness.ViewModel.Avatars.ShowError);
    }

    [Fact]
    public async Task RefreshAsync_UnauthorizedWithSnapshot_EndsSessionWithoutUsingCache()
    {
        var harness = new OfflineHarness();
        harness.Api.GetAvatars = (_, _) => Task.FromResult(AvatarPage([AvatarOf()], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Api.GetAvatars = (_, _) => Task.FromException<PagedResponse<AdminAvatarPhotoResponse>>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.Avatars.RefreshCommand.ExecuteAsync(null);

        Assert.False(harness.Session.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowSignInRequired);
        Assert.Empty(harness.ViewModel.Avatars.Items);
        Assert.False(harness.ViewModel.Avatars.HasOfflineNotice);
        Assert.False(harness.ViewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task RefreshAsync_NotFoundWithSnapshot_DoesNotShowCachedData()
    {
        var harness = new OfflineHarness();
        harness.Api.GetAvatars = (_, _) => Task.FromResult(
            AvatarPage([AvatarOf(lastName: "Свежий")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        await harness.Cache.WriteAsync(
            AvatarsKey,
            AvatarPage([AvatarOf(lastName: "Из кэша")], "cursor-1"));

        harness.Api.GetAvatars = (_, _) => Task.FromException<PagedResponse<AdminAvatarPhotoResponse>>(
            ApiError(HttpStatusCode.NotFound, "admin.photos.notFound"));

        await harness.ViewModel.Avatars.RefreshCommand.ExecuteAsync(null);

        // 404 терминален: сохранённый снимок не подменяет ответ, а прежние строки остаются.
        var item = Assert.Single(harness.ViewModel.Avatars.Items);

        Assert.Equal("Артём Свежий", item.OwnerName);
        Assert.False(harness.ViewModel.Avatars.HasOfflineNotice);
        Assert.True(harness.Session.IsAuthenticated);
    }

    [Fact]
    public async Task RefreshAsync_FreshResponseAfterCachedNotice_ClearsNotice()
    {
        var harness = new OfflineHarness();
        harness.Api.GetAvatars = (_, _) => Task.FromResult(
            AvatarPage([AvatarOf(lastName: "Сохранённый")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.Avatars.RefreshCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.Avatars.HasOfflineNotice);
        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Api.GetAvatars = (_, _) => Task.FromResult(
            AvatarPage([AvatarOf(lastName: "Свежий")], null));

        await harness.ViewModel.Avatars.RefreshCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.Avatars.HasOfflineNotice);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);

        var item = Assert.Single(harness.ViewModel.Avatars.Items);

        Assert.Equal("Артём Свежий", item.OwnerName);
        Assert.False(harness.ViewModel.Avatars.CanLoadMore);
    }

    [Fact]
    public async Task InitializeAsync_OfflineEmptySnapshot_ShowsEmptyStateWithNotice()
    {
        var harness = new OfflineHarness();
        harness.Api.GetAvatars = (_, _) => Task.FromResult(AvatarPage([], null));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(harness.Cache, harness.Clock, harness.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.Empty(offline.ViewModel.Avatars.Items);
        Assert.True(offline.ViewModel.Avatars.ShowEmptyState);
        Assert.True(offline.ViewModel.Avatars.HasOfflineNotice);
        Assert.False(offline.ViewModel.Avatars.ShowError);
        Assert.Equal(0, offline.Api.AvatarCalls);
    }

    [Fact]
    public async Task OfflineNotice_SelectedSegment_ReflectsOnlyItsQueue()
    {
        var harness = new OfflineHarness();
        harness.Api.GetAvatars = (_, _) => Task.FromResult(AvatarPage([AvatarOf()], "cursor-1"));
        harness.Api.GetPortfolio = (_, _) => Task.FromResult(PortfolioPage([PortfolioOf()], "cursor-1"));
        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.ShowPortfolioCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.Portfolio.RefreshCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.Portfolio.HasOfflineNotice);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);

        // Аватары были прочитаны свежими и при переключении не перечитывались.
        await harness.ViewModel.ShowAvatarsCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.IsAvatarsSelected);
        Assert.False(harness.ViewModel.Avatars.HasOfflineNotice);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);

        await harness.ViewModel.ShowPortfolioCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.IsPortfolioSelected);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
    }

    [Fact]
    public async Task ApproveAsync_Offline_DoesNotChangeSnapshotOrRows()
    {
        var online = new OfflineHarness();
        online.Api.GetAvatars = (_, _) => Task.FromResult(AvatarPage(
            [AvatarOf(), AvatarOf(id: Guid.CreateVersion7(), lastName: "Петров")],
            "cursor-1"));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);
        await offline.ViewModel.InitializeAsync();

        Assert.True(offline.ViewModel.Avatars.HasOfflineNotice);

        var before = await offline.Cache.ReadAsync<PagedResponse<AdminAvatarPhotoResponse>>(AvatarsKey);

        Assert.NotNull(before);

        offline.Api.ApproveAvatar = _ => Task.FromException(new HttpRequestException("offline"));
        var item = offline.ViewModel.Avatars.Items[0];

        await item.ApproveCommand.ExecuteAsync(null);

        Assert.Equal(NetworkErrorText, item.ErrorMessage);
        Assert.True(offline.ViewModel.Avatars.Items.Count == 2);
        Assert.True(offline.ViewModel.Avatars.HasOfflineNotice);

        var after = await offline.Cache.ReadAsync<PagedResponse<AdminAvatarPhotoResponse>>(AvatarsKey);

        Assert.NotNull(after);
        Assert.Equal(before!.SavedAt, after!.SavedAt);
        Assert.Collection(
            after.Value.Items,
            first => Assert.Equal(AvatarUserId, first.UserId),
            second => Assert.Equal("Петров", second.LastName));
    }

    [Fact]
    public async Task RejectPortfolioAsync_Offline_DoesNotChangeSnapshotOrRows()
    {
        var online = new OfflineHarness();
        online.Api.GetPortfolio = (_, _) => Task.FromResult(
            PortfolioPage([PortfolioOf()], "cursor-1"));
        await online.ViewModel.InitializeAsync();
        await online.ViewModel.ShowPortfolioCommand.ExecuteAsync(null);

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);
        await offline.ViewModel.InitializeAsync();
        await offline.ViewModel.ShowPortfolioCommand.ExecuteAsync(null);

        Assert.True(offline.ViewModel.Portfolio.HasOfflineNotice);

        offline.Api.RejectPortfolioPhoto = (_, _, _) =>
            Task.FromException(new HttpRequestException("offline"));
        var item = Assert.Single(offline.ViewModel.Portfolio.Items);

        item.OpenRejectCommand.Execute(null);
        item.Reason = "Не работа мастера";

        await item.ConfirmRejectCommand.ExecuteAsync(null);

        Assert.Equal(NetworkErrorText, item.ErrorMessage);
        Assert.True(item.IsRejectOpen);
        Assert.Single(offline.ViewModel.Portfolio.Items);
        Assert.True(offline.ViewModel.Portfolio.HasOfflineNotice);

        var entry = await offline.Cache.ReadAsync<PagedResponse<AdminPortfolioPhotoResponse>>(PortfolioKey);

        Assert.NotNull(entry);
        Assert.Single(entry!.Value.Items);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task ApproveAsync_OnlineSuccess_RewritesSnapshotWithoutDecidedPhoto()
    {
        var harness = new OfflineHarness();
        var page = new List<AdminAvatarPhotoResponse>
        {
            AvatarOf(),
            AvatarOf(id: Guid.CreateVersion7(), lastName: "Петров"),
        };
        harness.Api.GetAvatars = (_, _) => Task.FromResult(AvatarPage(page.ToArray(), null));
        await harness.ViewModel.InitializeAsync();

        var item = harness.ViewModel.Avatars.Items[0];

        page.RemoveAt(0);

        await item.ApproveCommand.ExecuteAsync(null);

        Assert.Single(harness.ViewModel.Avatars.Items);
        Assert.Single(harness.Api.ApprovedAvatars);

        var entry = await harness.Cache.ReadAsync<PagedResponse<AdminAvatarPhotoResponse>>(AvatarsKey);

        Assert.NotNull(entry);
        var remaining = Assert.Single(entry!.Value.Items);

        Assert.Equal("Петров", remaining.LastName);
        Assert.Null(entry.Value.NextCursor);
    }

    [Fact]
    public async Task InitializeAsync_OfflineReaderNull_LoadsFromApiWithoutNotice()
    {
        var harness = new OfflineHarness(withOffline: false);
        harness.Connectivity.IsOnline = false;
        harness.Api.GetAvatars = (_, _) => Task.FromResult(
            AvatarPage([AvatarOf(lastName: "Свежий")], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(harness.ViewModel.Avatars.Items);

        Assert.Equal("Артём Свежий", item.OwnerName);
        Assert.True(harness.ViewModel.Avatars.CanLoadMore);
        Assert.False(harness.ViewModel.Avatars.HasOfflineNotice);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.AvatarCalls);
    }

    private static PagedResponse<AdminAvatarPhotoResponse> AvatarPage(
        IReadOnlyList<AdminAvatarPhotoResponse> items,
        string? nextCursor) =>
        new(items, nextCursor);

    private static PagedResponse<AdminPortfolioPhotoResponse> PortfolioPage(
        IReadOnlyList<AdminPortfolioPhotoResponse> items,
        string? nextCursor) =>
        new(items, nextCursor);

    private static AdminAvatarPhotoResponse AvatarOf(
        Guid? id = null,
        string firstName = "Артём",
        string lastName = "Соколов",
        string email = "artem@example.com",
        string avatarUrl = "/api/media/avatars/artem.jpg",
        PhotoModerationStatus status = PhotoModerationStatus.Pending) =>
        new(
            id ?? AvatarUserId,
            firstName,
            lastName,
            email,
            avatarUrl,
            status,
            SubmittedAt);

    private static AdminPortfolioPhotoResponse PortfolioOf(
        Guid? photoId = null,
        string barberDisplayName = "Артём Соколов",
        string? description = "Стрижка машинкой") =>
        new(
            photoId ?? PhotoId,
            BarberProfileId,
            barberDisplayName,
            "owner@example.com",
            "/api/media/portfolio/work.jpg",
            description,
            true,
            PhotoModerationStatus.Pending,
            SubmittedAt);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Собранный экран с настоящим ридером: кэш в памяти, фиксированные часы и подсказка о сети.
    /// </summary>
    private sealed class OfflineHarness
    {
        public OfflineHarness(
            InMemoryLocalCache? cache = null,
            FixedTimeProvider? clock = null,
            FakeConnectivity? connectivity = null,
            bool withOffline = true)
        {
            Clock = clock ?? new FixedTimeProvider(Now);
            Cache = cache ?? new InMemoryLocalCache(Clock);
            Connectivity = connectivity ?? new FakeConnectivity();

            Store = new FakeTokenStore
            {
                Tokens = new StoredTokens("access-1", "refresh-1"),
            };
            Session = new TokenSession(Store);

            ViewModel = new AdminPhotosViewModel(
                Api,
                ApiOptions,
                Session,
                mediaApi: Media,
                offline: withOffline ? new OfflineReader(Cache, Connectivity, Clock) : null);
        }

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public FakeConnectivity Connectivity { get; }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public BarberSearchApiOptions ApiOptions { get; } = new(new Uri("http://localhost:5243/"));

        public FakePhotosApi Api { get; } = new();

        public FakeMediaApi Media { get; } = new();

        public AdminPhotosViewModel ViewModel { get; }
    }

    /// <summary>
    /// Подменённый клиент фото: страницы по курсору и решения.
    /// </summary>
    private sealed class FakePhotosApi : IAdminPhotosApi
    {
        public int AvatarCalls { get; private set; }

        public int PortfolioCalls { get; private set; }

        public List<string?> AvatarCursors { get; } = [];

        public List<Guid> ApprovedAvatars { get; } = [];

        public Func<string?, int, Task<PagedResponse<AdminAvatarPhotoResponse>>> GetAvatars { get; set; } =
            (_, _) => Task.FromResult(AvatarPage([], null));

        public Func<string?, int, Task<PagedResponse<AdminPortfolioPhotoResponse>>> GetPortfolio { get; set; } =
            (_, _) => Task.FromResult(PortfolioPage([], null));

        public Func<Guid, Task> ApproveAvatar { get; set; } = _ => Task.CompletedTask;

        public Func<Guid, string, Task> RejectAvatar { get; set; } = (_, _) => Task.CompletedTask;

        public Func<Guid, Guid, Task> ApprovePortfolioPhoto { get; set; } = (_, _) => Task.CompletedTask;

        public Func<Guid, Guid, string, Task> RejectPortfolioPhoto { get; set; } =
            (_, _, _) => Task.CompletedTask;

        public Task<PagedResponse<AdminAvatarPhotoResponse>> GetAvatarsAsync(
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            AvatarCalls++;
            AvatarCursors.Add(cursor);

            return GetAvatars(cursor, pageSize);
        }

        public Task<PagedResponse<AdminPortfolioPhotoResponse>> GetPortfolioAsync(
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            PortfolioCalls++;

            return GetPortfolio(cursor, pageSize);
        }

        public Task ApproveAvatarAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            ApprovedAvatars.Add(userId);

            return ApproveAvatar(userId);
        }

        public Task RejectAvatarAsync(
            Guid userId,
            string reason,
            CancellationToken cancellationToken = default) =>
            RejectAvatar(userId, reason);

        public Task ApprovePortfolioPhotoAsync(
            Guid barberProfileId,
            Guid photoId,
            CancellationToken cancellationToken = default) =>
            ApprovePortfolioPhoto(barberProfileId, photoId);

        public Task RejectPortfolioPhotoAsync(
            Guid barberProfileId,
            Guid photoId,
            string reason,
            CancellationToken cancellationToken = default) =>
            RejectPortfolioPhoto(barberProfileId, photoId, reason);
    }

    /// <summary>
    /// Подменённый клиент превью: запоминает адреса и отдаёт заданные байты или сбой.
    /// </summary>
    private sealed class FakeMediaApi : IAdminMediaApi
    {
        public List<string> Requests { get; } = [];

        public Func<string, Task<byte[]>> GetBytes { get; set; } =
            _ => Task.FromResult(PreviewBytes);

        public Task<byte[]> GetBytesAsync(
            string url,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(url);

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

    /// <summary>
    /// Подсказка о сети, управляемая тестом.
    /// </summary>
    private sealed class FakeConnectivity : IConnectivity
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
    /// Часы, которые двигает тест: срок жизни записи проверяется без ожидания.
    /// </summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
