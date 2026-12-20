using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests.Admin;

namespace BarberSearch.Mobile.Core.Api.Admin;

/// <summary>
/// Фильтр админской очереди обращений в поддержку.
/// </summary>
/// <remarks>
/// <para>
/// Значения совпадают с параметром <c>status</c> запроса
/// <c>GET api/v1/admin/support/requests</c>: <c>awaiting</c>, <c>waiting</c>, <c>closed</c>
/// и <c>all</c>. Общего счётчика сервер не отдаёт, поэтому у фильтра нет чисел: сузить
/// выдачу можно только одним из этих значений.
/// </para>
/// <para>
/// Рабочая очередь — <see cref="Awaiting"/>: обращения, где последним писал клиент, старые
/// сверху. Остальные значения нужны для просмотра истории и ожидания клиента.
/// </para>
/// </remarks>
public enum AdminSupportFilter
{
    /// <summary>
    /// Очередь ожидания ответа поддержки, старые сверху: список по умолчанию.
    /// </summary>
    Awaiting,

    /// <summary>
    /// Обращения, ждущие ответа клиента.
    /// </summary>
    Waiting,

    /// <summary>
    /// Закрытые обращения.
    /// </summary>
    Closed,

    /// <summary>
    /// Все обращения любого статуса.
    /// </summary>
    All,
}

/// <summary>
/// Администраторская очередь обращений в поддержку: список, карточка, ответ, прочтение,
/// закрытие и переоткрытие.
/// </summary>
/// <remarks>
/// <para>
/// Повторяет админский API веба (<c>frontend/src/lib/admin-support.ts</c>): контракт
/// отдельный от клиентского, в ответах есть клиент, его последние брони и автор каждого
/// сообщения. Ходит через клиент с <c>AuthenticatedHttpHandler</c>: роль администратора
/// сервер берёт из токена, поэтому клиент и барбер получают <c>403</c>, аноним — <c>401</c>.
/// </para>
/// <para>
/// Записи — <c>POST</c>: сообщение с ключом идемпотентности, отметка прочтения, закрытие и
/// переоткрытие. <c>clientMessageId</c> генерирует ViewModel на попытку, а не этот клиент:
/// повтор с тем же ключом не создаёт дубль. Ошибки клиент не переводит в текст — их
/// раскладывает <see cref="AdminSupportErrors"/>.
/// </para>
/// </remarks>
public interface IAdminSupportApi
{
    /// <summary>
    /// Читает страницу очереди выбранного фильтра.
    /// </summary>
    /// <remarks>
    /// Курсор непрозрачен: он возвращается на сервер как есть и не разбирается. Пустой
    /// курсор в адрес не попадает — так запрашивается первая страница. Для фильтра
    /// <see cref="AdminSupportFilter.Awaiting"/> сервер отдаёт старые обращения первыми.
    /// </remarks>
    /// <param name="filter">Фильтр очереди.</param>
    /// <param name="cursor">Курсор следующей страницы либо <c>null</c> для первой.</param>
    /// <param name="pageSize">Размер страницы, 1..100.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Страница обращений и курсор следующей либо <c>null</c>.</returns>
    /// <exception cref="BarberSearchApiException">
    /// Сессия истекла, роль не администратор, курсор устарел или API ответил ошибкой.
    /// </exception>
    Task<PagedResponse<AdminSupportRequestSummaryResponse>> GetRequestsAsync(
        AdminSupportFilter filter,
        string? cursor,
        int pageSize,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает карточку обращения: переписку с авторами, клиента и последние брони.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Обращение с перепиской, клиентом и последними бронями.</returns>
    /// <exception cref="BarberSearchApiException">
    /// Обращение не найдено, сессия истекла или API ответил ошибкой.
    /// </exception>
    Task<AdminSupportRequestDetailResponse> GetRequestAsync(
        Guid requestId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Отправляет ответ оператора в обращение.
    /// </summary>
    /// <remarks>
    /// Повтор с тем же <c>clientMessageId</c> возвращает уже созданное сообщение и не
    /// создаёт дубль. Пустой текст, слишком длинное сообщение и закрытое обращение сервер
    /// отвергает кодами <c>support.message.*</c> и <c>support.request.closed</c>.
    /// </remarks>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="body">Текст ответа, 1..2000 символов после обрезки пробелов.</param>
    /// <param name="clientMessageId">Ключ идемпотентности сообщения, 1..64 символа.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Созданное или уже существующее сообщение с автором.</returns>
    /// <exception cref="BarberSearchApiException">
    /// Обращение закрыто или не найдено, текст недопустим, сессия истекла.
    /// </exception>
    Task<AdminSupportMessageResponse> SendMessageAsync(
        Guid requestId,
        string body,
        string clientMessageId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Отмечает обращение прочитанным оператором.
    /// </summary>
    /// <remarks>
    /// Успех — <c>204</c> без тела; повтор безопасен, поэтому тело не читается.
    /// </remarks>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <exception cref="BarberSearchApiException">
    /// Обращение не найдено, сессия истекла или API ответил ошибкой.
    /// </exception>
    Task MarkReadAsync(Guid requestId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Закрывает обращение и возвращает обновлённую карточку.
    /// </summary>
    /// <remarks>
    /// Закрытое обращение не принимает новых сообщений ни от клиента, ни от оператора.
    /// Повторное закрытие отвечает <c>409 support.request.invalidStatus</c>.
    /// </remarks>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Обновлённая карточка закрытого обращения.</returns>
    /// <exception cref="BarberSearchApiException">
    /// Обращение уже закрыто или изменилось, не найдено, сессия истекла.
    /// </exception>
    Task<AdminSupportRequestDetailResponse> CloseRequestAsync(
        Guid requestId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Переоткрывает закрытое обращение и возвращает обновлённую карточку.
    /// </summary>
    /// <remarks>
    /// Переоткрыть можно только закрытое обращение; активное отвечает
    /// <c>409 support.request.invalidStatus</c>.
    /// </remarks>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Обновлённая карточка переоткрытого обращения.</returns>
    /// <exception cref="BarberSearchApiException">
    /// Обращение уже активно или изменилось, не найдено, сессия истекла.
    /// </exception>
    Task<AdminSupportRequestDetailResponse> ReopenRequestAsync(
        Guid requestId,
        CancellationToken cancellationToken = default);
}
