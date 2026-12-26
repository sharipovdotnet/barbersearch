using System.Net;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.Auth.Register;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Auth;
using BarberSearch.Mobile.Core.Auth;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Coordinator-level regressions for refresh single-flight, forced exchanges and conditional cleanup.
/// </summary>
/// <remarks>
/// Handler-level cross-client race coverage lives in
/// <see cref="TokenRefreshSingleFlightTests"/>; these tests drive
/// <see cref="TokenRefreshCoordinator"/> directly and pin the mode (a) classifications and the mode (b)
/// "always perform an own exchange" contract.
/// </remarks>
public sealed class TokenRefreshCoordinatorTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task RefreshIfStaleAsync_PairAlreadyRotated_ReturnsRefreshedWithoutExchange()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        await session.EnsureLoadedAsync();
        var used = session.Snapshot();

        await session.ApplyAsync(Tokens("access-2", "refresh-2"));

        var authApi = new FakeAuthApi();
        var coordinator = new TokenRefreshCoordinator(authApi, session);

        var outcome = await coordinator.RefreshIfStaleAsync(used).WaitAsync(TestTimeout);

        Assert.Equal(TokenRefreshOutcome.Refreshed, outcome);
        Assert.Equal(0, authApi.RefreshCalls);
        Assert.Equal("access-2", session.AccessToken);
        Assert.Equal("refresh-2", store.Tokens!.RefreshToken);
    }

    [Fact]
    public async Task RefreshIfStaleAsync_SessionChangedGeneration_ReturnsSessionChangedWithoutExchange()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        await session.EnsureLoadedAsync();
        var used = session.Snapshot();

        await session.ClearAsync();
        await session.ApplyAsync(Tokens("access-new", "refresh-new"));

        var authApi = new FakeAuthApi();
        var coordinator = new TokenRefreshCoordinator(authApi, session);

        var outcome = await coordinator.RefreshIfStaleAsync(used).WaitAsync(TestTimeout);

        Assert.Equal(TokenRefreshOutcome.SessionChanged, outcome);
        Assert.Equal(0, authApi.RefreshCalls);
        Assert.Equal("access-new", session.AccessToken);
    }

    [Fact]
    public async Task RefreshIfStaleAsync_NoRefreshToken_ReturnsNoSession()
    {
        var store = new FakeTokenStore();
        using var session = new TokenSession(store);
        await session.EnsureLoadedAsync();
        var used = session.Snapshot();

        var authApi = new FakeAuthApi();
        var coordinator = new TokenRefreshCoordinator(authApi, session);

        var outcome = await coordinator.RefreshIfStaleAsync(used).WaitAsync(TestTimeout);

        Assert.Equal(TokenRefreshOutcome.NoSession, outcome);
        Assert.Equal(0, authApi.RefreshCalls);
    }

    [Fact]
    public async Task RefreshAsync_WhenAnotherExchangeInFlight_WaitsAndPerformsOwnExchange()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        await session.EnsureLoadedAsync();
        var used = session.Snapshot();

        var firstExchangeEntered = Gate();
        var releaseFirstExchange = Gate();
        var refreshAttempt = 0;

        var authApi = new FakeAuthApi
        {
            Refresh = async (_, _) =>
            {
                if (Interlocked.Increment(ref refreshAttempt) == 1)
                {
                    firstExchangeEntered.TrySetResult(true);
                    await releaseFirstExchange.Task;
                    return Tokens("access-2", "refresh-2");
                }

                return Tokens("access-3", "refresh-3");
            },
        };

        var coordinator = new TokenRefreshCoordinator(authApi, session);

        try
        {
            var firstTask = coordinator.RefreshIfStaleAsync(used);
            await firstExchangeEntered.Task.WaitAsync(TestTimeout);

            var forcedTask = coordinator.RefreshAsync();

            // RefreshAsync has already reached its wait point synchronously; it must be waiting
            // for the foreign exchange instead of starting a parallel /auth/refresh.
            Assert.False(forcedTask.IsCompleted);
            Assert.Equal(1, authApi.RefreshCalls);
            Assert.Equal(1, authApi.MaxConcurrentCalls);

            releaseFirstExchange.TrySetResult(true);

            var firstOutcome = await firstTask.WaitAsync(TestTimeout);
            var forcedOutcome = await forcedTask.WaitAsync(TestTimeout);

            Assert.Equal(TokenRefreshOutcome.Refreshed, firstOutcome);
            Assert.Equal(TokenRefreshOutcome.Refreshed, forcedOutcome);
            Assert.Equal(2, authApi.RefreshCalls);
            Assert.Equal(1, authApi.MaxConcurrentCalls);
            Assert.Collection(
                authApi.PresentedRefreshTokens,
                refreshToken => Assert.Equal("refresh-1", refreshToken),
                refreshToken => Assert.Equal("refresh-2", refreshToken));
            Assert.Equal("access-3", session.AccessToken);
            Assert.Equal("refresh-3", session.RefreshToken);
            Assert.Equal("access-3", store.Tokens!.AccessToken);
            Assert.Equal("refresh-3", store.Tokens.RefreshToken);
        }
        finally
        {
            releaseFirstExchange.TrySetResult(true);
            firstExchangeEntered.TrySetResult(true);
        }
    }

    [Fact]
    public async Task RefreshAsync_WithNoRefreshToken_ReturnsNoSession()
    {
        var store = new FakeTokenStore();
        using var session = new TokenSession(store);
        var authApi = new FakeAuthApi();
        var coordinator = new TokenRefreshCoordinator(authApi, session);

        var outcome = await coordinator.RefreshAsync().WaitAsync(TestTimeout);

        Assert.Equal(TokenRefreshOutcome.NoSession, outcome);
        Assert.Equal(0, authApi.RefreshCalls);
    }

    [Fact]
    public async Task RefreshAsync_AfterLogout_ReturnsNoSession()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        await session.EnsureLoadedAsync();

        await session.ClearAsync();

        var authApi = new FakeAuthApi();
        var coordinator = new TokenRefreshCoordinator(authApi, session);

        var outcome = await coordinator.RefreshAsync().WaitAsync(TestTimeout);

        Assert.Equal(TokenRefreshOutcome.NoSession, outcome);
        Assert.Equal(0, authApi.RefreshCalls);
    }

    [Fact]
    public async Task RefreshAsync_RefreshUnauthorized_ReturnsUnauthorizedAndClearsSession()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var sessionStarted = 0;
        var sessionEnded = 0;
        session.SessionStarted += (_, _) => Interlocked.Increment(ref sessionStarted);
        session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);
        var generationBefore = session.SessionGeneration;

        var authApi = new FakeAuthApi
        {
            Refresh = (_, _) => Task.FromException<TokenResponse>(Unauthorized("auth.refresh.reused")),
        };

        var coordinator = new TokenRefreshCoordinator(authApi, session);

        var outcome = await coordinator.RefreshAsync().WaitAsync(TestTimeout);

        Assert.Equal(TokenRefreshOutcome.Unauthorized, outcome);
        Assert.Equal(1, authApi.RefreshCalls);
        Assert.Equal(CancellationToken.None, authApi.LastRefreshCancellationToken);
        Assert.False(session.IsAuthenticated);
        Assert.Null(session.AccessToken);
        Assert.Null(session.RefreshToken);
        Assert.Null(store.Tokens);
        Assert.Equal(1, store.ClearCalls);
        Assert.False(store.LastClearCancellationToken.CanBeCanceled);
        Assert.Equal(1, Volatile.Read(ref sessionEnded));
        Assert.Equal(0, Volatile.Read(ref sessionStarted));
        Assert.Equal(generationBefore + 1, session.SessionGeneration);
    }

    [Fact]
    public async Task RefreshAsync_RefreshUnauthorizedAfterSessionChanged_ReturnsSessionChangedAndKeepsNewSession()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var sessionStarted = 0;
        var sessionEnded = 0;
        session.SessionStarted += (_, _) => Interlocked.Increment(ref sessionStarted);
        session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);
        var generationBefore = session.SessionGeneration;

        var exchangeEntered = Gate();
        var releaseExchange = Gate();

        var authApi = new FakeAuthApi
        {
            Refresh = async (_, _) =>
            {
                exchangeEntered.TrySetResult(true);
                await releaseExchange.Task;
                throw Unauthorized("auth.refresh.reused");
            },
        };

        var coordinator = new TokenRefreshCoordinator(authApi, session);

        try
        {
            var outcomeTask = coordinator.RefreshAsync();
            await exchangeEntered.Task.WaitAsync(TestTimeout);

            await session.ClearAsync();
            await session.ApplyAsync(Tokens("access-new", "refresh-new"));
            var switchedSnapshot = session.Snapshot();

            releaseExchange.TrySetResult(true);

            var outcome = await outcomeTask.WaitAsync(TestTimeout);

            Assert.Equal(TokenRefreshOutcome.SessionChanged, outcome);
            Assert.Equal(1, authApi.RefreshCalls);
            Assert.True(session.IsAuthenticated);
            Assert.Equal("access-new", session.AccessToken);
            Assert.Equal("refresh-new", session.RefreshToken);
            Assert.Equal("access-new", store.Tokens!.AccessToken);
            Assert.Equal("refresh-new", store.Tokens.RefreshToken);
            Assert.Equal(switchedSnapshot, session.Snapshot());
            Assert.Equal(1, store.ClearCalls);
            Assert.Equal(1, Volatile.Read(ref sessionEnded));
            Assert.Equal(1, Volatile.Read(ref sessionStarted));
            Assert.Equal(generationBefore + 2, session.SessionGeneration);
        }
        finally
        {
            releaseExchange.TrySetResult(true);
            exchangeEntered.TrySetResult(true);
        }
    }

    private static TaskCompletionSource<bool> Gate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static TokenResponse Tokens(string accessToken, string refreshToken) =>
        new(accessToken, "Bearer", 900, refreshToken, 1209600);

    private static BarberSearchApiException Unauthorized(string errorCode) =>
        new(
            HttpStatusCode.Unauthorized,
            "Unauthorized.",
            [errorCode],
            new Dictionary<string, string[]>());

    /// <summary>
    /// In-memory token store that records calls and the cancellation tokens they received.
    /// </summary>
    private sealed class FakeTokenStore : ITokenStore
    {
        private readonly object _sync = new();
        private StoredTokens? _tokens;
        private int _saveCalls;
        private int _clearCalls;
        private CancellationToken _lastSaveCancellationToken;
        private CancellationToken _lastClearCancellationToken;

        public StoredTokens? Tokens
        {
            get
            {
                lock (_sync)
                {
                    return _tokens;
                }
            }

            set
            {
                lock (_sync)
                {
                    _tokens = value;
                }
            }
        }

        public int SaveCalls => Volatile.Read(ref _saveCalls);

        public int ClearCalls => Volatile.Read(ref _clearCalls);

        public CancellationToken LastSaveCancellationToken
        {
            get
            {
                lock (_sync)
                {
                    return _lastSaveCancellationToken;
                }
            }
        }

        public CancellationToken LastClearCancellationToken
        {
            get
            {
                lock (_sync)
                {
                    return _lastClearCancellationToken;
                }
            }
        }

        public Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Tokens);

        public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                _tokens = tokens;
                _saveCalls++;
                _lastSaveCancellationToken = cancellationToken;
            }

            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                _tokens = null;
                _clearCalls++;
                _lastClearCancellationToken = cancellationToken;
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Fake auth client: counts refresh exchanges, records their inputs and tracks concurrency.
    /// </summary>
    private sealed class FakeAuthApi : IAuthApi
    {
        private readonly object _sync = new();
        private readonly List<string> _presentedRefreshTokens = [];
        private int _refreshCalls;
        private int _concurrentCalls;
        private int _maxConcurrentCalls;
        private CancellationToken _lastRefreshCancellationToken;

        public Func<string, CancellationToken, Task<TokenResponse>> Refresh { get; set; } =
            (_, _) => Task.FromResult(Tokens("access-2", "refresh-2"));

        public int RefreshCalls => Volatile.Read(ref _refreshCalls);

        public int MaxConcurrentCalls => Volatile.Read(ref _maxConcurrentCalls);

        public CancellationToken LastRefreshCancellationToken
        {
            get
            {
                lock (_sync)
                {
                    return _lastRefreshCancellationToken;
                }
            }
        }

        public IReadOnlyList<string> PresentedRefreshTokens
        {
            get
            {
                lock (_sync)
                {
                    return [.. _presentedRefreshTokens];
                }
            }
        }

        public async Task<TokenResponse> RefreshAsync(
            string refreshToken,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _refreshCalls);

            lock (_sync)
            {
                _presentedRefreshTokens.Add(refreshToken);
                _lastRefreshCancellationToken = cancellationToken;
            }

            var concurrent = Interlocked.Increment(ref _concurrentCalls);
            UpdateMaxConcurrentCalls(concurrent);

            try
            {
                return await Refresh(refreshToken, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _concurrentCalls);
            }
        }

        public Task<Guid> RegisterAsync(
            RegisterRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The handler must not register.");

        public Task RequestPasswordResetAsync(
            string email,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The handler must not request a password reset.");

        public Task<TokenResponse> LoginAsync(
            string email,
            string password,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The handler must not log in.");

        public Task LogoutAsync(string? refreshToken, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The handler must not log out.");

        private void UpdateMaxConcurrentCalls(int concurrent)
        {
            var observed = Volatile.Read(ref _maxConcurrentCalls);

            while (concurrent > observed)
            {
                var previous = Interlocked.CompareExchange(ref _maxConcurrentCalls, concurrent, observed);

                if (previous == observed)
                {
                    return;
                }

                observed = previous;
            }
        }
    }
}
