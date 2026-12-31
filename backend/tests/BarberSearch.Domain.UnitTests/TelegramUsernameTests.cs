using BarberSearch.Domain.Common.ValueObjects;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Имя пользователя Telegram как объект-значение: нормализация ведущего <c>@</c> и регистра,
/// границы длины и алфавит, необязательность в <see cref="TelegramUsername.Validate"/> и
/// равенство по каноническому значению.
/// </summary>
/// <remarks>
/// Канонический вид — часть контракта хранения: в агрегатах <c>User</c> и <c>BarberProfile</c>
/// лежит только он, поэтому разные написания одного имени обязаны быть равны, а недопустимый
/// ввод — отклонён с кодом вызывающего сценария.
/// </remarks>
public class TelegramUsernameTests
{
    private const string CANONICAL = "ivan_barber";

    private const string CALLER_CODE = "user.updateProfile.telegramUsername";

    private const string FIELD = "telegramUsername";

    private const string TOO_LONG = "abcdefghijklmnopqrstuvwxyz0123456";

    [Theory]
    [InlineData("@Ivan_Barber", "ivan_barber")]
    [InlineData("  @Ivan_Barber  ", "ivan_barber")]
    [InlineData("Ivan_Barber", "ivan_barber")]
    [InlineData("IVAN_123", "ivan_123")]
    [InlineData("  abcde  ", "abcde")]
    public void Normalize_TrimsStripsAtAndLowercases(string input, string expected)
    {
        Assert.Equal(expected, TelegramUsername.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Normalize_WithBlank_ReturnsEmptyString(string? input)
    {
        Assert.Equal(string.Empty, TelegramUsername.Normalize(input));
    }

    [Fact]
    public void Normalize_StripsOnlyOneLeadingAt()
    {
        Assert.Equal("@ivan", TelegramUsername.Normalize("@@IVAN"));
        Assert.Equal(string.Empty, TelegramUsername.Normalize("  @  "));
        Assert.Equal("name@bar", TelegramUsername.Normalize("Name@Bar"));
    }

    [Theory]
    [InlineData("@Ivan_Barber")]
    [InlineData("Ivan_Barber")]
    [InlineData("  Ivan_Barber  ")]
    public void Create_WithSupportedSpelling_ReturnsCanonicalValue(string input)
    {
        var result = TelegramUsername.Create(input);

        Assert.True(result.IsSuccess);
        Assert.Equal(CANONICAL, result.Value.Value);
    }

    [Fact]
    public void Create_AtLengthBounds_Succeeds()
    {
        var shortest = new string('a', Constants.MIN_TELEGRAM_USERNAME_LENGTH);
        var longest = new string('a', Constants.MAX_TELEGRAM_USERNAME_LENGTH);

        Assert.Equal(5, shortest.Length);
        Assert.Equal(32, longest.Length);
        Assert.Equal(shortest, TelegramUsername.Create(shortest).Value.Value);
        Assert.Equal(longest, TelegramUsername.Create(longest).Value.Value);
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
        var result = TelegramUsername.Create(input);

        Assert.True(result.IsFailure);
        Assert.Equal(TelegramUsername.DEFAULT_ERROR_CODE, result.Error.Code);
        Assert.Equal(FIELD, result.Error.InvalidField);
        Assert.Equal(ErrorType.VALIDATION, result.Error.Type);
        Assert.False(string.IsNullOrWhiteSpace(result.Error.Message));
    }

    [Fact]
    public void Create_WithInvalidValue_UsesDocumentedMessage()
    {
        var result = TelegramUsername.Create("abcd");

        Assert.Equal(
            "Telegram username must be 5 to 32 characters and contain only Latin letters, digits and underscores.",
            result.Error.Message);
    }

    [Fact]
    public void Create_WithInvalidValue_UsesCallerCodeAndField()
    {
        var result = TelegramUsername.Create("ivan-123", CALLER_CODE, "telegram");

        Assert.True(result.IsFailure);
        Assert.Equal(CALLER_CODE, result.Error.Code);
        Assert.Equal("telegram", result.Error.InvalidField);
        Assert.Equal(ErrorType.VALIDATION, result.Error.Type);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_WithoutUsername_ReturnsNoErrorAndNullValue(string? input)
    {
        var error = TelegramUsername.Validate(input, CALLER_CODE, FIELD, out var username);

        Assert.Null(error);
        Assert.Null(username);
    }

    [Fact]
    public void Validate_WithSupportedSpelling_ReturnsCanonicalUsername()
    {
        var error = TelegramUsername.Validate("@Ivan_Barber", CALLER_CODE, FIELD, out var username);

        Assert.Null(error);
        Assert.Equal(CANONICAL, username?.Value);
    }

    [Fact]
    public void Validate_WithInvalidValue_ReturnsCallerCodeAndNullValue()
    {
        var error = TelegramUsername.Validate("ivan-123", CALLER_CODE, FIELD, out var username);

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
        Assert.True(TelegramUsername.IsValid(input));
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
        Assert.False(TelegramUsername.IsValid(input));
    }

    [Fact]
    public void Equality_DifferentSpellingsOfSameUsername_AreEqual()
    {
        var withAt = TelegramUsername.Create("@Ivan_Barber").Value;
        var lower = TelegramUsername.Create("ivan_barber").Value;
        var upper = TelegramUsername.Create("IVAN_BARBER").Value;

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
        var username = TelegramUsername.Create(CANONICAL).Value;

        Assert.True(username.Equals(username));
        Assert.False(username.Equals((TelegramUsername?)null));
        Assert.False(username.Equals(CANONICAL));
        Assert.False(username == null);
        Assert.True(username != null);
        Assert.True((TelegramUsername?)null == null);
    }

    [Fact]
    public void ToString_ReturnsCanonicalValue()
    {
        var username = TelegramUsername.Create("@Ivan_Barber").Value;

        Assert.Equal(CANONICAL, username.ToString());
        Assert.Equal(CANONICAL, username.Value);
        Assert.Equal(CANONICAL, $"{username}");
        Assert.Equal(CANONICAL, (string)username);
    }

    [Fact]
    public void Constants_MatchDocumentedContract()
    {
        Assert.Equal(5, Constants.MIN_TELEGRAM_USERNAME_LENGTH);
        Assert.Equal(32, Constants.MAX_TELEGRAM_USERNAME_LENGTH);
        Assert.Equal("telegramUsername", TelegramUsername.DEFAULT_ERROR_CODE);
    }

    [Fact]
    public void FromStorage_ProducesCanonicalValueWithoutValidation()
    {
        Assert.Equal(CANONICAL, TelegramUsername.FromStorage("  @Ivan_Barber  ").Value);
        Assert.Equal(CANONICAL, TelegramUsername.FromStorage("IVAN_BARBER").Value);

        // Историческая строка не проходит проверку формата, но чтение не должно падать.
        var legacy = TelegramUsername.FromStorage("legacy value with space");

        Assert.Equal("legacy value with space", legacy.Value);
    }
}
