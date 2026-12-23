using System.Globalization;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Строка списка записей: бронь вместе с данными карточки мастера.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="BookingResponse"/> несёт только идентификаторы мастера, услуги и салона, поэтому
/// имя, адрес и пояс приходят из публичной карточки отдельным запросом. До её ответа строка
/// живёт с нейтральными подписями и временем в UTC: список не ждёт карточек, иначе одна
/// упавшая карточка держала бы весь экран.
/// </para>
/// <para>
/// Время хранится UTC-инстантами, а тексты пересобираются при каждой смене пояса или момента:
/// <see cref="ApplyProfile"/> и <see cref="RecomputeTimes"/> — единственные места, где это
/// происходит. Так «через 2 часа» и доступность переноса не расходятся с часами устройства.
/// </para>
/// </remarks>
public sealed partial class BookingListItem : ObservableObject
{
    private readonly BookingResponse _booking;

    /// <summary>
    /// Строка построена из заявки на создание, а не из серверной брони: у неё ещё нет
    /// подтверждённого времени окончания, адреса и цены, а настоящая бронь придёт позже.
    /// </summary>
    private readonly bool _isSynthetic;

    private DateTimeOffset _startAt;
    private DateTimeOffset _endAt;
    private DateTimeOffset _now;
    private TimeZoneInfo? _timeZone;

    /// <summary>
    /// Неподтверждённая операция очереди по этой брони; <c>null</c> — операций нет.
    /// </summary>
    /// <remarks>
    /// Очередь — источник истины для неподтверждённых изменений: строка лишь показывает
    /// наложение её состояния поверх серверных данных и не меняет из-за него
    /// <see cref="CanReview"/>/<see cref="ShowReviewSent"/>, кроме запрета повторного действия.
    /// </remarks>
    private OutboxOperation? _pendingOperation;

    /// <summary>
    /// По брони есть операция переноса в любом неразрешённом состоянии, даже если её
    /// опережает другая операция той же сущности в очереди.
    /// </summary>
    private bool _hasPendingReschedule;

    /// <summary>
    /// Создаёт строку из ответа API.
    /// </summary>
    /// <param name="booking">Бронь из списка.</param>
    /// <param name="now">Текущий момент для отсчёта и правил действий.</param>
    public BookingListItem(BookingResponse booking, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(booking);

        _booking = booking;
        _startAt = booking.StartAt;
        _endAt = booking.EndAt;
        _now = now;
        _hasReview = booking.HasReview;

        StatusText = BookingText.Status(booking.Status);
        PriceText = BarberText.Price(booking.Price);
        DurationText = BarberText.Duration(DurationMinutes);
        BarberNoteText = BookingText.BarberNote(booking.BarberNote);
        CustomerNoteText = BookingText.CustomerNote(booking.CustomerNote);
        CancellationText = booking.Status == BookingStatus.Cancelled
            ? BookingText.CancellationReason(booking.CancellationReason)
            : null;

        RecomputeTimes(now);
    }

