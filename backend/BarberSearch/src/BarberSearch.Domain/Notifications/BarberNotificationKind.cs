namespace BarberSearch.Domain.Notifications;

/// <summary>
/// Вид напоминания барберу.
/// </summary>
/// <remarks>
/// Значения явные (AGENT.md §10.10), а в базе хранятся именами: по ним стоят частичные
/// уникальные индексы (<c>kind = 'Upcoming'</c> — напоминание о визите,
/// <c>kind = 'Digest'</c> — утренний дайджест), поэтому переименовывать значения нельзя
/// без миграции данных.
/// </remarks>
public enum BarberNotificationKind
{
    /// <summary>
    /// Напоминание о конкретном визите: создаётся за <c>LeadMinutes</c> до начала.
    /// </summary>
    Upcoming = 1,

    /// <summary>
    /// Утренний дайджест: одно сообщение в день на барбера со числом записей и первой записью.
    /// </summary>
    Digest = 2
}
