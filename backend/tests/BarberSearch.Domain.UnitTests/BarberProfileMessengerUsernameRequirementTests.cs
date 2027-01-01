using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.BarberProfiles.Enums;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Обязательность ровно одного имени мессенджера при обновлении профиля мастера.
/// Создание остаётся необязательным, а <see cref="BarberProfile.UpdateProfile"/> проверяет
/// итоговое состояние после слияния полей.
/// </summary>
public class BarberProfileMessengerUsernameRequirementTests
{
    private const string TELEGRAM = "ivan_barber";

    private const string MAX = "ivan_max";

    private const string REQUIRED_CODE = "barberProfile.updateProfile.usernameRequired";

    private const string REQUIRED_MESSAGE =
        "Exactly one of the Telegram or Max usernames must be set.";

    private static BarberProfile CreateProfile(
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
            maxUsername: maxUsername).Value;

    private static UnitResult<Failure> UpdateProfile(
        BarberProfile profile,
        string displayName = "Ivan the Barber",
        string? telegramUsername = null,
        string? maxUsername = null)
        => profile.UpdateProfile(
            displayName: displayName,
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
            telegramUsername: telegramUsername,
            maxUsername: maxUsername);

    [Fact]
    public void Create_WithoutAnyUsername_StillSucceeds()
    {
        var profile = CreateProfile();

        Assert.Null(profile.TelegramUsername);
        Assert.Null(profile.MaxUsername);
    }

    [Fact]
    public void UpdateProfile_WithoutAnyUsername_ReturnsUsernameRequiredAndKeepsState()
    {
        var profile = CreateProfile();

        var result = UpdateProfile(profile, displayName: "Changed");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(REQUIRED_CODE, error.Code);
        Assert.Equal(REQUIRED_MESSAGE, error.Message);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Null(error.InvalidField);
        Assert.Equal("Ivan the Barber", profile.DisplayName.Value);
        Assert.Null(profile.TelegramUsername);
        Assert.Null(profile.MaxUsername);
    }

    [Fact]
    public void UpdateProfile_WithOnlyTelegram_Succeeds()
    {
        var profile = CreateProfile(telegramUsername: TELEGRAM);

        var result = UpdateProfile(profile, displayName: "Changed");

        Assert.True(result.IsSuccess);
        Assert.Equal("Changed", profile.DisplayName.Value);
        Assert.Equal(TELEGRAM, profile.TelegramUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_WithOnlyMax_Succeeds()
    {
        var profile = CreateProfile(maxUsername: MAX);

        var result = UpdateProfile(profile, displayName: "Changed");

        Assert.True(result.IsSuccess);
        Assert.Equal("Changed", profile.DisplayName.Value);
        Assert.Equal(MAX, profile.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_WithBothUsernames_ReturnsUsernameRequiredAndKeepsState()
    {
        var profile = CreateProfile(telegramUsername: TELEGRAM, maxUsername: MAX);

        var result = UpdateProfile(profile, displayName: "Changed");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(REQUIRED_CODE, error.Code);
        Assert.Equal(REQUIRED_MESSAGE, error.Message);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Null(error.InvalidField);
        Assert.Equal("Ivan the Barber", profile.DisplayName.Value);
        Assert.Equal(TELEGRAM, profile.TelegramUsername?.Value);
        Assert.Equal(MAX, profile.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_AddingSecondUsername_ReturnsUsernameRequiredAndKeepsState()
    {
        var profile = CreateProfile(telegramUsername: TELEGRAM);

        var result = UpdateProfile(profile, maxUsername: MAX);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(REQUIRED_CODE, error.Code);
        Assert.Equal(TELEGRAM, profile.TelegramUsername?.Value);
        Assert.Null(profile.MaxUsername);
    }

    [Theory]
    [InlineData("  ")]
    [InlineData("")]
    public void UpdateProfile_ClearingOnlyTelegram_ReturnsUsernameRequiredAndKeepsUsername(
        string telegramUsername)
    {
        var profile = CreateProfile(telegramUsername: TELEGRAM);

        var result = UpdateProfile(profile, telegramUsername: telegramUsername);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(REQUIRED_CODE, error.Code);
        Assert.Equal(TELEGRAM, profile.TelegramUsername?.Value);
    }

    [Theory]
    [InlineData("  ")]
    [InlineData("")]
    public void UpdateProfile_ClearingOnlyMax_ReturnsUsernameRequiredAndKeepsUsername(
        string maxUsername)
    {
        var profile = CreateProfile(maxUsername: MAX);

        var result = UpdateProfile(profile, maxUsername: maxUsername);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(REQUIRED_CODE, error.Code);
        Assert.Equal(MAX, profile.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_ClearingTelegram_WhenMaxRemains_Succeeds()
    {
        var profile = CreateProfile(telegramUsername: TELEGRAM, maxUsername: MAX);

        var result = UpdateProfile(profile, telegramUsername: "   ");

        Assert.True(result.IsSuccess);
        Assert.Null(profile.TelegramUsername);
        Assert.Equal(MAX, profile.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_ClearingMax_WhenTelegramRemains_Succeeds()
    {
        var profile = CreateProfile(telegramUsername: TELEGRAM, maxUsername: MAX);

        var result = UpdateProfile(profile, maxUsername: "   ");

        Assert.True(result.IsSuccess);
        Assert.Equal(TELEGRAM, profile.TelegramUsername?.Value);
        Assert.Null(profile.MaxUsername);
    }

    [Fact]
    public void UpdateProfile_ClearingBothUsernames_ReturnsUsernameRequiredAndKeepsUsernames()
    {
        var profile = CreateProfile(telegramUsername: TELEGRAM, maxUsername: MAX);

        var result = UpdateProfile(profile, telegramUsername: "   ", maxUsername: "");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(REQUIRED_CODE, error.Code);
        Assert.Equal(TELEGRAM, profile.TelegramUsername?.Value);
        Assert.Equal(MAX, profile.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_WithNullUsernames_KeepsExistingUsername()
    {
        var profile = CreateProfile(telegramUsername: TELEGRAM);

        var result = UpdateProfile(profile, displayName: "Changed");

        Assert.True(result.IsSuccess);
        Assert.Equal(TELEGRAM, profile.TelegramUsername?.Value);
        Assert.Null(profile.MaxUsername);
    }

    [Fact]
    public void UpdateProfile_WithInvalidUsername_ReportsOnlyTheFormatError()
    {
        var profile = CreateProfile();

        var result = UpdateProfile(profile, maxUsername: "not a max username");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.updateProfile.maxUsername", error.Code);
        Assert.Equal("maxUsername", error.InvalidField);
    }

    [Fact]
    public void UpdateProfile_WithBothUsernamesAndInvalidUsername_ReportsOnlyTheFormatError()
    {
        var profile = CreateProfile(telegramUsername: TELEGRAM, maxUsername: MAX);

        var result = UpdateProfile(profile, telegramUsername: "not a telegram username");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.telegramUsername", error.Code);
        Assert.Equal("telegramUsername", error.InvalidField);
        Assert.Equal(TELEGRAM, profile.TelegramUsername?.Value);
        Assert.Equal(MAX, profile.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_CollectsUsernameRequiredWithOtherErrors()
    {
        var profile = CreateProfile();

        var result = UpdateProfile(profile, displayName: "");

        Assert.True(result.IsFailure);
        Assert.Equal(2, result.Error.Errors.Count);
        Assert.Contains(result.Error.Errors, error => error.Code == REQUIRED_CODE);
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "barberProfile.displayName");
    }
}
