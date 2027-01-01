using BarberSearch.Domain.Users;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Обязательность ровно одного имени мессенджера при обновлении профиля пользователя.
/// Создание остаётся необязательным, а <see cref="User.UpdateProfile"/> проверяет итоговое
/// состояние после слияния полей.
/// </summary>
public class UserMessengerUsernameRequirementTests
{
    private const string TELEGRAM = "ivan_barber";

    private const string MAX = "ivan_max";

    private const string REQUIRED_CODE = "user.updateProfile.usernameRequired";

    private const string REQUIRED_MESSAGE =
        "Exactly one of the Telegram or Max usernames must be set.";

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

    private static UnitResult<Failure> UpdateUser(
        User user,
        string firstName = "Ivan",
        string? telegramUsername = null,
        string? maxUsername = null)
        => user.UpdateProfile(
            firstName,
            "Petrov",
            null,
            null,
            telegramUsername,
            maxUsername);

    [Fact]
    public void Create_WithoutAnyUsername_StillSucceeds()
    {
        var user = CreateUser();

        Assert.Null(user.TelegramUsername);
        Assert.Null(user.MaxUsername);
    }

    [Fact]
    public void UpdateProfile_WithoutAnyUsername_ReturnsUsernameRequiredAndKeepsState()
    {
        var user = CreateUser();

        var result = UpdateUser(user, firstName: "Changed");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(REQUIRED_CODE, error.Code);
        Assert.Equal(REQUIRED_MESSAGE, error.Message);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Null(error.InvalidField);
        Assert.Equal("Ivan", user.FirstName);
        Assert.Null(user.TelegramUsername);
        Assert.Null(user.MaxUsername);
    }

    [Fact]
    public void UpdateProfile_WithOnlyTelegram_Succeeds()
    {
        var user = CreateUser(telegramUsername: TELEGRAM);

        var result = UpdateUser(user, firstName: "Changed");

        Assert.True(result.IsSuccess);
        Assert.Equal("Changed", user.FirstName);
        Assert.Equal(TELEGRAM, user.TelegramUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_WithOnlyMax_Succeeds()
    {
        var user = CreateUser(maxUsername: MAX);

        var result = UpdateUser(user, firstName: "Changed");

        Assert.True(result.IsSuccess);
        Assert.Equal("Changed", user.FirstName);
        Assert.Equal(MAX, user.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_WithBothUsernames_ReturnsUsernameRequiredAndKeepsState()
    {
        var user = CreateUser(telegramUsername: TELEGRAM, maxUsername: MAX);

        var result = UpdateUser(user, firstName: "Changed");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(REQUIRED_CODE, error.Code);
        Assert.Equal(REQUIRED_MESSAGE, error.Message);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Null(error.InvalidField);
        Assert.Equal("Ivan", user.FirstName);
        Assert.Equal(TELEGRAM, user.TelegramUsername?.Value);
        Assert.Equal(MAX, user.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_AddingSecondUsername_ReturnsUsernameRequiredAndKeepsState()
    {
        var user = CreateUser(telegramUsername: TELEGRAM);

        var result = UpdateUser(user, maxUsername: MAX);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(REQUIRED_CODE, error.Code);
        Assert.Equal(TELEGRAM, user.TelegramUsername?.Value);
        Assert.Null(user.MaxUsername);
    }

    [Theory]
    [InlineData("  ")]
    [InlineData("")]
    public void UpdateProfile_ClearingOnlyTelegram_ReturnsUsernameRequiredAndKeepsUsername(
        string telegramUsername)
    {
        var user = CreateUser(telegramUsername: TELEGRAM);

        var result = UpdateUser(user, telegramUsername: telegramUsername);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(REQUIRED_CODE, error.Code);
        Assert.Equal(TELEGRAM, user.TelegramUsername?.Value);
    }

    [Theory]
    [InlineData("  ")]
    [InlineData("")]
    public void UpdateProfile_ClearingOnlyMax_ReturnsUsernameRequiredAndKeepsUsername(
        string maxUsername)
    {
        var user = CreateUser(maxUsername: MAX);

        var result = UpdateUser(user, maxUsername: maxUsername);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(REQUIRED_CODE, error.Code);
        Assert.Equal(MAX, user.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_ClearingTelegram_WhenMaxRemains_Succeeds()
    {
        var user = CreateUser(telegramUsername: TELEGRAM, maxUsername: MAX);

        var result = UpdateUser(user, telegramUsername: "   ");

        Assert.True(result.IsSuccess);
        Assert.Null(user.TelegramUsername);
        Assert.Equal(MAX, user.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_ClearingMax_WhenTelegramRemains_Succeeds()
    {
        var user = CreateUser(telegramUsername: TELEGRAM, maxUsername: MAX);

        var result = UpdateUser(user, maxUsername: "   ");

        Assert.True(result.IsSuccess);
        Assert.Equal(TELEGRAM, user.TelegramUsername?.Value);
        Assert.Null(user.MaxUsername);
    }

    [Fact]
    public void UpdateProfile_ClearingBothUsernames_ReturnsUsernameRequiredAndKeepsUsernames()
    {
        var user = CreateUser(telegramUsername: TELEGRAM, maxUsername: MAX);

        var result = UpdateUser(user, telegramUsername: "   ", maxUsername: "");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(REQUIRED_CODE, error.Code);
        Assert.Equal(TELEGRAM, user.TelegramUsername?.Value);
        Assert.Equal(MAX, user.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_WithNullUsernames_KeepsExistingUsername()
    {
        var user = CreateUser(telegramUsername: TELEGRAM);

        var result = UpdateUser(user, firstName: "Changed");

        Assert.True(result.IsSuccess);
        Assert.Equal(TELEGRAM, user.TelegramUsername?.Value);
        Assert.Null(user.MaxUsername);
    }

    [Fact]
    public void UpdateProfile_WithInvalidUsername_ReportsOnlyTheFormatError()
    {
        var user = CreateUser();

        var result = UpdateUser(user, maxUsername: "not a max username");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("user.updateProfile.maxUsername", error.Code);
        Assert.Equal("maxUsername", error.InvalidField);
    }

    [Fact]
    public void UpdateProfile_WithBothUsernamesAndInvalidUsername_ReportsOnlyTheFormatError()
    {
        var user = CreateUser(telegramUsername: TELEGRAM, maxUsername: MAX);

        var result = UpdateUser(user, telegramUsername: "not a telegram username");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("user.updateProfile.telegramUsername", error.Code);
        Assert.Equal("telegramUsername", error.InvalidField);
        Assert.Equal(TELEGRAM, user.TelegramUsername?.Value);
        Assert.Equal(MAX, user.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_CollectsUsernameRequiredWithOtherErrors()
    {
        var user = CreateUser();

        var result = UpdateUser(user, firstName: "");

        Assert.True(result.IsFailure);
        Assert.Equal(2, result.Error.Errors.Count);
        Assert.Contains(result.Error.Errors, error => error.Code == REQUIRED_CODE);
        Assert.Contains(result.Error.Errors, error => error.Code == "user.updateProfile.firstName");
    }
}
