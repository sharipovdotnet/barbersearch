namespace BarberSearch.Mobile.Core.Navigation;

/// <summary>
/// Маршруты Shell для экранов конфликтов outbox.
/// </summary>
/// <remarks>
/// <para>
/// Строки собраны в одном месте по тому же правилу, что <see cref="AdminRoutes"/>: их знают
/// двое — страница, которая на них регистрируется, и экран-источник, который открывает
/// сравнение. Страница списка и страница сравнения живут в проекте MAUI, а знание о маршруте
/// нужно и ViewModel'ям Core, поэтому константы лежат здесь.
/// </para>
/// <para>
/// Идентификатор операции передаётся query-параметром <c>id</c>, а форма «Изменить» получает
/// идентификатор конфликтной операции параметром <c>conflictOperationId</c>. Имена параметров —
/// часть договора между экраном сравнения и формами правки отзыва/профиля, поэтому они тоже
/// вынесены константами.
/// </para>
/// </remarks>
public static class SyncRoutes
{
    /// <summary>
    /// Экран списка конфликтов.
    /// </summary>
    public const string Conflicts = "sync-conflicts";

    /// <summary>
    /// Экран сравнения серверного и пользовательского вариантов.
    /// </summary>
    public const string Conflict = "sync-conflict";

    /// <summary>
    /// Имя query-параметра с идентификатором операции для экрана сравнения.
    /// </summary>
    public const string ConflictIdQuery = "id";

    /// <summary>
    /// Имя query-параметра, по которому штатная форма понимает, что открыта из конфликта.
    /// </summary>
    public const string ConflictOperationIdQuery = "conflictOperationId";

    /// <summary>
    /// Собирает адрес экрана сравнения для операции.
    /// </summary>
    /// <param name="operationId">Идентификатор операции outbox.</param>
    /// <returns>Маршрут вида <c>sync-conflict?id=…</c>.</returns>
    public static string ConflictLocation(Guid operationId) =>
        string.Concat(Conflict, "?", ConflictIdQuery, "=", operationId.ToString("D"));

    /// <summary>
    /// Добавляет к штатному маршруту формы параметр конфликтной операции.
    /// </summary>
    /// <param name="route">Маршрут формы, например <c>review-edit</c>.</param>
    /// <param name="operationId">Идентификатор операции outbox.</param>
    /// <returns>Маршрут вида <c>route?conflictOperationId=…</c>.</returns>
    public static string WithConflictOperationId(string route, Guid operationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(route);

        return string.Concat(
            route,
            "?",
            ConflictOperationIdQuery,
            "=",
            operationId.ToString("D"));
    }
}
