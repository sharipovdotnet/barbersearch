using System.Net;
using BarberSearch.Contracts.BarberProfiles.AddBarberProfileService;
using BarberSearch.Contracts.BarberProfiles.CreateBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfileSalons;
using BarberSearch.Contracts.BarberProfiles.UpdateBarberProfile;
using BarberSearch.Contracts.BarberProfiles.UpdateBarberProfileService;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.HairServices;
using BarberSearch.Domain.Salons;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Barber;
using BarberSearch.Mobile.Core.Media;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Офлайн-чтение раздела «Профиль» кабинета мастера: карточка с услугами и метаданными фото,
/// состояние аватара из кэша, пометка и неизменность кэша при сбое записей.
/// </summary>
/// <remarks>
/// Кэш настоящий — <see cref="InMemoryLocalCache"/> под настоящим <see cref="OfflineReader"/>:
/// проверяются связка экрана с ридером, ключи и срок жизни, а не подделка чтения. Фейки API
/// повторяют форму интерфейсов, но живут приватно в этом файле: общие тестовые классы не
/// меняются, а соседние срезы могут править свои. Записи (услуги, специализации, аватар)
/// остаются сетевыми: при ошибке они не меняют ни кэш, ни показанную карточку.
/// </remarks>
public sealed class BarberCabinetProfileOfflineTests
{
    private const string OwnProfileResource = "barber-own-profile";
    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string HideFailedText = "Не удалось скрыть услугу. Попробуйте ещё раз.";

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly Guid ProfileId = Guid.Parse("9e100000-0000-4000-8000-000000000001");
    private static readonly Guid OwnerId = Guid.Parse("9e100000-0000-4000-8000-0000000000c1");
    private static readonly Guid BarberServiceId = Guid.Parse("9e100000-0000-4000-8000-000000000004");
    private static readonly Guid HiddenBarberServiceId = Guid.Parse("9e100000-0000-4000-8000-000000000014");
    private static readonly Guid HairServiceId = Guid.Parse("9e100000-0000-4000-8000-000000000005");
    private static readonly Guid HiddenHairServiceId = Guid.Parse("9e100000-0000-4000-8000-000000000015");
    private static readonly Guid SpecializationId = Guid.Parse("9e100000-0000-4000-8000-0000000000e8");
    private static readonly Guid PhotoId = Guid.Parse("9e100000-0000-4000-8000-0000000000b8");
    private static readonly Guid SalonId = Guid.Parse("9e100000-0000-4000-8000-000000000002");
    private static readonly Guid SalonLinkId = Guid.Parse("9e100000-0000-4000-8000-0000000000d1");
    private static readonly Guid ProfileSpecializationLinkId =
        Guid.Parse("9e100000-0000-4000-8000-0000000000b7");

    private static readonly byte[] AvatarBytes = [1, 2, 3];

    private static string OwnProfileKey => CacheKeys.User(OwnProfileResource);

    private static string MeKey => CacheKeys.User(CacheKeys.Me);

