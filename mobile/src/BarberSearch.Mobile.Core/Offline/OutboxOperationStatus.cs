namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Состояние строки outbox.
/// </summary>
/// <remarks>
/// <c>Done</c> нет намеренно: успешная операция удаляется, а не остаётся строкой. Значения
/// пишутся в базу именами перечисления.
/// </remarks>
public enum OutboxOperationStatus
{
    /// <summary>Ждёт отправки (в том числе с паузой <c>NextAttemptAt</c>).</summary>
    Pending = 0,

    /// <summary>Захвачена движком на время HTTP-запроса.</summary>
    InFlight = 1,

    /// <summary>Окончательный отказ; повтор только вручную.</summary>
    Failed = 2,

    /// <summary>
    /// Сервер изменил сущность сильнее, чем можно повторить автоматически; нужно решение
    /// человека. Такая строка не отправляется, блокирует сущность и хранит снимок конфликта.
    /// </summary>
    Conflict = 3,
}
