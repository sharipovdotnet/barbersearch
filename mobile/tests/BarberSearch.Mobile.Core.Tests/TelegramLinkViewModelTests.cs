using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Notifications;
using BarberSearch.Contracts.Notifications.CreateTelegramLink;
using BarberSearch.Contracts.Notifications.UpdateNotificationSettings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Barber;
using BarberSearch.Mobile.Core.Api.Telegram;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.ViewModels;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки общей карточки привязки Telegram: состояния, команды и ошибки.
/// </summary>
/// <remarks>
/// Карточка одна для клиента и мастера, поэтому проверяется порт <see cref="ITelegramLinkApi"/>:
/// первая загрузка и её сбой, «подключён»/«не подключён», недоступный бот и выключенный
/// канал, выдача кода, конфликт 409 с перечитыванием состояния, 429/401/сеть и отвязка.
/// Отдельно проверяется, что мастер читает состояние из своих настроек, не заводя новых
/// запросов.
/// </remarks>
public sealed class TelegramLinkViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LinkedAt = new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);

    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string TooManyRequestsText = "Слишком много запросов. Подождите минуту и повторите.";
    private const string SessionExpiredText = "Сеанс истёк. Войдите заново.";
    private const string LoadFailedText = "Не удалось загрузить настройки Telegram.";
    private const string LinkFailedText = "Не удалось подключить Telegram.";
    private const string UnlinkFailedText = "Не удалось отключить Telegram.";
    private const string AlreadyLinkedText = "Telegram уже подключён. Обновите состояние.";
    private const string NotConfiguredText = "Telegram не настроен на сервере.";

    [Fact]
    public async Task LoadAsync_UnlinkedWithConfiguredBot_ShowsConnectAction()
    {
        var api = new FakeTelegramLinkApi();
        var viewModel = new TelegramLinkViewModel(api, new FixedTimeProvider(Now));

        await viewModel.LoadAsync();

        Assert.True(viewModel.HasLoaded);
        Assert.False(viewModel.IsLinked);
        Assert.True(viewModel.BotConfigured);
        Assert.True(viewModel.NotificationsEnabled);
        Assert.True(viewModel.ShowUnlinked);
        Assert.True(viewModel.ShowLinkButton);
        Assert.True(viewModel.CanLink);
        Assert.False(viewModel.ShowLinked);
        Assert.False(viewModel.ShowLoadError);
        Assert.False(viewModel.ShowBotNotConfigured);
        Assert.False(viewModel.ShowNotificationsDisabled);
        Assert.Equal(1, api.StateCalls);
    }

    [Fact]
    public async Task LoadAsync_BotNotConfigured_DisablesConnect()
    {
        var api = new FakeTelegramLinkApi
        {
            State = _ => Task.FromResult(new TelegramLinkState(false, null, false, true)),
        };
        var viewModel = new TelegramLinkViewModel(api);

        await viewModel.LoadAsync();

        Assert.True(viewModel.ShowBotNotConfigured);
        Assert.False(viewModel.ShowUnlinked);
        Assert.True(viewModel.ShowLinkButton);
        Assert.False(viewModel.CanLink);
    }

    [Fact]
    public async Task LoadAsync_NotificationsDisabled_DisablesConnect()
    {
        var api = new FakeTelegramLinkApi
        {
            State = _ => Task.FromResult(new TelegramLinkState(false, null, true, false)),
        };
        var viewModel = new TelegramLinkViewModel(api);

        await viewModel.LoadAsync();

        Assert.True(viewModel.ShowNotificationsDisabled);
        Assert.False(viewModel.ShowUnlinked);
        Assert.False(viewModel.ShowBotNotConfigured);
        Assert.False(viewModel.CanLink);
    }

    [Fact]
    public async Task LoadAsync_Linked_ShowsDateAndUnlink()
    {
        var api = new FakeTelegramLinkApi
        {
            State = _ => Task.FromResult(new TelegramLinkState(true, LinkedAt, true, true)),
        };
        var viewModel = new TelegramLinkViewModel(api, new FixedTimeProvider(Now));

        await viewModel.LoadAsync();

        Assert.True(viewModel.ShowLinked);
        Assert.False(viewModel.ShowUnlinked);
        Assert.False(viewModel.ShowLinkButton);
        Assert.True(viewModel.HasLinkedAt);
        Assert.Equal(AccountText.Moment(LinkedAt, TimeZoneInfo.Local, Now), viewModel.LinkedAtText);
        Assert.True(viewModel.CanUnlink);
    }

    [Fact]
    public async Task LoadAsync_NetworkFailure_ShowsNetworkErrorAndRetryRecovers()
    {
        var offline = true;
        var api = new FakeTelegramLinkApi
        {
            State = _ => offline
                ? Task.FromException<TelegramLinkState>(new HttpRequestException("offline"))
                : Task.FromResult(new TelegramLinkState(false, null, true, true)),
        };
        var viewModel = new TelegramLinkViewModel(api);

        await viewModel.LoadAsync();

        Assert.True(viewModel.ShowLoadError);
        Assert.False(viewModel.HasLoaded);
        Assert.Equal(NetworkText, viewModel.LoadError);

        offline = false;

        await viewModel.RetryCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasLoaded);
        Assert.False(viewModel.ShowLoadError);
        Assert.Null(viewModel.LoadError);
        Assert.Equal(2, api.StateCalls);
    }

    [Fact]
    public async Task LoadAsync_Unauthorized_ShowsSessionExpired()
    {
        var api = new FakeTelegramLinkApi
        {
            State = _ => Task.FromException<TelegramLinkState>(
                ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized")),
        };
        var viewModel = new TelegramLinkViewModel(api);

        await viewModel.LoadAsync();

        Assert.Equal(SessionExpiredText, viewModel.LoadError);
        Assert.False(viewModel.HasLoaded);
    }

    [Fact]
    public async Task LoadAsync_SilentRefreshFailure_KeepsStateAndShowsError()
    {
        var calls = 0;
        var api = new FakeTelegramLinkApi
        {
            State = _ => ++calls == 1
                ? Task.FromResult(new TelegramLinkState(false, null, true, true))
                : Task.FromException<TelegramLinkState>(new HttpRequestException("offline")),
        };
        var viewModel = new TelegramLinkViewModel(api);

        await viewModel.LoadAsync();
        await viewModel.LoadAsync();

        Assert.True(viewModel.HasLoaded);
        Assert.True(viewModel.ShowUnlinked);
        Assert.Null(viewModel.LoadError);
        Assert.Equal(NetworkText, viewModel.ErrorMessage);
    }

    [Fact]
    public async Task LinkAsync_Success_ShowsCodeAndDeepLink()
    {
        var api = new FakeTelegramLinkApi();
        var viewModel = new TelegramLinkViewModel(api);

        await viewModel.LoadAsync();
        await viewModel.LinkCommand.ExecuteAsync(null);

        Assert.Equal(1, api.LinkCalls);
        Assert.Equal("CABC123", viewModel.LinkCode);
        Assert.Equal("https://t.me/klipp_bot?start=CABC123", viewModel.DeepLink);
        Assert.True(viewModel.ShowLinkCode);
        Assert.True(viewModel.HasDeepLink);
        Assert.Equal(Loc.T("Код: {0}", "CABC123"), viewModel.LinkCodeText);
        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task LinkAsync_AlreadyLinked_RefreshesStateAndKeepsMessage()
    {
        var calls = 0;
        var api = new FakeTelegramLinkApi
        {
            State = _ => Task.FromResult(++calls == 1
                ? new TelegramLinkState(false, null, true, true)
                : new TelegramLinkState(true, LinkedAt, true, true)),
            Link = _ => Task.FromException<TelegramLinkResponse>(
                ApiError(HttpStatusCode.Conflict, "notification.telegram.alreadyLinked")),
        };
        var viewModel = new TelegramLinkViewModel(api, new FixedTimeProvider(Now));

        await viewModel.LoadAsync();
        await viewModel.LinkCommand.ExecuteAsync(null);

        Assert.Equal(1, api.LinkCalls);
        Assert.Equal(2, api.StateCalls);
        Assert.True(viewModel.ShowLinked);
        Assert.Equal(AlreadyLinkedText, viewModel.ErrorMessage);
    }

    [Fact]
    public async Task LinkAsync_NotConfigured_RefreshesStateAndShowsMessage()
    {
        var calls = 0;
        var api = new FakeTelegramLinkApi
        {
            State = _ => Task.FromResult(++calls == 1
                ? new TelegramLinkState(false, null, true, true)
                : new TelegramLinkState(false, null, false, true)),
            Link = _ => Task.FromException<TelegramLinkResponse>(
                ApiError(HttpStatusCode.Conflict, "notification.telegram.notConfigured")),
        };
        var viewModel = new TelegramLinkViewModel(api);

        await viewModel.LoadAsync();
        await viewModel.LinkCommand.ExecuteAsync(null);

        Assert.Equal(NotConfiguredText, viewModel.ErrorMessage);
        Assert.False(viewModel.BotConfigured);
        Assert.True(viewModel.ShowBotNotConfigured);
        Assert.False(viewModel.CanLink);
    }

    [Fact]
    public async Task LinkAsync_TooManyRequests_ShowsTooManyText()
    {
        var api = new FakeTelegramLinkApi
        {
            Link = _ => Task.FromException<TelegramLinkResponse>(
                ApiError(HttpStatusCode.TooManyRequests, "rateLimit.exceeded")),
        };
        var viewModel = new TelegramLinkViewModel(api);

        await viewModel.LoadAsync();
        await viewModel.LinkCommand.ExecuteAsync(null);

        Assert.Equal(TooManyRequestsText, viewModel.ErrorMessage);
        Assert.Null(viewModel.LinkCode);
    }

    [Fact]
    public async Task LinkAsync_NetworkFailure_ShowsNetworkText()
    {
        var api = new FakeTelegramLinkApi
        {
            Link = _ => Task.FromException<TelegramLinkResponse>(new HttpRequestException("offline")),
        };
        var viewModel = new TelegramLinkViewModel(api);

        await viewModel.LoadAsync();
        await viewModel.LinkCommand.ExecuteAsync(null);

        Assert.Equal(NetworkText, viewModel.ErrorMessage);
    }

    [Fact]
    public async Task LinkAsync_EmptyCode_ShowsLinkFailure()
    {
        var api = new FakeTelegramLinkApi
        {
            Link = _ => Task.FromResult(
                new TelegramLinkResponse(string.Empty, string.Empty, Now.AddMinutes(10))),
        };
        var viewModel = new TelegramLinkViewModel(api);

        await viewModel.LoadAsync();
        await viewModel.LinkCommand.ExecuteAsync(null);

        Assert.Equal(LinkFailedText, viewModel.ErrorMessage);
        Assert.Null(viewModel.LinkCode);
        Assert.False(viewModel.ShowLinkCode);
    }

    [Fact]
    public async Task LinkAsync_NotLinkedState_DoesNotSendRequest()
    {
        var api = new FakeTelegramLinkApi
        {
            State = _ => Task.FromResult(new TelegramLinkState(false, null, false, true)),
        };
        var viewModel = new TelegramLinkViewModel(api);

        await viewModel.LoadAsync();
        await viewModel.LinkCommand.ExecuteAsync(null);

        Assert.Equal(0, api.LinkCalls);
    }

    [Fact]
    public async Task UnlinkAsync_Success_ClearsLinkedState()
    {
        var api = new FakeTelegramLinkApi
        {
            State = _ => Task.FromResult(new TelegramLinkState(true, LinkedAt, true, true)),
        };
        var viewModel = new TelegramLinkViewModel(api);

        await viewModel.LoadAsync();

        viewModel.LinkCode = "CSTALE";
        viewModel.DeepLink = "https://t.me/klipp_bot?start=CSTALE";

        await viewModel.UnlinkCommand.ExecuteAsync(null);

        Assert.Equal(1, api.UnlinkCalls);
        Assert.False(viewModel.IsLinked);
        Assert.Null(viewModel.LinkedAt);
        Assert.Null(viewModel.LinkCode);
        Assert.Null(viewModel.DeepLink);
        Assert.Null(viewModel.ErrorMessage);
        Assert.True(viewModel.ShowUnlinked);
        Assert.True(viewModel.CanLink);
    }

    [Fact]
    public async Task UnlinkAsync_Failure_KeepsLinkedAndShowsError()
    {
        var api = new FakeTelegramLinkApi
        {
            State = _ => Task.FromResult(new TelegramLinkState(true, LinkedAt, true, true)),
            Unlink = _ => Task.FromException(
                ApiError(HttpStatusCode.TooManyRequests, "rateLimit.exceeded")),
        };
        var viewModel = new TelegramLinkViewModel(api);

        await viewModel.LoadAsync();
        await viewModel.UnlinkCommand.ExecuteAsync(null);

        Assert.Equal(TooManyRequestsText, viewModel.ErrorMessage);
        Assert.True(viewModel.IsLinked);
        Assert.True(viewModel.CanUnlink);
    }

    [Fact]
    public async Task CheckAsync_AfterBotLinked_ShowsLinkedAndClearsCode()
    {
        var calls = 0;
        var api = new FakeTelegramLinkApi
        {
            State = _ => Task.FromResult(++calls == 1
                ? new TelegramLinkState(false, null, true, true)
                : new TelegramLinkState(true, LinkedAt, true, true)),
        };
        var viewModel = new TelegramLinkViewModel(api, new FixedTimeProvider(Now));

        await viewModel.LoadAsync();
        await viewModel.LinkCommand.ExecuteAsync(null);

        Assert.True(viewModel.ShowLinkCode);

        await viewModel.CheckCommand.ExecuteAsync(null);

        Assert.True(viewModel.ShowLinked);
        Assert.Null(viewModel.LinkCode);
        Assert.Null(viewModel.DeepLink);
        Assert.False(viewModel.ShowLinkCode);
        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task CheckAsync_Failure_KeepsPendingCodeAndShowsError()
    {
        var calls = 0;
        var api = new FakeTelegramLinkApi
        {
            State = _ => ++calls == 1
                ? Task.FromResult(new TelegramLinkState(false, null, true, true))
                : Task.FromException<TelegramLinkState>(new HttpRequestException("offline")),
        };
        var viewModel = new TelegramLinkViewModel(api);

        await viewModel.LoadAsync();
        await viewModel.LinkCommand.ExecuteAsync(null);

        await viewModel.CheckCommand.ExecuteAsync(null);

        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.True(viewModel.ShowLinkCode);
        Assert.Equal("CABC123", viewModel.LinkCode);
    }

    [Fact]
    public async Task Reset_ClearsStateAndDropsInFlightResponse()
    {
        var gate = new TaskCompletionSource<TelegramLinkState>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new FakeTelegramLinkApi { State = _ => gate.Task };
        var viewModel = new TelegramLinkViewModel(api);

        var loading = viewModel.LoadAsync();

        viewModel.Reset();
        gate.SetResult(new TelegramLinkState(true, LinkedAt, true, true));

        await loading;

        Assert.False(viewModel.HasLoaded);
        Assert.False(viewModel.IsLinked);
        Assert.Null(viewModel.LinkCode);
        Assert.Null(viewModel.LoadError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.ShowLoading);
    }

    [Fact]
    public async Task BarberNotifications_Telegram_ReadsExistingSettings()
    {
        var api = new FakeBarberApi();
        var viewModel = new BarberNotificationsViewModel(api, new FixedTimeProvider(Now));

        viewModel.Initialize(Guid.NewGuid());

        await viewModel.ActivateAsync();

        Assert.Equal(1, api.SettingsCalls);
        Assert.True(viewModel.Telegram.IsLinked);
        Assert.True(viewModel.Telegram.NotificationsEnabled);
        Assert.True(viewModel.Telegram.ShowLinked);
        Assert.Equal(AccountText.Moment(LinkedAt, TimeZoneInfo.Local, Now), viewModel.Telegram.LinkedAtText);
    }

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Часы с фиксированным «сейчас»: год в дате привязки не зависит от даты запуска.
    /// </summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>
    /// Подменённый порт привязки: состояние, код и отвязка настраиваются тестом.
    /// </summary>
    private sealed class FakeTelegramLinkApi : ITelegramLinkApi
    {
        public Func<CancellationToken, Task<TelegramLinkState>> State { get; set; } =
            static _ => Task.FromResult(new TelegramLinkState(false, null, true, true));

        public Func<CancellationToken, Task<TelegramLinkResponse>> Link { get; set; } =
            static _ => Task.FromResult(new TelegramLinkResponse(
                "CABC123",
                "https://t.me/klipp_bot?start=CABC123",
                Now.AddMinutes(10)));

        public Func<CancellationToken, Task> Unlink { get; set; } =
            static _ => Task.CompletedTask;

        public int StateCalls { get; private set; }

        public int LinkCalls { get; private set; }

        public int UnlinkCalls { get; private set; }

        public Task<TelegramLinkState> GetStateAsync(CancellationToken cancellationToken = default)
        {
            StateCalls++;

            return State(cancellationToken);
        }

        public Task<TelegramLinkResponse> CreateLinkAsync(CancellationToken cancellationToken = default)
        {
            LinkCalls++;

            return Link(cancellationToken);
        }

        public Task UnlinkAsync(CancellationToken cancellationToken = default)
        {
            UnlinkCalls++;

            return Unlink(cancellationToken);
        }
    }

    /// <summary>
    /// Подменённый клиент уведомлений мастера: из него карточка читает настройки.
    /// </summary>
    private sealed class FakeBarberApi : IBarberNotificationsApi
    {
        public int SettingsCalls { get; private set; }

        public Task<PagedResponse<BarberNotificationResponse>> GetAsync(
            string? cursor = null,
            int? pageSize = 20,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new PagedResponse<BarberNotificationResponse>([], null));

        public Task MarkReadAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка Telegram не отмечает уведомления.");

        public Task MarkAllReadAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка Telegram не отмечает уведомления.");

        public Task<int> GetUnreadCountAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<NotificationSettingsResponse> GetSettingsAsync(
            CancellationToken cancellationToken = default)
        {
            SettingsCalls++;

            return Task.FromResult(new NotificationSettingsResponse(
                false,
                false,
                "08:00",
                30,
                true,
                LinkedAt,
                true));
        }

        public Task<NotificationSettingsResponse> UpdateSettingsAsync(
            UpdateNotificationSettingsRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка Telegram не меняет настройки напоминаний.");

        public Task<TelegramLinkResponse> CreateTelegramLinkAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка Telegram не проверяет выдачу кода.");

        public Task UnlinkTelegramAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка Telegram не проверяет отвязку.");
    }
}
