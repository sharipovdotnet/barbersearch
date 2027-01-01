using BarberSearch.Domain.Users;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Имя MAX в агрегате <see cref="User"/>: необязательность при создании, смена, очистка
/// и сохранение при <c>null</c>.
/// </summary>
public class UserMaxUsernameTests
{
    private const string USERNAME = "ivan_barber";

    private const string CANONICAL = USERNAME;

    private static User CreateUser(
        string? maxUsername = null,
        string? telegramUsername = null)
        => User.Create(
            "barber@example.com",
            "hash",
            "Ivan",
            "Petrov",
            telegramUsername: telegramUsername,
            maxUsername: maxUsername).Value;

    private static UnitResult<Failure> UpdateMaxUsername(User user, string? maxUsername)
        => user.UpdateProfile("Ivan", "Petrov", null, null, maxUsername: maxUsername);

    [Fact]
    public void Create_WithoutMaxUsername_LeavesItAbsent()
    {
        var user = CreateUser();

        Assert.Null(user.MaxUsername);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithBlankMaxUsername_LeavesItAbsent(string? maxUsername)
    {
        var user = CreateUser(maxUsername);

        Assert.Null(user.MaxUsername);
    }

    [Theory]
    [InlineData("@Ivan_Barber")]
    [InlineData("Ivan_Barber")]
    [InlineData("  IVAN_BARBER  ")]
    public void Create_WithMaxUsername_StoresCanonicalValue(string maxUsername)
    {
        var user = CreateUser(maxUsername);

        Assert.Equal(CANONICAL, user.MaxUsername?.Value);
    }

    [Fact]
    public void Create_WithInvalidMaxUsername_ReturnsValidationFailure()
    {
        var result = User.Create(
            "barber@example.com",
            "hash",
            "Ivan",
            "Petrov",
            maxUsername: "ivan-123");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("user.maxUsername", error.Code);
        Assert.Equal("maxUsername", error.InvalidField);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
    }

    [Fact]
    public void Create_WithInvalidMaxUsername_CollectsErrorWithOthers()
    {
        var result = User.Create("", "hash", "Ivan", "Petrov", maxUsername: "ivan-123");

        Assert.True(result.IsFailure);
        Assert.Equal(2, result.Error.Errors.Count);
        Assert.Contains(result.Error.Errors, error => error.Code == "user.email");
        Assert.Contains(result.Error.Errors, error => error.Code == "user.maxUsername");
    }

    [Fact]
    public void UpdateProfile_WithMaxUsername_StoresCanonicalValue()
    {
        var user = CreateUser("old_name");

        var result = UpdateMaxUsername(user, " @New_Name ");

        Assert.True(result.IsSuccess);
        Assert.Equal("new_name", user.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_WithDifferentSpelling_SameSizeNormalized()
    {
        var user = CreateUser();

        var result = UpdateMaxUsername(user, "  @Ivan_Barber  ");

        Assert.True(result.IsSuccess);
        Assert.Equal(CANONICAL, user.MaxUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_WithNullMaxUsername_KeepsStoredValue()
    {
        var user = CreateUser(USERNAME);

        var result = UpdateMaxUsername(user, null);

        Assert.True(result.IsSuccess);
        Assert.Equal(CANONICAL, user.MaxUsername?.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void UpdateProfile_WithBlankMaxUsername_ClearsUsername(string maxUsername)
    {
        var user = CreateUser(USERNAME, telegramUsername: "telegram_barber");

        var result = UpdateMaxUsername(user, maxUsername);

        Assert.True(result.IsSuccess);
        Assert.Null(user.MaxUsername);
        Assert.Equal("telegram_barber", user.TelegramUsername?.Value);
    }

    [Fact]
    public void UpdateProfile_WithInvalidMaxUsername_KeepsState()
    {
        var user = CreateUser(USERNAME);

        var result = user.UpdateProfile(
            "Changed",
            "Petrov",
            null,
            null,
            maxUsername: "ivan-123");

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("user.updateProfile.maxUsername", error.Code);
        Assert.Equal("maxUsername", error.InvalidField);
        Assert.Equal("Ivan", user.FirstName);
        Assert.Equal(CANONICAL, user.MaxUsername?.Value);
    }
}
