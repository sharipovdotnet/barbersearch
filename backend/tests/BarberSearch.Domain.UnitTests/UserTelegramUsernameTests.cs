using BarberSearch.Domain.Users;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Имя Telegram в агрегате <see cref="User"/>: необязательность при создании, смена с
/// сохранением и сбросом подтверждения, выдача кода (хранится только хеш) и проверка владения
/// по имени отправителя.
/// </summary>
public class UserTelegramUsernameTests
{
    private const string USERNAME = "ivan_barber";

    private const string CANONICAL = USERNAME;

    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ExpiresAt = Now.AddMinutes(10);

    private const string ValidHash =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static User CreateUser(
        string? telegramUsername = null,
        string? maxUsername = null)
        => User.Create(
            "barber@example.com",
            "hash",
            "Ivan",
            "Petrov",
            telegramUsername: telegramUsername,
            maxUsername: maxUsername).Value;

    private static UnitResult<Failure> UpdateTelegramUsername(User user, string? telegramUsername)
        => user.UpdateProfile("Ivan", "Petrov", null, null, telegramUsername);

    private static User CreateVerifiedUser(string? maxUsername = null)
    {
        var user = CreateUser(USERNAME, maxUsername: maxUsername);
        Assert.True(user.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);
        Assert.True(user.VerifyTelegramUsername(USERNAME, Now).IsSuccess);

        return user;
    }

    [Fact]
    public void Create_WithoutTelegramUsername_LeavesItAbsent()
    {
        var user = CreateUser();

        Assert.Null(user.TelegramUsername);
        Assert.False(user.IsTelegramUsernameVerified);
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Null(user.TelegramVerificationExpiresAt);
    }

