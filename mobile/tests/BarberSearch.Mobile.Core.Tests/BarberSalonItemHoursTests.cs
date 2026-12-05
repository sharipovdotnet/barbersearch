using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки признака <see cref="BarberSalonItem.CanEditHours"/>: кнопка «Часы работы» есть
/// только у владельца и только когда бэкенд прислал поле.
/// </summary>
/// <remarks>
/// <c>null</c> и пустой список — разные вещи. <c>null</c> значит «старый бэкенд поля не
/// знает», и действия нет, как в карточке веба (<c>salon.workingHours !== null</c>); пустой
/// список — законное «часы не заданы», и владелец должен иметь возможность их задать.
/// </remarks>
public sealed class BarberSalonItemHoursTests
{
    [Fact]
    public void CanEditHours_MissingField_IsHidden()
    {
        var item = new BarberSalonItem(
            BarberCabinetData.SalonSummary(ownerUserId: BarberCabinetFixtures.CustomerId),
            canEdit: true);

        Assert.Null(item.WorkingHours);
        Assert.False(item.HasWorkingHoursField);
        Assert.False(item.CanEditHours);
    }

    [Fact]
    public void CanEditHours_EmptyHoursAsOwner_IsShown()
    {
        var item = new BarberSalonItem(
            BarberCabinetData.SalonSummary(ownerUserId: BarberCabinetFixtures.CustomerId)
                with
                {
                    WorkingHours = [],
                },
            canEdit: true);

        Assert.True(item.HasWorkingHoursField);
        Assert.Empty(item.WorkingHours!);
        Assert.True(item.CanEditHours);
    }

    [Fact]
    public void CanEditHours_HoursButNotOwner_IsHidden()
    {
        var item = new BarberSalonItem(
            BarberCabinetData.SalonSummary(ownerUserId: BarberCabinetFixtures.CustomerId)
                with
                {
                    WorkingHours = [],
                },
            canEdit: false);

        Assert.True(item.HasWorkingHoursField);
        Assert.False(item.CanEditHours);
    }
}