    /// <summary>
    /// Создаёт синтетическую карточку оживающей заявки на создание брони.
    /// </summary>
    /// <remarks>
    /// Это ещё не серверная запись: карточка строится из локального payload и показывает
    /// снимок услуги, салона и мастера, сохранённый при постановке в очередь. Время
    /// окончания и длительность неизвестны, а подтверждённые данные появятся только после
    /// ответа сервера (из обычного чтения или delta). Поэтому строка ничего не меняет в
    /// кэше и не предлагает отмену, перенос или отзыв.
    /// </remarks>
    /// <param name="payload">Payload заявки на создание брони.</param>
    /// <param name="operation">Операция очереди, породившая карточку.</param>
    /// <param name="now">Текущий момент для отсчёта и правил действий.</param>
    internal BookingListItem(
        CreateBookingPayload payload,
        OutboxOperation operation,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(operation);

        _isSynthetic = true;
        _booking = new BookingResponse(
            payload.RequestId,
            UserId: null,
            payload.BarberProfileId,
            payload.BarberServiceId,
            payload.SalonId,
            payload.StartAt,
            payload.StartAt,
            payload.ExpectedPrice ?? 0m,
            BookingStatus.Pending,
            operation.IdempotencyKey,
            payload.CustomerNote,
            BarberNote: null,
            CancellationReason: null,
            operation.CreatedAt,
            HasReview: false,
            BarberPhoneNumber: null,
            UpdatedAt: default);

        _startAt = payload.StartAt;
        _endAt = payload.StartAt;
        _now = now;
        _timeZone = SalonClock.TryResolve(payload.SalonTimeZoneId);

        BarberName = BookingOutboxText.BarberName(payload);
        ServiceName = BookingOutboxText.ServiceName(payload);
        SalonName = BookingOutboxText.SalonName(payload);
        CustomerNoteText = BookingText.CustomerNote(payload.CustomerNote);
        PriceText = payload.ExpectedPrice is { } expectedPrice
            ? BarberText.Price(expectedPrice)
            : string.Empty;
        ProvisionalPriceText = payload.ExpectedPrice is { } knownPrice
            ? Loc.T("Предварительная цена: {0}", BarberText.Price(knownPrice))
            : Loc.T("Цена уточняется после подтверждения.");
        DurationText = string.Empty;
        StatusText = BookingOutboxText.Status(operation);

        ApplyPendingOperation(operation);
        RecomputeTimes(now);
    }

    /// <summary>
    /// Исходный ответ API; время в нём остаётся моментом создания, а не переноса.
    /// </summary>
    public BookingResponse Booking => _booking;

    /// <summary>
    /// Идентификатор брони.
    /// </summary>
    public Guid Id => _booking.Id;

    /// <summary>
    /// Версия брони с сервера для <c>expectedUpdatedAt</c> переноса; <c>null</c> для старого
    /// снимка без поля и для синтетической заявки, у которой серверной брони ещё нет.
    /// </summary>
    /// <remarks>
    /// <c>default</c> у <see cref="BookingResponse.UpdatedAt"/> означает отсутствие версии, а
    /// не реальный момент <c>0001-01-01</c>: наружу отдаётся <c>null</c>, чтобы экран переноса
    /// не отправил на сервер ложную ожидаемую версию.
    /// </remarks>
    public DateTimeOffset? UpdatedAt => _booking.UpdatedAt == default ? null : _booking.UpdatedAt;

    /// <summary>
    /// Строка — синтетическая карточка заявки на создание, а не серверная бронь.
    /// </summary>
    public bool IsSynthetic => _isSynthetic;

    /// <summary>
    /// Статус записи.
    /// </summary>
    public BookingStatus Status => _booking.Status;

    /// <summary>
    /// Начало визита в UTC; меняется после переноса.
    /// </summary>
    public DateTimeOffset StartAt => _startAt;

    /// <summary>
    /// Окончание визита в UTC; меняется после переноса.
    /// </summary>
    public DateTimeOffset EndAt => _endAt;

    /// <summary>
    /// Цена визита; перенос её не меняет.
    /// </summary>
    public decimal Price => _booking.Price;

    /// <summary>
    /// Цена ожидающей заявки предварительная: сервер проверит её при фактической отправке.
    /// </summary>
    public bool IsPriceProvisional => _isSynthetic;

    /// <summary>
    /// Подпись предварительной цены; <c>null</c>, когда цена подтверждена сервером.
    /// </summary>
    public string? ProvisionalPriceText { get; }

    /// <summary>
    /// Профиль мастера — по нему догружаются имя, услуга, салон и пояс.
    /// </summary>
    public Guid BarberProfileId => _booking.BarberProfileId;

    /// <summary>
    /// Услуга мастера, по которой считается длительность и находится название.
    /// </summary>
    public Guid BarberServiceId => _booking.BarberServiceId;

