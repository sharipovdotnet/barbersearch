namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Значение из локального кэша и момент его сохранения.
/// </summary>
/// <remarks>
/// Момент хранится рядом со значением, потому что экран показывает его человеку в пометке
/// «показаны сохранённые данные на …», а ридер по нему же решает, не устарела ли запись.
/// Время всегда UTC: часовой пояс устройства не влияет на срок жизни кэша.
/// </remarks>
/// <param name="Value">Сохранённое значение; <c>null</c> — законный ответ для экранов, где пустота нормальна.</param>
/// <param name="SavedAt">Момент записи в UTC.</param>
public sealed record CacheEntry<T>(T Value, DateTimeOffset SavedAt);
