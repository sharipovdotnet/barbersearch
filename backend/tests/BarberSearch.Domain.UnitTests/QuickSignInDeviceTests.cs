using BarberSearch.Domain.QuickSignIn;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Привязка устройства для входа по 4-значному коду: проверка входа, счётчик неудач,
/// идемпотентный отзыв и замена учётных данных.
/// </summary>
/// <remarks>
/// «Сейчас» приходит аргументом: домен бизнес-часы не читает (AGENT.md §7.6).
/// Хеши в тестах — произвольные непустые строки: домен их не вычисляет и не сравнивает,
/// это делает Application.
/// </remarks>
public class QuickSignInDeviceTests
{
    private const string DeviceKeyHash = "hash:device-key";

    private const string PinHash = "hash:1234pepper";

    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid UserId = Guid.CreateVersion7();

    private static readonly Guid DeviceId = Guid.CreateVersion7();

    [Fact]
    public void Create_WithValidData_StartsWithNoFailures()
    {
        var result = QuickSignInDevice.Create(UserId, DeviceId, DeviceKeyHash, PinHash, Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(UserId, result.Value.UserId);
        Assert.Equal(DeviceId, result.Value.DeviceId);
        Assert.Equal(DeviceKeyHash, result.Value.DeviceKeyHash);
        Assert.Equal(PinHash, result.Value.PinHash);
        Assert.Equal(0, result.Value.FailedAttempts);
        Assert.Null(result.Value.RevokedAt);
        Assert.False(result.Value.IsRevoked);
        Assert.Equal(Now, result.Value.LastUsedAt);
    }

    [Fact]
    public void Create_WithEmptyUserId_ReturnsValidationFailure()
    {
        var result = QuickSignInDevice.Create(Guid.Empty, DeviceId, DeviceKeyHash, PinHash, Now);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("quickSignIn.device.user", error.Code);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("userId", error.InvalidField);
    }

    [Fact]
    public void Create_WithEmptyDeviceId_ReturnsValidationFailure()
    {
        var result = QuickSignInDevice.Create(UserId, Guid.Empty, DeviceKeyHash, PinHash, Now);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("quickSignIn.device.deviceId", error.Code);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("deviceId", error.InvalidField);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithEmptyDeviceKeyHash_ReturnsValidationFailure(string deviceKeyHash)
    {
        var result = QuickSignInDevice.Create(UserId, DeviceId, deviceKeyHash, PinHash, Now);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("quickSignIn.device.deviceKeyHash", error.Code);
        Assert.Equal("deviceKeyHash", error.InvalidField);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithEmptyPinHash_ReturnsValidationFailure(string pinHash)
    {
        var result = QuickSignInDevice.Create(UserId, DeviceId, DeviceKeyHash, pinHash, Now);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("quickSignIn.device.pinHash", error.Code);
        Assert.Equal("pinHash", error.InvalidField);
    }

    [Fact]
    public void Create_WithDefaultNow_ReturnsValidationFailure()
    {
        var result = QuickSignInDevice.Create(UserId, DeviceId, DeviceKeyHash, PinHash, default);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("quickSignIn.device.now", error.Code);
        Assert.Equal("now", error.InvalidField);
    }

    [Fact]
    public void Create_WithEveryInvalidValue_CollectsAllErrors()
    {
        var result = QuickSignInDevice.Create(Guid.Empty, Guid.Empty, "", "", default);

        Assert.True(result.IsFailure);

        // Владелец, устройство, два хеша и момент — все проверки независимы.
        Assert.Equal(5, result.Error.Errors.Count);
    }

    [Fact]
    public void RegisterFailedAttempt_ThreeFailures_RevokesOnTheThird()
    {
        var device = CreateDevice();

        Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);
        Assert.Equal(1, device.FailedAttempts);
        Assert.Null(device.RevokedAt);

        Assert.True(device.RegisterFailedAttempt(Now.AddMinutes(1)).IsSuccess);
        Assert.Equal(2, device.FailedAttempts);
        Assert.Null(device.RevokedAt);

        Assert.True(device.RegisterFailedAttempt(Now.AddMinutes(2)).IsSuccess);
        Assert.Equal(3, device.FailedAttempts);
        Assert.Equal(Now.AddMinutes(2), device.RevokedAt);
        Assert.True(device.IsRevoked);
    }

    [Fact]
    public void RegisterFailedAttempt_OnRevokedDevice_DoesNotMoveTheCounter()
    {
        var device = CreateDevice();
        Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);
        Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);
        Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);

        var revokedAt = device.RevokedAt;

        var result = device.RegisterFailedAttempt(Now.AddHours(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(3, device.FailedAttempts);
        Assert.Equal(revokedAt, device.RevokedAt);
    }

    [Fact]
    public void Revoke_Repeated_IsIdempotentAndKeepsFirstTimestamp()
    {
        var device = CreateDevice();

        Assert.True(device.Revoke(Now).IsSuccess);

        var result = device.Revoke(Now.AddHours(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(Now, device.RevokedAt);
    }

    [Fact]
    public void ResetFailures_AfterFailures_ReturnsCounterToZero()
    {
        var device = CreateDevice();
        Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);
        Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);

        var result = device.ResetFailures(Now.AddMinutes(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(0, device.FailedAttempts);
        Assert.Null(device.RevokedAt);
    }

    [Fact]
    public void MarkUsed_WithLaterMoment_MovesLastUsedAt()
    {
        var device = CreateDevice();

        var result = device.MarkUsed(Now.AddMinutes(5));

        Assert.True(result.IsSuccess);
        Assert.Equal(Now.AddMinutes(5), device.LastUsedAt);
    }

    [Fact]
    public void ReplaceCredentials_ResetsFailuresAndRevocationAndKeepsIdentity()
    {
        var device = CreateDevice();
        Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);
        Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);
        Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);

        var id = device.Id;
        var createdAt = device.CreatedAt;
        var replacedAt = Now.AddHours(1);

        var result = device.ReplaceCredentials("hash:new-key", "hash:new-pin", replacedAt);

        Assert.True(result.IsSuccess);
        Assert.Equal(id, device.Id);
        Assert.Equal(createdAt, device.CreatedAt);
        Assert.Equal("hash:new-key", device.DeviceKeyHash);
        Assert.Equal("hash:new-pin", device.PinHash);
        Assert.Equal(0, device.FailedAttempts);
        Assert.Null(device.RevokedAt);
        Assert.Equal(replacedAt, device.LastUsedAt);
    }

    /// <summary>
    /// Строит валидную привязку: значения по умолчанию — те же, что в утверждениях выше.
    /// </summary>
    private static QuickSignInDevice CreateDevice()
        => QuickSignInDevice.Create(UserId, DeviceId, DeviceKeyHash, PinHash, Now).Value;
}
