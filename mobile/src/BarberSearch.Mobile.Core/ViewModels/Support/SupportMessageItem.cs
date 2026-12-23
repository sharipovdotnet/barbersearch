using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Support;

/// <summary>
/// Сообщение поддержки для ленты: текст, подпись автора, время и сторона пузыря.
/// </summary>
/// <remarks>
/// <para>
/// Значения автора и времени форматируются <see cref="SupportText"/> в поясе, переданном
/// экраном (обычно <see cref="TimeZoneInfo.Local"/>): у обращения нет салона, поэтому
/// показывается время устройства. <see cref="IsCustomer"/> даёт разметке сторону пузыря без
/// конвертера.
/// </para>
/// <para>
/// Временное сообщение ещё не подтверждено сервером: оно показывает статус операции очереди,
/// а при окончательном отказе — причину и команды «Повторить»/«Удалить». Ключ операции —
/// <see cref="PendingOperationId"/>, по нему строка отличается от серверного сообщения.
/// </para>
/// </remarks>
public sealed partial class SupportMessageItem : ObservableObject
{
    private readonly IOutbox? _outbox;

    /// <summary>
    /// Создаёт строку ленты из сообщения API.
    /// </summary>
    /// <param name="message">Сообщение из ответа сервера.</param>
    /// <param name="timeZone">Пояс показа; <c>null</c> — UTC.</param>
    public SupportMessageItem(SupportMessageResponse message, TimeZoneInfo? timeZone = null)
    {
        ArgumentNullException.ThrowIfNull(message);

        Id = message.Id;
        Sender = message.Sender;
        Body = message.Body;
        CreatedAt = message.CreatedAt;
        IsCustomer = message.Sender == SupportMessageSender.Customer;
        AuthorLabel = SupportText.Sender(message.Sender);
        TimeText = SupportText.MessageTime(message.CreatedAt, timeZone);
    }

    /// <summary>
    /// Создаёт временную строку для операции очереди, ещё не подтверждённой сервером.
    /// </summary>
    /// <remarks>
    /// Идентификатор строки совпадает с идентификатором операции: пока сообщение не пришло с
    /// сервера, другого идентификатора у него нет. После подтверждения строка заменяется
    /// серверной при перечитывании ленты.
    /// </remarks>
    /// <param name="operation">Операция отправки сообщения или создания обращения.</param>
    /// <param name="body">Текст сообщения.</param>
    /// <param name="outbox">
    /// Очередь для команд «Повторить»/«Удалить»; <c>null</c> — строку только показывают.
    /// </param>
    private SupportMessageItem(OutboxOperation operation, string body, IOutbox? outbox)
    {
        ArgumentNullException.ThrowIfNull(operation);

        _outbox = outbox;
        Id = operation.Id;
        Sender = SupportMessageSender.Customer;
        Body = body;
        CreatedAt = operation.CreatedAt;
        IsCustomer = true;
        AuthorLabel = SupportText.Sender(Sender);
        TimeText = SupportText.MessageTime(CreatedAt, TimeZoneInfo.Local);
        PendingOperation = operation;
    }

    /// <summary>
    /// Создаёт временную строку ленты по операции очереди.
    /// </summary>
    /// <param name="operation">Операция отправки сообщения или создания обращения.</param>
    /// <param name="body">Текст сообщения.</param>
    /// <param name="outbox">Очередь для ручных действий над отказавшей операцией.</param>
    /// <returns>Строка ленты с неподтверждённым состоянием.</returns>
    internal static SupportMessageItem CreatePending(
        OutboxOperation operation,
        string body,
        IOutbox? outbox) =>
        new(operation, body, outbox);

    /// <summary>
    /// Неподтверждённая операция этой строки; <c>null</c> — сообщение сервера.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PendingOperationId))]
    [NotifyPropertyChangedFor(nameof(HasPendingOperation))]
    [NotifyPropertyChangedFor(nameof(PendingStatusText))]
    [NotifyPropertyChangedFor(nameof(HasPendingFailure))]
    [NotifyPropertyChangedFor(nameof(PendingFailureText))]
    [NotifyPropertyChangedFor(nameof(ShowPendingActions))]
    [NotifyCanExecuteChangedFor(nameof(RetryPendingCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeletePendingCommand))]
    private OutboxOperation? _pendingOperation;

    /// <summary>
    /// Идентификатор сообщения: по нему дедуплицируется лента.
    /// </summary>
    public Guid Id { get; }

    /// <summary>
    /// Текст сообщения как пришёл с сервера.
    /// </summary>
    public string Body { get; }

