using System.Collections.Concurrent;
using BarberSearch.Application.Notifications;
using BarberSearch.Contracts.Common;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Подменный Telegram с заранее заданными исходами: по умолчанию сообщение принято, а
/// конкретный вызов можно перевести в «чат недоступен» или временную ошибку.
/// </summary>
/// <remarks>
/// Нужен сценариям ретраев и отвязки: тест видит каждую попытку отправки (чат и текст) и
/// управляет ответом Bot API без сети. Успешный исход по умолчанию совпадает с
/// <see cref="CapturingTelegramSender"/>, поэтому подходит и обычным сценариям доставки.
/// </remarks>
public sealed class ScriptedTelegramSender : ITelegramSender
{
    private readonly ConcurrentQueue<UnitResult<Failure>> _script = new();
    private readonly ConcurrentQueue<CapturedTelegramMessage> _messages = new();

    /// <summary>
    /// Исход отправки, когда очередь сценария пуста; по умолчанию — успех.
    /// </summary>
    public UnitResult<Failure> DefaultResult { get; set; } = UnitResult.Success<Failure>();

    /// <summary>
    /// Все попытки отправки в порядке вызова, включая неуспешные: тест проверяет и то, что
    /// повторной попытки в мёртвый чат не было.
    /// </summary>
    public IReadOnlyList<CapturedTelegramMessage> Messages => _messages.ToArray();

    /// <summary>Ставит в очередь успешный ответ Bot API.</summary>
    public void EnqueueSuccess() => _script.Enqueue(UnitResult.Success<Failure>());

    /// <summary>Ставит в очередь <c>403</c> «чат недоступен».</summary>
    public void EnqueueChatUnavailable() => _script.Enqueue(ChatUnavailable());

    /// <summary>Ставит в очередь временную ошибку отправки (<c>5xx</c>/сеть).</summary>
    public void EnqueueTemporaryFailure() => _script.Enqueue(TemporaryFailure());

    /// <summary>
    /// Исход «чат недоступен»: Telegram ответил <c>403</c> — бот заблокирован.
    /// </summary>
    public static Failure ChatUnavailable()
        => new(Error.Failure(
            ApiErrorCodes.Notification.TelegramChatUnavailable,
            "Telegram rejected the chat: 403 Forbidden."));

    /// <summary>
    /// Исход «временная ошибка»: сеть или <c>5xx</c>, попытку нужно повторить.
    /// </summary>
    public static Failure TemporaryFailure()
        => new(Error.Failure(
            ApiErrorCodes.Notification.TelegramSendFailed,
            "Telegram send failed: 502 Bad Gateway."));

    /// <inheritdoc />
    public Task<UnitResult<Failure>> SendMessageAsync(
        long chatId,
        string text,
        CancellationToken cancellationToken = default)
    {
        _messages.Enqueue(new CapturedTelegramMessage(chatId, text));

        var result = _script.TryDequeue(out var scripted)
            ? scripted
            : DefaultResult;

        return Task.FromResult(result);
    }
}
