using BarberSearch.Domain.Salons;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Торговый формат заведения (<see cref="SalonType"/>): значение по умолчанию, сохранение
/// выбранного формата обеими фабриками и отказ на неизвестное число.
/// </summary>
/// <remarks>
/// Формат не заменяет вид места (<see cref="PlaceKind"/>): парикмахерская бывает и публичным
/// салоном, и кабинетом одного мастера. Он задаётся только при создании — перехода нет,
/// как и у вида места, — и не влияет на модерацию и видимость: это классификация заведения,
/// а не состояние салона.
/// </remarks>
public class SalonTypeTests
{
    [Fact]
    public void Create_WithoutType_DefaultsToBarbershop()
    {
        var salon = CreateAdminSalon();

        Assert.Equal(SalonType.Barbershop, salon.Type);
        Assert.Equal(SalonModerationStatus.Active, salon.ModerationStatus);
        Assert.True(salon.IsListed);
    }

    [Fact]
    public void SubmitByOwner_WithoutType_DefaultsToBarbershop()
    {
        var salon = CreateOwnerSalon();

        Assert.Equal(SalonType.Barbershop, salon.Type);
        Assert.Equal(SalonModerationStatus.Pending, salon.ModerationStatus);
    }

    [Theory]
    [InlineData(SalonType.Barbershop)]
    [InlineData(SalonType.HairdressingSalon)]
    [InlineData(SalonType.ColorStudio)]
    [InlineData(SalonType.BeautySalon)]
    public void Create_WithKnownType_KeepsIt(SalonType type)
    {
        var salon = CreateAdminSalon(type);

        Assert.Equal(type, salon.Type);
    }

    [Theory]
    [InlineData(SalonType.Barbershop)]
    [InlineData(SalonType.HairdressingSalon)]
    [InlineData(SalonType.ColorStudio)]
    [InlineData(SalonType.BeautySalon)]
    public void SubmitByOwner_WithKnownType_KeepsIt(SalonType type)
    {
        var salon = CreateOwnerSalon(type);

        Assert.Equal(type, salon.Type);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(99)]
    public void Create_WithUndefinedType_ReturnsTypeUnknown(int value)
    {
        var result = Salon.Create(
            "Unknown Type Salon",
            "Tverskaya 1",
            "Moscow",
            "RU",
            "Europe/Moscow",
            55.7558,
            37.6173,
            type: (SalonType)value);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.VALIDATION, result.Error.Errors[0].Type);
        Assert.Equal("salon.type.unknown", result.Error.Errors[0].Code);
        Assert.Equal("type", result.Error.Errors[0].InvalidField);
    }

    [Fact]
    public void SubmitByOwner_WithUndefinedType_ReturnsTypeUnknown()
    {
        var result = Salon.SubmitByOwner(
            Guid.CreateVersion7(),
            "Unknown Type Salon",
            "Tverskaya 1",
            "Moscow",
            "RU",
            "Europe/Moscow",
            55.7558,
            37.6173,
            kind: PlaceKind.SoloStudio,
            isListed: false,
            type: (SalonType)99);

        Assert.True(result.IsFailure);
        Assert.Equal("salon.type.unknown", result.Error.Errors[0].Code);
    }

    [Fact]
    public void Create_WithUndefinedTypeAndBlankName_ReportsBothErrors()
    {
        var result = Salon.Create(
            "   ",
            "Tverskaya 1",
            "Moscow",
            "RU",
            "Europe/Moscow",
            55.7558,
            37.6173,
            type: (SalonType)99);

        Assert.True(result.IsFailure);
        Assert.Contains(result.Error.Errors, error => error.Code == "salon.name");
        Assert.Contains(result.Error.Errors, error => error.Code == "salon.type.unknown");
    }

    [Fact]
    public void Type_IsOrthogonalToPlaceKind()
    {
        var hairdressingSoloCabinet = CreateOwnerSalon(
            SalonType.HairdressingSalon,
            kind: PlaceKind.SoloStudio,
            isListed: false);

        Assert.Equal(SalonType.HairdressingSalon, hairdressingSoloCabinet.Type);
        Assert.Equal(PlaceKind.SoloStudio, hairdressingSoloCabinet.Kind);
        Assert.False(hairdressingSoloCabinet.IsListed);
        Assert.Equal(SalonModerationStatus.Active, hairdressingSoloCabinet.ModerationStatus);

        var colorStudioInStaffedSalon = CreateAdminSalon(
            SalonType.ColorStudio,
            kind: PlaceKind.Salon);

        Assert.Equal(SalonType.ColorStudio, colorStudioInStaffedSalon.Type);
        Assert.Equal(PlaceKind.Salon, colorStudioInStaffedSalon.Kind);
    }

    [Fact]
    public void Type_DoesNotChangeModerationAndVisibility()
    {
        var pendingBarbershop = CreateOwnerSalon(SalonType.Barbershop);
        var pendingBeautySalon = CreateOwnerSalon(SalonType.BeautySalon);

        Assert.Equal(pendingBarbershop.ModerationStatus, pendingBeautySalon.ModerationStatus);
        Assert.Equal(pendingBarbershop.IsActive, pendingBeautySalon.IsActive);
        Assert.Equal(pendingBarbershop.IsListed, pendingBeautySalon.IsListed);
        Assert.Null(pendingBeautySalon.ReviewedAt);
    }

    [Fact]
    public void SalonType_HasStablePersistedValues()
    {
        // Числа — часть схемы: значения лежат в salons.type и закреплены ограничением
        // ck_salons_type, поэтому перестановка значений была бы миграцией данных.
        var values = Enum.GetValues<SalonType>()
            .Select(value => (Name: value.ToString(), Number: (int)value))
            .ToDictionary(item => item.Name, item => item.Number);

        Assert.Equal(1, values[nameof(SalonType.Barbershop)]);
        Assert.Equal(2, values[nameof(SalonType.HairdressingSalon)]);
        Assert.Equal(3, values[nameof(SalonType.ColorStudio)]);
        Assert.Equal(4, values[nameof(SalonType.BeautySalon)]);
        Assert.Equal(4, values.Count);
    }

    [Fact]
    public void Type_HasNoPublicSetter()
    {
        var property = typeof(Salon).GetProperty(nameof(Salon.Type));

        Assert.NotNull(property);
        Assert.Null(property!.GetSetMethod(nonPublic: false));
        Assert.NotNull(property.GetSetMethod(nonPublic: true));
    }

    private static Salon CreateAdminSalon(
        SalonType type = SalonType.Barbershop,
        PlaceKind kind = PlaceKind.Salon,
        bool isListed = true)
        => Salon.Create(
            "Admin Salon",
            "Tverskaya 1",
            "Moscow",
            "RU",
            "Europe/Moscow",
            55.7558,
            37.6173,
            kind: kind,
            isListed: isListed,
            type: type).Value;

    private static Salon CreateOwnerSalon(
        SalonType type = SalonType.Barbershop,
        PlaceKind kind = PlaceKind.Salon,
        bool isListed = true)
        => Salon.SubmitByOwner(
            Guid.CreateVersion7(),
            "Owner Salon",
            "Tverskaya 1",
            "Moscow",
            "RU",
            "Europe/Moscow",
            55.7558,
            37.6173,
            kind: kind,
            isListed: isListed,
            type: type).Value;
}
