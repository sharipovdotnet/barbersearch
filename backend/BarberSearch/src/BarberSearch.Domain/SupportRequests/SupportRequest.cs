using BarberSearch.Domain.Common;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Domain.SupportRequests;

/// <summary>
/// Обращение в поддержку — агрегатный корень с неизменяемыми сообщениями внутри.
/// </summary>
/// <remarks>
/// <para>
/// У пользователя не больше одного активного обращения (статус не <c>Closed</c>):
/// это обеспечивает предпроверка в Application и частичный уникальный индекс
/// <c>ux_support_requests_active_user</c>. Закрытые обращения остаются в истории.
/// </para>
/// <para>
/// Тема обращения неизменяема после создания; <see cref="ClosedAt"/> заполнен тогда и только
/// тогда, когда статус <see cref="SupportRequestStatus.Closed"/>. Кто закрыл или переоткрыл
/// обращение, домен не хранит: факт и время решения уже есть в <see cref="ClosedAt"/> и
/// сообщениях с авторами, а переписка в <c>audit_log</c> не дублируется (152-ФЗ).
/// </para>
/// <para>
/// Время приходит аргументом из Application (<c>TimeProvider</c>): домен не читает системные
/// часы, поэтому метки очереди и прочтения проверяются детерминированно (R-27).
/// </para>
/// </remarks>
public class SupportRequest : AggregateRoot
{
    /// <summary>Публичный код «неизвестная тема»; 400.</summary>
    private const string TOPIC_INVALID_CODE = "support.topic.invalid";

    /// <summary>Публичный код «пустое сообщение»; 400.</summary>
    private const string MESSAGE_EMPTY_CODE = "support.message.empty";

    /// <summary>Публичный код «сообщение длиннее предела»; 400.</summary>
    private const string MESSAGE_TOO_LONG_CODE = "support.message.tooLong";

    /// <summary>Публичный код «некорректный clientMessageId»; 400.</summary>
    private const string CLIENT_MESSAGE_ID_INVALID_CODE =
        "support.message.clientMessageId.invalid";

    /// <summary>Публичный код «обращение закрыто, новые сообщения запрещены»; 409.</summary>
    private const string REQUEST_CLOSED_CODE = "support.request.closed";

    /// <summary>Публичный код «недопустимый переход статуса»; 409.</summary>
    private const string INVALID_STATUS_CODE = "support.request.invalidStatus";

    /// <summary>Публичный код «некорректный ключ идемпотентности обращения»; 400.</summary>
    private const string IDEMPOTENCY_KEY_INVALID_CODE = "support.request.idempotencyKey";

    private const string USER_ID_INVALID_CODE = "support.request.userId";

    private readonly List<SupportMessage> _messages = [];

    /// <summary>Владелец обращения. Ссылка на другой агрегат — только идентификатор.</summary>
    public Guid UserId { get; private set; }

    /// <summary>Тема обращения; после создания не меняется.</summary>
    public SupportTopic Topic { get; private set; }

    /// <summary>Текущий статус обращения.</summary>
    public SupportRequestStatus Status { get; private set; }

    /// <summary>Время последнего сообщения — ключ очередей и истории.</summary>
    public DateTimeOffset LastMessageAt { get; private set; }

    /// <summary>
    /// Ключ идемпотентности создания обращения; <c>null</c> — ключ не передавался.
    /// </summary>
    /// <remarks>
    /// Хранится на обращении всю его жизнь, включая закрытое: повтор создания с тем же
    /// ключом и тем же телом возвращает это обращение, а не создаёт второе. Удалённое по
    /// ретенции обращение уносит ключ вместе с собой.
    /// </remarks>
    public string? IdempotencyKey { get; private set; }

    /// <summary>Когда обращение закрыто; <c>null</c> у активного.</summary>
    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>Когда клиент последний раз читал обращение; <c>null</c> — ещё не читал.</summary>
    public DateTimeOffset? CustomerLastReadAt { get; private set; }

    /// <summary>
    /// Общий маркер прочтения операторов: когда кто-либо из администраторов последний раз читал
    /// обращение; <c>null</c> — ещё не читал. Персональных маркеров в этом срезе нет.
    /// </summary>
    public DateTimeOffset? OperatorLastReadAt { get; private set; }

    /// <summary>Сообщения обращения в порядке добавления.</summary>
    public IReadOnlyCollection<SupportMessage> Messages => _messages.AsReadOnly();

    /// <summary>
    /// Есть ли у клиента непрочитанные сообщения поддержки: сообщения оператора с временем
    /// создания позже маркера прочтения клиента.
    /// </summary>
    public bool HasUnreadForCustomer
        => _messages.Any(message =>
            message.Sender == SupportMessageSender.Operator
            && (CustomerLastReadAt is null || message.CreatedAt > CustomerLastReadAt.Value));

