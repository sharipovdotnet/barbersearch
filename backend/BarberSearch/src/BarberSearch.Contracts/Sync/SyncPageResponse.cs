namespace BarberSearch.Contracts.Sync;

/// <summary>
/// Страница delta-выдачи пользовательского ресурса.
/// </summary>
/// <remarks>
/// Порядок строк — возрастание момента изменения, затем идентификатора; пагинация
/// keyset, а не offset. <see cref="NextCursor"/> непрозрачен для клиента и привязан
/// к владельцу, ресурсу и эпохе. При <see cref="HasMore"/> = <c>false</c> и непустой
/// странице курсор всё равно присутствует: клиент сохраняет его как позицию продолжения.
/// Пустая полная выдача (без курсора) курсора не выдаёт: <c>NextCursor</c> = <c>null</c>,
/// и клиент при следующем запуске снова делает полную синхронизацию.
/// </remarks>
/// <param name="Items">Строки страницы: живые изменения и tombstone (tombstone — только при курсоре).</param>
/// <param name="NextCursor">Курсор после последней строки страницы либо <c>null</c> для пустой полной выдачи.</param>
/// <param name="HasMore">Есть ли ещё строки после этой страницы.</param>
public record SyncPageResponse<T>(
    IReadOnlyList<SyncChangeResponse<T>> Items,
    string? NextCursor,
    bool HasMore) where T : class;
