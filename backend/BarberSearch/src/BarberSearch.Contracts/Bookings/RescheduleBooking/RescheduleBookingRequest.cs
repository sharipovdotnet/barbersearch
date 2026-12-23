namespace BarberSearch.Contracts.Bookings.RescheduleBooking;

/// <summary>
/// Данные запроса на перенос визита.
/// </summary>
/// <remarks>
/// Перенос меняет только время: услуга, салон, барбер, цена и статус остаются прежними,
/// поэтому в теле передаётся одно поле. <see cref="StartAt"/> обязан быть началом слота
/// из <c>GET api/bookings/{id}/reschedule-slots</c>: сетка считается по длительности самой
/// брони, а не по текущему прайсу, и «полуслоты» календарь не принимает. Новое время
/// строго в будущем и не дальше горизонта записи (<c>90</c> дней); иначе — <c>400</c>
/// с кодом <c>booking.reschedule.startAt.*</c>. Успех — <c>204</c> без тела: новое время
/// клиент уже знает из слота, а сервер перечитывается опросом.
/// <para>
/// <paramref name="IdempotencyKey"/> — ключ идемпотентности офлайн-переноса: повтор после
/// потерянного ответа с тем же ключом и тем же временем возвращает успех без повторной
/// записи и уведомлений даже для уже терминальной брони; тот же ключ с другим временем —
/// <c>409 booking.reschedule.idempotencyConflict</c>. <paramref name="ExpectedUpdatedAt"/> —
/// версия брони, которую клиент видел перед переносом: несовпадение с текущей версией
/// даёт <c>409 booking.update.concurrencyConflict</c>. Оба поля необязательны: веб и
/// старые сборки сохраняют прежнее поведение.
/// </para>
/// </remarks>
/// <param name="StartAt">Новое начало визита (UTC-инстант).</param>
/// <param name="IdempotencyKey">
/// Ключ идемпотентности переноса; срезается по краям, пустой — <c>null</c>, не длиннее
/// <c>128</c> символов. <c>null</c> — перенос без ключа (веб, старые сборки).
/// </param>
/// <param name="ExpectedUpdatedAt">
/// Версия брони, которую клиент ожидает изменить; <c>null</c> — проверка версии не выполняется.
/// </param>
public record RescheduleBookingRequest(
    DateTimeOffset StartAt,
    string? IdempotencyKey = null,
    DateTimeOffset? ExpectedUpdatedAt = null);
