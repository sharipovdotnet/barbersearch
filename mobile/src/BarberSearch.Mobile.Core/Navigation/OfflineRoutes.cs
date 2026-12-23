namespace BarberSearch.Mobile.Core.Navigation;

/// <summary>
/// Маршруты Shell для экранов офлайн-брони и диагностики локальных данных.
/// </summary>
/// <remarks>
/// <para>
/// Строки живут в Core по тому же правилу, что <see cref="AdminRoutes"/> и
/// <see cref="SyncRoutes"/>: их знают и страница, которая регистрируется, и экран-источник,
/// который по ним переходит. Страницы и ViewModel'и этапа 4 создаются отдельными блоками,
/// поэтому константы объявлены здесь заранее и не зависят от строк друг друга.
/// </para>
/// <para>
/// Экран конфликта брони получает идентификатор операции query-параметром <c>id</c>;
/// экран диагностики локальных данных параметров не требует.
/// </para>
/// </remarks>
public static class OfflineRoutes
{
    /// <summary>
    /// Экран решения конфликта офлайн-брони.
    /// </summary>
    public const string BookingConflict = "booking-conflict";

    /// <summary>
    /// Имя query-параметра с идентификатором операции для экрана конфликта брони.
    /// </summary>
    public const string BookingConflictQuery = "id";

    /// <summary>
    /// Экран состояния локальных данных и офлайн-режима.
    /// </summary>
    public const string OfflineStatus = "offline-status";
}
