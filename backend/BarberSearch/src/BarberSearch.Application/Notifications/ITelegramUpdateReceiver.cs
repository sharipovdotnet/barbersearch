using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.Notifications;

/// <summary>
/// Получение обновлений Telegram Bot API исходящими запросами (режим polling).
/// </summary>
/// <remarks>
/// <para>
/// Порт отдельный от <see cref="ITelegramSender"/>: отправка сообщений и приём обновлений —
/// разные операции, и тестам/фейкам отправки не нужно реализовывать методы опроса.
/// Реализация живёт в <c>BarberSearch.Infrastructure.Telegram</c>, ходит в Bot API через
/// именованный <c>HttpClient</c> и знает про <c>Telegram:BotToken</c>.
/// </para>
/// <para>
/// Без настроенного бота методы не делают HTTP-запросов и возвращают ошибку
/// <c>notification.telegram.polling</c>. Конфликт <c>409</c> (вебхук ещё зарегистрирован)
/// отличается кодом <c>notification.telegram.webhookConflict</c>: вызывающий воркер
/// повторяет <see cref="DeleteWebhookAsync"/>, а не считает это обычной сетевой ошибкой.
/// </para>
/// </remarks>
public interface ITelegramUpdateReceiver
{
    /// <summary>
    /// Снимает зарегистрированный вебхук, не удаляя накопленные обновления.
    /// </summary>
    /// <remarks>
    /// Bot API вызывается с <c>drop_pending_updates=false</c>: ожидающее обновление
    /// (например, <c>/start</c>) должно остаться доступным для <c>getUpdates</c>.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<UnitResult<Failure>> DeleteWebhookAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Забирает пачку обновлений Bot API, начиная с <paramref name="offset"/>.
    /// </summary>
    /// <param name="offset">Первый ожидаемый идентификатор обновления.</param>
    /// <param name="limit">Максимальный размер пачки.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>
    /// Успех — список обновлений (возможно пустой). Ошибка — <c>notification.telegram.polling</c>
    /// для сети/HTTP/таймаута или <c>notification.telegram.webhookConflict</c> для <c>409</c>.
    /// </returns>
    Task<Result<IReadOnlyList<TelegramBotUpdate>, Failure>> GetUpdatesAsync(
        long offset,
        int limit,
        CancellationToken cancellationToken = default);
}
