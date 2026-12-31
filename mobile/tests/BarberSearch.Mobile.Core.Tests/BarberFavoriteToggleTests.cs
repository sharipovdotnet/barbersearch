using System.Net;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки переключателя «в избранном»: чтение состояния, добавление, удаление и отказы.
/// </summary>
/// <remarks>
/// Переключатель живёт на карточке мастера, но проверяется отдельно: у него собственные
/// занятость, причина сбоя и идемпотентность. Список — источник состояния, поэтому
/// «сердечко» отражает ответ <c>GET api/users/me/favorites</c>, а не отдельное чтение признака.
/// </remarks>
public sealed class BarberFavoriteToggleTests
{
    private static readonly Guid UserId = Guid.Parse("9e100000-0000-4000-8000-0000000000f1");
    private static readonly Guid BarberProfileId = Guid.Parse("9e100000-0000-4000-8000-0000000000f2");
    private static readonly Guid OwnBarberProfileId = Guid.Parse("9e100000-0000-4000-8000-0000000000f3");
    private static readonly DateTimeOffset AddedAt = new(2026, 11, 14, 21, 0, 0, TimeSpan.Zero);

    private const string UpdateFailedText = "Не удалось изменить избранное.";
    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string TooManyRequestsText = "Слишком много запросов. Подождите минуту и повторите.";

    [Fact]
    public async Task InitializeAsync_SignedOut_HidesToggleWithoutRequest()
    {
        var harness = new Harness(withTokens: false);

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.False(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsAuthenticated);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.Equal(0, harness.Account.Calls);
        Assert.Equal(0, harness.Favorites.ListCalls);
    }

