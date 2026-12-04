using System.Net;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;
using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Вход по 4-значному коду на настоящем <see cref="PinSignInService"/>: включение, проверка
/// кода, счётчик сервера, уборка привязки и мусорные состояния.
/// </summary>
/// <remarks>
/// Главный инвариант режима кода проверяется счётчиком <c>SaveAsync</c> фейкового хранилища:
/// пара, полученная <c>UnlockAsync</c>, попадает только в память. «Перезапуск» — новые
/// <see cref="BarberSearch.Mobile.Core.Auth.TokenSession"/> и сервис над теми же хранилищами:
/// на диске пары нет, поэтому сессии после него тоже нет.
/// </remarks>
public sealed class PinSignInServiceTests
{
    private const string Pin = "1234";
    private const string Email = "person@example.com";
    private const string Name = "Анна";

    private static readonly PinDevice RegisteredDevice = new(
        "0192f5a4-0000-7000-8000-000000000001",
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=");

    [Fact]
    public async Task EnableAsync_WithoutSession_RefusesWithoutApiCallOrWrites()
    {
        var rig = new PinSignInRig();

        var result = await rig.Service.EnableAsync(Pin, Email, Name);

        Assert.IsType<PinEnableResult.Failed>(result);
        Assert.Equal(0, rig.Api.RegisterCalls);
        Assert.Equal(0, rig.Devices.SaveCalls);
        Assert.Equal(0, rig.PinSettings.Writes);
        Assert.False(rig.Service.IsEnabled);
        Assert.False(rig.Service.HasBinding);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("12ab")]
    [InlineData("123")]
    [InlineData("")]
    public async Task EnableAsync_InvalidFormat_RefusesWithoutApiCall(string pin)
    {
        var rig = new PinSignInRig();
        await rig.SignInAsync();

        var result = await rig.Service.EnableAsync(pin, Email, Name);

        Assert.IsType<PinEnableResult.Format>(result);
        Assert.Equal(0, rig.Api.RegisterCalls);
        Assert.Equal(0, rig.Api.RegisterChangeCalls);
        Assert.Equal(0, rig.Devices.SaveCalls);
        Assert.Equal(0, rig.PinSettings.Writes);
        Assert.False(rig.Service.IsEnabled);
    }

    [Fact]
    public async Task EnableAsync_ValidRegister_SavesDeviceAndSettingsAndErasesStoredPair()
    {
        var rig = new PinSignInRig();
        rig.Store.Sealed = new StoredTokens("sealed-access", "sealed-refresh");
        await rig.SignInAsync();

        var result = await rig.Service.EnableAsync(Pin, $"  {Email} ", $" {Name} ");

        Assert.IsType<PinEnableResult.Success>(result);
        Assert.Equal(1, rig.Api.RegisterCalls);
        Assert.Equal(0, rig.Api.RegisterChangeCalls);
        Assert.Equal(Pin, rig.Api.LastRegisterPin);
        Assert.Equal(RegisteredDevice, rig.Devices.Device);
        Assert.Equal(1, rig.Devices.SaveCalls);

        // Пара и блоб с диска уходят, сессия в памяти остаётся: включение кода — не выход.
        Assert.Equal(1, rig.Store.ClearStoredCalls);
        Assert.Null(rig.Store.Ordinary);
        Assert.Null(rig.Store.Sealed);
        Assert.True(rig.Session.IsAuthenticated);
        Assert.Equal("access-1", rig.Session.AccessToken);

        Assert.Equal(
            new PinSignInSettings
            {
                Enabled = true,
                Email = Email,
                DisplayName = Name,
                FailedAttempts = 0,
                BlockedNotice = false,
            },
            rig.PinSettings.Settings);
        Assert.True(rig.Service.IsEnabled);
        Assert.True(rig.Service.HasBinding);
        Assert.Equal(Email, rig.Service.HintEmail);
        Assert.Equal(Name, rig.Service.HintName);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "failed")]
    [InlineData(HttpStatusCode.TooManyRequests, "too-many")]
    [InlineData(HttpStatusCode.InternalServerError, "network")]
    public async Task EnableAsync_RegistrationRefused_MapsAnswerAndWritesNothing(
        HttpStatusCode statusCode,
        string expected)
    {
        var rig = new PinSignInRig();
        await rig.SignInAsync();
        rig.Api.RegisterFailure = ApiError(statusCode);

        var result = await rig.Service.EnableAsync(Pin, Email, Name);

        switch (expected)
        {
            case "too-many":
                Assert.IsType<PinEnableResult.TooMany>(result);
                break;

            case "network":
                Assert.IsType<PinEnableResult.Network>(result);
                break;

            default:
                Assert.IsType<PinEnableResult.Failed>(result);
                break;
        }

        Assert.Equal(0, rig.PinSettings.Writes);
        Assert.Equal(0, rig.Devices.SaveCalls);
        Assert.Equal(0, rig.Devices.ClearCalls);
        Assert.NotNull(rig.Store.Ordinary);
        Assert.False(rig.Service.IsEnabled);
        Assert.True(rig.Session.IsAuthenticated);
    }

