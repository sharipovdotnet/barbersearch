using BarberSearch.Domain.SupportRequests;

namespace BarberSearch.Application.SupportRequests;

/// <summary>
/// Порт оповещения операторов поддержки в Telegram.
/// </summary>
/// <remarks>
/// Реализация best-effort: ошибка транспорта или пустой <c>App:PublicUrl</c> не меняют
/// результат команды, а логируются без текста сообщения и ПДн. Вызывается только после
/// успешного коммита нового сообщения клиента.
/// </remarks>
public interface ISupportTelegramNotifier
{
    /// <summary>
    /// Отправляет короткий пинг о новом обращении или новом сообщении клиента.
    /// </summary>
    /// <param name="request">Обращение после коммита.</param>
    /// <param name="isNewRequest"><c>true</c> — обращение создано; <c>false</c> — новое сообщение.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    Task NotifyNewCustomerMessageAsync(
        SupportRequest request,
        bool isNewRequest,
        CancellationToken cancellationToken = default);
}
