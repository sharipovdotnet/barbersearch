using BarberSearch.Domain.Common;
using CSharpFunctionalExtensions;
using Shared;
using Entity = BarberSearch.Domain.Common.Entity;

namespace BarberSearch.Domain.TelegramNotifications;

/// <summary>
/// Telegram-уведомление — строка отложенной доставки (outbox), а не инбокс.
/// </summary>
/// <remarks>
/// <para>
/// Строка живёт до доставки и удаляется ретенцией (<c>TelegramNotifications:RetentionDays</c>).
/// Снаружи доступны только переходы доставки, вложенных сущностей нет. Уведомление адресуется
/// клиенту или владельцу профиля мастера; у него всегда есть бронь и время её начала, поэтому
/// отдельных фабрик для заявок на мастера здесь нет.
/// </para>
/// <para>
/// Снимок каталога (<see cref="SalonName"/>, <see cref="BarberName"/>, <see cref="ServiceName"/>,
/// <see cref="SalonTimeZoneId"/>) и <see cref="StartAt"/> не пересчитываются. Имени клиента
/// в строке нет вовсе: в отличие от push мастерские события Telegram его не переносят, а
/// клиентские не хранят (152-ФЗ). Телефона, заметки и причины отмены здесь тоже неоткуда взять.
/// </para>
/// <para>
/// «Сейчас» домен не читает: момент следующей попытки и предел попыток приходят аргументами
/// от Application (AGENT.md §7.6). Уникальный индекс по тройке
/// <c>(booking_id, kind, start_at)</c> держит правило «одно уведомление каждого вида на визит
/// и его время» на уровне БД.
/// </para>
/// </remarks>
public sealed class TelegramNotification : Entity
{
    /// <summary>
    /// Публичный код ошибки «набор полей не соответствует уведомлению»; <c>400</c>.
    /// </summary>
    private const string CREATE_INVALID_CODE = "telegramNotification.create.invalid";

    /// <summary>
    /// Публичный код ошибки «снимок услуги длиннее предела»; <c>400</c>.
    /// </summary>
    private const string SERVICE_NAME_CODE = "telegramNotification.create.serviceName";

    /// <summary>
    /// Публичный код ошибки «снимок салона длиннее предела»; <c>400</c>.
    /// </summary>
    private const string SALON_NAME_CODE = "telegramNotification.create.salonName";

    /// <summary>
    /// Публичный код ошибки «снимок имени мастера длиннее предела»; <c>400</c>.
    /// </summary>
    private const string BARBER_NAME_CODE = "telegramNotification.create.barberName";

    /// <summary>
    /// Публичный код ошибки «снимок пояса салона длиннее предела»; <c>400</c>.
    /// </summary>
    private const string TIME_ZONE_CODE = "telegramNotification.create.salonTimeZoneId";

    /// <summary>
    /// Вид уведомления: клиенту или мастеру.
    /// </summary>
    public TelegramNotificationKind Kind { get; private set; }

    /// <summary>
    /// Получатель: клиент брони или владелец профиля мастера.
    /// </summary>
    public Guid UserId { get; private set; }

    /// <summary>
    /// Бронь, к которой относится уведомление. Вместе с <see cref="Kind"/> и
    /// <see cref="StartAt"/> уникальна.
    /// </summary>
    public Guid BookingId { get; private set; }

    /// <summary>
    /// Начало визита в UTC — снимок на момент создания строки. Для события переноса это новое
    /// время: ключ уникальности отличает его от уведомления о прежнем времени.
    /// </summary>
    public DateTimeOffset StartAt { get; private set; }

    /// <summary>
    /// Снимок названия салона; <c>null</c> — салон на момент создания был недоступен.
    /// </summary>
    public string? SalonName { get; private set; }

    /// <summary>
    /// Снимок имени мастера; <c>null</c> — имя на момент создания было недоступно.
    /// </summary>
    public string? BarberName { get; private set; }

    /// <summary>
    /// Снимок названия услуги; <c>null</c> — услуга на момент создания была недоступна.
    /// </summary>
    public string? ServiceName { get; private set; }

    /// <summary>
    /// Снимок пояса салона (IANA). Неизвестный пояс даёт UTC, а не отказ от отправки.
    /// </summary>
    public string? SalonTimeZoneId { get; private set; }