    /// <summary>
    /// Есть ли у оператора непрочитанные сообщения клиента: сообщения клиента с временем
    /// создания позже общего маркера прочтения операторов.
    /// </summary>
    public bool HasUnreadForOperator
        => _messages.Any(message =>
            message.Sender == SupportMessageSender.Customer
            && (OperatorLastReadAt is null || message.CreatedAt > OperatorLastReadAt.Value));

    private SupportRequest()
    {
    }

    /// <summary>
    /// Создаёт обращение в статусе <see cref="SupportRequestStatus.AwaitingSupport"/>
    /// с первым сообщением клиента.
    /// </summary>
    /// <remarks>
    /// Все поля валидируются сразу, поэтому клиент получает полный список проблем. Тема должна
    /// быть определённым значением <see cref="SupportTopic"/>, текст после обрезки пробелов —
    /// 1..2000 символов, <paramref name="clientMessageId"/> — 1..64 символа.
    /// </remarks>
    /// <param name="userId">Владелец обращения.</param>
    /// <param name="topic">Тема обращения.</param>
    /// <param name="message">Текст первого сообщения.</param>
    /// <param name="clientMessageId">Ключ идемпотентности первого сообщения.</param>
    /// <param name="now">Момент создания в UTC.</param>
    /// <param name="idempotencyKey">
    /// Ключ идемпотентности создания; пробелы по краям срезаются, пустая строка — <c>null</c>.
    /// </param>
    public static Result<SupportRequest, Failure> Create(
        Guid userId,
        SupportTopic topic,
        string? message,
        string clientMessageId,
        DateTimeOffset now,
        string? idempotencyKey = null)
    {
        var errors = DomainErrors.Collect();

        if (userId == Guid.Empty)
        {
            errors.Add(Error.Validation(
                USER_ID_INVALID_CODE,
                "A support request must belong to a user.",
                nameof(userId)));
        }

        if (!Enum.IsDefined(topic))
        {
            errors.Add(Error.Validation(
                TOPIC_INVALID_CODE,
                "The support topic is invalid.",
                nameof(topic)));
        }

        var body = NormalizeBody(message);
        ValidateBody(body, errors, "message");

        var normalizedClientMessageId = NormalizeClientMessageId(clientMessageId);
        ValidateClientMessageId(normalizedClientMessageId, errors);

        var normalizedIdempotencyKey = NormalizeIdempotencyKey(idempotencyKey);
        AddIdempotencyKeyErrors(normalizedIdempotencyKey, errors);

        if (errors.Count != 0)
        {
            return new Failure(errors);
        }

        var request = new SupportRequest
        {
            UserId = userId,
            Topic = topic,
            Status = SupportRequestStatus.AwaitingSupport,
            LastMessageAt = now,
            ClosedAt = null,
            CustomerLastReadAt = now,
            OperatorLastReadAt = null,
            IdempotencyKey = normalizedIdempotencyKey,
            // CreatedAt/UpdatedAt — бизнес-метки создания обращения, а не системные часы
            // базовой сущности.
            CreatedAt = now,
            UpdatedAt = now
        };

        var firstMessage = SupportMessage.Create(
            request.Id,
            SupportMessageSender.Customer,
            userId,
            body,
            normalizedClientMessageId,
            now);

        request._messages.Add(firstMessage);

        return request;
    }

    /// <summary>
    /// Добавляет сообщение клиента: статус становится <see cref="SupportRequestStatus.AwaitingSupport"/>,
    /// <see cref="LastMessageAt"/> и <see cref="CustomerLastReadAt"/> — <paramref name="now"/>.
    /// </summary>
    /// <remarks>
    /// Повтор с тем же <paramref name="clientMessageId"/> возвращает уже созданное сообщение
    /// без изменений — даже в закрытом обращении: проверка идемпотентности идёт раньше
    /// проверки закрытости, иначе потерянный ответ после отправки и последующее закрытие давали
    /// бы ложный отказ. Новое сообщение в закрытое обращение по-прежнему
    /// <c>409 support.request.closed</c>. Обработчик дополнительно проверяет повтор до вызова
    /// метода, чтобы не отправить повторный пинг. Маркер прочтения операторов не меняется.
    /// </remarks>
    /// <param name="body">Текст сообщения.</param>
    /// <param name="clientMessageId">Ключ идемпотентности.</param>
    /// <param name="now">Момент отправки в UTC.</param>
    public Result<SupportMessage, Failure> AddCustomerMessage(
        string? body,
        string clientMessageId,
        DateTimeOffset now)
    {
        var normalizedClientMessageId = NormalizeClientMessageId(clientMessageId);
        var existing = FindMessage(normalizedClientMessageId);
        if (existing is not null)
        {
            return existing;
        }

        if (Status == SupportRequestStatus.Closed)
        {
            return ClosedFailure();
        }

        var errors = DomainErrors.Collect();
        var normalizedBody = NormalizeBody(body);
        ValidateBody(normalizedBody, errors, "body");
        ValidateClientMessageId(normalizedClientMessageId, errors);

        if (errors.Count != 0)
        {
            return new Failure(errors);
        }

        var message = SupportMessage.Create(
            Id,
            SupportMessageSender.Customer,
            UserId,
            normalizedBody,
            normalizedClientMessageId,
            now);

        _messages.Add(message);
        Status = SupportRequestStatus.AwaitingSupport;
        LastMessageAt = now;
        CustomerLastReadAt = now;
        UpdatedAt = now;

        return message;
    }