    [Fact]
    public async Task UnlockAsync_Success_AdoptsPairRaisesSessionStartedAndNeverSaves()
    {
        var rig = new PinSignInRig();
        await rig.EnableAsync();
        rig.PinSettings.Settings = rig.PinSettings.Settings with { FailedAttempts = 2 };
        using var restart = await rig.RestartAsync();
        var started = 0;
        restart.Session.SessionStarted += (_, _) => started++;
        var saves = rig.Store.SaveCalls;
        rig.Api.UnlockResult = new PinUnlockResult.Success(
            new StoredTokens("access-2", "refresh-2"));

        var unlocked = await restart.Service.UnlockAsync(Pin);

        Assert.True(unlocked);
        Assert.True(restart.Session.IsAuthenticated);
        Assert.Equal("access-2", restart.Session.AccessToken);
        Assert.Equal("refresh-2", restart.Session.RefreshToken);
        Assert.Equal(1, started);
        Assert.Equal(0, rig.PinSettings.Settings.FailedAttempts);
        Assert.Equal(QuickSignInPolicy.MaxAttempts, restart.Service.AttemptsLeft);
        Assert.Equal(saves, rig.Store.SaveCalls);
        Assert.Null(rig.Store.Ordinary);
        Assert.Equal(1, rig.Api.UnlockCalls);
        Assert.Equal(Pin, rig.Api.LastUnlockPin);
        Assert.Equal(RegisteredDevice, rig.Api.LastUnlockDevice);
    }

    [Fact]
    public async Task UnlockAsync_FirstFailure_MirrorsServerAttemptsLeftAndKeepsBinding()
    {
        var rig = new PinSignInRig();
        await rig.EnableAsync();
        using var restart = await rig.RestartAsync();
        rig.Api.UnlockResult = new PinUnlockResult.Invalid(2);

        var unlocked = await restart.Service.UnlockAsync("9999");

        Assert.False(unlocked);
        Assert.Equal(2, restart.Service.AttemptsLeft);
        Assert.Equal(1, rig.PinSettings.Settings.FailedAttempts);
        Assert.Equal(PinSignInText.WrongCode(2), restart.Service.UnlockError);
        Assert.True(restart.Service.HasBinding);
        Assert.Equal(RegisteredDevice, rig.Devices.Device);
        Assert.False(restart.Session.IsAuthenticated);
    }

    [Fact]
    public async Task UnlockAsync_SecondFailure_MirrorsServerAttemptsLeftAndKeepsBinding()
    {
        var rig = new PinSignInRig();
        await rig.EnableAsync();
        using var restart = await rig.RestartAsync();
        rig.Api.UnlockResult = new PinUnlockResult.Invalid(2);
        await restart.Service.UnlockAsync("9999");
        rig.Api.UnlockResult = new PinUnlockResult.Invalid(1);

        var unlocked = await restart.Service.UnlockAsync("9999");

        Assert.False(unlocked);
        Assert.Equal(1, restart.Service.AttemptsLeft);
        Assert.Equal(2, rig.PinSettings.Settings.FailedAttempts);
        Assert.Equal(PinSignInText.WrongCode(1), restart.Service.UnlockError);
        Assert.True(restart.Service.HasBinding);
        Assert.Equal(RegisteredDevice, rig.Devices.Device);
        Assert.Equal(2, rig.Api.UnlockCalls);
    }

