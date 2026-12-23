namespace BarberSearch.Application.Sync;

/// <summary>
/// Настройки delta-синхронизации пользовательских данных — секция <c>Sync</c>.
/// </summary>
/// <remarks>
/// Заполняется композиционным корнем Web после проверки диапазона и регистрируется
/// синглтоном: Application не знает ни <c>IConfiguration</c>, ни <c>IOptions</c>.
/// <see cref="CurrentEpoch"/> входит в курсор. Его смена — явный серверный сброс для всех
/// клиентов: старые курсоры получают <c>409 sync.cursor.reset</c>, а клиент начинает полную
/// синхронизацию нового поколения, не стирая данные до её завершения.
/// </remarks>
public sealed record SyncOptions
{
    /// <summary>Имя секции конфигурации: <c>Sync</c>.</summary>
    public const string SECTION = "Sync";

    /// <summary>Ключ конфигурации эпохи: <c>Sync:CurrentEpoch</c>.</summary>
    public const string CURRENT_EPOCH_KEY = "Sync:CurrentEpoch";

    /// <summary>Ключ конфигурации окна хранения tombstone: <c>Sync:TombstoneRetentionDays</c>.</summary>
    public const string TOMBSTONE_RETENTION_DAYS_KEY = "Sync:TombstoneRetentionDays";

    /// <summary>Эпоха по умолчанию: <c>1</c>.</summary>
    public const int DEFAULT_CURRENT_EPOCH = 1;

    /// <summary>Окно хранения tombstone по умолчанию: <c>90</c> дней.</summary>
    public const int DEFAULT_TOMBSTONE_RETENTION_DAYS = 90;

    /// <summary>Размер страницы delta по умолчанию.</summary>
    public const int DEFAULT_PAGE_LIMIT = 100;

    /// <summary>Минимальный размер страницы delta.</summary>
    public const int MIN_PAGE_LIMIT = 1;

    /// <summary>Максимальный размер страницы delta.</summary>
    public const int MAX_PAGE_LIMIT = 200;

    /// <summary>
    /// Текущая эпоха синхронизации; <c>Sync:CurrentEpoch</c>, по умолчанию <c>1</c>.
    /// </summary>
    public int CurrentEpoch { get; init; } = DEFAULT_CURRENT_EPOCH;

    /// <summary>
    /// Сколько дней хранятся tombstone-удаления; <c>Sync:TombstoneRetentionDays</c>,
    /// по умолчанию <c>90</c>, должно быть положительным.
    /// </summary>
    /// <remarks>
    /// Tombstone старше этого окна удаляются фоновой очисткой, а курсор с моментом старше
    /// <c>now - TombstoneRetentionDays</c> получает <c>409 sync.cursor.reset</c>: иначе
    /// клиент мог бы пропустить удаление и оставить удалённую строку в локальном слое.
    /// </remarks>
    public int TombstoneRetentionDays { get; init; } = DEFAULT_TOMBSTONE_RETENTION_DAYS;

    /// <summary>Печатает только несекретные числа: секретов в настройках нет.</summary>
    public override string ToString()
        => $"SyncOptions {{ CurrentEpoch = {CurrentEpoch}, "
            + $"TombstoneRetentionDays = {TombstoneRetentionDays} }}";
}
