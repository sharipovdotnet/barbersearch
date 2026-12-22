namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Результат чтения через <see cref="IOfflineReader"/>: значение и его происхождение.
/// </summary>
/// <remarks>
/// <see cref="FromCache"/> и <see cref="SavedAt"/> нужны экрану, чтобы честно пометить
/// показанные данные: свежий ответ сети пометки не требует, сохранённый — требует момент
/// сохранения. Для свежего ответа <see cref="SavedAt"/> равен <c>null</c>.
/// </remarks>
/// <param name="Value">Значение ответа или сохранённая копия.</param>
/// <param name="FromCache">Значение взято из локального кэша.</param>
/// <param name="SavedAt">Момент сохранения кэша в UTC; для свежего ответа — <c>null</c>.</param>
public sealed record OfflineResult<T>(T Value, bool FromCache, DateTimeOffset? SavedAt);
