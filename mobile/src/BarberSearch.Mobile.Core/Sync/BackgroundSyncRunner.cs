using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Фоновый прогон синхронизации: единственное место, где фон вызывает движки outbox и delta.
/// </summary>
/// <remarks>
/// <para>
/// Раннер не знает про WorkManager/BGTaskScheduler и не создаёт UI: он получает сессию, сеть,
/// движки, владельца и часы через Core-абстракции. Сессия загружается без участия
/// пользователя. Если пара недоступна без биометрии/PIN (быстрый вход), прогон завершается
/// <see cref="BackgroundSyncOutcome.NoSession"/> и не выполняет HTTP; раннер никогда не
/// обращается к запечатанным токенам и не показывает диалогов.
/// </para>
/// <para>
/// Один прогон раннера за раз: повторный вызов во время активного прогона сразу возвращает
/// <see cref="BackgroundSyncOutcome.Busy"/>, а не ждёт. Движки сами single-flight, поэтому
/// ожидание чужого прогона (например, переднего плана) не является занятостью раннера и
/// ограничено только общим бюджетом времени.
/// </para>
/// <para>
/// У прогона есть собственный бюджет (по умолчанию четыре минуты): по его истечении
/// отменяется связанный токен, движки должны завершиться, а раннер возвращает
/// <see cref="BackgroundSyncOutcome.TimedOut"/>. Отмена токена вызывающего не подменяется
/// тайм-аутом и пробрасывается как <see cref="OperationCanceledException"/>. Бюджет — это
/// одноразовый таймер <see cref="TimeProvider"/>, а не периодическая работа; он освобождается
/// вместе с прогоном, поэтому фон не оставляет за собой таймеров.
/// </para>
/// <para>
/// Исключения наружу не выходят, кроме отмены вызывающего токена: неожиданный сбой даёт
/// <see cref="BackgroundSyncOutcome.Failed"/>. Повторяемые ошибки движков не считаются сбоем:
/// если после цикла остались pending-операции или failed-ресурсы, возвращается
/// <see cref="BackgroundSyncOutcome.Deferred"/>, чтобы платформа не крутила тесный retry, пока
/// работает собственный backoff движков. Журнал — только через <see cref="ISyncDiagnostics"/> и
/// только с разрешёнными полями: payload, тексты, токены и ключи идемпотентности не логируются.
/// </para>
/// </remarks>
public sealed class BackgroundSyncRunner : IBackgroundSyncRunner, IDisposable
{
    /// <summary>
    /// Бюджет фонового прогона по умолчанию: WorkManager/BGTaskScheduler не дают раннеру
    /// работать бесконечно, поэтому цикл должен уложиться в четыре минуты.
    /// </summary>
    private static readonly TimeSpan DefaultBudget = TimeSpan.FromMinutes(4);

    private readonly TokenSession _session;
    private readonly IConnectivity _connectivity;
    private readonly IOutboxSync _outboxSync;
    private readonly IDeltaSync _deltaSync;
    private readonly IOutboxOwnerProvider _ownerProvider;
    private readonly TimeProvider _timeProvider;
    private readonly ISyncDiagnostics? _diagnostics;
    private readonly IOfflineDiagnostics? _offlineDiagnostics;
    private readonly ILocalDataInitializer? _localData;
    private readonly TimeSpan _budget;

    /// <summary>
    /// Single-flight раннера: ожидание нулевое, поэтому занятый раннер сразу отвечает Busy.
    /// </summary>
    private readonly SemaphoreSlim _runGate = new(1, 1);

    /// <summary>
    /// Создаёт фоновый раннер.
    /// </summary>
    /// <param name="session">Сессия: загружается без UI, по ней проверяются вход и поколение.</param>
    /// <param name="connectivity">Подсказка о сети; раннер не подписывается на её изменения.</param>
    /// <param name="outboxSync">Движок очереди: отправляется первым.</param>
    /// <param name="deltaSync">Движок delta: принимает изменения вторым.</param>
    /// <param name="ownerProvider">Владелец текущей сессии; без него HTTP не выполняется.</param>
    /// <param name="timeProvider">Часы одноразового бюджета прогона.</param>
    /// <param name="diagnostics">Журнал без пользовательских данных; может отсутствовать.</param>
    /// <param name="budget">Бюджет прогона; <c>null</c> — четыре минуты.</param>
    /// <param name="localData">
    /// Проверка локальных баз перед обращением к движкам; <c>null</c> — без проверки
    /// (совместимость тестов и сценариев без локального хранилища).
    /// </param>
    /// <param name="offlineDiagnostics">Обезличенный приёмник событий фона; может отсутствовать.</param>
    /// <exception cref="ArgumentOutOfRangeException">Бюджет не положительный.</exception>
    public BackgroundSyncRunner(
        TokenSession session,
        IConnectivity connectivity,
        IOutboxSync outboxSync,
        IDeltaSync deltaSync,
        IOutboxOwnerProvider ownerProvider,
        TimeProvider timeProvider,
        ISyncDiagnostics? diagnostics = null,
        TimeSpan? budget = null,
        ILocalDataInitializer? localData = null,
        IOfflineDiagnostics? offlineDiagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(connectivity);
        ArgumentNullException.ThrowIfNull(outboxSync);
        ArgumentNullException.ThrowIfNull(deltaSync);
        ArgumentNullException.ThrowIfNull(ownerProvider);
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (budget is { } value && value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(budget),
                value,
                "Бюджет фоновой синхронизации должен быть положительным.");
        }

