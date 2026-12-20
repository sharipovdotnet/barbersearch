using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.Api.Support;

/// <summary>
/// Чат поддержки клиента: активное обращение, история, создание, сообщения, прочтение и
/// счётчик непрочитанных.
/// </summary>
/// <remarks>
/// <para>
/// Ходит через клиент с <c>AuthenticatedHttpHandler</c>: владелец обращения берётся сервером
/// из токена, а продление пары и заголовок — работа обработчика, а не этого интерфейса.
/// Клиент говорит только со своими обращениями: чужое и несуществующее неразличимы и
/// отвечают <c>404</c>.
/// </para>
/// <para>
/// Обращение — контракт бэкенда, а не локальная копия полей: расхождение с API должно ломать
/// сборку. <c>clientMessageId</c> — ключ идемпотентности одного сообщения: повтор с тем же
/// ключом не создаёт дубль, поэтому его генерирует ViewModel на попытку, а не этот клиент.
/// </para>
/// </remarks>
public interface ISupportApi
{
    /// <summary>
    /// Читает активное обращение клиента вместе с лентой сообщений.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Активное обращение либо <c>null</c>, если обращения нет.</returns>
    /// <exception cref="BarberSearchApiException">Сессия истекла или API ответил ошибкой.</exception>
    Task<SupportRequestDetailResponse?> GetActiveRequestAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает страницу истории закрытых обращений: свежие сверху.
    /// </summary>
    /// <remarks>
    /// Курсор непрозрачен: клиент возвращает его как есть и не разбирает. Пустой курсор
    /// в адрес не попадает — так запрашивается первая страница.
    /// </remarks>
    /// <param name="cursor">Курсор следующей страницы либо <c>null</c> для первой.</param>
    /// <param name="pageSize">
    /// Размер страницы; по умолчанию <see cref="SupportText.HistoryPageSize"/>.
    /// </param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Страница истории и курсор следующей либо <c>null</c>.</returns>
    /// <exception cref="BarberSearchApiException">Сессия истекла или API ответил ошибкой.</exception>
    Task<PagedResponse<SupportRequestSummaryResponse>> GetRequestsAsync(
        string? cursor = null,
        int pageSize = SupportText.HistoryPageSize,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Создаёт обращение с первым сообщением одним запросом.
    /// </summary>
    /// <param name="request">Тема, текст и ключ идемпотентности первого сообщения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Созданное обращение с лентой сообщений.</returns>
    /// <exception cref="BarberSearchApiException">
    /// Уже есть активное обращение, тема или текст недопустимы, сессия истекла.
    /// </exception>
    Task<SupportRequestDetailResponse> CreateRequestAsync(
        CreateSupportRequestRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает своё обращение (активное или закрытое) вместе с лентой сообщений.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Обращение с лентой сообщений.</returns>
    /// <exception cref="BarberSearchApiException">
    /// Обращение не найдено или чужое либо сессия истекла.
    /// </exception>
    Task<SupportRequestDetailResponse> GetRequestAsync(
        Guid requestId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Отправляет сообщение клиента в своё обращение.
    /// </summary>
    /// <remarks>
    /// Повтор с тем же <c>clientMessageId</c> возвращает уже созданное сообщение и не
    /// создаёт дубль: ключ создаётся на попытку, а не на каждый запрос.
    /// </remarks>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="request">Текст и ключ идемпотентности сообщения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Созданное или уже существующее сообщение.</returns>
    /// <exception cref="BarberSearchApiException">
    /// Обращение закрыто или не найдено, текст недопустим, сессия истекла.
    /// </exception>
    Task<SupportMessageResponse> SendMessageAsync(
        Guid requestId,
        SendSupportMessageRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Отмечает своё обращение прочитанным клиентом.
    /// </summary>
    /// <remarks>
    /// Успех — <c>204</c> без тела; повтор безопасен. Тело не читается.
    /// </remarks>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <exception cref="BarberSearchApiException">
    /// Обращение не найдено или чужое либо сессия истекла.
    /// </exception>
    Task MarkReadAsync(Guid requestId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает число непрочитанных сообщений поддержки для бейджа.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Число непрочитанных сообщений оператора.</returns>
    /// <exception cref="BarberSearchApiException">Сессия истекла или API ответил ошибкой.</exception>
    Task<int> GetUnreadCountAsync(CancellationToken cancellationToken = default);
}
