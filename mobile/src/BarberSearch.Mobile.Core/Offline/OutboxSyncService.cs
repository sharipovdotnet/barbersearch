using System.Text.Json;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Bookings;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Api.Reviews;
using BarberSearch.Mobile.Core.Api.Support;
using BarberSearch.Mobile.Core.Auth;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Движок отправки очереди: один прогон, один HTTP-запрос за раз, FIFO по сущности.
/// </summary>
/// <remarks>
/// <para>
/// Single-flight: одновременно идёт не более одного прогона, а запрос синхронизации во время
/// прогона выставляет флаг и запускает ещё один прогон после текущего. Внутри прогона
/// выбирается только «голова» каждой сущности (минимальный <c>seq</c>); пока голова ждёт
/// повтора или окончательно отклонена, следующие строки той же сущности не отправляются, а
/// другие сущности продолжают работать.
/// </para>
/// <para>
/// Классификация ошибок опирается на <see cref="ApiFailureClassifier"/> и уточняется видом
/// операции: естественная идемпотентность (повтор избранного, удаление отзыва) считается
/// успехом, <c>401</c> при завершённой сессии приостанавливает очередь без <c>Failed</c>,
/// транспорт и <c>408/429/5xx</c> оставляют операцию в очереди с нарастающей паузой.
/// Операция удаляется после подтверждения; поздний ответ не воскрешает удалённую строку.
/// </para>
/// <para>
/// В лог и наружу не попадают payload, ключи и пользовательские тексты; ошибки синхронизации
/// не выходят из <see cref="SyncAsync"/> (кроме отмены вызывающего).
/// </para>
/// </remarks>
public sealed class OutboxSyncService : IOutboxSync, IDisposable
{
    /// <summary>
    /// Расписание пауз после неудачной попытки: 5 с, 15 с, 60 с, 5 мин, 15 мин, 1 ч.
    /// </summary>
    /// <remarks>
    /// После шестой и следующих неудач остаётся последняя пауза: очередь не должна молчать
    /// часами дольше, если человек снова открыл экран.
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

    private readonly IOutboxStore _store;
    private readonly IOutboxOwnerProvider _ownerProvider;
    private readonly IConnectivity _connectivity;
    private readonly TokenSession _session;
    private readonly IFavoritesApi _favorites;
    private readonly IBookingsApi _bookings;
    private readonly IReviewsApi _reviews;
    private readonly ISupportApi _support;
    private readonly IAccountApi _account;
    private readonly OutboxEvents _events;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _runGate = new(1, 1);

    private int _rerunRequested;
    private int _rerunTrigger;

