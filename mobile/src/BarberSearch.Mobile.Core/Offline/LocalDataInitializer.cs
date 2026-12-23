namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Фоновая инициализация локальных данных поверх фабрики соединений.
/// </summary>
/// <remarks>
/// Инициализатор не блокирует окно и не показывает UI: он только запускает единую подготовку
/// фабрики. Все проверки, миграция и отложенный сброс живут в фабрике, поэтому один и тот же
/// путь работает и при первом обращении хранилища, и при фоновом старте.
/// </remarks>
public sealed class LocalDataInitializer : ILocalDataInitializer
{
    private readonly SqliteConnectionFactory _factory;

    /// <summary>
    /// Создаёт инициализатор поверх фабрики.
    /// </summary>
    /// <param name="factory">Фабрика, которая выполняет подготовку.</param>
    public LocalDataInitializer(SqliteConnectionFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);

        _factory = factory;
    }

    /// <inheritdoc />
    public LocalDataState State => _factory.State;

    /// <inheritdoc />
    public Task<LocalDataState> InitializeAsync(CancellationToken ct = default) =>
        _factory.EnsureReadyAsync(ct);
}
