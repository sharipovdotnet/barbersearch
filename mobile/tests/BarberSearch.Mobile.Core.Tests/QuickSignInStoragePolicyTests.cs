using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Таблица §5: что хранилище пары читает и куда пишет в каждом из четырёх состояний, и что
/// <c>ClearAsync</c> убирает пару и блоб, не трогая привязку кода.
/// </summary>
/// <remarks>
/// <see cref="QuickSignInStoragePolicy.Decide"/> — чистая функция, поэтому режимы проверяются
/// без MAUI. Сама реализация <c>SealedTokenStore</c> живёт в приложении и из Core.Tests
/// недоступна; семантику <c>ClearAsync</c> §5 задаёт хранилищу как контракт, и здесь она
/// проверяется на тестовом двойнике вместе с отдельным хранилищем привязки.
/// </remarks>
public sealed class QuickSignInStoragePolicyTests
{
    private static readonly PinDevice Device = new(
        "0192f5a4-0000-7000-8000-000000000001",
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=");

    [Fact]
    public void Decide_BothOff_ReadsAndSavesOrdinaryStore()
    {
        var decision = QuickSignInStoragePolicy.Decide(
            biometricEnabled: false,
            pinEnabled: false);

        Assert.Equal(QuickSignInStorageMode.Ordinary, decision.Read);
        Assert.Equal(QuickSignInStorageMode.Ordinary, decision.Save);
    }

    [Fact]
    public void Decide_BiometricOn_ReadsNothingAndSavesSealed()
    {
        var decision = QuickSignInStoragePolicy.Decide(
            biometricEnabled: true,
            pinEnabled: false);

        Assert.Equal(QuickSignInStorageMode.None, decision.Read);
        Assert.Equal(QuickSignInStorageMode.Sealed, decision.Save);
    }

    [Fact]
    public void Decide_PinOn_ReadsNothingAndSavesNothing()
    {
        var decision = QuickSignInStoragePolicy.Decide(
            biometricEnabled: false,
            pinEnabled: true);

        Assert.Equal(QuickSignInStorageMode.None, decision.Read);
        Assert.Equal(QuickSignInStorageMode.None, decision.Save);
    }

    [Fact]
    public void Decide_BothOn_TreatsGarbageAsPinMode()
    {
        var decision = QuickSignInStoragePolicy.Decide(
            biometricEnabled: true,
            pinEnabled: true);

        Assert.Equal(QuickSignInStorageMode.None, decision.Read);
        Assert.Equal(QuickSignInStorageMode.None, decision.Save);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ClearAsync_AllModes_RemovesPairAndBlobButKeepsPinBinding(
        bool biometricEnabled,
        bool pinEnabled)
    {
        var rig = new PinSignInRig();
        rig.BiometricSettings.Settings = new QuickSignInSettings { Enabled = biometricEnabled };
        rig.PinSettings.Settings = new PinSignInSettings { Enabled = pinEnabled };
        rig.Devices.Device = Device;
        rig.Store.Ordinary = new StoredTokens("access-1", "refresh-1");
        rig.Store.Sealed = new StoredTokens("access-2", "refresh-2");

        await rig.Store.ClearAsync();

        Assert.Null(rig.Store.Ordinary);
        Assert.Null(rig.Store.Sealed);

        // Ключ устройства — способ входа, а не сессия: 401 не должен выключать код.
        Assert.Equal(Device, rig.Devices.Device);
        Assert.Equal(0, rig.Devices.ClearCalls);
    }
}