        _session = session;
        _connectivity = connectivity;
        _outboxSync = outboxSync;
        _deltaSync = deltaSync;
        _ownerProvider = ownerProvider;
        _timeProvider = timeProvider;
        _diagnostics = diagnostics;
        _offlineDiagnostics = offlineDiagnostics;
        _budget = budget ?? DefaultBudget;
        _localData = localData;
    }

    /// <inheritdoc />
    public async Task<BackgroundSyncOutcome> RunAsync(
        BackgroundSyncReason reason,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!await _runGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            // Токен проверяется ещё раз: отмена вызывающего важнее ответа Busy.
            cancellationToken.ThrowIfCancellationRequested();

            return Finish(reason, BackgroundSyncOutcome.Busy);
        }

        try
        {
            return await RunWithBudgetAsync(reason, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Сюда попадает только неожиданный сбой подготовки (например, часов), а не
            // ошибки движков: они классифицируются внутри RunWithBudgetAsync.
            return Finish(reason, BackgroundSyncOutcome.Failed);
        }
        finally
        {
            _runGate.Release();
        }
    }

    /// <summary>
    /// Освобождает семафор прогонов.
    /// </summary>
    public void Dispose() => _runGate.Dispose();

    /// <summary>
    /// Выполняет прогон с бюджетом и связанным токеном.
    /// </summary>
    /// <remarks>
    /// Отмена вызывающего проверяется первой: она пробрасывается, а не превращается в
    /// <see cref="BackgroundSyncOutcome.TimedOut"/>. Истёкший бюджет — это собственный
    /// тайм-аут раннера. Токен вызывающего не отменяется.
    /// </remarks>
    private async Task<BackgroundSyncOutcome> RunWithBudgetAsync(
        BackgroundSyncReason reason,
        CancellationToken callerToken)
    {
        using var timeout = new CancellationTokenSource(_budget, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(callerToken, timeout.Token);

        try
        {
            var outcome = await RunCoreAsync(linked.Token).ConfigureAwait(false);

            // Прогон мог успеть вернуться после отмены токена: платформа не должна получить
            // успешный итог, если вызывающий уже отменил работу.
            callerToken.ThrowIfCancellationRequested();

            if (timeout.IsCancellationRequested)
            {
                outcome = BackgroundSyncOutcome.TimedOut;
            }

            return Finish(reason, outcome);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            // Это отмена собственным бюджетом, а не вызывающим: платформа получает TimedOut.
            return Finish(reason, BackgroundSyncOutcome.TimedOut);
        }
        catch (LocalDataUnavailableException)
        {
            // Базы не открылись ни в проверке, ни в движке: фон завершается без ретрая.
            return Finish(reason, BackgroundSyncOutcome.StorageUnavailable);
        }
        catch (Exception)
        {
            return Finish(reason, BackgroundSyncOutcome.Failed);
        }
    }

    /// <summary>
    /// Один цикл: сессия и владелец, сеть, outbox, delta и проверки идентичности между ними.
    /// </summary>
    private async Task<BackgroundSyncOutcome> RunCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _session.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Хранилище токенов недоступно без участия пользователя — сессии для фона нет.
            return BackgroundSyncOutcome.NoSession;
        }

        if (!_session.IsAuthenticated)
        {
            return BackgroundSyncOutcome.NoSession;
        }

        // Поколение фиксируется до определения владельца: если сессия сменится, пока владелец
        // определяется, проверка перед этапом это заметит и прогон приостановится.
        var sessionGeneration = _session.SessionGeneration;
        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            return BackgroundSyncOutcome.NoSession;
        }

        if (!_connectivity.IsOnline)
        {
            return BackgroundSyncOutcome.Offline;
        }

        // Локальные базы проверяются до движков: при отсутствии ключа или недоступном
        // хранилище фон не открывает базы, не показывает UI и не сбрасывает данные. Платформа
        // считает такой итог успешным и не крутит тесный retry.
        if (_localData is not null)
        {
            LocalDataState state;

            try
            {
                state = await _localData
                    .InitializeAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (LocalDataUnavailableException exception)
            {
                state = exception.State;
            }
            catch (Exception)
            {
                return BackgroundSyncOutcome.Failed;
            }

            if (state != LocalDataState.Ready)
            {
                return BackgroundSyncOutcome.StorageUnavailable;
            }
        }

        if (!await IsSameSessionAsync(ownerId.Value, sessionGeneration, cancellationToken)
                .ConfigureAwait(false))
        {
            return BackgroundSyncOutcome.PausedForSession;
        }

        var outbox = await _outboxSync
            .SyncAsync(OutboxSyncTrigger.BackgroundTimer, cancellationToken)
            .ConfigureAwait(false);

        // Проверка после outbox одновременно является проверкой перед delta: под старым
        // токеном delta не должна принимать чужие или завершённые данные.
        if (!await IsSameSessionAsync(ownerId.Value, sessionGeneration, cancellationToken)
                .ConfigureAwait(false)
            || outbox.PausedForSession)
        {
            return BackgroundSyncOutcome.PausedForSession;
        }

        if (outbox.Offline)
        {
            return BackgroundSyncOutcome.Offline;
        }

        var delta = await _deltaSync
            .SyncAsync(DeltaSyncTrigger.Background, cancellationToken)
            .ConfigureAwait(false);

        if (!await IsSameSessionAsync(ownerId.Value, sessionGeneration, cancellationToken)
                .ConfigureAwait(false)
            || delta.PausedForSession)
        {
            return BackgroundSyncOutcome.PausedForSession;
        }

        if (delta.Offline)
        {
            return BackgroundSyncOutcome.Offline;
        }

        // Старый сервер без delta-маршрута — не ошибка и не повод чистить данные: delta
        // приостановлена до следующей сессии/версии приложения, повторять тесно не нужно.
        if (delta.DeltaUnavailable || outbox.PendingCount > 0 || delta.FailedResources > 0)
        {
            return BackgroundSyncOutcome.Deferred;
        }

        return BackgroundSyncOutcome.Completed;
    }

    /// <summary>
    /// Проверяет, что владелец и поколение сессии не изменились.
    /// </summary>
    /// <remarks>
    /// Поколение и вход проверяются до и после ожидания владельца: смена сессии во время
    /// определения владельца тоже должна остановить прогон, а не отправить строки под новым
    /// токеном. Сбой определения владельца считается сменой сессии.
    /// </remarks>
    private async Task<bool> IsSameSessionAsync(
        Guid ownerId,
        int sessionGeneration,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_session.IsAuthenticated || _session.SessionGeneration != sessionGeneration)
        {
            return false;
        }

        var currentOwner = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        return currentOwner == ownerId
            && _session.IsAuthenticated
            && _session.SessionGeneration == sessionGeneration;
    }

    /// <summary>
    /// Определяет владельца; сбой — отсутствие владельца.
    /// </summary>
    private async Task<Guid?> TryGetOwnerAsync(CancellationToken cancellationToken)
    {
        try
        {
            var owner = await _ownerProvider
                .GetOwnerIdAsync(cancellationToken)
                .ConfigureAwait(false);

            return owner is null || owner.Value == Guid.Empty ? null : owner;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Записывает итог прогона в журнал и возвращает его.
    /// </summary>
    /// <remarks>
    /// В событии только имя повода и статус; идентификатор пользователя, токены и ошибки с
    /// текстом исключения не передаются. Сбой журнала не меняет итог прогона.
    /// </remarks>
    private BackgroundSyncOutcome Finish(
        BackgroundSyncReason reason,
        BackgroundSyncOutcome outcome)
    {
        if (_diagnostics is not null)
        {
            try
            {
                _diagnostics.Record(new SyncDiagnostic(
                    EventName(reason),
                    Outcome: OutcomeName(outcome)));
            }
            catch (Exception)
            {
                // Журнал — не часть синхронизации; его сбой не должен менять итог.
            }
        }

        if (_offlineDiagnostics is not null)
        {
            try
            {
                _offlineDiagnostics.Record(new OfflineDiagnostic(
                    OfflineDiagnosticArea.Background,
                    "Background.Run",
                    Outcome: OutcomeName(outcome)));
            }
            catch (Exception)
            {
                // Журнал — не часть синхронизации; его сбой не должен менять итог.
            }
        }

        return outcome;
    }

    /// <summary>
    /// Имя события журнала по причине фонового запуска.
    /// </summary>
    private static string EventName(BackgroundSyncReason reason) => reason switch
    {
        BackgroundSyncReason.Periodic => "background.periodic",
        BackgroundSyncReason.Immediate => "background.immediate",
        BackgroundSyncReason.Connectivity => "background.connectivity",
        _ => "background.sync",
    };

    /// <summary>
    /// Строковое имя исхода для журнала.
    /// </summary>
    private static string OutcomeName(BackgroundSyncOutcome outcome) => outcome switch
    {
        BackgroundSyncOutcome.Completed => "completed",
        BackgroundSyncOutcome.Deferred => "deferred",
        BackgroundSyncOutcome.NoSession => "noSession",
        BackgroundSyncOutcome.Offline => "offline",
        BackgroundSyncOutcome.PausedForSession => "pausedForSession",
        BackgroundSyncOutcome.Busy => "busy",
        BackgroundSyncOutcome.TimedOut => "timedOut",
        BackgroundSyncOutcome.StorageUnavailable => "storageUnavailable",
        _ => "failed",
    };
}
