using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Политика быстрого входа на настоящем <see cref="QuickSignInService"/> и общих фейках
/// <see cref="QuickSignInRig"/>.
/// </summary>
/// <remarks>
/// Запечатанная сессия — это не «диалог поверх открытого аккаунта»: пока блоб на месте,
/// обычное хранилище и <see cref="TokenSession"/> пусты, поэтому перезапуск проверяется новыми
/// <see cref="TokenSession"/> и <see cref="QuickSignInService"/> над теми же хранилищами.
/// </remarks>
public sealed class QuickSignInServiceTests
{
    private const string Email = "person@example.com";
    private const string Name = "Анна";

    [Fact]
    public async Task EnableAsync_WithSession_SealsPairErasesOrdinaryStoreAndWritesSettings()
    {
        var rig = new QuickSignInRig();
        await rig.SignInAsync();
        Assert.NotNull(rig.Store.Ordinary);

        var enabled = await rig.Service.EnableAsync($"  {Email} ", $" {Name} ");

        Assert.True(enabled);
        Assert.Equal(1, rig.Keys.CreateCalls);
        Assert.Equal(1, rig.Store.SaveSealedCalls);
        Assert.Equal(new StoredTokens("access-1", "refresh-1"), rig.Store.Sealed);
        Assert.Null(rig.Store.Ordinary);
        Assert.True(rig.Settings.Settings.Enabled);
        Assert.Equal(Email, rig.Settings.Settings.Email);
        Assert.Equal(Name, rig.Settings.Settings.DisplayName);
        Assert.Equal(0, rig.Settings.Settings.FailedAttempts);
        Assert.False(rig.Settings.Settings.BlockedNotice);
        Assert.True(rig.Service.IsEnabled);
        Assert.True(rig.Service.HasSealedSession);
        Assert.Equal(Email, rig.Service.HintEmail);
        Assert.Equal(Name, rig.Service.HintName);
    }

    [Fact]
    public async Task EnableAsync_WithoutSession_RefusesAndLeavesSettingsUntouched()
    {
        var rig = new QuickSignInRig();

        var enabled = await rig.Service.EnableAsync(Email, Name);

        Assert.False(enabled);
        Assert.Equal(0, rig.Settings.Writes);
        Assert.Equal(0, rig.Keys.CreateCalls);
        Assert.Equal(0, rig.Store.SaveSealedCalls);
        Assert.False(rig.Service.IsEnabled);
        Assert.False(rig.Service.HasSealedSession);
    }

    [Fact]
    public async Task EnableAsync_NothingEnrolled_RefusesWithoutCreatingKey()
    {
        var rig = new QuickSignInRig();
        await rig.SignInAsync();
        rig.Keys.Availability = SessionKeyAvailability.NothingEnrolled;

        var enabled = await rig.Service.EnableAsync(Email, Name);

        Assert.False(enabled);
        Assert.Equal(0, rig.Settings.Writes);
        Assert.Equal(1, rig.Keys.CheckCalls);
        Assert.Equal(0, rig.Keys.CreateCalls);
        Assert.Equal(0, rig.Store.SaveSealedCalls);
        Assert.Null(rig.Store.Sealed);
        Assert.False(rig.Service.HasSealedSession);
    }

    [Fact]
    public async Task UnlockAsync_Success_AdoptsPairRaisesSessionStartedAndResetsCounter()
    {
        var rig = new QuickSignInRig();
        await rig.EnableAsync();
        using var restart = await SimulatedRestart.StartAsync(rig);
        var started = 0;
        restart.Session.SessionStarted += (_, _) => started++;
        Assert.False(restart.Session.IsAuthenticated);

        var unlocked = await restart.Service.UnlockAsync();

        Assert.True(unlocked);
        Assert.True(restart.Session.IsAuthenticated);
        Assert.Equal("access-1", restart.Session.AccessToken);
        Assert.Equal("refresh-1", restart.Session.RefreshToken);
        Assert.Equal(1, started);
        Assert.Equal(0, rig.Settings.Settings.FailedAttempts);
        Assert.Equal(QuickSignInPolicy.MaxAttempts, restart.Service.AttemptsLeft);
        Assert.True(restart.Service.HasSealedSession);
    }