    /// <summary>
    /// Добавляет сообщение оператора: статус становится <see cref="SupportRequestStatus.AwaitingCustomer"/>,
    /// <see cref="LastMessageAt"/> и <see cref="OperatorLastReadAt"/> — <paramref name="now"/>.
    /// </summary>
    /// <remarks>
    /// Автор сообщения — текущий администратор. Повтор с тем же
    /// <paramref name="clientMessageId"/> возвращает существующее сообщение без изменений —
    /// даже в закрытом обращении; новое сообщение в закрытое обращение —
    /// <c>409 support.request.closed</c>. Маркер прочтения клиента не меняется.
    /// </remarks>
    /// <param name="operatorUserId">Администратор — автор сообщения.</param>
    /// <param name="body">Текст сообщения.</param>
    /// <param name="clientMessageId">Ключ идемпотентности.</param>
    /// <param name="now">Момент отправки в UTC.</param>
    public Result<SupportMessage, Failure> AddOperatorMessage(
        Guid operatorUserId,
        string? body,
        string clientMessageId,
        DateTimeOffset now)
    {
        var normalizedClientMessageId = NormalizeClientMessageId(clientMessageId);
        var existing = FindMessage(normalizedClientMessageId);
        if (existing is not null)
        {
            return existing;
        }

        if (Status == SupportRequestStatus.Closed)
        {
            return ClosedFailure();
        }

        var errors = DomainErrors.Collect();

        if (operatorUserId == Guid.Empty)
        {
            errors.Add(Error.Validation(
                USER_ID_INVALID_CODE,
                "An operator message must have an author.",
                nameof(operatorUserId)));
        }

        var normalizedBody = NormalizeBody(body);
        ValidateBody(normalizedBody, errors, "body");
        ValidateClientMessageId(normalizedClientMessageId, errors);

        if (errors.Count != 0)
        {
            return new Failure(errors);
        }

        var message = SupportMessage.Create(
            Id,
            SupportMessageSender.Operator,
            operatorUserId,
            normalizedBody,
            normalizedClientMessageId,
            now);

        _messages.Add(message);
        Status = SupportRequestStatus.AwaitingCustomer;
        LastMessageAt = now;
        OperatorLastReadAt = now;
        UpdatedAt = now;

        return message;
    }

