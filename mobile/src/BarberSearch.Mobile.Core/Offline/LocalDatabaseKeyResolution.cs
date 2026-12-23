namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Результат разрешения ключа локальных баз.
/// </summary>
/// <param name="State">Состояние, в котором находится ключ и файлы баз.</param>
/// <param name="Key">Ключ, если он готов к использованию; иначе <c>null</c>.</param>
public sealed record LocalDatabaseKeyResolution(LocalDataState State, LocalDatabaseKey? Key);