    [Fact]
    public async Task UnlockAsync_FirstAndSecondFailures_CountDownButKeepBlob()
    {
        var rig = new QuickSignInRig();
        await rig.EnableAsync();
        using var restart = await SimulatedRestart.StartAsync(rig);
        rig.Store.ReadFailure = SealedReadFailure.Failed;

        var first = await restart.Service.UnlockAsync();

        Assert.False(first);
        Assert.Equal(2, restart.Service.AttemptsLeft);
        Assert.Equal(1, rig.Settings.Settings.FailedAttempts);
        Assert.True(restart.Service.HasSealedSession);
        Assert.Equal(0, rig.Store.DeleteSealedCalls);

        var second = await restart.Service.UnlockAsync();

        Assert.False(second);
        Assert.Equal(1, restart.Service.AttemptsLeft);
        Assert.Equal(2, rig.Settings.Settings.FailedAttempts);
        Assert.True(restart.Service.HasSealedSession);
        Assert.Equal(0, rig.Store.DeleteSealedCalls);
        Assert.NotNull(rig.Store.Sealed);
        Assert.False(restart.Session.IsAuthenticated);
    }

    [Fact]
    public async Task UnlockAsync_ThirdFailure_DropsBindingAndStopsReadingKey()
    {
        var rig = new QuickSignInRig();
        await rig.EnableAsync();
        using var restart = await SimulatedRestart.StartAsync(rig);
        rig.Store.ReadFailure = SealedReadFailure.Failed;

        await restart.Service.UnlockAsync();
        await restart.Service.UnlockAsync();
        var third = await restart.Service.UnlockAsync();

        Assert.False(third);
        Assert.False(restart.Service.IsEnabled);
        Assert.False(restart.Service.HasSealedSession);
        Assert.True(restart.Service.BlockedNotice);
        Assert.Equal(0, rig.Settings.Settings.FailedAttempts);
        Assert.True(rig.Settings.Settings.BlockedNotice);
        Assert.False(rig.Settings.Settings.Enabled);
        Assert.Null(rig.Store.Sealed);
        Assert.Equal(1, rig.Store.DeleteSealedCalls);
        Assert.False(restart.Session.IsAuthenticated);

        // Привязки больше нет: следующая попытка не должна даже просить платформенный ключ.
        var getCalls = rig.Keys.GetCalls;
        var readCalls = rig.Store.ReadSealedCalls;

        var afterBlock = await restart.Service.UnlockAsync();

        Assert.False(afterBlock);
        Assert.Equal(getCalls, rig.Keys.GetCalls);
        Assert.Equal(readCalls, rig.Store.ReadSealedCalls);
    }

    [Fact]
    public async Task UnlockAsync_SuccessAfterFailure_ResetsCounter()
    {
        var rig = new QuickSignInRig();
        await rig.EnableAsync();
        using var restart = await SimulatedRestart.StartAsync(rig);
        rig.Store.ReadFailure = SealedReadFailure.Failed;
        Assert.False(await restart.Service.UnlockAsync());
        Assert.Equal(2, restart.Service.AttemptsLeft);

        rig.Store.ReadFailure = SealedReadFailure.None;
        var unlocked = await restart.Service.UnlockAsync();

        Assert.True(unlocked);
        Assert.Equal(0, rig.Settings.Settings.FailedAttempts);
        Assert.Equal(QuickSignInPolicy.MaxAttempts, restart.Service.AttemptsLeft);
        Assert.True(restart.Session.IsAuthenticated);
    }

