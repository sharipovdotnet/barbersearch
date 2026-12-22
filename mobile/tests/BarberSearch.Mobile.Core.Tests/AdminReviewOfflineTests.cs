using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Reviews.Admin;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Admin;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Карточка отзыва админки с локальным кэшем: онлайн пишет последний отзыв под ключом
/// отзыва, офлайн показывает сохранённую карточку с пометкой, а без записи и при
/// терминальном отказе ведёт себя как раньше.
/// </summary>
/// <remarks>
/// Используются настоящий <see cref="OfflineReader"/> над <see cref="InMemoryLocalCache"/> и
/// управляемая сеть с фиксированными часами: проверяются ключ, срок жизни, то, что решение
/// модератора офлайн не трогает кэш и показанную карточку, и прежнее поведение без ридера.
/// </remarks>
public sealed class AdminReviewOfflineTests
{
    private static readonly Guid ReviewId = Guid.Parse("7a300000-0000-4000-8000-0000000000a3");
    private static readonly Guid OtherReviewId = Guid.Parse("7a300000-0000-4000-8000-0000000000a4");
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    private const string NetworkErrorText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    [Fact]
    public async Task InitializeAsync_OnlineSuccess_WritesReviewToUserCache()
    {
        using var harness = new Harness();
        harness.Api.GetReview = _ => Task.FromResult(ReviewOf(ReviewId, text: "Свежий отзыв"));

        await harness.ViewModel.InitializeAsync(ReviewId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal("Свежий отзыв", harness.ViewModel.ReviewBody);

        var entry = await harness.Cache.ReadAsync<AdminReviewResponse>(CacheKey(ReviewId));

        Assert.NotNull(entry);
        Assert.Equal(ReviewId, entry!.Value.Id);
        Assert.Equal(4, entry.Value.Rating);
        Assert.Equal("Свежий отзыв", entry.Value.Text);
        Assert.Equal(Now, entry.SavedAt);
        Assert.Null(await harness.Cache.ReadAsync<AdminReviewResponse>(CacheKey(OtherReviewId)));
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedReview_ShowsCardWithNoticeWithoutNetwork()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(ReviewId), ReviewOf(ReviewId));

        await harness.ViewModel.InitializeAsync(ReviewId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.Equal(4, harness.ViewModel.Rating);
        Assert.Equal("Отличная стрижка", harness.ViewModel.ReviewBody);
        Assert.Equal("Иван Мастер", harness.ViewModel.BarberName);
        Assert.Equal("Дмитрий Крылов", harness.ViewModel.CustomerName);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal(0, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCachedReview_ShowsPreviousNetworkErrorWithoutNetwork()
    {
        using var harness = new Harness(online: false);

        await harness.ViewModel.InitializeAsync(ReviewId);

        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.ErrorMessage);
        Assert.Equal(0, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithExpiredCache_ShowsPreviousNetworkError()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(ReviewId), ReviewOf(ReviewId));
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);

        await harness.ViewModel.InitializeAsync(ReviewId);

        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.ErrorMessage);
        Assert.Equal(0, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_TransportFailureWithCachedReview_ShowsCachedCardWithNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(ReviewId), ReviewOf(ReviewId));
        harness.Api.GetReview = _ => Task.FromException<AdminReviewResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync(ReviewId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_OnlineNotFoundWithCachedReview_ShowsNotFoundWithoutNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(ReviewId), ReviewOf(ReviewId));
        harness.Api.GetReview = _ => Task.FromException<AdminReviewResponse>(
            ApiError(HttpStatusCode.NotFound, "review.notFound"));

        await harness.ViewModel.InitializeAsync(ReviewId);

        Assert.True(harness.ViewModel.IsNotFound);
        Assert.True(harness.ViewModel.ShowNotFound);
        Assert.False(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.GetCalls);
        Assert.NotNull(await harness.Cache.ReadAsync<AdminReviewResponse>(CacheKey(ReviewId)));
    }