    [Fact]
    public async Task UnlockAsync_ServerAttemptsLeft_WinsOverLocalMirror()
    {
        var rig = new PinSignInRig();
        await rig.EnableAsync();
        rig.PinSettings.Settings = rig.PinSettings.Settings with { FailedAttempts = 2 };
        using var restart = await rig.RestartAsync();
        Assert.Equal(1, restart.Service.AttemptsLeft);
        rig.Api.UnlockResult = new PinUnlockResult.Invalid(2);

        var unlocked = await restart.Service.UnlockAsync("9999");

        // Сервер — единственный счётчик: ответ «осталось 2» не превращается в 0 из-за
        // локального зеркала, которое прибавило бы третью неудачу.
        Assert.False(unlocked);
        Assert.Equal(1, rig.PinSettings.Settings.FailedAttempts);
        Assert.Equal(2, restart.Service.AttemptsLeft);
    }

    [Fact]
    public async Task UnlockAsync_ThirdFailure_DropsBindingBlocksAndStopsCallingApi()
    {
        var rig = new PinSignInRig();
        await rig.EnableAsync();
        using var restart = await rig.RestartAsync();
        rig.Api.UnlockResult = new PinUnlockResult.Invalid(2);
        await restart.Service.UnlockAsync("9999");
        rig.Api.UnlockResult = new PinUnlockResult.Invalid(1);
        await restart.Service.UnlockAsync("9999");
        rig.Api.UnlockResult = new PinUnlockResult.Revoked();

        var third = await restart.Service.UnlockAsync("9999");

        Assert.False(third);
        Assert.False(restart.Service.IsEnabled);
        Assert.False(restart.Service.HasBinding);
        Assert.True(restart.Service.BlockedNotice);
        Assert.Null(rig.Devices.Device);
        Assert.Equal(0, rig.PinSettings.Settings.FailedAttempts);
        Assert.True(rig.PinSettings.Settings.BlockedNotice);
        Assert.Equal(3, rig.Api.UnlockCalls);
        Assert.False(restart.Session.IsAuthenticated);

        var calls = rig.Api.UnlockCalls;

        Assert.False(await restart.Service.UnlockAsync("9999"));
        Assert.Equal(calls, rig.Api.UnlockCalls);
    }

    [Fact]
    public async Task UnlockAsync_InvalidWithoutAttemptsLeft_DropsBindingWithoutSpendingAttempt()
    {
        var rig = new PinSignInRig();
        await rig.EnableAsync();
        using var restart = await rig.RestartAsync();
        rig.Api.UnlockResult = new PinUnlockResult.Invalid(null);

        var unlocked = await restart.Service.UnlockAsync("9999");

        Assert.False(unlocked);
        Assert.Null(rig.Devices.Device);
        Assert.Equal(0, rig.PinSettings.Settings.FailedAttempts);
        Assert.False(restart.Service.IsEnabled);
        Assert.False(restart.Service.HasBinding);
        Assert.Null(restart.Service.UnlockError);
    }

    [Theory]
    [InlineData("unavailable")]
    [InlineData("server-error")]
    public async Task UnlockAsync_Unavailable_KeepsCounterAndExplainsNetwork(string failure)
    {
        var rig = new PinSignInRig();
        await rig.EnableAsync();
        rig.PinSettings.Settings = rig.PinSettings.Settings with { FailedAttempts = 1 };
        using var restart = await rig.RestartAsync();

        if (failure == "server-error")
        {
            rig.Api.UnlockFailure = ApiError(HttpStatusCode.InternalServerError);
        }
        else
        {
            rig.Api.UnlockResult = new PinUnlockResult.Unavailable();
        }

        var unlocked = await restart.Service.UnlockAsync(Pin);

        Assert.False(unlocked);
        Assert.Equal(1, rig.PinSettings.Settings.FailedAttempts);
        Assert.Equal(QuickSignInPolicy.MaxAttempts - 1, restart.Service.AttemptsLeft);
        Assert.Equal(PinSignInText.Network, restart.Service.UnlockError);
        Assert.True(restart.Service.HasBinding);
        Assert.Equal(RegisteredDevice, rig.Devices.Device);
    }

    [Fact]
    public async Task UnlockAsync_TooManyRequests_KeepsCounterAndExplainsFlood()
    {
        var rig = new PinSignInRig();
        await rig.EnableAsync();
        rig.PinSettings.Settings = rig.PinSettings.Settings with { FailedAttempts = 1 };
        using var restart = await rig.RestartAsync();
        rig.Api.UnlockResult = new PinUnlockResult.TooManyRequests();

        var unlocked = await restart.Service.UnlockAsync(Pin);

        Assert.False(unlocked);
        Assert.Equal(1, rig.PinSettings.Settings.FailedAttempts);
        Assert.Equal(QuickSignInPolicy.MaxAttempts - 1, restart.Service.AttemptsLeft);
        Assert.Equal(PinSignInText.TooMany, restart.Service.UnlockError);
        Assert.True(restart.Service.HasBinding);
    }

