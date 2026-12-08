using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Mobile.Core.Auth;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки поколения идентичности сессии: оно двигается только на переходах «пара появилась»
/// и «пара исчезла».
/// </summary>
/// <remarks>
/// Хранилище подменено: правило поколения проверяется на настоящей <see cref="TokenSession"/>,
/// а не на копии её поведения. Счётчик живёт в памяти, поэтому каждому тесту достаётся своя
/// сессия с поколением 0.
/// </remarks>
public sealed class TokenSessionTests
{
    [Fact]
    public async Task ApplyAsync_FirstSignIn_BumpsSessionGeneration()
    {
        using var session = new TokenSession(new FakeTokenStore());

        Assert.Equal(0, session.SessionGeneration);

        await session.ApplyAsync(new TokenResponse("access-1", "Bearer", 900, "refresh-1", 900));

        Assert.Equal(1, session.SessionGeneration);
    }

    [Fact]
    public async Task ApplyAsync_RotatedPair_KeepsSessionGeneration()
    {
        using var session = new TokenSession(new FakeTokenStore());

        await session.ApplyAsync(new TokenResponse("access-1", "Bearer", 900, "refresh-1", 900));

        var generation = session.SessionGeneration;

        await session.ApplyAsync(new TokenResponse("access-2", "Bearer", 900, "refresh-2", 900));

        Assert.Equal(generation, session.SessionGeneration);
        Assert.Equal(1, session.SessionGeneration);
    }

    [Fact]
    public async Task ClearAsync_SignedIn_BumpsSessionGeneration()
    {
        using var session = new TokenSession(new FakeTokenStore());

        await session.ApplyAsync(new TokenResponse("access-1", "Bearer", 900, "refresh-1", 900));

        var generation = session.SessionGeneration;

        await session.ClearAsync();

        Assert.Equal(generation + 1, session.SessionGeneration);
    }

    [Fact]
    public async Task ClearAsync_AlreadySignedOut_KeepsSessionGeneration()
    {
        using var session = new TokenSession(new FakeTokenStore());

        await session.ClearAsync();

        var generation = session.SessionGeneration;

        await session.ClearAsync();

        Assert.Equal(generation, session.SessionGeneration);
        Assert.Equal(0, session.SessionGeneration);
    }

    [Fact]
    public async Task AdoptAsync_FirstAdoption_BumpsSessionGeneration()
    {
        using var session = new TokenSession(new FakeTokenStore());

        Assert.Equal(0, session.SessionGeneration);

        await session.AdoptAsync(new StoredTokens("access-1", "refresh-1"));

        Assert.Equal(1, session.SessionGeneration);
    }

    [Fact]
    public async Task AdoptAsync_WhenAuthenticated_Keeps()
    {
        using var session = new TokenSession(new FakeTokenStore());

        await session.ApplyAsync(new TokenResponse("access-1", "Bearer", 900, "refresh-1", 900));

        var generation = session.SessionGeneration;

        await session.AdoptAsync(new StoredTokens("access-2", "refresh-2"));

        Assert.Equal(generation, session.SessionGeneration);
    }

    /// <summary>
    /// Хранилище пары в памяти: тестам поколения содержимое после записи не важно.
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
