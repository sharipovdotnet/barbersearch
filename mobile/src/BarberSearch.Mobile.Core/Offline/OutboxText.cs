using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Тексты статуса и причины отказа операции outbox для человека.
/// </summary>
/// <remarks>
/// <para>
/// Причина выбирается по публичным кодам и HTTP-коду, а не по английскому <c>detail</c>:
/// текст сервера не является контрактом и на русском телефоне читался бы по-английски.
/// Конкретные ошибки используют уже существующие строки каталога; запасной текст —
/// «Изменение не отправлено. Повторите попытку.». Новые строки статусов и запасного
/// текста — из общего набора этапа 2.
/// </para>
/// <para>
/// Экран может расширить маппинг своими текстами, но не должен показывать <c>detail</c>.
/// </para>
/// </remarks>
public static class OutboxText
{
    /// <summary>
    /// Человеческое название состояния операции.
    /// </summary>
    /// <param name="status">Состояние строки.</param>
    /// <returns>
    /// «Ожидает отправки», «Отправляется…», «Не отправлено» или «Нужно решить» для конфликта.
    /// </returns>
    public static string Status(OutboxOperationStatus status) => status switch
    {
        OutboxOperationStatus.Pending => Loc.T("Ожидает отправки"),
        OutboxOperationStatus.InFlight => Loc.T("Отправляется…"),
        OutboxOperationStatus.Conflict => Loc.T("Нужно решить"),
        _ => Loc.T("Не отправлено"),
    };

    /// <summary>
    /// Объяснение конфликта с сервером для экрана сравнения и списка конфликтов.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Основной источник — публичный код конфликта: он задаёт ресурс, даже если экран
    /// показывает строку другой операции. Если кода нет, ресурс определяется видом операции.
    /// Неизвестный код не угадывается: человек увидит нейтральную строку, а не чужой текст.
    /// </para>
    /// <para>
    /// Текст описывает только ситуацию («изменилось на сервере»); что именно выбрать —
    /// «Оставить серверное» или «Повторить моё» — экран говорит отдельными строками.
    /// </para>
    /// </remarks>
    /// <param name="operation">Операция в статусе <c>Conflict</c>.</param>
    /// <returns>Строка для человека на текущем языке интерфейса.</returns>
    public static string DescribeConflict(OutboxOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        var code = operation.Conflict?.Code ?? operation.LastErrorCode;

        if (!string.IsNullOrWhiteSpace(code))
        {
            return Loc.T(code switch
            {
                "review.update.concurrencyConflict" or "review.delete.concurrencyConflict" =>
                    "Отзыв изменился на сервере, пока приложение было без сети.",
                "user.update.concurrencyConflict" =>
                    "Профиль изменился на сервере, пока приложение было без сети.",
                "booking.cancel.invalidStatus" or "booking.update.concurrencyConflict" =>
                    "Запись изменилась на сервере, пока приложение было без сети.",
                _ => "Есть изменения, которые требуют решения.",
            });
        }

        return Loc.T(operation.Kind switch
        {
            OutboxOperationKind.ReviewUpdate or OutboxOperationKind.ReviewDelete =>
                "Отзыв изменился на сервере, пока приложение было без сети.",
            OutboxOperationKind.ProfileUpdate =>
                "Профиль изменился на сервере, пока приложение было без сети.",
            OutboxOperationKind.BookingCancel =>
                "Запись изменилась на сервере, пока приложение было без сети.",
            _ => "Есть изменения, которые требуют решения.",
        });
    }

    /// <summary>
    /// Причина, по которой операция не отправлена или отклонена сервером.
    /// </summary>
    /// <param name="operation">Неуспешная операция.</param>
    /// <returns>Строка для человека на текущем языке интерфейса.</returns>
    public static string DescribeFailure(OutboxOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        foreach (var code in operation.LastErrorCodes)
        {
            if (TryMapCode(code, operation.Kind, out var mapped))
            {
                return Loc.T(mapped);
            }
        }

        if (!string.IsNullOrWhiteSpace(operation.LastErrorCode)
            && TryMapCode(operation.LastErrorCode, operation.Kind, out var single))
        {
            return Loc.T(single);
        }

        if (operation.LastErrorCode is "transport" or "auth.401")
        {
            return Loc.T("Изменение не отправлено. Повторите попытку.");
        }

        return Loc.T(Fallback(operation.Kind));
    }

    /// <summary>
    /// Сопоставляет публичный код ошибки с существующей строкой каталога.
    /// </summary>
    /// <param name="code">Публичный код ответа.</param>
    /// <param name="kind">Вид операции — некоторые коды общие для нескольких операций.</param>
    /// <param name="text">Русская строка-ключ каталога.</param>
    /// <returns><c>true</c>, если код известен.</returns>
    private static bool TryMapCode(string code, OutboxOperationKind kind, out string text)
    {
        switch (code)
        {
            case "booking.cancel.invalidStatus":
                text = "Запись уже нельзя отменить.";
                return true;
            case "booking.notFound":
                text = "Запись не найдена.";
                return true;
            case "user.addFavorite.barberProfileNotFound":
                text = "Мастер больше недоступен.";
                return true;
            case "user.addFavorite.self":
                text = "Свой профиль нельзя добавить в избранное.";
                return true;
            case "review.notFound":
                text = "Отзыв больше не существует.";
                return true;
            case "review.update.concurrencyConflict":
                text = "Отзыв изменился в другой вкладке — обновите список.";
                return true;
            case "review.add.uniqueViolation":
                text = "По этой записи уже есть отзыв — второй оставить нельзя.";
                return true;
            case "review.create.bookingNotCompleted":
                text = "Отзыв можно оставить только после завершённого визита.";
                return true;
            case "support.request.closed":
                text = "Обращение закрыто. Начните новое, чтобы написать снова.";
                return true;
            case "support.request.notFound":
                text = "Обращение не найдено.";
                return true;
            case "support.request.alreadyActive":
                text = "У вас уже есть активное обращение.";
                return true;
            case "support.request.idempotencyConflict":
                text = "Не удалось отправить обращение.";
                return true;
            case "review.create.idempotencyConflict":
                text = "Не удалось сохранить отзыв.";
                return true;
            case "auth.forbidden" when kind == OutboxOperationKind.ReviewCreate:
                text = "Оставить отзыв может только клиент этой записи.";
                return true;
            default:
                text = string.Empty;
                return false;
        }
    }

    /// <summary>
    /// Запасной текст по виду операции, когда код не говорит ничего конкретного.
    /// </summary>
    /// <param name="kind">Вид операции.</param>
    /// <returns>Русская строка-ключ каталога.</returns>
    private static string Fallback(OutboxOperationKind kind) => kind switch
    {
        OutboxOperationKind.FavoriteSet => "Не удалось изменить избранное.",
        OutboxOperationKind.BookingCancel => "Не удалось отменить запись.",
        OutboxOperationKind.ReviewCreate or OutboxOperationKind.ReviewUpdate => "Не удалось сохранить отзыв.",
        OutboxOperationKind.ReviewDelete => "Не удалось удалить отзыв.",
        OutboxOperationKind.SupportMessageSend => "Не удалось отправить сообщение.",
        OutboxOperationKind.SupportRequestCreate => "Не удалось отправить обращение.",
        OutboxOperationKind.ProfileUpdate => "Не удалось сохранить профиль.",
        _ => "Изменение не отправлено. Повторите попытку.",
    };
}
