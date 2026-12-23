using System.Text.Json;
using BarberSearch.Mobile.Core.Api;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Удаляет закэшированные слоты дня при постановке и любом исходе операции брони.
/// </summary>
/// <remarks>
/// <para>
/// Подписка живёт всё приложение и поднимается из композиционного корня. Экранам не нужно
/// помнить об инвалидации: постановка новой брони или переноса, подтверждение, конфликт,
/// окончательный отказ и удаление строки убирают ровно тот ключ дня, к которому относится
/// операция. Ручной повтор (<c>Retrying</c>) кэш не трогает: время операции не изменилось.
/// </para>
/// <para>
/// Ошибки разбора и хранилища проглатываются; payload и идентификаторы в лог не пишутся.
/// </para>
/// </remarks>
public sealed class BookingSlotCacheInvalidator
{
    private readonly IOutboxEvents _events;
    private readonly ILocalCache _cache;

    /// <summary>
    /// Создаёт инвалидатор и подписывается на события очереди.
    /// </summary>
    /// <param name="events">Поток изменений очереди.</param>
    /// <param name="cache">Локальный кэш, из которого удаляются записи слотов.</param>
    public BookingSlotCacheInvalidator(IOutboxEvents events, ILocalCache cache)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(cache);

        _events = events;
        _cache = cache;
        _events.Changed += OnChanged;
    }

    /// <summary>
    /// Реакция на событие очереди: только изменения, при которых сетка могла устареть.
    /// </summary>
    private void OnChanged(object? sender, OutboxChangedEventArgs args)
    {
        if (args.Kind == OutboxChangeKind.Retrying)
        {
            return;
        }

        _ = InvalidateAsync(args.Operation);
    }

    /// <summary>
    /// Разбирает payload операции и удаляет точный ключ дня.
    /// </summary>
    /// <param name="operation">Снимок операции.</param>
    /// <returns>Задача инвалидации; ошибки не выходят наружу.</returns>
    internal async Task InvalidateAsync(OutboxOperation operation)
    {
        if (operation is null)
        {
            return;
        }

        try
        {
            switch (operation.Kind)
            {
                case OutboxOperationKind.CreateBooking:
                {
                    var payload = Deserialize<CreateBookingPayload>(operation.PayloadJson);

                    if (payload is null
                        || payload.BarberProfileId == Guid.Empty
                        || payload.SalonId == Guid.Empty
                        || payload.SlotDate == default)
                    {
                        return;
                    }

                    await _cache.RemoveAsync(
                            CacheKeys.Public(
                                CacheKeys.BarberSlots(
                                    payload.BarberProfileId,
                                    payload.SalonId,
                                    payload.HairServiceId,
                                    payload.SlotDate)),
                            CancellationToken.None)
                        .ConfigureAwait(false);
                    return;
                }

                case OutboxOperationKind.RescheduleBooking:
                {
                    var payload = Deserialize<RescheduleBookingPayload>(operation.PayloadJson);

                    if (payload is null
                        || payload.BookingId == Guid.Empty
                        || payload.SlotDate == default)
                    {
                        return;
                    }

                    await _cache.RemoveAsync(
                            CacheKeys.User(
                                CacheKeys.RescheduleSlots(payload.BookingId, payload.SlotDate)),
                            CancellationToken.None)
                        .ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (Exception)
        {
            // Инвалидация — подсказка экрану; следующий онлайн-запрос всё равно обновит сетку.
        }
    }

    /// <summary>
    /// Разбирает payload; битый JSON — отсутствие payload, а не исключение наружу.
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
}
