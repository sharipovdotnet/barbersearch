namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Итог одного прогона delta-синхронизации: только счётчики и признаки, без payload.
/// </summary>
/// <remarks>
/// Нужен раннеру и тестам, чтобы решить, повторять ли работу: повторяемые ошибки остаются
/// в <see cref="FailedResources"/> и учитываются собственным backoff'ом движка. Payload,
/// идентификаторы сущностей и пользовательские данные сюда не попадают.
/// </remarks>
/// <param name="Offline">Сеть по подсказке платформы отсутствует, HTTP не выполнялся.</param>
/// <param name="PausedForSession">
/// Прогон остановлен из-за отсутствия сессии, её завершения или смены владельца.
/// </param>
/// <param name="CompletedResources">Сколько ресурсов обработано полностью в этом прогоне.</param>
/// <param name="FailedResources">
/// Сколько ресурсов не завершено: ошибка, пауза backoff'а или остановка прогона.
/// </param>
/// <param name="AppliedChanges">Сколько изменений записано в канонический слой.</param>
/// <param name="ResetCount">
/// Сколько раз синхронизация перезапускалась полной из-за сброса/невалидного курсора.
/// </param>
/// <param name="DeltaUnavailable">
/// Сервер без delta-маршрута (<c>404</c>): синхронизация приостановлена до следующей сессии
/// или версии приложения, данные не очищены.
/// </param>
public sealed record DeltaSyncResult(
    bool Offline,
    bool PausedForSession,
    int CompletedResources,
    int FailedResources,
    int AppliedChanges,
    int ResetCount,
    bool DeltaUnavailable = false);
