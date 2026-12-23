using System.Text.Json;
using BarberSearch.Mobile.Core.Api;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Резолвер конфликтов очереди: обновляет ожидаемую версию и возвращает строку в отправку.
/// </summary>
/// <remarks>
/// <para>
/// Сервис не принимает решений за человека и не меняет ключ идемпотентности, вид и ключ
/// сущности строки: он только подставляет серверную версию из снимка конфликта. Полезной
/// нагрузкой нового payload остаётся то, что собрал экран.
/// </para>
/// <para>
/// Для операций без ожидаемой версии (<c>BookingCancel</c>) повтор бессмысленен: их конфликт
/// решается только «Оставить серверное». Ошибка хранилища возвращает <c>false</c>, как у
/// <see cref="IOutbox"/>; отмена вызывающего выходит наружу.
/// </para>
/// </remarks>
public sealed class OutboxConflictResolver : IOutboxConflictResolver
{
    private readonly IOutboxStore _store;
    private readonly IOutboxOwnerProvider _ownerProvider;
    private readonly OutboxEvents _events;
    private readonly IOutboxSync _sync;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Создаёт резолвер конфликтов.
    /// </summary>
    /// <param name="store">Хранилище очереди.</param>
    /// <param name="ownerProvider">Определение владельца по сессии.</param>
    /// <param name="events">Источник событий для экранов.</param>
    /// <param name="sync">Движок синхронизации, который просят после разрешения.</param>
    /// <param name="timeProvider">Часы для меток времени.</param>
    public OutboxConflictResolver(
        IOutboxStore store,
        IOutboxOwnerProvider ownerProvider,
        OutboxEvents events,
        IOutboxSync sync,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(ownerProvider);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _store = store;
        _ownerProvider = ownerProvider;
        _events = events;
        _sync = sync;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public Task<bool> RetryMineAsync(
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return RetryMineCoreAsync(operationId, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> EditAndRetryAsync(
        Guid operationId,
        string payloadJson,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return string.IsNullOrWhiteSpace(payloadJson)
            ? Task.FromResult(false)
            : EditAndRetryCoreAsync(operationId, payloadJson, cancellationToken);
    }

    /// <summary>
    /// Повторяет собственную операцию: payload строки получает серверную версию.
    /// </summary>
    private async Task<bool> RetryMineCoreAsync(
        Guid operationId,
        CancellationToken cancellationToken)
    {
        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            return false;
        }

        var operation = await TryGetOperationAsync(ownerId.Value, operationId, cancellationToken)
            .ConfigureAwait(false);

        if (!TryGetConflict(operation, out var conflict))
        {
            return false;
        }

        if (conflict.CurrentUpdatedAt is not { } currentVersion)
        {
            return false;
        }

        if (!TryRewritePayload(
                operation!.Kind,
                operation.PayloadJson,
                operation.EntityKey,
                currentVersion,
                out var rewritten))
        {
            return false;
        }

        return await ResolveAsync(ownerId.Value, operation.Id, rewritten, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Принимает payload экрана, проверяет вид/сущность и подставляет версию из конфликта.
    /// </summary>
    private async Task<bool> EditAndRetryCoreAsync(
        Guid operationId,
        string payloadJson,
        CancellationToken cancellationToken)
    {
        var ownerId = await TryGetOwnerAsync(cancellationToken).ConfigureAwait(false);

        if (ownerId is null)
        {
            return false;
        }

        var operation = await TryGetOperationAsync(ownerId.Value, operationId, cancellationToken)
            .ConfigureAwait(false);

        if (!TryGetConflict(operation, out var conflict))
        {
            return false;
        }

        if (!TryRewritePayload(
                operation!.Kind,
                payloadJson,
                operation.EntityKey,
                conflict.CurrentUpdatedAt,
                out var rewritten))
        {
            return false;
        }

        return await ResolveAsync(ownerId.Value, operation.Id, rewritten, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Проверяет, что строка находится в конфликте и снимок сохранился.
    /// </summary>
    private static bool TryGetConflict(
        OutboxOperation? operation,
        out OutboxConflict conflict)
    {
        if (operation is not { Status: OutboxOperationStatus.Conflict, Conflict: { } snapshot })
        {
            conflict = null!;
            return false;
        }

        conflict = snapshot;
        return true;
    }

    /// <summary>
    /// Пересобирает payload того же вида с ожидаемой версией из конфликта.
    /// </summary>
    /// <remarks>
    /// Идентификатор внутри payload сверяется с ключом сущности строки: экран не может
    /// незаметно подменить отзыв или профиль чужой операцией. Поля формы здесь не
    /// валидируются — это уже сделал экран.
    /// </remarks>
    private static bool TryRewritePayload(
        OutboxOperationKind kind,
        string payloadJson,
        string entityKey,
        DateTimeOffset? currentUpdatedAt,
        out string rewritten)
    {
        rewritten = string.Empty;

        switch (kind)
        {
            case OutboxOperationKind.ReviewUpdate:
            {
                if (currentUpdatedAt is not { } version)
                {
                    return false;
                }

                if (!HasProperties(payloadJson, "reviewId", "rating"))
                {
                    return false;
                }

                var payload = Deserialize<ReviewUpdatePayload>(payloadJson);

                if (payload is null
                    || payload.ReviewId == Guid.Empty
                    || OutboxEntityKeys.Review(payload.ReviewId) != entityKey)
                {
                    return false;
                }

                rewritten = Serialize(payload with { ExpectedUpdatedAt = version });
                return true;
            }

            case OutboxOperationKind.ReviewDelete:
            {
                if (currentUpdatedAt is not { } version)
                {
                    return false;
                }

                if (!HasProperties(payloadJson, "reviewId")
                    || HasProperty(payloadJson, "rating")
                    || HasProperty(payloadJson, "text"))
                {
                    return false;
                }

                var payload = Deserialize<ReviewDeletePayload>(payloadJson);

                if (payload is null
                    || payload.ReviewId == Guid.Empty
                    || OutboxEntityKeys.Review(payload.ReviewId) != entityKey)
                {
                    return false;
                }

                rewritten = Serialize(payload with { ExpectedUpdatedAt = version });
                return true;
            }

            case OutboxOperationKind.ProfileUpdate:
            {
                if (currentUpdatedAt is not { } version)
                {
                    return false;
                }

                if (entityKey != OutboxEntityKeys.Profile
                    || !HasProperties(payloadJson, "firstName", "lastName")
                    || HasProperty(payloadJson, "reviewId"))
                {
                    return false;
                }

                var payload = Deserialize<ProfileUpdatePayload>(payloadJson);

                if (payload is null)
                {
                    return false;
                }

                rewritten = Serialize(payload with { ExpectedUpdatedAt = version });
                return true;
            }

            case OutboxOperationKind.CreateBooking:
            {
                // У создания нет серверной версии: конфликт решается новым временем или
                // ценой, а ключ и RequestId обязаны остаться прежними.
                if (!HasProperties(payloadJson, "requestId"))
                {
                    return false;
                }

                var payload = Deserialize<CreateBookingPayload>(payloadJson);

                if (payload is null
                    || payload.RequestId == Guid.Empty
                    || OutboxEntityKeys.BookingDraft(payload.RequestId) != entityKey)
                {
                    return false;
                }

                rewritten = Serialize(payload);
                return true;
            }

            case OutboxOperationKind.RescheduleBooking:
            {
                // Версия применяется, только если сервер её прислал; новый слот при этом
                // сохраняется. Идентификатор брони должен совпадать с ключом сущности.
                if (!HasProperties(payloadJson, "bookingId", "startAt"))
                {
                    return false;
                }

                var payload = Deserialize<RescheduleBookingPayload>(payloadJson);

                if (payload is null
                    || payload.BookingId == Guid.Empty
                    || OutboxEntityKeys.Booking(payload.BookingId) != entityKey)
                {
                    return false;
                }

                rewritten = Serialize(currentUpdatedAt is { } version
                    ? payload with { ExpectedUpdatedAt = version }
                    : payload);
                return true;
            }

            default:
                // BookingCancel и операции без ожидаемой версии не повторяются из конфликта:
                // их решение — «Оставить серверное» или новая операция пользователя.
                return false;
        }
    }

    /// <summary>
    /// Записывает разрешение, уведомляет экраны и просит синхронизацию.
    /// </summary>
    private async Task<bool> ResolveAsync(
        Guid ownerId,
        Guid operationId,
        string payloadJson,
        CancellationToken cancellationToken)
    {
        OutboxOperation? resolved;

        try
        {
            resolved = await _store
                .ResolveConflictAsync(
                    ownerId,
                    operationId,
                    payloadJson,
                    _timeProvider.GetUtcNow(),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }

        if (resolved is null)
        {
            return false;
        }

        _events.Notify(OutboxChangeKind.Retrying, resolved);
        _sync.RequestSync(OutboxSyncTrigger.ManualRetry);

        return true;
    }

    /// <summary>
    /// Определяет владельца; сбой определения — отсутствие владельца.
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
    /// Читает строку владельца; сбой хранилища — отсутствие строки.
    /// </summary>
    private async Task<OutboxOperation?> TryGetOperationAsync(
        Guid ownerId,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _store
                .GetOperationAsync(ownerId, operationId, cancellationToken)
                .ConfigureAwait(false);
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
    /// Проверяет наличие обязательных полей payload, чтобы отклонить чужой вид операции.
    /// </summary>
    private static bool HasProperties(string payloadJson, params string[] names)
    {
        try
        {
            using var document = JsonDocument.Parse(payloadJson);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var name in names)
            {
                if (!document.RootElement.TryGetProperty(name, out _))
                {
                    return false;
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Проверяет наличие одного свойства payload.
    /// </summary>
    private static bool HasProperty(string payloadJson, string name) =>
        HasProperties(payloadJson, name);

    /// <summary>
    /// Разбирает payload; битый JSON — неверный payload, а не исключение наружу.
    /// </summary>
    private static T? Deserialize<T>(string payloadJson)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(payloadJson, ApiJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Сериализует payload теми же настройками, что и остальные запросы API.
    /// </summary>
    private static string Serialize<T>(T payload) =>
        JsonSerializer.Serialize(payload, ApiJson.Options);
}