    [Fact]
    public async Task UnlockAsync_Denied_DoesNotChangeCounter()
    {
        var rig = new QuickSignInRig();
        await rig.EnableAsync();
        using var restart = await SimulatedRestart.StartAsync(rig);

        // Отказ по негативной кнопке и системная отмена — один и тот же SealedReadFailure.Denied.
        rig.Store.ReadFailure = SealedReadFailure.Denied;

        var unlocked = await restart.Service.UnlockAsync();

        Assert.False(unlocked);
        Assert.Equal(0, rig.Settings.Settings.FailedAttempts);
        Assert.Equal(QuickSignInPolicy.MaxAttempts, restart.Service.AttemptsLeft);
        Assert.True(restart.Service.HasSealedSession);
        Assert.Equal(0, rig.Store.DeleteSealedCalls);
        Assert.False(restart.Session.IsAuthenticated);
    }

    [Fact]
    public async Task UnlockAsync_LockedOut_CountsAttempt()
    {
        var rig = new QuickSignInRig();
        await rig.EnableAsync();
        using var restart = await SimulatedRestart.StartAsync(rig);
        rig.Store.ReadFailure = SealedReadFailure.LockedOut;

        var unlocked = await restart.Service.UnlockAsync();

        Assert.False(unlocked);
        Assert.Equal(1, rig.Settings.Settings.FailedAttempts);
        Assert.Equal(2, restart.Service.AttemptsLeft);
        Assert.True(restart.Service.HasSealedSession);
        Assert.NotNull(restart.Service.UnlockError);
    }

    [Fact]
    public async Task DisableAsync_WithUnlockedKey_ReturnsPairToOrdinaryStore()
    {
        var rig = new QuickSignInRig();
        await rig.EnableAsync();
        Assert.True(rig.Service.HasSealedSession);

        var disabled = await rig.Service.DisableAsync();

        Assert.True(disabled);
        Assert.False(rig.Service.IsEnabled);
        Assert.False(rig.Service.HasSealedSession);
        Assert.Equal(new StoredTokens("access-1", "refresh-1"), rig.Store.Ordinary);
        Assert.Null(rig.Store.Sealed);
        Assert.Equal(1, rig.Store.DeleteSealedCalls);

        var readBack = await rig.Store.ReadAsync();

        Assert.Equal(new StoredTokens("access-1", "refresh-1"), readBack);
    }

    [Fact]
    public async Task DisableAsync_Denied_LeavesEverythingAsItWas()
    {
        var rig = new QuickSignInRig();
        await rig.EnableAsync();
        var writes = rig.Settings.Writes;
        rig.Store.ReadFailure = SealedReadFailure.Denied;

        var disabled = await rig.Service.DisableAsync();

        Assert.False(disabled);
        Assert.Equal(writes, rig.Settings.Writes);
        Assert.True(rig.Settings.Settings.Enabled);
        Assert.Equal(Email, rig.Settings.Settings.Email);
        Assert.True(rig.Service.HasSealedSession);
        Assert.NotNull(rig.Store.Sealed);
        Assert.Null(rig.Store.Ordinary);
        Assert.Equal(0, rig.Store.DeleteSealedCalls);
    }

    [Fact]
    public async Task ForgetAsync_RemovesBlobAndSettingsButKeepsSession()
    {
        var rig = new QuickSignInRig();
        await rig.EnableAsync();
        var ended = 0;
        rig.Session.SessionEnded += (_, _) => ended++;

        await rig.Service.ForgetAsync();

        Assert.Equal(1, rig.Store.DeleteSealedCalls);
        Assert.Null(rig.Store.Sealed);
        Assert.Equal(new QuickSignInSettings(), rig.Settings.Settings);
        Assert.False(rig.Service.IsEnabled);
        Assert.False(rig.Service.HasSealedSession);
        Assert.True(rig.Session.IsAuthenticated);
        Assert.Equal("access-1", rig.Session.AccessToken);
        Assert.Equal(0, ended);
    }

    [Fact]
    public async Task Logout_ClearAndForget_EmptiesStoresAndRaisesSessionEnded()
    {
        var rig = new QuickSignInRig();
        await rig.EnableAsync();
        var ended = 0;
        rig.Session.SessionEnded += (_, _) => ended++;

        await rig.Session.ClearAsync();
        await rig.Service.ForgetAsync();

        Assert.Equal(1, ended);
        Assert.False(rig.Session.IsAuthenticated);
        Assert.Null(rig.Store.Ordinary);
        Assert.Null(rig.Store.Sealed);
        Assert.Equal(new QuickSignInSettings(), rig.Settings.Settings);
        Assert.False(rig.Service.HasSealedSession);
        Assert.Null(await rig.Store.ReadAsync());
    }

