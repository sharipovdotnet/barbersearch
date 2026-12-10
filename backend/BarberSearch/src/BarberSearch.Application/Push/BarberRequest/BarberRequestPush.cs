using Microsoft.Extensions.Logging;

// Псевдоним, а не using на пространство имён: это пространство само называется
// BarberRequest, и без псевдонима имя типа разрешалось бы в него, а не в доменную заявку.
using BarberRequestEntity = BarberSearch.Domain.BarberRequests.BarberRequest;

namespace BarberSearch.Application.Push.BarberRequest;

/// <summary>
/// Толерантный вызов <see cref="IBarberRequestPushNotifier"/> из обработчиков решения
/// по заявке на мастера.
/// </summary>
/// <remarks>
/// <para>
/// Одобрение и отклонение используют один контракт: уведомление ставится после успешного
/// сохранения решения, а его сбой не меняет результат команды. Обработка ошибок живёт
/// здесь, а не дублируется в двух обработчиках, — по образцу <c>BookingStatusPush</c>.
/// </para>
/// <para>
/// В журнал попадают только идентификатор заявки и коды ошибок (или тип исключения): ни
/// имени, ни города, ни текста «о себе», ни причины отказа, ни текста сообщения (152-ФЗ).
/// Отмена запроса пробрасывается — отменённый запрос не должен выглядеть успешным, — а
/// исключение транспорта/базы не выходит наружу: решение к этому моменту уже сохранено.
/// </para>
/// </remarks>
internal static class BarberRequestPush
{
    /// <summary>
    /// Ставит push-уведомление о решении, не роняя саму команду.
    /// </summary>
    internal static async Task NotifyAsync(
        IBarberRequestPushNotifier notifier,
        ILogger logger,
        BarberRequestEntity request,
        CancellationToken cancellationToken)
    {
        try
        {
            var notified = await notifier.NotifyDecisionAsync(request, cancellationToken);
            if (notified.IsFailure)
            {
                logger.LogWarning(
                    "Barber request {BarberRequestId} was reviewed, but its push notification was not enqueued: {Codes}.",
                    request.Id,
                    string.Join(", ", notified.Error.Errors.Select(error => error.Code)));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Сбой push не должен откатывать уже сохранённое решение по заявке.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            // Тип, а не текст исключения: сообщение может содержать параметры SQL-запроса.
            logger.LogWarning(
                "Barber request {BarberRequestId} was reviewed, but its push notification failed: {ErrorType}.",
                request.Id,
                exception.GetType().Name);
        }
    }
}
