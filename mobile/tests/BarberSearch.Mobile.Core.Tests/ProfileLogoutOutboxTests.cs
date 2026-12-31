using System.Net;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Auth.Register;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Auth;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Push;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Предупреждение о неотправленной очереди и выход из аккаунта на вкладке «Профиль».
/// </summary>
/// <remarks>
/// <para>
/// Диалог и его «Отмена» живут на странице: <c>DisplayAlertAsync</c> — платформенный вызов,
/// и Core про MAUI не знает. Здесь проверяется то, что от этой логики есть во ViewModel:
/// счётчик неотправленного читается по требованию, сам по себе вид очереди не запускает
/// выход, явный выход чистит только своего владельца и делает это до очистки сессии, а
/// сбой очистки или <c>401</c> не мешают остальному.
/// </para>
/// <para>
/// Очередь проверяется то на подменённом <see cref="IOutbox"/>, то на настоящем
/// <see cref="OutboxService"/> над хранилищем в памяти — чтобы «чистится только владелец»
/// доказывалось поведением очереди, а не счётчиком вызовов фальшивого порта.
/// </para>
/// </remarks>
public sealed class ProfileLogoutOutboxTests
{
    private static readonly Guid OwnerId = Guid.Parse("9eb10000-0000-4000-8000-000000000001");
    private static readonly Guid OtherOwnerId = Guid.Parse("9eb10000-0000-4000-8000-000000000002");
    private static readonly Guid BarberId = Guid.Parse("9eb10000-0000-4000-8000-0000000000b1");

    [Fact]
    public async Task RefreshUnsentAsync_UnsentOperations_UpdatesCountAndFlag()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var outbox = new FakeOutbox { UnsentCount = 3 };
        var viewModel = CreateViewModel(session, outbox);
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        await viewModel.RefreshUnsentAsync();

        Assert.Equal(3, viewModel.UnsentCount);
        Assert.True(viewModel.HasUnsentChanges);
        Assert.Equal(1, outbox.CountCalls);
        Assert.Contains(nameof(ProfileViewModel.UnsentCount), changed);
        Assert.Contains(nameof(ProfileViewModel.HasUnsentChanges), changed);

        outbox.UnsentCount = 0;

        await viewModel.RefreshUnsentAsync();