    [Fact]
    public async Task UnlockAsync_RevokedWithLiveBinding_DropsBindingWithoutSpendingAttempt()
    {
        var rig = new PinSignInRig();
        await rig.EnableAsync();
        using var restart = await rig.RestartAsync();
        Assert.True(restart.Service.HasBinding);
        rig.Api.UnlockResult = new PinUnlockResult.Revoked();

        var unlocked = await restart.Service.UnlockAsync(Pin);

        Assert.False(unlocked);
        Assert.Null(rig.Devices.Device);
        Assert.Equal(0, rig.PinSettings.Settings.FailedAttempts);
        Assert.Equal(QuickSignInPolicy.MaxAttempts, restart.Service.AttemptsLeft);
        Assert.False(restart.Service.IsEnabled);
        Assert.False(restart.Service.HasBinding);
        Assert.Null(restart.Service.UnlockError);
        Assert.Equal(1, rig.Api.UnlockCalls);
    }

    [Fact]
    public async Task DisableAsync_WithBinding_RevokesAndClearsDeviceAndSettings()
    {
        var rig = new PinSignInRig();
        await rig.EnableAsync();

        await rig.Service.DisableAsync();

        Assert.Equal(1, rig.Api.RevokeCalls);
        Assert.Equal(RegisteredDevice, rig.Api.LastRevokeDevice);
        Assert.Null(rig.Devices.Device);
        Assert.Equal(new PinSignInSettings(), rig.PinSettings.Settings);
        Assert.False(rig.Service.IsEnabled);
        Assert.False(rig.Service.HasBinding);

        // Выключение кода не выходит из аккаунта: сессию заканчивает выход.
        Assert.True(rig.Session.IsAuthenticated);
    }

    [Theory]
    [InlineData("http")]
    [InlineData("api")]
    [InlineData("timeout")]
    public async Task DisableAsync_RevokeFails_ClearsLocalBindingAnyway(string failure)
    {
        var rig = new PinSignInRig();
        await rig.EnableAsync();
        rig.Api.RevokeFailure = failure switch
        {
            "http" => new HttpRequestException("offline"),
            "api" => ApiError(HttpStatusCode.BadGateway),
            _ => new OperationCanceledException(),
        };

        await rig.Service.DisableAsync();

        Assert.Equal(1, rig.Api.RevokeCalls);
        Assert.Null(rig.Devices.Device);
        Assert.Equal(new PinSignInSettings(), rig.PinSettings.Settings);
        Assert.False(rig.Service.IsEnabled);
        Assert.False(rig.Service.HasBinding);
    }

    [Fact]
    public async Task ForgetAsync_RemovesBindingButLeavesTokenSessionUntouched()
    {
        var rig = new PinSignInRig();
        await rig.EnableAsync();
        var saves = rig.Store.SaveCalls;
        var ended = 0;
        rig.Session.SessionEnded += (_, _) => ended++;

        await rig.Service.ForgetAsync();

        Assert.Equal(0, rig.Api.RevokeCalls);
        Assert.Null(rig.Devices.Device);
        Assert.Equal(new PinSignInSettings(), rig.PinSettings.Settings);
        Assert.True(rig.Session.IsAuthenticated);
        Assert.Equal("access-1", rig.Session.AccessToken);
        Assert.Equal("refresh-1", rig.Session.RefreshToken);
        Assert.Equal(saves, rig.Store.SaveCalls);
        Assert.Equal(0, rig.Store.ClearCalls);
        Assert.Equal(0, ended);
        Assert.False(rig.Service.HasBinding);
    }