    [Theory]
    [InlineData("@Ivan_Barber")]
    [InlineData("Ivan_Barber")]
    [InlineData("  IVAN_BARBER  ")]
    public void Create_WithTelegramUsername_StoresCanonicalValue(string telegramUsername)
    {
        var user = CreateUser(telegramUsername);

        Assert.Equal(CANONICAL, user.TelegramUsername?.Value);
        Assert.False(user.IsTelegramUsernameVerified);
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Null(user.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void Create_WithInvalidTelegramUsername_ReturnsValidationFailure()
    {
        var result = User.Create(
            "barber@example.com",
            "hash",
            "Ivan",
            "Petrov",
            telegramUsername: "ivan-123");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("user.telegramUsername", error.Code);
        Assert.Equal("telegramUsername", error.InvalidField);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
    }

    [Fact]
    public void Create_WithInvalidTelegramUsername_CollectsErrorWithOthers()
    {
        var result = User.Create("", "hash", "Ivan", "Petrov", telegramUsername: "ivan-123");

        Assert.True(result.IsFailure);
        Assert.Equal(2, result.Error.Errors.Count);
        Assert.Contains(result.Error.Errors, error => error.Code == "user.email");
        Assert.Contains(result.Error.Errors, error => error.Code == "user.telegramUsername");
    }

    [Fact]
    public void UpdateProfile_WithTelegramUsername_StoresCanonicalValue()
    {
        var user = CreateUser("old_name");

        var result = UpdateTelegramUsername(user, " @New_Name ");

        Assert.True(result.IsSuccess);
        Assert.Equal("new_name", user.TelegramUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_WithNullTelegramUsername_KeepsStoredValueAndVerification()
    {
        var user = CreateVerifiedUser();

        var result = UpdateTelegramUsername(user, null);

        Assert.True(result.IsSuccess);
        Assert.Equal(CANONICAL, user.TelegramUsername?.Value);
        Assert.True(user.IsTelegramUsernameVerified);
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Null(user.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void UpdateProfile_WithSameTelegramUsername_KeepsPendingVerification()
    {
        var user = CreateUser(USERNAME);
        Assert.True(user.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);

        var result = UpdateTelegramUsername(user, "@IVAN_BARBER");

        Assert.True(result.IsSuccess);
        Assert.Equal(CANONICAL, user.TelegramUsername?.Value);
        Assert.False(user.IsTelegramUsernameVerified);
        Assert.Equal(ValidHash, user.TelegramVerificationCodeHash);
        Assert.Equal(ExpiresAt, user.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void UpdateProfile_WithSameTelegramUsername_KeepsVerifiedFlag()
    {
        var user = CreateVerifiedUser();

        var result = UpdateTelegramUsername(user, "IVAN_BARBER");

        Assert.True(result.IsSuccess);
        Assert.Equal(CANONICAL, user.TelegramUsername?.Value);
        Assert.True(user.IsTelegramUsernameVerified);
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Null(user.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void UpdateProfile_WithNewTelegramUsername_ClearsVerification()
    {
        var user = CreateVerifiedUser();

        var result = UpdateTelegramUsername(user, "petr_barber");

        Assert.True(result.IsSuccess);
        Assert.Equal("petr_barber", user.TelegramUsername?.Value);
        Assert.False(user.IsTelegramUsernameVerified);
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Null(user.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void UpdateProfile_WithNewTelegramUsername_ClearsPendingCode()
    {
        var user = CreateUser(USERNAME);
        Assert.True(user.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);

        var result = UpdateTelegramUsername(user, "petr_barber");

        Assert.True(result.IsSuccess);
        Assert.Equal("petr_barber", user.TelegramUsername?.Value);
        Assert.False(user.IsTelegramUsernameVerified);
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Null(user.TelegramVerificationExpiresAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void UpdateProfile_WithBlankTelegramUsername_ClearsUsernameAndVerification(
        string telegramUsername)
    {
        var user = CreateVerifiedUser(maxUsername: "max_barber");

        var result = UpdateTelegramUsername(user, telegramUsername);

        Assert.True(result.IsSuccess);
        Assert.Null(user.TelegramUsername);
        Assert.Equal("max_barber", user.MaxUsername?.Value);
        Assert.False(user.IsTelegramUsernameVerified);
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Null(user.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void UpdateProfile_WithInvalidTelegramUsername_KeepsState()
    {
        var user = CreateUser(USERNAME);
        Assert.True(user.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);

        var result = user.UpdateProfile(
            "Changed",
            "Petrov",
            null,
            null,
            telegramUsername: "ivan-123");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("user.updateProfile.telegramUsername", error.Code);
        Assert.Equal("telegramUsername", error.InvalidField);
        Assert.Equal("Ivan", user.FirstName);
        Assert.Equal(CANONICAL, user.TelegramUsername?.Value);
        Assert.False(user.IsTelegramUsernameVerified);
        Assert.Equal(ValidHash, user.TelegramVerificationCodeHash);
        Assert.Equal(ExpiresAt, user.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void IssueTelegramVerificationCode_WithoutUsername_ReturnsUsernameRequired()
    {
        var user = CreateUser();

        var result = user.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("user.telegramVerification.usernameRequired", error.Code);
        Assert.Equal("telegramUsername", error.InvalidField);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Null(user.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void IssueTelegramVerificationCode_StoresHashAndExpiryAndClearsVerifiedFlag()
    {
        var user = CreateVerifiedUser();
        var newHash = new string('b', 64);
        var newExpiresAt = Now.AddMinutes(20);

        var result = user.IssueTelegramVerificationCode(newHash, newExpiresAt, Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(newHash, user.TelegramVerificationCodeHash);
        Assert.Equal(newExpiresAt, user.TelegramVerificationExpiresAt);
        Assert.False(user.IsTelegramUsernameVerified);
    }

    [Fact]
    public void IssueTelegramVerificationCode_WithWrongHashFormat_ReturnsCodeHash()
    {
        foreach (var codeHash in new[]
                 {
                     string.Empty,
                     "abc",
                     new string('a', 63),
                     new string('a', 65),
                     new string('A', 64),
                     new string('g', 64)
                 })
        {
            var user = CreateUser(USERNAME);

            var result = user.IssueTelegramVerificationCode(codeHash, ExpiresAt, Now);

            Assert.True(result.IsFailure);
            var error = Assert.Single(result.Error.Errors);
            Assert.Equal("user.telegramVerification.codeHash", error.Code);
            Assert.Equal("codeHash", error.InvalidField);
            Assert.Equal(ErrorType.VALIDATION, error.Type);
            Assert.Null(user.TelegramVerificationCodeHash);
            Assert.Null(user.TelegramVerificationExpiresAt);
        }
    }

    [Fact]
    public void IssueTelegramVerificationCode_WithExpiryNotAfterNow_ReturnsExpiresAt()
    {
        foreach (var expiresAt in new[] { Now, Now.AddMinutes(-1) })
        {
            var user = CreateUser(USERNAME);

            var result = user.IssueTelegramVerificationCode(ValidHash, expiresAt, Now);

            Assert.True(result.IsFailure);
            var error = Assert.Single(result.Error.Errors);
            Assert.Equal("user.telegramVerification.expiresAt", error.Code);
            Assert.Equal("expiresAt", error.InvalidField);
            Assert.Equal(ErrorType.VALIDATION, error.Type);
            Assert.Null(user.TelegramVerificationCodeHash);
            Assert.Null(user.TelegramVerificationExpiresAt);
        }
    }

    [Fact]
    public void IssueTelegramVerificationCode_CollectsAllErrorsAtOnce()
    {
        var user = CreateUser();

        var result = user.IssueTelegramVerificationCode("bad", Now, Now);

        Assert.True(result.IsFailure);
        Assert.Equal(3, result.Error.Errors.Count);
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "user.telegramVerification.usernameRequired");
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "user.telegramVerification.codeHash");
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "user.telegramVerification.expiresAt");
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Null(user.TelegramVerificationExpiresAt);
    }

    [Theory]
    [InlineData("ivan_barber")]
    [InlineData("@Ivan_Barber")]
    [InlineData("IVAN_BARBER")]
    public void VerifyTelegramUsername_WithMatchingSender_VerifiesAndClearsCode(string senderUsername)
    {
        var user = CreateUser(USERNAME);
        Assert.True(user.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);

        var result = user.VerifyTelegramUsername(senderUsername, Now);

        Assert.True(result.IsSuccess);
        Assert.True(user.IsTelegramUsernameVerified);
        Assert.Null(user.TelegramVerificationCodeHash);
        Assert.Null(user.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void VerifyTelegramUsername_WithMismatchedSender_DoesNotVerifyOrConsumeCode()
    {
        var user = CreateUser(USERNAME);
        Assert.True(user.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);

        var result = user.VerifyTelegramUsername("other_barber", Now);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("user.telegramVerification.invalid", error.Code);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.False(user.IsTelegramUsernameVerified);
        Assert.Equal(ValidHash, user.TelegramVerificationCodeHash);
        Assert.Equal(ExpiresAt, user.TelegramVerificationExpiresAt);

        // Код не потреблён: тот же ожидающий код с верным отправителем ещё работает.
        Assert.True(user.VerifyTelegramUsername(USERNAME, Now.AddMinutes(1)).IsSuccess);
        Assert.True(user.IsTelegramUsernameVerified);
    }

    [Fact]
    public void VerifyTelegramUsername_WithExpiredCode_RejectsAndKeepsPendingCode()
    {
        var user = CreateUser(USERNAME);
        Assert.True(user.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);

        foreach (var now in new[] { ExpiresAt, ExpiresAt.AddSeconds(1) })
        {
            var result = user.VerifyTelegramUsername(USERNAME, now);

            Assert.True(result.IsFailure);
            Assert.Equal(
                "user.telegramVerification.invalid",
                Assert.Single(result.Error.Errors).Code);
            Assert.False(user.IsTelegramUsernameVerified);
            Assert.Equal(ValidHash, user.TelegramVerificationCodeHash);
            Assert.Equal(ExpiresAt, user.TelegramVerificationExpiresAt);
        }
    }

    [Fact]
    public void VerifyTelegramUsername_WithoutPendingCode_ReturnsInvalid()
    {
        var withoutUsername = CreateUser();
        var noUsernameResult = withoutUsername.VerifyTelegramUsername(USERNAME, Now);

        Assert.True(noUsernameResult.IsFailure);
        Assert.Equal(
            "user.telegramVerification.invalid",
            Assert.Single(noUsernameResult.Error.Errors).Code);
        Assert.False(withoutUsername.IsTelegramUsernameVerified);

        var withoutCode = CreateUser(USERNAME);
        var noCodeResult = withoutCode.VerifyTelegramUsername(USERNAME, Now);

        Assert.True(noCodeResult.IsFailure);
        Assert.Equal(
            "user.telegramVerification.invalid",
            Assert.Single(noCodeResult.Error.Errors).Code);
        Assert.False(withoutCode.IsTelegramUsernameVerified);
    }
}