    /// <summary>
    /// Салон визита.
    /// </summary>
    public Guid SalonId => _booking.SalonId;

    /// <summary>
    /// Пояс салона; <c>null</c>, пока карточка не загрузилась или пояс неизвестен.
    /// </summary>
    public TimeZoneInfo? TimeZone => _timeZone;

    /// <summary>
    /// Локальная дата салона, в которую начинается визит.
    /// </summary>
    public DateOnly StartDate => SalonClock.Today(_timeZone, _startAt);

    /// <summary>
    /// Ключ группы месяцев (<c>yyyy-MM</c> в поясе салона).
    /// </summary>
    public string MonthKey => StartDate.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>
    /// Заголовок группы месяцев: «Ноябрь 2026».
    /// </summary>
    public string MonthTitle => BookingText.MonthTitle(StartDate);

    /// <summary>
    /// Время начала: «18:30».
    /// </summary>
    [ObservableProperty]
    private string _timeText = string.Empty;

    /// <summary>
    /// Короткая дата: «сб, 15 нояб.».
    /// </summary>
    [ObservableProperty]
    private string _dateText = string.Empty;

    /// <summary>
    /// Полный момент визита: «сб, 15 ноября в 18:30»; используется в баннерах и подписях.
    /// </summary>
    [ObservableProperty]
    private string _momentText = string.Empty;

    /// <summary>
    /// Цена: «2 400 ₽».
    /// </summary>
    [ObservableProperty]
    private string _priceText = string.Empty;

    /// <summary>
    /// Имя мастера из карточки; до её ответа — «Мастер».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServiceAndSalonText))]
    private string _barberName = BookingText.BarberFallback;

    /// <summary>
    /// Название услуги из карточки; до её ответа — «Услуга».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServiceAndSalonText))]
    private string _serviceName = BookingText.ServiceFallback;

    /// <summary>
    /// Название салона из карточки; до её ответа — «Салон».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServiceAndSalonText))]
    private string _salonName = BookingText.SalonFallback;

    /// <summary>
    /// Город и адрес салона: «Москва, ул. Тверская, 1». Пусто, если карточки нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSalonAddress))]
    private string _cityAddress = string.Empty;

    /// <summary>
    /// Адрес салона известен: по нему строится маршрут к визиту.
    /// </summary>
    /// <remarks>
    /// До ответа карточки мастера адреса нет, и кнопка «На карте» скрыта: маршрут к
    /// неизвестной точке открывал бы чужой город. Публичная карточка отдаёт салон без
    /// координат, поэтому точка берётся из этого адреса геокодером уже на нажатие.
    /// </remarks>
    public bool HasSalonAddress => !string.IsNullOrEmpty(CityAddress);

    /// <summary>
    /// Длительность визита: из услуги, иначе из границ брони.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDurationText))]
    private string _durationText = string.Empty;

    /// <summary>
    /// Длительность известна: у синтетической заявки её ещё нет.
    /// </summary>
    public bool HasDurationText => !string.IsNullOrEmpty(DurationText);

    /// <summary>
    /// Русская подпись статуса.
    /// </summary>
    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>
    /// Обратный отсчёт до визита; <c>null</c>, если он не нужен или невозможен.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCountdown))]
    private string? _countdownText;

    /// <summary>
    /// Ближайшая запись: бейдж на первой карточке «Предстоящих».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCountdown))]
    private bool _isNext;

    /// <summary>
    /// Идёт отмена этой записи: повторное нажатие игнорируется.
    /// </summary>
    [ObservableProperty]
    private bool _isCancelling;

    /// <summary>
    /// По записи уже есть отзыв — в любом статусе модерации.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReview))]
    [NotifyPropertyChangedFor(nameof(ShowReviewSent))]
    private bool _hasReview;

