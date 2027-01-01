using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.BarberProfiles.Enums;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Имя MAX в агрегате <see cref="BarberProfile"/>: необязательность при создании, смена,
/// очистка и сохранение при <c>null</c>.
/// </summary>
public class BarberProfileMaxUsernameTests
{
    private const string USERNAME = "ivan_barber";

    private const string CANONICAL = USERNAME;

    private static Result<BarberProfile, Failure> CreateProfile(
        string? maxUsername = null,
        string? telegramUsername = null)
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
        string? maxUsername = null,
        string? telegramUsername = null)
        => CreateProfile(maxUsername, telegramUsername).Value;

    private static UnitResult<Failure> UpdateMaxUsername(
        BarberProfile profile,
        string? maxUsername)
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
            maxUsername: maxUsername);

    [Fact]
    public void Create_WithoutMaxUsername_LeavesItAbsent()
    {
        var profile = CreateValidProfile();

        Assert.Null(profile.MaxUsername);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithBlankMaxUsername_LeavesItAbsent(string? maxUsername)
    {
        var profile = CreateValidProfile(maxUsername);

        Assert.Null(profile.MaxUsername);
    }

    [Theory]
    [InlineData("@Ivan_Barber")]
    [InlineData("Ivan_Barber")]
    [InlineData("  IVAN_BARBER  ")]
    public void Create_WithMaxUsername_StoresCanonicalValue(string maxUsername)
    {
        var profile = CreateValidProfile(maxUsername);

        Assert.Equal(CANONICAL, profile.MaxUsername?.Value);
    }

    [Fact]
    public void Create_WithInvalidMaxUsername_ReturnsValidationFailure()
    {
        var result = CreateProfile("ivan-123");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.maxUsername", error.Code);
        Assert.Equal("maxUsername", error.InvalidField);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
    }

    [Fact]
    public void Create_WithInvalidMaxUsername_CollectsErrorWithOtherErrors()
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
            maxUsername: "ivan-123");

        Assert.True(result.IsFailure);
        Assert.Equal(2, result.Error.Errors.Count);
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "barberProfile.displayName");
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "barberProfile.maxUsername");
    }

    [Fact]
    public void UpdateProfile_WithMaxUsername_StoresCanonicalValue()
    {
        var profile = CreateValidProfile("old_name");

        var result = UpdateMaxUsername(profile, " @New_Name ");

        Assert.True(result.IsSuccess);
        Assert.Equal("new_name", profile.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_WithNullMaxUsername_KeepsStoredValue()
    {
        var profile = CreateValidProfile(USERNAME);

        var result = UpdateMaxUsername(profile, null);

        Assert.True(result.IsSuccess);
        Assert.Equal(CANONICAL, profile.MaxUsername?.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void UpdateProfile_WithBlankMaxUsername_ClearsUsername(string maxUsername)
    {
        var profile = CreateValidProfile(USERNAME, telegramUsername: "telegram_barber");

        var result = UpdateMaxUsername(profile, maxUsername);

        Assert.True(result.IsSuccess);
        Assert.Null(profile.MaxUsername);
        Assert.Equal("telegram_barber", profile.TelegramUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_WithInvalidMaxUsername_KeepsState()
    {
        var profile = CreateValidProfile(USERNAME);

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
            maxUsername: "ivan-123");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.updateProfile.maxUsername", error.Code);
        Assert.Equal("maxUsername", error.InvalidField);
        Assert.Equal("Ivan the Barber", profile.DisplayName.Value);
        Assert.Equal(CANONICAL, profile.MaxUsername?.Value);
    }
}