    [Fact]
    public async Task InitializeAsync_OwnProfile_HidesToggleWithoutFavoritesRead()
    {
        var harness = new Harness();
        harness.Account.Me = () => Task.FromResult(
            new MeResponse(UserId, "barber@example.com", "Barber", OwnBarberProfileId, true));

        await harness.Toggle.InitializeAsync(OwnBarberProfileId);

        Assert.False(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.Equal(0, harness.Favorites.ListCalls);
    }

    [Fact]
    public async Task InitializeAsync_ProfileInFavorites_SelectsHeart()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse([Favorite()]));

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.True(harness.Toggle.IsAvailable);
        Assert.True(harness.Toggle.IsAuthenticated);
        Assert.True(harness.Toggle.IsFavorite);
        Assert.False(harness.Toggle.IsBusy);
        Assert.Equal("В избранном", harness.Toggle.ActionText);
        Assert.Equal("Убрать из избранного", harness.Toggle.AccessibilityLabel);
    }

    [Fact]
    public async Task InitializeAsync_ProfileNotInFavorites_ShowsAddAction()
    {
        var harness = new Harness();

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.True(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.Equal("В избранное", harness.Toggle.ActionText);
        Assert.Equal("Добавить в избранное", harness.Toggle.AccessibilityLabel);
    }

    [Fact]
    public async Task InitializeAsync_FavoritesReadFails_KeepsToggleAvailable()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            new HttpRequestException("refused"));

        await harness.Toggle.InitializeAsync(BarberProfileId);

        // Список не прочитан, но пользователь известен: первое нажатие уточнит состояние
        // идемпотентным ответом сервера, поэтому кнопку прятать не за что.
        Assert.True(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.False(harness.Toggle.HasError);
    }

    [Fact]
    public async Task InitializeAsync_MeReadFails_HidesToggle()
    {
        var harness = new Harness();
        harness.Account.Me = () => Task.FromException<MeResponse>(new HttpRequestException("refused"));

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.False(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsBusy);
    }

    [Fact]
    public async Task InitializeAsync_FavoritesReadUnauthorized_ClearsSessionAndHidesToggle()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.False(harness.Session.IsAuthenticated);
        Assert.False(harness.Toggle.IsAuthenticated);
        Assert.False(harness.Toggle.IsAvailable);
    }

    [Fact]
    public async Task ToggleAsync_Add_AddsAndSelectsHeart()
    {
        var harness = new Harness();
        await harness.Toggle.InitializeAsync(BarberProfileId);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var call = Assert.Single(harness.Favorites.AddCalls);
        Assert.Equal(UserId, call.UserId);
        Assert.Equal(BarberProfileId, call.BarberProfileId);
        Assert.Empty(harness.Favorites.RemoveCalls);
        Assert.True(harness.Toggle.IsFavorite);
        Assert.False(harness.Toggle.HasError);
    }

    [Fact]
    public async Task ToggleAsync_Remove_RemovesAndClearsHeart()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse([Favorite()]));
        await harness.Toggle.InitializeAsync(BarberProfileId);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        var call = Assert.Single(harness.Favorites.RemoveCalls);
        Assert.Equal(UserId, call.UserId);
        Assert.Equal(BarberProfileId, call.BarberProfileId);
        Assert.Empty(harness.Favorites.AddCalls);
        Assert.False(harness.Toggle.IsFavorite);
    }

    [Fact]
    public async Task ToggleAsync_AddDuplicate_CountsAsSelected()
    {
        var harness = new Harness();
        harness.Favorites.Add = (_, _) => Task.FromException(
            ApiError(HttpStatusCode.Conflict, "user.addFavorite.duplicate"));
        await harness.Toggle.InitializeAsync(BarberProfileId);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        Assert.True(harness.Toggle.IsFavorite);
        Assert.False(harness.Toggle.HasError);
    }

    [Fact]
    public async Task ToggleAsync_RemoveMissing_CountsAsRemoved()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse([Favorite()]));
        harness.Favorites.Remove = (_, _) => Task.FromException(
            ApiError(HttpStatusCode.NotFound, "user.removeFavorite.notFound"));
        await harness.Toggle.InitializeAsync(BarberProfileId);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        Assert.False(harness.Toggle.IsFavorite);
        Assert.False(harness.Toggle.HasError);
    }

    [Fact]
    public async Task ToggleAsync_NetworkFailure_ShowsTextAndKeepsState()
    {
        var harness = new Harness();
        harness.Favorites.Add = (_, _) => Task.FromException(new HttpRequestException("refused"));
        await harness.Toggle.InitializeAsync(BarberProfileId);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        Assert.False(harness.Toggle.IsFavorite);
        Assert.True(harness.Toggle.HasError);
        Assert.Equal(NetworkText, harness.Toggle.ErrorText);
        Assert.False(harness.Toggle.IsBusy);
    }

    [Fact]
    public async Task ToggleAsync_RateLimited_ShowsRateLimitText()
    {
        var harness = new Harness();
        harness.Favorites.Add = (_, _) => Task.FromException(
            ApiError(HttpStatusCode.TooManyRequests, "auth.rateLimit"));
        await harness.Toggle.InitializeAsync(BarberProfileId);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        Assert.Equal(TooManyRequestsText, harness.Toggle.ErrorText);
    }

    [Fact]
    public async Task ToggleAsync_UnexpectedFailure_ShowsGenericText()
    {
        var harness = new Harness();
        harness.Favorites.Add = (_, _) => Task.FromException(
            ApiError(HttpStatusCode.InternalServerError, "internal.database"));
        await harness.Toggle.InitializeAsync(BarberProfileId);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        Assert.Equal(UpdateFailedText, harness.Toggle.ErrorText);
    }

    [Fact]
    public async Task ToggleAsync_SelfProfileRefusal_HidesToggle()
    {
        var harness = new Harness();
        harness.Favorites.Add = (_, _) => Task.FromException(
            ApiError(HttpStatusCode.BadRequest, "user.addFavorite.self"));
        await harness.Toggle.InitializeAsync(BarberProfileId);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        Assert.False(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.HasError);
    }

    [Fact]
    public async Task ToggleAsync_Unauthorized_ClearsSessionAndHidesToggle()
    {
        var harness = new Harness();
        harness.Favorites.Add = (_, _) => Task.FromException(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));
        await harness.Toggle.InitializeAsync(BarberProfileId);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        Assert.False(harness.Session.IsAuthenticated);
        Assert.False(harness.Toggle.IsAuthenticated);
        Assert.False(harness.Toggle.IsAvailable);
    }

    [Fact]
    public async Task ToggleAsync_WhileBusy_IgnoresSecondTap()
    {
        var harness = new Harness();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Favorites.Add = (_, _) => gate.Task;
        await harness.Toggle.InitializeAsync(BarberProfileId);

        var first = harness.Toggle.ToggleCommand.ExecuteAsync(null);

        Assert.True(harness.Toggle.IsBusy);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        gate.TrySetResult();
        await first;

        Assert.Single(harness.Favorites.AddCalls);
        Assert.True(harness.Toggle.IsFavorite);
        Assert.False(harness.Toggle.IsBusy);
    }

    [Fact]
    public async Task ApplySignedOutState_ClearsHeartAndHidesToggle()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse([Favorite()]));
        await harness.Toggle.InitializeAsync(BarberProfileId);

        harness.Toggle.ApplySignedOutState();

        Assert.False(harness.Toggle.IsAuthenticated);
        Assert.False(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.False(harness.Toggle.HasError);
    }

    /// <summary>
    /// Строка избранного: кнопке достаточно идентификатора профиля.
    /// </summary>
    private static FavoriteBarberResponse Favorite() =>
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
            AddedAt);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Собранный переключатель: сессия, подменённые аккаунт и избранное.
    /// </summary>
    private sealed class Harness
    {
        public Harness(bool withTokens = true)
        {
            Store = new FakeTokenStore
            {
                Tokens = withTokens ? new StoredTokens("access-1", "refresh-1") : null,
            };
            Session = new TokenSession(Store);

            Toggle = new BarberFavoriteToggle(Favorites, Account, Session);
        }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FakeAccountApi Account { get; } = new();

        public FakeFavoritesApi Favorites { get; } = new();

        public BarberFavoriteToggle Toggle { get; }
    }

    /// <summary>
    /// Подменённый аккаунт: <c>/me</c> отдаёт клиента без профиля мастера.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public Func<Task<MeResponse>> Me { get; set; } = () => Task.FromResult(
            new MeResponse(UserId, "client@example.com", "Customer", null, true));

        public int Calls { get; private set; }

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default)
        {
            Calls++;

            return Me();
        }

        public Task<BarberSearch.Contracts.Users.Me.MyProfileResponse> GetMyProfileAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Переключатель не читает профиль аккаунта.");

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
            throw new NotSupportedException("Переключатель не правит профиль аккаунта.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Переключатель не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Переключатель не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Переключатель не подтверждает email.");
    }

    /// <summary>
    /// Подменённое избранное: список, добавление и удаление задаются тестом.
    /// </summary>
    private sealed class FakeFavoritesApi : IFavoritesApi
    {
        public Func<Task<MyFavoritesResponse>> List { get; set; } =
            () => Task.FromResult(new MyFavoritesResponse([]));

        public Func<Guid, Guid, Task> Add { get; set; } = (_, _) => Task.CompletedTask;

        public Func<Guid, Guid, Task> Remove { get; set; } = (_, _) => Task.CompletedTask;

        public int ListCalls { get; private set; }

        public List<(Guid UserId, Guid BarberProfileId)> AddCalls { get; } = [];

        public List<(Guid UserId, Guid BarberProfileId)> RemoveCalls { get; } = [];

        public Task<MyFavoritesResponse> GetFavoritesAsync(
            CancellationToken cancellationToken = default)
        {
            ListCalls++;

            return List();
        }

        public Task AddFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default)
        {
            AddCalls.Add((userId, barberProfileId));

            return Add(userId, barberProfileId);
        }

        public Task RemoveFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default)
        {
            RemoveCalls.Add((userId, barberProfileId));

            return Remove(userId, barberProfileId);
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