    /// <summary>
    /// Перенос доступен: запись активна и ещё не началась.
    /// </summary>
    [ObservableProperty]
    private bool _canReschedule;

    /// <summary>
    /// Заметка мастера строкой карточки; <c>null</c>, если заметки нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBarberNote))]
    private string? _barberNoteText;

    /// <summary>
    /// Заметка клиента строкой карточки; <c>null</c>, если заметки нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomerNote))]
    private string? _customerNoteText;

    /// <summary>
    /// Причина отмены; <c>null</c> у неотменённых записей.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCancellationText))]
    private string? _cancellationText;

    /// <summary>
    /// Карточка мастера уже загрузилась: имя, адрес и пояс настоящие.
    /// </summary>
    [ObservableProperty]
    private bool _isProfileResolved;

    /// <summary>
    /// Показывать ли обратный отсчёт: он есть только у ближайшей записи.
    /// </summary>
    /// <remarks>
    /// Отсчёт считается для каждой строки, но показывается один раз — на первой карточке
    /// «Предстоящих», рядом с бейджем: иначе экран превратился бы в столбец таймеров.
    /// </remarks>
    public bool HasCountdown => IsNext && !string.IsNullOrEmpty(CountdownText);

    /// <summary>
    /// Услуга и салон одной строкой: «Стрижка · Барбершоп на Тверской».
    /// </summary>
    public string ServiceAndSalonText => string.Join(" · ", new[] { ServiceName, SalonName });

    /// <summary>
    /// Вид статуса для оформления бейджа: <c>pending</c>, <c>confirmed</c> и т. д.
    /// </summary>
    /// <remarks>
    /// У синтетической заявки серверного статуса нет, поэтому бейдж показывает состояние
    /// операции: ожидание — предупреждением, отказ — приглушённо, конфликт — тревожно.
    /// Остальные значения оставлены прежними, чтобы не менять вид серверных строк.
    /// </remarks>
    public string StatusKind
    {
        get
        {
            if (_isSynthetic && _pendingOperation is { } operation)
            {
                return operation.Status switch
                {
                    OutboxOperationStatus.Pending or OutboxOperationStatus.InFlight => "pending",
                    OutboxOperationStatus.Failed => "cancelled",
                    OutboxOperationStatus.Conflict => "noshow",
                    _ => "pending",
                };
            }

            return Status switch
            {
                BookingStatus.Pending => "pending",
                BookingStatus.Confirmed => "confirmed",
                BookingStatus.Cancelled => "cancelled",
                BookingStatus.Completed => "completed",
                BookingStatus.NoShow => "noshow",
                _ => "cancelled",
            };
        }
    }

    /// <summary>
    /// Отмена доступна у заявки и подтверждённого визита — ровно как в домене.
    /// </summary>
    /// <remarks>
    /// Синтетическая заявка на создание ещё не серверная бронь: отменять в ней нечего, её
    /// можно только повторить или удалить в очереди.
    /// </remarks>
    public bool CanCancel =>
        !_isSynthetic && Status is BookingStatus.Pending or BookingStatus.Confirmed;

    /// <summary>
    /// Отзыв доступен только по завершённому визиту без отзыва и без операции очереди по брони.
    /// </summary>
    /// <remarks>
    /// Пока по брони есть ожидающая, отправляемая или отклонённая операция, повторный отзыв
    /// не предлагается: второй отзыв на ту же бронь сервер всё равно отклонит.
    /// </remarks>
    public bool CanReview =>
        !_isSynthetic && Status == BookingStatus.Completed && !HasReview && !HasPendingOperation;

    /// <summary>
    /// По брони есть операция очереди в любом состоянии, включая отклонённую.
    /// </summary>
    public bool HasPendingOperation => _pendingOperation is not null;

    /// <summary>
    /// По карточке есть операция создания брони в любом неразрешённом состоянии.
    /// </summary>
    public bool HasPendingCreate =>
        _pendingOperation is { Kind: OutboxOperationKind.CreateBooking };

