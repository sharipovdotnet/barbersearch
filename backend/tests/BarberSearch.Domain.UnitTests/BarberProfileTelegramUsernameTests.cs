using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.BarberProfiles.Enums;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Имя Telegram в агрегате <see cref="BarberProfile"/>: необязательность при создании, смена
/// с сохранением и сбросом подтверждения, выдача кода (хранится только хеш) и проверка
/// владения по имени отправителя.
/// </summary>
public class BarberProfileTelegramUsernameTests
{
    private const string USERNAME = "ivan_barber";

    private const string CANONICAL = USERNAME;

    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ExpiresAt = Now.AddMinutes(10);

    private const string ValidHash =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static Result<BarberProfile, Failure> CreateProfile(
        string? telegramUsername = null,
        string? maxUsername = null)
        => BarberProfile.Create(
            userId: Guid.CreateVersion7(),
            displayName: "Ivan the Barber",
            yearsOfExperience: 5,
            bio: "Bio",
            languages: [Language.Ru],
            certificatesAndTraining: ["Cert"],
            achievements: ["Achievement"],
            paymentMethods: [PaymentMethod.Cash],
            communicationFormat: ["Chatty"],
            goodies: ["Coffee"],
            latePolicy: "Wait 10 minutes max",
            telegramUsername: telegramUsername,
            maxUsername: maxUsername);

    private static BarberProfile CreateValidProfile(
        string? telegramUsername = null,
        string? maxUsername = null)
        => CreateProfile(telegramUsername, maxUsername).Value;

    private static UnitResult<Failure> UpdateTelegramUsername(
        BarberProfile profile,
        string? telegramUsername)
        => profile.UpdateProfile(
            displayName: "Ivan the Barber",
            yearsOfExperience: 5,
            bio: "Bio",
            languages: [Language.Ru],
            certificatesAndTraining: ["Cert"],
            achievements: ["Achievement"],
            paymentMethods: [PaymentMethod.Cash],
            communicationFormat: ["Chatty"],
            goodies: ["Coffee"],
            latePolicy: "Wait 10 minutes max",
            additionalServices: [],
            telegramUsername: telegramUsername);

    private static BarberProfile CreateVerifiedProfile(string? maxUsername = null)
    {
        var profile = CreateValidProfile(USERNAME, maxUsername: maxUsername);
        Assert.True(profile.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);
        Assert.True(profile.VerifyTelegramUsername(USERNAME, Now).IsSuccess);

        return profile;
    }

    [Fact]
    public void Create_WithoutTelegramUsername_LeavesItAbsent()
    {
        var profile = CreateValidProfile();

        Assert.Null(profile.TelegramUsername);
        Assert.False(profile.IsTelegramUsernameVerified);
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Null(profile.TelegramVerificationExpiresAt);
    }

    [Theory]
    [InlineData("@Ivan_Barber")]
    [InlineData("Ivan_Barber")]
    [InlineData("  IVAN_BARBER  ")]
    public void Create_WithTelegramUsername_StoresCanonicalValue(string telegramUsername)
    {
        var profile = CreateValidProfile(telegramUsername);

        Assert.Equal(CANONICAL, profile.TelegramUsername?.Value);
        Assert.False(profile.IsTelegramUsernameVerified);
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Null(profile.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void Create_WithInvalidTelegramUsername_ReturnsValidationFailure()
    {
        var result = CreateProfile("ivan-123");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.telegramUsername", error.Code);
        Assert.Equal("telegramUsername", error.InvalidField);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
    }

    [Fact]
    public void Create_WithInvalidTelegramUsername_CollectsErrorWithOtherErrors()
    {
        var result = BarberProfile.Create(
            userId: Guid.CreateVersion7(),
            displayName: "",
            yearsOfExperience: 5,
            bio: "Bio",
            languages: [Language.Ru],
            certificatesAndTraining: ["Cert"],
            achievements: ["Achievement"],
            paymentMethods: [PaymentMethod.Cash],
            communicationFormat: ["Chatty"],
            goodies: ["Coffee"],
            latePolicy: "Wait 10 minutes max",
            telegramUsername: "ivan-123");

        Assert.True(result.IsFailure);
        Assert.Equal(2, result.Error.Errors.Count);
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "barberProfile.displayName");
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "barberProfile.telegramUsername");
    }

