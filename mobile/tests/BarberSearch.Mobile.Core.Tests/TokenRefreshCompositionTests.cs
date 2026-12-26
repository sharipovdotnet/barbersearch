using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.Auth.Register;
using BarberSearch.Mobile.Core.Api.Auth;
using BarberSearch.Mobile.Core.Auth;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// DI composition checks for token refresh: two typed clients resolved from a real
/// <see cref="ServiceProvider"/> share one refresh exchange, while each client keeps its own handler.
/// </summary>
/// <remarks>
/// <para>
/// The coordinator is never constructed manually here. The clients come from
/// <see cref="TokenRefreshServiceCollectionExtensions.AddAuthenticatedHttpClient{TClient, TImplementation}(IServiceCollection, Action{HttpClient})"/>
/// and the coordinator/handler from
/// <see cref="TokenRefreshServiceCollectionExtensions.AddTokenRefresh(IServiceCollection)"/>, which is
/// the same composition the application uses.
/// </para>
/// <para>
/// The race is driven by <see cref="TaskCompletionSource{TResult}"/> gates only: the terminal handler
/// holds both initial <c>401</c> responses until both requests were sent, and the fake refresh stays
/// blocked until the test has observed both <c>401</c>s. No <c>Task.Delay</c> is involved.
/// </para>
/// </remarks>
public sealed class TokenRefreshCompositionTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    private static readonly Uri BaseAddress = new("http://localhost:5243/");

    [Fact]
    public async Task Composition_TwoTypedClientsConcurrentUnauthorized_SingleRefreshAndBothRetry()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        var probe = new CompositionProbe();
        var terminalA = new RecordingTerminalHandler(probe);
        var terminalB = new RecordingTerminalHandler(probe);
        var authApi = new FakeAuthApi
        {
            Refresh = async _ =>
            {
                probe.RefreshEntered.TrySetResult(true);
                await probe.ReleaseRefresh.Task.ConfigureAwait(false);
                return Tokens("access-2", "refresh-2");
            },
        };

        var services = CreateServices(
            store,
            authApi,
            builder => builder.ConfigurePrimaryHttpMessageHandler(() => terminalA),
            builder => builder.ConfigurePrimaryHttpMessageHandler(() => terminalB));

        using var provider = services.BuildServiceProvider();
        var session = provider.GetRequiredService<TokenSession>();
        await session.EnsureLoadedAsync();

        var sessionStarted = 0;
        var sessionEnded = 0;
        session.SessionStarted += (_, _) => Interlocked.Increment(ref sessionStarted);
        session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);
        var generationBefore = session.SessionGeneration;

        var clientA = provider.GetRequiredService<ICompositionTestClientA>();
        var clientB = provider.GetRequiredService<ICompositionTestClientB>();

        var requestA = clientA.HttpClient.GetAsync("api/test-a");
        var requestB = clientB.HttpClient.GetAsync("api/test-b");
        HttpResponseMessage[]? responses = null;

        try
        {
            await probe.BothInitialRequestsSent.Task.WaitAsync(TestTimeout);
            await probe.BothInitialUnauthorizedReturned.Task.WaitAsync(TestTimeout);
            await probe.RefreshEntered.Task.WaitAsync(TestTimeout);

            // Both clients have already received their 401 and the fake exchange is in flight.
            Assert.False(probe.ReleaseRefresh.Task.IsCompleted);
            probe.ReleaseRefresh.TrySetResult(true);

            responses = await Task.WhenAll(requestA, requestB).WaitAsync(TestTimeout);

            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));

            Assert.Equal(1, authApi.RefreshCalls);
            Assert.Collection(
                authApi.PresentedRefreshTokens,
                refreshToken => Assert.Equal("refresh-1", refreshToken));

            AssertClientRetriedWith(terminalA.Requests);
            AssertClientRetriedWith(terminalB.Requests);

            Assert.Equal("access-2", session.AccessToken);
            Assert.Equal("refresh-2", session.RefreshToken);
            Assert.Equal("access-2", store.Tokens!.AccessToken);
            Assert.Equal("refresh-2", store.Tokens.RefreshToken);

            Assert.Equal(generationBefore, session.SessionGeneration);
            Assert.Equal(0, Volatile.Read(ref sessionStarted));
            Assert.Equal(0, Volatile.Read(ref sessionEnded));
        }
        finally
        {
            probe.BothInitialRequestsSent.TrySetResult(true);
            probe.ReleaseRefresh.TrySetResult(true);

            if (responses is null)
            {
                try
                {
                    responses = await Task.WhenAll(requestA, requestB).WaitAsync(TestTimeout);
                }
                catch (Exception)
                {
                    // The test already failed; this only lets the blocked handlers finish.
                }
            }

            if (responses is not null)
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }
        }
    }

    [Fact]
    public void Composition_TokenRefreshLifetimes_SingletonCoordinatorAndTransientHandler()
    {
        var services = CreateServices(new FakeTokenStore(), new FakeAuthApi());

        Assert.Contains(
            services,
            descriptor => descriptor.ServiceType == typeof(TokenRefreshCoordinator)
                && descriptor.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(
            services,
            descriptor => descriptor.ServiceType == typeof(AuthenticatedHttpHandler)
                && descriptor.Lifetime == ServiceLifetime.Transient);

        using var provider = services.BuildServiceProvider();

        var firstCoordinator = provider.GetRequiredService<TokenRefreshCoordinator>();
        var secondCoordinator = provider.GetRequiredService<TokenRefreshCoordinator>();
        Assert.Same(firstCoordinator, secondCoordinator);

        var firstHandler = provider.GetRequiredService<AuthenticatedHttpHandler>();
        var secondHandler = provider.GetRequiredService<AuthenticatedHttpHandler>();
        Assert.NotSame(firstHandler, secondHandler);
    }

    [Fact]
    public void Composition_TwoTypedClients_EachChainHasOwnAuthenticatedHandler()
    {
        var probe = new CompositionProbe();
        var terminalA = new RecordingTerminalHandler(probe);
        var terminalB = new RecordingTerminalHandler(probe);
        var services = CreateServices(
            new FakeTokenStore(),
            new FakeAuthApi(),
            builder => builder.ConfigurePrimaryHttpMessageHandler(() => terminalA),
            builder => builder.ConfigurePrimaryHttpMessageHandler(() => terminalB));

        using var provider = services.BuildServiceProvider();

        var clientA = provider.GetRequiredService<ICompositionTestClientA>();
        var clientB = provider.GetRequiredService<ICompositionTestClientB>();

        var handlerA = Assert.Single(FindAuthenticatedHandlers(clientA.HttpClient));
        var handlerB = Assert.Single(FindAuthenticatedHandlers(clientB.HttpClient));

        Assert.NotSame(handlerA, handlerB);
    }

    [Fact]
    public void Composition_PlainAuthApiClient_HandlerChainHasNoAuthenticatedHandler()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITokenStore>(
            new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") });
        services.AddSingleton<TokenSession>();
        services.AddTokenRefresh();
        services.AddHttpClient<IAuthApi, AuthApi>(ConfigureTestClient);

        using var provider = services.BuildServiceProvider();

        var authApi = Assert.IsType<AuthApi>(provider.GetRequiredService<IAuthApi>());
        var httpClient = GetPrivateField<HttpClient>(authApi, "_httpClient");

        Assert.Empty(FindAuthenticatedHandlers(httpClient));
    }

    [Fact]
    public void MauiProgram_AuthApiAndBearerClientRegistrations_UseSharedComposition()
    {
        var source = File.ReadAllText(LocateMauiProgram());

        Assert.Equal(1, Regex.Count(source, @"\bAddTokenRefresh\s*\(\s*\)"));

        var authApiRegistration = Assert.Single(
            Regex.Matches(source, @"AddHttpClient<IAuthApi,\s*AuthApi>").Cast<Match>());
        var statementEnd = source.IndexOf(';', authApiRegistration.Index);
        Assert.True(
            statementEnd > authApiRegistration.Index,
            "The IAuthApi registration must be a complete statement.");

        var authApiStatement = source[authApiRegistration.Index..statementEnd];
        Assert.DoesNotContain(
            "AddHttpMessageHandler<AuthenticatedHttpHandler>",
            authApiStatement,
            StringComparison.Ordinal);

        // No client may attach the handler manually: bearer clients must use the shared extension,
        // and IAuthApi must stay on a plain HttpClient.
        Assert.DoesNotContain(
            "AddHttpMessageHandler<AuthenticatedHttpHandler>",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "AddAuthenticatedHttpClient<IAuthApi",
            source,
            StringComparison.Ordinal);

        Assert.Matches(@"AddAuthenticatedHttpClient<IAccountApi,\s*AccountApi>", source);
        Assert.True(
            Regex.Count(source, @"AddAuthenticatedHttpClient<") > 1,
            "Bearer clients must be registered through AddAuthenticatedHttpClient.");
    }

    private static ServiceCollection CreateServices(
        FakeTokenStore store,
        IAuthApi authApi,
        Action<IHttpClientBuilder>? configureA = null,
        Action<IHttpClientBuilder>? configureB = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITokenStore>(store);
        services.AddSingleton<TokenSession>();
        services.AddSingleton<IAuthApi>(authApi);
        services.AddTokenRefresh();

        // One client uses the Action<HttpClient> overload, the other the IServiceProvider overload,
        // matching the two shapes MauiProgram can call.
        var clientA = services.AddAuthenticatedHttpClient<ICompositionTestClientA, CompositionTestClientA>(
            ConfigureTestClient);
        configureA?.Invoke(clientA);

        var clientB = services.AddAuthenticatedHttpClient<ICompositionTestClientB, CompositionTestClientB>(
            (_, client) => ConfigureTestClient(client));
        configureB?.Invoke(clientB);

        return services;
    }

    private static void ConfigureTestClient(HttpClient client)
    {
        client.BaseAddress = BaseAddress;
        client.Timeout = TimeSpan.FromSeconds(30);
    }

    private static void AssertClientRetriedWith(IReadOnlyList<SentRequest> requests)
    {
        Assert.Collection(
            requests,
            first =>
            {
                Assert.Equal("Bearer", first.Scheme);
                Assert.Equal("access-1", first.Token);
            },
            second =>
            {
                Assert.Equal("Bearer", second.Scheme);
                Assert.Equal("access-2", second.Token);
            });
    }

    private static List<AuthenticatedHttpHandler> FindAuthenticatedHandlers(HttpClient client)
    {
        var handlers = new List<AuthenticatedHttpHandler>();

        for (HttpMessageHandler? current = GetRootHandler(client);
            current is not null;
            current = (current as DelegatingHandler)?.InnerHandler)
        {
            if (current is AuthenticatedHttpHandler authenticated)
            {
                handlers.Add(authenticated);
            }
        }

        return handlers;
    }

    private static HttpMessageHandler GetRootHandler(HttpClient client)
    {
        for (var type = typeof(HttpClient); type is not null; type = type.BaseType)
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                var value = field.GetValue(client);

                if (value is HttpMessageHandler handler)
                {
                    return handler;
                }

                if (value is HttpMessageInvoker invoker && GetInvokerHandler(invoker) is { } invokerHandler)
                {
                    return invokerHandler;
                }
            }
        }

        throw new InvalidOperationException("Could not locate HttpClient's message handler.");
    }

    private static HttpMessageHandler? GetInvokerHandler(HttpMessageInvoker invoker)
    {
        for (var type = typeof(HttpMessageInvoker); type is not null; type = type.BaseType)
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (typeof(HttpMessageHandler).IsAssignableFrom(field.FieldType)
                    && field.GetValue(invoker) is HttpMessageHandler handler)
                {
                    return handler;
                }
            }
        }

        return null;
    }

    private static T GetPrivateField<T>(object instance, string fieldName)
    {
        var field = instance.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(
                $"Field '{fieldName}' was not found on {instance.GetType().Name}.");

        return (T)(field.GetValue(instance)
            ?? throw new InvalidOperationException(
                $"Field '{fieldName}' on {instance.GetType().Name} is null."));
    }

    private static string LocateMauiProgram([CallerFilePath] string sourceFilePath = "")
    {
        var starts = new List<string?> { Path.GetDirectoryName(sourceFilePath), AppContext.BaseDirectory };

        foreach (var start in starts)
        {
            var directory = start;

            while (!string.IsNullOrEmpty(directory))
            {
                var candidate = Path.Combine(directory, "src", "BarberSearch.Mobile", "MauiProgram.cs");

                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = Path.GetDirectoryName(directory);
            }
        }

        throw new FileNotFoundException(
            "Could not locate src/BarberSearch.Mobile/MauiProgram.cs from the test source or output directory.");
    }

    private static TaskCompletionSource<bool> Gate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static TokenResponse Tokens(string accessToken, string refreshToken) =>
        new(accessToken, "Bearer", 900, refreshToken, 1209600);

    /// <summary>
    /// Signals observed requests and exchanges; synchronizes the test with both clients.
    /// </summary>
    private sealed class CompositionProbe
    {
        private int _initialRequests;
        private int _initialUnauthorizedReturned;

        public TaskCompletionSource<bool> BothInitialRequestsSent { get; } = Gate();

        public TaskCompletionSource<bool> BothInitialUnauthorizedReturned { get; } = Gate();

        public TaskCompletionSource<bool> RefreshEntered { get; } = Gate();

        public TaskCompletionSource<bool> ReleaseRefresh { get; } = Gate();

        public void ObserveInitialRequest()
        {
            if (Interlocked.Increment(ref _initialRequests) == 2)
            {
                BothInitialRequestsSent.TrySetResult(true);
            }
        }

        public void ObserveInitialUnauthorizedReturned()
        {
            if (Interlocked.Increment(ref _initialUnauthorizedReturned) == 2)
            {
                BothInitialUnauthorizedReturned.TrySetResult(true);
            }
        }
    }

    /// <summary>
    /// Primary handler: returns 401 for access-1, 200 otherwise, and records Authorization tokens.
    /// </summary>
    /// <remarks>
    /// Both access-1 requests are held until both have reached the handler, then both get 401. This
    /// guarantees the client race is fully set up before the refresh gate opens.
    /// </remarks>
    private sealed class RecordingTerminalHandler(CompositionProbe probe) : HttpMessageHandler
    {
        private readonly object _sync = new();
        private readonly List<SentRequest> _requests = [];

        public IReadOnlyList<SentRequest> Requests
        {
            get
            {
                lock (_sync)
                {
                    return [.. _requests];
                }
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                _requests.Add(new SentRequest(
                    request.Headers.Authorization?.Scheme,
                    request.Headers.Authorization?.Parameter));
            }

            if (!string.Equals(
                request.Headers.Authorization?.Parameter,
                "access-1",
                StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            probe.ObserveInitialRequest();
            await probe.BothInitialRequestsSent.Task
                .WaitAsync(TestTimeout, cancellationToken)
                .ConfigureAwait(false);
            probe.ObserveInitialUnauthorizedReturned();

            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }
    }

    private sealed record SentRequest(string? Scheme, string? Token);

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

    private sealed class FakeAuthApi : IAuthApi
    {
        private readonly object _sync = new();
        private readonly List<string> _presentedRefreshTokens = [];
        private int _refreshCalls;

        public Func<string, Task<TokenResponse>> Refresh { get; set; } =
            _ => Task.FromResult(Tokens("access-2", "refresh-2"));

        public int RefreshCalls => Volatile.Read(ref _refreshCalls);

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
            }

            return await Refresh(refreshToken).ConfigureAwait(false);
        }

        public Task<Guid> RegisterAsync(
            RegisterRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The composition test only refreshes.");

        public Task RequestPasswordResetAsync(
            string email,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The composition test only refreshes.");

        public Task<TokenResponse> LoginAsync(
            string email,
            string password,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The composition test only refreshes.");

        public Task LogoutAsync(string? refreshToken, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The composition test only refreshes.");
    }
}

internal interface ICompositionTestClientA
{
    HttpClient HttpClient { get; }
}

internal sealed class CompositionTestClientA(HttpClient httpClient) : ICompositionTestClientA
{
    public HttpClient HttpClient { get; } = httpClient;
}

internal interface ICompositionTestClientB
{
    HttpClient HttpClient { get; }
}

internal sealed class CompositionTestClientB(HttpClient httpClient) : ICompositionTestClientB
{
    public HttpClient HttpClient { get; } = httpClient;
}
