namespace BarberSearch.Contracts.Admin;

/// <summary>
/// Обращения в поддержку в админской сводке.
/// </summary>
/// <remarks>
/// <see cref="AwaitingCount"/> — ровно число обращений в статусе <c>AwaitingSupport</c>,
/// то есть очередь «Ждут ответа». Это не число <c>hasUnread</c>: открытое, но ещё не
/// отвеченное обращение входит в счётчик, а прочитанное и отвеченное — нет.
/// </remarks>
/// <param name="AwaitingCount">Сколько обращений ждёт ответа поддержки.</param>
public record AdminSummarySupportResponse(int AwaitingCount);