    [Fact]
    public async Task Logout_DisableAndClear_EmptiesStoresSettingsAndRaisesSessionEnded()
    {
        var rig = new PinSignInRig();
        await rig.EnableAsync();
        var ended = 0;
        rig.Session.SessionEnded += (_, _) => ended++;

        await rig.Service.DisableAsync();
        await rig.Session.ClearAsync();

        Assert.Equal(1, rig.Api.RevokeCalls);
        Assert.Equal(1, ended);
        Assert.False(rig.Session.IsAuthenticated);
        Assert.Null(rig.Devices.Device);
        Assert.Equal(new PinSignInSettings(), rig.PinSettings.Settings);
        Assert.Null(rig.Store.Ordinary);
        Assert.Null(rig.Store.Sealed);
        Assert.False(rig.Service.IsEnabled);

        // Карточка кода на «Профиле» строится по HasBinding: после выхода её нет.
        Assert.False(rig.Service.HasBinding);
    }

    [Fact]
    public async Task RefreshAsync_EnabledWithoutDevice_TreatsStateAsNotBound()
    {
        var rig = new PinSignInRig();
        rig.PinSettings.Settings = new PinSignInSettings
        {
            Enabled = true,
            Email = Email,
            DisplayName = Name,
            FailedAttempts = 2,
        };

        await rig.Service.RefreshAsync();

        Assert.False(rig.Service.IsEnabled);
        Assert.False(rig.Service.HasBinding);
        Assert.False(rig.PinSettings.Settings.Enabled);
        Assert.Equal(0, rig.PinSettings.Settings.FailedAttempts);
        Assert.Equal(1, rig.PinSettings.Writes);
    }

    [Fact]
    public async Task RefreshAsync_DeviceWithoutFlag_DropsDevice()
    {
        var rig = new PinSignInRig();
        rig.Devices.Device = RegisteredDevice;

        await rig.Service.RefreshAsync();

        Assert.Null(rig.Devices.Device);
        Assert.Equal(1, rig.Devices.ClearCalls);
        Assert.False(rig.Service.IsEnabled);
        Assert.False(rig.Service.HasBinding);
        Assert.Equal(0, rig.PinSettings.Writes);
    }

    [Fact]
    public async Task RefreshAsync_BothModesEnabled_KeepsPinAndDisablesBiometrics()
    {
        var rig = new PinSignInRig();
        rig.PinSettings.Settings = new PinSignInSettings
        {
            Enabled = true,
            Email = Email,
            DisplayName = Name,
        };
        rig.Devices.Device = RegisteredDevice;
        rig.BiometricSettings.Settings = new QuickSignInSettings
        {
            Enabled = true,
            Email = Email,
        };
        rig.Store.Sealed = new StoredTokens("sealed-access", "sealed-refresh");

        await rig.Service.RefreshAsync();

        Assert.True(rig.Service.IsEnabled);
        Assert.True(rig.Service.HasBinding);
        Assert.Equal(1, rig.Store.DeleteSealedCalls);
        Assert.Null(rig.Store.Sealed);
        Assert.False(rig.BiometricSettings.Settings.Enabled);
        Assert.Equal(0, rig.BiometricSettings.Settings.FailedAttempts);
        Assert.Equal(1, rig.BiometricSettings.Writes);
    }

    [Fact]
    public async Task ApplyAsync_RefreshInPinMode_WritesNothingAndUnlockYieldsFreshPair()
    {
        var rig = new PinSignInRig();
        await rig.EnableAsync();
        using var restart = await rig.RestartAsync();
        rig.Api.UnlockResult = new PinUnlockResult.Success(
            new StoredTokens("access-2", "refresh-2"));
        Assert.True(await restart.Service.UnlockAsync(Pin));
        var saves = rig.Store.SaveCalls;

        // AuthenticatedHttpHandler продлевает пару через ApplyAsync: в режиме кода она
        // остаётся в памяти и на диск не попадает.
        await restart.Session.ApplyAsync(
            new TokenResponse("access-3", "Bearer", 900, "refresh-3", 1_209_600));

        Assert.Equal(saves + 1, rig.Store.SaveCalls);
        Assert.Null(rig.Store.Ordinary);
        Assert.Null(rig.Store.Sealed);
        Assert.Equal("refresh-3", restart.Session.RefreshToken);

        rig.Api.UnlockResult = new PinUnlockResult.Success(
            new StoredTokens("access-4", "refresh-4"));

        Assert.True(await restart.Service.UnlockAsync(Pin));
        Assert.Equal("access-4", restart.Session.AccessToken);
        Assert.Equal("refresh-4", restart.Session.RefreshToken);
        Assert.Null(rig.Store.Ordinary);
        Assert.Null(rig.Store.Sealed);
    }

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode) =>
        new(statusCode, "Server error.", [], new Dictionary<string, string[]>());
}
