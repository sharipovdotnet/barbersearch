using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests;

/// <summary>
/// Доступ к агрегату <see cref="SupportRequest"/>: чтение, запись и фоновая очистка.
/// </summary>
/// <remarks>
/// <para>
/// Абстракция живёт в Application, реализация — в Infrastructure (PostgreSQL). Отсутствие
/// обращения в <see cref="GetByIdAsync"/> — <c>Error.NotFound</c> с публичным кодом
/// <c>support.request.notFound</c>; у <see cref="GetActiveByUserAsync"/> отсутствие активного
/// обращения — <c>null</c>, а не ошибка.
/// </para>
/// <para>
/// Списки читаются проекциями без загрузки переписок, деталь — с сообщениями. Переписка не
/// входит в allowlist <c>audit_log</c>: это персональные данные, а автор и время уже есть в
/// сообщении, факт закрытия — в <c>closed_at</c>. Поэтому репозиторий не расширяет аудит.
/// </para>
/// </remarks>
public interface ISupportRequestRepository
{
    /// <summary>
    /// Обращение по идентификатору вместе с сообщениями. Сущность отслеживается контекстом,
    /// поэтому её изменения достаточно передать в <see cref="UpdateAsync"/>.
    /// </summary>
    /// <param name="id">Идентификатор обращения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<SupportRequest, Failure>> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Обращение по ключу идемпотентности в рамках владельца вместе с сообщениями;
    /// <c>404 support.request.notFound</c>, если обращения с таким ключом нет.
    /// </summary>
    /// <remarks>
    /// Ключ скоупится владельцем: чужое обращение по ключу не читается. Возвращаются и
    /// закрытые обращения — повтор создания после закрытия должен вернуть то же обращение.
    /// </remarks>
    /// <param name="userId">Владелец обращения.</param>
    /// <param name="idempotencyKey">Нормализованный ключ идемпотентности.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<SupportRequest, Failure>> GetByIdempotencyKeyAsync(
        Guid userId,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Активное обращение пользователя (статус не <c>Closed</c>) с сообщениями без отслеживания;
    /// <c>null</c> — активного обращения нет.
    /// </summary>
    /// <param name="userId">Владелец обращения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<SupportRequest?, Failure>> GetActiveByUserAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Есть ли у пользователя активное обращение. Предпроверка перед созданием, чтобы не
    /// ловить конфликт частичного уникального индекса на обычном пути.
    /// </summary>
    /// <param name="userId">Владелец обращения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<bool, Failure>> HasActiveAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Число непрочитанных клиентом сообщений поддержки: сообщения оператора с временем
    /// создания позже маркера прочтения клиента по всем его обращениям, включая закрытые.
    /// </summary>
    /// <param name="userId">Владелец обращений.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<int, Failure>> CountUnreadForCustomerAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// История закрытых обращений пользователя, свежие сверху
    /// (<c>last_message_at DESC, id DESC</c>).
    /// </summary>
    /// <param name="userId">Владелец обращений.</param>
    /// <param name="cursor">Позиция продолжения или <c>null</c> для первой страницы.</param>
    /// <param name="limit">Сколько строк прочитать (<c>pageSize + 1</c>).</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<SupportRequestSummaryResponse>, Failure>> GetClientPageAsync(
        Guid userId,
        SupportRequestCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница админской очереди обращений.
    /// </summary>
    /// <remarks>
    /// <c>Awaiting</c> читается <c>last_message_at ASC, id ASC</c> (FIFO), остальные фильтры —
    /// <c>last_message_at DESC, id DESC</c>. Направление задаёт статус. Проекция содержит
    /// email и имя клиента, поэтому доступ закрыт <c>AdminOnly</c>.
    /// </remarks>
    /// <param name="status">Фильтр очереди.</param>
    /// <param name="cursor">Позиция продолжения или <c>null</c> для первой страницы.</param>
    /// <param name="limit">Сколько строк прочитать (<c>pageSize + 1</c>).</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<AdminSupportRequestSummaryResponse>, Failure>> GetAdminPageAsync(
        AdminSupportRequestStatus status,
        SupportRequestCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сколько обращений в статусе <c>AwaitingSupport</c> — ровно очередь «Ждут ответа».
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<int, Failure>> CountAwaitingAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Добавляет обращение. Повторное активное обращение ловится частичным уникальным индексом
    /// <c>ux_support_requests_active_user</c> и приходит как <c>support.add.uniqueViolation</c>;
    /// обработчик переводит её в <c>support.request.alreadyActive</c>.
    /// </summary>
    /// <param name="request">Новое обращение с первым сообщением.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<UnitResult<Failure>> AddAsync(
        SupportRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет изменения обращения и его сообщений.
    /// </summary>
    /// <remarks>
    /// Конфликт <c>xmin</c> приходит как <c>support.update.concurrencyConflict</c>; обработчики
    /// переводят его в <c>409 support.request.conflict</c>. Гонка на уникальном индексе
    /// <c>(request_id, client_message_id)</c> приходит как <c>support.update.uniqueViolation</c>
    /// и обрабатывается перечитыванием существующего сообщения.
    /// </remarks>
    /// <param name="request">Изменённое обращение.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<UnitResult<Failure>> UpdateAsync(
        SupportRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет закрытые обращения с <c>closed_at &lt; cutoff</c>; сообщения уходят каскадом.
    /// Возвращает число удалённых обращений.
    /// </summary>
    /// <param name="cutoff">Граница ретенции: всё, что закрыто раньше неё, удаляется.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<int> DeleteClosedBeforeAsync(
        DateTimeOffset cutoff,
        CancellationToken cancellationToken = default);
}
