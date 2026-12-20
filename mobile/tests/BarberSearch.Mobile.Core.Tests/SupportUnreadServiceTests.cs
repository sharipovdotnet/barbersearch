using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Mobile.Core.Api.Support;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Support;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки сервиса счётчика непрочитанных сообщений поддержки: отсутствие сессии,
/// успешное чтение, сбои, смена пользователя и одновременные обновления.
/// </summary>
/// <remarks>
/// Подменённые хранилище и клиент — те же, что у экранов поддержки; сервис проверяется без
/// MAUI и без сети. Ответы API задаются делегатами, а ожидание управляется
/// <see cref="TaskCompletionSource"/>, поэтому тест не зависит от скорости машины.
/// </remarks>
public sealed class SupportUnreadServiceTests
{
    [Fact]
    public void Initial_NoRefresh_IsZeroWithEmptyBadge()
    {
        using var harness = new Harness();
        var changed = 0;
        harness.Service.Changed += (_, _) => changed++;

        Assert.Equal(0, harness.Service.Count);
        Assert.False(harness.Service.HasUnread);
        Assert.Equal(string.Empty, harness.Service.BadgeText);
        Assert.Equal(0, harness.Api.UnreadCalls);

        harness.Service.Clear();

        // Сброс уже нулевого счётчика не событие: подписчику нечего перерисовывать.
        Assert.Equal(0, changed);
    }

    [Fact]
    public async Task RefreshAsync_Unauthenticated_DoesNotRequestAndStaysZero()
    {
        using var harness = new Harness(authenticated: false);
        var changed = 0;
        harness.Service.Changed += (_, _) => changed++;

        await harness.Service.RefreshAsync();

        Assert.Equal(0, harness.Api.UnreadCalls);
        Assert.Equal(0, harness.Service.Count);
        Assert.Equal(string.Empty, harness.Service.BadgeText);
        Assert.False(harness.Service.HasUnread);
        Assert.Equal(0, changed);
    }

    [Fact]
    public async Task RefreshAsync_StoredSession_LoadsSessionLazily()
    {
        using var harness = new Harness();
        harness.Api.Unread = _ => Task.FromResult(6);

        Assert.False(harness.Session.IsAuthenticated);

        await harness.Service.RefreshAsync();

        Assert.True(harness.Session.IsAuthenticated);
        Assert.Equal(1, harness.Api.UnreadCalls);
        Assert.Equal(6, harness.Service.Count);
    }

    [Theory]
    [InlineData(0, "", 0)]
    [InlineData(5, "5", 5)]
    [InlineData(99, "99", 99)]
    [InlineData(100, "99+", 100)]
    [InlineData(150, "99+", 150)]
    public async Task RefreshAsync_Count_FormatsBadge(
        int apiCount,
        string expectedBadge,
        int expectedCount)
    {
        using var harness = new Harness();
        harness.Api.Unread = _ => Task.FromResult(apiCount);

        await harness.Service.RefreshAsync();

        Assert.Equal(expectedCount, harness.Service.Count);
        Assert.Equal(expectedBadge, harness.Service.BadgeText);
        Assert.Equal(expectedCount > 0, harness.Service.HasUnread);
    }

    [Fact]
    public async Task RefreshAsync_SameCount_RaisesChangedOnlyOnRealChange()
    {
        using var harness = new Harness();
        var results = new Queue<int>([3, 3, 0, 0, 5]);
        harness.Api.Unread = _ => Task.FromResult(results.Dequeue());
        var changed = 0;
        harness.Service.Changed += (_, _) => changed++;

        await harness.Service.RefreshAsync();

        Assert.Equal(3, harness.Service.Count);
        Assert.Equal(1, changed);

        await harness.Service.RefreshAsync();

        Assert.Equal(1, changed);

        await harness.Service.RefreshAsync();

        Assert.Equal(0, harness.Service.Count);
        Assert.Equal(2, changed);

        await harness.Service.RefreshAsync();

        Assert.Equal(2, changed);

        await harness.Service.RefreshAsync();

        Assert.Equal(5, harness.Service.Count);
        Assert.Equal(3, changed);
    }

