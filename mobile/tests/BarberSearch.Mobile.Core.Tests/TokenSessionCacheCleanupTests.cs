using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Mobile.Core.Auth;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Связь завершения сессии с очисткой пользовательского локального кэша.
/// </summary>
/// <remarks>
/// Очиститель подменён: проверяется, что сессия зовёт его ровно при выходе, передаёт
/// неотменяемый токен и не позволяет его сбою отменить <see cref="TokenSession.SessionEnded"/>.
/// Ротация пары — тот же пользователь, поэтому кэш не трогается.
/// </remarks>
public sealed class TokenSessionCacheCleanupTests
{
    [Fact]
    public async Task ClearAsync_SignedIn_InvokesCleanerWithNonCancelableToken()
    {
        var store = new FakeTokenStore();
        var cleaner = new FakeCleaner();
        using var session = new TokenSession(store, cleaner);

        await session.ApplyAsync(Pair("access-1", "refresh-1"));
        await session.ClearAsync();

        Assert.Equal(1, cleaner.Calls);
        Assert.Equal(CancellationToken.None, cleaner.LastToken);
        Assert.Null(store.Tokens);
        Assert.False(session.IsAuthenticated);
    }

    [Fact]
    public async Task ClearAsync_CleanerThrows_StillRaisesSessionEnded()
    {
        var store = new FakeTokenStore();
        var cleaner = new FakeCleaner { Failure = new InvalidOperationException("db failed") };
        using var session = new TokenSession(store, cleaner);

        await session.ApplyAsync(Pair("access-1", "refresh-1"));

        var ended = 0;
        session.SessionEnded += (_, _) => ended++;

        var exception = await Record.ExceptionAsync(() => session.ClearAsync());

        Assert.Null(exception);
        Assert.Equal(1, cleaner.Calls);
        Assert.Equal(1, ended);
        Assert.Null(store.Tokens);
        Assert.False(session.IsAuthenticated);
    }

    [Fact]
    public async Task ClearAsync_CleanerCanceled_StillRaisesSessionEnded()
    {
        var store = new FakeTokenStore();
        var cleaner = new FakeCleaner { Failure = new OperationCanceledException("cleanup") };
        using var session = new TokenSession(store, cleaner);

        await session.ApplyAsync(Pair("access-1", "refresh-1"));

        var ended = 0;
        session.SessionEnded += (_, _) => ended++;

        var exception = await Record.ExceptionAsync(() => session.ClearAsync());

        Assert.Null(exception);
        Assert.Equal(1, ended);
        Assert.Null(store.Tokens);
        Assert.False(session.IsAuthenticated);
    }

    [Fact]
    public async Task ApplyAsync_RotatedPair_DoesNotInvokeCleaner()
    {
        var cleaner = new FakeCleaner();
        using var session = new TokenSession(new FakeTokenStore(), cleaner);

        await session.ApplyAsync(Pair("access-1", "refresh-1"));
        await session.ApplyAsync(Pair("access-2", "refresh-2"));

        Assert.Equal(0, cleaner.Calls);
    }

    private static TokenResponse Pair(string access, string refresh) =>
        new(access, "Bearer", 900, refresh, 900);

    private sealed class FakeTokenStore : ITokenStore
    {
        public StoredTokens? Tokens { get; private set; }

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

    private sealed class FakeCleaner : ISessionDataCleaner
    {
        public int Calls { get; private set; }

        public CancellationToken LastToken { get; private set; }

        public Exception? Failure { get; set; }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            LastToken = cancellationToken;

            return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
        }
    }
}
