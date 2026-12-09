using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Search;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки формата строки снимка последнего поиска: полный круг полей, битые строки,
/// имена перечислений вместо их числовых значений и время в инвариантном <c>HH:mm</c>.
/// </summary>
public sealed class SearchStateCodecTests
{
    private static readonly Guid SpecializationId = Guid.Parse("a1000000-0000-4000-8000-000000000001");
    private static readonly Guid HairServiceId = Guid.Parse("a1000000-0000-4000-8000-000000000002");

    /// <summary>
    /// Все семь фильтров, координаты и момент отправки переживают кодирование и декодирование
    /// без потерь: <see cref="DateOnly"/>, <see cref="TimeOnly"/>, <see cref="Guid"/> и
    /// перечисления не портятся.
    /// </summary>
    [Fact]
    public void EncodeDecode_AllFields_RoundTripsExactly()
    {
        var saved = new SavedSearch
        {
            City = "Тюмень",
            Date = new DateOnly(2026, 11, 20),
            Time = new TimeOnly(14, 30),
            SpecializationId = SpecializationId,
            HairServiceId = HairServiceId,
            AdditionalService = "борода",
            SalonType = SalonType.BeautySalon,
            Latitude = 56.8389,
            Longitude = 60.6057,
            SavedAt = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero),
        };

        var decoded = SearchStateCodec.Decode(SearchStateCodec.Encode(saved));

        Assert.NotNull(decoded);
        Assert.Equal(saved, decoded);

        // Дата, время и перечисление проверяются отдельно: их формат не должен зависеть от
        // культуры машины теста, а запись SavedSearch сравнивает все поля сразу.
        Assert.Equal(new DateOnly(2026, 11, 20), decoded.Date);
        Assert.Equal(new TimeOnly(14, 30), decoded.Time);
        Assert.Equal(SalonType.BeautySalon, decoded.SalonType);
    }

    /// <summary>
    /// Отсутствующий ключ, пустая строка и одни пробелы — это «снимка нет», а не исключение.
    /// </summary>
    [Fact]
    public void Decode_NullOrWhitespace_ReturnsNull()
    {
        Assert.Null(SearchStateCodec.Decode(null));
        Assert.Null(SearchStateCodec.Decode(string.Empty));
        Assert.Null(SearchStateCodec.Decode("   "));
    }

    /// <summary>
    /// Битая строка хранилища не роняет холодный старт: декодер возвращает «снимка нет».
    /// </summary>
    [Fact]
    public void Decode_Garbage_ReturnsNull()
    {
        Assert.Null(SearchStateCodec.Decode("{not json"));
    }

    /// <summary>
    /// Неизвестное имя перечисления читается как «снимка нет»: формат из прошлой версии
    /// приложения не должен бросать исключение.
    /// </summary>
    [Fact]
    public void Decode_UnknownEnumName_ReturnsNull()
    {
        Assert.Null(SearchStateCodec.Decode("{\"salonType\":\"Klingon\"}"));
    }

    /// <summary>
    /// Время не в формате <c>HH:mm</c> — битый снимок: «25:99» или чужие секунды не должны
    /// превращаться в случайный час.
    /// </summary>
    /// <param name="json">Строка снимка с испорченным временем.</param>
    [Theory]
    [InlineData("{\"time\":\"25:99\"}")]
    [InlineData("{\"time\":\"2:30 PM\"}")]
    [InlineData("{\"time\":\"14:30:00\"}")]
    [InlineData("{\"time\":1430}")]
    public void Decode_InvalidTime_ReturnsNull(string json)
    {
        Assert.Null(SearchStateCodec.Decode(json));
    }

    /// <summary>
    /// Время пишется ровно <c>HH:mm</c> в инвариантной культуре: без секунд и без
    /// двенадцатичасовой формы, которую телефон с чужой локалью мог бы подставить.
    /// </summary>
    [Fact]
    public void Encode_TimeIsInvariantHoursAndMinutes()
    {
        var encoded = SearchStateCodec.Encode(new SavedSearch { Time = new TimeOnly(9, 5) });

        Assert.Contains("\"time\":\"09:05\"", encoded);
    }

    /// <summary>
    /// Снимок прошлой версии хранил фильтр языка. Языка в поиске больше нет, но старый файл
    /// обязан прочитаться: неизвестное свойство пропускается, а остальные фильтры остаются.
    /// </summary>
    [Fact]
    public void Decode_OldSnapshotWithLanguage_IgnoresLanguage()
    {
        const string oldSnapshot = """
            {
              "city": "Тюмень",
              "date": "2026-11-20",
              "language": "Ru",
              "additionalService": "борода",
              "salonType": "Barbershop",
              "savedAt": "2026-11-15T12:00:00+00:00"
            }
            """;

        var decoded = SearchStateCodec.Decode(oldSnapshot);

        Assert.NotNull(decoded);
        Assert.Equal("Тюмень", decoded.City);
        Assert.Equal(new DateOnly(2026, 11, 20), decoded.Date);
        Assert.Null(decoded.Time);
        Assert.Equal("борода", decoded.AdditionalService);
        Assert.Equal(SalonType.Barbershop, decoded.SalonType);
    }

    /// <summary>
    /// Перечисления пишутся именами, а не числами: сохранённый снимок переживёт перестановку
    /// значений enum'а. <see cref="SalonType.Barbershop"/> равен единице, поэтому числовая
    /// запись выглядела бы как <c>"salonType":1</c>.
    /// </summary>
    [Fact]
    public void Encode_EnumsAreNames_NotNumbers()
    {
        var encoded = SearchStateCodec.Encode(new SavedSearch
        {
            SalonType = SalonType.Barbershop,
        });

        Assert.Contains("\"salonType\":\"Barbershop\"", encoded);
        Assert.DoesNotContain("\"salonType\":1", encoded);
    }
}
