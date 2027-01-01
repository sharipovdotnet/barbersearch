using System.Text.Json;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Офлайн-сохранение личных данных: постановка в очередь, статус, подтверждение и возврат
/// серверных значений после удаления неотправленного изменения.
/// </summary>
/// <remarks>
/// Хранилище очереди настоящее, в памяти: проверяются постановка, слияние, ошибки и события
/// экрана, а не подделка <c>IOutbox</c>. Синхронизация подменена — экран только просит её, сам
/// движок проверяется отдельно. Кэш этапа 1 — настоящий <see cref="InMemoryLocalCache"/> под
/// настоящим <see cref="OfflineReader"/>.
/// </remarks>
public sealed class AccountProfileOutboxTests
{
    private const string AvatarUrl = "https://cdn.example.test/avatar.jpg";
    private const string UserEmail = "mobile-test@barbersearch.test";
    private const string SavedText = "Изменения сохранены.";
    private const string SaveFailedText = "Не удалось сохранить профиль.";
    private const string WaitingText = "Ожидает отправки";
    private const string SendingText = "Отправляется…";
    private const string NotSentText = "Не отправлено";
    private const string UsernamesRequiredText =
        "Укажите ровно одно из полей: Telegram или Max.";

    /// <summary>
    /// Владелец очереди и идентификатор профиля — один и тот же пользователь.
    /// </summary>
    private static readonly Guid OwnerId = Guid.Parse("9f000000-0000-4000-8000-0000000000a6");

    /// <summary>
    /// «Сейчас» экрана: срок жизни кэша и год служебных моментов проверяются без ожидания.
    /// </summary>
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SaveAsync_WithOutbox_EnqueuesProfileUpdateAndKeepsBaseline()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.FirstName = "  Анна  ";
        harness.ViewModel.LastName = "Клиентова ";
        harness.ViewModel.PhoneNumber = "   ";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        // В сеть не ходим: прямое сохранение подменено постановкой в очередь.
        Assert.Empty(harness.AccountApi.UpdateRequests);

        // Успех не показан до подтверждения сервером.
        Assert.Null(harness.ViewModel.Announcement);
        Assert.True(harness.ViewModel.HasPendingOperation);
        Assert.Equal(WaitingText, harness.ViewModel.PendingStatusText);
        Assert.False(harness.ViewModel.HasPendingFailure);

