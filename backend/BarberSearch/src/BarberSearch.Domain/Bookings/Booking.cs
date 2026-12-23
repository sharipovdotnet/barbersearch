using BarberSearch.Domain.Common;
using BarberSearch.Domain.Common.ValueObjects;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Domain.Bookings;

/// <summary>
/// Бронь — агрегатный корень. Хранит только идентификаторы барбера, салона и услуги:
/// все они — границы других агрегатов.
/// </summary>
public class Booking : AggregateRoot
{
    /// <summary>
    /// Публичный код ошибки «заметка барбера длиннее предела»; <c>400</c>.
    /// </summary>
    /// <remarks>
    /// Код живёт здесь, потому что правило принадлежит агрегату: домен не ссылается
    /// на <c>BarberSearch.Contracts</c>, где лежит реестр публичных кодов.
    /// </remarks>
    private const string BARBER_NOTE_TOO_LONG_CODE = "booking.barberNote.tooLong";

    /// <summary>
    /// Публичный код ошибки «причина отмены длиннее предела»; <c>400</c>.
    /// </summary>
    private const string CANCELLATION_REASON_TOO_LONG_CODE = "booking.cancel.reasonTooLong";

    /// <summary>
    /// Публичный код ошибки «ключ идемпотентности переноса длиннее предела»; <c>400</c>.
    /// </summary>
    private const string RESCHEDULE_IDEMPOTENCY_KEY_INVALID_CODE = "booking.reschedule.idempotencyKey";

    /// <summary>
    /// Публичный код ошибки «ключ идемпотентности отмены длиннее предела»; <c>400</c>.
    /// </summary>
    private const string CANCELLATION_IDEMPOTENCY_KEY_INVALID_CODE = "booking.cancel.idempotencyKey";

    /// <summary>
    /// Публичный код ошибки «заметка клиента длиннее
    /// <see cref="Constants.MAX_CUSTOMER_NOTE_LENGTH"/> символов»; <c>400</c>.
    /// </summary>
    private const string CUSTOMER_NOTE_TOO_LONG_CODE = "booking.customerNote.tooLong";

    /// <summary>
    /// Публичный код ошибки «бронь одновременно и для клиента, и для гостя»; <c>400</c>.
    /// </summary>
    private const string CUSTOMER_AMBIGUOUS_CODE = "booking.create.customerAmbiguous";

    /// <summary>
    /// Публичный код ошибки «имя гостя пустое или длиннее предела»; <c>400</c>.
    /// </summary>
    private const string GUEST_FIRST_NAME_CODE = "booking.create.guestFirstName";

    /// <summary>
    /// Публичный код ошибки «фамилия гостя длиннее предела»; <c>400</c>.
    /// </summary>
    private const string GUEST_LAST_NAME_CODE = "booking.create.guestLastName";

    /// <summary>
    /// Публичный код ошибки «телефон гостя пуст, длиннее предела или не является
    /// российским мобильным номером»; <c>400</c>.
    /// </summary>
    private const string GUEST_PHONE_CODE = "booking.create.guestPhone";

    /// <summary>
    /// Публичный код ошибки «цена визита отрицательная»; <c>400</c>.
    /// </summary>
    private const string PRICE_NEGATIVE_CODE = "booking.price.negative";

    /// <summary>
    /// Публичный код ошибки «цена визита выше предела <c>numeric(10,2)</c>»; <c>400</c>.
    /// </summary>
    private const string PRICE_TOO_LARGE_CODE = "booking.price.tooLarge";

    /// <summary>
    /// Публичный код ошибки «у цены больше двух знаков после запятой»; <c>400</c>.
    /// </summary>
    private const string PRICE_PRECISION_CODE = "booking.price.precision";

    /// <summary>
    /// Публичный код ошибки «у отменённой записи или у неявки цену менять нельзя»; <c>409</c>.
    /// </summary>
    private const string PRICE_STATUS_CODE = "booking.price.status";