    /// <summary>
    /// Подпись автора: «Вы» или «Поддержка».
    /// </summary>
    public string AuthorLabel { get; }

    /// <summary>
    /// Время сообщения в формате «10:05».
    /// </summary>
    public string TimeText { get; }

    /// <summary>
    /// Автор — клиент: пузырь справа, иначе слева.
    /// </summary>
    public bool IsCustomer { get; }

    /// <summary>
    /// Идентификатор ожидающей операции; <c>null</c> у серверного сообщения.
    /// </summary>
    public Guid? PendingOperationId => PendingOperation?.Id;

    /// <summary>
    /// Показывать ли пометку неподтверждённого состояния.
    /// </summary>
    public bool HasPendingOperation => PendingOperation is not null;

    /// <summary>
    /// «Ожидает отправки», «Отправляется…» или «Не отправлено».
    /// </summary>
    public string PendingStatusText =>
        PendingOperation is { } operation ? OutboxText.Status(operation.Status) : string.Empty;

    /// <summary>
    /// Сервер окончательно отказал в отправке.
    /// </summary>
    public bool HasPendingFailure =>
        PendingOperation is { Status: OutboxOperationStatus.Failed };

    /// <summary>
    /// Причина отказа для человека; пусто, пока отказ не окончательный.
    /// </summary>
    public string PendingFailureText => PendingOperation is
        { Status: OutboxOperationStatus.Failed } operation
        ? OutboxText.DescribeFailure(operation)
        : string.Empty;

    /// <summary>
    /// Показывать «Повторить» и «Удалить»: только у окончательного отказа.
    /// </summary>
    public bool ShowPendingActions => HasPendingFailure;

    /// <summary>
    /// Автор из ответа API: нужен ViewModel для сверки сообщений без учёта подписей.
    /// </summary>
    internal SupportMessageSender Sender { get; }

    /// <summary>
    /// Момент сообщения из ответа API: участвует в сверке ленты.
    /// </summary>
    internal DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// Просит очередь повторить отправку сообщения.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRetryPending))]
    private async Task RetryPendingAsync()
    {
        if (_outbox is null || PendingOperation is not { } operation)
        {
            return;
        }

        await _outbox.RetryAsync(operation.Id);
    }

    /// <summary>
    /// Убирает неотправленное сообщение из очереди.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDeletePending))]
    private async Task DeletePendingAsync()
    {
        if (_outbox is null || PendingOperation is not { } operation)
        {
            return;
        }

        await _outbox.DeleteAsync(operation.Id);
    }

    /// <summary>
    /// «Повторить» доступно только у окончательного отказа.
    /// </summary>
    private bool CanRetryPending() => ShowPendingActions;

    /// <summary>
    /// «Удалить» доступно только у окончательного отказа.
    /// </summary>
    private bool CanDeletePending() => ShowPendingActions;

    /// <summary>
    /// Накладывает состояние операции очереди на строку.
    /// </summary>
    /// <param name="operation">Актуальный снимок операции.</param>
    internal void ApplyPending(OutboxOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        PendingOperation = operation;
    }

    /// <summary>
    /// Снимает пометку неподтверждённого состояния.
    /// </summary>
    internal void ClearPending() => PendingOperation = null;

    /// <summary>
    /// Совпадает ли строка с сообщением API поля в поля.
    /// </summary>
    /// <param name="message">Сообщение из нового ответа сервера.</param>
    /// <returns><c>true</c>, если строка не изменилась.</returns>
    internal bool Matches(SupportMessageResponse message) =>
        Id == message.Id
        && Sender == message.Sender
        && CreatedAt == message.CreatedAt
        && string.Equals(Body, message.Body, StringComparison.Ordinal);

    /// <summary>
    /// Совпадает ли временная строка с другой временной строкой поля в поля.
    /// </summary>
    /// <param name="other">Строка, собранная из того же снимка очереди.</param>
    /// <returns><c>true</c>, если строка не изменилась.</returns>
    internal bool MatchesPending(SupportMessageItem other) =>
        HasPendingOperation
        && other.HasPendingOperation
        && PendingOperationId == other.PendingOperationId
        && CreatedAt == other.CreatedAt
        && string.Equals(Body, other.Body, StringComparison.Ordinal)
        && string.Equals(PendingStatusText, other.PendingStatusText, StringComparison.Ordinal)
        && HasPendingFailure == other.HasPendingFailure
        && string.Equals(PendingFailureText, other.PendingFailureText, StringComparison.Ordinal);
}