        // Форма и baseline равны новым значениям: «Отменить» вернёт к ним, а не к старым.
        Assert.Equal("Анна", harness.ViewModel.FirstName);
        Assert.Equal("Клиентова", harness.ViewModel.LastName);
        Assert.Equal(string.Empty, harness.ViewModel.PhoneNumber);
        Assert.False(harness.ViewModel.IsDirty);
        Assert.False(harness.ViewModel.CanSave);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationKind.ProfileUpdate, operation.Kind);
        Assert.Equal(OutboxEntityKeys.Profile, operation.EntityKey);
        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.False(string.IsNullOrEmpty(operation.IdempotencyKey));

        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal("Анна", payload!.FirstName);
        Assert.Equal("Клиентова", payload.LastName);
        Assert.Null(payload.PhoneNumber);

        // Аватар в payload не входит: движок подставляет его предварительным GET.
        Assert.False(operation.PayloadJson.Contains("avatar", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SaveAsync_WithOutbox_QueuesUsernameChanges()
    {
        var harness = new Harness();
        harness.AccountApi.Profile = () => Task.FromResult(ProfileOf(telegramUsername: "old_tg"));
        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.FirstName = "Анна";
        harness.ViewModel.TelegramUsername = "  @New_Tg  ";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal("new_tg", payload!.TelegramUsername);
        // MAX не трогали: null — «не менять», а не «стереть».
        Assert.Null(payload.MaxUsername);
        Assert.Equal("new_tg", harness.ViewModel.TelegramUsername);
        Assert.False(harness.ViewModel.IsDirty);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveAsync_WithOutbox_ClearsUsernameWithEmptyString(bool clearTelegram)
    {
        var harness = new Harness();
        harness.AccountApi.Profile = () => Task.FromResult(
            ProfileOf(telegramUsername: "old_tg", maxUsername: "old_max"));
        await harness.ViewModel.InitializeAsync();

        if (clearTelegram)
        {
            harness.ViewModel.TelegramUsername = "   ";
        }
        else
        {
            harness.ViewModel.MaxUsername = string.Empty;
        }

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(
            Assert.Single(await harness.Store.GetOperationsAsync(OwnerId)).PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);

        if (clearTelegram)
        {
            Assert.Equal(string.Empty, payload!.TelegramUsername);
            Assert.Null(payload.MaxUsername);
        }
        else
        {
            Assert.Null(payload!.TelegramUsername);
            Assert.Equal(string.Empty, payload.MaxUsername);
        }
    }

    [Fact]
    public async Task SaveAsync_WithOutbox_NoUsernames_DoesNotEnqueueAndShowsMessage()
    {
        var harness = new Harness();
        harness.AccountApi.Profile = () => Task.FromResult(
            ProfileOf(telegramUsername: null, maxUsername: null));
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(UsernamesRequiredText, harness.ViewModel.UsernamesError);
        Assert.True(harness.ViewModel.HasUsernamesError);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));
        Assert.Empty(harness.AccountApi.UpdateRequests);
    }

    [Fact]
    public async Task SaveAsync_WithOutbox_BothUsernames_DoesNotEnqueueAndShowsMessage()
    {
        var harness = new Harness();
        harness.AccountApi.Profile = () => Task.FromResult(
            ProfileOf(telegramUsername: "saved_tg", maxUsername: "saved_max"));
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(UsernamesRequiredText, harness.ViewModel.UsernamesError);
        Assert.True(harness.ViewModel.HasUsernamesError);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));
        Assert.Empty(harness.AccountApi.UpdateRequests);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_FailedUsernameRequired_ShowsCrossFieldMessage()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";
        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var failed = await harness.Store.MarkAsync(
            OwnerId,
            operation.Id,
            OutboxOperationStatus.Failed,
            400,
            "user.updateProfile.usernameRequired",
            ["user.updateProfile.usernameRequired"],
            nextAttemptAt: null,
            Now);

        Assert.NotNull(failed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        Assert.Equal(UsernamesRequiredText, harness.ViewModel.UsernamesError);
        Assert.True(harness.ViewModel.HasUsernamesError);
        Assert.False(harness.ViewModel.HasFormError);
        Assert.True(harness.ViewModel.HasPendingFailure);
    }

    [Fact]
    public async Task InitializeAsync_WithPendingUsernames_AppliesThemToForm()
    {
        var harness = new Harness();

        var enqueued = await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateProfile(
                "Ева",
                "Клиентова",
                "+79000000003",
                telegramUsername: "pending_tg",
                maxUsername: "pending_max"));
        Assert.Equal(OutboxOperationOutcome.Enqueued, enqueued.Outcome);

        await harness.ViewModel.InitializeAsync();

        Assert.Equal("pending_tg", harness.ViewModel.TelegramUsername);
        Assert.Equal("pending_max", harness.ViewModel.MaxUsername);
        Assert.False(harness.ViewModel.IsDirty);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveAsync_WithOutboxResave_KeepsUsernameIntent(bool useTelegram)
    {
        var harness = new Harness();
        harness.AccountApi.Profile = () => Task.FromResult(
            ProfileOf(
                telegramUsername: useTelegram ? "old_tg" : null,
                maxUsername: useTelegram ? null : "old_max"));
        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.FirstName = "Анна";

        if (useTelegram)
        {
            harness.ViewModel.TelegramUsername = "new_tg";
        }
        else
        {
            harness.ViewModel.MaxUsername = "new_max";
        }

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        // Первая операция ещё не подтверждена сервером; повторное сохранение сливается с ней,
        // но намерение по имени не должно превратиться в «не менять».
        harness.ViewModel.LastName = "Новая";
        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(
            Assert.Single(await harness.Store.GetOperationsAsync(OwnerId)).PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);

        if (useTelegram)
        {
            Assert.Equal("new_tg", payload!.TelegramUsername);
            Assert.Null(payload.MaxUsername);
        }
        else
        {
            Assert.Null(payload!.TelegramUsername);
            Assert.Equal("new_max", payload.MaxUsername);
        }
    }

    [Fact]
    public async Task EnqueueAsync_ProfileUpdateWithBaseVersion_PreservesVersionOnMerge()
    {
        var harness = new Harness();
        var version = Now.AddHours(-1);

        var first = await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateProfile("Анна", "Клиентова", null, version));
        var second = await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateProfile(
                "Ева",
                "Новая",
                "+79990000000",
                version.AddHours(1)));

        Assert.Equal(first.Operation!.Id, second.Operation!.Id);
        Assert.Equal(OutboxOperationOutcome.Enqueued, second.Outcome);

        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(
            second.Operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal("Ева", payload!.FirstName);
        Assert.Equal("Новая", payload.LastName);
        Assert.Equal("+79990000000", payload.PhoneNumber);
        Assert.Equal(version, payload.ExpectedUpdatedAt);

        var firstPayload = JsonSerializer.Deserialize<ProfileUpdatePayload>(
            first.Operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(firstPayload);
        Assert.Equal(version, firstPayload!.ExpectedUpdatedAt);
    }

    [Fact]
    public async Task InitializeAsync_WithPendingProfileUpdate_AppliesPendingValuesAndStatus()
    {
        var harness = new Harness();
        harness.AccountApi.Profile = () => Task.FromResult(ProfileOf(firstName: "Ева"));

        var enqueued = await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateProfile("Анна", "Клиентова", "+79991234567"));

        Assert.Equal(OutboxOperationOutcome.Enqueued, enqueued.Outcome);

        await harness.ViewModel.InitializeAsync();

        // Очередь новее кэша/сервера: форма показывает то, что ещё не отправлено.
        Assert.Equal("Анна", harness.ViewModel.FirstName);
        Assert.Equal("+79991234567", harness.ViewModel.PhoneNumber);
        Assert.True(harness.ViewModel.HasPendingOperation);
        Assert.Equal(WaitingText, harness.ViewModel.PendingStatusText);
        Assert.False(harness.ViewModel.IsDirty);
        Assert.False(harness.ViewModel.CanSave);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_InFlightProfileUpdate_ShowsSendingStatus()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";
        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var claimed = await harness.Store.ClaimAsync(OwnerId, operation.Id, Now.AddSeconds(1));

        Assert.NotNull(claimed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Enqueued, claimed!));

        Assert.Equal(SendingText, harness.ViewModel.PendingStatusText);
        Assert.True(harness.ViewModel.HasPendingOperation);
        Assert.False(harness.ViewModel.HasPendingFailure);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_Completed_ReloadsProfileAndShowsSaved()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";
        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var callsBefore = harness.AccountApi.ProfileCalls;

        // Сервер применил сохранение; строка очереди удалена после успеха.
        harness.AccountApi.Profile = () => Task.FromResult(ProfileOf(firstName: "Анна"));
        var snapshot = await harness.Store.CompleteAsync(OwnerId, operation.Id);

        Assert.NotNull(snapshot);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, snapshot!));

        Assert.False(harness.ViewModel.HasPendingOperation);
        Assert.Equal(string.Empty, harness.ViewModel.PendingStatusText);
        Assert.Equal(SavedText, harness.ViewModel.Announcement);
        Assert.Equal(callsBefore + 1, harness.AccountApi.ProfileCalls);
        Assert.Equal("Анна", harness.ViewModel.FirstName);
        Assert.False(harness.ViewModel.IsDirty);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_Failed_MapsFieldCodesAndShowsNotSent()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.LastName = "Другая";
        harness.ViewModel.PhoneNumber = "+79991234567";
        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var failed = await harness.Store.MarkAsync(
            OwnerId,
            operation.Id,
            OutboxOperationStatus.Failed,
            400,
            "user.updateProfile.lastName",
            ["user.updateProfile.lastName", "user.updateProfile.phoneNumber"],
            nextAttemptAt: null,
            Now);

        Assert.NotNull(failed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        // Сервер прислал оба поля: раскладываются оба, общий текст не подменяет их.
        Assert.Equal("Введите фамилию.", harness.ViewModel.LastNameError);
        Assert.True(harness.ViewModel.HasPhoneNumberError);
        Assert.False(harness.ViewModel.HasFormError);
        Assert.True(harness.ViewModel.HasPendingOperation);
        Assert.True(harness.ViewModel.HasPendingFailure);
        Assert.Equal(NotSentText, harness.ViewModel.PendingStatusText);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_FailedWithoutKnownField_ShowsSaveFailedText()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";
        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var failed = await harness.Store.MarkAsync(
            OwnerId,
            operation.Id,
            OutboxOperationStatus.Failed,
            403,
            "auth.forbidden",
            ["auth.forbidden"],
            nextAttemptAt: null,
            Now);

        Assert.NotNull(failed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        Assert.Equal(SaveFailedText, harness.ViewModel.FormError);
        Assert.False(harness.ViewModel.HasFirstNameError);
        Assert.False(harness.ViewModel.HasLastNameError);
        Assert.False(harness.ViewModel.HasPhoneNumberError);
        Assert.True(harness.ViewModel.HasPendingFailure);
    }

    [Fact]
    public async Task RetryPendingAsync_AfterFailure_ReturnsOperationToPendingWithSameKey()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";
        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var failed = await harness.Store.MarkAsync(
            OwnerId,
            operation.Id,
            OutboxOperationStatus.Failed,
            400,
            "user.updateProfile.lastName",
            ["user.updateProfile.lastName"],
            nextAttemptAt: null,
            Now);

        Assert.NotNull(failed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        Assert.True(harness.ViewModel.HasPendingFailure);

        await harness.ViewModel.RetryPendingCommand.ExecuteAsync(null);

        var retried = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(operation.Id, retried.Id);
        Assert.Equal(operation.IdempotencyKey, retried.IdempotencyKey);
        Assert.Equal(OutboxOperationStatus.Pending, retried.Status);
        Assert.False(harness.ViewModel.HasPendingFailure);
        Assert.Equal(WaitingText, harness.ViewModel.PendingStatusText);
        Assert.False(harness.ViewModel.HasLastNameError);
    }

    [Fact]
    public async Task DeletePendingAsync_AfterFailure_DeletesAndRestoresServerValues()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";
        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var failed = await harness.Store.MarkAsync(
            OwnerId,
            operation.Id,
            OutboxOperationStatus.Failed,
            400,
            "user.updateProfile.lastName",
            ["user.updateProfile.lastName"],
            nextAttemptAt: null,
            Now);

        Assert.NotNull(failed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        // Человек успел дописать в форме: удаление всё равно возвращает серверные значения.
        harness.ViewModel.FirstName = "Черновик";
        Assert.True(harness.ViewModel.IsDirty);

        var callsBefore = harness.AccountApi.ProfileCalls;

        await harness.ViewModel.DeletePendingCommand.ExecuteAsync(null);

        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));
        Assert.Equal(callsBefore + 1, harness.AccountApi.ProfileCalls);
        Assert.False(harness.ViewModel.HasPendingOperation);
        Assert.False(harness.ViewModel.HasPendingFailure);
        Assert.Equal("Ева", harness.ViewModel.FirstName);
        Assert.Equal("Клиентова", harness.ViewModel.LastName);
        Assert.Equal("+79000000003", harness.ViewModel.PhoneNumber);
        Assert.False(harness.ViewModel.IsDirty);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task SaveAsync_WithOutboxAndOfflineReader_DoesNotCachePendingAndRefreshesAfterCompleted()
    {
        var harness = new Harness(withOfflineReader: true);
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";
        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        // Кэш этапа 1 держит только подтверждённый сервером профиль.
        var pendingEntry = await harness.Cache.ReadAsync<MyProfileResponse>(
            CacheKeys.User(CacheKeys.Me));

        Assert.NotNull(pendingEntry);
        Assert.Equal("Ева", pendingEntry!.Value.FirstName);
        Assert.Null(harness.ViewModel.Announcement);
        Assert.True(harness.ViewModel.HasPendingOperation);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        harness.AccountApi.Profile = () => Task.FromResult(ProfileOf(firstName: "Анна"));
        var snapshot = await harness.Store.CompleteAsync(OwnerId, operation.Id);

        Assert.NotNull(snapshot);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, snapshot!));

        // Подтверждённое событие и штатное чтение обновляют кэш этапа 1.
        var savedEntry = await harness.Cache.ReadAsync<MyProfileResponse>(
            CacheKeys.User(CacheKeys.Me));

        Assert.NotNull(savedEntry);
        Assert.Equal("Анна", savedEntry!.Value.FirstName);
        Assert.Equal(SavedText, harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task SaveAsync_WithoutOutbox_UsesDirectUpdateAndShowsSaved()
    {
        var harness = new Harness(withOutbox: false);
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.AccountApi.UpdateRequests);

        Assert.Equal("Анна", request.FirstName);
        Assert.Equal(AvatarUrl, request.AvatarUrl);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));
        Assert.Equal(SavedText, harness.ViewModel.Announcement);
        Assert.False(harness.ViewModel.HasPendingOperation);
    }

    private static MyProfileResponse ProfileOf(
        string firstName = "Ева",
        string lastName = "Клиентова",
        string? phoneNumber = "+79000000003",
        string? telegramUsername = "saved_tg",
        string? maxUsername = null) =>
        new(
            OwnerId,
            UserEmail,
            firstName,
            lastName,
            phoneNumber,
            AvatarUrl,
            UserRole.Customer,
            null,
            true,
            false,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            null,
            false,
            PhotoModerationStatus.Approved,
            null,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            TelegramUsername: telegramUsername,
            IsTelegramUsernameVerified: false,
            MaxUsername: maxUsername);

    /// <summary>
    /// Тело сохранения профиля: все четыре поля уходят в <c>PUT</c> прямого пути.
    /// </summary>
    private sealed record UpdateRequest(
        Guid UserId,
        string FirstName,
        string LastName,
        string? PhoneNumber,
        string? AvatarUrl,
        string? TelegramUsername,
        string? MaxUsername);

    /// <summary>
    /// Собранный экран: очередь в памяти, настоящий ридер поверх кэша и фальшивый API.
    /// </summary>
    private sealed class Harness
    {
        public Harness(bool withOutbox = true, bool withOfflineReader = false)
        {
            Clock = new FixedTimeProvider(Now);
            Cache = new InMemoryLocalCache(Clock);
            Connectivity = new FakeConnectivity();
            Store = new InMemoryOutboxStore();
            Events = new OutboxEvents();
            Sync = new FakeSync();
            Outbox = new OutboxService(
                Store,
                new FixedOwnerProvider(OwnerId),
                Events,
                Sync,
                Clock);

            TokenStore = new FakeTokenStore
            {
                Tokens = new StoredTokens("access-1", "refresh-1"),
            };
            Session = new TokenSession(TokenStore);

            var reader = withOfflineReader
                ? new OfflineReader(Cache, Connectivity, Clock)
                : null;

            ViewModel = new AccountProfileViewModel(
                AccountApi,
                Session,
                Clock,
                offline: reader,
                outbox: withOutbox ? Outbox : null,
                outboxSync: withOutbox ? Sync : null);
        }

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public FakeConnectivity Connectivity { get; }

        public InMemoryOutboxStore Store { get; }

        public OutboxEvents Events { get; }

        public FakeSync Sync { get; }

        public OutboxService Outbox { get; }

        public FakeTokenStore TokenStore { get; }

        public TokenSession Session { get; }

        public FakeAccountApi AccountApi { get; } = new();

        public AccountProfileViewModel ViewModel { get; }
    }

    /// <summary>
    /// «Сейчас» экрана с возможностью сдвинуть время.
    /// </summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>
    /// Владелец очереди, заданный тестом.
    /// </summary>
    private sealed class FixedOwnerProvider(Guid? ownerId) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ownerId);
    }

    /// <summary>
    /// Движок, который только запоминает запрошенные триггеры.
    /// </summary>
    private sealed class FakeSync : IOutboxSync
    {
        public List<OutboxSyncTrigger> Triggers { get; } = [];

        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default)
        {
            Triggers.Add(trigger);

            return Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));
        }

        public void RequestSync(OutboxSyncTrigger trigger) => Triggers.Add(trigger);
    }

    /// <summary>
    /// Сетевая подсказка, которой управляет тест.
    /// </summary>
    private sealed class FakeConnectivity : IConnectivity
    {
        private bool _isOnline = true;

        public bool IsOnline
        {
            get => _isOnline;
            set
            {
                if (_isOnline == value)
                {
                    return;
                }

                _isOnline = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public event EventHandler? Changed;
    }

    /// <summary>
    /// Подменённый клиент аккаунта: запоминает тела запросов и позволяет задать отказ.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public int ProfileCalls { get; private set; }

        public Func<Task<MyProfileResponse>> Profile { get; set; } =
            () => Task.FromResult(ProfileOf());

        public Func<Task> Update { get; set; } = () => Task.CompletedTask;

        public Func<Task> EmailChange { get; set; } = () => Task.CompletedTask;

        public List<UpdateRequest> UpdateRequests { get; } = [];

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран личных данных не проверяет сессию через /auth/me.");

        public Task<MyProfileResponse> GetMyProfileAsync(CancellationToken cancellationToken = default)
        {
            ProfileCalls++;

            return Profile();
        }

        public Task UpdateProfileAsync(
            Guid userId,
            string firstName,
            string lastName,
            string? phoneNumber,
            string? avatarUrl,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null,
            string? telegramUsername = null,
            string? maxUsername = null)
        {
            UpdateRequests.Add(new UpdateRequest(
                userId,
                firstName,
                lastName,
                phoneNumber,
                avatarUrl,
                telegramUsername,
                maxUsername));

            return Update();
        }

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран личных данных не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            EmailChange();

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран личных данных не отправляет письмо подтверждения.");
    }

    /// <summary>
    /// Подменённое хранилище пары токенов.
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
