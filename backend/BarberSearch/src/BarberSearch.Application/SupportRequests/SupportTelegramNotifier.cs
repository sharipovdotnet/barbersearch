using BarberSearch.Application.Notifications;
using BarberSearch.Domain.SupportRequests;
using Microsoft.Extensions.Logging;

namespace BarberSearch.Application.SupportRequests;

/// <summary>
/// Telegram-пинг операторов поддержки через существующий <see cref="ITelegramSender"/>.
/// </summary>
/// <remarks>
/// <para>
/// <c>Support:TelegramChatId</c> = <c>0</c> выключает пинг; отдельный бот не нужен, чат
/// задаётся явно (группа поддержки, а не личные чаты барберов). Токен приходит из настроек
/// <c>Telegram</c> внутри <see cref="ITelegramSender"/>.
/// </para>
/// <para>
/// Пустой <c>App:PublicUrl</c> — штатный отказ от отправки: битая относительная ссылка хуже
/// пропущенного пинга, поэтому пишется предупреждение с идентификатором обращения. Ошибки
/// транспорта и таймаут логируются кодом/типом без текста сообщения, email и имени; команда
/// клиента при этом уже закоммичена и не падает. Отправка ограничена таймаутом существующего
/// Telegram-клиента (10 секунд), чтобы не держать ответ дольше разумного.
/// </para>
/// </remarks>
public sealed class SupportTelegramNotifier : ISupportTelegramNotifier
{
    /// <summary>
    /// Верхняя граница ожидания отправки — таймаут именованного Telegram-клиента
    /// (<c>TelegramSender.REQUEST_TIMEOUT</c>, 10 секунд).
    /// </summary>
    public static readonly TimeSpan SEND_TIMEOUT = TimeSpan.FromSeconds(10);

    private readonly ITelegramSender _sender;
    private readonly SupportOptions _supportOptions;
    private readonly AppOptions _appOptions;
    private readonly ILogger<SupportTelegramNotifier> _logger;

    public SupportTelegramNotifier(
        ITelegramSender sender,
        SupportOptions supportOptions,
        AppOptions appOptions,
        ILogger<SupportTelegramNotifier> logger)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(supportOptions);
        ArgumentNullException.ThrowIfNull(appOptions);
        ArgumentNullException.ThrowIfNull(logger);

        _sender = sender;
        _supportOptions = supportOptions;
        _appOptions = appOptions;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task NotifyNewCustomerMessageAsync(
        SupportRequest request,
        bool isNewRequest,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_supportOptions.IsTelegramPingEnabled)
        {
            return;
        }

        var publicUrl = _appOptions.PublicUrl?.Trim();

        if (string.IsNullOrEmpty(publicUrl))
        {
            _logger.LogWarning(
                "Support request {SupportRequestId}: Telegram ping was skipped because App:PublicUrl is not configured.",
                request.Id);

            return;
        }

        var text = SupportMessages.TelegramPing(
            isNewRequest,
            request.Topic,
            SupportMessages.AdminLink(publicUrl, request.Id));

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(SEND_TIMEOUT);

        try
        {
            var sent = await _sender.SendMessageAsync(
                _supportOptions.TelegramChatId,
                text,
                timeoutCts.Token);

            if (sent.IsFailure)
            {
                _logger.LogWarning(
                    "Support request {SupportRequestId}: Telegram ping failed: {Codes}.",
                    request.Id,
                    string.Join(", ", sent.Error.Errors.Select(error => error.Code)));
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning(
                "Support request {SupportRequestId}: Telegram ping timed out or was cancelled.",
                request.Id);
        }
#pragma warning disable CA1031 // Сбой пинга не должен менять результат уже сохранённого сообщения.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            // Тип, а не текст исключения: сообщение может содержать параметры или ПДн.
            _logger.LogWarning(
                "Support request {SupportRequestId}: Telegram ping failed: {ErrorType}.",
                request.Id,
                exception.GetType().Name);
        }
    }
}