    /// <summary>
    /// По серверной брони есть операция переноса в любом неразрешённом состоянии.
    /// </summary>
    /// <remarks>
    /// Пока она есть, второй перенос и отмена этой записи не предлагаются: человек сначала
    /// должен подтвердить, повторить, удалить или решить операцию. Новое время при этом
    /// остаётся только ожидаемым и не применяется к подтверждённым границам визита. Флаг
    /// учитывает и перенос, стоящий в очереди за отменой той же брони.
    /// </remarks>
    public bool HasPendingReschedule => _hasPendingReschedule;

    /// <summary>
    /// Операция брони ждёт ответа сервера: заявка на создание или перенос ещё не подтверждены.
    /// </summary>
    public bool IsAwaitingConfirmation =>
        _pendingOperation is
        {
            Kind: OutboxOperationKind.CreateBooking or OutboxOperationKind.RescheduleBooking,
            Status: OutboxOperationStatus.Pending or OutboxOperationStatus.InFlight,
        };

    /// <summary>
    /// Показывать отдельную строку статуса очереди: у синтетической заявки состояние уже
    /// стоит в бейдже, и вторая такая же строка была бы дублем.
    /// </summary>
    public bool ShowPendingStatus => HasPendingOperation && !_isSynthetic;

    /// <summary>
    /// Новое время ожидающего переноса; <c>null</c>, пока переноса нет, он подтверждён или
    /// удалён. Подтверждённые <see cref="StartAt"/>/<see cref="EndAt"/> при этом не меняются.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExpectedReschedule))]
    [NotifyPropertyChangedFor(nameof(ExpectedRescheduleText))]
    private DateTimeOffset? _expectedRescheduleStartAt;

    /// <summary>
    /// Новое время ожидающего переноса известно и показывается как ожидаемое.
    /// </summary>
    public bool HasExpectedReschedule => ExpectedRescheduleStartAt is not null;

    /// <summary>
    /// Подпись ожидаемого времени переноса: «Перенос ожидает подтверждения — сб, 15 ноября
    /// в 18:30».
    /// </summary>
    /// <remarks>
    /// Для подписи используется уже существующая строка статуса переноса: новый ключ
    /// локализации не вводится, а человек видит и причину, и ожидаемый момент. Само
    /// подтверждённое время визита остаётся старым до ответа сервера.
    /// </remarks>
    public string? ExpectedRescheduleText => ExpectedRescheduleStartAt is { } expected
        ? string.Concat(
            Loc.T("Перенос ожидает подтверждения"),
            " — ",
            BookingText.Moment(expected, _timeZone))
        : null;

    /// <summary>
    /// Подпись состояния операции очереди: «Ожидает отправки», «Отправляется…», «Не отправлено»
    /// или «Нужно решить». Для брони ожидание читается как «Ожидает подтверждения» и
    /// «Перенос ожидает подтверждения».
    /// </summary>
    public string PendingStatusText =>
        _pendingOperation is { } operation ? BookingOutboxText.Status(operation) : string.Empty;

    /// <summary>
    /// Причина отклонения операции очереди для человека; <c>null</c>, пока операции нет или она
    /// не отклонена.
    /// </summary>
    /// <remarks>
    /// Берётся из <see cref="OutboxText.DescribeFailure"/>: публичные коды и HTTP-статус, но
    /// никогда английский <c>detail</c> сервера.
    /// </remarks>
    public string? PendingFailureText =>
        _pendingOperation is { Status: OutboxOperationStatus.Failed } operation
            ? OutboxText.DescribeFailure(operation)
            : null;

