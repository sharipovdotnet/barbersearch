using System.Net;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.Auth.Register;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Auth;
using BarberSearch.Mobile.Core.Auth;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Deterministic regressions for token refresh single-flight across handlers and the shared coordinator.
/// </summary>
/// <remarks>
/// <para>
/// Every test builds two independent <see cref="AuthenticatedHttpHandler"/> chains
/// (two <see cref="HttpClient"/> instances) over one <see cref="TokenSession"/> and one
/// <see cref="TokenRefreshCoordinator"/>, which is exactly the application composition: the handler is
/// per typed client, the coordinator is a singleton per session.
/// </para>
/// <para>
/// Races are controlled with <see cref="TaskCompletionSource{TResult}"/> gates and terminal-handler
/// barriers only; there is no time-based synchronization. Gates are also released in <c>finally</c>
/// so a failed assertion cannot leave a background exchange blocked.
/// </para>
/// </remarks>
public sealed class TokenRefreshSingleFlightTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task HandlerPair_ConcurrentUnauthorizedAcrossTwoHandlers_SingleRefreshAndBothRetryWithNewPair()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var sessionStarted = 0;
        var sessionEnded = 0;
        session.SessionStarted += (_, _) => Interlocked.Increment(ref sessionStarted);
        session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);
        var generationBefore = session.SessionGeneration;

        var bothInitialRequestsSent = Gate();
        var releaseRefresh = Gate();
        var refreshEntered = Gate();
        var bothInitialUnauthorizedReturned = Gate();
        var initialSent = 0;
        var initialUnauthorizedReturned = 0;

        var authApi = new FakeAuthApi
        {
            Refresh = async (_, _) =>
            {
                refreshEntered.TrySetResult(true);
                await releaseRefresh.Task;
                return Tokens("access-2", "refresh-2");
            },
        };

        var terminal = new ScriptedHandler(async (request, _) =>
        {
            var token = request.Headers.Authorization?.Parameter;

            if (token != "access-1")
            {
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            if (Interlocked.Increment(ref initialSent) == 2)
            {
                bothInitialRequestsSent.TrySetResult(true);
            }

            await bothInitialRequestsSent.Task;

            if (Interlocked.Increment(ref initialUnauthorizedReturned) == 2)
            {
                bothInitialUnauthorizedReturned.TrySetResult(true);
            }

            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        });

        var coordinator = new TokenRefreshCoordinator(authApi, session);
        using var firstClient = CreateClient(coordinator, session, terminal);
        using var secondClient = CreateClient(coordinator, session, terminal);

        HttpResponseMessage[]? responses = null;

        try
        {
            var firstTask = firstClient.GetAsync("api/first");
            var secondTask = secondClient.GetAsync("api/second");

            await bothInitialRequestsSent.Task.WaitAsync(TestTimeout);
            await refreshEntered.Task.WaitAsync(TestTimeout);
            await bothInitialUnauthorizedReturned.Task.WaitAsync(TestTimeout);

            releaseRefresh.TrySetResult(true);

            responses = await Task.WhenAll(firstTask, secondTask).WaitAsync(TestTimeout);

            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            Assert.Equal(2, terminal.CountTokens("access-1"));
            Assert.Equal(2, terminal.CountTokens("access-2"));
            Assert.Equal(4, terminal.Tokens.Count);
            Assert.Equal(1, authApi.RefreshCalls);
            Assert.Collection(
                authApi.PresentedRefreshTokens,
                refreshToken => Assert.Equal("refresh-1", refreshToken));
            Assert.Equal("access-2", session.AccessToken);
            Assert.Equal("refresh-2", session.RefreshToken);
            Assert.Equal("access-2", store.Tokens!.AccessToken);
            Assert.Equal("refresh-2", store.Tokens.RefreshToken);
            Assert.Equal(0, Volatile.Read(ref sessionStarted));
            Assert.Equal(0, Volatile.Read(ref sessionEnded));
            Assert.Equal(generationBefore, session.SessionGeneration);
        }
        finally
        {
            releaseRefresh.TrySetResult(true);
            bothInitialRequestsSent.TrySetResult(true);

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
    public async Task Handler_LateUnauthorizedAfterPairAlreadyRotated_RetriesOnceWithoutSecondExchange()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);

        var secondHandlerRequestArrived = Gate();
        var releaseSecondHandlerUnauthorized = Gate();
        var refreshAttempt = 0;

        var authApi = new FakeAuthApi
        {
            Refresh = async (_, _) =>
            {
                if (Interlocked.Increment(ref refreshAttempt) == 1)
                {
                    // Keep the first exchange open until the second handler has sent its request,
                    // so that request is guaranteed to leave with access-1.
                    await secondHandlerRequestArrived.Task;
                    return Tokens("access-2", "refresh-2");
                }

                return Tokens("access-3", "refresh-3");
            },
        };

        var terminal = new ScriptedHandler(async (request, _) =>
        {
            var token = request.Headers.Authorization?.Parameter;

            if (token == "access-1"
                && request.RequestUri!.AbsolutePath.EndsWith("/api/handler-b", StringComparison.Ordinal))
            {
                secondHandlerRequestArrived.TrySetResult(true);
                await releaseSecondHandlerUnauthorized.Task;
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            // The second 401 on a retry must not start another exchange.
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        });

        var coordinator = new TokenRefreshCoordinator(authApi, session);
        using var firstClient = CreateClient(coordinator, session, terminal);
        using var secondClient = CreateClient(coordinator, session, terminal);

        HttpResponseMessage? firstResponse = null;
        HttpResponseMessage? secondResponse = null;

        try
        {
            var firstTask = firstClient.GetAsync("api/handler-a");
            var secondTask = secondClient.GetAsync("api/handler-b");

            await secondHandlerRequestArrived.Task.WaitAsync(TestTimeout);

            firstResponse = await firstTask.WaitAsync(TestTimeout);

            Assert.Equal(HttpStatusCode.Unauthorized, firstResponse.StatusCode);
            Assert.Equal(1, authApi.RefreshCalls);
            Assert.Equal("access-2", session.AccessToken);

            releaseSecondHandlerUnauthorized.TrySetResult(true);

            secondResponse = await secondTask.WaitAsync(TestTimeout);

            Assert.Equal(HttpStatusCode.Unauthorized, secondResponse.StatusCode);
            Assert.Equal(1, authApi.RefreshCalls);
            Assert.Collection(
                authApi.PresentedRefreshTokens,
                refreshToken => Assert.Equal("refresh-1", refreshToken));
            Assert.Equal(2, terminal.CountTokens("access-1"));
            Assert.Equal(2, terminal.CountTokens("access-2"));
            Assert.Equal(0, terminal.CountTokens("access-3"));
            Assert.Equal("access-2", session.AccessToken);
            Assert.Equal("refresh-2", session.RefreshToken);
            Assert.Equal("access-2", store.Tokens!.AccessToken);
            Assert.Equal("refresh-2", store.Tokens.RefreshToken);
        }
        finally
        {
            releaseSecondHandlerUnauthorized.TrySetResult(true);
            secondHandlerRequestArrived.TrySetResult(true);
            firstResponse?.Dispose();
            secondResponse?.Dispose();
        }
    }

    [Fact]
    public async Task HandlerPair_RefreshUnauthorizedAcrossTwoHandlers_SingleExchangeSingleClearBothReturnOriginal401()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var sessionStarted = 0;
        var sessionEnded = 0;
        session.SessionStarted += (_, _) => Interlocked.Increment(ref sessionStarted);
        session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);
        var generationBefore = session.SessionGeneration;

        var bothInitialRequestsSent = Gate();
        var releaseRefresh = Gate();
        var refreshEntered = Gate();
        var bothInitialUnauthorizedReturned = Gate();
        var initialSent = 0;
        var initialUnauthorizedReturned = 0;

        var authApi = new FakeAuthApi
        {
            Refresh = async (_, _) =>
            {
                refreshEntered.TrySetResult(true);
                await releaseRefresh.Task;
                throw Unauthorized("auth.refresh.reused");
            },
        };

        var terminal = new ScriptedHandler(async (request, _) =>
        {
            var token = request.Headers.Authorization?.Parameter;

            if (token != "access-1")
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            if (Interlocked.Increment(ref initialSent) == 2)
            {
                bothInitialRequestsSent.TrySetResult(true);
            }

            await bothInitialRequestsSent.Task;

            if (Interlocked.Increment(ref initialUnauthorizedReturned) == 2)
            {
                bothInitialUnauthorizedReturned.TrySetResult(true);
            }

            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        });

        var coordinator = new TokenRefreshCoordinator(authApi, session);
        using var firstClient = CreateClient(coordinator, session, terminal);
        using var secondClient = CreateClient(coordinator, session, terminal);

        HttpResponseMessage[]? responses = null;

        try
        {
            var firstTask = firstClient.GetAsync("api/first");
            var secondTask = secondClient.GetAsync("api/second");

            await bothInitialRequestsSent.Task.WaitAsync(TestTimeout);
            await refreshEntered.Task.WaitAsync(TestTimeout);
            await bothInitialUnauthorizedReturned.Task.WaitAsync(TestTimeout);

            releaseRefresh.TrySetResult(true);

            responses = await Task.WhenAll(firstTask, secondTask).WaitAsync(TestTimeout);

            Assert.All(responses, response => Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode));
            Assert.Equal(1, authApi.RefreshCalls);
            Assert.Equal(2, terminal.CountTokens("access-1"));
            Assert.Equal(0, terminal.CountTokens("access-2"));
            Assert.False(session.IsAuthenticated);
            Assert.Null(session.AccessToken);
            Assert.Null(session.RefreshToken);
            Assert.Null(store.Tokens);
            Assert.Equal(1, Volatile.Read(ref sessionEnded));
            Assert.Equal(0, Volatile.Read(ref sessionStarted));
            Assert.Equal(generationBefore + 1, session.SessionGeneration);
            Assert.Equal(1, store.ClearCalls);
            Assert.False(store.LastClearCancellationToken.CanBeCanceled);
        }
        finally
        {
            releaseRefresh.TrySetResult(true);
            bothInitialRequestsSent.TrySetResult(true);

            if (responses is not null)
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public Task Handler_RefreshTemporaryApiFailure_KeepsSessionAndLaterRefreshSucceeds(
        HttpStatusCode statusCode) =>
        AssertTemporaryRefreshFailureKeepsSessionAsync(
            () => new BarberSearchApiException(
                statusCode,
                "Temporary refresh failure.",
                ["auth.refresh.temporary"],
                new Dictionary<string, string[]>()));

    [Fact]
    public Task Handler_RefreshHttpRequestException_KeepsSessionAndLaterRefreshSucceeds() =>
        AssertTemporaryRefreshFailureKeepsSessionAsync(
            () => new HttpRequestException("Network is unavailable."));

    [Fact]
    public async Task Handler_WaiterCancellationDuringSharedRefresh_DoesNotCancelExchangeAndLaterRefreshSucceeds()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);

        var refreshEntered = Gate();
        var releaseRefresh = Gate();
        var waiterRequestSent = Gate();
        var refreshAttempt = 0;

        var authApi = new FakeAuthApi
        {
            Refresh = async (_, _) =>
            {
                if (Interlocked.Increment(ref refreshAttempt) == 1)
                {
                    refreshEntered.TrySetResult(true);
                    await releaseRefresh.Task;
                    return Tokens("access-2", "refresh-2");
                }

                return Tokens("access-3", "refresh-3");
            },
        };

        var terminal = new ScriptedHandler((request, _) =>
        {
            var token = request.Headers.Authorization?.Parameter;

            if (token == "access-1"
                && request.RequestUri!.AbsolutePath.EndsWith("/api/waiter", StringComparison.Ordinal))
            {
                waiterRequestSent.TrySetResult(true);
            }

            return Task.FromResult(new HttpResponseMessage(
                token == "access-1" ? HttpStatusCode.Unauthorized : HttpStatusCode.OK));
        });

        var coordinator = new TokenRefreshCoordinator(authApi, session);
        using var initiatorClient = CreateClient(coordinator, session, terminal);
        using var waiterClient = CreateClient(coordinator, session, terminal);
        using var waiterCancellation = new CancellationTokenSource();

        HttpResponseMessage? initiatorResponse = null;

        try
        {
            var initiatorTask = initiatorClient.GetAsync("api/initiator");
            await refreshEntered.Task.WaitAsync(TestTimeout);
            Assert.Equal(1, authApi.RefreshCalls);

            var waiterTask = waiterClient.GetAsync("api/waiter", waiterCancellation.Token);
            await waiterRequestSent.Task.WaitAsync(TestTimeout);

            waiterCancellation.Cancel();
            await AssertCanceledAsync(waiterTask);

            // Canceling the waiter must not cancel the shared exchange started by the initiator.
            Assert.Equal(1, authApi.RefreshCalls);

            releaseRefresh.TrySetResult(true);

            initiatorResponse = await initiatorTask.WaitAsync(TestTimeout);

            Assert.Equal(HttpStatusCode.OK, initiatorResponse.StatusCode);
            Assert.Equal(1, authApi.RefreshCalls);
            Assert.Equal("access-2", session.AccessToken);
            Assert.Equal("refresh-2", session.RefreshToken);
            Assert.Equal("access-2", store.Tokens!.AccessToken);
            Assert.Equal("refresh-2", store.Tokens.RefreshToken);
            Assert.False(store.LastSaveCancellationToken.CanBeCanceled);
            Assert.Equal(CancellationToken.None, authApi.LastRefreshCancellationToken);
            Assert.False(authApi.LastRefreshCancellationToken.CanBeCanceled);

            // A later forced exchange proves the single-flight state was released.
            var laterOutcome = await coordinator.RefreshAsync().WaitAsync(TestTimeout);

            Assert.Equal(TokenRefreshOutcome.Refreshed, laterOutcome);
            Assert.Equal(2, authApi.RefreshCalls);
            Assert.Equal("access-3", session.AccessToken);
            Assert.Equal("refresh-3", store.Tokens!.RefreshToken);
        }
        finally
        {
            waiterCancellation.Cancel();
            releaseRefresh.TrySetResult(true);
            waiterRequestSent.TrySetResult(true);
            initiatorResponse?.Dispose();
        }
    }

    [Fact]
    public async Task Handler_InitiatorCancellationDuringSharedRefresh_ExchangeStillCompletesForOtherRequest()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var sessionStarted = 0;
        var sessionEnded = 0;
        session.SessionStarted += (_, _) => Interlocked.Increment(ref sessionStarted);
        session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);
        var generationBefore = session.SessionGeneration;

        var refreshEntered = Gate();
        var releaseRefresh = Gate();
        var otherRequestReturned401 = Gate();
        var refreshAttempt = 0;

        var authApi = new FakeAuthApi
        {
            Refresh = async (_, _) =>
            {
                if (Interlocked.Increment(ref refreshAttempt) == 1)
                {
                    refreshEntered.TrySetResult(true);
                    await releaseRefresh.Task;
                    return Tokens("access-2", "refresh-2");
                }

                return Tokens("access-3", "refresh-3");
            },
        };

        var terminal = new ScriptedHandler((request, _) =>
        {
            var token = request.Headers.Authorization?.Parameter;

            if (token == "access-1"
                && request.RequestUri!.AbsolutePath.EndsWith("/api/other", StringComparison.Ordinal))
            {
                otherRequestReturned401.TrySetResult(true);
            }

            return Task.FromResult(new HttpResponseMessage(
                token == "access-1" ? HttpStatusCode.Unauthorized : HttpStatusCode.OK));
        });

        var coordinator = new TokenRefreshCoordinator(authApi, session);
        using var initiatorClient = CreateClient(coordinator, session, terminal);
        using var otherClient = CreateClient(coordinator, session, terminal);
        using var initiatorCancellation = new CancellationTokenSource();

        HttpResponseMessage? otherResponse = null;

        try
        {
            var initiatorTask = initiatorClient.GetAsync("api/initiator", initiatorCancellation.Token);
            await refreshEntered.Task.WaitAsync(TestTimeout);

            initiatorCancellation.Cancel();
            await AssertCanceledAsync(initiatorTask);

            Assert.Equal(1, authApi.RefreshCalls);

            var otherTask = otherClient.GetAsync("api/other");
            await otherRequestReturned401.Task.WaitAsync(TestTimeout);

            releaseRefresh.TrySetResult(true);

            otherResponse = await otherTask.WaitAsync(TestTimeout);

            Assert.Equal(HttpStatusCode.OK, otherResponse.StatusCode);
            Assert.Equal(1, authApi.RefreshCalls);
            Assert.Equal("access-2", session.AccessToken);
            Assert.Equal("refresh-2", session.RefreshToken);
            Assert.Equal("access-2", store.Tokens!.AccessToken);
            Assert.Equal("refresh-2", store.Tokens.RefreshToken);
            Assert.Equal(2, terminal.CountTokens("access-1"));
            Assert.Equal(1, terminal.CountTokens("access-2"));
            Assert.Equal(CancellationToken.None, authApi.LastRefreshCancellationToken);
            Assert.False(authApi.LastRefreshCancellationToken.CanBeCanceled);
            Assert.False(store.LastSaveCancellationToken.CanBeCanceled);
            Assert.Equal(0, Volatile.Read(ref sessionEnded));
            Assert.Equal(0, Volatile.Read(ref sessionStarted));
            Assert.Equal(generationBefore, session.SessionGeneration);

            var laterOutcome = await coordinator.RefreshAsync().WaitAsync(TestTimeout);

            Assert.Equal(TokenRefreshOutcome.Refreshed, laterOutcome);
            Assert.Equal(2, authApi.RefreshCalls);
            Assert.Equal("access-3", session.AccessToken);
            Assert.Equal("refresh-3", session.RefreshToken);
        }
        finally
        {
            initiatorCancellation.Cancel();
            releaseRefresh.TrySetResult(true);
            otherRequestReturned401.TrySetResult(true);
            otherResponse?.Dispose();
        }
    }

    [Fact]
    public async Task Handler_InitiatorCancellationDuringSharedRefresh_UnauthorizedStillClearsSessionWithNone()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var sessionStarted = 0;
        var sessionEnded = 0;
        session.SessionStarted += (_, _) => Interlocked.Increment(ref sessionStarted);
        session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);
        var generationBefore = session.SessionGeneration;

        var refreshEntered = Gate();
        var releaseRefresh = Gate();
        var otherRequestReturned401 = Gate();

        var authApi = new FakeAuthApi
        {
            Refresh = async (_, _) =>
            {
                refreshEntered.TrySetResult(true);
                await releaseRefresh.Task;
                throw Unauthorized("auth.refresh.reused");
            },
        };

        var terminal = new ScriptedHandler((request, _) =>
        {
            var token = request.Headers.Authorization?.Parameter;

            if (token == "access-1"
                && request.RequestUri!.AbsolutePath.EndsWith("/api/other", StringComparison.Ordinal))
            {
                otherRequestReturned401.TrySetResult(true);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        });

        var coordinator = new TokenRefreshCoordinator(authApi, session);
        using var initiatorClient = CreateClient(coordinator, session, terminal);
        using var otherClient = CreateClient(coordinator, session, terminal);
        using var initiatorCancellation = new CancellationTokenSource();

        HttpResponseMessage? otherResponse = null;

        try
        {
            var initiatorTask = initiatorClient.GetAsync("api/initiator", initiatorCancellation.Token);
            await refreshEntered.Task.WaitAsync(TestTimeout);

            initiatorCancellation.Cancel();
            await AssertCanceledAsync(initiatorTask);

            var otherTask = otherClient.GetAsync("api/other");
            await otherRequestReturned401.Task.WaitAsync(TestTimeout);

            releaseRefresh.TrySetResult(true);

            otherResponse = await otherTask.WaitAsync(TestTimeout);

            Assert.Equal(HttpStatusCode.Unauthorized, otherResponse.StatusCode);
            Assert.Equal(1, authApi.RefreshCalls);
            Assert.Equal(CancellationToken.None, authApi.LastRefreshCancellationToken);
            Assert.False(authApi.LastRefreshCancellationToken.CanBeCanceled);
            Assert.False(session.IsAuthenticated);
            Assert.Null(session.AccessToken);
            Assert.Null(session.RefreshToken);
            Assert.Null(store.Tokens);
            Assert.Equal(1, store.ClearCalls);
            Assert.False(store.LastClearCancellationToken.CanBeCanceled);
            Assert.Equal(1, Volatile.Read(ref sessionEnded));
            Assert.Equal(0, Volatile.Read(ref sessionStarted));
            Assert.Equal(generationBefore + 1, session.SessionGeneration);
            Assert.Equal(2, terminal.CountTokens("access-1"));
            Assert.Equal(0, terminal.CountTokens("access-2"));
        }
        finally
        {
            initiatorCancellation.Cancel();
            releaseRefresh.TrySetResult(true);
            otherRequestReturned401.TrySetResult(true);
            otherResponse?.Dispose();
        }
    }

    [Fact]
    public async Task Handler_LogoutDuringRefresh_LateSuccessDoesNotResurrectSession()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var sessionStarted = 0;
        var sessionEnded = 0;
        session.SessionStarted += (_, _) => Interlocked.Increment(ref sessionStarted);
        session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);
        var generationBefore = session.SessionGeneration;

        var refreshEntered = Gate();
        var releaseRefresh = Gate();

        var authApi = new FakeAuthApi
        {
            Refresh = async (_, _) =>
            {
                refreshEntered.TrySetResult(true);
                await releaseRefresh.Task;
                return Tokens("access-2", "refresh-2");
            },
        };

        var terminal = new ScriptedHandler((request, _) =>
        {
            var token = request.Headers.Authorization?.Parameter;

            return Task.FromResult(new HttpResponseMessage(
                token == "access-1" ? HttpStatusCode.Unauthorized : HttpStatusCode.OK));
        });

        var coordinator = new TokenRefreshCoordinator(authApi, session);
        using var client = CreateClient(coordinator, session, terminal);

        HttpResponseMessage? response = null;

        try
        {
            var requestTask = client.GetAsync("api/me");
            await refreshEntered.Task.WaitAsync(TestTimeout);

            await session.ClearAsync();
            var loggedOutSnapshot = session.Snapshot();

            releaseRefresh.TrySetResult(true);

            response = await requestTask.WaitAsync(TestTimeout);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(1, authApi.RefreshCalls);
            Assert.False(session.IsAuthenticated);
            Assert.Null(session.AccessToken);
            Assert.Null(session.RefreshToken);
            Assert.Null(store.Tokens);
            Assert.Equal(loggedOutSnapshot, session.Snapshot());
            Assert.Equal(1, Volatile.Read(ref sessionEnded));
            Assert.Equal(0, Volatile.Read(ref sessionStarted));
            Assert.Equal(generationBefore + 1, session.SessionGeneration);
            Assert.Equal(1, terminal.CountTokens("access-1"));
            Assert.Equal(0, terminal.CountTokens("access-2"));
            Assert.Equal(0, store.SaveCalls);
        }
        finally
        {
            releaseRefresh.TrySetResult(true);
            response?.Dispose();
        }
    }

    [Fact]
    public async Task Handler_AccountSwitchDuringRefresh_LateSuccessDoesNotReplaceNewAccount()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var sessionStarted = 0;
        var sessionEnded = 0;
        session.SessionStarted += (_, _) => Interlocked.Increment(ref sessionStarted);
        session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);
        var generationBefore = session.SessionGeneration;

        var refreshEntered = Gate();
        var releaseRefresh = Gate();

        var authApi = new FakeAuthApi
        {
            Refresh = async (_, _) =>
            {
                refreshEntered.TrySetResult(true);
                await releaseRefresh.Task;
                return Tokens("access-2", "refresh-2");
            },
        };

        var terminal = new ScriptedHandler((request, _) =>
        {
            var token = request.Headers.Authorization?.Parameter;

            return Task.FromResult(new HttpResponseMessage(
                token == "access-1" ? HttpStatusCode.Unauthorized : HttpStatusCode.OK));
        });

        var coordinator = new TokenRefreshCoordinator(authApi, session);
        using var client = CreateClient(coordinator, session, terminal);

        HttpResponseMessage? response = null;

        try
        {
            var requestTask = client.GetAsync("api/me");
            await refreshEntered.Task.WaitAsync(TestTimeout);

            await session.ClearAsync();
            await session.ApplyAsync(Tokens("access-new", "refresh-new"));
            var switchedSnapshot = session.Snapshot();

            releaseRefresh.TrySetResult(true);

            response = await requestTask.WaitAsync(TestTimeout);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(1, authApi.RefreshCalls);
            Assert.True(session.IsAuthenticated);
            Assert.Equal("access-new", session.AccessToken);
            Assert.Equal("refresh-new", session.RefreshToken);
            Assert.Equal("access-new", store.Tokens!.AccessToken);
            Assert.Equal("refresh-new", store.Tokens.RefreshToken);
            Assert.Equal(switchedSnapshot, session.Snapshot());
            Assert.Equal(1, Volatile.Read(ref sessionStarted));
            Assert.Equal(1, Volatile.Read(ref sessionEnded));
            Assert.Equal(generationBefore + 2, session.SessionGeneration);
            Assert.Equal(1, store.SaveCalls);
            Assert.Equal(1, store.ClearCalls);
            Assert.Equal(1, terminal.CountTokens("access-1"));
            Assert.Equal(0, terminal.CountTokens("access-2"));
            Assert.Equal(0, terminal.CountTokens("access-new"));
        }
        finally
        {
            releaseRefresh.TrySetResult(true);
            response?.Dispose();
        }
    }

    [Fact]
    public async Task Handler_AccountSwitchDuringRefresh_LateUnauthorizedDoesNotClearNewAccount()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var sessionStarted = 0;
        var sessionEnded = 0;
        session.SessionStarted += (_, _) => Interlocked.Increment(ref sessionStarted);
        session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);
        var generationBefore = session.SessionGeneration;

        var refreshEntered = Gate();
        var releaseRefresh = Gate();

        var authApi = new FakeAuthApi
        {
            Refresh = async (_, _) =>
            {
                refreshEntered.TrySetResult(true);
                await releaseRefresh.Task;
                throw Unauthorized("auth.refresh.reused");
            },
        };

        var terminal = new ScriptedHandler((request, _) =>
        {
            var token = request.Headers.Authorization?.Parameter;

            return Task.FromResult(new HttpResponseMessage(
                token == "access-1" ? HttpStatusCode.Unauthorized : HttpStatusCode.OK));
        });

        var coordinator = new TokenRefreshCoordinator(authApi, session);
        using var client = CreateClient(coordinator, session, terminal);

        HttpResponseMessage? response = null;

        try
        {
            var requestTask = client.GetAsync("api/me");
            await refreshEntered.Task.WaitAsync(TestTimeout);

            await session.ClearAsync();
            await session.ApplyAsync(Tokens("access-new", "refresh-new"));
            var switchedSnapshot = session.Snapshot();

            releaseRefresh.TrySetResult(true);

            response = await requestTask.WaitAsync(TestTimeout);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(1, authApi.RefreshCalls);
            Assert.True(session.IsAuthenticated);
            Assert.Equal("access-new", session.AccessToken);
            Assert.Equal("refresh-new", session.RefreshToken);
            Assert.Equal("access-new", store.Tokens!.AccessToken);
            Assert.Equal("refresh-new", store.Tokens.RefreshToken);
            Assert.Equal(switchedSnapshot, session.Snapshot());
            Assert.Equal(1, Volatile.Read(ref sessionEnded));
            Assert.Equal(1, Volatile.Read(ref sessionStarted));
            Assert.Equal(1, store.ClearCalls);
            Assert.Equal(generationBefore + 2, session.SessionGeneration);
            Assert.Equal(1, terminal.CountTokens("access-1"));
            Assert.Equal(0, terminal.CountTokens("access-2"));
            Assert.Equal(0, terminal.CountTokens("access-new"));
        }
        finally
        {
            releaseRefresh.TrySetResult(true);
            response?.Dispose();
        }
    }

    [Fact]
    public async Task Handler_OldIdentityUnauthorizedAfterAccountSwitch_DoesNotRetryWithNewToken()
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var sessionStarted = 0;
        var sessionEnded = 0;
        session.SessionStarted += (_, _) => Interlocked.Increment(ref sessionStarted);
        session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);

        var oldIdentityUnauthorizedArrived = Gate();
        var releaseOldIdentityUnauthorized = Gate();

        var authApi = new FakeAuthApi();

        var terminal = new ScriptedHandler(async (request, _) =>
        {
            var token = request.Headers.Authorization?.Parameter;

            if (token == "access-1")
            {
                oldIdentityUnauthorizedArrived.TrySetResult(true);
                await releaseOldIdentityUnauthorized.Task;
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var coordinator = new TokenRefreshCoordinator(authApi, session);
        using var client = CreateClient(coordinator, session, terminal);

        HttpResponseMessage? response = null;

        try
        {
            var requestTask = client.GetAsync("api/me");
            await oldIdentityUnauthorizedArrived.Task.WaitAsync(TestTimeout);

            await session.ClearAsync();
            await session.ApplyAsync(Tokens("access-new", "refresh-new"));

            releaseOldIdentityUnauthorized.TrySetResult(true);

            response = await requestTask.WaitAsync(TestTimeout);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(0, authApi.RefreshCalls);
            Assert.Single(terminal.Tokens);
            Assert.Equal(1, terminal.CountTokens("access-1"));
            Assert.Equal(0, terminal.CountTokens("access-new"));
            Assert.Equal("access-new", session.AccessToken);
            Assert.Equal("refresh-new", session.RefreshToken);
            Assert.Equal(1, Volatile.Read(ref sessionStarted));
            Assert.Equal(1, Volatile.Read(ref sessionEnded));
        }
        finally
        {
            releaseOldIdentityUnauthorized.TrySetResult(true);
            oldIdentityUnauthorizedArrived.TrySetResult(true);
            response?.Dispose();
        }
    }

    private static async Task AssertTemporaryRefreshFailureKeepsSessionAsync(Func<Exception> createFailure)
    {
        var store = new FakeTokenStore { Tokens = new StoredTokens("access-1", "refresh-1") };
        using var session = new TokenSession(store);
        var sessionEnded = 0;
        session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);

        var exchangeEntered = Gate();
        var releaseExchange = Gate();
        var refreshAttempt = 0;
        var authApi = new FakeAuthApi
        {
            Refresh = async (_, _) =>
            {
                var attempt = Interlocked.Increment(ref refreshAttempt);

                if (attempt == 1)
                {
                    exchangeEntered.TrySetResult(true);
                    await releaseExchange.Task;
                    throw createFailure();
                }

                return Tokens("access-2", "refresh-2");
            },
        };

        var terminal = new ScriptedHandler((request, _) =>
        {
            var token = request.Headers.Authorization?.Parameter;

            return Task.FromResult(new HttpResponseMessage(
                token == "access-1" ? HttpStatusCode.Unauthorized : HttpStatusCode.OK));
        });

        var coordinator = new TokenRefreshCoordinator(authApi, session);
        using var firstClient = CreateClient(coordinator, session, terminal);
        using var secondClient = CreateClient(coordinator, session, terminal);

        HttpResponseMessage? firstResponse = null;
        HttpResponseMessage? secondResponse = null;
        HttpResponseMessage? laterResponse = null;

        try
        {
            Assert.Equal(0, authApi.RefreshCalls);

            var firstTask = firstClient.GetAsync("api/first");
            await exchangeEntered.Task.WaitAsync(TestTimeout);

            // The second handler sends its request while the failed exchange is still in flight.
            // A GET with a completed terminal response reaches the coordinator synchronously, so by
            // the time GetAsync returns this request is already waiting on the shared exchange.
            var secondTask = secondClient.GetAsync("api/second");

            Assert.False(secondTask.IsCompleted);

            releaseExchange.TrySetResult(true);

            firstResponse = await firstTask.WaitAsync(TestTimeout);
            secondResponse = await secondTask.WaitAsync(TestTimeout);

            Assert.Equal(HttpStatusCode.Unauthorized, firstResponse.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, secondResponse.StatusCode);
            Assert.Equal(1, authApi.RefreshCalls);
            Assert.True(session.IsAuthenticated);
            Assert.Equal("access-1", session.AccessToken);
            Assert.Equal("refresh-1", session.RefreshToken);
            Assert.Equal("refresh-1", store.Tokens!.RefreshToken);
            Assert.Equal(0, Volatile.Read(ref sessionEnded));

            laterResponse = await firstClient.GetAsync("api/later").WaitAsync(TestTimeout);

            Assert.Equal(HttpStatusCode.OK, laterResponse.StatusCode);
            Assert.Equal(2, authApi.RefreshCalls);
            Assert.Equal("access-2", session.AccessToken);
            Assert.Equal("refresh-2", session.RefreshToken);
            Assert.Equal("access-2", store.Tokens!.AccessToken);
            Assert.Equal("refresh-2", store.Tokens.RefreshToken);
            Assert.Equal(0, Volatile.Read(ref sessionEnded));
        }
        finally
        {
            releaseExchange.TrySetResult(true);
            exchangeEntered.TrySetResult(true);
            firstResponse?.Dispose();
            secondResponse?.Dispose();
            laterResponse?.Dispose();
        }
    }

    private static async Task AssertCanceledAsync(Task task)
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TestTimeout));
    }

    private static TaskCompletionSource<bool> Gate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static HttpClient CreateClient(
        TokenRefreshCoordinator coordinator,
        TokenSession session,
        HttpMessageHandler terminal)
    {
        // Every typed client gets its own handler instance over the shared session and coordinator.
        var handler = new AuthenticatedHttpHandler(coordinator, session) { InnerHandler = terminal };

        return new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
    }

    private static TokenResponse Tokens(string accessToken, string refreshToken) =>
        new(accessToken, "Bearer", 900, refreshToken, 1209600);

    private static BarberSearchApiException Unauthorized(string errorCode) =>
        new(
            HttpStatusCode.Unauthorized,
            "Unauthorized.",
            [errorCode],
            new Dictionary<string, string[]>());

    /// <summary>
    /// Terminal handler: records every Authorization token and lets each test script the response.
    /// </summary>
    private sealed class ScriptedHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private readonly object _sync = new();
        private readonly List<string?> _tokens = [];

        public IReadOnlyList<string?> Tokens
        {
            get
            {
                lock (_sync)
                {
                    return [.. _tokens];
                }
            }
        }

        public int CountTokens(string token)
        {
            lock (_sync)
            {
                return _tokens.Count(sent => string.Equals(sent, token, StringComparison.Ordinal));
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var token = request.Headers.Authorization?.Parameter;

            lock (_sync)
            {
                _tokens.Add(token);
            }

            return await respond(request, cancellationToken).ConfigureAwait(false);
        }
    }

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
