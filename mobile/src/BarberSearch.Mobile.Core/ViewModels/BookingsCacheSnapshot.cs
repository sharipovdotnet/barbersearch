using BarberSearch.Contracts.Bookings.GetBookings;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Снимок уже загруженных записей одной вкладки для локального кэша.
/// </summary>
/// <remarks>
/// Ключ кэша не содержит курсор: снимок хранит и показанные строки, и курсор следующей
/// страницы, поэтому офлайн список восстанавливается целиком, включая «Дальше». Тип один на
/// запись и чтение: ридер сериализует и разбирает именно его.
/// </remarks>
/// <param name="Items">Строки в порядке показа: сначала первая страница, затем догруженные.</param>
/// <param name="NextCursor">Курсор следующей страницы; <c>null</c> — страниц больше нет.</param>
public sealed record BookingsCacheSnapshot(
    IReadOnlyList<BookingResponse> Items,
    string? NextCursor);
