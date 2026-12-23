using System.Text.Json;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.Sync;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Sync;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Движок delta-синхронизации канонического слоя.
/// </summary>
/// <remarks>
/// <para>
/// Single-flight: одновременно идёт не более одного прогона, а запрос синхронизации во время
/// прогона запоминается и запускает ещё один после текущего. Ресурсы обрабатываются в
/// фиксированном порядке <c>profile</c>, <c>bookings</c>, <c>favorites</c>, <c>reviews</c>,
/// <c>support</c>: профиль первым быстро выявляет <c>401</c> и смену пользователя, а ошибка
/// одного ресурса не мешает остальным, кроме ошибок сессии и <c>403</c>.
/// </para>
/// <para>
/// Движок пишет только в <see cref="ISyncStore"/>: ни снимки этапа 1, ни очередь outbox, ни
/// экраны он не трогает. Событие <see cref="ISyncEvents.Changed"/> — логическая инвалидация
/// после успешной обработки ресурса; pending-операция outbox остаётся на месте.
/// </para>
/// <para>
/// Ошибки синхронизации наружу не выходят (кроме отмены вызывающего): временные сбои
/// получают паузу в памяти по расписанию 5 с, 15 с, 60 с, 5 мин, 15 мин, 1 ч, далее 1 ч, и
/// курсор при этом не двигается. Токен вызывающего движок не изменяет и не отменяет.
/// </para>
/// </remarks>
public sealed class DeltaSyncService : IDeltaSync, IDisposable
{
    /// <summary>
    /// Размер страницы delta-выдачи.
    /// </summary>
    private const int PageLimit = 100;

    /// <summary>
    /// Фиксированный порядок ресурсов прогона.
    /// </summary>
    private static readonly SyncResource[] ResourceOrder =
    [
        SyncResource.Profile,
        SyncResource.Bookings,
        SyncResource.Favorites,
        SyncResource.Reviews,
        SyncResource.Support,
    ];

