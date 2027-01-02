using BarberSearch.Application.Notifications;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Application.TelegramNotifications.CleanupTelegramNotifications;
using BarberSearch.Application.TelegramNotifications.CreateDueTelegramNotifications;
using BarberSearch.Application.TelegramNotifications.DeliverPendingTelegramNotifications;
using Shared;

namespace BarberSearch.Web.Telegram;

/// <summary>
/// Фоновый воркер Telegram-уведомлений клиентам и мастерам: создание напоминаний,
/// доставка и суточная уборка.
/// </summary>
/// <remarks>
/// <para>
/// Отдельный воркер, а не шаг <c>PushDispatchService</c> или <c>ReminderDispatchService</c>:
/// у канала свой интервал (<c>TelegramNotifications:IntervalSeconds</c>), свой флаг и своя
/// очередь, а итог тика — <see cref="TelegramTickResult"/>. Так отключение push не трогает
/// Telegram-уведомления и наоборот.
/// </para>
/// <para>
/// Образец — <c>PushDispatchService</c>: первый тик сразу при старте, затем
/// <see cref="PeriodicTimer"/>; каждый шаг выполняется в собственном scope через
/// <see cref="IServiceScopeFactory"/>: обработчики scoped и держат <c>ApplicationDbContext</c>.
/// </para>
/// <para>
/// <c>TelegramNotifications:Enabled=false</c> (значение по умолчанию до поправки Политики
/// конфиденциальности) выключает воркер целиком: он только ждёт тики, не создаёт строк и
/// не отправляет сообщений. Включённый канал без настроенного бота — тоже no-op с одним
/// предупреждением в журнал: строки не создаются и не доставляются.
/// </para>
/// <para>
/// Исключение одного шага логируется и не убивает цикл: следующий тик повторит работу.
/// Отмена <c>stoppingToken</c> — штатный выход. Уборка запускается не чаще раза в сутки.
/// </para>
/// </remarks>
public sealed class TelegramDispatchService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TelegramNotificationsOptions _options;
    private readonly ITelegramBot _telegramBot;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TelegramDispatchService> _logger;
    private readonly TaskCompletionSource _initialTickCompleted =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TimeSpan _tickInterval;

    private DateOnly? _lastCleanupDate;
    private bool _telegramUnconfiguredLogged;

    public TelegramDispatchService(
        IServiceScopeFactory scopeFactory,
        TelegramNotificationsOptions options,
        ITelegramBot telegramBot,
        TimeProvider timeProvider,
        ILogger<TelegramDispatchService> logger)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(telegramBot);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _scopeFactory = scopeFactory;
        _options = options;
        _telegramBot = telegramBot;
        _timeProvider = timeProvider;
        _logger = logger;
        _tickInterval = options.IntervalSeconds > 0
            ? TimeSpan.FromSeconds(options.IntervalSeconds)
            : TimeSpan.FromSeconds(TelegramNotificationsOptions.DEFAULT_INTERVAL_SECONDS);
    }

    /// <summary>
    /// Завершение первого тика, запущенного при старте хоста.
    /// </summary>
    /// <remarks>
    /// Нужен интеграционным тестам: стартовый тик идёт параллельно запуску хоста, и тест,
    /// который сидирует данные сразу после старта, должен дождаться его окончания. Задача
    /// завершается и при выключенном воркере, и при обработанной ошибке шага.
    /// </remarks>
    public Task InitialTickCompleted => _initialTickCompleted.Task;

    /// <summary>
    /// Один тик: создание, доставка и (раз в сутки) уборка. Публичный, чтобы тест мог
    /// прогнать тик без ожидания таймера.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task<TelegramTickResult> RunTickAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            return TelegramTickResult.Empty;
        }

        if (!_telegramBot.IsConfigured)
        {
            LogUnconfiguredOnce();

            return TelegramTickResult.Empty;
        }

        var created = await RunStepAsync("create", CreateDueAsync, 0, cancellationToken);

        var (sent, skipped, failed) = await RunStepAsync(
            "deliver",
            DeliverPendingAsync,
            (Sent: 0, Skipped: 0, Failed: 0),
            cancellationToken);

        await RunCleanupIfDueAsync(cancellationToken);

        // Одна строка на тик — по ней видно, что воркер жив и что он сделал.
        _logger.LogInformation(
            "Telegram tick finished: created {Created}, sent {Sent}, skipped {Skipped}, failed {Failed}.",
            created,
            sent,
            skipped,
            failed);

        return new TelegramTickResult(created, sent, skipped, failed);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            try
            {
                // Первый тик — сразу: после рестарта напоминание не должно ждать интервал.
                await RunTickAsync(stoppingToken).ConfigureAwait(false);
            }
            finally
            {
                _initialTickCompleted.TrySetResult();
            }

            using var timer = new PeriodicTimer(_tickInterval);

            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                if (!_options.Enabled)
                {
                    // Выключенный воркер не создаёт ни строк, ни сообщений; он лишь ждёт тики.
                    continue;
                }

                await RunTickAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Штатная остановка хоста: ожидание тика или текущий шаг отменены.
        }
    }

    /// <summary>
    /// Создаёт напоминания, созревшие на текущем тике.
    /// </summary>
    private async Task<int> CreateDueAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<CreateDueTelegramNotificationsHandler>();

        var result = await handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            cancellationToken);

        if (result.IsFailure)
        {
            LogStepFailure("create", result.Error);

            return 0;
        }

        return result.Value.Created;
    }

    /// <summary>
    /// Отправляет очередную пачку уведомлений.
    /// </summary>
    private async Task<(int Sent, int Skipped, int Failed)> DeliverPendingAsync(
        CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<DeliverPendingTelegramNotificationsHandler>();

        var result = await handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            cancellationToken);

        if (result.IsFailure)
        {
            LogStepFailure("deliver", result.Error);

            return (0, 0, 0);
        }

        return (result.Value.Sent, result.Value.Skipped, result.Value.Failed);
    }

    /// <summary>
    /// Запускает уборку, если сегодня её ещё не было.
    /// </summary>
    private async Task RunCleanupIfDueAsync(CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);

        if (_lastCleanupDate == today)
        {
            return;
        }

        // -1 — шаг не выполнился: дату не записываем, следующий тик попробует снова.
        var deleted = await RunStepAsync("cleanup", CleanupAsync, -1, cancellationToken);

        if (deleted >= 0)
        {
            _lastCleanupDate = today;
        }
    }

    /// <summary>
    /// Удаляет строки старше <c>TelegramNotifications:RetentionDays</c>.
    /// </summary>
    private async Task<int> CleanupAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<CleanupTelegramNotificationsHandler>();

        var result = await handler.Handle(
            new CleanupTelegramNotificationsCommand(),
            cancellationToken);

        if (result.IsFailure)
        {
            LogStepFailure("cleanup", result.Error);

            return -1;
        }

        return result.Value.Deleted;
    }

    /// <summary>
    /// Выполняет шаг с логированием ошибки: сбой одного шага не останавливает тик и цикл.
    /// </summary>
    private async Task<T> RunStepAsync<T>(
        string step,
        Func<CancellationToken, Task<T>> action,
        T fallback,
        CancellationToken cancellationToken)
    {
        try
        {
            return await action(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Ошибка шага не должна убивать фоновый цикл.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            // Только тип исключения, без объекта и message: сообщение Npgsql может содержать
            // параметры запроса, в том числе chat_id, а критерий канала — никаких chatId/ПДн
            // в журнале. Типа достаточно, чтобы увидеть класс сбоя.
            _logger.LogError(
                "Telegram step {Step} failed with {ExceptionType}; the next tick will retry.",
                step,
                exception.GetType().Name);

            return fallback;
        }
    }

    /// <summary>
    /// Логирует <c>Failure</c> шага без токенов и текста сообщений.
    /// </summary>
    private void LogStepFailure(string step, Failure failure)
    {
        var codes = failure.Errors.Count == 0
            ? "unknown"
            : string.Join(", ", failure.Errors.Select(error => error.Code));

        _logger.LogWarning(
            "Telegram step {Step} failed: {Codes}.",
            step,
            codes);
    }

    /// <summary>
    /// Пишет предупреждение о включённом, но ненастроенном канале один раз на воркер.
    /// </summary>
    private void LogUnconfiguredOnce()
    {
        if (_telegramUnconfiguredLogged)
        {
            return;
        }

        _telegramUnconfiguredLogged = true;

        _logger.LogWarning(
            "Telegram notifications are enabled but the bot is not configured: notifications are not created or delivered.");
    }
}
