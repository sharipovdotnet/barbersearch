using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Bookings.CreateBooking;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.HairServices.GetHairServices;
using BarberSearch.Contracts.Reviews.GetReviews;
using BarberSearch.Contracts.Salons.GetSalonDirectory;
using BarberSearch.Contracts.Specializations.GetSpecializations;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Bookings;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Карточка мастера как экран-источник избранного: делегирование события очереди и тихое
/// перечитывание избранного после подтверждения.
/// </summary>
/// <remarks>
/// Страницы в Core-тестах нет, поэтому проверяется метод карточки, который страница вызывает
/// из обработчика <c>IOutboxEvents.Changed</c>. Карточка получает очередь последними
/// необязательными параметрами; без очереди события ничего не меняют.
/// </remarks>
public sealed class BarberPageOutboxTests
{
    private static readonly Guid UserId = Guid.Parse("9f600000-0000-4000-8000-000000000001");
    private static readonly Guid BarberProfileId = Guid.Parse("9f600000-0000-4000-8000-000000000002");
    private static readonly Guid OtherBarberProfileId = Guid.Parse("9f600000-0000-4000-8000-000000000003");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 11, 0, 0, TimeSpan.Zero);

    private const string WaitingText = "Ожидает отправки";
    private const string NotSentText = "Не отправлено";
    private const string BarberUnavailableText = "Мастер больше недоступен.";

    [Fact]
    public async Task OnOutboxChangedAsync_EnqueuedFavorite_ShowsPendingStateOnCard()
    {
        using var harness = new Harness();
        await harness.ViewModel.Favorite.InitializeAsync(BarberProfileId);

        var enqueued = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberProfileId, true));

        Assert.NotNull(enqueued.Operation);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Enqueued, enqueued.Operation!));

        Assert.True(harness.ViewModel.Favorite.IsFavorite);
        Assert.True(harness.ViewModel.Favorite.HasPendingOperation);
        Assert.Equal(WaitingText, harness.ViewModel.Favorite.PendingStatusText);
        Assert.False(harness.ViewModel.Favorite.HasFailedOperation);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedFavorite_ConfirmsAndReloadsFavorites()
    {
        using var harness = new Harness();
        await harness.ViewModel.Favorite.InitializeAsync(BarberProfileId);
        await harness.ViewModel.Favorite.ToggleCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var snapshot = await harness.Store.CompleteAsync(UserId, operation.Id);

        Assert.NotNull(snapshot);

        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse([FavoriteOf()]));
        var listCalls = harness.Favorites.ListCalls;

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, snapshot!));

        Assert.True(harness.ViewModel.Favorite.IsFavorite);
        Assert.False(harness.ViewModel.Favorite.HasPendingOperation);
        Assert.False(harness.ViewModel.Favorite.HasFailedOperation);
        Assert.False(harness.ViewModel.Favorite.HasError);
        Assert.Equal(listCalls + 1, harness.Favorites.ListCalls);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_FailedFavorite_DelegatesFailureState()
    {
        using var harness = new Harness();
        await harness.ViewModel.Favorite.InitializeAsync(BarberProfileId);
        await harness.ViewModel.Favorite.ToggleCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var failed = await FailAsync(harness, operation, 404, "user.addFavorite.barberProfileNotFound");

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed));

        Assert.True(harness.ViewModel.Favorite.HasPendingOperation);
        Assert.True(harness.ViewModel.Favorite.HasFailedOperation);
        Assert.Equal(NotSentText, harness.ViewModel.Favorite.PendingStatusText);
        Assert.Equal(BarberUnavailableText, harness.ViewModel.Favorite.ErrorText);
        Assert.False(harness.ViewModel.Favorite.IsFavorite);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_OtherBarber_DoesNotTouchFavorite()
    {
        using var harness = new Harness();
        await harness.ViewModel.Favorite.InitializeAsync(BarberProfileId);
        await harness.ViewModel.Favorite.ToggleCommand.ExecuteAsync(null);

        var other = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(OtherBarberProfileId, true));
        var failed = await FailAsync(
            harness,
            other.Operation!,
            404,
            "user.addFavorite.barberProfileNotFound");
        var listCalls = harness.Favorites.ListCalls;

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed));

        Assert.True(harness.ViewModel.Favorite.IsFavorite);
        Assert.True(harness.ViewModel.Favorite.HasPendingOperation);
        Assert.False(harness.ViewModel.Favorite.HasFailedOperation);
        Assert.False(harness.ViewModel.Favorite.HasError);
        Assert.Equal(listCalls, harness.Favorites.ListCalls);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_WithoutOutbox_DoesNothing()
    {
        using var harness = new Harness(withOutbox: false);
        await harness.ViewModel.Favorite.InitializeAsync(BarberProfileId);

        var enqueued = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberProfileId, true));
        var listCalls = harness.Favorites.ListCalls;

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, enqueued.Operation!));

        Assert.False(harness.ViewModel.Favorite.IsFavorite);
        Assert.False(harness.ViewModel.Favorite.HasPendingOperation);
        Assert.False(harness.ViewModel.Favorite.HasFailedOperation);
        Assert.Equal(listCalls, harness.Favorites.ListCalls);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedTwice_ReloadsFavoritesOnceAtATime()
    {
        using var harness = new Harness();
        await harness.ViewModel.Favorite.InitializeAsync(BarberProfileId);
        await harness.ViewModel.Favorite.ToggleCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var snapshot = await harness.Store.CompleteAsync(UserId, operation.Id);

        Assert.NotNull(snapshot);

        var gate = new TaskCompletionSource<MyFavoritesResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var listCalls = 0;

        harness.Favorites.List = () =>
        {
            listCalls++;

            return gate.Task;
        };

        var args = new OutboxChangedEventArgs(OutboxChangeKind.Completed, snapshot!);
        var first = harness.ViewModel.OnOutboxChangedAsync(args);
        var second = harness.ViewModel.OnOutboxChangedAsync(args);

        await second;
        Assert.Equal(1, listCalls);

        gate.SetResult(new MyFavoritesResponse([FavoriteOf()]));
        await first;

        Assert.Equal(1, listCalls);
        Assert.True(harness.ViewModel.Favorite.IsFavorite);
        Assert.False(harness.ViewModel.Favorite.HasPendingOperation);
    }

    private static async Task<OutboxOperation> FailAsync(
        Harness harness,
        OutboxOperation operation,
        int httpStatus,
        string errorCode)
    {
        var claimed = await harness.Store.ClaimAsync(UserId, operation.Id, Now);

        Assert.NotNull(claimed);

        var failed = await harness.Store.MarkAsync(
            UserId,
            operation.Id,
            OutboxOperationStatus.Failed,
            httpStatus,
            errorCode,
            [errorCode],
            null,
            Now);

        Assert.NotNull(failed);

        return failed!;
    }

    private static FavoriteBarberResponse FavoriteOf() =>
        new(
            BarberProfileId,
            "Тимур Мастеров",
            null,
            Grade.SeniorBarber,
            4.8m,
            12,
            true,
            true,
            "E2E Studio",
            "Москва",
            PlaceKind.Salon,
            Now);

    private sealed class Harness : IDisposable
    {
        public Harness(bool withOutbox = true)
        {
            Owner = new FakeOwnerProvider(UserId);
            Store = new InMemoryOutboxStore();
            Service = new OutboxService(Store, Owner, Events, Sync, Clock);
            TokenStore.Tokens = new StoredTokens("access-1", "refresh-1");
            Session = new TokenSession(TokenStore);
            ViewModel = new BarberCardViewModel(
                Api,
                BarberSearchApiOptions.FromBaseAddress("http://localhost:5243"),
                Bookings,
                Session,
                Clock,
                Account,
                Favorites,
                offline: null,
                outbox: withOutbox ? Service : null,
                outboxSync: withOutbox ? Sync : null);
        }

        public FakeOwnerProvider Owner { get; }

        public InMemoryOutboxStore Store { get; }

        public OutboxService Service { get; }

        public OutboxEvents Events { get; } = new();

        public FakeSync Sync { get; } = new();

        public FakeAccountApi Account { get; } = new();

        public FakeFavoritesApi Favorites { get; } = new();

        public FakeTokenStore TokenStore { get; } = new();

        public TokenSession Session { get; }

        public BarberCardViewModel ViewModel { get; }

        public TimeProvider Clock { get; } = new FixedTimeProvider(Now);

        public FakeBarberApi Api { get; } = new();

        public FakeBookingsApi Bookings { get; } = new();

        public void Dispose() => Session.Dispose();
    }

    private sealed class FakeOwnerProvider(Guid? owner) : IOutboxOwnerProvider
    {
        public Guid? Owner { get; set; } = owner;

        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Owner);
    }

    private sealed class FakeSync : IOutboxSync
    {
        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));

        public void RequestSync(OutboxSyncTrigger trigger)
        {
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeAccountApi : IAccountApi
    {
        public Func<Task<MeResponse>> Me { get; set; } = () => Task.FromResult(
            new MeResponse(UserId, "client@example.com", "Customer", null, true));

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default) => Me();

        public Task<BarberSearch.Contracts.Users.Me.MyProfileResponse> GetMyProfileAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает профиль аккаунта.");

        public Task UpdateProfileAsync(
            Guid userId,
            string firstName,
            string lastName,
            string? phoneNumber,
            string? avatarUrl,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null,
            string? telegramUsername = null,
             string? maxUsername = null) =>
            throw new NotSupportedException("Карточка не правит профиль аккаунта.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не подтверждает email.");
    }

    private sealed class FakeFavoritesApi : IFavoritesApi
    {
        public Func<Task<MyFavoritesResponse>> List { get; set; } =
            () => Task.FromResult(new MyFavoritesResponse([]));

        public int ListCalls { get; private set; }

        public Task<MyFavoritesResponse> GetFavoritesAsync(CancellationToken cancellationToken = default)
        {
            ListCalls++;

            return List();
        }

        public Task AddFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RemoveFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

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
    /// Публичные чтения карточки: в этих проверках не используются — очередь и избранное
    /// проверяются без загрузки профиля.
    /// </summary>
    private sealed class FakeBarberApi : IBarberSearchApi
    {
        public Task<PagedResponse<BarberSearchItemResponse>> SearchBarbersAsync(
            BarberSearchFilters filters,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не ищет мастеров.");

        public Task<IReadOnlyList<SpecializationResponse>> GetSpecializationsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает специализации.");

        public Task<IReadOnlyList<HairServiceResponse>> GetHairServicesAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает услуги.");

        public Task<IReadOnlyList<CitySuggestionResponse>> GetCitySuggestionsAsync(
            string query,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает подсказки города.");

        public Task<BarberProfileResponse> GetBarberProfileAsync(
            Guid id,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Профиль в этой проверке не загружается.");

        public Task<BarberSlotsResponse> GetSlotsAsync(
            Guid barberProfileId,
            DateOnly slotDate,
            Guid? hairServiceId,
            Guid? salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Слоты в этой проверке не загружаются.");

        public Task<PagedResponse<ReviewResponse>> GetReviewsAsync(
            Guid barberProfileId,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Отзывы в этой проверке не загружаются.");

        public Task<IReadOnlyList<SalonDirectoryItemResponse>> SearchSalonsAsync(
            string? city,
            string? search,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не ищет салоны.");
    }

    /// <summary>
    /// Записи клиента: в этих проверках не используются — бронь не создаётся.
    /// </summary>
    private sealed class FakeBookingsApi : IBookingsApi
    {
        public Task<Guid> CreateBookingAsync(
            CreateBookingRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не создаёт бронь в этой проверке.");

        public Task<PagedResponse<BookingResponse>> GetBookingsAsync(
            BookingScope scope,
            Guid userId,
            string? cursor = null,
            int pageSize = 20,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает записи.");

        public Task CancelBookingAsync(
            Guid bookingId,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null) =>
            throw new NotSupportedException("Карточка не отменяет записи.");

        public Task<BarberSlotsResponse> GetRescheduleSlotsAsync(
            Guid bookingId,
            DateOnly slotDate,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не переносит записи.");

        public Task RescheduleBookingAsync(
            Guid bookingId,
            DateTimeOffset startAt,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null,
            DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException("Карточка не переносит записи.");
    }
}