    [Fact]
    public void UpdateProfile_WithTelegramUsername_StoresCanonicalValue()
    {
        var profile = CreateValidProfile("old_name");

        var result = UpdateTelegramUsername(profile, " @New_Name ");

        Assert.True(result.IsSuccess);
        Assert.Equal("new_name", profile.TelegramUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_WithNullTelegramUsername_KeepsStoredValueAndVerification()
    {
        var profile = CreateVerifiedProfile();

        var result = UpdateTelegramUsername(profile, null);

        Assert.True(result.IsSuccess);
        Assert.Equal(CANONICAL, profile.TelegramUsername?.Value);
        Assert.True(profile.IsTelegramUsernameVerified);
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Null(profile.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void UpdateProfile_WithSameTelegramUsername_KeepsPendingVerification()
    {
        var profile = CreateValidProfile(USERNAME);
        Assert.True(profile.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);

        var result = UpdateTelegramUsername(profile, "@IVAN_BARBER");

        Assert.True(result.IsSuccess);
        Assert.Equal(CANONICAL, profile.TelegramUsername?.Value);
        Assert.False(profile.IsTelegramUsernameVerified);
        Assert.Equal(ValidHash, profile.TelegramVerificationCodeHash);
        Assert.Equal(ExpiresAt, profile.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void UpdateProfile_WithSameTelegramUsername_KeepsVerifiedFlag()
    {
        var profile = CreateVerifiedProfile();

        var result = UpdateTelegramUsername(profile, "IVAN_BARBER");

        Assert.True(result.IsSuccess);
        Assert.Equal(CANONICAL, profile.TelegramUsername?.Value);
        Assert.True(profile.IsTelegramUsernameVerified);
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Null(profile.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void UpdateProfile_WithNewTelegramUsername_ClearsVerification()
    {
        var profile = CreateVerifiedProfile();

        var result = UpdateTelegramUsername(profile, "petr_barber");

        Assert.True(result.IsSuccess);
        Assert.Equal("petr_barber", profile.TelegramUsername?.Value);
        Assert.False(profile.IsTelegramUsernameVerified);
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Null(profile.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void UpdateProfile_WithNewTelegramUsername_ClearsPendingCode()
    {
        var profile = CreateValidProfile(USERNAME);
        Assert.True(profile.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);

        var result = UpdateTelegramUsername(profile, "petr_barber");

        Assert.True(result.IsSuccess);
        Assert.Equal("petr_barber", profile.TelegramUsername?.Value);
        Assert.False(profile.IsTelegramUsernameVerified);
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Null(profile.TelegramVerificationExpiresAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void UpdateProfile_WithBlankTelegramUsername_ClearsUsernameAndVerification(
        string telegramUsername)
    {
        var profile = CreateVerifiedProfile(maxUsername: "max_barber");

        var result = UpdateTelegramUsername(profile, telegramUsername);

        Assert.True(result.IsSuccess);
        Assert.Null(profile.TelegramUsername);
        Assert.Equal("max_barber", profile.MaxUsername?.Value);
        Assert.False(profile.IsTelegramUsernameVerified);
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Null(profile.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void UpdateProfile_WithInvalidTelegramUsername_KeepsState()
    {
        var profile = CreateValidProfile(USERNAME);
        Assert.True(profile.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);

        var result = profile.UpdateProfile(
            displayName: "Changed",
            yearsOfExperience: 5,
            bio: "Bio",
            languages: [Language.Ru],
            certificatesAndTraining: ["Cert"],
            achievements: ["Achievement"],
            paymentMethods: [PaymentMethod.Cash],
            communicationFormat: ["Chatty"],
            goodies: ["Coffee"],
            latePolicy: "Wait 10 minutes max",
            additionalServices: [],
            telegramUsername: "ivan-123");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.telegramUsername", error.Code);
        Assert.Equal("telegramUsername", error.InvalidField);
        Assert.Equal("Ivan the Barber", profile.DisplayName.Value);
        Assert.Equal(CANONICAL, profile.TelegramUsername?.Value);
        Assert.False(profile.IsTelegramUsernameVerified);
        Assert.Equal(ValidHash, profile.TelegramVerificationCodeHash);
        Assert.Equal(ExpiresAt, profile.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void IssueTelegramVerificationCode_WithoutUsername_ReturnsUsernameRequired()
    {
        var profile = CreateValidProfile();

        var result = profile.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.telegramVerification.usernameRequired", error.Code);
        Assert.Equal("telegramUsername", error.InvalidField);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Null(profile.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void IssueTelegramVerificationCode_StoresHashAndExpiryAndClearsVerifiedFlag()
    {
        var profile = CreateVerifiedProfile();
        var newHash = new string('b', 64);
        var newExpiresAt = Now.AddMinutes(20);

        var result = profile.IssueTelegramVerificationCode(newHash, newExpiresAt, Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(newHash, profile.TelegramVerificationCodeHash);
        Assert.Equal(newExpiresAt, profile.TelegramVerificationExpiresAt);
        Assert.False(profile.IsTelegramUsernameVerified);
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
            var profile = CreateValidProfile(USERNAME);

            var result = profile.IssueTelegramVerificationCode(codeHash, ExpiresAt, Now);

            Assert.True(result.IsFailure);
            var error = Assert.Single(result.Error.Errors);
            Assert.Equal("barberProfile.telegramVerification.codeHash", error.Code);
            Assert.Equal("codeHash", error.InvalidField);
            Assert.Equal(ErrorType.VALIDATION, error.Type);
            Assert.Null(profile.TelegramVerificationCodeHash);
            Assert.Null(profile.TelegramVerificationExpiresAt);
        }
    }

    [Fact]
    public void IssueTelegramVerificationCode_WithExpiryNotAfterNow_ReturnsExpiresAt()
    {
        foreach (var expiresAt in new[] { Now, Now.AddMinutes(-1) })
        {
            var profile = CreateValidProfile(USERNAME);

            var result = profile.IssueTelegramVerificationCode(ValidHash, expiresAt, Now);

            Assert.True(result.IsFailure);
            var error = Assert.Single(result.Error.Errors);
            Assert.Equal("barberProfile.telegramVerification.expiresAt", error.Code);
            Assert.Equal("expiresAt", error.InvalidField);
            Assert.Equal(ErrorType.VALIDATION, error.Type);
            Assert.Null(profile.TelegramVerificationCodeHash);
            Assert.Null(profile.TelegramVerificationExpiresAt);
        }
    }

    [Fact]
    public void IssueTelegramVerificationCode_CollectsAllErrorsAtOnce()
    {
        var profile = CreateValidProfile();

        var result = profile.IssueTelegramVerificationCode("bad", Now, Now);

        Assert.True(result.IsFailure);
        Assert.Equal(3, result.Error.Errors.Count);
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "barberProfile.telegramVerification.usernameRequired");
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "barberProfile.telegramVerification.codeHash");
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "barberProfile.telegramVerification.expiresAt");
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Null(profile.TelegramVerificationExpiresAt);
    }

    [Theory]
    [InlineData("ivan_barber")]
    [InlineData("@Ivan_Barber")]
    [InlineData("IVAN_BARBER")]
    public void VerifyTelegramUsername_WithMatchingSender_VerifiesAndClearsCode(string senderUsername)
    {
        var profile = CreateValidProfile(USERNAME);
        Assert.True(profile.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);

        var result = profile.VerifyTelegramUsername(senderUsername, Now);

        Assert.True(result.IsSuccess);
        Assert.True(profile.IsTelegramUsernameVerified);
        Assert.Null(profile.TelegramVerificationCodeHash);
        Assert.Null(profile.TelegramVerificationExpiresAt);
    }

    [Fact]
    public void VerifyTelegramUsername_WithMismatchedSender_DoesNotVerifyOrConsumeCode()
    {
        var profile = CreateValidProfile(USERNAME);
        Assert.True(profile.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);

        var result = profile.VerifyTelegramUsername("other_barber", Now);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.telegramVerification.invalid", error.Code);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.False(profile.IsTelegramUsernameVerified);
        Assert.Equal(ValidHash, profile.TelegramVerificationCodeHash);
        Assert.Equal(ExpiresAt, profile.TelegramVerificationExpiresAt);

        // Код не потреблён: тот же ожидающий код с верным отправителем ещё работает.
        Assert.True(profile.VerifyTelegramUsername(USERNAME, Now.AddMinutes(1)).IsSuccess);
        Assert.True(profile.IsTelegramUsernameVerified);
    }

    [Fact]
    public void VerifyTelegramUsername_WithExpiredCode_RejectsAndKeepsPendingCode()
    {
        var profile = CreateValidProfile(USERNAME);
        Assert.True(profile.IssueTelegramVerificationCode(ValidHash, ExpiresAt, Now).IsSuccess);

        foreach (var now in new[] { ExpiresAt, ExpiresAt.AddSeconds(1) })
        {
            var result = profile.VerifyTelegramUsername(USERNAME, now);

            Assert.True(result.IsFailure);
            Assert.Equal(
                "barberProfile.telegramVerification.invalid",
                Assert.Single(result.Error.Errors).Code);
            Assert.False(profile.IsTelegramUsernameVerified);
            Assert.Equal(ValidHash, profile.TelegramVerificationCodeHash);
            Assert.Equal(ExpiresAt, profile.TelegramVerificationExpiresAt);
        }
    }

    [Fact]
    public void VerifyTelegramUsername_WithoutPendingCode_ReturnsInvalid()
    {
        var withoutUsername = CreateValidProfile();
        var noUsernameResult = withoutUsername.VerifyTelegramUsername(USERNAME, Now);

        Assert.True(noUsernameResult.IsFailure);
        Assert.Equal(
            "barberProfile.telegramVerification.invalid",
            Assert.Single(noUsernameResult.Error.Errors).Code);
        Assert.False(withoutUsername.IsTelegramUsernameVerified);

        var withoutCode = CreateValidProfile(USERNAME);
        var noCodeResult = withoutCode.VerifyTelegramUsername(USERNAME, Now);

        Assert.True(noCodeResult.IsFailure);
        Assert.Equal(
            "barberProfile.telegramVerification.invalid",
            Assert.Single(noCodeResult.Error.Errors).Code);
        Assert.False(withoutCode.IsTelegramUsernameVerified);
    }
}