    /// <summary>
    /// Клиент брони; <c>null</c> у записи гостя (walk-in), для которого аккаунт не создаётся.
    /// </summary>
    /// <remarks>
    /// Инвариант «клиент либо зарегистрированный пользователь, либо гость» проверяет
    /// <see cref="Create"/>: при заполненном <see cref="UserId"/> гостевые поля обязаны быть
    /// <c>null</c>, а при <c>null</c> — заполнены имя и телефон гостя. Данные зарегистрированного
    /// клиента остаются в таблице <c>users</c>; гостевые поля — снимок контакта на момент визита.
    /// </remarks>
    public Guid? UserId { get; private set; }

    /// <summary>
    /// Имя гостя; <c>null</c> у брони зарегистрированного клиента.
    /// </summary>
    public string? GuestFirstName { get; private set; }

    /// <summary>
    /// Фамилия гостя; <c>null</c>, если она не указана или бронь принадлежит клиенту.
    /// </summary>
    public string? GuestLastName { get; private set; }

    /// <summary>
    /// Телефон гостя — единственный способ связаться с ним до визита.
    /// </summary>
    public string? GuestPhone { get; private set; }

    public Guid BarberProfileId { get; private set; }
    public Guid BarberServiceId { get; private set; }

    /// <summary>
    /// Салон, в котором оказана услуга. Нужен, потому что расписание — принадлежность
    /// пары (барбер, салон).
    /// </summary>
    public Guid SalonId { get; private set; }

    public DateTimeOffset StartAt { get; private set; }
    public DateTimeOffset EndAt { get; private set; }

    public decimal Price { get; private set; }

    public BookingStatus Status { get; private set; }

    /// <summary>
    /// Ключ идемпотентности запроса на создание брони: мобильный клиент при обрыве сети
    /// повторяет запрос, и без ключа повтор создаст вторую бронь.
    /// </summary>
    public string IdempotencyKey { get; private set; } = null!;

    public string? CustomerNote { get; private set; }
    public string? BarberNote { get; private set; }

    /// <summary>
    /// Причина отмены, оставленная барбером. Клиент видит её в истории посещений;
    /// отмена самим клиентом причины не требует.
    /// </summary>
    public string? CancellationReason { get; private set; }

    /// <summary>
    /// Ключ идемпотентности отмены; <c>null</c> — отмена без ключа.
    /// </summary>
    /// <remarks>
    /// Привязан к конкретной брони: повтор отмены с тем же ключом после обрыва сети
    /// возвращает успех без повторных уведомлений, а отмена без ключа или с другим ключом
    /// уже отменённой брони по-прежнему <c>409 booking.cancel.invalidStatus</c>.
    /// </remarks>
    public string? CancellationIdempotencyKey { get; private set; }

    /// <summary>
    /// Ключ идемпотентности последнего успешного переноса; <c>null</c> — перенос без ключа.
    /// </summary>
    /// <remarks>
    /// Привязан к конкретной брони: повтор переноса с тем же ключом и тем же временем
    /// возвращает успех без записи и уведомлений даже для уже терминальной брони, а с другим
    /// временем — <c>409 booking.reschedule.idempotencyConflict</c>. Успешный перенос всегда
    /// перезаписывает ключ, в том числе очищает его для веба и старых клиентов; неуспешный и
    /// no-op ключ не меняют, иначе потерянный ответ нельзя было бы безопасно повторить.
    /// </remarks>
    public string? RescheduleIdempotencyKey { get; private set; }

    private Booking()
    {
    }

    /// <summary>
    /// Приводит ключ идемпотентности к каноническому виду: срезает пробелы по краям.
    /// </summary>
    /// <remarks>
    /// Канонический вид — часть контракта хранения: по нему строится уникальный индекс
    /// <c>ux_bookings_user_id_idempotency_key</c>, и в нём ключ сравнивается при повторном
    /// запросе. Обработчик нормализует ключ до чтения из репозитория, а <see cref="Create"/>
    /// — при создании агрегата, поэтому оба сравнения используют один и тот же вид (R-09).
    /// </remarks>
    public static string NormalizeIdempotencyKey(string? idempotencyKey)
        => idempotencyKey?.Trim() ?? string.Empty;

    /// <summary>
    /// Приводит ключ идемпотентности отмены к каноническому виду: срезает пробелы по краям,
    /// пустой ключ превращает в <c>null</c>.
    /// </summary>
    /// <param name="idempotencyKey">Ключ из запроса или <c>null</c>.</param>
    public static string? NormalizeCancellationIdempotencyKey(string? idempotencyKey)
        => string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();

