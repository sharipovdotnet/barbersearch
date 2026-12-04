using BarberSearch.Application.QuickSignIn;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Перец к 4-значному коду: детерминированное применение и отказ от пустого значения.
/// </summary>
/// <remarks>
/// Порядок «код, затем перец» — контракт: смена порядка инвалидирует все привязки.
/// Сам перец не логируется, поэтому тесты проверяют только применение и валидацию
/// конструктора, а не длину значения: длину проверяет <c>StartupSettings</c> до старта хоста.
/// </remarks>
public class PinPepperTests
{
    private const string Pepper = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void Apply_WithSamePepperAndPin_IsDeterministic()
    {
        var pepper = new PinPepper(Pepper);

        Assert.Equal(pepper.Apply("1234"), pepper.Apply("1234"));
    }

    [Fact]
    public void Apply_WithAnotherPepper_ReturnsDifferentValue()
    {
        var first = new PinPepper(Pepper);
        var second = new PinPepper(Pepper + "x");

        Assert.NotEqual(first.Apply("1234"), second.Apply("1234"));
    }

    [Fact]
    public void Apply_AppendsThePepperToThePin()
    {
        var pepper = new PinPepper(Pepper);

        var result = pepper.Apply("1234");

        Assert.Equal("1234" + Pepper, result);
        Assert.StartsWith("1234", result);
        Assert.EndsWith(Pepper, result);
    }

    [Fact]
    public void Constructor_WithNullPepper_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new PinPepper(null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_WithEmptyPepper_Throws(string pepper)
    {
        Assert.Throws<ArgumentException>(() => new PinPepper(pepper));
    }
}
