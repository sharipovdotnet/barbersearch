using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Notifications;
using BarberSearch.Application.Notifications.LinkTelegramChat;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Application.TelegramNotifications.LinkClientTelegramChat;
using BarberSearch.Application.TelegramVerifications;
using BarberSearch.Application.TelegramVerifications.VerifyTelegramUsername;
using BarberSearch.Contracts.Common;
using BarberSearch.Infrastructure.Telegram;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Web.Notifications;

/// <summary>
/// Итог одной итерации опроса Telegram.
/// </summary>
public enum TelegramPollOutcome
{
    /// <summary>
    /// Опрос выключен: режим webhook или Telegram не настроен.
    /// </summary>
    Skipped,

    /// <summary>
    /// Bot API вернул пустую пачку.
    /// </summary>
    NoUpdates,

    /// <summary>
    /// Пачка обработана (включая пропущенные сообщения), смещение сдвинуто.
    /// </summary>
    Processed,

    /// <summary>
    /// <c>getUpdates</c> вернул <c>409</c>; воркер повторно снял вебхук.
    /// </summary>
    WebhookConflict,

    /// <summary>
    /// Сетевая/HTTP-ошибка Bot API или ошибка обработки обновления.
    /// </summary>
    Failed
}

/// <summary>
/// Фоновый воркер Telegram в режиме <c>polling</c>: <c>deleteWebhook</c> на старте и
/// периодический <c>getUpdates</c> с обработкой <c>/start</c>.
/// </summary>
/// <remarks>
/// <para>
/// Режим задаёт <c>Telegram:UpdateMode</c>. При <c>webhook</c> (по умолчанию) или без
/// настроенного бота (<c>BotToken</c> + <c>BotUsername</c>) сервис — полный no-op:
/// ни HTTP-запросов, ни предупреждений в журнал, хост просто завершает его задачу.
/// </para>
/// <para>
/// Смещение начинается с <c>0</c> (следующий вызов <c>getUpdates</c> подтверждает уже
/// полученные обновления): идемпотентность по <c>update_id</c> держит
/// <c>telegram_updates</c>, поэтому рестарт или повтор после сбоя безопасны. После каждой
/// пачки смещение сдвигается за все полученные обновления, в том числе за не-сообщения,
/// не-<c>/start</c> сообщения и обновления, обработка которых не удалась: одно плохое
/// обновление не отравляет очередь.
/// </para>
/// <para>
/// Каждое <c>/start</c> обрабатывается в собственном scope через
/// <see cref="ICommandHandler{TCommand}"/> (обработчик scoped и держит <c>ApplicationDbContext</c>).
/// <c>409</c> от <c>getUpdates</c> означает, что вебхук ещё зарегистрирован: воркер повторяет
/// <c>deleteWebhook</c> без удаления очереди. Сетевые/HTTP-ошибки логируются только кодами и
/// сопровождаются экспоненциальным backoff, а не плотным циклом.
/// </para>
/// </remarks>
public sealed class TelegramPollingService : BackgroundService
{
    /// <summary>
    /// Лимит пачки <c>getUpdates</c>: максимум, который принимает Bot API.
    /// </summary>
    public const int UPDATES_LIMIT = 100;

    /// <summary>
    /// Пауза между успешными короткими опросами (timeout=0).
    /// </summary>
    public static readonly TimeSpan POLL_INTERVAL = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Начальная пауза backoff после ошибки.
    /// </summary>
    public static readonly TimeSpan INITIAL_BACKOFF = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Максимальная пауза backoff после ошибки.
    /// </summary>
    public static readonly TimeSpan MAX_BACKOFF = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TelegramOptions _options;
    private readonly ITelegramUpdateReceiver _updates;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TelegramPollingService> _logger;

    private long _offset;

    public TelegramPollingService(
        IServiceScopeFactory scopeFactory,
        TelegramOptions options,
        ITelegramUpdateReceiver updates,
        TimeProvider timeProvider,
        ILogger<TelegramPollingService> logger)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _scopeFactory = scopeFactory;
        _options = options;
        _updates = updates;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Следующее ожидаемое смещение <c>getUpdates</c>.
    /// </summary>
    public long Offset => Interlocked.Read(ref _offset);