    /// <summary>
    /// Объяснение конфликта операции очереди для человека; <c>null</c>, пока операции нет или
    /// она не в статусе <c>Conflict</c>.
    /// </summary>
    /// <remarks>
    /// Берётся из <see cref="OutboxText.DescribeConflict"/>: текст объясняет, что сервер изменил
    /// данные, и не дублируется в разметке. Статус «Нужно решить» уже несёт
    /// <see cref="PendingStatusText"/>, поэтому отдельного статуса здесь нет.
    /// </remarks>
    public string? PendingConflictText =>
        _pendingOperation is { Status: OutboxOperationStatus.Conflict } operation
            ? OutboxText.DescribeConflict(operation)
            : null;

    /// <summary>
    /// Операция очереди отклонена: показываются причина, «Повторить» и «Удалить».
    /// </summary>
    public bool HasPendingFailure => PendingFailureText is not null;

    /// <summary>
    /// Операция очереди требует решения человека: показываются «Нужно решить» и «Решить»,
    /// а не «Повторить»/«Удалить», которые остаются только у <c>Failed</c>.
    /// </summary>
    public bool HasPendingConflict =>
        _pendingOperation is { Status: OutboxOperationStatus.Conflict };

    /// <summary>
    /// Идентификатор операции очереди для ручного повтора, удаления или перехода к сравнению
    /// конфликта.
    /// </summary>
    public Guid? PendingOperationId => _pendingOperation?.Id;

    /// <summary>
    /// Вид операции очереди: по нему страница решает, нужно ли подтверждение удаления.
    /// </summary>
    public OutboxOperationKind? PendingOperationKind => _pendingOperation?.Kind;

    /// <summary>
    /// Показывать ли «Отзыв отправлен» вместо кнопки отзыва.
    /// </summary>
    public bool ShowReviewSent => Status == BookingStatus.Completed && HasReview;

    /// <summary>
    /// Рабочий телефон мастера из закрытого списка; <c>null</c>, если номер не заполнен.
    /// </summary>
    /// <remarks>
    /// Номер приходит в строке <c>GET api/bookings</c> из рабочего профиля мастера
    /// (<c>barber_profiles.phone_number</c>) — тот же, что в публичной карточке; личный
    /// телефон аккаунта (<c>users.phone_number</c>) сюда не попадает.
    /// </remarks>
    public string? BarberPhoneNumber =>
        string.IsNullOrWhiteSpace(_booking.BarberPhoneNumber) ? null : _booking.BarberPhoneNumber.Trim();

    /// <summary>
    /// Ссылка для звонка: <c>tel:</c> и только цифры со знаком «+».
    /// </summary>
    /// <remarks>
    /// Строка без цифр (например, один «+») даёт пустую ссылку: кнопка звонка не появляется,
    /// чтобы не открывать пустой набор номера.
    /// </remarks>
    public string BarberPhoneUri
    {
        get
        {
            var digits = new string((BarberPhoneNumber ?? string.Empty).Where(IsPhoneCharacter).ToArray());

            return digits.Any(char.IsDigit) ? string.Concat("tel:", digits) : string.Empty;
        }
    }

    /// <summary>
    /// У записи есть номер мастера, по которому можно позвонить.
    /// </summary>
    public bool HasBarberPhone => !string.IsNullOrEmpty(BarberPhoneUri);

    /// <summary>
    /// Есть ли строка заметки мастера.
    /// </summary>
    public bool HasBarberNote => !string.IsNullOrEmpty(BarberNoteText);

    /// <summary>
    /// Есть ли строка заметки клиента.
    /// </summary>
    public bool HasCustomerNote => !string.IsNullOrEmpty(CustomerNoteText);

    /// <summary>
    /// Есть ли строка причины отмены.
    /// </summary>
    public bool HasCancellationText => !string.IsNullOrEmpty(CancellationText);

