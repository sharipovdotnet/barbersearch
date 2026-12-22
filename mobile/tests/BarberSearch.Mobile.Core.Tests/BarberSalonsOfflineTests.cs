using System.Net;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfileSalons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-чтения раздела «Салоны»: сохранённый список, пометка и прежний путь без
/// ридера.
/// </summary>
/// <remarks>
/// Раздел делает два чтения: список салонов (он и виден на экране) и вспомогательный
/// <c>/me</c> для владения. Кэш в памяти и зафиксированные часы позволяют проверить оба без
/// сети и ожиданий; смена основного салона остаётся записью, поэтому кэш и показанный список
/// она не меняет.
/// </remarks>
public sealed class BarberSalonsOfflineTests
{
    private const string SalonsKey = "barber-salons";

    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    private const string LoadFailedText = "Не удалось загрузить салоны.";

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ActivateAsync_OfflineWithCache_ShowsCachedSalonsAndNotice()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteSalonsAsync(BarberCabinetData.SalonSummary(isPrimary: true));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(viewModel.Salons);

        Assert.Equal(BarberCabinetFixtures.SalonId, item.SalonId);
        Assert.True(item.IsPrimary);
        Assert.True(viewModel.HasLoaded);
        Assert.True(viewModel.ShowContent);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.ShowError);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Equal(0, harness.Profile.SalonCalls);
        Assert.Equal(0, harness.Account.MeCalls);
    }

    [Fact]
    public async Task ActivateAsync_OfflineWithoutCache_ShowsNetworkErrorWithoutRequest()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(salonsRetry: BarberCabinetRetry.Gated(gate.Task));
        harness.Connectivity.IsOnline = false;

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Empty(viewModel.Salons);
        Assert.True(viewModel.IsAutoRetrying);
        Assert.Equal(0, harness.Profile.SalonCalls);
        Assert.Equal(0, harness.Account.MeCalls);

        viewModel.Deactivate();
        gate.SetResult();
    }

    [Fact]
    public async Task ActivateAsync_OfflineWithExpiredCache_ShowsNetworkError()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(salonsRetry: BarberCabinetRetry.Gated(gate.Task));
        harness.Connectivity.IsOnline = false;
        await harness.WriteSalonsAsync(BarberCabinetData.SalonSummary());
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Empty(viewModel.Salons);
        Assert.Equal(0, harness.Profile.SalonCalls);

        viewModel.Deactivate();
        gate.SetResult();
    }

    [Fact]
    public async Task ActivateAsync_TransportFailureWithCache_ShowsCachedSalonsAndNotice()
    {
        var harness = new Harness();
        await harness.WriteSalonsAsync(BarberCabinetData.SalonSummary(isPrimary: true));
        harness.Profile.Salons = _ => Task.FromException<IReadOnlyList<BarberSalonSummaryResponse>>(
            new HttpRequestException("refused"));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Single(viewModel.Salons);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Equal(1, harness.Profile.SalonCalls);
    }

    [Fact]
    public async Task ActivateAsync_FreshSuccess_ReplacesCacheAndClearsNotice()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteSalonsAsync(BarberCabinetData.SalonSummary());
        await harness.ViewModel.ActivateAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Clock.Now = Now + TimeSpan.FromMinutes(5);
        harness.Profile.Salons = _ => Task.FromResult<IReadOnlyList<BarberSalonSummaryResponse>>(
        [
            BarberCabinetData.SalonSummary(isPrimary: true),
            BarberCabinetData.SalonSummary(BarberCabinetFixtures.OtherSalonId, "Chop-Chop"),
        ]);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Collection(
            viewModel.Salons,
            first => Assert.Equal(BarberCabinetFixtures.SalonId, first.SalonId),
            second => Assert.Equal(BarberCabinetFixtures.OtherSalonId, second.SalonId));
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(1, harness.Profile.SalonCalls);

        var entry = await harness.Cache.ReadAsync<IReadOnlyList<BarberSalonSummaryResponse>>(
            CacheKeys.User(SalonsKey));

        Assert.NotNull(entry);
        var cached = entry!;

        Assert.Collection(
            cached.Value,
            first => Assert.Equal(BarberCabinetFixtures.SalonId, first.SalonId),
            second => Assert.Equal(BarberCabinetFixtures.OtherSalonId, second.SalonId));
        Assert.Equal(harness.Clock.Now, cached.SavedAt);
    }

    [Fact]
    public async Task SetPrimaryAsync_Offline_DoesNotChangeShownSalonsOrCache()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteSalonsAsync(
            BarberCabinetData.SalonSummary(isPrimary: true),
            BarberCabinetData.SalonSummary(BarberCabinetFixtures.OtherSalonId, "Chop-Chop"));
        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        harness.Profile.SetPrimarySalon = (_, _) => Task.FromException(
            new HttpRequestException("refused"));

        await viewModel.SetPrimaryCommand.ExecuteAsync(viewModel.Salons[1]);

        Assert.Single(harness.Profile.PrimaryRequests);
        Assert.Equal(NetworkText, viewModel.ActionError);
        Assert.True(viewModel.Salons[0].IsPrimary);
        Assert.False(viewModel.Salons[1].IsPrimary);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);

        var entry = await harness.Cache.ReadAsync<IReadOnlyList<BarberSalonSummaryResponse>>(
            CacheKeys.User(SalonsKey));

        Assert.NotNull(entry);
        var cached = entry!;

        Assert.Collection(
            cached.Value,
            first => Assert.True(first.IsPrimary),
            second => Assert.False(second.IsPrimary));
        Assert.Equal(Now, cached.SavedAt);
    }

    [Fact]
    public async Task SetPrimaryAsync_Success_ReloadWritesUpdatedCache()
    {
        var harness = new Harness();
        harness.Profile.Salons = _ => Task.FromResult<IReadOnlyList<BarberSalonSummaryResponse>>(
        [
            BarberCabinetData.SalonSummary(isPrimary: true),
            BarberCabinetData.SalonSummary(BarberCabinetFixtures.OtherSalonId, "Chop-Chop"),
        ]);
        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        harness.Clock.Now = Now + TimeSpan.FromMinutes(1);
        harness.Profile.Salons = _ => Task.FromResult<IReadOnlyList<BarberSalonSummaryResponse>>(
        [
            BarberCabinetData.SalonSummary(
                BarberCabinetFixtures.OtherSalonId,
                "Chop-Chop",
                isPrimary: true),
            BarberCabinetData.SalonSummary(isPrimary: false),
        ]);

        await viewModel.SetPrimaryCommand.ExecuteAsync(viewModel.Salons[1]);

        Assert.Equal("Основной салон изменён.", viewModel.Announcement);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.True(viewModel.Salons[0].IsPrimary);
        Assert.Equal(BarberCabinetFixtures.OtherSalonId, viewModel.Salons[0].SalonId);

        var entry = await harness.Cache.ReadAsync<IReadOnlyList<BarberSalonSummaryResponse>>(
            CacheKeys.User(SalonsKey));

        Assert.NotNull(entry);
        var cached = entry!;

        Assert.True(cached.Value[0].IsPrimary);
        Assert.Equal(BarberCabinetFixtures.OtherSalonId, cached.Value[0].SalonId);
        Assert.Equal(harness.Clock.Now, cached.SavedAt);
    }

    [Fact]
    public async Task ActivateAsync_Unauthorized_DoesNotUseCache()
    {
        var harness = new Harness();
        await harness.WriteSalonsAsync(BarberCabinetData.SalonSummary());
        harness.Profile.Salons = _ => Task.FromException<IReadOnlyList<BarberSalonSummaryResponse>>(
            BarberCabinetApiError.Create(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.Equal(BarberProfileText.SessionExpired, viewModel.ErrorMessage);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Empty(viewModel.Salons);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Equal(1, harness.Profile.SalonCalls);
    }

    [Fact]
    public async Task ActivateAsync_NotFound_DoesNotUseCache()
    {
        var harness = new Harness();
        await harness.WriteSalonsAsync(BarberCabinetData.SalonSummary());
        harness.Profile.Salons = _ => Task.FromException<IReadOnlyList<BarberSalonSummaryResponse>>(
            BarberCabinetApiError.Create(HttpStatusCode.NotFound, "barberProfile.notFound"));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.Equal(LoadFailedText, viewModel.ErrorMessage);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Empty(viewModel.Salons);
        Assert.Equal(1, harness.Profile.SalonCalls);
    }

    [Fact]
    public async Task ActivateAsync_MeFromCache_DoesNotShowNotice()
    {
        var harness = new Harness();
        await harness.WriteMeAsync(BarberCabinetFixtures.Me());
        harness.Account.Me = _ => Task.FromException<MeResponse>(
            new HttpRequestException("refused"));
        harness.Profile.Salons = _ => Task.FromResult<IReadOnlyList<BarberSalonSummaryResponse>>(
            [BarberCabinetData.SalonSummary(ownerUserId: BarberCabinetFixtures.CustomerId)]);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(viewModel.Salons);

        Assert.True(item.CanEdit);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(1, harness.Account.MeCalls);
        Assert.Equal(1, harness.Profile.SalonCalls);
    }

    [Fact]
    public async Task ActivateAsync_MeUnavailable_KeepsFreshListWithoutNotice()
    {
        var harness = new Harness();
        harness.Account.Me = _ => Task.FromException<MeResponse>(
            new HttpRequestException("refused"));
        harness.Profile.Salons = _ => Task.FromResult<IReadOnlyList<BarberSalonSummaryResponse>>(
            [BarberCabinetData.SalonSummary(ownerUserId: BarberCabinetFixtures.CustomerId)]);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(viewModel.Salons);

        Assert.False(item.CanEdit);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Equal(1, harness.Account.MeCalls);
        Assert.Equal(1, harness.Profile.SalonCalls);
    }

    [Fact]
    public async Task ActivateAsync_WithoutOfflineReader_ReadsApiDirectlyAndShowsNoNotice()
    {
        var harness = new Harness(withOffline: false);
        harness.Connectivity.IsOnline = false;
        await harness.WriteSalonsAsync(BarberCabinetData.SalonSummary());
        harness.Profile.Salons = _ => Task.FromResult<IReadOnlyList<BarberSalonSummaryResponse>>(
            [BarberCabinetData.SalonSummary(isPrimary: true)]);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.Single(viewModel.Salons);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(1, harness.Profile.SalonCalls);
        Assert.Equal(1, harness.Account.MeCalls);
    }

    [Fact]
    public async Task ActivateAsync_WithoutOfflineReader_TransportFailureShowsError()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(
            withOffline: false,
            salonsRetry: BarberCabinetRetry.Gated(gate.Task));
        harness.Profile.Salons = _ => Task.FromException<IReadOnlyList<BarberSalonSummaryResponse>>(
            new HttpRequestException("refused"));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Profile.SalonCalls);

        viewModel.Deactivate();
        gate.SetResult();
    }

    [Fact]
    public async Task Initialize_AfterCachedList_ClearsNotice()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteSalonsAsync(BarberCabinetData.SalonSummary());
        await harness.ViewModel.ActivateAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.ViewModel.Initialize(Guid.Parse("9e100000-0000-4000-8000-0000000000ff"));

        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Empty(harness.ViewModel.Salons);
    }

    /// <summary>
    /// Собранный раздел: подменённые клиенты, кэш в памяти, ридер и часы.
    /// </summary>
    private sealed class Harness
    {
        public Harness(bool withOffline = true, AutoRetryLoop? salonsRetry = null)
        {
            Clock = new FixedTimeProvider(Now);
            Cache = new InMemoryLocalCache(Clock);
            Offline = new OfflineReader(Cache, Connectivity, Clock);

            ViewModel = new BarberSalonsViewModel(
                Profile,
                Account,
                salonsRetry,
                withOffline ? Offline : null);

            ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
        }

        public FakeBarberProfileApi Profile { get; } = new();

        public FakeAccountApi Account { get; } = new();

        public FakeConnectivity Connectivity { get; } = new() { IsOnline = true };

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public OfflineReader Offline { get; }

        public BarberSalonsViewModel ViewModel { get; }

        public Task WriteSalonsAsync(params BarberSalonSummaryResponse[] salons) =>
            Cache.WriteAsync<IReadOnlyList<BarberSalonSummaryResponse>>(
                CacheKeys.User(SalonsKey),
                salons,
                CancellationToken.None);

        public Task WriteMeAsync(MeResponse me) =>
            Cache.WriteAsync(CacheKeys.User(CacheKeys.AuthMe), me, CancellationToken.None);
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