    [Fact]
    public async Task ApplyAsync_NewRefresh_RewritesBlobAndRestartUnlocksNewPair()
    {
        var rig = new QuickSignInRig();
        await rig.EnableAsync();
        Assert.Equal(new StoredTokens("access-1", "refresh-1"), rig.Store.Sealed);
        var saves = rig.Store.SaveSealedCalls;

        // Смена пароля на «Безопасности» ротирует пару: refresh идёт через ApplyAsync и должен
        // перезаписать блоб, иначе после перезапуска разблокировалась бы мёртвая пара.
        await rig.Session.ApplyAsync(
            new TokenResponse("access-2", "Bearer", 900, "refresh-2", 1_209_600));

        Assert.Equal(new StoredTokens("access-2", "refresh-2"), rig.Store.Sealed);
        Assert.Equal(saves + 1, rig.Store.SaveSealedCalls);
        Assert.Null(rig.Store.Ordinary);

        using var restart = await SimulatedRestart.StartAsync(rig);
        Assert.True(restart.Service.HasSealedSession);

        Assert.True(await restart.Service.UnlockAsync());
        Assert.Equal("access-2", restart.Session.AccessToken);
        Assert.Equal("refresh-2", restart.Session.RefreshToken);
    }

    [Fact]
    public async Task RefreshAsync_EnabledWithoutBlob_TreatsStateAsNotBound()
    {
        var rig = new QuickSignInRig();
        rig.Settings.Settings = new QuickSignInSettings
        {
            Enabled = true,
            Email = Email,
            DisplayName = Name,
            FailedAttempts = 2,
        };

        await rig.Service.RefreshAsync();

        Assert.False(rig.Service.HasSealedSession);
        Assert.False(rig.Service.IsEnabled);
        Assert.False(rig.Settings.Settings.Enabled);
        Assert.Equal(0, rig.Settings.Settings.FailedAttempts);
        Assert.Equal(1, rig.Settings.Writes);
    }

    [Fact]
    public async Task RefreshAsync_BlobWithoutEnabled_DropsBlob()
    {
        var rig = new QuickSignInRig();
        rig.Store.Sealed = new StoredTokens("access-1", "refresh-1");

        await rig.Service.RefreshAsync();

        Assert.False(rig.Service.HasSealedSession);
        Assert.Null(rig.Store.Sealed);
        Assert.Equal(1, rig.Store.DeleteSealedCalls);
        Assert.False(rig.Settings.Settings.Enabled);
        Assert.Equal(0, rig.Settings.Writes);
    }

    /// <summary>
    /// Перезапуск приложения: новая сессия и новый сервис над теми же хранилищами.
    /// </summary>
    /// <remarks>
    /// Синхронные свойства сервиса отвечают по кэшу, поэтому после создания сервиса нужен
    /// <see cref="QuickSignInService.RefreshAsync"/>: без него «включено и блоб есть» ещё не
    /// видно, и <see cref="QuickSignInService.UnlockAsync"/> честно ответил бы «не привязано».
    /// </remarks>
    private sealed class SimulatedRestart : IDisposable
    {
        private SimulatedRestart(TokenSession session, QuickSignInService service)
        {
            Session = session;
            Service = service;
        }

        public TokenSession Session { get; }

        public QuickSignInService Service { get; }

        public static async Task<SimulatedRestart> StartAsync(QuickSignInRig rig)
        {
            var session = new TokenSession(rig.Store);
            var service = new QuickSignInService(rig.Store, rig.Settings, session, rig.Keys);

            await service.RefreshAsync();

            return new SimulatedRestart(session, service);
        }

        public void Dispose() => Session.Dispose();
    }
}