    /// <summary>
    /// Отмечает обращение прочитанным клиентом. Статус не меняется; закрытое обращение тоже
    /// можно читать.
    /// </summary>
    /// <param name="now">Момент прочтения в UTC.</param>
    public UnitResult<Failure> MarkReadByCustomer(DateTimeOffset now)
    {
        CustomerLastReadAt = now;
        UpdatedAt = now;

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Отмечает обращение прочитанным оператором. Маркер общий для всех администраторов;
    /// статус не меняется, закрытое обращение тоже можно читать.
    /// </summary>
    /// <param name="now">Момент прочтения в UTC.</param>
    public UnitResult<Failure> MarkReadByOperator(DateTimeOffset now)
    {
        OperatorLastReadAt = now;
        UpdatedAt = now;

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Закрывает обращение. Повторное закрытие — <c>409 support.request.invalidStatus</c>.
    /// </summary>
    /// <param name="now">Момент закрытия в UTC.</param>
    public UnitResult<Failure> Close(DateTimeOffset now)
    {
        if (Status == SupportRequestStatus.Closed)
        {
            return InvalidStatus("The support request is already closed.");
        }

        Status = SupportRequestStatus.Closed;
        ClosedAt = now;
        UpdatedAt = now;

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Переоткрывает закрытое обращение. Статус — <see cref="SupportRequestStatus.AwaitingSupport"/>,
    /// если последнее сообщение клиента, иначе <see cref="SupportRequestStatus.AwaitingCustomer"/>.
    /// Повторное переоткрытие — <c>409 support.request.invalidStatus</c>.
    /// </summary>
    /// <param name="now">Момент переоткрытия в UTC.</param>
    public UnitResult<Failure> Reopen(DateTimeOffset now)
    {
        if (Status != SupportRequestStatus.Closed)
        {
            return InvalidStatus("Only a closed support request can be reopened.");
        }

        ClosedAt = null;
        Status = LastMessage()?.Sender == SupportMessageSender.Operator
            ? SupportRequestStatus.AwaitingCustomer
            : SupportRequestStatus.AwaitingSupport;
        UpdatedAt = now;

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Находит сообщение обращения по ключу идемпотентности; <c>null</c> — сообщения ещё нет.
    /// </summary>
    /// <param name="clientMessageId">Ключ идемпотентности.</param>
    public SupportMessage? FindMessage(string clientMessageId)
    {
        var normalized = NormalizeClientMessageId(clientMessageId);

        return _messages.FirstOrDefault(message =>
            string.Equals(message.ClientMessageId, normalized, StringComparison.Ordinal));
    }

    /// <summary>
    /// Последнее сообщение в порядке ленты <c>(created_at ASC, id ASC)</c>.
    /// </summary>
    public SupportMessage? LastMessage()
        => _messages
            .OrderBy(message => message.CreatedAt)
            .ThenBy(message => message.Id)
            .LastOrDefault();

    private static string NormalizeBody(string? body) => body?.Trim() ?? string.Empty;

    private static string NormalizeClientMessageId(string? clientMessageId)
        => clientMessageId?.Trim() ?? string.Empty;

    /// <summary>
    /// Приводит ключ идемпотентности обращения к каноническому виду: срезает пробелы по
    /// краям, пустой ключ превращает в <c>null</c>.
    /// </summary>
    /// <param name="idempotencyKey">Ключ из запроса или <c>null</c>.</param>
    public static string? NormalizeIdempotencyKey(string? idempotencyKey)
        => string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();

    /// <summary>
    /// Проверяет длину нормализованного ключа идемпотентности; возвращает <c>null</c>,
    /// если ключ корректен.
    /// </summary>
    /// <param name="idempotencyKey">Нормализованный ключ или <c>null</c>.</param>
    public static Error? ValidateIdempotencyKey(string? idempotencyKey)
    {
        if (idempotencyKey is { Length: > Constants.MAX_IDEMPOTENCY_KEY_LENGTH })
        {
            return Error.Validation(
                IDEMPOTENCY_KEY_INVALID_CODE,
                $"""
                 Idempotency key cannot be longer than
                 {Constants.MAX_IDEMPOTENCY_KEY_LENGTH} characters.
                 """,
                nameof(idempotencyKey));
        }

        return null;
    }

    private static void ValidateBody(string body, List<Error> errors, string invalidField)
    {
        if (body.Length == 0)
        {
            errors.Add(Error.Validation(
                MESSAGE_EMPTY_CODE,
                "A support message cannot be empty.",
                invalidField));
        }
        else if (body.Length > Constants.MAX_SUPPORT_MESSAGE_LENGTH)
        {
            errors.Add(Error.Validation(
                MESSAGE_TOO_LONG_CODE,
                $"A support message cannot be longer than {Constants.MAX_SUPPORT_MESSAGE_LENGTH} characters.",
                invalidField));
        }
    }

    private static void ValidateClientMessageId(string clientMessageId, List<Error> errors)
    {
        if (clientMessageId.Length == 0
            || clientMessageId.Length > Constants.MAX_SUPPORT_CLIENT_MESSAGE_ID_LENGTH)
        {
            errors.Add(Error.Validation(
                CLIENT_MESSAGE_ID_INVALID_CODE,
                $"clientMessageId must be 1..{Constants.MAX_SUPPORT_CLIENT_MESSAGE_ID_LENGTH} characters.",
                "clientMessageId"));
        }
    }

    private static void AddIdempotencyKeyErrors(string? idempotencyKey, List<Error> errors)
    {
        if (ValidateIdempotencyKey(idempotencyKey) is { } error)
        {
            errors.Add(error);
        }
    }

    private static Failure ClosedFailure()
        => new(Error.Conflict(
            REQUEST_CLOSED_CODE,
            "The support request is closed; reopen it before sending a message."));

    private static UnitResult<Failure> InvalidStatus(string message)
        => DomainErrors.Fail(Error.Conflict(INVALID_STATUS_CODE, message));
}