    /// <summary>
    /// Состояние доставки. Новое уведомление всегда <see cref="TelegramNotificationDelivery.Pending"/>.
    /// </summary>
    public TelegramNotificationDelivery Delivery { get; private set; }

    /// <summary>
    /// Число неудачных попыток доставки, <c>0..Constants.MAX_NOTIFICATION_DELIVERY_ATTEMPTS</c>.
    /// Растёт только в <see cref="MarkFailed"/>.
    /// </summary>
    public int DeliveryAttempts { get; private set; }

    /// <summary>
    /// Момент следующей попытки после ошибки; <c>null</c> — повторов больше нет или их ещё не было.
    /// </summary>
    public DateTimeOffset? NextAttemptAt { get; private set; }

    /// <summary>
    /// Код последней ошибки доставки — техническая диагностика без текста сообщения и ПДн.
    /// </summary>
    public string? LastError { get; private set; }

    private TelegramNotification()
    {
    }

    /// <summary>
    /// Создаёт уведомление заданного вида.
    /// </summary>
    /// <remarks>
    /// Обязательны вид, получатель, бронь и время начала. Неизвестный вид отклоняется: он
    /// не войдёт ни в check-ограничение, ни в правило перепроверки. Имени клиента в фабрике
    /// нет вовсе — по политике канала.
    /// </remarks>
    /// <param name="kind">Вид уведомления.</param>
    /// <param name="userId">Получатель.</param>
    /// <param name="bookingId">Бронь, к которой относится уведомление.</param>
    /// <param name="startAt">Начало визита в UTC.</param>
    /// <param name="salonName">Снимок названия салона.</param>
    /// <param name="barberName">Снимок имени мастера.</param>
    /// <param name="serviceName">Снимок названия услуги.</param>
    /// <param name="salonTimeZoneId">Снимок пояса салона (IANA).</param>
    public static Result<TelegramNotification, Failure> Create(
        TelegramNotificationKind kind,
        Guid userId,
        Guid bookingId,
        DateTimeOffset startAt,
        string? salonName,
        string? barberName,
        string? serviceName,
        string? salonTimeZoneId)
    {
        var errors = DomainErrors.Collect();

        if (!Enum.IsDefined(kind))
        {
            errors.Add(Error.Validation(
                CREATE_INVALID_CODE,
                "Telegram notification kind is not defined.",
                nameof(kind)));
        }

        if (userId == Guid.Empty)
        {
            errors.Add(Error.Validation(
                CREATE_INVALID_CODE,
                "Telegram notification recipient cannot be empty.",
                nameof(userId)));
        }

        if (bookingId == Guid.Empty)
        {
            errors.Add(Error.Validation(
                CREATE_INVALID_CODE,
                "A Telegram notification requires a booking.",
                nameof(bookingId)));
        }

        if (startAt == default)
        {
            errors.Add(Error.Validation(
                CREATE_INVALID_CODE,
                "A Telegram notification requires the visit start time.",
                nameof(startAt)));
        }

        AddSnapshotErrors(errors, salonName, barberName, serviceName, salonTimeZoneId);

        if (errors.Count != 0)
        {
            return new Failure(errors);
        }

        return new TelegramNotification
        {
            Kind = kind,
            UserId = userId,
            BookingId = bookingId,
            StartAt = startAt,
            SalonName = NormalizeSnapshot(salonName),
            BarberName = NormalizeSnapshot(barberName),
            ServiceName = NormalizeSnapshot(serviceName),
            SalonTimeZoneId = NormalizeSnapshot(salonTimeZoneId),
            Delivery = TelegramNotificationDelivery.Pending
        };
    }