    [Fact]
    public async Task InitializeAsync_OnlineUnauthorizedWithCachedReview_ClearsSessionWithoutNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(ReviewId), ReviewOf(ReviewId));
        harness.Api.GetReview = _ => Task.FromException<AdminReviewResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.InitializeAsync(ReviewId);

        Assert.False(harness.Session.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowSignInRequired);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_OnlineForbiddenWithCachedReview_ShowsForbiddenWithoutNotice()
    {
        using var harness = new Harness();
        await harness.Cache.WriteAsync(CacheKey(ReviewId), ReviewOf(ReviewId));
        harness.Api.GetReview = _ => Task.FromException<AdminReviewResponse>(
            ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await harness.ViewModel.InitializeAsync(ReviewId);

        Assert.True(harness.ViewModel.ShowForbidden);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_CachedThenFreshOnline_ClearsOfflineNotice()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(ReviewId), ReviewOf(ReviewId, text: "Старый текст"));
        await harness.ViewModel.InitializeAsync(ReviewId);

        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal("Старый текст", harness.ViewModel.ReviewBody);

        harness.Connectivity.IsOnline = true;
        harness.Clock.Now = Now.AddMinutes(5);
        harness.Api.GetReview = _ => Task.FromResult(ReviewOf(ReviewId, text: "Новый текст"));

        await harness.ViewModel.RetryCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal("Новый текст", harness.ViewModel.ReviewBody);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_DifferentReviewIds_UseDifferentCacheEntries()
    {
        using var first = new Harness();
        first.Api.GetReview = id => Task.FromResult(ReviewOf(id, text: "Отзыв A"));
        await first.ViewModel.InitializeAsync(ReviewId);

        using var second = new Harness(online: false, cache: first.Cache, clock: first.Clock);
        await second.Cache.WriteAsync(CacheKey(OtherReviewId), ReviewOf(OtherReviewId, text: "Отзыв B"));

        await second.ViewModel.InitializeAsync(OtherReviewId);

        Assert.Equal("Отзыв B", second.ViewModel.ReviewBody);
        Assert.True(second.ViewModel.HasOfflineNotice);
        Assert.Equal(0, second.Api.GetCalls);

        var firstEntry = await first.Cache.ReadAsync<AdminReviewResponse>(CacheKey(ReviewId));
        var secondEntry = await first.Cache.ReadAsync<AdminReviewResponse>(CacheKey(OtherReviewId));

        Assert.NotNull(firstEntry);
        Assert.NotNull(secondEntry);
        Assert.Equal(ReviewId, firstEntry!.Value.Id);
        Assert.Equal(OtherReviewId, secondEntry!.Value.Id);
        Assert.NotEqual(CacheKey(ReviewId), CacheKey(OtherReviewId));
    }

    [Fact]
    public async Task PublishAsync_OfflineWithCachedReview_KeepsCacheAndShownCard()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(ReviewId), ReviewOf(ReviewId));
        await harness.ViewModel.InitializeAsync(ReviewId);
        harness.Api.Publish = _ => Task.FromException(new HttpRequestException("refused"));

        var error = await harness.ViewModel.PublishAsync();

        Assert.Equal(NetworkErrorText, error);
        Assert.Equal(NetworkErrorText, harness.ViewModel.ActionError);
        Assert.True(harness.ViewModel.HasActionError);
        Assert.True(harness.ViewModel.ShowContent);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.False(harness.ViewModel.IsPublishing);
        Assert.Equal(1, harness.Api.PublishCalls);
        Assert.Equal(ReviewId, harness.Api.LastPublishedId);

        // Неудачное решение не применяется ни к карточке, ни к сохранённой копии.
        Assert.False(harness.ViewModel.IsPublished);
        var entry = await harness.Cache.ReadAsync<AdminReviewResponse>(CacheKey(ReviewId));

        Assert.NotNull(entry);
        Assert.False(entry!.Value.IsPublished);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task HideAsync_OfflineWithCachedReview_KeepsCacheAndShownCard()
    {
        using var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(CacheKey(ReviewId), ReviewOf(ReviewId, isPublished: true));
        await harness.ViewModel.InitializeAsync(ReviewId);
        harness.ViewModel.OpenHideConfirmationCommand.Execute(null);
        harness.Api.Hide = _ => Task.FromException(new HttpRequestException("refused"));

        var error = await harness.ViewModel.HideAsync();

        Assert.Equal(NetworkErrorText, error);
        Assert.Equal(NetworkErrorText, harness.ViewModel.ActionError);
        Assert.True(harness.ViewModel.ShowContent);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.False(harness.ViewModel.IsHiding);
        Assert.Equal(1, harness.Api.HideCalls);
        Assert.Equal(ReviewId, harness.Api.LastHiddenId);

        Assert.True(harness.ViewModel.IsPublished);
        var entry = await harness.Cache.ReadAsync<AdminReviewResponse>(CacheKey(ReviewId));

        Assert.NotNull(entry);
        Assert.True(entry!.Value.IsPublished);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_IgnoresCachedReviewAndReadsApi()
    {
        using var harness = new Harness(online: false, useOfflineReader: false);
        await harness.Cache.WriteAsync(CacheKey(ReviewId), ReviewOf(ReviewId));
        harness.Api.GetReview = _ => Task.FromException<AdminReviewResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync(ReviewId);

        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.ErrorMessage);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_OnlineSuccess_WritesNoCacheAndShowsNoNotice()
    {
        using var harness = new Harness(useOfflineReader: false);
        harness.Api.GetReview = _ => Task.FromResult(ReviewOf(ReviewId));

        await harness.ViewModel.InitializeAsync(ReviewId);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.GetCalls);
        Assert.Null(await harness.Cache.ReadAsync<AdminReviewResponse>(CacheKey(ReviewId)));
    }

    private static string CacheKey(Guid reviewId) =>
        CacheKeys.User($"admin:review:{reviewId:D}");

    private static AdminReviewResponse ReviewOf(
        Guid id,
        int rating = 4,
        string? text = "Отличная стрижка",
        bool isPublished = false,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null,
        decimal? barberRating = 4.8m,
        int reviewsCount = 12)
    {
        var created = createdAt ?? new DateTimeOffset(2026, 11, 15, 10, 30, 0, TimeSpan.Zero);

        return new AdminReviewResponse(
            id,
            rating,
            text,
            isPublished,
            created,
            updatedAt ?? created,
            new AdminReviewBarberResponse(
                Guid.CreateVersion7(),
                "Иван Мастер",
                barberRating,
                reviewsCount,
                true,
                true),
            new AdminReviewCustomerResponse(
                Guid.CreateVersion7(),
                "Дмитрий Крылов",
                "dmitry@example.com"),
            new AdminReviewVisitResponse(
                Guid.CreateVersion7(),
                new DateTimeOffset(2026, 11, 14, 22, 30, 0, TimeSpan.Zero),
                2400m,
                "Стрижка",
                "Салон «Тест»",
                "Europe/Moscow"));
    }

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
            MutableClock? clock = null)
        {
            Store.Tokens = new StoredTokens("access-admin-review", "refresh-admin-review");
            Connectivity = new SwitchableConnectivity { IsOnline = online };
            Clock = clock ?? new MutableClock(Now);
            Cache = cache ?? new InMemoryLocalCache(Clock);
            Session = new TokenSession(Store);
            ViewModel = new AdminReviewViewModel(
                Api,
                Session,
                FastRetry(),
                useOfflineReader ? new OfflineReader(Cache, Connectivity, Clock) : null);
        }

        public FakeAdminReviewsApi Api { get; } = new();

        public FakeTokenStore Store { get; } = new();

        public SwitchableConnectivity Connectivity { get; }

        public MutableClock Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public TokenSession Session { get; }

        public AdminReviewViewModel ViewModel { get; }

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
    /// Подменённый клиент админских отзывов: карточка, публикация и скрытие.
    /// </summary>
    private sealed class FakeAdminReviewsApi : IAdminReviewsApi
    {
        public int GetCalls { get; private set; }

        public int PublishCalls { get; private set; }

        public int HideCalls { get; private set; }

        public Guid? LastPublishedId { get; private set; }

        public Guid? LastHiddenId { get; private set; }

        public Func<Guid, Task<AdminReviewResponse>> GetReview { get; set; } =
            _ => Task.FromResult(ReviewOf(ReviewId));

        public Func<Guid, Task> Publish { get; set; } = _ => Task.CompletedTask;

        public Func<Guid, Task> Hide { get; set; } = _ => Task.CompletedTask;

        public Task<PagedResponse<AdminReviewResponse>> GetReviewsAsync(
            AdminReviewStatusFilter status,
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает очередь.");

        public Task<AdminReviewResponse> GetReviewAsync(
            Guid reviewId,
            CancellationToken cancellationToken = default)
        {
            GetCalls++;

            return GetReview(reviewId);
        }

        public Task PublishReviewAsync(Guid reviewId, CancellationToken cancellationToken = default)
        {
            PublishCalls++;
            LastPublishedId = reviewId;

            return Publish(reviewId);
        }

        public Task HideReviewAsync(Guid reviewId, CancellationToken cancellationToken = default)
        {
            HideCalls++;
            LastHiddenId = reviewId;

            return Hide(reviewId);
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
