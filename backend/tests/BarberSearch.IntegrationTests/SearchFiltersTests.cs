using System.Net;
using System.Text.Json;
using BarberSearch.Domain.HairServices;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Фильтры поиска: подстрока дополнительной услуги, а также сочетания с городом,
/// специализацией и услугой. Язык в поиске не фильтруется — параметра больше нет,
/// языки остаются только в ответе карточки.
/// </summary>
/// <remarks>
/// Дополнительные услуги — свободные строки, поэтому фильтр ищет подстроку без учёта
/// регистра в любом элементе списка и не трактует <c>%</c> как шаблон. Комбинации
/// проверяются на одном профиле с реальными связями: город, специализация и услуга
/// строятся доменными фабриками, а не SQL-вставками. Фильтр доступности по времени —
/// в <see cref="SearchTimeFilterTests"/>.
/// </remarks>
[Collection(IntegrationCollection.Name)]
public sealed class SearchFiltersTests
{
    private static readonly string[] ExpectedAdditionalServices =
        ["Бритьё головы", "Камуфляж седины", "Уход за бородой"];

    private readonly PostgresFixture _database;

    public SearchFiltersTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task Additional_service_filter_matches_any_substring_case_insensitively()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);

        var beard = await data.CreateBarberProfileAsync(
            "Beard Barber",
            additionalServices: ["Оформление бороды", "Бритьё головы"]);
        var head = await data.CreateBarberProfileAsync(
            "Head Barber",
            additionalServices: ["Бритьё головы"]);
        var plain = await data.CreateBarberProfileAsync("Plain Barber");

        Assert.Equal(
            new[] { beard.Id },
            await ReadIdsAsync(app.Client, AdditionalServiceUrl("бород")));
        Assert.Equal(
            new[] { beard.Id },
            await ReadIdsAsync(app.Client, AdditionalServiceUrl("БОРОД")));
        Assert.Equal(
            new[] { beard.Id, head.Id },
            await ReadIdsAsync(app.Client, AdditionalServiceUrl("БРИТЬЁ")));
        Assert.Empty(
            await ReadIdsAsync(app.Client, AdditionalServiceUrl("массаж")));

        // `%` — литерал, а не шаблон: без экранирования фильтр нашёл бы все профили.
        Assert.Empty(
            await ReadIdsAsync(app.Client, AdditionalServiceUrl("100%")));

        Assert.Equal(
            new[] { beard.Id, head.Id, plain.Id },
            await ReadIdsAsync(app.Client, "api/barbers?additionalService="));
    }

    [Fact(Timeout = 180_000)]
    public async Task Additional_services_endpoint_returns_distinct_values()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);

        await data.CreateBarberProfileAsync(
            "First Barber",
            additionalServices: ["Уход за бородой", "Бритьё головы"]);
        await data.CreateBarberProfileAsync(
            "Second Barber",
            additionalServices: ["Бритьё головы", "Камуфляж седины"]);
        await data.CreateBarberProfileAsync("Third Barber");

        using var response = await app.Client.GetAsync("api/barbers/additional-services");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        var values = JsonSerializer.Deserialize<List<string>>(body);

        Assert.NotNull(values);
        Assert.Equal(ExpectedAdditionalServices, values);
    }

    [Fact(Timeout = 180_000)]
    public async Task Filters_combine_with_city_specialization_and_service()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);

        var profile = await data.CreateBarberProfileAsync("Combined Barber");
        await data.AttachSalonAsync(profile.Id, "Москва");

        var specialization = await data.CreateSpecializationAsync("Комбо-специализация");
        await data.AddSpecializationAsync(profile.Id, specialization.Id);

        var hairService = await data.CreateHairServiceAsync(
            "Комбо-услуга",
            ServiceCategory.Beard,
            defaultDurationMinutes: 30);
        await data.AttachHairServiceAsync(profile.Id, hairService.Id);

        var moscow = Uri.EscapeDataString("Москва");
        var berlin = Uri.EscapeDataString("Берлин");

        Assert.Equal(
            new[] { profile.Id },
            await ReadIdsAsync(
                app.Client,
                $"api/barbers?city={moscow}"));
        Assert.Empty(
            await ReadIdsAsync(
                app.Client,
                $"api/barbers?city={berlin}"));
        Assert.Equal(
            new[] { profile.Id },
            await ReadIdsAsync(
                app.Client,
                $"api/barbers?hairServiceId={hairService.Id}"));
        Assert.Equal(
            new[] { profile.Id },
            await ReadIdsAsync(
                app.Client,
                $"api/barbers?specializationId={specialization.Id}"));
        Assert.Empty(
            await ReadIdsAsync(
                app.Client,
                $"api/barbers?specializationId={Guid.NewGuid()}"));
        Assert.Equal(
            new[] { profile.Id },
            await ReadIdsAsync(
                app.Client,
                $"api/barbers?city={moscow}"
                + $"&specializationId={specialization.Id}"
                + $"&hairServiceId={hairService.Id}"));
    }

    private static string AdditionalServiceUrl(string term)
        => $"api/barbers?additionalService={Uri.EscapeDataString(term)}";

    private static async Task<List<Guid>> ReadIdsAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);

        return document.RootElement
            .GetProperty("items")
            .EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid())
            .ToList();
    }
}