    [Fact]
    public async Task Clear_NonZeroCount_SetsZeroAndRaisesChangedOnce()
    {
        using var harness = new Harness();
        harness.Api.Unread = _ => Task.FromResult(4);
        await harness.Service.RefreshAsync();
        var changed = 0;
        harness.Service.Changed += (_, _) => changed++;

        harness.Service.Clear();

        Assert.Equal(0, harness.Service.Count);
        Assert.False(harness.Service.HasUnread);
        Assert.Equal(string.Empty, harness.Service.BadgeText);
        Assert.Equal(1, changed);

        harness.Service.Clear();

        Assert.Equal(1, changed);
    }

    [Theory]
    [InlineData("network")]
    [InlineData("5xx")]
    [InlineData("401")]
    [InlineData("exception")]
    public async Task RefreshAsync_Failure_ClearsBadgeWithoutThrowing(string kind)
    {
        using var harness = new Harness();
        await harness.Session.EnsureLoadedAsync();
        harness.Api.Unread = _ => Task.FromResult(7);
        await harness.Service.RefreshAsync();
        Assert.Equal(7, harness.Service.Count);

        var changed = 0;
        harness.Service.Changed += (_, _) => changed++;
        harness.Api.Unread = _ => Task.FromException<int>(Failure(kind));

        var exception = await Record.ExceptionAsync(() => harness.Service.RefreshAsync());

        Assert.Null(exception);
        Assert.Equal(0, harness.Service.Count);
        Assert.False(harness.Service.HasUnread);
        Assert.Equal(string.Empty, harness.Service.BadgeText);
        Assert.Equal(2, harness.Api.UnreadCalls);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task RefreshAsync_UnauthorizedClearsSession_ShowsZeroWithoutThrowing()
    {
        using var harness = new Harness();
        await harness.Session.EnsureLoadedAsync();
        harness.Api.Unread = _ => Task.FromResult(5);
        await harness.Service.RefreshAsync();
        Assert.Equal(5, harness.Service.Count);

        // Настоящий обработчик при 401 закрывает сессию: поколение растёт, SessionEnded
        // гасит бейдж, а запоздалое исключение не должно ни бросить, ни вернуть число.
        harness.Api.Unread = async cancellationToken =>
        {
            await harness.Session.ClearAsync(cancellationToken);
            throw SupportTestData.ApiError(HttpStatusCode.Unauthorized);
        };

        var exception = await Record.ExceptionAsync(() => harness.Service.RefreshAsync());

        Assert.Null(exception);
        Assert.Equal(0, harness.Service.Count);
        Assert.False(harness.Service.HasUnread);
        Assert.Equal(string.Empty, harness.Service.BadgeText);
    }

    [Fact]
    public async Task RefreshAsync_NegativeCount_TreatsAsZero()
    {
        using var harness = new Harness();
        var calls = 0;
        harness.Api.Unread = _ => Task.FromResult(++calls == 1 ? 5 : -3);
        var changed = 0;
        harness.Service.Changed += (_, _) => changed++;

        await harness.Service.RefreshAsync();

        Assert.Equal(5, harness.Service.Count);
        Assert.Equal(1, changed);

        await harness.Service.RefreshAsync();

        Assert.Equal(0, harness.Service.Count);
        Assert.Equal(string.Empty, harness.Service.BadgeText);
        Assert.Equal(2, changed);
    }

    [Fact]
    public async Task RefreshAsync_AfterError_RecoversOnNextSuccess()
    {
        using var harness = new Harness();
        var calls = 0;
        harness.Api.Unread = _ =>
        {
            calls++;

            return calls switch
            {
                1 => Task.FromResult(6),
                2 => Task.FromException<int>(new HttpRequestException("Connection refused")),
                _ => Task.FromResult(2),
            };
        };
        var changes = new List<int>();
        harness.Service.Changed += (_, _) => changes.Add(harness.Service.Count);

        await harness.Service.RefreshAsync();
        Assert.Equal(6, harness.Service.Count);

        await harness.Service.RefreshAsync();
        Assert.Equal(0, harness.Service.Count);
        Assert.Equal(string.Empty, harness.Service.BadgeText);

        await harness.Service.RefreshAsync();

        Assert.Equal(2, harness.Service.Count);
        Assert.Equal("2", harness.Service.BadgeText);
        Assert.Equal([6, 0, 2], changes);
    }

    [Fact]
    public async Task RefreshAsync_SessionEndsWhileRequestInFlight_DiscardsAnswer()
    {
        using var harness = new Harness();
        await harness.Session.EnsureLoadedAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.Unread = _ =>
        {
            entered.TrySetResult();

            return gate.Task;
        };
        var changed = 0;
        harness.Service.Changed += (_, _) => changed++;

        var refresh = harness.Service.RefreshAsync();
        await entered.Task;

        await harness.Session.ClearAsync();
        gate.SetResult(5);
        await refresh;

        Assert.Equal(0, harness.Service.Count);
        Assert.Equal(string.Empty, harness.Service.BadgeText);
        Assert.False(harness.Service.HasUnread);
        Assert.Equal(0, changed);
        Assert.Equal(1, harness.Api.UnreadCalls);
    }

    [Fact]
    public async Task RefreshAsync_AccountSwitch_DiscardsOldAnswerAndAppliesNew()
    {
        using var harness = new Harness();
        await harness.Session.EnsureLoadedAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        harness.Api.Unread = _ =>
        {
            calls++;

            if (calls == 1)
            {
                entered.TrySetResult();

                return gate.Task;
            }

            return Task.FromResult(2);
        };
        var seen = new List<int>();
        harness.Service.Changed += (_, _) => seen.Add(harness.Service.Count);

        var first = harness.Service.RefreshAsync();
        await entered.Task;

        await harness.Session.ClearAsync();
        await harness.Session.ApplyAsync(SupportTestData.Pair("next"));
        Assert.Equal(0, harness.Service.Count);

        gate.SetResult(5);
        await first;

        Assert.Equal(2, harness.Service.Count);
        Assert.Equal(2, harness.Api.UnreadCalls);
        Assert.Equal([2], seen);
    }

    [Fact]
    public async Task SessionStarted_StartsBackgroundRefresh()
    {
        using var harness = new Harness(authenticated: false);
        await harness.Session.EnsureLoadedAsync();
        harness.Api.Unread = _ => Task.FromResult(4);

        await harness.Session.ApplyAsync(SupportTestData.Pair("a"));

        Assert.Equal(1, harness.Api.UnreadCalls);
        Assert.Equal(4, harness.Service.Count);
        Assert.Equal("4", harness.Service.BadgeText);
    }

    [Fact]
    public async Task SessionEnded_ClearsCount()
    {
        using var harness = new Harness();
        harness.Api.Unread = _ => Task.FromResult(5);
        await harness.Service.RefreshAsync();
        Assert.Equal(5, harness.Service.Count);
        var changed = 0;
        harness.Service.Changed += (_, _) => changed++;

        await harness.Session.ClearAsync();

        Assert.Equal(0, harness.Service.Count);
        Assert.False(harness.Service.HasUnread);
        Assert.Equal(string.Empty, harness.Service.BadgeText);
        Assert.Equal(1, changed);
        Assert.Equal(1, harness.Api.UnreadCalls);
    }

    [Fact]
    public async Task RefreshAsync_AfterSessionEnded_DoesNotRequest()
    {
        using var harness = new Harness();
        harness.Api.Unread = _ => Task.FromResult(4);
        await harness.Service.RefreshAsync();
        await harness.Session.ClearAsync();
        Assert.Equal(0, harness.Service.Count);

        harness.Api.Unread = _ => Task.FromException<int>(
            new InvalidOperationException("Запрос без сессии не должен уходить."));

        await harness.Service.RefreshAsync();

        Assert.Equal(1, harness.Api.UnreadCalls);
        Assert.Equal(0, harness.Service.Count);
        Assert.Equal(string.Empty, harness.Service.BadgeText);
    }

    [Fact]
    public async Task Dispose_UnsubscribesFromSessionEvents()
    {
        using var harness = new Harness();
        harness.Api.Unread = _ => Task.FromResult(5);
        await harness.Service.RefreshAsync();
        Assert.Equal(5, harness.Service.Count);

        harness.Service.Dispose();
        await harness.Session.ClearAsync();
        Assert.Equal(5, harness.Service.Count);

        await harness.Session.ApplyAsync(SupportTestData.Pair("next"));

        Assert.Equal(1, harness.Api.UnreadCalls);
        Assert.Equal(5, harness.Service.Count);
    }

    [Fact]
    public async Task RefreshAsync_ConcurrentCalls_CoalesceIntoOneFollowUp()
    {
        using var harness = new Harness();
        await harness.Session.EnsureLoadedAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        harness.Api.Unread = _ =>
        {
            calls++;

            if (calls == 1)
            {
                entered.TrySetResult();

                return gate.Task;
            }

            return Task.FromResult(7);
        };

        var first = harness.Service.RefreshAsync();
        await entered.Task;

        // Второй и третий вызовы приходят, пока первое чтение в полёте: параллельного
        // запроса быть не должно, а после первого чтения — ровно одно повторное.
        var second = harness.Service.RefreshAsync();
        var third = harness.Service.RefreshAsync();

        Assert.Equal(1, harness.Api.UnreadCalls);
        Assert.False(first.IsCompleted);

        gate.SetResult(3);
        await Task.WhenAll(first, second, third);

        Assert.Equal(2, harness.Api.UnreadCalls);
        Assert.Equal(7, harness.Service.Count);
        Assert.Equal("7", harness.Service.BadgeText);
    }

    private static Exception Failure(string kind) => kind switch
    {
        "network" => new HttpRequestException("Connection refused"),
        "5xx" => SupportTestData.ApiError(HttpStatusCode.InternalServerError),
        "401" => SupportTestData.ApiError(HttpStatusCode.Unauthorized),
        _ => new InvalidOperationException("Unexpected failure."),
    };

    /// <summary>
    /// Собранный сервис вместе с подменёнными зависимостями и освобождением ресурсов.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(bool authenticated = true)
        {
            if (authenticated)
            {
                Store.Tokens = new StoredTokens("access-unread", "refresh-unread");
            }

            Session = new TokenSession(Store);
            Service = new SupportUnreadService(Api, Session);
        }

        public StubSupportApi Api { get; } = new();

        public FakeSupportTokenStore Store { get; } = new();

        public TokenSession Session { get; }

        public SupportUnreadService Service { get; }

        public void Dispose()
        {
            Service.Dispose();
            Session.Dispose();
        }
    }

