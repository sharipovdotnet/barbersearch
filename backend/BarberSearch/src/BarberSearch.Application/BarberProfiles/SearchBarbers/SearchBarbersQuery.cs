using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Common;

namespace BarberSearch.Application.BarberProfiles.SearchBarbers;

/// <summary>
/// Запрос поиска барберов с фильтрами и keyset-пагинацией.
/// </summary>
/// <remarks>
/// Пустые фильтры (<c>null</c>, пустая строка, <see cref="Guid.Empty"/>) означают
/// «не фильтровать» и не являются ошибкой. Курсор — непрозрачная строка из предыдущего
/// ответа; битый курсор даёт 400, а не 500.
/// </remarks>
/// <param name="City">Город салона.</param>
/// <param name="SpecializationId">Идентификатор специализации.</param>
/// <param name="HairServiceId">
/// Идентификатор услуги справочника (<c>hair_services.id</c>), а не строки
/// «услуга барбера» (R-20). Вместе с <paramref name="Time"/> задаёт длительность визита.
/// </param>
/// <param name="Date">Дата, на которую барбер работает.</param>
/// <param name="Time">
/// Начало визита в стенных часах салона: <c>HH:mm</c> или <c>HH:mm:ss</c>. Пустая строка
/// или <c>null</c> — без фильтра доступности, любой другой формат — <c>400</c>
/// <c>barberSearch.time.invalid</c>. Работает вместе с <paramref name="Date"/>: если время
/// передано без даты, датой считается «сегодня» по <c>TimeProvider</c> обработчика, потому
/// что часового пояса клиента в контракте нет. Клиенты обычно передают оба параметра.
/// </param>
/// <param name="Cursor">Курсор следующей страницы.</param>
/// <param name="PageSize">Размер страницы; <c>null</c> — значение по умолчанию.</param>
/// <param name="AdditionalService">
/// Строка поиска по дополнительным услугам: пустая строка — без фильтра, иначе
/// регистронезависимая подстрока любого элемента списка. Параметр добавлен в конец,
/// чтобы существующие вызовы записи не переставляли курсор и размер страницы.
/// </param>
/// <param name="Latitude">
/// Широта клиента в градусах (<c>−90..90</c>) для сортировки «сначала ближайшие»;
/// <c>null</c> — гео-режим не запрошен. Вместе с <paramref name="Longitude"/> образует
/// пару: половина пары — <c>400</c> <c>barberSearch.location.invalid</c>.
/// </param>
/// <param name="Longitude">
/// Долгота клиента в градусах (<c>−180..180</c>); <c>null</c> — гео-режим не запрошен.
/// </param>
/// <param name="SalonType">
/// Тип заведения именем enum (<c>Barbershop</c>, <c>hairdressingsalon</c>); пустая строка —
/// без фильтра, неизвестное значение — <c>400</c>. Параметр добавлен в конец, чтобы
/// существующие вызовы записи не переставляли координаты.
/// </param>
public record SearchBarbersQuery(
    string? City,
    Guid? SpecializationId,
    Guid? HairServiceId,
    DateOnly? Date,
    string? Time,
    string? Cursor,
    int? PageSize,
    string? AdditionalService = null,
    double? Latitude = null,
    double? Longitude = null,
    string? SalonType = null) : IQuery<PagedResponse<BarberSearchItemResponse>>;