    /// <summary>
    /// Отмечает доставку успешной. Допустимо только из
    /// <see cref="TelegramNotificationDelivery.Pending"/>: терминальные состояния не переоткрываются.
    /// </summary>
    public UnitResult<Failure> MarkSent()
    {
        if (Delivery != TelegramNotificationDelivery.Pending)
        {
            return InvalidTransition(
                "telegramNotification.markSent.invalidStatus",
                TelegramNotificationDelivery.Sent);
        }

        Delivery = TelegramNotificationDelivery.Sent;
        NextAttemptAt = null;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Отмечает, что доставка не нужна или невозможна. Состояние терминальное.
    /// </summary>
    /// <param name="reason">Причина пропуска без ПДн; пустая строка сохраняется как <c>null</c>.</param>
    public UnitResult<Failure> MarkSkipped(string? reason)
    {
        if (Delivery != TelegramNotificationDelivery.Pending)
        {
            return InvalidTransition(
                "telegramNotification.markSkipped.invalidStatus",
                TelegramNotificationDelivery.Skipped);
        }

        Delivery = TelegramNotificationDelivery.Skipped;
        LastError = NormalizeError(reason);
        NextAttemptAt = null;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Записывает неудачную попытку доставки и увеличивает счётчик попыток.
    /// </summary>
    /// <param name="error">Код ошибки без ПДн; обрезается до предела колонки.</param>
    /// <param name="nextAttemptAt">Момент следующей попытки; игнорируется на последней попытке.</param>
    /// <param name="maxAttempts">
    /// Бюджет попыток из <c>TelegramNotifications:MaxAttempts</c>, ограниченный доменным пределом.
    /// </param>
    public UnitResult<Failure> MarkFailed(
        string? error,
        DateTimeOffset? nextAttemptAt = null,
        int maxAttempts = Constants.MAX_NOTIFICATION_DELIVERY_ATTEMPTS)
    {
        if (Delivery != TelegramNotificationDelivery.Pending)
        {
            return InvalidTransition(
                "telegramNotification.markFailed.invalidStatus",
                TelegramNotificationDelivery.Failed);
        }

        var effectiveMaxAttempts = Math.Clamp(
            maxAttempts,
            1,
            Constants.MAX_NOTIFICATION_DELIVERY_ATTEMPTS);

        DeliveryAttempts++;
        LastError = NormalizeError(error);

        if (DeliveryAttempts >= effectiveMaxAttempts)
        {
            Delivery = TelegramNotificationDelivery.Failed;
            NextAttemptAt = null;
        }
        else
        {
            NextAttemptAt = nextAttemptAt;
        }

        MarkUpdated();

        return DomainErrors.Ok();
    }

    private static void AddSnapshotErrors(
        List<Error> errors,
        string? salonName,
        string? barberName,
        string? serviceName,
        string? salonTimeZoneId)
    {
        if (NormalizeSnapshot(serviceName) is { Length: > Constants.MAX_NOTIFICATION_SERVICE_NAME_LENGTH })
        {
            errors.Add(Error.Validation(
                SERVICE_NAME_CODE,
                $"""
                 The service name snapshot cannot be longer than
                 {Constants.MAX_NOTIFICATION_SERVICE_NAME_LENGTH} characters.
                 """,
                nameof(serviceName)));
        }

        if (NormalizeSnapshot(salonName) is { Length: > Constants.MAX_NOTIFICATION_SALON_NAME_LENGTH })
        {
            errors.Add(Error.Validation(
                SALON_NAME_CODE,
                $"""
                 The salon name snapshot cannot be longer than
                 {Constants.MAX_NOTIFICATION_SALON_NAME_LENGTH} characters.
                 """,
                nameof(salonName)));
        }

        if (NormalizeSnapshot(barberName) is { Length: > Constants.MAX_NOTIFICATION_BARBER_NAME_LENGTH })
        {
            errors.Add(Error.Validation(
                BARBER_NAME_CODE,
                $"""
                 The barber name snapshot cannot be longer than
                 {Constants.MAX_NOTIFICATION_BARBER_NAME_LENGTH} characters.
                 """,
                nameof(barberName)));
        }

        if (NormalizeSnapshot(salonTimeZoneId) is { Length: > Constants.MAX_NOTIFICATION_TIME_ZONE_ID_LENGTH })
        {
            errors.Add(Error.Validation(
                TIME_ZONE_CODE,
                $"""
                 The salon time zone snapshot cannot be longer than
                 {Constants.MAX_NOTIFICATION_TIME_ZONE_ID_LENGTH} characters.
                 """,
                nameof(salonTimeZoneId)));
        }
    }

    private static string? NormalizeSnapshot(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NormalizeError(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return null;
        }

        var trimmed = error.Trim();

        return trimmed.Length <= Constants.MAX_NOTIFICATION_LAST_ERROR_LENGTH
            ? trimmed
            : trimmed[..Constants.MAX_NOTIFICATION_LAST_ERROR_LENGTH];
    }

    private UnitResult<Failure> InvalidTransition(
        string code,
        TelegramNotificationDelivery target)
        => new Failure(Error.Conflict(
            code,
            $"Telegram notification in delivery state {Delivery} cannot be moved to {target}."));
}