    /// <summary>
    /// Подменённый клиент поддержки: записывает чтения счётчика и отдаёт заданный ответ.
    /// </summary>
    private sealed class StubSupportApi : ISupportApi
    {
        public int UnreadCalls { get; private set; }

        public Func<CancellationToken, Task<int>> Unread { get; set; } = _ => Task.FromResult(0);

        public Task<SupportRequestDetailResponse?> GetActiveRequestAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Активное обращение этому тесту не нужно.");

        public Task<PagedResponse<SupportRequestSummaryResponse>> GetRequestsAsync(
            string? cursor = null,
            int pageSize = SupportText.HistoryPageSize,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("История обращений этому тесту не нужна.");

        public Task<SupportRequestDetailResponse> CreateRequestAsync(
            CreateSupportRequestRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Создание обращения этому тесту не нужно.");

        public Task<SupportRequestDetailResponse> GetRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Чтение обращения этому тесту не нужно.");

        public Task<SupportMessageResponse> SendMessageAsync(
            Guid requestId,
            SendSupportMessageRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Отправка сообщения этому тесту не нужна.");

        public Task MarkReadAsync(Guid requestId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Отметка прочтения этому тесту не нужна.");

        public Task<int> GetUnreadCountAsync(CancellationToken cancellationToken = default)
        {
            UnreadCalls++;

            return Unread(cancellationToken);
        }
    }
}
