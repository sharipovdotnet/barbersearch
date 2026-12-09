using System.Globalization;
using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Salons;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.BarberProfiles.SearchBarbers;

/// <summary>
/// Обработчик поиска барберов.
/// </summary>
/// <remarks>
/// Обработчик отвечает за контракт пагинации: проверяет размер страницы и пару координат
/// клиента, декодирует курсор, читает на одну строку больше запрошенного и кодирует курсор
/// следующей страницы. Здесь же разбирается <c>time</c> фильтра доступности: без даты он
/// получает «сегодня» из <see cref="TimeProvider"/>, а не системных часов. Сами фильтры
/// и порядок строит репозиторий — один SQL-запрос с проекцией в
/// <see cref="BarberSearchItemResponse"/>, без Include коллекций: без координат
/// это <c>rating DESC NULLS LAST, id</c>, с координатами — расстояние до ближайшего активного
/// салона и <c>id</c> (рейтинг в гео-режиме не участвует). Фильтр по времени — исключение:
/// репозиторий сначала пакетно вычисляет доступные профили и только потом строит тот же
/// keyset-запрос с предикатом по их идентификаторам, поэтому формат курсора не меняется.
/// </remarks>
public sealed class SearchBarbersHandler
    : IQueryHandler<PagedResponse<BarberSearchItemResponse>, SearchBarbersQuery>
{
    private readonly IBarberProfileRepository _repository;
    private readonly TimeProvider _timeProvider;

    public SearchBarbersHandler(IBarberProfileRepository repository, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _repository = repository;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Ищет барберов и возвращает страницу с курсором продолжения.
    /// </summary>
    public async Task<Result<PagedResponse<BarberSearchItemResponse>, Failure>> Handle(
        SearchBarbersQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var pageSize = query.PageSize ?? Pagination.DEFAULT_PAGE_SIZE;

        if (Pagination.ValidatePageSize(pageSize, "barberSearch.search") is { } pageSizeError)
        {
            return pageSizeError;
        }

        // Геопозиция проверяется до курсора и до репозитория: половина пары, NaN и выход
        // за диапазон — ошибка запроса, которую нельзя «исправить» молчаливым откатом
        // к сортировке по рейтингу.
        var locationResult = SearchLocation.TryCreate(query.Latitude, query.Longitude);
        if (locationResult.IsFailure)
        {
            return locationResult.Error;
        }

        var location = locationResult.Value;

        BarberSearchCursor? cursor = null;

        if (!string.IsNullOrWhiteSpace(query.Cursor))
        {
            var decoded = BarberSearchCursor.Decode(query.Cursor, isGeoSearch: location is not null);
            if (decoded.IsFailure)
            {
                return decoded.Error;
            }

            cursor = decoded.Value;
        }

        TimeOnly? time = null;

        if (!string.IsNullOrWhiteSpace(query.Time))
        {
            if (!TryParseTime(query.Time, out var parsedTime))
            {
                return new Failure(Error.Validation(
                    ApiErrorCodes.Common.BarberSearchTimeInvalid,
                    $"""
                     Invalid search time '{query.Time.Trim()}'.
                     Expected format: HH:mm or HH:mm:ss.
                     """,
                    nameof(query.Time)));
            }

            time = parsedTime;
        }

        SalonType? salonType = null;

        if (!string.IsNullOrWhiteSpace(query.SalonType))
        {
            if (!TryParseSalonType(query.SalonType, out var parsedSalonType))
            {
                return new Failure(Error.Validation(
                    ApiErrorCodes.Common.BarberSearchSalonTypeInvalid,
                    $"""
                     Unknown search salon type '{query.SalonType.Trim()}'.
                     Allowed values: Barbershop, HairdressingSalon, ColorStudio, BeautySalon.
                     """,
                    nameof(query.SalonType)));
            }

            salonType = parsedSalonType;
        }

        // Время без даты — не ошибка: «сегодня» в часовом поясе клиента контракту неизвестно,
        // поэтому датой считается сегодняшний день по TimeProvider (UTC). Клиенты обычно
        // передают оба параметра; подстановка нужна, чтобы `?time=10:30` не превращался
        // в запрос «10:30 когда-нибудь».
        var searchDate = query.Date;
        if (time is not null && searchDate is null)
        {
            searchDate = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);
        }

        var filter = new BarberSearchFilter(
            City: string.IsNullOrWhiteSpace(query.City) ? null : query.City.Trim(),
            SpecializationId: query.SpecializationId == Guid.Empty ? null : query.SpecializationId,
            HairServiceId: query.HairServiceId == Guid.Empty ? null : query.HairServiceId,
            Date: searchDate,
            Time: time,
            AdditionalService: string.IsNullOrWhiteSpace(query.AdditionalService)
                ? null
                : query.AdditionalService.Trim(),
            Cursor: cursor,
            Limit: pageSize + 1,
            Location: location,
            SalonType: salonType);

        var rowsResult = await _repository.SearchAsync(filter, cancellationToken);
        if (rowsResult.IsFailure)
        {
            return rowsResult.Error;
        }

        var rows = rowsResult.Value;
        var hasNextPage = rows.Count > pageSize;
        var items = hasNextPage
            ? rows.Take(pageSize).ToList()
            : rows.ToList();

        var nextCursor = hasNextPage && items.Count > 0
            ? BuildNextCursor(items[^1], location is not null)
            : null;

        return new PagedResponse<BarberSearchItemResponse>(items, nextCursor);
    }

    /// <summary>
    /// Строит курсор следующей страницы по последней строке текущей.
    /// </summary>
    /// <remarks>
    /// В гео-режиме ключ продолжения — расстояние, а не рейтинг: рейтинг в гео-порядке
    /// не участвует, и курсор с рейтингом указывал бы на чужую сортировку. Рейтинг всё равно
    /// остаётся в курсоре: формат версии 2 общий для обоих режимов, а в гео-режиме он
    /// не используется при фильтрации.
    /// </remarks>
    /// <param name="item">Последняя строка страницы.</param>
    /// <param name="isGeoSearch">Идёт ли поиск с координатами клиента.</param>
    private static string BuildNextCursor(
        BarberSearchItemResponse item,
        bool isGeoSearch)
        => isGeoSearch
            ? new BarberSearchCursor(item.Rating, item.Id, item.DistanceKm).Encode()
            : new BarberSearchCursor(item.Rating, item.Id).Encode();

    /// <summary>
    /// Разбирает время начала визита в форматах <c>HH:mm</c> и <c>HH:mm:ss</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Разбор точный, а не «сколько получится»: <c>9:30</c>, <c>10</c>, <c>1030</c>,
    /// <c>25:00</c> и <c>10:60</c> отклоняются. Иначе опечатка клиента молча означала бы
    /// другое время или полночь, и вместо <c>400</c> вернулась бы чужая выдача.
    /// </para>
    /// <para>
    /// Секунды принимаются, но в фильтре работают как есть: сравнение свободного окна идёт
    /// по точному моменту, а не по выравниванию на сетку слотов.
    /// </para>
    /// </remarks>
    /// <param name="value">Строка из query string.</param>
    /// <param name="time">Разобранное время при успехе.</param>
    /// <returns><c>true</c>, если строка — время суток в допустимом формате.</returns>
    private static bool TryParseTime(string value, out TimeOnly time)
    {
        var text = value.Trim();

        time = default;

        return text.Length != 0
            && TimeOnly.TryParseExact(
                text,
                [SalonTimeZone.TIME_OF_DAY_FORMAT, "HH:mm:ss"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out time);
    }

    /// <summary>
    /// Разбирает тип заведения фильтра по имени enum без учёта регистра.
    /// </summary>
    /// <remarks>
    /// Числовые формы отклоняются: <c>salonType=1</c> не должен молча означать
    /// <c>Barbershop</c>, иначе опечатка клиента вернула бы чужие результаты вместо <c>400</c>.
    /// Список через запятую тоже отклоняется — фильтр принимает ровно один тип.
    /// </remarks>
    /// <param name="value">Строка из query string.</param>
    /// <param name="salonType">Разобранный тип заведения при успехе.</param>
    /// <returns><c>true</c>, если строка — известное имя enum.</returns>
    private static bool TryParseSalonType(string value, out SalonType salonType)
    {
        var text = value.Trim();

        if (text.Length == 0 || text.Any(char.IsDigit))
        {
            salonType = default;
            return false;
        }

        return Enum.TryParse(text, ignoreCase: true, out salonType)
            && Enum.IsDefined(salonType)
            // Список через запятую (`Barbershop,BeautySalon`) даёт числовое сочетание,
            // которое может совпасть с другим членом enum. Принимаем только точное имя.
            && string.Equals(Enum.GetName(salonType), text, StringComparison.OrdinalIgnoreCase);
    }
}
