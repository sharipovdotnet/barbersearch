using BarberSearch.Domain.Push;
using CSharpFunctionalExtensions;
using Shared;

// Псевдоним, а не using на пространство имён: это пространство само называется
// BarberRequest, и без псевдонима имя типа разрешалось бы в него, а не в доменную заявку.
using BarberRequestEntity = BarberSearch.Domain.BarberRequests.BarberRequest;
using BarberRequestStatus = BarberSearch.Domain.BarberRequests.BarberRequestStatus;

namespace BarberSearch.Application.Push.BarberRequest;

/// <summary>
/// Постановка в очередь push-уведомления заявителю об одобрении или отклонении заявки.
/// </summary>
/// <remarks>
/// <para>
/// Отдельный уведомитель, а не общий <c>BookingPushEnqueuer</c>: у заявки нет ни брони, ни
/// времени визита, ни снимка каталога, поэтому общий путь с его гейтом получателя и
/// <c>PushNotification.Create</c> здесь неприменим. Зато предмет и получатель уже есть в
/// заявке, поэтому уведомитель не делает ни одного лишнего чтения: только
/// <c>INSERT … ON CONFLICT DO NOTHING</c>.
/// </para>
/// <para>
/// Вид выбирается по статусу, а не по тому, какой обработчик вызвал метод: заявка в статусе
/// <c>Approved</c> и <c>Rejected</c> уже не меняется, поэтому повторный вызов даёт тот же
/// вид, а уникальный индекс <c>(barber_request_id, kind)</c> превращает его в дубль.
/// Выключенный канал строк не создаёт.
/// </para>
/// </remarks>
public sealed class BarberRequestPushNotifier : IBarberRequestPushNotifier
{
    private readonly IPushNotificationRepository _notifications;
    private readonly PushOptions _options;

    public BarberRequestPushNotifier(
        IPushNotificationRepository notifications,
        PushOptions options)
    {
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(options);

        _notifications = notifications;
        _options = options;
    }

    /// <inheritdoc />
    public async Task<UnitResult<Failure>> NotifyDecisionAsync(
        BarberRequestEntity request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Выключенный канал не создаёт строк: включение — решение эксплуатации (AGENT.md §20.5).
        if (!_options.Enabled)
        {
            return UnitResult.Success<Failure>();
        }

        var notification = PushNotification.CreateForBarberRequest(
            KindOf(request.Status),
            request.UserId,
            request.Id);
        if (notification.IsFailure)
        {
            return notification.Error;
        }

        var added = await _notifications.TryAddAsync(notification.Value, cancellationToken);

        return added.IsFailure ? added.Error : UnitResult.Success<Failure>();
    }

    /// <summary>
    /// Отображает решение по заявке в вид уведомления.
    /// </summary>
    /// <remarks>
    /// <c>Pending</c> и любое будущее значение — ошибка программы: уведомитель вызывается
    /// только после сохранённого решения. Молчаливый no-op скрыл бы вызов не в том месте.
    /// </remarks>
    private static PushNotificationKind KindOf(BarberRequestStatus status)
        => status switch
        {
            BarberRequestStatus.Approved => PushNotificationKind.BarberRequestApproved,
            BarberRequestStatus.Rejected => PushNotificationKind.BarberRequestRejected,
            _ => throw new ArgumentOutOfRangeException(
                nameof(status),
                status,
                "Only an approved or rejected barber request has a decision push notification.")
        };
}