    /// <summary>
    /// Приводит ключ идемпотентности переноса к каноническому виду: срезает пробелы по краям,
    /// пустой ключ превращает в <c>null</c>.
    /// </summary>
    /// <param name="idempotencyKey">Ключ из запроса или <c>null</c>.</param>
    public static string? NormalizeRescheduleIdempotencyKey(string? idempotencyKey)
        => string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();

    /// <summary>
    /// Проверяет ключ идемпотентности переноса; возвращает <c>null</c>, если он корректен.
    /// </summary>
    /// <remarks>
    /// Пустой ключ допустим и означает перенос без ключа. Ошибкой является только
    /// превышение <see cref="Constants.MAX_IDEMPOTENCY_KEY_LENGTH"/>. Проверка вынесена в
    /// отдельный метод, чтобы обработчик мог вернуть <c>400</c> до чтения и записи, а не
    /// получить ошибку инфраструктуры на колонке <c>varchar(128)</c>.
    /// </remarks>
    /// <param name="idempotencyKey">Нормализованный ключ или <c>null</c>.</param>
    public static Error? ValidateRescheduleIdempotencyKey(string? idempotencyKey)
    {
        if (idempotencyKey is { Length: > Constants.MAX_IDEMPOTENCY_KEY_LENGTH })
        {
            return Error.Validation(
                RESCHEDULE_IDEMPOTENCY_KEY_INVALID_CODE,
                $"""
                 Idempotency key cannot be longer than
                 {Constants.MAX_IDEMPOTENCY_KEY_LENGTH} characters.
                 """,
                nameof(idempotencyKey));
        }

        return null;
    }

    /// <summary>
    /// Проверяет ключ идемпотентности; возвращает <c>null</c>, если он корректен.
    /// </summary>
    /// <remarks>
    /// Проверка вынесена из <see cref="Create"/> в отдельный метод, чтобы обработчик мог
    /// применить её <b>до</b> запроса в репозиторий: иначе пустой ключ отвечал ошибкой
    /// инфраструктуры, а доменный код <c>booking.create.idempotencyKey</c> был недостижим (R-09).
    /// </remarks>
    public static Error? ValidateIdempotencyKey(string idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return Error.Validation(
                "booking.create.idempotencyKey",
                DomainMessages.IDEMPOTENCY_KEY_REQUIRED,
                nameof(idempotencyKey));
        }

        if (idempotencyKey.Length > Constants.MAX_IDEMPOTENCY_KEY_LENGTH)
        {
            return Error.Validation(
                "booking.create.idempotencyKey.tooLong",
                $"""
                 Idempotency key cannot be longer than
                 {Constants.MAX_IDEMPOTENCY_KEY_LENGTH} characters.
                 """,
                nameof(idempotencyKey));
        }

