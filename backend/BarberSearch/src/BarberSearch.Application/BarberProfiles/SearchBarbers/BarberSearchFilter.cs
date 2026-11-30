using BarberSearch.Application.Common;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;

namespace BarberSearch.Application.BarberProfiles.SearchBarbers;

/// <summary>
/// Параметры поиска барберов после разбора query string и курсора.
/// </summary>
/// <remarks>
/// <see cref="Limit"/> — это <c>pageSize + 1</c>: лишняя строка нужна, чтобы отличить
/// «страница последняя» от «есть ещё одна», не выполняя отдельный COUNT.
/// </remarks>
/// <param name="City">Город салона; <c>null</c> — фильтр не задан.</param>
/// <param name="SpecializationId">Специализация; <c>null</c> — фильтр не задан.</param>
/// <param name="HairServiceId">
/// Услуга справочника (<c>hair_services.id</c>); <c>null</c> — фильтр не задан.
/// </param>
/// <param name="Date">Дата, на которую у барбера есть рабочий день; <c>null</c> — фильтр не задан.</param>
/// <param name="Language">Язык общения; <c>null</c> — фильтр не задан. Один язык, не мультивыбор.</param>
/// <param name="AdditionalService">
/// Подстрока дополнительной услуги; <c>null</c> — фильтр не задан. Сравнение
/// регистронезависимое (<c>ILIKE</c>) и идёт по любому элементу списка.
/// </param>
/// <param name="Cursor">Позиция продолжения выдачи; <c>null</c> — первая страница.</param>
/// <param name="Limit">Сколько строк прочитать из базы (pageSize + 1).</param>
/// <param name="Location">
/// Геопозиция клиента; <c>null</c> — прежний порядок <c>rating DESC NULLS LAST, id</c>.
/// При заданной позиции репозиторий сортирует по расстоянию до ближайшего активного салона,
/// а рейтинг в порядке не участвует (см. <c>SearchAsync</c>).
/// </param>
/// <param name="SalonType">
/// Тип заведения (<c>salons.type</c>); <c>null</c> — фильтр не задан. Барбер проходит,
/// если хотя бы один его публичный салон имеет этот тип, а не только основной.
/// </param>
public sealed record BarberSearchFilter(
    string? City,
    Guid? SpecializationId,
    Guid? HairServiceId,
    DateOnly? Date,
    Language? Language,
    string? AdditionalService,
    BarberSearchCursor? Cursor,
    int Limit,
    SearchLocation? Location = null,
    SalonType? SalonType = null);
