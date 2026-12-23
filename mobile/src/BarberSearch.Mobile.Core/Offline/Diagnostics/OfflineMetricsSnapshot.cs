namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Снимок локальных счётчиков офлайн-режима.
/// </summary>
/// <remarks>
/// Снимок содержит только агрегаты за время жизни процесса: количества исходов и длительности
/// последних операций. В нём нет пользователя, операций, записей, URL, имён и текстов.
/// </remarks>
/// <param name="OutboxEnqueues">Сколько операций поставлено в очередь.</param>
/// <param name="OutboxEnqueueErrors">Сколько постановок в очередь не удалось.</param>
/// <param name="OutboxSuccess">Сколько операций очереди отправлено успешно.</param>
/// <param name="OutboxErrors">Сколько операций очереди завершилось ошибкой или повтором.</param>
/// <param name="OutboxConflicts">Сколько операций очереди получило конфликт.</param>
/// <param name="BookingQueued">Сколько операций брони поставлено в очередь.</param>
/// <param name="BookingSent">Сколько операций брони отправлено успешно.</param>
/// <param name="BookingConflicts">Сколько операций брони получило конфликт.</param>
/// <param name="BookingConfirmed">Сколько операций брони подтверждено сервером.</param>
/// <param name="DeltaRuns">Сколько попыток чтения delta выполнено.</param>
/// <param name="DeltaErrors">Сколько попыток чтения delta завершилось ошибкой.</param>
/// <param name="MediaHits">Сколько обращений к медиа-кэшу обслужено с диска.</param>
/// <param name="MediaMisses">Сколько обращений к медиа-кэшу не обслужено с диска.</param>
/// <param name="MediaEvictions">Сколько файлов медиа-кэша вытеснено по лимитам.</param>
/// <param name="SlotsFresh">Сколько ответов кэша слотов было свежим.</param>
/// <param name="SlotsStale">Сколько ответов кэша слотов было устаревшим, но допустимым.</param>
/// <param name="SlotsUnavailable">Сколько раз слоты были недоступны.</param>
/// <param name="MigrationSuccess">Сколько подготовок/миграций локальных баз прошло успешно.</param>
/// <param name="MigrationErrors">Сколько подготовок/миграций локальных баз завершилось ошибкой.</param>
/// <param name="LocalDataResets">Сколько отложенных сбросов локальных данных применено.</param>
/// <param name="LocalDataResetErrors">Сколько сбросов локальных данных завершилось ошибкой.</param>
/// <param name="MaintenanceRuns">Сколько очисток локальных данных выполнено.</param>
/// <param name="MaintenanceErrors">Сколько очисток локальных данных завершилось ошибкой.</param>
/// <param name="MaintenanceRemoved">Сколько записей удалено очисткой.</param>
/// <param name="BackgroundRuns">Сколько фоновых прогонов завершено.</param>
/// <param name="BackgroundErrors">Сколько фоновых прогонов завершилось ошибкой или тайм-аутом.</param>
/// <param name="LastOutboxRunMs">Длительность последнего прогона очереди, если он был.</param>
/// <param name="LastDeltaRunMs">Длительность последнего чтения delta, если она известна.</param>
/// <param name="LastMediaMs">Длительность последней операции медиа-кэша, если она была.</param>
/// <param name="LastMigrationMs">Длительность последней подготовки/миграции, если она была.</param>
/// <param name="LastMaintenanceMs">Длительность последней очистки, если она была.</param>
public sealed record OfflineMetricsSnapshot(
    long OutboxEnqueues,
    long OutboxEnqueueErrors,
    long OutboxSuccess,
    long OutboxErrors,
    long OutboxConflicts,
    long BookingQueued,
    long BookingSent,
    long BookingConflicts,
    long BookingConfirmed,
    long DeltaRuns,
    long DeltaErrors,
    long MediaHits,
    long MediaMisses,
    long MediaEvictions,
    long SlotsFresh,
    long SlotsStale,
    long SlotsUnavailable,
    long MigrationSuccess,
    long MigrationErrors,
    long LocalDataResets,
    long LocalDataResetErrors,
    long MaintenanceRuns,
    long MaintenanceErrors,
    long MaintenanceRemoved,
    long BackgroundRuns,
    long BackgroundErrors,
    long? LastOutboxRunMs,
    long? LastDeltaRunMs,
    long? LastMediaMs,
    long? LastMigrationMs,
    long? LastMaintenanceMs);
