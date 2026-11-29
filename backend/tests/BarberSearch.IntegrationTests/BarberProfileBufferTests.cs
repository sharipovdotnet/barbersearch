using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BarberSearch.Application.BarberProfiles;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Domain.Bookings;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Перерыв между клиентами на реальной PostgreSQL: настройка профиля хранится в
/// <c>barber_profiles.buffer_minutes</c>, сдвигает следующий доступный старт и не входит
/// в <c>EndAt</c> визита.
/// </summary>
/// <remarks>
/// Сценарий идёт через HTTP-конвейер: услуга 45 минут, буфер 10, существующая бронь
/// 10:00–10:45. Сетка обязана предложить 10:55 (конец визита 11:40), но не 10:45 —
/// буфер резервирует время сразу после визита. Публичная карточка и контекст слотов
/// читают буфер из той же строки профиля, поэтому проверяются отдельно от сетки:
/// иначе ошибка проекции осталась бы незамеченной, пока слоты совпадают случайно.
/// Время задаётся в поясе салона (Europe/Berlin), как в <c>BookingSlotPackingTests</c>.
/// </remarks>
[Collection(IntegrationCollection.Name)]
public sealed class BarberProfileBufferTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly TimeZoneInfo SalonZone =
        TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private readonly PostgresFixture _database;

    public BarberProfileBufferTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task Slots_after_a_booking_include_the_profile_buffer()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync(
            "Buffered Slots Barber",
            durationMinutes: 45,
            bufferMinutes: 10);
        var customer = await app.CreateUserAsync(CustomerEmail("slots"));

        var date = TodayInSalon().AddDays(2);

        // Чужая активная бронь занимает 10:00–10:45; буфер профиля продлевает занятость
        // до 10:55, поэтому следующий визит не может начаться в 10:45.
        await data.CreateBookingAsync(
            barber,
            customer.Id,
            Local(date, 10),
            BookingStatus.Confirmed,
            durationMinutes: 45);

        var slots = await GetSlotsAsync(app.Client, barber, date);

        Assert.Equal(45, slots.DurationMinutes);
        Assert.DoesNotContain(slots.Slots, slot => slot.StartAt == Local(date, 10, 45));

        var next = Assert.Single(slots.Slots, slot => slot.StartAt == Local(date, 10, 55));

        // Конец слота — конец визита, без буфера: 10:55 + 45 минут = 11:40.
        Assert.Equal(Local(date, 11, 40), next.EndAt);

        Assert.All(
            slots.Slots,
            slot => Assert.Equal(45, (slot.EndAt - slot.StartAt).TotalMinutes));
    }

    [Fact(Timeout = 180_000)]
    public async Task Public_card_and_slot_context_read_the_profile_buffer()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync(
            "Buffered Card Barber",
            durationMinutes: 45,
            bufferMinutes: 10);

        using (var response = await app.Client.GetAsync($"api/barbers/{barber.Profile.Id}"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var card = await response.Content
                .ReadFromJsonAsync<BarberProfileResponse>(JsonOptions);
            Assert.NotNull(card);
            Assert.Equal(10, card.BufferMinutes);
        }

        var date = TodayInSalon().AddDays(2);

        await using var scope = app.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IBarberProfileRepository>();

        var context = await repository.GetSlotContextAsync(
            barber.Profile.Id,
            barber.Salon.Id,
            barber.HairService.Id,
            date);

        Assert.True(context.IsSuccess);
        Assert.Equal(10, context.Value.BufferMinutes);
        Assert.Equal(45, context.Value.DurationMinutes);
    }

    private static string CustomerEmail(string scenario)
        => $"profile-buffer-{scenario}-{Guid.NewGuid():N}@barbersearch.test";

    /// <summary>
    /// Местное время салона (Europe/Berlin) как момент UTC.
    /// </summary>
    private static DateTimeOffset Local(DateOnly date, int hour, int minute = 0)
    {
        var unspecified = date.ToDateTime(new TimeOnly(hour, minute));

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(unspecified, SalonZone));
    }

    private static DateOnly TodayInSalon()
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, SalonZone).DateTime);

    private static async Task<BarberSlotsResponse> GetSlotsAsync(
        HttpClient client,
        SeededBarber barber,
        DateOnly date)
    {
        using var response = await client.GetAsync(
            $"api/barbers/{barber.Profile.Id}/slots"
            + $"?date={date:yyyy-MM-dd}&hairServiceId={barber.HairService.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<BarberSlotsResponse>(JsonOptions);
        Assert.NotNull(body);

        return body;
    }
}
