namespace BarberSearch.Mobile.Core.Search;

/// <summary>
/// Хранилище последнего отправленного поиска.
/// </summary>
/// <remarks>
/// Core не знает про MAUI: приложение хранит строку в <c>Preferences</c>, а тесты — в памяти.
/// Ни одно из методов не бросает: недоступное хранилище означает «снимка нет», и экран
/// работает как раньше.
/// </remarks>
public interface ISearchStateStore
{
    /// <summary>Читает снимок; <c>null</c> — снимка нет или он не читается.</summary>
    SavedSearch? Read();

    /// <summary>Сохраняет снимок.</summary>
    void Write(SavedSearch state);

    /// <summary>Удаляет снимок.</summary>
    void Clear();
}

/// <summary>Хранилище в памяти: значение для тестов и дизайнера.</summary>
public sealed class InMemorySearchStateStore : ISearchStateStore
{
    private SavedSearch? _state;

    /// <summary>
    /// Создаёт хранилище с заданным снимком.
    /// </summary>
    /// <param name="initial">Начальный снимок; <c>null</c> — снимка нет.</param>
    public InMemorySearchStateStore(SavedSearch? initial = null) => _state = initial;

    /// <inheritdoc />
    public SavedSearch? Read() => _state;

    /// <inheritdoc />
    public void Write(SavedSearch state) => _state = state;

    /// <inheritdoc />
    public void Clear() => _state = null;
}
