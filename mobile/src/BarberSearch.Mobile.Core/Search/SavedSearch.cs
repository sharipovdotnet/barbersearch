using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;

namespace BarberSearch.Mobile.Core.Search;

/// <summary>
/// Последний отправленный поиск: фильтры, координаты и момент отправки.
/// </summary>
/// <remarks>
/// Снимок пишется в момент ручного поиска, а не при правке формы: фильтры уходят в запрос
/// только по «Найти», и восстановленная форма должна показывать именно то, что человек
/// искал, а не недописанный черновик.
/// </remarks>
public sealed record SavedSearch
{
    /// <summary>Город; пустая строка — фильтра нет.</summary>
    public string City { get; init; } = string.Empty;

    /// <summary>Дата, на которую искали; <c>null</c> — без даты.</summary>
    public DateOnly? Date { get; init; }

    /// <summary>Специализация справочника; <c>null</c> — без фильтра.</summary>
    public Guid? SpecializationId { get; init; }

    /// <summary>Услуга справочника; <c>null</c> — без фильтра.</summary>
    public Guid? HairServiceId { get; init; }

    /// <summary>Язык общения; <c>null</c> — без фильтра.</summary>
    public Language? Language { get; init; }

    /// <summary>Подстрока дополнительной услуги; пустая строка — фильтра нет.</summary>
    public string AdditionalService { get; init; } = string.Empty;

    /// <summary>Тип заведения; <c>null</c> — без фильтра.</summary>
    public SalonType? SalonType { get; init; }

    /// <summary>Широта, с которой ушёл запрос; <c>null</c> — запрос был без координат.</summary>
    public double? Latitude { get; init; }

    /// <summary>Долгота, с которой ушёл запрос; <c>null</c> — запрос был без координат.</summary>
    public double? Longitude { get; init; }

    /// <summary>Момент отправки запроса по UTC: по нему считается срок жизни снимка.</summary>
    public DateTimeOffset SavedAt { get; init; }
}
