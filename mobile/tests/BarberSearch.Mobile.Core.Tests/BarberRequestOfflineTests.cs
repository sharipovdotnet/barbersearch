using System.Net;
using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.BarberRequests;
using BarberSearch.Contracts.BarberRequests.CreateBarberRequest;
using BarberSearch.Contracts.BarberRequests.GetMyBarberRequest;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.HairServices.GetHairServices;
using BarberSearch.Contracts.Reviews.GetReviews;
using BarberSearch.Contracts.Salons.GetSalonDirectory;
using BarberSearch.Contracts.Specializations.GetSpecializations;
using BarberSearch.Domain.BarberRequests;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.BarberRequests;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-чтения экрана «Стать мастером»: сохранённая заявка, пометка, отправка и прежний
/// путь без ридера.
/// </summary>
/// <remarks>
/// <para>
/// Экран делает одно штатное чтение своей заявки, поэтому проверяется именно оно: офлайн с
/// заявкой и с законным <c>request: null</c>, без кэша и с истёкшим сроком жизни записи,
/// терминальные отказы, снятие пометки свежим ответом и поведение при отключённом ридере.
/// Кэш в памяти и фиксированные часы: тест не ждёт ни сети, ни месяца.
/// </para>
/// <para>
/// Отправка не кэшируется и офлайн не ставится в очередь: после сбоя <c>POST</c> снимок и
/// показанное состояние не меняются, а <c>201</c> обновляет снимок своим же ответом без
/// второго чтения. Коды <c>409</c>, <c>403</c>, <c>400</c> разбираются как раньше.
/// </para>
/// </remarks>
public sealed class BarberRequestOfflineTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset CreatedAt = new(2026, 11, 1, 12, 30, 0, TimeSpan.Zero);

    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string ReadFailedText = "Не удалось проверить заявку.";
    private const string OnlyCustomerText = "Заявку может подать только клиент.";
    private const string CityRequiredText = "Укажите город.";
    private const string PendingHeading = "Заявка на рассмотрении";
    private const string CityQuery = "Екатеринбург";

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedRequest_ShowsStatusAndNotice()
    {
        using var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Response(Request(
            status: BarberRequestStatus.Rejected,
            rejectionReason: "Не хватает портфолио.")));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowStatus);
        Assert.False(harness.ViewModel.ShowError);
        Assert.True(harness.ViewModel.CanReapply);
        Assert.Equal("Не хватает портфолио.", harness.ViewModel.RejectionReasonText);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);

        // Сеть не трогается: офлайн отдан сохранённый статус.
        Assert.Equal(0, harness.Api.MineCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithCachedNullRequest_ShowsFormAndNotice()
    {
        using var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(new MyBarberRequestResponse(null));

        await harness.ViewModel.InitializeAsync();

        // request: null — законный результат: офлайн видна форма с пометкой, а отправка всё равно
        // требует сети.
        Assert.True(harness.ViewModel.ShowForm);
        Assert.Null(harness.ViewModel.Request);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.Equal(0, harness.Api.MineCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCache_ShowsNetworkErrorWithoutRequest()
    {
        using var harness = new Harness();
        harness.Connectivity.IsOnline = false;

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkText, harness.ViewModel.ReadError);
        Assert.False(harness.ViewModel.ShowForm);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(0, harness.Api.MineCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithExpiredCache_ShowsNetworkError()
    {
        using var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Response(Request()));
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkText, harness.ViewModel.ReadError);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(0, harness.Api.MineCalls);
    }

    [Fact]
    public async Task InitializeAsync_OnlineSuccess_CachesResponseWithoutNotice()
    {
        using var harness = new Harness();
        harness.Api.Mine = () => Task.FromResult(Response(Request()));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowStatus);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.MineCalls);

        var entry = await harness.Cache.ReadAsync<MyBarberRequestResponse>(
            CacheKeys.User(CacheKeys.BarberRequestMine));
        Assert.NotNull(entry);
        Assert.Equal(harness.Clock.Now, entry!.SavedAt);
        Assert.NotNull(entry.Value.Request);
        Assert.Equal(BarberRequestStatus.Pending, entry.Value.Request!.Status);
    }

    [Fact]
    public async Task InitializeAsync_OnlineNullResponse_IsCachedForOffline()
    {
        using var harness = new Harness();

        // API возвращает request: null — это не ошибка, а штатное состояние формы.
        await harness.ViewModel.InitializeAsync();

        var entry = await harness.Cache.ReadAsync<MyBarberRequestResponse>(
            CacheKeys.User(CacheKeys.BarberRequestMine));
        Assert.NotNull(entry);
        Assert.Null(entry!.Value.Request);

        harness.Connectivity.IsOnline = false;

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowForm);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);

        // Второе появление в офлайне прочитало кэш без сети.
        Assert.Equal(1, harness.Api.MineCalls);
    }

    [Fact]
    public async Task InitializeAsync_TransportFailureWithCache_ShowsCachedStatusAndNotice()
    {
        using var harness = new Harness();
        await harness.WriteCacheAsync(Response(Request()));
        harness.Api.Mine = () => Task.FromException<MyBarberRequestResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowStatus);
        Assert.False(harness.ViewModel.ShowError);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.MineCalls);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_DoesNotUseCache()
    {
        using var harness = new Harness();
        await harness.WriteCacheAsync(Response(Request()));
        harness.Api.Mine = () => Task.FromException<MyBarberRequestResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.InitializeAsync();

        // 401 — терминальный ответ: кэш его не подменяет, экран уходит в истёкшую сессию.
        Assert.True(harness.ViewModel.ShowSessionExpired);
        Assert.False(harness.ViewModel.ShowStatus);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.MineCalls);

        var entry = await harness.Cache.ReadAsync<MyBarberRequestResponse>(
            CacheKeys.User(CacheKeys.BarberRequestMine));
        Assert.NotNull(entry);
    }

    [Fact]
    public async Task InitializeAsync_NotFound_DoesNotUseCache()
    {
        using var harness = new Harness();
        await harness.WriteCacheAsync(Response(Request()));
        harness.Api.Mine = () => Task.FromException<MyBarberRequestResponse>(
            ApiError(HttpStatusCode.NotFound, "barberRequest.notFound"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(ReadFailedText, harness.ViewModel.ReadError);
        Assert.False(harness.ViewModel.ShowStatus);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.MineCalls);
    }

    [Fact]
    public async Task InitializeAsync_FreshSuccessAfterCache_ClearsNotice()
    {
        using var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Response(Request()));
        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Clock.Now = Now + TimeSpan.FromMinutes(5);
        harness.Api.Mine = () => Task.FromResult(Response(Request(
            status: BarberRequestStatus.Approved,
            reviewedAt: Now)));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowStatus);
        Assert.True(harness.ViewModel.IsApproved);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.MineCalls);

        var entry = await harness.Cache.ReadAsync<MyBarberRequestResponse>(
            CacheKeys.User(CacheKeys.BarberRequestMine));
        Assert.NotNull(entry);
        Assert.Equal(harness.Clock.Now, entry!.SavedAt);
        Assert.Equal(BarberRequestStatus.Approved, entry.Value.Request!.Status);
    }

    [Fact]
    public async Task SubmitAsync_OfflineFailure_DoesNotChangeCacheOrNotice()
    {
        using var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(new MyBarberRequestResponse(null));
        await harness.ViewModel.InitializeAsync();

        var before = await harness.Cache.ReadAsync<MyBarberRequestResponse>(
            CacheKeys.User(CacheKeys.BarberRequestMine));
        Assert.NotNull(before);
        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Api.Create = _ => Task.FromException<BarberRequestResponse>(
            new HttpRequestException("refused"));

        FillValidForm(harness.ViewModel);
        await harness.ViewModel.CityQueryCompletion;
        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        // Запись офлайн не ставится в очередь: прежняя сетевая ошибка, форма и пометка на месте.
        Assert.Equal(NetworkText, harness.ViewModel.SubmitError);
        Assert.True(harness.ViewModel.CanRetrySubmit);
        Assert.True(harness.ViewModel.ShowForm);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.CreateCalls);
        Assert.Equal(0, harness.Api.MineCalls);

        var after = await harness.Cache.ReadAsync<MyBarberRequestResponse>(
            CacheKeys.User(CacheKeys.BarberRequestMine));
        Assert.NotNull(after);
        Assert.Equal(before!.SavedAt, after!.SavedAt);
        Assert.Null(after.Value.Request);
    }

    [Fact]
    public async Task SubmitAsync_Created_UpdatesCacheSnapshotAndClearsNotice()
    {
        using var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(new MyBarberRequestResponse(null));
        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Clock.Now = Now + TimeSpan.FromMinutes(1);
        harness.Api.Create = _ => Task.FromResult(Request());

        FillValidForm(harness.ViewModel);
        await harness.ViewModel.CityQueryCompletion;
        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.ShowStatus);
        Assert.True(harness.ViewModel.IsJustCreated);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.CreateCalls);
        Assert.Equal(0, harness.Api.MineCalls);

        // 201 содержит заявку: снимок обновлён ответом без второго чтения.
        var entry = await harness.Cache.ReadAsync<MyBarberRequestResponse>(
            CacheKeys.User(CacheKeys.BarberRequestMine));
        Assert.NotNull(entry);
        Assert.Equal(harness.Clock.Now, entry!.SavedAt);
        Assert.NotNull(entry.Value.Request);
        Assert.Equal(BarberRequestStatus.Pending, entry.Value.Request!.Status);
    }

    [Fact]
    public async Task SubmitAsync_Forbidden_KeepsCacheAndShowsRoleError()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync();

        harness.Api.Create = _ => Task.FromException<BarberRequestResponse>(
            ApiError(HttpStatusCode.Forbidden, "barberRequest.create.forbidden"));

        FillValidForm(harness.ViewModel);
        await harness.ViewModel.CityQueryCompletion;
        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(OnlyCustomerText, harness.ViewModel.SubmitError);
        Assert.False(harness.ViewModel.CanRetrySubmit);
        Assert.True(harness.ViewModel.ShowForm);
        Assert.Equal(1, harness.Api.CreateCalls);
        Assert.Equal(1, harness.Api.MineCalls);

        var entry = await harness.Cache.ReadAsync<MyBarberRequestResponse>(
            CacheKeys.User(CacheKeys.BarberRequestMine));
        Assert.NotNull(entry);
        Assert.Null(entry!.Value.Request);
    }

    [Fact]
    public async Task SubmitAsync_ValidationProblem_KeepsCacheAndShowsFieldError()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync();

        harness.Api.Create = _ => Task.FromException<BarberRequestResponse>(
            ApiError(HttpStatusCode.BadRequest, "barberRequest.city"));

        FillValidForm(harness.ViewModel);
        await harness.ViewModel.CityQueryCompletion;
        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.HasCityError);
        Assert.Equal(CityRequiredText, harness.ViewModel.CityError);
        Assert.False(harness.ViewModel.HasSubmitError);
        Assert.False(harness.ViewModel.CanRetrySubmit);
        Assert.Equal(1, harness.Api.CreateCalls);

        var entry = await harness.Cache.ReadAsync<MyBarberRequestResponse>(
            CacheKeys.User(CacheKeys.BarberRequestMine));
        Assert.NotNull(entry);
        Assert.Null(entry!.Value.Request);
    }

    [Fact]
    public async Task SubmitAsync_Conflict_ReloadsFreshStatusWithoutNotice()
    {
        using var harness = new Harness();
        var reads = 0;
        harness.Api.Mine = () => Task.FromResult(Response(reads++ == 0 ? null : Request()));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowForm);

        harness.Api.Create = _ => Task.FromException<BarberRequestResponse>(
            ApiError(HttpStatusCode.Conflict, "barberRequest.create.alreadyPending"));

        FillValidForm(harness.ViewModel);
        await harness.ViewModel.CityQueryCompletion;
        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        // 409 по-прежнему лечится чтением: показывается фактический статус без пометки, потому
        // что ответ свежий, и снимок обновляется этим чтением.
        Assert.True(harness.ViewModel.ShowStatus);
        Assert.False(harness.ViewModel.IsJustCreated);
        Assert.Equal(PendingHeading, harness.ViewModel.StatusHeading);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.CreateCalls);
        Assert.Equal(2, harness.Api.MineCalls);

        var entry = await harness.Cache.ReadAsync<MyBarberRequestResponse>(
            CacheKeys.User(CacheKeys.BarberRequestMine));
        Assert.NotNull(entry);
        Assert.NotNull(entry!.Value.Request);
    }

    [Fact]
    public async Task SubmitAsync_Unauthorized_ClearsNoticeAndShowsSessionExpired()
    {
        using var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(new MyBarberRequestResponse(null));
        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Api.Create = _ => Task.FromException<BarberRequestResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        FillValidForm(harness.ViewModel);
        await harness.ViewModel.CityQueryCompletion;
        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.ShowSessionExpired);
        Assert.False(harness.ViewModel.ShowForm);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.SubmitError);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_ReadsApiDirectly()
    {
        using var harness = new Harness(withOffline: false);
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Response(Request()));
        harness.Api.Mine = () => Task.FromResult(Response(Request()));

        await harness.ViewModel.InitializeAsync();

        // Ридер отключён: экран идёт в API как до офлайн-этапа и пометку не показывает.
        Assert.True(harness.ViewModel.ShowStatus);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.Api.MineCalls);
    }

    /// <summary>
    /// Заявка с разумными значениями по умолчанию.
    /// </summary>
    /// <param name="status">Статус заявки.</param>
    /// <param name="reviewedAt">Когда рассмотрена.</param>
    /// <param name="rejectionReason">Причина отказа.</param>
    private static BarberRequestResponse Request(
        BarberRequestStatus status = BarberRequestStatus.Pending,
        DateTimeOffset? reviewedAt = null,
        string? rejectionReason = null) =>
        new(
            Guid.Parse("0199d3b4-1f2c-7cc5-9c1a-2b3c4d5e6f70"),
            status,
            "Ева Мастерова",
            5,
            CityQuery,
            null,
            false,
            CreatedAt,
            reviewedAt,
            rejectionReason,
            "+79991234567");

    private static MyBarberRequestResponse Response(BarberRequestResponse? request) => new(request);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, params string[] codes) =>
        new(
            statusCode,
            "Request failed.",
            codes,
            new Dictionary<string, string[]>());

    /// <summary>
    /// Заполняет форму валидными значениями: тест проверяет отправку, а не ошибки полей.
    /// </summary>
    /// <param name="viewModel">Экран заявки.</param>
    private static void FillValidForm(BarberRequestViewModel viewModel)
    {
        viewModel.DisplayName = "Ева Мастерова";
        viewModel.ExperienceYears = "5";
        viewModel.City = CityQuery;
        viewModel.PhoneNumber = "+7 999 123-45-67";
        viewModel.About = "Стригу с 2019 года.";
    }

    /// <summary>
    /// Цикл с мгновенными паузами: тест не ждёт настоящих секунд.
    /// </summary>
    private static AutoRetryLoop FastRetry() =>
        new(
            static (_, _) => Task.CompletedTask,
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Собранный экран: сессия, кэш в памяти, ридер и ViewModel.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(bool withOffline = true)
        {
            Store.Tokens = new StoredTokens("access-1", "refresh-1");
            Session = new TokenSession(Store);
            Clock = new FixedTimeProvider(Now);
            Cache = new InMemoryLocalCache(Clock);
            Offline = new OfflineReader(Cache, Connectivity, Clock);
            CitySuggestions = new CitySuggestions(CityApi, static (_, _) => Task.CompletedTask);

            ViewModel = new BarberRequestViewModel(
                Api,
                Session,
                CitySuggestions,
                Clock,
                FastRetry(),
                withOffline ? Offline : null);
        }

        public FakeTokenStore Store { get; } = new();

        public TokenSession Session { get; }

        public FakeBarberRequestsApi Api { get; } = new();

        public FakeCitySearchApi CityApi { get; } = new();

        public CitySuggestions CitySuggestions { get; }

        public FakeConnectivity Connectivity { get; } = new() { IsOnline = true };

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public OfflineReader Offline { get; }

        public BarberRequestViewModel ViewModel { get; }

        public Task WriteCacheAsync(MyBarberRequestResponse response) =>
            Cache.WriteAsync(
                CacheKeys.User(CacheKeys.BarberRequestMine),
                response,
                CancellationToken.None);

        public void Dispose()
        {
            ViewModel.Dispose();
            Session.Dispose();
        }
    }

    /// <summary>
    /// Подменённый клиент заявки: считает чтения и создания, ответы задаются тестом.
    /// </summary>
    private sealed class FakeBarberRequestsApi : IBarberRequestsApi
    {
        public int MineCalls { get; private set; }

        public int CreateCalls { get; private set; }

        public Func<Task<MyBarberRequestResponse>> Mine { get; set; } =
            () => Task.FromResult(new MyBarberRequestResponse(null));

        public Func<CreateBarberRequestRequest, Task<BarberRequestResponse>> Create { get; set; } =
            _ => Task.FromResult(Request());

        public Task<MyBarberRequestResponse> GetMineAsync(CancellationToken cancellationToken = default)
        {
            MineCalls++;

            return Mine();
        }

        public Task<BarberRequestResponse> CreateAsync(
            CreateBarberRequestRequest request,
            CancellationToken cancellationToken = default)
        {
            CreateCalls++;

            return Create(request);
        }
    }

    /// <summary>
    /// Подменённое публичное API: экран заявки берёт из него только подсказки города.
    /// </summary>
    /// <remarks>
    /// Остальные чтения честно падают: если экран внезапно начнёт их звать, тест скажет об этом,
    /// а не вернёт пустоту. Подсказки пустые и без отказа — форма не должна зависеть от сети.
    /// </remarks>
    private sealed class FakeCitySearchApi : IBarberSearchApi
    {
        public Task<IReadOnlyList<CitySuggestionResponse>> GetCitySuggestionsAsync(
            string query,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CitySuggestionResponse>>([]);

        public Task<PagedResponse<BarberSearchItemResponse>> SearchBarbersAsync(
            BarberSearchFilters filters,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран заявки не ищет мастеров.");

        public Task<IReadOnlyList<SpecializationResponse>> GetSpecializationsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран заявки не читает справочники.");

        public Task<IReadOnlyList<HairServiceResponse>> GetHairServicesAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран заявки не читает справочники.");

        public Task<BarberProfileResponse> GetBarberProfileAsync(
            Guid id,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран заявки не читает карточки.");

        public Task<BarberSlotsResponse> GetSlotsAsync(
            Guid barberProfileId,
            DateOnly slotDate,
            Guid? hairServiceId,
            Guid? salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран заявки не читает слоты.");

        public Task<PagedResponse<ReviewResponse>> GetReviewsAsync(
            Guid barberProfileId,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран заявки не читает отзывы.");

        public Task<IReadOnlyList<SalonDirectoryItemResponse>> SearchSalonsAsync(
            string? city,
            string? search,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран заявки не читает каталог.");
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
    /// Подсказка о сети, которой управляет тест.
    /// </summary>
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

    /// <summary>
    /// Часы, которые тест переводит вручную: срок жизни проверяется без ожидания.
    /// </summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
