namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Сохранённое состояние синхронизации одного владельца и ресурса.
/// </summary>
/// <remarks>
/// Курсор непрозрачен для хранилища: движок хранит и передаёт его строкой и сам решает,
/// когда начать полную синхронизацию. <see cref="FullGeneration"/> и
/// <see cref="FullCursor"/> заполнены только между началом полной синхронизации и её
/// завершением; при пустом состоянии все четыре поля равны <c>null</c>. Пустой курсор
/// после завершённой пустой полной синхронизации тоже <c>null</c>, а поколение при этом
/// заполнено — по нему движок отличается «данных нет» от «состояния ещё не было».
/// </remarks>
/// <param name="Cursor">Курсор инкрементальной синхронизации либо <c>null</c>.</param>
/// <param name="Generation">Поколение текущих строк либо <c>null</c>.</param>
/// <param name="FullGeneration">Поколение идущей полной синхронизации либо <c>null</c>.</param>
/// <param name="FullCursor">Курсор идущей полной синхронизации либо <c>null</c>.</param>
public sealed record SyncState(
    string? Cursor,
    string? Generation,
    string? FullGeneration,
    string? FullCursor);
