using BarberSearch.Domain.Common.ValueObjects;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Имя пользователя MAX как объект-значение: нормализация ведущего <c>@</c> и регистра,
/// границы длины и алфавит, необязательность в <see cref="MaxUsername.Validate"/> и
/// равенство по каноническому значению.
/// </summary>
/// <remarks>
/// Канонический вид — часть контракта хранения: в агрегатах <c>User</c> и <c>BarberProfile</c>
/// лежит только он, поэтому разные написания одного имени обязаны быть равны, а недопустимый
/// ввод — отклонён с кодом вызывающего сценария.
/// </remarks>
public class MaxUsernameTests
{
    private const string CANONICAL = "ivan_barber";

    private const string CALLER_CODE = "user.updateProfile.maxUsername";

    private const string FIELD = "maxUsername";

    private const string TOO_LONG = "abcdefghijklmnopqrstuvwxyz0123456";

    [Theory]
    [InlineData("@Ivan_Barber", "ivan_barber")]
    [InlineData("  @Ivan_Barber  ", "ivan_barber")]
    [InlineData("Ivan_Barber", "ivan_barber")]
    [InlineData("IVAN_123", "ivan_123")]
    [InlineData("  abcde  ", "abcde")]
    public void Normalize_TrimsStripsAtAndLowercases(string input, string expected)
    {
        Assert.Equal(expected, MaxUsername.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Normalize_WithBlank_ReturnsEmptyString(string? input)
    {
        Assert.Equal(string.Empty, MaxUsername.Normalize(input));
    }

    [Fact]
    public void Normalize_StripsOnlyOneLeadingAt()
    {
        Assert.Equal("@ivan", MaxUsername.Normalize("@@IVAN"));
        Assert.Equal(string.Empty, MaxUsername.Normalize("  @  "));
        Assert.Equal("name@bar", MaxUsername.Normalize("Name@Bar"));
    }

    [Theory]
    [InlineData("@Ivan_Barber")]
    [InlineData("Ivan_Barber")]
    [InlineData("  Ivan_Barber  ")]
    public void Create_WithSupportedSpelling_ReturnsCanonicalValue(string input)
    {
        var result = MaxUsername.Create(input);

        Assert.True(result.IsSuccess);
        Assert.Equal(CANONICAL, result.Value.Value);
    }

    [Fact]
    public void Create_AtLengthBounds_Succeeds()
    {
        var shortest = new string('a', Constants.MIN_MAX_USERNAME_LENGTH);
        var longest = new string('a', Constants.MAX_MAX_USERNAME_LENGTH);

        Assert.Equal(5, shortest.Length);
        Assert.Equal(32, longest.Length);
        Assert.Equal(shortest, MaxUsername.Create(shortest).Value.Value);
        Assert.Equal(longest, MaxUsername.Create(longest).Value.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abcd")]
    [InlineData(TOO_LONG)]
    [InlineData("иван_123")]
    [InlineData("ivan-123")]
    [InlineData("ivan 123")]
    [InlineData("ivan.123")]
    [InlineData("ivan@bar")]
    [InlineData("@@ivan")]
    [InlineData("@")]
    public void Create_WithInvalidValue_ReturnsDefaultError(string? input)
    {
        var result = MaxUsername.Create(input);

        Assert.True(result.IsFailure);
        Assert.Equal(MaxUsername.DEFAULT_ERROR_CODE, result.Error.Code);
        Assert.Equal(FIELD, result.Error.InvalidField);
        Assert.Equal(ErrorType.VALIDATION, result.Error.Type);
        Assert.False(string.IsNullOrWhiteSpace(result.Error.Message));
    }

    [Fact]
    public void Create_WithInvalidValue_UsesDocumentedMessage()
    {
        var result = MaxUsername.Create("abcd");

        Assert.Equal(
            "Max username must be 5 to 32 characters and contain only Latin letters, digits and underscores.",
            result.Error.Message);
    }

    [Fact]
    public void Create_WithInvalidValue_UsesCallerCodeAndField()
    {
        var result = MaxUsername.Create("ivan-123", CALLER_CODE, "max");

        Assert.True(result.IsFailure);
        Assert.Equal(CALLER_CODE, result.Error.Code);
        Assert.Equal("max", result.Error.InvalidField);
        Assert.Equal(ErrorType.VALIDATION, result.Error.Type);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_WithoutUsername_ReturnsNoErrorAndNullValue(string? input)
    {
        var error = MaxUsername.Validate(input, CALLER_CODE, FIELD, out var username);

        Assert.Null(error);
        Assert.Null(username);
    }

    [Fact]
    public void Validate_WithSupportedSpelling_ReturnsCanonicalUsername()
    {
        var error = MaxUsername.Validate("@Ivan_Barber", CALLER_CODE, FIELD, out var username);

        Assert.Null(error);
        Assert.Equal(CANONICAL, username?.Value);
    }

    [Fact]
    public void Validate_WithInvalidValue_ReturnsCallerCodeAndNullValue()
    {
        var error = MaxUsername.Validate("ivan-123", CALLER_CODE, FIELD, out var username);

        Assert.NotNull(error);
        Assert.Equal(CALLER_CODE, error.Code);
        Assert.Equal(FIELD, error.InvalidField);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Null(username);
    }

    [Theory]
    [InlineData("abcde")]
    [InlineData("ivan_barber")]
    [InlineData("Ivan_123")]
    public void IsValid_WithAllowedCharacters_ReturnsTrue(string input)
    {
        Assert.True(MaxUsername.IsValid(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abcd")]
    [InlineData(TOO_LONG)]
    [InlineData("@ivan_barber")]
    [InlineData("иван_123")]
    [InlineData("ivan-123")]
    [InlineData("ivan.bar")]
    [InlineData("ivan bar")]
    [InlineData("ivan@bar")]
    [InlineData("ivan$bar")]
    public void IsValid_WithInvalidValue_ReturnsFalse(string? input)
    {
        Assert.False(MaxUsername.IsValid(input));
    }

    [Fact]
    public void Equality_DifferentSpellingsOfSameUsername_AreEqual()
    {
        var withAt = MaxUsername.Create("@Ivan_Barber").Value;
        var lower = MaxUsername.Create("ivan_barber").Value;
        var upper = MaxUsername.Create("IVAN_BARBER").Value;

        Assert.Equal(withAt, lower);
        Assert.Equal(lower, upper);
        Assert.True(withAt == lower);
        Assert.False(withAt != lower);
        Assert.Equal(withAt.GetHashCode(), lower.GetHashCode());
        Assert.Equal(lower.GetHashCode(), upper.GetHashCode());
    }

    [Fact]
    public void Equality_WithItselfAndNull_BehavesAsReferenceValue()
    {
        var username = MaxUsername.Create(CANONICAL).Value;

        Assert.True(username.Equals(username));
        Assert.False(username.Equals((MaxUsername?)null));
        Assert.False(username.Equals(CANONICAL));
        Assert.False(username == null);
        Assert.True(username != null);
        Assert.True((MaxUsername?)null == null);
    }

    [Fact]
    public void ToString_ReturnsCanonicalValue()
    {
        var username = MaxUsername.Create("@Ivan_Barber").Value;

        Assert.Equal(CANONICAL, username.ToString());
        Assert.Equal(CANONICAL, username.Value);
        Assert.Equal(CANONICAL, $"{username}");
        Assert.Equal(CANONICAL, (string)username);
    }

    [Fact]
    public void Constants_MatchDocumentedContract()
    {
        Assert.Equal(5, Constants.MIN_MAX_USERNAME_LENGTH);
        Assert.Equal(32, Constants.MAX_MAX_USERNAME_LENGTH);
        Assert.Equal("maxUsername", MaxUsername.DEFAULT_ERROR_CODE);
    }

    [Fact]
    public void FromStorage_ProducesCanonicalValueWithoutValidation()
    {
        Assert.Equal(CANONICAL, MaxUsername.FromStorage("  @Ivan_Barber  ").Value);
        Assert.Equal(CANONICAL, MaxUsername.FromStorage("IVAN_BARBER").Value);

        // Историческая строка не проходит проверку формата, но чтение не должно падать.
        var legacy = MaxUsername.FromStorage("legacy value with space");

        Assert.Equal("legacy value with space", legacy.Value);
    }
}
