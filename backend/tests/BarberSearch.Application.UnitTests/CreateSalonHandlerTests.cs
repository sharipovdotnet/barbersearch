using BarberSearch.Application.Salons.CreateSalon;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.Salons.CreateSalon;
using BarberSearch.Domain.Salons;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Создание салона администратором: обработчик передаёт поля запроса в доменную фабрику
/// и возвращает идентификатор сохранённого салона.
/// </summary>
/// <remarks>
/// Админский путь не открывает транзакцию и не привязывает салон к профилю — это делает
/// <c>CreateOwnSalonHandler</c>. Здесь проверяется только сквозная передача торгового
/// формата: значение из запроса доходит до сохранённого агрегата, а запрос без явного
/// формата создаёт барбершоп.
/// </remarks>
public class CreateSalonHandlerTests
{
    [Fact]
    public async Task Handle_WithColorStudioType_PersistsSalonType()
    {
        var salons = new FakeSalonRepository();
        var handler = new CreateSalonHandler(
            salons,
            NullLogger<CreateSalonHandler>.Instance);

        var result = await handler.Handle(
            new CreateSalonCommand(NewRequest("Color Studio") with
            {
                Type = SalonType.ColorStudio
            }),
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var salon = Assert.Single(salons.Salons);
        Assert.Equal(result.Value, salon.Id);
        Assert.Equal(SalonType.ColorStudio, salon.Type);
        Assert.Equal(1, salons.AddCalls);
    }

    [Fact]
    public async Task Handle_WithoutType_DefaultsToBarbershop()
    {
        var salons = new FakeSalonRepository();
        var handler = new CreateSalonHandler(
            salons,
            NullLogger<CreateSalonHandler>.Instance);

        var result = await handler.Handle(
            new CreateSalonCommand(NewRequest()),
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        // Запрос без явного формата — старый клиент: контракт подставляет барбершоп,
        // и именно этот дефолт обязан оказаться в салоне.
        var salon = Assert.Single(salons.Salons);
        Assert.Equal(SalonType.Barbershop, salon.Type);
        Assert.Equal(1, salons.AddCalls);
    }

    private static CreateSalonRequest NewRequest(string name = "Admin Salon")
        => new(
            name,
            "Tverskaya 1",
            "Moscow",
            "RU",
            "Europe/Moscow",
            55.7558,
            37.6173,
            null,
            null,
            null);
}
