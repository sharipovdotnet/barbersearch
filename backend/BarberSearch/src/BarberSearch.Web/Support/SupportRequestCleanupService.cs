using System.Data.Common;
using BarberSearch.Application.SupportRequests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BarberSearch.Web.Support;

/// <summary>
/// Фоновая очистка закрытых обращений поддержки по ретенции.
/// </summary>
/// <remarks>
/// <para>
/// Удаляет только обращения в статусе <c>Closed</c> с <c>closed_at &lt; now - RetentionDays</c>;
/// сообщения уходят каскадом. Активные и переоткрытые обращения не трогаются никогда. Первый
/// прогон — сразу на старте (частые рестарты не должны откладывать уборку), затем раз в
/// <see cref="SupportOptions.CleanupIntervalMinutes"/>. <c>DELETE</c> идемпотентен, поэтому
/// несколько инстансов могут убирать одновременно.
/// </para>
/// <para>
/// Ошибки БД на старте не роняют хост — логируются, следующий тик повторяет попытку. Пустая
/// таблица и отсутствие обращений — штатный ноль. <see cref="InitialCleanupCompleted"/> нужен
/// интеграционному тесту, чтобы стартовый прогон не гонялся с сидированием.
/// </para>
/// </remarks>
public sealed class SupportRequestCleanupService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly SupportOptions _options;
    private readonly ILogger<SupportRequestCleanupService> _logger;

    private readonly TaskCompletionSource _initialCleanupCompleted =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public SupportRequestCleanupService(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        SupportOptions options,
        ILogger<SupportRequestCleanupService> logger)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        if (options.CleanupIntervalMinutes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.CleanupIntervalMinutes,
                "Support cleanup interval must be greater than zero.");
        }

        if (options.RetentionDays <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.RetentionDays,
                "Support retention days must be greater than zero.");
        }

        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
    }

    /// <summary>Завершение первого прогона уборки, запущенного при старте хоста.</summary>
    public Task InitialCleanupCompleted => _initialCleanupCompleted.Task;

    /// <summary>
    /// Один прогон уборки: удаляет закрытые обращения старше ретенции и возвращает их число.
    /// </summary>
    /// <remarks>
    /// Публичный, чтобы интеграционный тест мог проверить уборку без ожидания интервала.
    /// Каждый вызов создаёт собственный scope: репозиторий scoped и держит
    /// <c>ApplicationDbContext</c>.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task<int> CleanupOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISupportRequestRepository>();

        var cutoff = _timeProvider.GetUtcNow()
            - TimeSpan.FromDays(_options.RetentionDays);

        return await repository.DeleteClosedBeforeAsync(cutoff, cancellationToken);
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

            using var timer = new PeriodicTimer(
                TimeSpan.FromMinutes(_options.CleanupIntervalMinutes));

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
                    "Deleted {Count} expired support requests.",
                    deleted);
            }
        }
        catch (DbException exception)
        {
            _logger.LogWarning(
                exception,
                "Support request cleanup failed; the next run will retry.");
        }
        catch (TimeoutException exception)
        {
            _logger.LogWarning(
                exception,
                "Support request cleanup timed out; the next run will retry.");
        }
    }
}