        return null;
    }

    /// <summary>
    /// Создаёт бронь либо для зарегистрированного клиента (<paramref name="userId"/> задан),
    /// либо для гостя (walk-in): тогда <paramref name="userId"/> = <c>null</c>, а имя и телефон
    /// гостя обязательны.
    /// </summary>
    /// <remarks>
    /// Гостевые поля — снимок контакта на момент визита, а не аккаунт: пользователь для гостя
    /// не создаётся. Оба вида одновременно недопустимы (<c>booking.create.customerAmbiguous</c>).
    /// Имена нормализуются (края срезаются, повторные пробелы схлопываются), пустая фамилия
    /// сохраняется как <c>null</c>; телефон срезается по краям и проверяется общим правилом
    /// российского мобильного номера. Ошибки собираются все сразу, как и в остальных фабриках
    /// домена.
    /// </remarks>
    /// <param name="userId">Клиент или <c>null</c> для гостя.</param>
    /// <param name="barberProfileId">Профиль барбера.</param>
    /// <param name="barberServiceId">Услуга барбера (<c>barber_services.id</c>).</param>
    /// <param name="salonId">Салон визита.</param>
    /// <param name="startAt">Начало визита.</param>
    /// <param name="endAt">Окончание визита.</param>
    /// <param name="price">Цена-снимок из <c>BarberService.Price</c>.</param>
    /// <param name="idempotencyKey">Ключ идемпотентности создания.</param>
    /// <param name="customerNote">Заметка клиента.</param>
    /// <param name="guestFirstName">Имя гостя; обязательно, если <paramref name="userId"/> = <c>null</c>.</param>
    /// <param name="guestLastName">Фамилия гостя; необязательна.</param>
    /// <param name="guestPhone">Телефон гостя; обязателен, если <paramref name="userId"/> = <c>null</c>.</param>
    public static Result<Booking, Failure> Create(
        Guid? userId,
        Guid barberProfileId,
        Guid barberServiceId,
        Guid salonId,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        decimal price,
        string idempotencyKey,
        string? customerNote = null,
        string? guestFirstName = null,
        string? guestLastName = null,
        string? guestPhone = null)
    {
        var errors = DomainErrors.Collect();

        var normalizedIdempotencyKey = NormalizeIdempotencyKey(idempotencyKey);
        var normalizedGuestFirstName = NormalizeGuestName(guestFirstName);
        var normalizedGuestLastName = NormalizeGuestName(guestLastName);
        var normalizedGuestPhone = NormalizeGuestPhone(guestPhone);

        if (endAt <= startAt)
        {
            errors.Add(Error.Validation(
                "booking.create.period",
                DomainMessages.END_TIME_NOT_AFTER_START,
                nameof(endAt)));
        }
        else if (endAt - startAt > TimeSpan.FromMinutes(Constants.MAX_BOOKING_DURATION_MINUTES))
        {
            errors.Add(Error.Validation(
                "booking.create.period.tooLong",
                $"Booking duration cannot exceed {Constants.MAX_BOOKING_DURATION_MINUTES} minutes.",
                nameof(endAt)));
        }

        if (price < 0)
        {
            errors.Add(Error.Validation(
                "booking.create.price",
                DomainMessages.PRICE_NEGATIVE,
                nameof(price)));
        }

        if (ValidateIdempotencyKey(normalizedIdempotencyKey) is { } idempotencyKeyError)
        {
            errors.Add(idempotencyKeyError);
        }

        if (customerNote is { Length: > Constants.MAX_CUSTOMER_NOTE_LENGTH })
        {
            errors.Add(Error.Validation(
                CUSTOMER_NOTE_TOO_LONG_CODE,
                $"Customer note cannot be longer than {Constants.MAX_CUSTOMER_NOTE_LENGTH} characters.",
                nameof(customerNote)));
        }

        AddCustomerErrors(
            errors,
            userId,
            guestFirstName,
            guestLastName,
            guestPhone,
            normalizedGuestFirstName,
            normalizedGuestLastName,
            normalizedGuestPhone);

        if (errors.Count != 0)
        {
            return new Failure(errors);
        }

        return new Booking
        {
            UserId = userId,
            GuestFirstName = userId is null ? normalizedGuestFirstName : null,
            GuestLastName = userId is null ? normalizedGuestLastName : null,
            GuestPhone = userId is null ? normalizedGuestPhone : null,
            BarberProfileId = barberProfileId,
            BarberServiceId = barberServiceId,
            SalonId = salonId,
            StartAt = startAt,
            EndAt = endAt,
            Price = price,
            IdempotencyKey = normalizedIdempotencyKey,
            CustomerNote = customerNote,
            Status = BookingStatus.Pending
        };
    }

    public UnitResult<Failure> Confirm()
    {
        if (Status != BookingStatus.Pending)
        {
            return InvalidStatus("booking.confirm.invalidStatus", BookingStatus.Confirmed);
        }

        Status = BookingStatus.Confirmed;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Перенос визита: меняет только начало и окончание, ничего больше не трогая.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Статус, услуга, салон, барбер и цена остаются прежними: перенос — не новая запись,
    /// а другое время той же. Длительность тоже не пересчитывается — она обещание клиенту,
    /// даже если прайс с тех пор переписали.
    /// </para>
    /// <para>
    /// Перенос доступен только <c>Pending</c> и <c>Confirmed</c>: завершённую, отменённую
    /// и неявившуюся запись не «оживляют» — для них есть свои операции. Проверки «сейчас»,
    /// горизонта и расписания живут в Application: домен не знает ни времени, ни репозиториев.
    /// Повторный перенос на то же время — успех без изменений (D15).
    /// </para>
    /// </remarks>
    /// <param name="startAt">Новое начало визита.</param>
    /// <param name="endAt">Новое окончание визита; обязано быть позже начала.</param>
    /// <param name="idempotencyKey">
    /// Ключ идемпотентности переноса; срезается по краям, пустой — <c>null</c>, не длиннее
    /// <see cref="Constants.MAX_IDEMPOTENCY_KEY_LENGTH"/> символов. Успешный перенос сохраняет
    /// его всегда, включая <c>null</c> для веба и старых клиентов; отказ и перенос на то же
    /// время ключ и <c>UpdatedAt</c> не меняют.
    /// </param>
    public UnitResult<Failure> Reschedule(
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        string? idempotencyKey = null)
    {
        if (Status is not (BookingStatus.Pending or BookingStatus.Confirmed))
        {
            return InvalidStatus("booking.reschedule.status", BookingStatus.Confirmed);
        }

        if (endAt <= startAt)
        {
            return DomainErrors.Fail(Error.Validation(
                "booking.overlap.period",
                DomainMessages.END_TIME_NOT_AFTER_START,
                nameof(endAt)));
        }

        var normalizedKey = NormalizeRescheduleIdempotencyKey(idempotencyKey);
        if (ValidateRescheduleIdempotencyKey(normalizedKey) is { } keyError)
        {
            return DomainErrors.Fail(keyError);
        }

        // Перенос на то же время — успех без записи (D15): ключ и UpdatedAt не меняются,
        // иначе повтор потерянного ответа выглядел бы как новое изменение брони (D6).
        if (startAt == StartAt && endAt == EndAt)
        {
            return DomainErrors.Ok();
        }

        StartAt = startAt;
        EndAt = endAt;
        RescheduleIdempotencyKey = normalizedKey;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Меняет цену визита: сумму, которую заплатит клиент.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Меняется только сумма. Услуга, салон, барбер, время и статус остаются прежними:
    /// смена услуги или салона визита, а также скидки, промокоды и «итоговая сумма» —
    /// отдельные срезы, а не свойство этой операции.
    /// </para>
    /// <para>
    /// Цену правят у предстоящего и у состоявшегося визита (<c>Pending</c>, <c>Confirmed</c>,
    /// <c>Completed</c>): отменённая запись и неявка не оплачиваются, поэтому там цена
    /// заморожена (<c>booking.price.status</c>). Границы взяты из <c>numeric(10,2)</c>:
    /// неотрицательная сумма не длиннее предела и не больше двух знаков после запятой.
    /// </para>
    /// <para>
    /// Повтор с той же суммой — успех без изменений: <c>MarkUpdated</c> не вызывается,
    /// поэтому <c>updated_at</c> не сдвигается и строка журнала не появляется (D6).
    /// </para>
    /// </remarks>
    /// <param name="price">Новая цена визита.</param>
    public UnitResult<Failure> ChangePrice(decimal price)
    {
        if (Status is BookingStatus.Cancelled or BookingStatus.NoShow)
        {
            return DomainErrors.Fail(Error.Conflict(
                PRICE_STATUS_CODE,
                $"The price of a booking in status {Status} cannot be changed."));
        }

        if (DomainErrors.NegativePrice(price, PRICE_NEGATIVE_CODE) is { } negative)
        {
            return DomainErrors.Fail(negative);
        }

        if (price > Constants.MAX_BOOKING_PRICE)
        {
            return DomainErrors.Fail(Error.Validation(
                PRICE_TOO_LARGE_CODE,
                $"Booking price cannot be greater than {Constants.MAX_BOOKING_PRICE}.",
                nameof(price)));
        }

        if (decimal.Round(price, Constants.BOOKING_PRICE_DECIMALS) != price)
        {
            return DomainErrors.Fail(Error.Validation(
                PRICE_PRECISION_CODE,
                $"""
                 Booking price cannot have more than
                 {Constants.BOOKING_PRICE_DECIMALS} decimal places.
                 """,
                nameof(price)));
        }

        if (price == Price)
        {
            return DomainErrors.Ok();
        }

        Price = price;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Отмена. Недоступна для уже завершённой и уже отменённой брони, кроме повтора с тем же
    /// ключом идемпотентности.
    /// </summary>
    /// <param name="cancellationReason">
    /// Причина отмены, если её указал барбер. Пробелы по краям срезаются, пустая строка
    /// сохраняется как <c>null</c>. Обязательность причины для барбера проверяет Application:
    /// отмена клиентом причины не требует.
    /// </param>
    /// <param name="idempotencyKey">
    /// Ключ идемпотентности отмены; срезается по краям, пустой — <c>null</c>, не длиннее
    /// <see cref="Constants.MAX_IDEMPOTENCY_KEY_LENGTH"/> символов. Повтор отмены уже отменённой
    /// брони с тем же ключом — успех без изменений и без <c>MarkUpdated</c>; без ключа или с
    /// другим ключом — прежний <c>409 booking.cancel.invalidStatus</c>.
    /// </param>
    public UnitResult<Failure> Cancel(
        string? cancellationReason = null,
        string? idempotencyKey = null)
    {
        var normalizedKey = NormalizeCancellationIdempotencyKey(idempotencyKey);

        if (Status == BookingStatus.Cancelled
            && normalizedKey is not null
            && string.Equals(CancellationIdempotencyKey, normalizedKey, StringComparison.Ordinal))
        {
            return DomainErrors.Ok();
        }

        if (Status is BookingStatus.Completed or BookingStatus.Cancelled)
        {
            return InvalidStatus("booking.cancel.invalidStatus", BookingStatus.Cancelled);
        }

        if (normalizedKey is { Length: > Constants.MAX_IDEMPOTENCY_KEY_LENGTH })
        {
            return DomainErrors.Fail(Error.Validation(
                CANCELLATION_IDEMPOTENCY_KEY_INVALID_CODE,
                $"""
                 Idempotency key cannot be longer than
                 {Constants.MAX_IDEMPOTENCY_KEY_LENGTH} characters.
                 """,
                nameof(idempotencyKey)));
        }

        var normalizedReason = string.IsNullOrWhiteSpace(cancellationReason)
            ? null
            : cancellationReason.Trim();

        if (normalizedReason is { Length: > Constants.MAX_CANCELLATION_REASON_LENGTH })
        {
            return DomainErrors.Fail(Error.Validation(
                CANCELLATION_REASON_TOO_LONG_CODE,
                $"Cancellation reason cannot be longer than {Constants.MAX_CANCELLATION_REASON_LENGTH} characters.",
                nameof(cancellationReason)));
        }

        CancellationReason = normalizedReason;
        CancellationIdempotencyKey = normalizedKey;
        Status = BookingStatus.Cancelled;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    public UnitResult<Failure> Complete()
    {
        if (Status != BookingStatus.Confirmed)
        {
            return InvalidStatus("booking.complete.invalidStatus", BookingStatus.Completed);
        }

        Status = BookingStatus.Completed;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Клиент не пришёл. Возможно только из подтверждённой брони; правило
    /// «не раньше <see cref="StartAt"/>» проверяется в Application.
    /// </summary>
    public UnitResult<Failure> MarkNoShow()
    {
        if (Status != BookingStatus.Confirmed)
        {
            return InvalidStatus("booking.markNoShow.invalidStatus", BookingStatus.NoShow);
        }

        Status = BookingStatus.NoShow;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Записывает заметку барбера.
    /// </summary>
    /// <remarks>
    /// Заметка нормализуется: пробелы по краям срезаются, пустая строка означает «заметки нет»
    /// и сохраняется как <c>null</c>, чтобы клиент не различал пустую и отсутствующую заметку.
    /// Предел длины проверяется здесь, а не только на входе API: правило принадлежит агрегату.
    /// </remarks>
    /// <param name="note">Текст заметки или <c>null</c>, чтобы очистить её.</param>
    public UnitResult<Failure> AddBarberNote(string? note)
    {
        var normalizedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();

        if (normalizedNote is { Length: > Constants.MAX_BARBER_NOTE_LENGTH })
        {
            return DomainErrors.Fail(Error.Validation(
                BARBER_NOTE_TOO_LONG_CODE,
                $"Barber note cannot be longer than {Constants.MAX_BARBER_NOTE_LENGTH} characters.",
                nameof(note)));
        }

        BarberNote = normalizedNote;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Проверяет инвариант «зарегистрированный клиент или гость» и добавляет найденные ошибки.
    /// </summary>
    /// <remarks>
    /// Наличие гостевых полей определяется по исходным значениям, а не по нормализованным:
    /// строка из одних пробелов — это всё ещё попытка передать гостя, и вместе с
    /// <paramref name="userId"/> она даёт <c>booking.create.customerAmbiguous</c>. У гостя
    /// обязательны имя и телефон; пустая фамилия допустима и хранится как <c>null</c>.
    /// </remarks>
    private static void AddCustomerErrors(
        List<Error> errors,
        Guid? userId,
        string? guestFirstName,
        string? guestLastName,
        string? guestPhone,
        string? normalizedGuestFirstName,
        string? normalizedGuestLastName,
        string? normalizedGuestPhone)
    {
        var hasGuestInput = guestFirstName is not null
            || guestLastName is not null
            || guestPhone is not null;

        if (userId is not null)
        {
            if (hasGuestInput)
            {
                errors.Add(Error.Validation(
                    CUSTOMER_AMBIGUOUS_CODE,
                    "A booking cannot belong to a registered customer and a guest at the same time.",
                    nameof(guestFirstName)));
            }

            return;
        }

        if (normalizedGuestFirstName is null)
        {
            errors.Add(Error.Validation(
                GUEST_FIRST_NAME_CODE,
                "Guest first name is required.",
                nameof(guestFirstName)));
        }
        else if (normalizedGuestFirstName.Length > Constants.MAX_GUEST_FIRST_NAME_LENGTH)
        {
            errors.Add(Error.Validation(
                GUEST_FIRST_NAME_CODE,
                $"""
                 Guest first name cannot be longer than
                 {Constants.MAX_GUEST_FIRST_NAME_LENGTH} characters.
                 """,
                nameof(guestFirstName)));
        }

        if (normalizedGuestLastName is { Length: > Constants.MAX_GUEST_LAST_NAME_LENGTH })
        {
            errors.Add(Error.Validation(
                GUEST_LAST_NAME_CODE,
                $"""
                 Guest last name cannot be longer than
                 {Constants.MAX_GUEST_LAST_NAME_LENGTH} characters.
                 """,
                nameof(guestLastName)));
        }

        if (normalizedGuestPhone is null)
        {
            errors.Add(Error.Validation(
                GUEST_PHONE_CODE,
                "Guest phone number is required.",
                nameof(guestPhone)));
        }
        else if (normalizedGuestPhone.Length > Constants.MAX_GUEST_PHONE_LENGTH)
        {
            errors.Add(Error.Validation(
                GUEST_PHONE_CODE,
                $"""
                 Guest phone number cannot be longer than
                 {Constants.MAX_GUEST_PHONE_LENGTH} characters.
                 """,
                nameof(guestPhone)));
        }
        else if (PhoneNumber.Validate(
            normalizedGuestPhone,
            GUEST_PHONE_CODE,
            nameof(guestPhone),
            out _) is { } phoneNumberError)
        {
            errors.Add(phoneNumberError);
        }
    }

    /// <summary>
    /// Имя гостя: края срезаются, повторные пробелы схлопываются, пустая строка — <c>null</c>.
    /// </summary>
    /// <remarks>
    /// Один вид имени нужен и в списках, и в ответах: «Иван  Петров» и «Иван Петров» не должны
    /// выглядеть как разные люди. Зарегистрированных клиентов домен не нормализует — это
    /// правило только для гостевого снимка, которым владеет бронь.
    /// </remarks>
    private static string? NormalizeGuestName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var trimmed = name.Trim();

        return trimmed.Contains("  ", StringComparison.Ordinal)
            ? string.Join(' ', trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            : trimmed;
    }

    /// <summary>
    /// Телефон гостя: края срезаются, пустая строка — <c>null</c>. Формат здесь не
    /// проверяется: это делает <see cref="PhoneNumber.Validate"/> при сборке ошибок, а
    /// хранится исходная принятая запись, чтобы не подменять введённый контакт.
    /// </summary>
    private static string? NormalizeGuestPhone(string? phone)
        => string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();

    private UnitResult<Failure> InvalidStatus(string code, BookingStatus target)
        => new Failure(Error.Conflict(
            code,
            $"Booking in status {Status} cannot be moved to {target}."));
}