    [Fact]
    public async Task ActivateAsync_OfflineWithCachedCardAndAvatar_ShowsCachedDataAndNotice()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(
            OwnProfileKey,
            ProfileOf(
                services: [Service(), HiddenService()],
                photos: [Photo("Работа")]));
        await harness.Cache.WriteAsync(
            MeKey,
            AccountProfile("/media/avatar-pending.jpg", PhotoModerationStatus.Pending));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        // Карточка, скрытая услуга, метаданные фото и состояние аватара пришли из кэша.
        Assert.True(viewModel.IsReady);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal("Тимур Мастеров", viewModel.DisplayName);
        Assert.Collection(
            viewModel.Services,
            active => Assert.True(active.IsActive),
            hidden =>
            {
                Assert.True(hidden.IsHidden);
                Assert.Equal("Скрыта", hidden.StatusText);
            });
        Assert.Single(viewModel.Photos);
        Assert.Equal("Опубликовано", viewModel.Photos[0].StatusText);
        Assert.Equal("/media/avatar-pending.jpg", viewModel.AvatarUrl);
        Assert.True(viewModel.HasAvatarStatus);
        Assert.Equal("На проверке", viewModel.AvatarStatusText);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);

        // Офлайн сеть не трогалась: ридер отдал сохранённые копии сам.
        Assert.Equal(0, harness.ProfileApi.OwnCalls);
        Assert.Equal(0, harness.AvatarApi.ProfileCalls);
        Assert.NotNull(await harness.Cache.ReadAsync<BarberProfileResponse>(OwnProfileKey));
        Assert.NotNull(await harness.Cache.ReadAsync<MyProfileResponse>(MeKey));
    }

    [Fact]
    public async Task ActivateAsync_OfflineWithoutCache_ShowsPreviousErrorWithoutRequest()
    {
        var harness = new Harness(online: false);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        // Без кэша — сегодняшняя ошибка и сегодняшний повтор, без пометки.
        Assert.False(viewModel.IsReady);
        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(0, harness.ProfileApi.OwnCalls);
        Assert.Equal(0, harness.AvatarApi.ProfileCalls);
        Assert.Null(await harness.Cache.ReadAsync<BarberProfileResponse>(OwnProfileKey));
        Assert.Null(await harness.Cache.ReadAsync<MyProfileResponse>(MeKey));
    }

    [Fact]
    public async Task ActivateAsync_OfflineWithExpiredCache_ShowsPreviousError()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(OwnProfileKey, ProfileOf());
        await harness.Cache.WriteAsync(MeKey, AccountProfile("/media/avatar.jpg"));

        // Личные данные живут месяц: запись старше этого срока — промах.
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);

        await harness.ViewModel.ActivateAsync();

        Assert.False(harness.ViewModel.IsReady);
        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(0, harness.ProfileApi.OwnCalls);
        Assert.Equal(0, harness.AvatarApi.ProfileCalls);
    }

    [Fact]
    public async Task ActivateAsync_OnlineUnauthorized_WithCachedCard_ShowsSignInRequiredWithoutNotice()
    {
        var harness = new Harness();
        await harness.Cache.WriteAsync(OwnProfileKey, ProfileOf());
        await harness.Cache.WriteAsync(MeKey, AccountProfile("/media/avatar.jpg"));
        harness.ProfileApi.Own = _ => Task.FromException<BarberProfileResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.ActivateAsync();

        // 401 кэшем не подменяется: сессия гаснет, как и без кэша.
        Assert.True(harness.ViewModel.IsSignInRequired);
        Assert.False(harness.ViewModel.IsReady);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.ProfileApi.OwnCalls);
        Assert.Equal(0, harness.AvatarApi.ProfileCalls);
    }

    [Fact]
    public async Task ActivateAsync_OnlineNotFound_WithCachedCard_ShowsNotFoundWithoutNotice()
    {
        var harness = new Harness();
        await harness.Cache.WriteAsync(OwnProfileKey, ProfileOf());
        await harness.Cache.WriteAsync(MeKey, AccountProfile("/media/avatar.jpg"));
        harness.ProfileApi.Own = _ => Task.FromException<BarberProfileResponse>(
            ApiError(HttpStatusCode.NotFound, "barberProfile.notFound"));

        await harness.ViewModel.ActivateAsync();

        // Терминальный отказ не заменяется сохранённой копией.
        Assert.True(harness.ViewModel.IsNotFound);
        Assert.False(harness.ViewModel.IsReady);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.ProfileApi.OwnCalls);
    }

    [Fact]
    public async Task ActivateAsync_FreshAnswerAfterCached_ReplacesDataAndClearsNotice()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(OwnProfileKey, ProfileOf());
        await harness.Cache.WriteAsync(MeKey, AccountProfile("/media/avatar.jpg"));
        await harness.ViewModel.ActivateAsync();
        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Clock.Now = Now.AddMinutes(5);
        harness.ProfileApi.Own = _ => Task.FromResult(ProfileOf(
            displayName: "Анна Мастерова",
            services: [Service(price: 3000m)]));
        harness.AvatarApi.MyProfile = () => Task.FromResult(
            AccountProfile("/media/avatar-new.jpg"));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        // Свежее чтение заменило показанное: пометка снялась, а кэш получил новые ответы.
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal("Анна Мастерова", viewModel.DisplayName);
        Assert.Equal("/media/avatar-new.jpg", viewModel.AvatarUrl);
        Assert.Equal(3000m, Assert.Single(viewModel.Services).Price);

        var card = await harness.Cache.ReadAsync<BarberProfileResponse>(OwnProfileKey);
        Assert.NotNull(card);
        Assert.Equal("Анна Мастерова", card!.Value.DisplayName);
        Assert.Equal(harness.Clock.Now, card.SavedAt);

        var me = await harness.Cache.ReadAsync<MyProfileResponse>(MeKey);
        Assert.NotNull(me);
        Assert.Equal("/media/avatar-new.jpg", me!.Value.AvatarUrl);
        Assert.Equal(harness.Clock.Now, me.SavedAt);
    }

    [Fact]
    public async Task ActivateAsync_CardFreshAvatarCached_ShowsNoticeFromAvatar()
    {
        var harness = new Harness();
        await harness.Cache.WriteAsync(
            MeKey,
            AccountProfile("/media/avatar-pending.jpg", PhotoModerationStatus.Pending));
        harness.AvatarApi.MyProfile = () =>
            Task.FromException<MyProfileResponse>(new HttpRequestException("refused"));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        // Карточка свежая, но показанное состояние аватара взято из кэша — пометка нужна.
        Assert.True(viewModel.IsReady);
        Assert.Null(viewModel.ErrorMessage);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Equal("На проверке", viewModel.AvatarStatusText);
        Assert.Equal(1, harness.ProfileApi.OwnCalls);
        Assert.Equal(1, harness.AvatarApi.ProfileCalls);
    }

    [Fact]
    public async Task ActivateAsync_CachedCardAndAvatar_UsesEarliestSavedAt()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(OwnProfileKey, ProfileOf());

        harness.Clock.Now = Now.AddHours(1);
        await harness.Cache.WriteAsync(MeKey, AccountProfile("/media/avatar.jpg"));

        await harness.ViewModel.ActivateAsync();

        // Пометка говорит о худшем возрасте данных на экране, а не о лучшем.
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
    }

    [Fact]
    public async Task ActivateAsync_OnlineSuccess_WritesCardAndAvatarUnderSharedKeys()
    {
        var harness = new Harness();
        harness.ProfileApi.Own = _ => Task.FromResult(ProfileOf(displayName: "Анна Мастерова"));
        harness.AvatarApi.MyProfile = () => Task.FromResult(
            AccountProfile("/media/avatar-approved.jpg"));

        await harness.ViewModel.ActivateAsync();

        Assert.False(harness.ViewModel.HasOfflineNotice);

        var card = await harness.Cache.ReadAsync<BarberProfileResponse>(OwnProfileKey);
        Assert.NotNull(card);
        Assert.Equal("Анна Мастерова", card!.Value.DisplayName);
        Assert.Equal(Now, card.SavedAt);

        var me = await harness.Cache.ReadAsync<MyProfileResponse>(MeKey);
        Assert.NotNull(me);
        Assert.Equal("/media/avatar-approved.jpg", me!.Value.AvatarUrl);
        Assert.Equal(Now, me.SavedAt);
    }

    [Fact]
    public async Task ActivateAsync_CachedCardWithoutAvatar_FallsBackToCardAvatarWithCardNotice()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(
            OwnProfileKey,
            ProfileOf(avatarUrl: "/media/card-avatar.jpg"));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        // Профиля аккаунта в кэше нет: остаётся одобренный кадр карточки, пометку держит карточка.
        Assert.True(viewModel.IsReady);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal("/media/card-avatar.jpg", viewModel.AvatarUrl);
        Assert.True(viewModel.HasAvatar);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Equal(0, harness.AvatarApi.ProfileCalls);
    }

    [Fact]
    public async Task ActivateAsync_WithoutOfflineReader_ReadsApiDirectlyWithoutNotice()
    {
        var harness = new Harness(online: false, useOfflineReader: false);

        await harness.ViewModel.ActivateAsync();

        // Без ридера поведение прежнее: экран идёт в API и ничего не пишет в кэш.
        Assert.True(harness.ViewModel.IsReady);
        Assert.Equal("Тимур Мастеров", harness.ViewModel.DisplayName);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.ProfileApi.OwnCalls);
        Assert.Equal(1, harness.AvatarApi.ProfileCalls);
        Assert.Null(await harness.Cache.ReadAsync<BarberProfileResponse>(OwnProfileKey));
        Assert.Null(await harness.Cache.ReadAsync<MyProfileResponse>(MeKey));
    }

    [Fact]
    public async Task HideServiceAsync_OfflineFailure_KeepsCacheAndShownCard()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(OwnProfileKey, ProfileOf());
        await harness.Cache.WriteAsync(MeKey, AccountProfile("/media/avatar.jpg"));
        await harness.ViewModel.ActivateAsync();
        harness.ProfileApi.RemoveService = (_, _) =>
            Task.FromException(new HttpRequestException("offline"));

        await harness.ViewModel.HideServiceCommand.ExecuteAsync(harness.ViewModel.Services[0]);

        var viewModel = harness.ViewModel;

        // Запись офлайн не ставится в очередь: сегодняшняя ошибка, строка и кэш не тронуты.
        Assert.Equal(HideFailedText, viewModel.ActionError);
        Assert.False(viewModel.IsMutating);
        Assert.True(Assert.Single(viewModel.Services).IsActive);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(0, harness.ProfileApi.OwnCalls);
        Assert.Equal(HairServiceId, Assert.Single(harness.ProfileApi.ServiceRemovals));

        var card = await harness.Cache.ReadAsync<BarberProfileResponse>(OwnProfileKey);
        Assert.NotNull(card);
        Assert.Equal(Now, card!.SavedAt);
        Assert.True(Assert.Single(card.Value.Services).IsActive);
    }

    [Fact]
    public async Task ChangeAvatarAsync_OfflineFailure_KeepsCacheAndNotice()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(OwnProfileKey, ProfileOf());
        await harness.Cache.WriteAsync(MeKey, AccountProfile("/media/avatar.jpg"));
        await harness.ViewModel.ActivateAsync();
        harness.Picker.Pick = () => Task.FromResult<PortfolioImage?>(
            new PortfolioImage(AvatarBytes, "avatar.jpg", "image/jpeg"));
        harness.AvatarApi.Upload = _ =>
            Task.FromException<AvatarUploadResponse>(new HttpRequestException("offline"));

        await harness.ViewModel.ChangeAvatarCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        // Загрузка офлайн — сегодняшняя ошибка; показанный аватар и кэш остаются прежними.
        Assert.Equal(NetworkText, viewModel.AvatarError);
        Assert.Null(viewModel.AvatarAnnouncement);
        Assert.Equal("/media/avatar.jpg", viewModel.AvatarUrl);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(1, harness.AvatarApi.UploadCalls);
        Assert.Equal(0, harness.AvatarApi.ProfileCalls);

        var me = await harness.Cache.ReadAsync<MyProfileResponse>(MeKey);
        Assert.NotNull(me);
        Assert.Equal(Now, me!.SavedAt);
        Assert.Equal("/media/avatar.jpg", me.Value.AvatarUrl);
    }

    [Fact]
    public async Task ActivateAfterServiceChangeAsync_CachedCard_DoesNotWriteSpecializations()
    {
        var harness = new Harness(online: false);
        await harness.Cache.WriteAsync(
            OwnProfileKey,
            ProfileOf(
                services: [Service()],
                specializations: []));
        await harness.Cache.WriteAsync(MeKey, AccountProfile("/media/avatar.jpg"));

        await harness.ViewModel.ActivateAfterServiceChangeAsync();

        // Сверка специализаций — запись; по сохранённой копии её не строим и офлайн не пишем.
        Assert.True(harness.ViewModel.IsReady);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.ActionError);
        Assert.Equal(0, harness.ProfileApi.OwnCalls);
        Assert.Empty(harness.ProfileApi.SpecializationAdds);
        Assert.Empty(harness.ProfileApi.SpecializationRemovals);
    }

    private static BarberProfileResponse ProfileOf(
        string displayName = "Тимур Мастеров",
        string? avatarUrl = null,
        IReadOnlyList<BarberProfileServiceResponse>? services = null,
        IReadOnlyList<BarberProfileSpecializationResponse>? specializations = null,
        IReadOnlyList<BarberProfilePhotoResponse>? photos = null) =>
        new(
            ProfileId,
            OwnerId,
            avatarUrl,
            displayName,
            Grade.SeniorBarber,
            "Стригу с 2014 года.",
            8,
            [Language.Ru, Language.En],
            [],
            4.8m,
            12,
            [],
            [PaymentMethod.Cash, PaymentMethod.Sbp],
            [],
            [],
            "Опаздывающих жду 10 минут.",
            true,
            true,
            services ?? [Service()],
            [Salon()],
            specializations ?? [ProfileSpecialization()],
            [],
            photos ?? [],
            0,
            null,
            TelegramUsername: null,
            IsTelegramUsernameVerified: false,
            MaxUsername: null);

    private static BarberProfileServiceResponse Service(
        decimal price = 2400m,
        bool isActive = true,
        Guid? hairServiceId = null,
        Guid? barberServiceId = null) =>
        new(
            barberServiceId ?? BarberServiceId,
            hairServiceId ?? HairServiceId,
            "Стрижка",
            ServiceCategory.Haircut,
            30,
            price,
            60,
            isActive,
            SpecializationId,
            "Фейд");

    private static BarberProfileServiceResponse HiddenService() =>
        Service(
            isActive: false,
            hairServiceId: HiddenHairServiceId,
            barberServiceId: HiddenBarberServiceId);

    private static BarberProfileSpecializationResponse ProfileSpecialization() =>
        new(ProfileSpecializationLinkId, SpecializationId, "Фейд", null);

    private static BarberProfileSalonResponse Salon() =>
        new(
            SalonLinkId,
            SalonId,
            "Klipp",
            "Ленина, 1",
            "Москва",
            "Россия",
            "Europe/Moscow",
            PlaceKind.Salon,
            true,
            []);

    private static BarberProfilePhotoResponse Photo(string? description = null) =>
        new(
            PhotoId,
            "/media/photo.jpg",
            "/media/photo.jpg?size=md",
            description,
            0,
            true,
            false,
            PhotoModerationStatus.Approved,
            null);

    private static MyProfileResponse AccountProfile(
        string? avatarUrl = null,
        PhotoModerationStatus avatarStatus = PhotoModerationStatus.Approved,
        bool isAvatarBlocked = false,
        string? rejectionReason = null) =>
        new(
            OwnerId,
            "master@example.test",
            "Тимур",
            "Мастеров",
            "+7 900 000-00-00",
            avatarUrl,
            UserRole.Barber,
            ProfileId,
            true,
            true,
            new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 14, 18, 0, 0, TimeSpan.Zero),
            isAvatarBlocked,
            avatarStatus,
            rejectionReason,
            new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero),
            TelegramUsername: null,
            IsTelegramUsernameVerified: false,
            MaxUsername: null);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Собранный раздел: настоящий ридер поверх кэша в памяти, фейки API, выбор файла и часы.
    /// </summary>
    private sealed class Harness
    {
        public Harness(bool online = true, bool useOfflineReader = true)
        {
            Clock = new Clock(Now);
            Cache = new InMemoryLocalCache(Clock);
            Connectivity = new FakeConnectivity { IsOnline = online };
            Reader = new OfflineReader(Cache, Connectivity, Clock);

            ViewModel = new BarberCabinetProfileViewModel(
                ProfileApi,
                AvatarApi,
                Picker,
                Clock,
                NoRepeatRetry(),
                useOfflineReader ? Reader : null);

            ViewModel.Initialize(ProfileId);
        }

        public Clock Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public FakeConnectivity Connectivity { get; }

        public OfflineReader Reader { get; }

        public FakeBarberProfileApi ProfileApi { get; } = new();

        public FakeAccountAvatarApi AvatarApi { get; } = new();

        public FakePhotoPicker Picker { get; } = new();

        public BarberCabinetProfileViewModel ViewModel { get; }

        /// <summary>
        /// Цикл повтора, который не делает фоновых попыток: первая же пауза сразу отменяется.
        /// </summary>
        /// <remarks>
        /// Проверяется состояние ошибки, а не сам цикл: настоящие паузы растянули бы тест и
        /// оставили бы фоновый повтор, который мог бы менять состояние после проверок.
        /// </remarks>
        /// <returns>Цикл без повторов.</returns>
        private static AutoRetryLoop NoRepeatRetry() =>
            new(
                static (_, _) => Task.FromCanceled(new CancellationToken(canceled: true)),
                [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);
    }

    /// <summary>
    /// Часы теста, у которых можно сдвинуть «сейчас»: срок жизни кэша проверяется без ожидания.
    /// </summary>
    /// <param name="now">Зафиксированный момент.</param>
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// Сетевая подсказка, которой управляет тест.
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
    /// Подменённый клиент собственной карточки: чтение и две записи прайса.
    /// </summary>
    /// <remarks>
    /// Остальные члены интерфейса честно падают: если раздел внезапно начнёт их звать, тест
    /// скажет об этом, а не вернёт пустоту.
    /// </remarks>
    private sealed class FakeBarberProfileApi : IBarberProfileApi
    {
        public Func<Guid, Task<BarberProfileResponse>> Own { get; set; } =
            _ => Task.FromResult(ProfileOf());

        public Func<Guid, Guid, Task> RemoveService { get; set; } =
            (_, _) => Task.CompletedTask;

        public Func<Guid, Guid, Task> AddSpecialization { get; set; } =
            (_, _) => Task.CompletedTask;

        public Func<Guid, Guid, Task> RemoveSpecialization { get; set; } =
            (_, _) => Task.CompletedTask;

        public int OwnCalls { get; private set; }

        public List<Guid> ServiceRemovals { get; } = [];

        public List<Guid> SpecializationAdds { get; } = [];

        public List<Guid> SpecializationRemovals { get; } = [];

        public async Task<BarberProfileResponse> GetOwnAsync(
            Guid barberProfileId,
            CancellationToken cancellationToken = default)
        {
            OwnCalls++;

            return await Own(barberProfileId);
        }

        public async Task RemoveServiceAsync(
            Guid barberProfileId,
            Guid hairServiceId,
            CancellationToken cancellationToken = default)
        {
            ServiceRemovals.Add(hairServiceId);

            await RemoveService(barberProfileId, hairServiceId);
        }

        public async Task AddSpecializationAsync(
            Guid barberProfileId,
            Guid specializationId,
            CancellationToken cancellationToken = default)
        {
            SpecializationAdds.Add(specializationId);

            await AddSpecialization(barberProfileId, specializationId);
        }

        public async Task RemoveSpecializationAsync(
            Guid barberProfileId,
            Guid specializationId,
            CancellationToken cancellationToken = default)
        {
            SpecializationRemovals.Add(specializationId);

            await RemoveSpecialization(barberProfileId, specializationId);
        }

        public Task<Guid> CreateAsync(
            BarberProfileCreateRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест раздела не создаёт профиль.");

        public Task UpdateAsync(
            Guid barberProfileId,
            BarberProfileUpdateRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест раздела не сохраняет карточку.");

        public Task<IReadOnlyList<BarberSalonSummaryResponse>> GetSalonsAsync(
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест раздела не читает салоны.");

        public Task AddSalonAsync(
            Guid barberProfileId,
            Guid salonId,
            bool isPrimary,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест раздела не привязывает салон.");

        public Task RemoveSalonAsync(
            Guid barberProfileId,
            Guid salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест раздела не отвязывает салон.");

        public Task SetPrimarySalonAsync(
            Guid barberProfileId,
            Guid salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест раздела не меняет основной салон.");

        public Task AddServiceAsync(
            Guid barberProfileId,
            AddBarberProfileServiceRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест раздела не возвращает услугу.");

        public Task UpdateServiceAsync(
            Guid barberProfileId,
            Guid hairServiceId,
            UpdateBarberProfileServiceRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест раздела не правит услугу.");

        public Task<Guid> UploadPhotoAsync(
            Guid barberProfileId,
            PortfolioPhotoUpload photo,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест раздела не загружает фото.");

        public Task RemovePhotoAsync(
            Guid barberProfileId,
            Guid photoId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест раздела не удаляет фото.");

        public Task UpdatePhotoDescriptionAsync(
            Guid barberProfileId,
            Guid photoId,
            string? description,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест раздела не меняет подпись фото.");

        public Task ReorderPhotosAsync(
            Guid barberProfileId,
            IReadOnlyList<Guid> photoIds,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест раздела не меняет порядок фото.");

        public Task PublishPhotoAsync(
            Guid barberProfileId,
            Guid photoId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест раздела не публикует фото.");

        public Task UnpublishPhotoAsync(
            Guid barberProfileId,
            Guid photoId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест раздела не скрывает фото.");
    }

    /// <summary>
    /// Подменённый клиент аватара: чтение профиля аккаунта, загрузка и удаление.
    /// </summary>
    private sealed class FakeAccountAvatarApi : IAccountAvatarApi
    {
        public Func<Task<MyProfileResponse>> MyProfile { get; set; } =
            () => Task.FromResult(AccountProfile("/media/avatar.jpg"));

        public Func<PortfolioImage, Task<AvatarUploadResponse>> Upload { get; set; } =
            _ => Task.FromResult(new AvatarUploadResponse(
                "/media/avatar-uploaded.jpg",
                PhotoModerationStatus.Pending));

        public Func<Task> Delete { get; set; } = () => Task.CompletedTask;

        public int ProfileCalls { get; private set; }

        public int UploadCalls { get; private set; }

        public int DeleteCalls { get; private set; }

        public async Task<MyProfileResponse> GetMyProfileAsync(
            CancellationToken cancellationToken = default)
        {
            ProfileCalls++;

            return await MyProfile();
        }

        public async Task<AvatarUploadResponse> UploadAvatarAsync(
            PortfolioImage image,
            CancellationToken cancellationToken = default)
        {
            UploadCalls++;

            return await Upload(image);
        }

        public async Task DeleteAvatarAsync(CancellationToken cancellationToken = default)
        {
            DeleteCalls++;

            await Delete();
        }
    }

    /// <summary>
    /// Подменённый системный пикер: отдаёт заданный кадр либо <c>null</c>, если выбор отменён.
    /// </summary>
    private sealed class FakePhotoPicker : IPortfolioPhotoPicker
    {
        public Func<Task<PortfolioImage?>> Pick { get; set; } =
            () => Task.FromResult<PortfolioImage?>(null);

        public int PickCalls { get; private set; }

        public async Task<PortfolioImage?> PickAsync(CancellationToken cancellationToken = default)
        {
            PickCalls++;

            return await Pick();
        }
    }
}
