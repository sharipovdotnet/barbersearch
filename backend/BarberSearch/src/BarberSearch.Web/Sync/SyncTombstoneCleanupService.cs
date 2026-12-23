using System.Data.Common;
using BarberSearch.Application.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BarberSearch.Web.Sync;

/// <summary>
/// Фоновая очистка tombstone-удалений синхронизации по ретенции.
/// </summary>
/// <remarks>
/// <para>
/// Удаляет строки <c>sync_tombstones</c> старше <c>Sync:TombstoneRetentionDays</c>; свежие
/// tombstone нужны клиентам с курсором, а курсор старше окна всё равно получает
/// <c>409 sync.cursor.reset</c> и начинает полную синхронизацию. Первый прогон — сразу на
/// старте, затем по таймеру. <c>DELETE</c> идемпотентен, поэтому несколько инстансов могут
/// убирать одновременно.
/// </para>
/// <para>
/// Ошибка базы на старте не роняет хост: она логируется без данных, а следующий тик
/// повторяет попытку. В журнал попадает только число удалённых строк.
/// </para>
/// </remarks>
public sealed class SyncTombstoneCleanupService : BackgroundService
{
    /// <summary>
    /// Интервал фоновой очистки: отдельного ключа конфигурации нет, уборка дешёвая и
    /// идёт по одному индексу.
    /// </summary>
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly SyncOptions _options;
    private readonly ILogger<SyncTombstoneCleanupService> _logger;
    private readonly TaskCompletionSource _initialCleanupCompleted =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Создаёт сервис очистки.
    /// </summary>
    /// <param name="scopeFactory">Фабрика scope: хранилище tombstone scoped.</param>
    /// <param name="timeProvider">Часы приложения: граница ретенции управляема в тестах.</param>
    /// <param name="options">Настройки синхронизации с проверенным окном ретенции.</param>
    /// <param name="logger">Журнал уборки.</param>
    /// <exception cref="ArgumentOutOfRangeException">Окно ретенции не положительное.</exception>
    public SyncTombstoneCleanupService(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        SyncOptions options,
        ILogger<SyncTombstoneCleanupService> logger)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        if (options.TombstoneRetentionDays <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.TombstoneRetentionDays,
                "Sync tombstone retention days must be greater than zero.");
        }

        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
    }

    /// <summary>Завершение первого прогона уборки, запущенного при старте хоста.</summary>
    public Task InitialCleanupCompleted => _initialCleanupCompleted.Task;

    /// <summary>
    /// Один прогон уборки: удаляет tombstone старше ретенции и возвращает их число.
    /// </summary>
    /// <remarks>
    /// Публичный, чтобы интеграционный тест проверил уборку без ожидания интервала.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task<int> CleanupOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var tombstones = scope.ServiceProvider.GetRequiredService<ISyncTombstones>();

        var cutoff = _timeProvider.GetUtcNow()
            - TimeSpan.FromDays(_options.TombstoneRetentionDays);

        return await tombstones.DeleteOlderThanAsync(cutoff, cancellationToken);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            try
            {
                await RunCleanupAsync(stoppingToken).ConfigureAwait(false);
            }
            finally
            {
                _initialCleanupCompleted.TrySetResult();
            }

            using var timer = new PeriodicTimer(CleanupInterval);

            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await RunCleanupAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Штатная остановка хоста.
        }
    }

    private async Task RunCleanupAsync(CancellationToken cancellationToken)
    {
        try
        {
            var deleted = await CleanupOnceAsync(cancellationToken).ConfigureAwait(false);

            if (deleted > 0)
            {
                _logger.LogInformation(
                    "Deleted {Count} expired sync tombstones.",
                    deleted);
            }
        }
        catch (DbException exception)
        {
            _logger.LogWarning(
                exception,
                "Sync tombstone cleanup failed; the next run will retry.");
        }
        catch (TimeoutException exception)
        {
            _logger.LogWarning(
                exception,
                "Sync tombstone cleanup timed out; the next run will retry.");
        }
    }
}