    /// <summary>
    /// Создаёт движок синхронизации.
    /// </summary>
    /// <param name="store">Хранилище очереди.</param>
    /// <param name="ownerProvider">Определение текущего владельца.</param>
    /// <param name="connectivity">Подсказка о наличии сети.</param>
    /// <param name="session">Сессия: по ней решается, приостановлена ли очередь из-за 401.</param>
    /// <param name="favorites">Клиент избранного.</param>
    /// <param name="bookings">Клиент записей.</param>
    /// <param name="reviews">Клиент отзывов.</param>
    /// <param name="support">Клиент поддержки.</param>
    /// <param name="account">Клиент аккаунта: preflight и сохранение профиля.</param>
    /// <param name="events">Источник событий очереди.</param>
    /// <param name="timeProvider">Часы для пауз и меток.</param>
    public OutboxSyncService(
        IOutboxStore store,
        IOutboxOwnerProvider ownerProvider,
        IConnectivity connectivity,
        TokenSession session,
        IFavoritesApi favorites,
        IBookingsApi bookings,
        IReviewsApi reviews,
        ISupportApi support,
        IAccountApi account,
        OutboxEvents events,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(ownerProvider);
        ArgumentNullException.ThrowIfNull(connectivity);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(favorites);
        ArgumentNullException.ThrowIfNull(bookings);
        ArgumentNullException.ThrowIfNull(reviews);
        ArgumentNullException.ThrowIfNull(support);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _store = store;
        _ownerProvider = ownerProvider;
        _connectivity = connectivity;
        _session = session;
        _favorites = favorites;
        _bookings = bookings;
        _reviews = reviews;
        _support = support;
        _account = account;
        _events = events;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public async Task<OutboxSyncResult> SyncAsync(
        OutboxSyncTrigger trigger,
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

                var rerunTrigger = (OutboxSyncTrigger)Volatile.Read(ref _rerunTrigger);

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
    public void RequestSync(OutboxSyncTrigger trigger)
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
    /// Ожидание семафора, а не <c>Wait(0)</c>, закрывает гонку, когда запрос приходит между
    /// последней проверкой флага текущего прогона и его завершением: флаг не теряется.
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
                    var trigger = (OutboxSyncTrigger)Volatile.Read(ref _rerunTrigger);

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
    /// Один прогон: выбирает головы сущностей и отправляет их по очереди.
    /// </summary>
    private async Task<OutboxSyncResult> RunOnceAsync(
        OutboxSyncTrigger trigger,
        CancellationToken cancellationToken)
    {
        var completed = 0;
        var failed = 0;
        var conflicts = 0;
        var paused = false;
        var offline = false;
        Guid? ownerId = null;
        OutboxOperation? active = null;

        try
        {
            // Прогон мог начаться без UI-координатора (фоновый воркер): строки, оставшиеся
            // InFlight после убийства процесса, возвращаются в очередь внутри того же gate.
            // Conflict не восстанавливается и не отправляется до решения человека.
            await RecoverInFlightAsync(cancellationToken).ConfigureAwait(false);

            ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

            if (!_connectivity.IsOnline)
            {
                offline = true;

                var offlinePending = ownerId is null
                    ? 0
                    : await SafeCountAsync(ownerId.Value).ConfigureAwait(false);

                return new OutboxSyncResult(true, false, 0, 0, offlinePending);
            }

            if (ownerId is null)
            {
                return new OutboxSyncResult(false, true, 0, 0, 0);
            }

            var force = IsForceTrigger(trigger);
            var rows = (await _store
                    .GetOperationsAsync(ownerId.Value, cancellationToken)
                    .ConfigureAwait(false))
                .ToList();
            var skippedEntities = new HashSet<string>(StringComparer.Ordinal);

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Владелец проверяется перед каждой операцией: смена аккаунта посреди прогона
                // не должна отправить строку под чужим токеном.
                var currentOwner = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

                if (currentOwner is null || currentOwner.Value != ownerId.Value)
                {
                    paused = true;
                    break;
                }

                var now = _timeProvider.GetUtcNow();
                var candidate = SelectCandidate(rows, skippedEntities, force, now);

                if (candidate is null)
                {
                    break;
                }

                // Владелец строки и текущая сессия должны совпадать: даже если хранилище
                // вернуло чужую строку, она не уходит под текущим токеном.
                if (candidate.OwnerId != ownerId.Value)
                {
                    paused = true;
                    break;
                }

                var claimed = await _store
                    .ClaimAsync(ownerId.Value, candidate.Id, now, cancellationToken)
                    .ConfigureAwait(false);

                if (claimed is null)
                {
                    // Строку удалили или она уже не ожидает: поздний/повторный ответ не
                    // воскрешает её, просто убираем из локального снимка.
                    rows.RemoveAll(row => row.Id == candidate.Id);
                    continue;
                }

                Replace(rows, claimed);
                active = claimed;

                var execution = await ExecuteAsync(ownerId.Value, claimed, cancellationToken)
                    .ConfigureAwait(false);

                if (execution.Outcome == ExecutionOutcome.Canceled)
                {
                    await ReleaseCanceledAsync(ownerId.Value, claimed).ConfigureAwait(false);
                    active = null;
                    cancellationToken.ThrowIfCancellationRequested();
                    break;
                }

                if (execution.Outcome == ExecutionOutcome.UnauthorizedSession)
                {
                    await _store
                        .MarkAsync(
                            ownerId.Value,
                            claimed.Id,
                            OutboxOperationStatus.Pending,
                            401,
                            "auth.401",
                            ["auth.401"],
                            nextAttemptAt: null,
                            now,
                            CancellationToken.None)
                        .ConfigureAwait(false);

                    active = null;
                    paused = true;
                    break;
                }

                if (execution.Outcome == ExecutionOutcome.Paused)
                {
                    await _store
                        .MarkAsync(
                            ownerId.Value,
                            claimed.Id,
                            OutboxOperationStatus.Pending,
                            httpStatus: null,
                            errorCode: null,
                            [],
                            nextAttemptAt: null,
                            now,
                            CancellationToken.None)
                        .ConfigureAwait(false);

                    active = null;
                    paused = true;
                    break;
                }

                if (execution.Outcome == ExecutionOutcome.Success)
                {
                    var snapshot = await _store
                        .CompleteAsync(ownerId.Value, claimed.Id, cancellationToken)
                        .ConfigureAwait(false);

                    rows.RemoveAll(row => row.Id == claimed.Id);

                    if (snapshot is not null)
                    {
                        _events.Notify(OutboxChangeKind.Completed, snapshot);
                        completed++;
                    }

                    active = null;
                    continue;
                }

                if (execution.Outcome == ExecutionOutcome.Terminal)
                {
                    var rejected = await _store
                        .MarkAsync(
                            ownerId.Value,
                            claimed.Id,
                            OutboxOperationStatus.Failed,
                            execution.HttpStatus,
                            execution.ErrorCode,
                            execution.ErrorCodes,
                            nextAttemptAt: null,
                            now,
                            cancellationToken)
                        .ConfigureAwait(false);

                    if (rejected is null)
                    {
                        rows.RemoveAll(row => row.Id == claimed.Id);
                    }
                    else
                    {
                        Replace(rows, rejected);
                        _events.Notify(OutboxChangeKind.Failed, rejected);
                        failed++;
                    }

                    active = null;
                    skippedEntities.Add(claimed.EntityKey);
                    continue;
                }

                if (execution.Outcome == ExecutionOutcome.Conflict)
                {
                    var conflict = DeserializeConflict(execution.ConflictJson);

                    if (conflict is null)
                    {
                        // Снимок не разобран — это не повод терять строку или повторять её
                        // без версии: ведём себя как этап 2, окончательным отказом.
                        var rejected = await _store
                            .MarkAsync(
                                ownerId.Value,
                                claimed.Id,
                                OutboxOperationStatus.Failed,
                                execution.HttpStatus,
                                execution.ErrorCode,
                                execution.ErrorCodes,
                                nextAttemptAt: null,
                                now,
                                cancellationToken)
                            .ConfigureAwait(false);

                        if (rejected is null)
                        {
                            rows.RemoveAll(row => row.Id == claimed.Id);
                        }
                        else
                        {
                            Replace(rows, rejected);
                            _events.Notify(OutboxChangeKind.Failed, rejected);
                            failed++;
                        }

                        active = null;
                        skippedEntities.Add(claimed.EntityKey);
                        continue;
                    }

                    var conflicted = await _store
                        .MarkConflictAsync(
                            ownerId.Value,
                            claimed.Id,
                            conflict,
                            execution.HttpStatus,
                            execution.ErrorCode,
                            execution.ErrorCodes,
                            now,
                            cancellationToken)
                        .ConfigureAwait(false);

                    if (conflicted is null)
                    {
                        rows.RemoveAll(row => row.Id == claimed.Id);
                    }
                    else
                    {
                        Replace(rows, conflicted);
                        _events.Notify(OutboxChangeKind.Conflict, conflicted);
                        conflicts++;
                    }

                    active = null;
                    skippedEntities.Add(claimed.EntityKey);
                    continue;
                }

                // Повторяемый сбой: пауза и уход сущности из этого прогона.
                var nextAttemptAt = now + Backoff(claimed.Attempts);
                var retry = await _store
                    .MarkAsync(
                        ownerId.Value,
                        claimed.Id,
                        OutboxOperationStatus.Pending,
                        execution.HttpStatus,
                        execution.ErrorCode,
                        execution.ErrorCodes,
                        nextAttemptAt,
                        now,
                        cancellationToken)
                    .ConfigureAwait(false);

                if (retry is null)
                {
                    rows.RemoveAll(row => row.Id == claimed.Id);
                }
                else
                {
                    Replace(rows, retry);
                }

                active = null;
                skippedEntities.Add(claimed.EntityKey);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (active is not null && ownerId is not null)
            {
                await ReleaseCanceledAsync(ownerId.Value, active).ConfigureAwait(false);
            }

            throw;
        }
        catch (Exception)
        {
            // Ошибки синхронизации не выходят в UI: строка остаётся в очереди, следующий
            // триггер попробует снова.
        }

        var pending = ownerId is null
            ? 0
            : await SafeCountAsync(ownerId.Value).ConfigureAwait(false);

        return new OutboxSyncResult(offline, paused, completed, failed, pending, conflicts);
    }

    /// <summary>
    /// Выбирает голову сущности, готовую к отправке: минимальный <c>seq</c> на сущность.
    /// </summary>
    /// <remarks>
    /// Список уже упорядочен хранилищем по <c>seq</c>, поэтому первая встреченная строка
    /// сущности и есть её голова. Голова <c>Failed</c> или <c>InFlight</c> блокирует
    /// остальные строки сущности; форсирующий триггер игнорирует паузу.
    /// </remarks>
    private static OutboxOperation? SelectCandidate(
        List<OutboxOperation> rows,
        HashSet<string> skippedEntities,
        bool force,
        DateTimeOffset now)
    {
        var seenEntities = new HashSet<string>(StringComparer.Ordinal);

        foreach (var row in rows)
        {
            if (!seenEntities.Add(row.EntityKey))
            {
                continue;
            }

            if (skippedEntities.Contains(row.EntityKey))
            {
                continue;
            }

            if (row.Status != OutboxOperationStatus.Pending)
            {
                continue;
            }

            if (!force && row.NextAttemptAt is { } next && next > now)
            {
                continue;
            }

            return row;
        }

        return null;
    }

    /// <summary>
    /// Выполняет HTTP-запрос операции и переводит ответ в итог движка.
    /// </summary>
    private async Task<ExecutionResult> ExecuteAsync(
        Guid ownerId,
        OutboxOperation operation,
        CancellationToken cancellationToken)
    {
        try
        {
            return operation.Kind switch
            {
                OutboxOperationKind.FavoriteSet => await RunFavoriteAsync(
                        ownerId,
                        Deserialize<FavoriteSetPayload>(operation.PayloadJson),
                        cancellationToken)
                    .ConfigureAwait(false),
                OutboxOperationKind.BookingCancel => await RunBookingCancelAsync(
                        Deserialize<BookingCancelPayload>(operation.PayloadJson),
                        operation.IdempotencyKey,
                        cancellationToken)
                    .ConfigureAwait(false),
                OutboxOperationKind.ReviewCreate => await RunReviewCreateAsync(
                        Deserialize<ReviewCreatePayload>(operation.PayloadJson),
                        operation.IdempotencyKey,
                        cancellationToken)
                    .ConfigureAwait(false),
                OutboxOperationKind.ReviewUpdate => await RunReviewUpdateAsync(
                        Deserialize<ReviewUpdatePayload>(operation.PayloadJson),
                        cancellationToken)
                    .ConfigureAwait(false),
                OutboxOperationKind.ReviewDelete => await RunReviewDeleteAsync(
                        Deserialize<ReviewDeletePayload>(operation.PayloadJson),
                        cancellationToken)
                    .ConfigureAwait(false),
                OutboxOperationKind.SupportMessageSend => await RunSupportMessageAsync(
                        Deserialize<SupportMessageSendPayload>(operation.PayloadJson),
                        operation.IdempotencyKey,
                        cancellationToken)
                    .ConfigureAwait(false),
                OutboxOperationKind.SupportRequestCreate => await RunSupportRequestAsync(
                        Deserialize<SupportRequestCreatePayload>(operation.PayloadJson),
                        operation.IdempotencyKey,
                        cancellationToken)
                    .ConfigureAwait(false),
                OutboxOperationKind.ProfileUpdate => await RunProfileUpdateAsync(
                        ownerId,
                        Deserialize<ProfileUpdatePayload>(operation.PayloadJson),
                        cancellationToken)
                    .ConfigureAwait(false),
                _ => ExecutionResult.Terminal(
                    null,
                    "outbox.unsupportedKind",
                    ["outbox.unsupportedKind"]),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExecutionResult.Canceled();
        }
        catch (JsonException)
        {
            return ExecutionResult.Terminal(
                null,
                "outbox.unsupportedPayloadVersion",
                ["outbox.unsupportedPayloadVersion"]);
        }
        catch (Exception)
        {
            return ExecutionResult.Terminal(null, null, []);
        }
    }

    /// <summary>
    /// Избранное: естественная идемпотентность — повтор добавления и отсутствие при удалении.
    /// </summary>
    private async Task<ExecutionResult> RunFavoriteAsync(
        Guid ownerId,
        FavoriteSetPayload payload,
        CancellationToken cancellationToken)
    {
        try
        {
            if (payload.IsFavorite)
            {
                await _favorites
                    .AddFavoriteAsync(ownerId, payload.BarberProfileId, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await _favorites
                    .RemoveFavoriteAsync(ownerId, payload.BarberProfileId, cancellationToken)
                    .ConfigureAwait(false);
            }

            return ExecutionResult.Success();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExecutionResult.Canceled();
        }
        catch (OperationCanceledException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (HttpRequestException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (BarberSearchApiException exception)
        {
            return MapApiException(
                OutboxOperationKind.FavoriteSet,
                payload.IsFavorite,
                exception);
        }
        catch (Exception)
        {
            return ExecutionResult.Terminal(null, null, []);
        }
    }

    /// <summary>
    /// Отмена записи: ключ уходит в тело, повтор с тем же ключом — успех.
    /// </summary>
    private async Task<ExecutionResult> RunBookingCancelAsync(
        BookingCancelPayload payload,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        try
        {
            await _bookings
                .CancelBookingAsync(payload.BookingId, cancellationToken, idempotencyKey)
                .ConfigureAwait(false);

            return ExecutionResult.Success();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExecutionResult.Canceled();
        }
        catch (OperationCanceledException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (HttpRequestException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (BarberSearchApiException exception)
        {
            return MapApiException(OutboxOperationKind.BookingCancel, false, exception);
        }
        catch (Exception)
        {
            return ExecutionResult.Terminal(null, null, []);
        }
    }

    /// <summary>
    /// Создание отзыва с серверным ключом; повтор возвращает тот же отзыв.
    /// </summary>
    private async Task<ExecutionResult> RunReviewCreateAsync(
        ReviewCreatePayload payload,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        try
        {
            await _reviews
                .CreateReviewAsync(
                    payload.BookingId,
                    payload.Rating,
                    payload.Text,
                    cancellationToken,
                    idempotencyKey)
                .ConfigureAwait(false);

            return ExecutionResult.Success();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExecutionResult.Canceled();
        }
        catch (OperationCanceledException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (HttpRequestException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (BarberSearchApiException exception)
        {
            return MapApiException(OutboxOperationKind.ReviewCreate, false, exception);
        }
        catch (Exception)
        {
            return ExecutionResult.Terminal(null, null, []);
        }
    }

    /// <summary>
    /// Правка отзыва: идемпотентная замена без серверного ключа.
    /// </summary>
    private async Task<ExecutionResult> RunReviewUpdateAsync(
        ReviewUpdatePayload payload,
        CancellationToken cancellationToken)
    {
        try
        {
            await _reviews
                .UpdateReviewAsync(
                    payload.ReviewId,
                    payload.Rating,
                    payload.Text,
                    cancellationToken,
                    payload.ExpectedUpdatedAt)
                .ConfigureAwait(false);

            return ExecutionResult.Success();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExecutionResult.Canceled();
        }
        catch (OperationCanceledException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (HttpRequestException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (BarberSearchApiException exception)
        {
            return MapApiException(
                OutboxOperationKind.ReviewUpdate,
                false,
                exception,
                reviewUpdate: payload);
        }
        catch (Exception)
        {
            return ExecutionResult.Terminal(null, null, []);
        }
    }

    /// <summary>
    /// Удаление отзыва: <c>404 review.notFound</c> — уже удалён, то есть успех.
    /// </summary>
    private async Task<ExecutionResult> RunReviewDeleteAsync(
        ReviewDeletePayload payload,
        CancellationToken cancellationToken)
    {
        try
        {
            await _reviews
                .DeleteReviewAsync(
                    payload.ReviewId,
                    cancellationToken,
                    payload.ExpectedUpdatedAt)
                .ConfigureAwait(false);

            return ExecutionResult.Success();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExecutionResult.Canceled();
        }
        catch (OperationCanceledException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (HttpRequestException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (BarberSearchApiException exception)
        {
            return MapApiException(OutboxOperationKind.ReviewDelete, false, exception);
        }
        catch (Exception)
        {
            return ExecutionResult.Terminal(null, null, []);
        }
    }

    /// <summary>
    /// Сообщение поддержки: ключ строки — это <c>clientMessageId</c>.
    /// </summary>
    private async Task<ExecutionResult> RunSupportMessageAsync(
        SupportMessageSendPayload payload,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        try
        {
            await _support
                .SendMessageAsync(
                    payload.RequestId,
                    new SendSupportMessageRequest(payload.Body, idempotencyKey),
                    cancellationToken)
                .ConfigureAwait(false);

            return ExecutionResult.Success();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExecutionResult.Canceled();
        }
        catch (OperationCanceledException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (HttpRequestException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (BarberSearchApiException exception)
        {
            return MapApiException(OutboxOperationKind.SupportMessageSend, false, exception);
        }
        catch (Exception)
        {
            return ExecutionResult.Terminal(null, null, []);
        }
    }

    /// <summary>
    /// Создание обращения: одно значение ключа идёт и в <c>idempotencyKey</c>, и в
    /// <c>clientMessageId</c> первого сообщения.
    /// </summary>
    private async Task<ExecutionResult> RunSupportRequestAsync(
        SupportRequestCreatePayload payload,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        try
        {
            await _support
                .CreateRequestAsync(
                    new CreateSupportRequestRequest(
                        payload.Topic,
                        payload.Message,
                        idempotencyKey,
                        idempotencyKey),
                    cancellationToken)
                .ConfigureAwait(false);

            return ExecutionResult.Success();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExecutionResult.Canceled();
        }
        catch (OperationCanceledException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (HttpRequestException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (BarberSearchApiException exception)
        {
            return MapApiException(OutboxOperationKind.SupportRequestCreate, false, exception);
        }
        catch (Exception)
        {
            return ExecutionResult.Terminal(null, null, []);
        }
    }

    /// <summary>
    /// Профиль: preflight <c>GET users/me</c> подставляет актуальный <c>avatarUrl</c>.
    /// </summary>
    /// <remarks>
    /// Если профиль с сервера принадлежит другому пользователю, строка не отправляется, а
    /// прогон приостанавливается как при смене владельца. Ошибка предварительного чтения не
    /// отправляет <c>PUT</c>: тело без свежего аватара стёрло бы фото с другого устройства.
    /// </remarks>
    private async Task<ExecutionResult> RunProfileUpdateAsync(
        Guid ownerId,
        ProfileUpdatePayload payload,
        CancellationToken cancellationToken)
    {
        MyProfileResponse profile;

        try
        {
            profile = await _account
                .GetMyProfileAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExecutionResult.Canceled();
        }
        catch (OperationCanceledException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (HttpRequestException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (BarberSearchApiException exception)
        {
            return MapPreflightException(exception);
        }
        catch (Exception)
        {
            return ExecutionResult.Terminal(null, null, []);
        }

        if (profile.Id != ownerId)
        {
            return ExecutionResult.Paused();
        }

        try
        {
            await _account
                .UpdateProfileAsync(
                    ownerId,
                    payload.FirstName,
                    payload.LastName,
                    payload.PhoneNumber,
                    profile.AvatarUrl,
                    cancellationToken,
                    payload.ExpectedUpdatedAt)
                .ConfigureAwait(false);

            return ExecutionResult.Success();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExecutionResult.Canceled();
        }
        catch (OperationCanceledException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (HttpRequestException)
        {
            return ExecutionResult.Retryable(null, "transport", ["transport"]);
        }
        catch (BarberSearchApiException exception)
        {
            return MapApiException(
                OutboxOperationKind.ProfileUpdate,
                false,
                exception,
                profileUpdate: payload);
        }
        catch (Exception)
        {
            return ExecutionResult.Terminal(null, null, []);
        }
    }

    /// <summary>
    /// Сопоставляет ответ API с видом операции: успех, повтор, отказ или 401.
    /// </summary>
    private ExecutionResult MapApiException(
        OutboxOperationKind kind,
        bool isFavorite,
        BarberSearchApiException exception,
        ReviewUpdatePayload? reviewUpdate = null,
        ProfileUpdatePayload? profileUpdate = null)
    {
        var status = (int)exception.StatusCode;
        var codes = exception.ErrorCodes.ToArray();

        if (status == 401)
        {
            return Unauthorized();
        }

        var firstCode = codes.Length == 0 ? null : codes[0];

        switch (kind)
        {
            case OutboxOperationKind.FavoriteSet when isFavorite:
                if (status == 409 && HasCode(codes, "user.addFavorite.duplicate"))
                {
                    return ExecutionResult.Success();
                }

                if (status == 400 && HasCode(codes, "user.addFavorite.self"))
                {
                    return ExecutionResult.Terminal(status, firstCode, codes);
                }

                break;

            case OutboxOperationKind.FavoriteSet:
                if (status == 404 && HasCode(codes, "user.removeFavorite.notFound"))
                {
                    return ExecutionResult.Success();
                }

                break;

            case OutboxOperationKind.BookingCancel:
                if (status == 404)
                {
                    return ExecutionResult.Terminal(status, firstCode, codes);
                }

                if (status == 409
                    && (HasCode(codes, "booking.cancel.invalidStatus")
                        || HasCode(codes, "booking.update.concurrencyConflict")))
                {
                    if (TryParseConflict(
                            exception,
                            OutboxOperationKind.BookingCancel,
                            out var bookingConflict)
                        && TryReadData<BookingResponse>(bookingConflict.CurrentJson, out var booking))
                    {
                        if (booking.Status == BookingStatus.Cancelled)
                        {
                            return ExecutionResult.Success();
                        }

                        if (booking.Status is BookingStatus.Completed or BookingStatus.NoShow)
                        {
                            return ExecutionResult.Conflict(
                                status,
                                firstCode,
                                codes,
                                SerializeConflict(bookingConflict));
                        }

                        // Pending/Confirmed: отмена ещё имеет смысл. Для гонки — повтор с
                        // паузой, для невозможного кода invalidStatus — прежний отказ.
                        return HasCode(codes, "booking.update.concurrencyConflict")
                            ? ExecutionResult.Retryable(status, firstCode, codes)
                            : ExecutionResult.Terminal(status, firstCode, codes);
                    }

                    // Старый сервер без current — поведение этапа 2.
                    return HasCode(codes, "booking.cancel.invalidStatus")
                        ? ExecutionResult.Terminal(status, firstCode, codes)
                        : ExecutionResult.Retryable(status, firstCode, codes);
                }

                break;

            case OutboxOperationKind.ReviewCreate:
                if (status == 409
                    && (HasCode(codes, "review.add.uniqueViolation")
                        || HasCode(codes, "review.create.idempotencyConflict")))
                {
                    return ExecutionResult.Terminal(status, firstCode, codes);
                }

                break;

            case OutboxOperationKind.ReviewUpdate:
                if (status == 404)
                {
                    return ExecutionResult.Terminal(status, firstCode, codes);
                }

                if (status == 409
                    && HasCode(codes, "review.update.concurrencyConflict"))
                {
                    if (reviewUpdate is not null
                        && TryParseConflict(exception, OutboxOperationKind.ReviewUpdate, out var reviewConflict)
                        && TryReadData<MyReviewResponse>(reviewConflict.CurrentJson, out var reviewCurrent))
                    {
                        if (reviewCurrent.Rating == reviewUpdate.Rating
                            && string.Equals(reviewCurrent.Text, reviewUpdate.Text, StringComparison.Ordinal))
                        {
                            return ExecutionResult.Success();
                        }

                        return ExecutionResult.Conflict(
                            status,
                            firstCode,
                            codes,
                            SerializeConflict(reviewConflict));
                    }

                    return ExecutionResult.Terminal(status, firstCode, codes);
                }

                break;

            case OutboxOperationKind.ReviewDelete:
                if (status == 404)
                {
                    return ExecutionResult.Success();
                }

                if (status is 400 or 403)
                {
                    return ExecutionResult.Terminal(status, firstCode, codes);
                }

                if (status == 409
                    && HasCode(codes, "review.delete.concurrencyConflict"))
                {
                    if (TryParseConflict(exception, OutboxOperationKind.ReviewDelete, out var deleteConflict))
                    {
                        return ExecutionResult.Conflict(
                            status,
                            firstCode,
                            codes,
                            SerializeConflict(deleteConflict));
                    }

                    return ExecutionResult.Terminal(status, firstCode, codes);
                }

                break;

            case OutboxOperationKind.SupportMessageSend:
                if (status == 404)
                {
                    return ExecutionResult.Terminal(status, firstCode, codes);
                }

                if (status == 409 && HasCode(codes, "support.request.closed"))
                {
                    return ExecutionResult.Terminal(status, firstCode, codes);
                }

                if (status == 409
                    && (HasCode(codes, "support.request.conflict")
                        || codes.Any(code =>
                            code.StartsWith("support.update.", StringComparison.Ordinal))))
                {
                    return ExecutionResult.Retryable(status, firstCode, codes);
                }

                break;

            case OutboxOperationKind.SupportRequestCreate:
                if (status == 400)
                {
                    return ExecutionResult.Terminal(status, firstCode, codes);
                }

                if (status == 409
                    && (HasCode(codes, "support.request.alreadyActive")
                        || HasCode(codes, "support.request.idempotencyConflict")))
                {
                    return ExecutionResult.Terminal(status, firstCode, codes);
                }

                break;

            case OutboxOperationKind.ProfileUpdate:
                if (status is 400 or 403 or 404)
                {
                    return ExecutionResult.Terminal(status, firstCode, codes);
                }

                if (status == 409
                    && HasCode(codes, "user.update.concurrencyConflict"))
                {
                    if (profileUpdate is not null
                        && TryParseConflict(exception, OutboxOperationKind.ProfileUpdate, out var profileConflict)
                        && TryReadData<MyProfileResponse>(profileConflict.CurrentJson, out var profileCurrent))
                    {
                        if (string.Equals(profileCurrent.FirstName, profileUpdate.FirstName, StringComparison.Ordinal)
                            && string.Equals(profileCurrent.LastName, profileUpdate.LastName, StringComparison.Ordinal)
                            && string.Equals(profileCurrent.PhoneNumber, profileUpdate.PhoneNumber, StringComparison.Ordinal))
                        {
                            return ExecutionResult.Success();
                        }

                        return ExecutionResult.Conflict(
                            status,
                            firstCode,
                            codes,
                            SerializeConflict(profileConflict));
                    }

                    return ExecutionResult.Terminal(status, firstCode, codes);
                }

                break;
        }

        var failure = ApiFailureClassifier.Classify(exception, CancellationToken.None);

        return failure.IsRetryable()
            ? ExecutionResult.Retryable(status, firstCode, codes)
            : ExecutionResult.Terminal(status, firstCode, codes);
    }

    /// <summary>
    /// Разбирает серверный снимок <c>current</c> в <see cref="OutboxConflict"/>.
    /// </summary>
    /// <remarks>
    /// Объект без идентификатора считается неразобранным: без него нельзя связать конфликт
    /// с сущностью и открыть сравнение. Отсутствие <c>current</c> или неверный JSON дают
    /// <c>false</c> — движок тогда ведёт себя как этап 2, не создавая ложный конфликт.
    /// </remarks>
    private static bool TryParseConflict(
        BarberSearchApiException exception,
        OutboxOperationKind kind,
        out OutboxConflict conflict)
    {
        conflict = null!;

        if (exception.Current is not { } current
            || current.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        try
        {
            var code = exception.ErrorCodes.Count > 0 ? exception.ErrorCodes[0] : string.Empty;
            var resource = ReadString(current, "resource") ?? ResourceFor(kind);
            var entityId = ReadGuid(current, "id");
            var updatedAt = ReadMoment(current, "updatedAt");
            var currentDeleted = IsDeleted(current);
            var currentJson = current.TryGetProperty("data", out var data)
                && data.ValueKind != JsonValueKind.Null
                    ? data.GetRawText()
                    : null;

            if (entityId == Guid.Empty && currentJson is not null)
            {
                entityId = ReadDataId(currentJson);
            }

            if (entityId == Guid.Empty || string.IsNullOrWhiteSpace(resource))
            {
                return false;
            }

            conflict = new OutboxConflict(
                code,
                resource,
                entityId,
                updatedAt,
                currentDeleted,
                currentJson);

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Читает строковое свойство снимка.
    /// </summary>
    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>
    /// Читает идентификатор снимка.
    /// </summary>
    private static Guid ReadGuid(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            && Guid.TryParse(value.GetString(), out var id))
        {
            return id;
        }

        return Guid.Empty;
    }

    /// <summary>
    /// Читает момент версии снимка.
    /// </summary>
    private static DateTimeOffset? ReadMoment(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            && value.TryGetDateTimeOffset(out var moment))
        {
            return moment;
        }

        return null;
    }

    /// <summary>
    /// Определяет, сообщает ли снимок об удалённой сущности.
    /// </summary>
    /// <remarks>
    /// <c>deletedAt</c> может быть моментом удаления или булевым флагом: непустое значение
    /// означает удаление, <c>null</c> и <c>false</c> — живую сущность.
    /// </remarks>
    private static bool IsDeleted(JsonElement element)
    {
        if (!element.TryGetProperty("deletedAt", out var value)
            || value.ValueKind is JsonValueKind.Null or JsonValueKind.False or JsonValueKind.Undefined)
        {
            return false;
        }

        return value.ValueKind != JsonValueKind.String
            || !string.IsNullOrWhiteSpace(value.GetString());
    }

    /// <summary>
    /// Достаёт идентификатор из <c>data.id</c>, если верхний уровень снимка его не прислал.
    /// </summary>
    private static Guid ReadDataId(string currentJson)
    {
        using var document = JsonDocument.Parse(currentJson);

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return Guid.Empty;
        }

        return ReadGuid(document.RootElement, "id");
    }

    /// <summary>
    /// Ресурс снимка по виду операции — запасной вариант, если сервер не прислал имя ресурса.
    /// </summary>
    private static string ResourceFor(OutboxOperationKind kind) => kind switch
    {
        OutboxOperationKind.BookingCancel => "bookings",
        OutboxOperationKind.ReviewUpdate or OutboxOperationKind.ReviewDelete => "reviews",
        OutboxOperationKind.ProfileUpdate => "profile",
        OutboxOperationKind.FavoriteSet => "favorites",
        OutboxOperationKind.SupportMessageSend or OutboxOperationKind.SupportRequestCreate => "support",
        _ => string.Empty,
    };

    /// <summary>
    /// Разбирает <c>data</c> снимка в DTO ресурса; битый или отсутствующий JSON — <c>false</c>.
    /// </summary>
    private static bool TryReadData<T>(string? json, out T data)
        where T : class
    {
        data = null!;

        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<T>(json, ApiJson.Options);

            if (parsed is null)
            {
                return false;
            }

            data = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Сериализует снимок в <c>conflict_json</c>.
    /// </summary>
    private static string SerializeConflict(OutboxConflict conflict) =>
        JsonSerializer.Serialize(conflict, ApiJson.Options);

    /// <summary>
    /// Разбирает <c>conflict_json</c>, который только что собрал классификатор.
    /// </summary>
    private static OutboxConflict? DeserializeConflict(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<OutboxConflict>(json, ApiJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Восстанавливает <c>InFlight</c>-строки в начале прогона; сбой не отменяет прогон.
    /// </summary>
    private async Task RecoverInFlightAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _store
                .RecoverInFlightAsync(_timeProvider.GetUtcNow(), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Строки останутся InFlight до следующего прогона; они не потеряны.
        }
    }

    /// <summary>
    /// Сопоставляет ошибку предварительного <c>GET users/me</c>: повтор и 401 — особые случаи.
    /// </summary>
    private ExecutionResult MapPreflightException(BarberSearchApiException exception)
    {
        var status = (int)exception.StatusCode;
        var codes = exception.ErrorCodes.ToArray();

        if (status == 401)
        {
            return Unauthorized();
        }

        var firstCode = codes.Length == 0 ? null : codes[0];
        var failure = ApiFailureClassifier.Classify(exception, CancellationToken.None);

        return failure.IsRetryable()
            ? ExecutionResult.Retryable(status, firstCode, codes)
            : ExecutionResult.Terminal(status, firstCode, codes);
    }

    /// <summary>
    /// Решает <c>401</c>: при живом токене это повтор, при завершённой сессии — пауза.
    /// </summary>
    private ExecutionResult Unauthorized()
    {
        var codes = new[] { "auth.401" };

        return _session.IsAuthenticated
            ? ExecutionResult.Retryable(401, "auth.401", codes)
            : ExecutionResult.UnauthorizedSession(401, "auth.401", codes);
    }

    /// <summary>
    /// Проверяет наличие публичного кода в ответе.
    /// </summary>
    private static bool HasCode(string[] codes, string expected) =>
        codes.Contains(expected, StringComparer.Ordinal);

    /// <summary>
    /// Разбирает payload операции; пустой или чужой JSON — ошибка формата.
    /// </summary>
    private static T Deserialize<T>(string payloadJson)
        where T : class =>
        JsonSerializer.Deserialize<T>(payloadJson, ApiJson.Options)
        ?? throw new JsonException("Пустой payload операции outbox.");

    /// <summary>
    /// Пауза после неудачной попытки по её номеру.
    /// </summary>
    private static TimeSpan Backoff(int attempts) =>
        BackoffSchedule[Math.Min(Math.Max(attempts, 1) - 1, BackoffSchedule.Length - 1)];

    /// <summary>
    /// Игнорирует ли триггер паузу <c>NextAttemptAt</c>.
    /// </summary>
    private static bool IsForceTrigger(OutboxSyncTrigger trigger) => trigger
        is OutboxSyncTrigger.AppStart
        or OutboxSyncTrigger.AppResume
        or OutboxSyncTrigger.ConnectivityChanged
        or OutboxSyncTrigger.Enqueue
        or OutboxSyncTrigger.ManualRetry
        or OutboxSyncTrigger.PullToRefresh;

    /// <summary>
    /// Возвращает захваченную операцию в <c>Pending</c> без ошибки при отмене прогона.
    /// </summary>
    private async Task ReleaseCanceledAsync(Guid ownerId, OutboxOperation operation)
    {
        try
        {
            await _store
                .MarkAsync(
                    ownerId,
                    operation.Id,
                    OutboxOperationStatus.Pending,
                    httpStatus: null,
                    errorCode: null,
                    [],
                    nextAttemptAt: null,
                    _timeProvider.GetUtcNow(),
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Если запись не удалась, строка останется InFlight и восстановится при старте.
        }
    }

    /// <summary>
    /// Заменяет строку в локальном снимке по идентификатору.
    /// </summary>
    private static void Replace(List<OutboxOperation> rows, OutboxOperation operation)
    {
        var index = rows.FindIndex(row => row.Id == operation.Id);

        if (index >= 0)
        {
            rows[index] = operation;
        }
        else
        {
            rows.Add(operation);
        }
    }

    /// <summary>
    /// Определяет владельца; сбой — отсутствие владельца.
    /// </summary>
    private async Task<Guid?> TryGetOwnerAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _ownerProvider.GetOwnerIdAsync(cancellationToken).ConfigureAwait(false);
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
    /// Best-effort подсчёт неотправленных строк для итога прогона.
    /// </summary>
    private async Task<int> SafeCountAsync(Guid ownerId)
    {
        try
        {
            return await _store.CountUnsentAsync(ownerId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>
    /// Итог попытки отправить одну операцию.
    /// </summary>
    private enum ExecutionOutcome
    {
        /// <summary>Сервер подтвердил операцию.</summary>
        Success,

        /// <summary>Повторяемый сбой: операция остаётся в очереди с паузой.</summary>
        Retryable,

        /// <summary>Окончательный отказ.</summary>
        Terminal,

        /// <summary>Сервер вернул конфликт с актуальным снимком: нужно решение человека.</summary>
        Conflict,

        /// <summary><c>401</c> при завершённой сессии: очередь приостанавливается.</summary>
        UnauthorizedSession,

        /// <summary>Владелец на сервере не совпал: прогон приостанавливается без ошибки.</summary>
        Paused,

        /// <summary>Прогон отменён вызывающим.</summary>
        Canceled,
    }

    /// <summary>
    /// Результат одной попытки с кодом и HTTP-статусом.
    /// </summary>
    private sealed record ExecutionResult(
        ExecutionOutcome Outcome,
        int? HttpStatus,
        string? ErrorCode,
        IReadOnlyList<string> ErrorCodes,
        string? ConflictJson = null)
    {
        /// <summary>Успех.</summary>
        public static ExecutionResult Success() =>
            new(ExecutionOutcome.Success, null, null, []);

        /// <summary>Повторяемый сбой.</summary>
        public static ExecutionResult Retryable(
            int? httpStatus,
            string? errorCode,
            IReadOnlyList<string> errorCodes) =>
            new(ExecutionOutcome.Retryable, httpStatus, errorCode, errorCodes);

        /// <summary>Окончательный отказ.</summary>
        public static ExecutionResult Terminal(
            int? httpStatus,
            string? errorCode,
            IReadOnlyList<string> errorCodes) =>
            new(ExecutionOutcome.Terminal, httpStatus, errorCode, errorCodes);

        /// <summary>
        /// Конфликт с серверным снимком; <paramref name="conflictJson"/> — сериализованный
        /// <see cref="OutboxConflict"/>, который движок сохранит в строке.
        /// </summary>
        public static ExecutionResult Conflict(
            int? httpStatus,
            string? errorCode,
            IReadOnlyList<string> errorCodes,
            string conflictJson) =>
            new(ExecutionOutcome.Conflict, httpStatus, errorCode, errorCodes, conflictJson);

        /// <summary><c>401</c> с завершённой сессией.</summary>
        public static ExecutionResult UnauthorizedSession(
            int httpStatus,
            string errorCode,
            IReadOnlyList<string> errorCodes) =>
            new(ExecutionOutcome.UnauthorizedSession, httpStatus, errorCode, errorCodes);

        /// <summary>Приостановка из-за смены владельца.</summary>
        public static ExecutionResult Paused() =>
            new(ExecutionOutcome.Paused, null, null, []);

        /// <summary>Отмена прогона.</summary>
        public static ExecutionResult Canceled() =>
            new(ExecutionOutcome.Canceled, null, null, []);
    }
}