    /// <summary>
    /// Применяет карточку мастера: имя, услугу, салон, адрес, пояс и длительность.
    /// </summary>
    /// <remarks>
    /// <c>null</c> означает, что карточку получить не удалось (или услуга выключена, или салон
    /// отвязан). Тогда строка остаётся с подписями-заглушками и временем в UTC: врать чужим
    /// именем хуже, чем показать «Мастер».
    /// </remarks>
    /// <param name="profile">Карточка мастера либо <c>null</c>.</param>
    public void ApplyProfile(BarberProfileResponse? profile)
    {
        if (_isSynthetic)
        {
            // Синтетическая заявка уже несёт снимок названий из payload: карточка не должна
            // подменить его заглушками, пока серверная бронь ещё не пришла.
            return;
        }

        var service = profile?.Services.FirstOrDefault(candidate =>
            candidate.BarberServiceId == _booking.BarberServiceId && candidate.IsActive);

        var salon = profile?.Salons.FirstOrDefault(candidate => candidate.SalonId == _booking.SalonId);

        _timeZone = SalonClock.TryResolve(salon?.TimeZoneId);

        BarberName = Fallback(profile?.DisplayName, BookingText.BarberFallback);
        ServiceName = Fallback(service?.Name, BookingText.ServiceFallback);
        SalonName = Fallback(salon?.Name, BookingText.SalonFallback);
        CityAddress = BuildCityAddress(salon?.City, salon?.Address);
        DurationText = BarberText.Duration(service?.DurationMinutes ?? DurationMinutes);
        IsProfileResolved = profile is not null;

        RecomputeTimes(_now);
    }

    /// <summary>
    /// Применяет новое время после переноса: меняются только границы визита.
    /// </summary>
    /// <param name="slot">Слот переноса, который подтвердил сервер.</param>
    public void ApplyRescheduled(BarberSlotResponse slot)
    {
        ArgumentNullException.ThrowIfNull(slot);

        _startAt = slot.StartAt;
        _endAt = slot.EndAt;

        RecomputeTimes(_now);
    }

    /// <summary>
    /// Применяет новое время после переноса и пересчитывает тексты на заданный момент.
    /// </summary>
    /// <param name="slot">Слот переноса, который подтвердил сервер.</param>
    /// <param name="now">Текущий момент для отсчёта и правил действий.</param>
    public void ApplyRescheduled(BarberSlotResponse slot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(slot);

        _startAt = slot.StartAt;
        _endAt = slot.EndAt;

        RecomputeTimes(now);
    }

    /// <summary>
    /// Отмечает, что отзыв отправлен: кнопка навсегда становится «Отзыв отправлен».
    /// </summary>
    public void ApplyReviewed() => HasReview = true;

