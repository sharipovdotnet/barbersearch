using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Support;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки бейджа поддержки в кабинете мастера: счётчик общий с клиентской вкладкой
/// «Сообщения», читается на готовом гейте и тихо переживает сбой.
/// </summary>
public sealed class BarberCabinetSupportBadgeTests
{
    [Theory]
    [InlineData(0, "", false)]
    [InlineData(1, "1", true)]
    [InlineData(99, "99", true)]
    [InlineData(100, "99+", true)]
    public async Task InitializeAsync_Ready_RefreshesSupportAndExposesBadge(
        int count,
        string expectedBadge,
        bool expectedHasUnread)
    {
        using var harness = new Harness();
        harness.Support.Refresh = _ =>
        {
            harness.Support.Count = count;

            return Task.CompletedTask;
        };

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsReady);
        Assert.Equal(1, harness.Support.RefreshCalls);
        Assert.Equal(count, harness.ViewModel.SupportUnreadCount);
        Assert.Equal(expectedHasUnread, harness.ViewModel.HasSupportUnread);
        Assert.Equal(expectedBadge, harness.ViewModel.SupportUnreadBadgeText);
    }

    [Fact]
    public async Task RefreshUnreadAsync_SupportRead_ClearsBadgeAndNotifies()
    {
        using var harness = new Harness();
        harness.Support.Count = 3;

        await harness.ViewModel.InitializeAsync();

        Assert.Equal("3", harness.ViewModel.SupportUnreadBadgeText);

        var changed = new List<string?>();

        harness.ViewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        harness.Support.Count = 0;

        await harness.ViewModel.RefreshUnreadAsync();

        Assert.Equal(0, harness.ViewModel.SupportUnreadCount);
        Assert.False(harness.ViewModel.HasSupportUnread);
        Assert.Equal(string.Empty, harness.ViewModel.SupportUnreadBadgeText);
        Assert.Contains(nameof(BarberCabinetViewModel.SupportUnreadCount), changed);
        Assert.Contains(nameof(BarberCabinetViewModel.HasSupportUnread), changed);
        Assert.Contains(nameof(BarberCabinetViewModel.SupportUnreadBadgeText), changed);
    }

    [Fact]
    public async Task RefreshUnreadAsync_SupportServiceFailure_KeepsCabinetAndBadge()
    {
        using var harness = new Harness();
        harness.Support.Count = 2;

        await harness.ViewModel.InitializeAsync();

        harness.Support.Refresh = _ => Task.FromException(new InvalidOperationException("badge failed"));

        await harness.ViewModel.RefreshUnreadAsync();

        Assert.True(harness.ViewModel.IsReady);
        Assert.Equal(2, harness.ViewModel.SupportUnreadCount);
        Assert.Equal("2", harness.ViewModel.SupportUnreadBadgeText);
    }

    [Fact]
    public async Task RefreshUnreadAsync_NotificationsFail_StillRefreshesSupport()
    {
        using var harness = new Harness();

        await harness.ViewModel.InitializeAsync();

        harness.Notifications.UnreadCount =
            _ => Task.FromException<int>(new HttpRequestException("offline"));
        harness.Support.Refresh = _ =>
        {
            harness.Support.Count = 5;

            return Task.CompletedTask;
        };

        await harness.ViewModel.RefreshUnreadAsync();

        Assert.Equal(5, harness.ViewModel.SupportUnreadCount);
        Assert.Equal("5", harness.ViewModel.SupportUnreadBadgeText);
    }

    [Fact]
    public async Task RefreshUnreadAsync_GateNotReady_DoesNotReadSupport()
    {
        using var harness = new Harness();
        harness.Account.Me = _ => Task.FromResult(BarberCabinetFixtures.Me(role: "Client"));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.IsReady);

        await harness.ViewModel.RefreshUnreadAsync();

        Assert.Equal(0, harness.Support.RefreshCalls);
    }

    /// <summary>
    /// Подменённый счётчик поддержки: отдаёт заданное число, считает обновления и умеет
    /// завершиться сбоем по делегату.
    /// </summary>
    private sealed class FakeSupportUnreadService : ISupportUnreadService
    {
        public int Count { get; set; }

        public bool HasUnread => Count > 0;

        public string BadgeText => Count == 0 ? string.Empty : SupportText.BadgeCount(Count);

        public event EventHandler? Changed;

        public int RefreshCalls { get; private set; }

        public Func<CancellationToken, Task> Refresh { get; set; } = static _ => Task.CompletedTask;

        public async Task RefreshAsync(CancellationToken cancellationToken = default)
        {
            RefreshCalls++;

            await Refresh(cancellationToken);
        }

        public void Clear()
        {
            if (Count == 0)
            {
                return;
            }

            Count = 0;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Собранный кабинет с подменёнными клиентами и общим счётчиком поддержки.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness()
        {
            Store.Tokens = new StoredTokens("access-1", "refresh-1");
            Session = new TokenSession(Store);
            ViewModel = new BarberCabinetViewModel(
                Account,
                Notifications,
                Session,
                null,
                null,
                null,
                null,
                null,
                null,
                Support);
        }

        public FakeAccountApi Account { get; } = new();

        public FakeBarberNotificationsApi Notifications { get; } = new();

        public FakeSupportUnreadService Support { get; } = new();

        public FakeTokenStore Store { get; } = new();

        public TokenSession Session { get; }

        public BarberCabinetViewModel ViewModel { get; }

        public void Dispose() => Session.Dispose();
    }
}
