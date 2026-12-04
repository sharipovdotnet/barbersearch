using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Search;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки формата строки снимка последнего поиска: полный круг полей, битые строки
/// и имена перечислений вместо их числовых значений.
/// </summary>
public sealed class SearchStateCodecTests
{
    private static readonly Guid SpecializationId = Guid.Parse("a1000000-0000-4000-8000-000000000001");
    private static readonly Guid HairServiceId = Guid.Parse("a1000000-0000-4000-8000-000000000002");

    /// <summary>
    /// Все семь фильтров, координаты и момент отправки переживают кодирование и декодирование
    /// без потерь: <see cref="DateOnly"/>, <see cref="Guid"/> и перечисления не портятся.
    /// </summary>
    [Fact]
    public void EncodeDecode_AllFields_RoundTripsExactly()
    {
        var saved = new SavedSearch
        {
            City = "Тюмень",
            Date = new DateOnly(2026, 11, 20),
            SpecializationId = SpecializationId,
            HairServiceId = HairServiceId,
            Language = Language.En,
            AdditionalService = "борода",
            SalonType = SalonType.BeautySalon,
            Latitude = 56.8389,
            Longitude = 60.6057,
            SavedAt = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero),
        };

        var decoded = SearchStateCodec.Decode(SearchStateCodec.Encode(saved));

        Assert.NotNull(decoded);
        Assert.Equal(saved, decoded);

        // Дата и перечисления проверяются отдельно: их формат не должен зависеть от культуры
        // машины теста, а запись SavedSearch сравнивает все поля сразу.
        Assert.Equal(new DateOnly(2026, 11, 20), decoded.Date);
        Assert.Equal(Language.En, decoded.Language);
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
        Assert.Null(SearchStateCodec.Decode("{\"language\":\"Klingon\"}"));
    }

    /// <summary>
    /// Перечисления пишутся именами, а не числами: сохранённый снимок переживёт перестановку
    /// значений enum'а. <see cref="Language.Ru"/> и <see cref="SalonType.Barbershop"/> равны
    /// единице, поэтому числовая запись выглядела бы как <c>"language":1</c>.
    /// </summary>
    [Fact]
    public void Encode_EnumsAreNames_NotNumbers()
    {
        var encoded = SearchStateCodec.Encode(new SavedSearch
        {
            Language = Language.Ru,
            SalonType = SalonType.Barbershop,
        });

        Assert.Contains("\"language\":\"Ru\"", encoded);
        Assert.Contains("\"salonType\":\"Barbershop\"", encoded);
        Assert.DoesNotContain("\"language\":1", encoded);
        Assert.DoesNotContain("\"salonType\":1", encoded);
    }
}