    /// <summary>
    /// Расписание пауз после временной ошибки: 5 с, 15 с, 60 с, 5 мин, 15 мин, 1 ч.
    /// </summary>
    /// <remarks>
    /// После шестой и следующих ошибок остаётся час: пауза не должна растягиваться до
    /// бесконечности, если пользователь снова открыл приложение.
    /// </remarks>
    private static readonly TimeSpan[] BackoffSchedule =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(60),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(15),
        TimeSpan.FromHours(1),
    ];

    private readonly ISyncStore _store;
    private readonly IOutboxOwnerProvider _ownerProvider;
    private readonly IConnectivity _connectivity;
    private readonly TokenSession _session;
    private readonly ISyncApi _api;
    private readonly SyncEvents _events;
    private readonly TimeProvider _timeProvider;
    private readonly ISyncDiagnostics? _diagnostics;

    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly object _retryGate = new();
    private readonly Dictionary<SyncResource, RetryState> _retries = [];

    private int _rerunRequested;
    private int _rerunTrigger;

    /// <summary>
    /// Поколение сессии, для которого уже очищены паузы ресурсов.
    /// </summary>
    private int _retryGeneration = int.MinValue;

    /// <summary>
    /// Поколение сессии, для которого delta признана недоступной (старый сервер, <c>404</c>);
    /// <c>-1</c> — доступна. Новая сессия или перезапуск приложения снова пробуют маршрут.
    /// </summary>
    private int _unavailableGeneration = -1;

    /// <summary>
    /// Создаёт движок delta-синхронизации.
    /// </summary>
    /// <param name="store">Каноническое хранилище <c>offline-sync.db</c>.</param>
    /// <param name="ownerProvider">Определение текущего владельца по сессии.</param>
    /// <param name="connectivity">Подсказка о наличии сети.</param>
    /// <param name="session">Сессия: по ней отличаются завершённая сессия и временный <c>401</c>.</param>
    /// <param name="api">HTTP-клиент delta-эндпоинтов.</param>
    /// <param name="events">Источник событий канонического слоя.</param>
    /// <param name="timeProvider">Часы для пауз повторов.</param>
    /// <param name="diagnostics">Журнал без пользовательских данных; может отсутствовать.</param>
    public DeltaSyncService(
        ISyncStore store,
        IOutboxOwnerProvider ownerProvider,
        IConnectivity connectivity,
        TokenSession session,
        ISyncApi api,
        SyncEvents events,
        TimeProvider timeProvider,
        ISyncDiagnostics? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(ownerProvider);
        ArgumentNullException.ThrowIfNull(connectivity);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _store = store;
        _ownerProvider = ownerProvider;
        _connectivity = connectivity;
        _session = session;
        _api = api;
        _events = events;
        _timeProvider = timeProvider;
        _diagnostics = diagnostics;
    }

    /// <inheritdoc />
    public async Task<DeltaSyncResult> SyncAsync(
        DeltaSyncTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _runGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var result = await RunOnceAsync(trigger, cancellationToken).ConfigureAwait(false);

            while (Interlocked.Exchange(ref _rerunRequested, 0) != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var rerunTrigger = (DeltaSyncTrigger)Volatile.Read(ref _rerunTrigger);

                result = await RunOnceAsync(rerunTrigger, cancellationToken).ConfigureAwait(false);
            }

            return result;
        }
        finally
        {
            _runGate.Release();
        }
    }

    /// <inheritdoc />
    public void RequestSync(DeltaSyncTrigger trigger)
    {
        Interlocked.Exchange(ref _rerunTrigger, (int)trigger);
        Interlocked.Exchange(ref _rerunRequested, 1);

        _ = PumpAsync();
    }

    /// <summary>
    /// Освобождает семафор прогонов.
    /// </summary>
    public void Dispose() => _runGate.Dispose();

    /// <summary>
    /// Фоновый запуск: ждёт освобождения прогона и выполняет все запрошенные прогоны.
    /// </summary>
    /// <remarks>
    /// Ожидание семафора, а не <c>Wait(0)</c>, закрывает гонку между последней проверкой
    /// флага и завершением текущего прогона: запрос не теряется. Исключения фоновой работы
    /// наружу не выходят.
    /// </remarks>
    private async Task PumpAsync()
    {
        try
        {
            await _runGate.WaitAsync().ConfigureAwait(false);

            try
            {
                while (Interlocked.Exchange(ref _rerunRequested, 0) != 0)
                {
                    var trigger = (DeltaSyncTrigger)Volatile.Read(ref _rerunTrigger);

                    await RunOnceAsync(trigger, CancellationToken.None).ConfigureAwait(false);
                }
            }
            finally
            {
                _runGate.Release();
            }
        }
        catch (Exception)
        {
            // Фоновая синхронизация не должна ронять приложение.
        }
    }

    /// <summary>
    /// Один прогон: владелец, сеть, доступность маршрута и ресурсы по порядку.
    /// </summary>
    private async Task<DeltaSyncResult> RunOnceAsync(
        DeltaSyncTrigger trigger,
        CancellationToken cancellationToken)
    {
        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            // Нет владельца — нет HTTP: сессия завершена или токен недоступен без UI.
            return new DeltaSyncResult(false, true, 0, 0, 0, 0);
        }

        if (!_connectivity.IsOnline)
        {
            return new DeltaSyncResult(true, false, 0, 0, 0, 0);
        }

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
            // Хранилище токенов недоступно: сессия останется пустой, 401 будет считаться
            // завершением сессии, а не временной ошибкой.
        }

        var sessionGeneration = _session.SessionGeneration;

        // Новая сессия начинает с чистых пауз: вход после завершения сессии не должен
        // упираться в часовой backoff прежнего пользователя.
        lock (_retryGate)
        {
            if (_retryGeneration != sessionGeneration)
            {
                _retries.Clear();
                _retryGeneration = sessionGeneration;
            }
        }

        if (IsDeltaUnavailable(sessionGeneration))
        {
            return new DeltaSyncResult(false, false, 0, 0, 0, 0, DeltaUnavailable: true);
        }

        var completed = 0;
        var failed = 0;
        var applied = 0;
        var resets = 0;
        var paused = false;
        var unavailable = false;

        foreach (var resource in ResourceOrder)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var currentOwner = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

            if (currentOwner is null || currentOwner.Value != ownerId.Value)
            {
                paused = true;
                break;
            }

            var now = _timeProvider.GetUtcNow();

            if (IsBackoffActive(resource, now))
            {
                // Ресурс ждёт своей паузы: в этом прогоне он не завершён, HTTP не выполняется.
                failed++;
                Record(new SyncDiagnostic("sync.pull", resource, Outcome: "skipped"));
                continue;
            }

            var progress = new ResourceProgress();
            var failure = await SyncResourceAsync(
                    resource,
                    ownerId.Value,
                    sessionGeneration,
                    progress,
                    cancellationToken)
                .ConfigureAwait(false);

            applied += progress.AppliedChanges;
            resets += progress.Resets;

            if (failure == ResourceFailure.None)
            {
                completed++;
                ResetRetry(resource);
                Record(new SyncDiagnostic(
                    "sync.pull",
                    resource,
                    Outcome: "ok",
                    Count: progress.AppliedChanges));
                Notify(resource, progress);
                continue;
            }

            failed++;

            switch (failure)
            {
                case ResourceFailure.Retryable:
                    ScheduleRetry(resource, now);
                    break;

                case ResourceFailure.AuthRetryable:
                    // 401 при живой сессии — временный сбой токена: текущий ресурс получает
                    // паузу, остальные не долбят сервер теми же мёртвыми токенами.
                    ScheduleRetry(resource, now);
                    return Finish();

                case ResourceFailure.SessionPaused:
                case ResourceFailure.OwnerChanged:
                    paused = true;
                    return Finish();

                case ResourceFailure.Forbidden:
                    ResetRetry(resource);
                    return Finish();

                case ResourceFailure.DeltaUnavailable:
                    ResetRetry(resource);
                    unavailable = true;
                    Interlocked.Exchange(ref _unavailableGeneration, sessionGeneration);
                    return Finish();

                default:
                    ResetRetry(resource);
                    break;
            }
        }

        return Finish();

        DeltaSyncResult Finish()
        {
            // Флаг недоступности фиксируется только после фактического 404: до этого момента
            // локальная функция возвращает обычный итог.
            return new DeltaSyncResult(
                false,
                paused,
                completed,
                failed,
                applied,
                resets,
                unavailable);
        }
    }

    /// <summary>
    /// Обрабатывает один ресурс: состояние, полная/инкрементальная выдача, страницы до конца.
    /// </summary>
    private async Task<ResourceFailure> SyncResourceAsync(
        SyncResource resource,
        Guid ownerId,
        int sessionGeneration,
        ResourceProgress progress,
        CancellationToken cancellationToken)
    {
        return resource switch
        {
            SyncResource.Profile => await SyncResourceCoreAsync(
                    resource,
                    ownerId,
                    sessionGeneration,
                    (cursor, token) => _api.GetProfileAsync(cursor, PageLimit, token),
                    progress,
                    cancellationToken)
                .ConfigureAwait(false),
            SyncResource.Bookings => await SyncResourceCoreAsync(
                    resource,
                    ownerId,
                    sessionGeneration,
                    (cursor, token) => _api.GetBookingsAsync(cursor, PageLimit, token),
                    progress,
                    cancellationToken)
                .ConfigureAwait(false),
            SyncResource.Favorites => await SyncResourceCoreAsync(
                    resource,
                    ownerId,
                    sessionGeneration,
                    (cursor, token) => _api.GetFavoritesAsync(cursor, PageLimit, token),
                    progress,
                    cancellationToken)
                .ConfigureAwait(false),
            SyncResource.Reviews => await SyncResourceCoreAsync(
                    resource,
                    ownerId,
                    sessionGeneration,
                    (cursor, token) => _api.GetReviewsAsync(cursor, PageLimit, token),
                    progress,
                    cancellationToken)
                .ConfigureAwait(false),
            SyncResource.Support => await SyncResourceCoreAsync(
                    resource,
                    ownerId,
                    sessionGeneration,
                    (cursor, token) => _api.GetSupportAsync(cursor, PageLimit, token),
                    progress,
                    cancellationToken)
                .ConfigureAwait(false),
            _ => ResourceFailure.ResourceError,
        };
    }

    /// <summary>
    /// Общая обработка ресурса для любого DTO: страницы, проверка тела, запись и событие.
    /// </summary>
    /// <remarks>
    /// Каждая страница пишется одной операцией <see cref="ISyncStore"/>: запись строк и курсора
    /// неразделима. Полная синхронизация идёт в отдельном поколении и заменяет старые строки
    /// только при завершении, поэтому сбой посреди неё не стирает офлайн-данные.
    /// </remarks>
    private async Task<ResourceFailure> SyncResourceCoreAsync<T>(
        SyncResource resource,
        Guid ownerId,
        int sessionGeneration,
        Func<string?, CancellationToken, Task<SyncPageResponse<T>>> fetch,
        ResourceProgress progress,
        CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            var state = await _store
                .GetStateAsync(ownerId, resource, cancellationToken)
                .ConfigureAwait(false);

            string? generation = null;
            string? cursor;
            bool full;

            if (!string.IsNullOrEmpty(state.FullGeneration))
            {
                // Прерванная полная синхронизация продолжается с full_cursor в том же
                // поколении: старые данные остаются доступны до её завершения.
                full = true;
                generation = state.FullGeneration;
                cursor = string.IsNullOrEmpty(state.FullCursor) ? null : state.FullCursor;
                progress.FullSync = true;
            }
            else if (!string.IsNullOrEmpty(state.Cursor))
            {
                full = false;
                cursor = state.Cursor;
            }
            else
            {
                full = true;
                generation = await _store
                    .BeginFullSyncAsync(ownerId, resource, cancellationToken)
                    .ConfigureAwait(false);
                cursor = null;
                progress.FullSync = true;
            }

            var resetAttempted = false;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var currentOwner = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

                if (currentOwner is null || currentOwner.Value != ownerId)
                {
                    return ResourceFailure.OwnerChanged;
                }

                SyncPageResponse<T>? page;

                try
                {
                    page = await fetch(cursor, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (BarberSearchApiException exception)
                {
                    if (IsCursorReset(exception) || IsCursorInvalid(exception))
                    {
                        if (resetAttempted)
                        {
                            // Повторный сброс в том же прогоне: не зацикливаемся, фиксируем
                            // ошибку ресурса и оставляем курсор/поколение как есть.
                            RecordFailure(
                                (int)exception.StatusCode,
                                FirstCode(exception),
                                "cursorResetRepeated",
                                resource);
                            return ResourceFailure.ResourceError;
                        }

                        resetAttempted = true;
                        progress.Resets++;
                        progress.ResetOccurred = true;
                        progress.FullSync = true;
                        progress.ChangedEntityIds.Clear();
                        progress.SeenEntityIds.Clear();

                        generation = await _store
                            .BeginFullSyncAsync(ownerId, resource, cancellationToken)
                            .ConfigureAwait(false);
                        full = true;
                        cursor = null;
                        continue;
                    }

                    return MapApiFailure(resource, exception, sessionGeneration);
                }
                catch (HttpRequestException)
                {
                    RecordFailure(null, null, "transport", resource);
                    return ResourceFailure.Retryable;
                }
                catch (TimeoutException)
                {
                    RecordFailure(null, null, "timeout", resource);
                    return ResourceFailure.Retryable;
                }
                catch (OperationCanceledException)
                {
                    // Токен вызывающего не отменён: это таймаут HttpClient.
                    RecordFailure(null, null, "timeout", resource);
                    return ResourceFailure.Retryable;
                }
                catch (JsonException)
                {
                    RecordFailure(null, null, "sync.invalidPayload", resource);
                    return ResourceFailure.ResourceError;
                }
                catch (Exception)
                {
                    // Сюда попадает и пустой ответ клиента API: это невалидное тело, а не
                    // повод двигать курсор. Остальные ресурсы прогона продолжаются.
                    RecordFailure(null, null, "sync.invalidPayload", resource);
                    return ResourceFailure.ResourceError;
                }

                if (!TryBuildChanges(page, out var changes))
                {
                    RecordFailure(null, null, "sync.invalidPayload", resource);
                    return ResourceFailure.ResourceError;
                }

                currentOwner = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

                if (currentOwner is null || currentOwner.Value != ownerId)
                {
                    return ResourceFailure.OwnerChanged;
                }

                if (full)
                {
                    await _store
                        .ApplyFullPageAsync(
                            ownerId,
                            resource,
                            generation!,
                            page!.NextCursor,
                            changes,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    await _store
                        .ApplyIncrementalPageAsync(
                            ownerId,
                            resource,
                            page!.NextCursor,
                            changes,
                            cancellationToken)
                        .ConfigureAwait(false);

                    foreach (var change in changes)
                    {
                        if (progress.SeenEntityIds.Add(change.Id))
                        {
                            progress.ChangedEntityIds.Add(change.Id);
                        }
                    }
                }

                progress.AppliedChanges += changes.Count;

                if (!page!.HasMore)
                {
                    if (full)
                    {
                        currentOwner = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

                        if (currentOwner is null || currentOwner.Value != ownerId)
                        {
                            return ResourceFailure.OwnerChanged;
                        }

                        await _store
                            .CompleteFullSyncAsync(
                                ownerId,
                                resource,
                                generation!,
                                page.NextCursor,
                                cancellationToken)
                            .ConfigureAwait(false);
                    }

                    return ResourceFailure.None;
                }

                // Страница с hasMore всегда несёт непустой nextCursor: проверено TryBuildChanges.
                cursor = page.NextCursor;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Сбой хранилища или неожиданная ошибка ресурса: страница не применена (транзакция
            // хранилища откатывается), курсор не двигается, следующие ресурсы продолжаются.
            RecordFailure(null, null, "sync.storage", resource);
            return ResourceFailure.ResourceError;
        }
    }

    /// <summary>
    /// Сопоставляет ошибку API с решением движка.
    /// </summary>
    private ResourceFailure MapApiFailure(
        SyncResource resource,
        BarberSearchApiException exception,
        int sessionGeneration)
    {
        var status = (int)exception.StatusCode;
        var code = FirstCode(exception);

        if (status == 401)
        {
            // TokenSession — единственный доступный признак: живая пара означает временный
            // 401 (гонка/просрочка без refresh), отсутствие пары или смена поколения —
            // завершение сессии. Второе приостанавливает все ресурсы без очистки данных.
            var sessionLive = _session.IsAuthenticated
                && _session.SessionGeneration == sessionGeneration;

            RecordFailure(status, code ?? "auth.401", null, resource);

            return sessionLive ? ResourceFailure.AuthRetryable : ResourceFailure.SessionPaused;
        }

        if (status == 403)
        {
            RecordFailure(status, code ?? "sync.forbidden", null, resource);
            return ResourceFailure.Forbidden;
        }

        if (status == 404)
        {
            // Маршрута sync нет (старый сервер): это не ошибка данных и не повод чистить
            // кэш; delta приостанавливается до следующей сессии/версии приложения.
            RecordFailure(status, code ?? "sync.unavailable", null, resource);
            return ResourceFailure.DeltaUnavailable;
        }

        if (status is 408 or 429 || status >= 500)
        {
            RecordFailure(status, code, null, resource);
            return ResourceFailure.Retryable;
        }

        RecordFailure(status, code, null, resource);
        return ResourceFailure.ResourceError;
    }

    /// <summary>
    /// Проверяет тело страницы и превращает строки в изменения канонического слоя.
    /// </summary>
    /// <remarks>
    /// Невалидное или частичное тело не применяется: живая строка обязана иметь
    /// <c>updatedAt</c> и <c>data</c>, tombstone — <c>deletedAt</c> и пустой <c>data</c>;
    /// страница с <c>hasMore</c> обязана нести курсор, иначе пагинация зациклилась бы.
    /// Payload сериализуется теми же настройками, что и остальные ответы API.
    /// </remarks>
    private static bool TryBuildChanges<T>(
        SyncPageResponse<T>? page,
        out List<SyncEntityChange> changes)
        where T : class
    {
        changes = [];

        if (page is null || page.Items is null)
        {
            return false;
        }

        if (page.HasMore && string.IsNullOrWhiteSpace(page.NextCursor))
        {
            return false;
        }

        foreach (var item in page.Items)
        {
            if (item is null || item.Id == Guid.Empty)
            {
                return false;
            }

            if (item.UpdatedAt is not null && item.DeletedAt is null)
            {
                if (item.Data is null)
                {
                    return false;
                }

                changes.Add(new SyncEntityChange(
                    item.Id,
                    item.UpdatedAt,
                    null,
                    false,
                    JsonSerializer.Serialize(item.Data, ApiJson.Options)));
            }
            else if (item.UpdatedAt is null && item.DeletedAt is not null)
            {
                if (item.Data is not null)
                {
                    return false;
                }

                changes.Add(new SyncEntityChange(item.Id, null, item.DeletedAt, true, null));
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Поднимает событие применённых изменений ресурса.
    /// </summary>
    private void Notify(SyncResource resource, ResourceProgress progress)
    {
        var args = new SyncAppliedEventArgs(
            resource,
            progress.FullSync ? [] : progress.ChangedEntityIds,
            progress.FullSync,
            progress.ResetOccurred);

        _events.Notify(args);
    }

    /// <summary>
    /// Проверяет, приостановлена ли delta для этого поколения сессии из-за <c>404</c>.
    /// </summary>
    private bool IsDeltaUnavailable(int sessionGeneration)
    {
        var blocked = Volatile.Read(ref _unavailableGeneration);

        if (blocked < 0)
        {
            return false;
        }

        if (blocked == sessionGeneration)
        {
            return true;
        }

        // Новая сессия: старая приостановка больше не действует.
        Interlocked.CompareExchange(ref _unavailableGeneration, -1, blocked);

        return false;
    }

    /// <summary>
    /// Сопоставляет ответ <c>409</c> с кодом сброса курсора.
    /// </summary>
    private static bool IsCursorReset(BarberSearchApiException exception) =>
        (int)exception.StatusCode == 409 && HasCode(exception, "sync.cursor.reset");

    /// <summary>
    /// Сопоставляет ответ <c>400</c> с кодом невалидного курсора.
    /// </summary>
    private static bool IsCursorInvalid(BarberSearchApiException exception) =>
        (int)exception.StatusCode == 400 && HasCode(exception, "sync.cursor.invalid");

    /// <summary>
    /// Проверяет наличие публичного кода в ответе.
    /// </summary>
    private static bool HasCode(BarberSearchApiException exception, string expected) =>
        exception.ErrorCodes.Contains(expected, StringComparer.Ordinal);

    /// <summary>
    /// Возвращает первый публичный код ошибки либо <c>null</c>.
    /// </summary>
    private static string? FirstCode(BarberSearchApiException exception) =>
        exception.ErrorCodes.Count == 0 ? null : exception.ErrorCodes[0];

    /// <summary>
    /// Определяет владельца; сбой — отсутствие владельца.
    /// </summary>
    private async Task<Guid?> TryGetOwnerAsync(CancellationToken cancellationToken)
    {
        try
        {
            var owner = await _ownerProvider.GetOwnerIdAsync(cancellationToken).ConfigureAwait(false);

            return owner == Guid.Empty ? null : owner;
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
    /// Проверяет, идёт ли ещё пауза ресурса.
    /// </summary>
    private bool IsBackoffActive(SyncResource resource, DateTimeOffset now)
    {
        lock (_retryGate)
        {
            return _retries.TryGetValue(resource, out var state) && state.NextAttemptAt > now;
        }
    }

    /// <summary>
    /// Назначает следующую паузу после временной ошибки.
    /// </summary>
    private void ScheduleRetry(SyncResource resource, DateTimeOffset now)
    {
        lock (_retryGate)
        {
            var failures = _retries.TryGetValue(resource, out var state) ? state.Failures + 1 : 1;

            _retries[resource] = new RetryState(failures, now + Backoff(failures));
        }
    }

    /// <summary>
    /// Сбрасывает паузу ресурса после успеха или окончательной ошибки.
    /// </summary>
    private void ResetRetry(SyncResource resource)
    {
        lock (_retryGate)
        {
            _retries.Remove(resource);
        }
    }

    /// <summary>
    /// Пауза после неудачной попытки по её номеру.
    /// </summary>
    private static TimeSpan Backoff(int failures) =>
        BackoffSchedule[Math.Min(Math.Max(failures, 1) - 1, BackoffSchedule.Length - 1)];

    /// <summary>
    /// Записывает обезличенное событие, не позволяя журналу сломать синхронизацию.
    /// </summary>
    private void RecordFailure(
        int? httpStatus,
        string? errorCode,
        string? localCode,
        SyncResource resource)
    {
        Record(new SyncDiagnostic(
            "sync.pull",
            resource,
            Outcome: "failed",
            HttpStatus: httpStatus,
            ErrorCode: errorCode ?? localCode));
    }

    /// <summary>
    /// Записывает событие в журнал и проглатывает его сбой.
    /// </summary>
    private void Record(SyncDiagnostic diagnostic)
    {
        if (_diagnostics is null)
        {
            return;
        }

        try
        {
            _diagnostics.Record(diagnostic);
        }
        catch (Exception)
        {
            // Журнал — не часть синхронизации; его сбой не должен ронять прогон.
        }
    }

    /// <summary>
    /// Решение движка по ресурсу; успех — <see cref="None"/>.
    /// </summary>
    private enum ResourceFailure
    {
        /// <summary>Ресурс обработан полностью.</summary>
        None,

        /// <summary>Временный сбой: пауза ресурса, остальные продолжаются.</summary>
        Retryable,

        /// <summary><c>401</c> при живой сессии: пауза и остановка прогона.</summary>
        AuthRetryable,

        /// <summary>Ошибка ресурса без паузы, остальные продолжаются.</summary>
        ResourceError,

        /// <summary><c>403</c>: ресурс и прогон остановлены до смены сессии.</summary>
        Forbidden,

        /// <summary><c>404</c> на маршрут sync: delta недоступна.</summary>
        DeltaUnavailable,

        /// <summary>Сессия завершена или недоступна: пауза всех ресурсов.</summary>
        SessionPaused,

        /// <summary>Владелец сменился посреди прогона.</summary>
        OwnerChanged,
    }

    /// <summary>
    /// Накопленные изменения одного ресурса в прогоне.
    /// </summary>
    private sealed class ResourceProgress
    {
        /// <summary>Сколько изменений записано в хранилище.</summary>
        public int AppliedChanges { get; set; }

        /// <summary>Сколько раз ресурс перезапускался полной синхронизацией.</summary>
        public int Resets { get; set; }

        /// <summary>Идентификаторы изменений инкремента; пусто для полной замены.</summary>
        public List<Guid> ChangedEntityIds { get; } = [];

        /// <summary>Множество для исключения дублей идентификаторов в событии.</summary>
        public HashSet<Guid> SeenEntityIds { get; } = [];

        /// <summary>Была ли обработка полной синхронизацией.</summary>
        public bool FullSync { get; set; }

        /// <summary>Был ли ресурс перезапущен из-за сброса курсора.</summary>
        public bool ResetOccurred { get; set; }
    }

    /// <summary>
    /// Пауза ресурса после временных ошибок.
    /// </summary>
    /// <param name="Failures">Сколько подряд временных ошибок.</param>
    /// <param name="NextAttemptAt">Момент, раньше которого ресурс не запрашивается.</param>
    private sealed record RetryState(int Failures, DateTimeOffset NextAttemptAt);
}
