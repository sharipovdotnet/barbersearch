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
/// Конфликт правки личных данных: статус «Нужно решить», «Решить» и режим «Изменить»,
/// сохраняющий payload через резолвер вместо обычной постановки.
/// </summary>
public sealed class AccountProfileConflictTests
{
    private const string AvatarUrl = "https://cdn.example.test/avatar.jpg";
    private const string UserEmail = "mobile-test@barbersearch.test";
    private const string WaitingText = "Ожидает отправки";
    private const string NeedsDecisionText = "Нужно решить";
    private const string NotSentText = "Не отправлено";
    private const string ConflictFailedText = "Изменение не отправлено из-за конфликта.";
    private const string MissingConflictText = "Нет изменений, требующих решения.";
    private const string UsernamesRequiredText =
        "Укажите ровно одно из полей: Telegram или Max.";

    private static readonly Guid OwnerId = Guid.Parse("9f000000-0000-4000-8000-0000000000c3");
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Version = Now.AddHours(-2);
    private static readonly DateTimeOffset ConflictVersion = Now.AddHours(-1);

    [Fact]
    public async Task OnOutboxChangedAsync_Conflict_ShowsNeedsDecisionAndRaisesResolve()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();
        var (operation, _) = await CreateConflictAsync(harness);

        var conflicted = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Conflict, conflicted));

        Assert.True(harness.ViewModel.HasPendingOperation);
        Assert.True(harness.ViewModel.HasPendingConflict);
        Assert.False(harness.ViewModel.HasPendingFailure);
        Assert.Equal(NeedsDecisionText, harness.ViewModel.PendingStatusText);

        // Пока конфликт не решён, обычное сохранение поверх него запрещено.
        harness.ViewModel.FirstName = "Черновик";
        Assert.False(harness.ViewModel.CanSave);

        Guid? requested = null;
        harness.ViewModel.ResolveConflictRequested += (_, id) => requested = id;
        harness.ViewModel.ResolveConflictCommand.Execute(null);

        Assert.Equal(operation.Id, requested);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_Failed_KeepsOldStatusAndButtons()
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
        Assert.False(harness.ViewModel.HasPendingConflict);
        Assert.Equal(NotSentText, harness.ViewModel.PendingStatusText);

        Guid? requested = null;
        harness.ViewModel.ResolveConflictRequested += (_, id) => requested = id;
        harness.ViewModel.ResolveConflictCommand.Execute(null);

        Assert.Null(requested);
    }

    [Fact]
    public async Task InitializeConflictAsync_ConflictOperation_FillsFieldsFromPayload()
    {
        var harness = new Harness();
        var (operation, _) = await CreateConflictAsync(
            harness,
            firstName: "Анна",
            lastName: "Клиентова",
            phoneNumber: "+79991234567");

        await harness.ViewModel.InitializeConflictAsync(operation.Id);

        Assert.True(harness.ViewModel.IsConflictMode);
        Assert.Equal("Анна", harness.ViewModel.FirstName);
        Assert.Equal("Клиентова", harness.ViewModel.LastName);
        Assert.Equal("+79991234567", harness.ViewModel.PhoneNumber);
        Assert.True(harness.ViewModel.HasPendingConflict);
        Assert.False(harness.ViewModel.IsDirty);
        Assert.Equal(NeedsDecisionText, harness.ViewModel.PendingStatusText);
    }

    [Fact]
    public async Task InitializeConflictAsync_ConflictOperation_FillsUsernamesFromPayload()
    {
        var harness = new Harness();
        var (operation, _) = await CreateConflictAsync(
            harness,
            telegramUsername: "pending_tg",
            maxUsername: "pending_max");

        await harness.ViewModel.InitializeConflictAsync(operation.Id);

        Assert.Equal("pending_tg", harness.ViewModel.TelegramUsername);
        Assert.Equal("pending_max", harness.ViewModel.MaxUsername);
        Assert.False(harness.ViewModel.IsDirty);
    }

    [Fact]
    public async Task SaveAsync_ConflictMode_EditsThroughResolverAndCloses()
    {
        var resolver = new FakeConflictResolver();
        var harness = new Harness(resolver: resolver);
        var (operation, _) = await CreateConflictAsync(
            harness,
            firstName: "Анна",
            lastName: "Клиентова",
            phoneNumber: "+79991234567");

        await harness.ViewModel.InitializeConflictAsync(operation.Id);
        harness.ViewModel.FirstName = "Новое";

        var resolved = false;
        harness.ViewModel.ConflictResolved += (_, _) => resolved = true;

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.True(resolved);
        Assert.Empty(harness.AccountApi.UpdateRequests);

        var call = Assert.Single(resolver.EditCalls);
        Assert.Equal(operation.Id, call.OperationId);

        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(call.PayloadJson, ApiJson.Options);
        Assert.NotNull(payload);
        Assert.Equal("Новое", payload!.FirstName);
        Assert.Equal("Клиентова", payload.LastName);
        Assert.Equal("+79991234567", payload.PhoneNumber);

        // Обычная постановка не создала вторую строку.
        Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task SaveAsync_ConflictMode_UntouchedPendingUsername_IsPreserved()
    {
        var resolver = new FakeConflictResolver();
        var harness = new Harness(resolver: resolver);
        var (operation, _) = await CreateConflictAsync(harness, telegramUsername: "pending_tg");

        await harness.ViewModel.InitializeConflictAsync(operation.Id);
        harness.ViewModel.FirstName = "Новое";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(
            Assert.Single(resolver.EditCalls).PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal("pending_tg", payload!.TelegramUsername);
        Assert.Null(payload.MaxUsername);
    }

    [Fact]
    public async Task SaveAsync_ConflictMode_UsernameChange_IsSaved()
    {
        var resolver = new FakeConflictResolver();
        var harness = new Harness(resolver: resolver);
        var (operation, _) = await CreateConflictAsync(harness, telegramUsername: "pending_tg");

        await harness.ViewModel.InitializeConflictAsync(operation.Id);
        harness.ViewModel.TelegramUsername = "  @New_Tg  ";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(
            Assert.Single(resolver.EditCalls).PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal("new_tg", payload!.TelegramUsername);
    }

    [Fact]
    public async Task SaveAsync_ConflictMode_WithRealResolver_RewritesVersionAndReturnsPending()
    {
        var harness = new Harness(useRealResolver: true);
        var (operation, _) = await CreateConflictAsync(harness);

        await harness.ViewModel.InitializeConflictAsync(operation.Id);
        harness.ViewModel.FirstName = "Новое";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var stored = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(operation.Id, stored.Id);
        Assert.Equal(operation.IdempotencyKey, stored.IdempotencyKey);
        Assert.Equal(OutboxOperationStatus.Pending, stored.Status);

        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(stored.PayloadJson, ApiJson.Options);
        Assert.NotNull(payload);
        Assert.Equal("Новое", payload!.FirstName);
        Assert.Equal(ConflictVersion, payload.ExpectedUpdatedAt);
        Assert.Empty(harness.AccountApi.UpdateRequests);
    }

    [Fact]
    public async Task SaveAsync_ConflictMode_InvalidField_StaysAndDoesNotCallResolver()
    {
        var resolver = new FakeConflictResolver();
        var harness = new Harness(resolver: resolver);
        var (operation, _) = await CreateConflictAsync(harness);

        await harness.ViewModel.InitializeConflictAsync(operation.Id);
        harness.ViewModel.FirstName = "  ";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.HasFirstNameError);
        Assert.Empty(resolver.EditCalls);
        Assert.Equal(OutboxOperationStatus.Conflict, Assert.Single(
            await harness.Store.GetOperationsAsync(OwnerId)).Status);
    }

    [Fact]
    public async Task SaveAsync_ConflictMode_BothUsernames_StaysAndDoesNotCallResolver()
    {
        var resolver = new FakeConflictResolver();
        var harness = new Harness(resolver: resolver);
        var (operation, _) = await CreateConflictAsync(
            harness,
            telegramUsername: "pending_tg",
            maxUsername: "pending_max");

        await harness.ViewModel.InitializeConflictAsync(operation.Id);
        harness.ViewModel.FirstName = "Новое";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(UsernamesRequiredText, harness.ViewModel.UsernamesError);
        Assert.True(harness.ViewModel.HasUsernamesError);
        Assert.Empty(resolver.EditCalls);
        Assert.Equal(OutboxOperationStatus.Conflict, Assert.Single(
            await harness.Store.GetOperationsAsync(OwnerId)).Status);
    }

    [Fact]
    public async Task InitializeConflictAsync_MissingOperation_ShowsErrorAndBlocksSave()
    {
        var harness = new Harness();
        await harness.ViewModel.InitializeAsync();

        await harness.ViewModel.InitializeConflictAsync(Guid.NewGuid());

        Assert.True(harness.ViewModel.IsConflictMode);
        Assert.True(harness.ViewModel.HasFormError);
        Assert.Equal(MissingConflictText, harness.ViewModel.FormError);

        harness.ViewModel.FirstName = "Новое";
        Assert.False(harness.ViewModel.CanSave);
    }

    [Fact]
    public async Task InitializeConflictAsync_NotConflictOperation_ShowsErrorAndBlocksSave()
    {
        var resolver = new FakeConflictResolver();
        var harness = new Harness(resolver: resolver);
        await harness.ViewModel.InitializeAsync();

        var enqueued = await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateProfile("Анна", "Клиентова", null, Version));
        Assert.Equal(OutboxOperationOutcome.Enqueued, enqueued.Outcome);

        await harness.ViewModel.InitializeConflictAsync(enqueued.Operation!.Id);

        Assert.True(harness.ViewModel.HasFormError);

        harness.ViewModel.FirstName = "Новое";
        Assert.False(harness.ViewModel.CanSave);
        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Empty(resolver.EditCalls);
        Assert.Equal(OutboxOperationStatus.Pending, Assert.Single(
            await harness.Store.GetOperationsAsync(OwnerId)).Status);
    }

    [Fact]
    public async Task SaveAsync_ConflictMode_ResolverReturnsFalse_ShowsErrorAndKeepsConflict()
    {
        var resolver = new FakeConflictResolver { Result = false };
        var harness = new Harness(resolver: resolver);
        var (operation, _) = await CreateConflictAsync(harness);

        await harness.ViewModel.InitializeConflictAsync(operation.Id);
        harness.ViewModel.FirstName = "Новое";

        var resolved = false;
        harness.ViewModel.ConflictResolved += (_, _) => resolved = true;

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.False(resolved);
        Assert.Equal(ConflictFailedText, harness.ViewModel.FormError);
        Assert.Equal(OutboxOperationStatus.Conflict, Assert.Single(
            await harness.Store.GetOperationsAsync(OwnerId)).Status);
    }

    [Fact]
    public async Task SaveAsync_ConflictMode_ResolverThrows_ShowsErrorWithoutCrashing()
    {
        var resolver = new FakeConflictResolver
        {
            ExceptionToThrow = new InvalidOperationException("resolver failed"),
        };
        var harness = new Harness(resolver: resolver);
        var (operation, _) = await CreateConflictAsync(harness);

        await harness.ViewModel.InitializeConflictAsync(operation.Id);
        harness.ViewModel.FirstName = "Новое";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(ConflictFailedText, harness.ViewModel.FormError);
        Assert.False(harness.ViewModel.IsSaving);
        Assert.Equal(OutboxOperationStatus.Conflict, Assert.Single(
            await harness.Store.GetOperationsAsync(OwnerId)).Status);
    }

    [Fact]
    public async Task SaveAsync_NormalMode_EnqueuesAndNeverCallsResolver()
    {
        var resolver = new FakeConflictResolver();
        var harness = new Harness(resolver: resolver);
        await harness.ViewModel.InitializeAsync();
        harness.ViewModel.FirstName = "Анна";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Empty(resolver.EditCalls);
        Assert.Empty(harness.AccountApi.UpdateRequests);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationKind.ProfileUpdate, operation.Kind);
        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Equal(WaitingText, harness.ViewModel.PendingStatusText);

        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(operation.PayloadJson, ApiJson.Options);
        Assert.NotNull(payload);
        Assert.Equal(Version, payload!.ExpectedUpdatedAt);
    }

    private static async Task<(OutboxOperation Operation, OutboxConflict Conflict)> CreateConflictAsync(
        Harness harness,
        string firstName = "Анна",
        string lastName = "Клиентова",
        string? phoneNumber = "+79991234567",
        string? telegramUsername = null,
        string? maxUsername = null)
    {
        var enqueued = await harness.Outbox.EnqueueAsync(
            OutboxOperations.UpdateProfile(
                firstName,
                lastName,
                phoneNumber,
                Version,
                telegramUsername,
                maxUsername));

        Assert.Equal(OutboxOperationOutcome.Enqueued, enqueued.Outcome);

        var operation = enqueued.Operation!;
        var claimed = await harness.Store.ClaimAsync(OwnerId, operation.Id, Now);

        Assert.NotNull(claimed);

        var conflict = new OutboxConflict(
            "user.update.concurrencyConflict",
            "profile",
            OwnerId,
            ConflictVersion,
            false,
            "{}");
        var conflicted = await harness.Store.MarkConflictAsync(
            OwnerId,
            operation.Id,
            conflict,
            409,
            "user.update.concurrencyConflict",
            ["user.update.concurrencyConflict"],
            Now);

        Assert.NotNull(conflicted);

        return (conflicted!, conflict);
    }

    private static MyProfileResponse ProfileOf(DateTimeOffset updatedAt) =>
        new(
            OwnerId,
            UserEmail,
            "Ева",
            "Клиентова",
            "+79000000003",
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
            updatedAt,
            TelegramUsername: "saved_tg",
            IsTelegramUsernameVerified: false,
            MaxUsername: null);

    /// <summary>
    /// Собранный экран: сессия с парой, настоящий outbox в памяти и фальшивый API.
    /// </summary>
    private sealed class Harness
    {
        public Harness(
            FakeConflictResolver? resolver = null,
            bool useRealResolver = false)
        {
            Clock = new FixedTimeProvider(Now);
            Store = new InMemoryOutboxStore();
            Events = new OutboxEvents();
            Sync = new FakeSync();
            OwnerProvider = new FixedOwnerProvider(OwnerId);
            Outbox = new OutboxService(Store, OwnerProvider, Events, Sync, Clock);

            TokenStore = new FakeTokenStore
            {
                Tokens = new StoredTokens("access-1", "refresh-1"),
            };
            Session = new TokenSession(TokenStore);

            ConflictResolver = resolver is not null
                ? resolver
                : (useRealResolver
                    ? new OutboxConflictResolver(Store, OwnerProvider, Events, Sync, Clock)
                    : null);

            ViewModel = new AccountProfileViewModel(
                AccountApi,
                Session,
                Clock,
                outbox: Outbox,
                outboxSync: Sync,
                conflictResolver: ConflictResolver);
        }

        public FixedTimeProvider Clock { get; }

        public InMemoryOutboxStore Store { get; }

        public OutboxEvents Events { get; }

        public FakeSync Sync { get; }

        public FixedOwnerProvider OwnerProvider { get; }

        public OutboxService Outbox { get; }

        public FakeTokenStore TokenStore { get; }

        public TokenSession Session { get; }

        public IOutboxConflictResolver? ConflictResolver { get; }

        public FakeAccountApi AccountApi { get; } = new();

        public AccountProfileViewModel ViewModel { get; }
    }

    private sealed class FakeConflictResolver : IOutboxConflictResolver
    {
        public List<Guid> RetryCalls { get; } = [];

        public List<EditCall> EditCalls { get; } = [];

        public bool Result { get; set; } = true;

        public Exception? ExceptionToThrow { get; set; }

        public Task<bool> RetryMineAsync(
            Guid operationId,
            CancellationToken cancellationToken = default)
        {
            if (ExceptionToThrow is not null)
            {
                throw ExceptionToThrow;
            }

            RetryCalls.Add(operationId);

            return Task.FromResult(Result);
        }

        public Task<bool> EditAndRetryAsync(
            Guid operationId,
            string payloadJson,
            CancellationToken cancellationToken = default)
        {
            if (ExceptionToThrow is not null)
            {
                throw ExceptionToThrow;
            }

            EditCalls.Add(new EditCall(operationId, payloadJson));

            return Task.FromResult(Result);
        }
    }

    private sealed record EditCall(Guid OperationId, string PayloadJson);

    private sealed record UpdateRequest(
        Guid UserId,
        string FirstName,
        string LastName,
        string? PhoneNumber,
        string? AvatarUrl,
        DateTimeOffset? ExpectedUpdatedAt,
        string? TelegramUsername,
        string? MaxUsername);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FixedOwnerProvider(Guid? ownerId) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ownerId);
    }

    private sealed class FakeSync : IOutboxSync
    {
        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));

        public void RequestSync(OutboxSyncTrigger trigger)
        {
        }
    }

    private sealed class FakeAccountApi : IAccountApi
    {
        public List<UpdateRequest> UpdateRequests { get; } = [];

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран личных данных не проверяет сессию через /auth/me.");

        public Task<MyProfileResponse> GetMyProfileAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ProfileOf(Version));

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
            UpdateRequests.Add(
                new UpdateRequest(
                    userId,
                    firstName,
                    lastName,
                    phoneNumber,
                    avatarUrl,
                    expectedUpdatedAt,
                    telegramUsername,
                    maxUsername));

            return Task.CompletedTask;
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
            Task.CompletedTask;

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран личных данных не отправляет письмо подтверждения.");
    }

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
