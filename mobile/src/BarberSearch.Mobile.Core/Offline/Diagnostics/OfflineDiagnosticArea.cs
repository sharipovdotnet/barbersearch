namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Область локальной диагностики офлайн-режима.
/// </summary>
/// <remarks>
/// Значения — часть разрешённого набора полей события. Они не содержат и не заменяют
/// пользовательские данные: по области и имени события приёмник понимает, что произошло,
/// без payload, идентификаторов и URL.
/// </remarks>
public enum OfflineDiagnosticArea
{
    /// <summary>Очередь исходящих операций.</summary>
    Outbox,

    /// <summary>Delta-синхронизация канонического слоя.</summary>
    Delta,

    /// <summary>Операции подтверждения/переноса записи.</summary>
    Booking,

    /// <summary>Кэш слотов создания и переноса.</summary>
    Slots,

    /// <summary>Файловый кэш публичных изображений.</summary>
    Media,

    /// <summary>Локальные зашифрованные базы, ключ, миграция и сброс.</summary>
    LocalData,

    /// <summary>Очистка локальных данных по сроку хранения.</summary>
    Maintenance,

    /// <summary>Фоновый прогон синхронизации.</summary>
    Background,
}