    /// <summary>
    /// Включён ли опрос: режим <c>polling</c> и настроенный бот.
    /// </summary>
    public bool IsEnabled
        => _options.UpdateModeValue == TelegramUpdateMode.Polling && _options.IsConfigured;

    /// <summary>
    /// Стартовый шаг: снимает зарегистрированный вебхук, сохраняя ожидающие обновления.
    /// </summary>
    /// <remarks>
    /// Вызывается один раз перед циклом опроса и публично, чтобы тест мог проверить шаг
    /// без ожидания таймера. При выключенном опросе ничего не делает.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task RunStartupAsync(CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return;
        }

        var deleted = await _updates
            .DeleteWebhookAsync(cancellationToken)
            .ConfigureAwait(false);

        if (deleted.IsFailure)
        {
            LogFailure("deleteWebhook", deleted.Error);

            return;
        }

        _logger.LogInformation(
            "Telegram polling started: webhook deleted (pending updates kept), offset {Offset}.",
            Offset);
    }

    /// <summary>
    /// Одна итерация опроса: <c>getUpdates</c>, обработка пачки и сдвиг смещения.
    /// </summary>
    /// <remarks>
    /// Публичный, чтобы тест мог прогнать итерацию без ожидания таймера. Паузу между
    /// итерациями и backoff делает <see cref="ExecuteAsync"/>.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task<TelegramPollOutcome> PollOnceAsync(CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return TelegramPollOutcome.Skipped;
        }

        var result = await _updates
            .GetUpdatesAsync(Offset, UPDATES_LIMIT, cancellationToken)
            .ConfigureAwait(false);

        if (result.IsFailure)
        {
            if (IsWebhookConflict(result.Error))
            {
                // Вебхук успели зарегистрировать заново (например, ручным setWebhook):
                // снимаем его, не удаляя очередь, и следующий опрос снова попробует getUpdates.
                _logger.LogWarning(
                    "Telegram getUpdates reported an active webhook (HTTP 409); deleting the webhook again.");

                var deleted = await _updates
                    .DeleteWebhookAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (deleted.IsFailure)
                {
                    LogFailure("deleteWebhook", deleted.Error);
                }

                return TelegramPollOutcome.WebhookConflict;
            }

            LogFailure("getUpdates", result.Error);

            return TelegramPollOutcome.Failed;
        }

        var updates = result.Value;

        if (updates.Count == 0)
        {
            return TelegramPollOutcome.NoUpdates;
        }

        var failed = false;

        // Bot API отдаёт обновления по возрастанию, но порядок не должен быть условием
        // корректности: сортируем явно, чтобы /start обрабатывались хронологически.
        foreach (var update in updates.OrderBy(update => update.UpdateId))
        {
            var succeeded = true;

            try
            {
                succeeded = await ProcessUpdateAsync(update, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // Плохое обновление не должно убивать цикл опроса.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                succeeded = false;

                // Только тип исключения: его сообщение может содержать данные обновления.
                _logger.LogError(
                    "Telegram update {UpdateId} processing failed with {ExceptionType}; the offset advances past it.",
                    update.UpdateId,
                    exception.GetType().Name);
            }
            finally
            {
                AdvanceOffset(update.UpdateId);
            }

            if (!succeeded)
            {
                failed = true;
            }
        }

        return failed ? TelegramPollOutcome.Failed : TelegramPollOutcome.Processed;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!IsEnabled)
        {
            // Режим webhook или Telegram не настроен: ни сети, ни предупреждений.
            return;
        }

        try
        {
            try
            {
                await RunStartupAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // Непредвиденная ошибка стартового шага не должна убивать воркер.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                _logger.LogError(
                    "Telegram polling startup step failed with {ExceptionType}; polling continues.",
                    exception.GetType().Name);
            }

            var backoff = INITIAL_BACKOFF;

            while (!stoppingToken.IsCancellationRequested)
            {
                TelegramPollOutcome outcome;

                try
                {
                    outcome = await PollOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
#pragma warning disable CA1031 // Ошибка одной итерации не должна убивать фоновый цикл.
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    _logger.LogError(
                        "Telegram polling iteration failed with {ExceptionType}.",
                        exception.GetType().Name);

                    outcome = TelegramPollOutcome.Failed;
                }

                TimeSpan delay;

                if (outcome is TelegramPollOutcome.Failed or TelegramPollOutcome.WebhookConflict)
                {
                    delay = backoff;
                    backoff = TimeSpan.FromTicks(
                        Math.Min(backoff.Ticks * 2, MAX_BACKOFF.Ticks));
                }
                else
                {
                    backoff = INITIAL_BACKOFF;
                    delay = POLL_INTERVAL;
                }

                await Task.Delay(delay, _timeProvider, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Штатная остановка хоста: ожидание паузы или текущий запрос отменены.
        }
    }

    /// <summary>
    /// Обрабатывает одно обновление: только сообщения с чатом и командой <c>/start {code}</c>;
    /// маршрут общий с вебхуком (<see cref="TelegramBotCommandRouter"/>): 32 символа — привязка
    /// барберского чата, 33 с <c>C</c> — клиентская, 33 с <c>V</c> — подтверждение имени.
    /// </summary>
    /// <returns>
    /// <c>true</c>, если обновление пропущено или обработано успешно; <c>false</c> — обработчик
    /// вернул ошибку.
    /// </returns>
    private async Task<bool> ProcessUpdateAsync(
        TelegramBotUpdate update,
        CancellationToken cancellationToken)
    {
        if (update.Message?.Chat is not { } chat)
        {
            // Не сообщение (edited_message и т. п.) или сообщение без чата — привязывать нечего.
            return true;
        }

        var code = TelegramStartCommand.ExtractCode(update.Message.Text);
        var botCommand = TelegramBotCommandRouter.Route(code);

        if (botCommand == TelegramBotCommand.None)
        {
            // Обычное сообщение: молча игнорируем, без записи в журнал и без ПДн.
            return true;
        }

        await using var scope = _scopeFactory.CreateAsyncScope();

        UnitResult<Failure> result;

        switch (botCommand)
        {
            case TelegramBotCommand.VerifyUsername:
                var verificationHandler = scope.ServiceProvider
                    .GetRequiredService<ICommandHandler<VerifyTelegramUsernameCommand>>();

                result = await verificationHandler
                    .Handle(
                        new VerifyTelegramUsernameCommand(
                            update.UpdateId,
                            chat.Id,
                            code,
                            update.Message.From?.Username),
                        cancellationToken)
                    .ConfigureAwait(false);
                break;

            case TelegramBotCommand.LinkClient:
                var clientHandler = scope.ServiceProvider
                    .GetRequiredService<ICommandHandler<LinkClientTelegramChatCommand>>();

                result = await clientHandler
                    .Handle(
                        new LinkClientTelegramChatCommand(update.UpdateId, chat.Id, code),
                        cancellationToken)
                    .ConfigureAwait(false);
                break;

            default:
                var handler = scope.ServiceProvider
                    .GetRequiredService<ICommandHandler<LinkTelegramChatCommand>>();

                result = await handler
                    .Handle(
                        new LinkTelegramChatCommand(update.UpdateId, chat.Id, code),
                        cancellationToken)
                    .ConfigureAwait(false);
                break;
        }

        if (result.IsSuccess)
        {
            return true;
        }

        // Как и вебхук: тело ответа не читает никто, поэтому только стабильные коды.
        _logger.LogWarning(
            "Telegram polling update {UpdateId} failed: {Codes}.",
            update.UpdateId,
            Describe(result.Error));

        return false;
    }

    private void AdvanceOffset(long updateId)
    {
        var next = updateId + 1;

        while (true)
        {
            var current = Interlocked.Read(ref _offset);

            if (next <= current)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _offset, next, current) == current)
            {
                return;
            }
        }
    }

    private static bool IsWebhookConflict(Failure failure)
        => failure.Errors.Any(error =>
            string.Equals(
                error.Code,
                ApiErrorCodes.Notification.TelegramWebhookConflict,
                StringComparison.Ordinal));

    private void LogFailure(string operation, Failure failure)
    {
        _logger.LogWarning(
            "Telegram polling step {Operation} failed: {Codes}.",
            operation,
            Describe(failure));
    }

    private static string Describe(Failure failure)
        => failure.Errors.Count == 0
            ? "unknown"
            : string.Join(", ", failure.Errors.Select(error => error.Code));
}