    /// <summary>
    /// Показывает неподтверждённую операцию очереди по этой брони либо снимает её.
    /// </summary>
    /// <remarks>
    /// Строка ничего не пишет в кэш и не меняет серверные данные: меняется только наложение
    /// состояния очереди. <see cref="HasReview"/> и <see cref="ShowReviewSent"/> по-прежнему
    /// меняются лишь по данным сервера; запрет повторного отзыва даёт <see cref="CanReview"/>.
    /// </remarks>
    /// <param name="operation">Операция очереди либо <c>null</c>, когда её больше нет.</param>
    /// <param name="hasPendingReschedule">
    /// Есть ли по брони перенос в любом неразрешённом состоянии; учитывает и строку, стоящую
    /// в очереди за другой операцией той же сущности. По умолчанию флаг выводится из
    /// <paramref name="operation"/>: так прежние вызовы остаются совместимыми.
    /// </param>
    /// <param name="expectedRescheduleStartAt">
    /// Ожидаемое время переноса из строки <c>RescheduleBooking</c>, даже если она стоит в
    /// очереди за другой операцией. <c>null</c> — вывести из <paramref name="operation"/>,
    /// если он сам является переносом.
    /// </param>
    public void ApplyPendingOperation(
        OutboxOperation? operation,
        bool hasPendingReschedule = false,
        DateTimeOffset? expectedRescheduleStartAt = null)
    {
        var reschedule = hasPendingReschedule
            || operation is { Kind: OutboxOperationKind.RescheduleBooking };
        var expectedStartAt = !reschedule
            ? (DateTimeOffset?)null
            : expectedRescheduleStartAt
                ?? (operation is { Kind: OutboxOperationKind.RescheduleBooking }
                    && BookingSlotOverlay.TryReadRescheduleBooking(operation, out var payload)
                        ? payload.StartAt
                        : (DateTimeOffset?)null);

        if (_pendingOperation == operation
            && _hasPendingReschedule == reschedule
            && ExpectedRescheduleStartAt == expectedStartAt)
        {
            return;
        }

        _pendingOperation = operation;
        _hasPendingReschedule = reschedule;

        OnPropertyChanged(nameof(HasPendingOperation));
        OnPropertyChanged(nameof(HasPendingCreate));
        OnPropertyChanged(nameof(HasPendingReschedule));
        OnPropertyChanged(nameof(IsAwaitingConfirmation));
        OnPropertyChanged(nameof(ShowPendingStatus));
        OnPropertyChanged(nameof(PendingStatusText));
        OnPropertyChanged(nameof(PendingFailureText));
        OnPropertyChanged(nameof(HasPendingFailure));
        OnPropertyChanged(nameof(PendingConflictText));
        OnPropertyChanged(nameof(HasPendingConflict));
        OnPropertyChanged(nameof(PendingOperationId));
        OnPropertyChanged(nameof(PendingOperationKind));
        OnPropertyChanged(nameof(StatusKind));
        OnPropertyChanged(nameof(CanReview));

        ExpectedRescheduleStartAt = expectedStartAt;

        if (_isSynthetic && operation is not null)
        {
            StatusText = BookingOutboxText.Status(operation);
        }

        // Ожидающий перенос запрещает следующий перенос; подтверждённые границы визита
        // при этом не меняются. Тот же пересчёт нужен и после снятия операции.
        CanReschedule = !_isSynthetic && CanCancel && !HasPendingReschedule && _startAt > _now;
    }

    /// <summary>
    /// Пересчитывает время, дату, отсчёт и доступность переноса.
    /// </summary>
    /// <remarks>
    /// Вызывается минутным таймером страницы: «через 2 часа» и «перенести ещё можно» устаревают
    /// без запросов к сети.
    /// </remarks>
    /// <param name="now">Текущий момент.</param>
    public void RecomputeTimes(DateTimeOffset now)
    {
        _now = now;

        TimeText = SalonClock.FormatTime(_startAt, _timeZone);
        DateText = BookingText.ShortDate(StartDate);
        MomentText = BookingText.Moment(_startAt, _timeZone);
        CountdownText = BookingText.Countdown(_startAt, now);
        CanReschedule = !_isSynthetic && CanCancel && !HasPendingReschedule && _startAt > now;

        // Ожидаемый момент зависит от пояса салона: после загрузки карточки мастера он
        // пересчитывается вместе с остальными подписями строки.
        OnPropertyChanged(nameof(ExpectedRescheduleText));
    }

    /// <summary>
    /// Длительность визита по границам брони: запасной вариант, когда услуги нет.
    /// </summary>
    private int DurationMinutes => (int)Math.Round((_endAt - _startAt).TotalMinutes);

    /// <summary>
    /// Подпись из карточки либо заглушка, если значения нет.
    /// </summary>
    private static string Fallback(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    /// <summary>
    /// Оставляет в номере только цифры и знак «+».
    /// </summary>
    private static bool IsPhoneCharacter(char value) => char.IsDigit(value) || value == '+';

    /// <summary>
    /// Собирает «Город, адрес», опуская отсутствующие части.
    /// </summary>
    private static string BuildCityAddress(string? city, string? address)
    {
        var parts = new[] { city, address }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part!.Trim());

        return string.Join(", ", parts);
    }
}