        Assert.Equal(0, viewModel.UnsentCount);
        Assert.False(viewModel.HasUnsentChanges);
        Assert.Equal(2, outbox.CountCalls);
    }

    [Fact]
    public async Task RefreshUnsentAsync_UnsentChanges_DoesNotStartLogout()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var authApi = new FakeAuthApi();
        var outbox = new FakeOutbox { UnsentCount = 2 };
        var viewModel = CreateViewModel(session, outbox, authApi);
        await session.EnsureLoadedAsync();

        await viewModel.RefreshUnsentAsync();

        // «Отмена» в диалоге — это ветка, где страница не вызывает команду выхода. Значит,
        // сам подсчёт предупреждения не имеет права гасить сессию или чистить очередь.
        Assert.True(viewModel.HasUnsentChanges);
        Assert.True(session.IsAuthenticated);
        Assert.Equal(0, authApi.LogoutCalls);
        Assert.Equal(0, outbox.ClearCalls);
    }

    [Fact]
    public async Task LogoutAsync_UnsentRows_ClearsOnlyCurrentOwnerBeforeSessionClear()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var outboxStore = new InMemoryOutboxStore();
        var owner = new SessionRecordingOwnerProvider(session, OwnerId);
        var outbox = new OutboxService(
            outboxStore,
            owner,
            new OutboxEvents(),
            new RecordingSync(),
            TimeProvider.System);
        var now = DateTimeOffset.UtcNow;

        await outboxStore.EnqueueAsync(
            OwnerId,
            OutboxOperations.SetFavorite(BarberId, true) with { IdempotencyKey = "owner-key" },
            now);
        await outboxStore.EnqueueAsync(
            OtherOwnerId,
            OutboxOperations.SetFavorite(BarberId, true) with { IdempotencyKey = "other-key" },
            now);

        var viewModel = CreateViewModel(session, outbox);
        await session.EnsureLoadedAsync();

        await viewModel.LogoutCommand.ExecuteAsync(null);

        Assert.False(session.IsAuthenticated);
        Assert.Null(store.Tokens);
        Assert.Equal(0, await outboxStore.CountUnsentAsync(OwnerId));
        Assert.Equal(1, await outboxStore.CountUnsentAsync(OtherOwnerId));

        // Владелец определяется, пока сессия ещё жива: очистка идёт до ClearAsync, иначе
        // после выхода чистить было бы уже нечего — владельца нет.
        Assert.Equal(1, owner.Calls);
        Assert.True(owner.SessionWasAuthenticated);
    }

    [Fact]
    public async Task LogoutAsync_ClearFails_StillClearsSession()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var authApi = new FakeAuthApi();
        var outbox = new FakeOutbox { UnsentCount = 1, ClearThrows = true };
        var viewModel = CreateViewModel(session, outbox, authApi);
        await session.EnsureLoadedAsync();

        await viewModel.LogoutCommand.ExecuteAsync(null);

        Assert.Equal(1, outbox.ClearCalls);
        Assert.False(session.IsAuthenticated);
        Assert.Null(store.Tokens);
        Assert.Equal("refresh-1", authApi.LastLogoutRefreshToken);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(0, viewModel.UnsentCount);
    }

    [Fact]
    public async Task InitializeAsync_UnauthorizedProfile_DoesNotClearOutbox()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var outbox = new FakeOutbox { UnsentCount = 2 };
        var accountApi = new FakeAccountApi
        {
            Profile = () => Task.FromException<MyProfileResponse>(
                new BarberSearchApiException(
                    HttpStatusCode.Unauthorized,
                    "Request failed.",
                    ["auth.invalidToken"],
                    new Dictionary<string, string[]>())),
        };
        var viewModel = CreateViewModel(session, outbox, accountApi: accountApi);

        await viewModel.InitializeAsync();

        // 401 гасит сессию, но не является явным выходом: очередь остаётся на диске и
        // возобновится после входа тем же владельцем.
        Assert.False(session.IsAuthenticated);
        Assert.Equal(0, outbox.ClearCalls);

        viewModel.ApplySessionEndedState(isExpired: true);

        Assert.Equal(0, outbox.ClearCalls);
        Assert.Equal(0, viewModel.UnsentCount);
    }

    [Fact]
    public async Task LogoutAsync_WithoutOutbox_KeepsPreviousBehavior()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var authApi = new FakeAuthApi();
        var viewModel = CreateViewModel(session, outbox: null, authApi: authApi);
        await session.EnsureLoadedAsync();

        await viewModel.RefreshUnsentAsync();

        Assert.Equal(0, viewModel.UnsentCount);
        Assert.False(viewModel.HasUnsentChanges);

        await viewModel.LogoutCommand.ExecuteAsync(null);

        Assert.False(session.IsAuthenticated);
        Assert.Null(store.Tokens);
        Assert.Equal("refresh-1", authApi.LastLogoutRefreshToken);
        Assert.Equal(0, viewModel.UnsentCount);
    }

    private static ProfileViewModel CreateViewModel(
        TokenSession session,
        IOutbox? outbox = null,
        FakeAuthApi? authApi = null,
        FakeAccountApi? accountApi = null) =>
        new(
            authApi ?? new FakeAuthApi(),
            accountApi ?? new FakeAccountApi(),
            session,
            new FakePushRegistrar(),
            outbox: outbox);

    /// <summary>
    /// Подменённая очередь: отдаёт заданное число неотправленного и умеет падать на очистке.
    /// </summary>
    private sealed class FakeOutbox : IOutbox
    {
        public int UnsentCount { get; set; }

        public bool ClearThrows { get; init; }

        public int CountCalls { get; private set; }

        public int ClearCalls { get; private set; }

        public Task<OutboxEnqueueResult> EnqueueAsync(
            OutboxEnqueueRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест выхода не ставит операции.");

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест выхода не читает операции.");

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            OutboxOperationKind kind,
            string? entityKey = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест выхода не читает операции.");

        public Task<bool> RetryAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест выхода не повторяет операции.");

        public Task<bool> DeleteAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест выхода не удаляет операции.");

        public Task<int> CountUnsentAsync(CancellationToken cancellationToken = default)
        {
            CountCalls++;

            return Task.FromResult(UnsentCount);
        }

        public Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default)
        {
            ClearCalls++;

            if (ClearThrows)
            {
                throw new InvalidOperationException("Сбой хранилища очереди.");
            }

            return Task.FromResult(0);
        }
    }

    /// <summary>
    /// Владелец очереди, который запоминает, была ли сессия ещё жива в момент определения.
    /// </summary>
    private sealed class SessionRecordingOwnerProvider(TokenSession session, Guid owner)
        : IOutboxOwnerProvider
    {
        public int Calls { get; private set; }

        public bool SessionWasAuthenticated { get; private set; }

        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            SessionWasAuthenticated = session.IsAuthenticated;

            return Task.FromResult<Guid?>(owner);
        }
    }

    /// <summary>
    /// Движок синхронизации, который тесту выхода ничего не отправляет.
    /// </summary>
    private sealed class RecordingSync : IOutboxSync
    {
        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));

        public void RequestSync(OutboxSyncTrigger trigger)
        {
        }
    }

    /// <summary>
    /// Подменённый клиент входа: тесту нужен только отзыв пары при выходе.
    /// </summary>
    private sealed class FakeAuthApi : IAuthApi
    {
        public int LogoutCalls { get; private set; }

        public string? LastLogoutRefreshToken { get; private set; }

        public Task<Guid> RegisterAsync(
            RegisterRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Вкладка «Профиль» не регистрирует.");

        public Task RequestPasswordResetAsync(
            string email,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Вкладка «Профиль» не просит ссылку сброса.");

        public Task<TokenResponse> LoginAsync(
            string email,
            string password,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест выхода не входит по паролю.");

        public Task<TokenResponse> RefreshAsync(
            string refreshToken,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест выхода не продлевает пару.");

        public Task LogoutAsync(string? refreshToken, CancellationToken cancellationToken = default)
        {
            LogoutCalls++;
            LastLogoutRefreshToken = refreshToken;

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Подменённый клиент аккаунта: профиль отвечает заданным делегатом.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public Func<Task<MyProfileResponse>> Profile { get; set; } =
            () => Task.FromException<MyProfileResponse>(
                new NotSupportedException("Тест выхода не читает профиль."));

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест выхода не читает claims.");

        public Task<MyProfileResponse> GetMyProfileAsync(CancellationToken cancellationToken = default) =>
            Profile();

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
            throw new NotSupportedException("Тест выхода не сохраняет профиль.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест выхода не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест выхода не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест выхода не подтверждает email.");
    }

    /// <summary>
    /// Подменённый регистратор push: выходу достаточно, что снятие устройства не падает.
    /// </summary>
    private sealed class FakePushRegistrar : IPushRegistrar
    {
        public bool IsConfigured => false;

        public bool IsUserEnabled => true;

        public Task<PushTokenResult> EnsureRegisteredAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(PushTokenResult.Disabled);

        public Task UnregisterAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task HandleTokenChangedAsync(string token, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<PushTokenResult> SetEnabledAsync(
            bool enabled,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(PushTokenResult.Disabled);

        public void OpenSettings()
        {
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
