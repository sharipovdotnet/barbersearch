using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Text.Json;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Bookings;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Экран решения конфликта офлайн-брони: вариант пользователя, серверный снимок и выбор времени.
/// </summary>
/// <remarks>
/// <para>
/// Экран не подтверждает запись и не подменяет серверное состояние: он показывает причину
/// конфликта, сохранённый вариант и, когда сервер прислал <c>current</c>, его снимок. Новое время
/// и новая цена выбираются только по публичным данным онлайн и записываются в ту же строку
/// очереди через <see cref="IOutboxConflictResolver.EditAndRetryAsync"/> — ключ идемпотентности
/// и идентификатор заявки не меняются. «Оставить серверное» удаляет операцию.
/// </para>
/// <para>
/// Без сети альтернативы не предлагаются: кнопка выбора времени недоступна, показывается
/// «Нужна сеть, чтобы выбрать другое время.», а конфликт остаётся в очереди. Серверный снимок
/// не выдумывается: если <c>CurrentJson</c> отсутствует, блок серверного состояния честно
/// сообщает об этом, а повтор с версией недоступен.
/// </para>
/// <para>
/// Идентификаторы и сырой JSON в текст не попадают: названия берутся из payload с нейтральным
/// запасным значением, а причина — из <see cref="BookingOutboxText"/>.
/// </para>
/// </remarks>
public sealed partial class BookingConflictViewModel : ObservableObject
{
    private const int MaxDaysAhead = 90;

    /// <summary>
    /// Допуск сервера к началу слота: более поздние слоты считаются будущими.
    /// </summary>
    private static readonly TimeSpan StartTolerance = TimeSpan.FromMinutes(5);

    private readonly IOutbox _outbox;
    private readonly IOutboxConflictResolver _resolver;
    private readonly IBarberSearchApi _searchApi;
    private readonly IBookingsApi _bookingsApi;
    private readonly IConnectivity? _connectivity;
    private readonly TimeProvider _timeProvider;

    private OutboxOperation? _operation;
    private Guid? _operationId;
    private CreateBookingPayload? _createPayload;
    private RescheduleBookingPayload? _reschedulePayload;
    private BookingResponse? _serverBooking;
    private TimeZoneInfo? _salonTimeZone;
    private string? _createSalonTimeZoneId;
    private DateOnly? _slotsDate;
    private decimal? _newPrice;
    private bool _priceChanged;
    private bool _supportsTimeChange;
    private bool _supportsRetryMine;
    private bool _cardLoaded;
    private bool _terminal;
    private bool _networkUnavailable;
    private bool _isApplyingDate;
    private int _slotsGeneration;

    /// <summary>
    /// Создаёт экран конфликта брони.
    /// </summary>
    /// <param name="outbox">Очередь операций: чтение операции и удаление её для «Оставить серверное».</param>
    /// <param name="resolver">Повтор и изменение конфликтной операции.</param>
    /// <param name="searchApi">Публичные чтения карточки мастера и слотов создания.</param>
    /// <param name="bookingsApi">Слоты переноса записи.</param>
    /// <param name="timeProvider">Часы: границы дат и фильтрация прошедших слотов.</param>
    /// <param name="connectivity">
    /// Подсказка о наличии сети; <c>null</c> — экран пытается читать онлайн и показывает
    /// требование сети после транспортного сбоя.
    /// </param>
    public BookingConflictViewModel(
        IOutbox outbox,
        IOutboxConflictResolver resolver,
        IBarberSearchApi searchApi,
        IBookingsApi bookingsApi,
        TimeProvider timeProvider,
        IConnectivity? connectivity = null)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(searchApi);
        ArgumentNullException.ThrowIfNull(bookingsApi);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _outbox = outbox;
        _resolver = resolver;
        _searchApi = searchApi;
        _bookingsApi = bookingsApi;
        _timeProvider = timeProvider;
        _connectivity = connectivity;
    }

    /// <summary>
    /// Конфликт решён или экран просят закрыть: страница возвращает предыдущий экран.
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Свободные слоты выбранной даты, загруженные онлайн.
    /// </summary>
    public ObservableCollection<BarberSlotOption> Slots { get; } = [];

    /// <summary>
    /// Идёт чтение операции и её онлайн-данных.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    [NotifyPropertyChangedFor(nameof(ShowMissing))]
    [NotifyPropertyChangedFor(nameof(ShowConflict))]
    private bool _isLoading = true;

    /// <summary>
    /// Конфликт отсутствует: операция удалена, уже решена или не найдена.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMissing))]
    [NotifyPropertyChangedFor(nameof(ShowConflict))]
    private bool _isMissing = true;

    /// <summary>
    /// Ошибка последнего действия или загрузки; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    /// <summary>
    /// Текст состояния «конфликта больше нет».
    /// </summary>
    [ObservableProperty]
    private string _missingText = string.Empty;

    /// <summary>
    /// Причина конфликта для человека.
    /// </summary>
    [ObservableProperty]
    private string _description = string.Empty;

    /// <summary>
    /// Операция создаёт новую запись.
    /// </summary>
    [ObservableProperty]
    private bool _isCreate;

    /// <summary>
    /// Операция переносит существующую запись.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowServerUnknown))]
    private bool _isReschedule;

    /// <summary>
    /// Имя мастера из payload или нейтральное «Мастер».
    /// </summary>
    [ObservableProperty]
    private string _barberName = string.Empty;

    /// <summary>
    /// Название услуги из payload или нейтральное «Услуга».
    /// </summary>
    [ObservableProperty]
    private string _serviceName = string.Empty;

    /// <summary>
    /// Название салона из payload или нейтральное «Салон».
    /// </summary>
    [ObservableProperty]
    private string _salonName = string.Empty;

    /// <summary>
    /// Время создания в поясе салона.
    /// </summary>
    [ObservableProperty]
    private string _momentText = string.Empty;

    /// <summary>
    /// Новое время переноса из payload.
    /// </summary>
    [ObservableProperty]
    private string _yourMomentText = string.Empty;

    /// <summary>
    /// Предварительная цена создания или пояснение, что она уточнится после подтверждения.
    /// </summary>
    [ObservableProperty]
    private string _priceText = string.Empty;

    /// <summary>
    /// Актуальная цена услуги, если она отличается от ожидаемой.
    /// </summary>
    [ObservableProperty]
    private string _newPriceText = string.Empty;

    /// <summary>
    /// Показывать блок новой цены.
    /// </summary>
    [ObservableProperty]
    private bool _showNewPrice;

    /// <summary>
    /// Конфликт терминален: повторить или выбрать время нельзя, можно только оставить серверное.
    /// </summary>
    [ObservableProperty]
    private bool _showTerminal;

    /// <summary>
    /// Пояснение терминального состояния.
    /// </summary>
    [ObservableProperty]
    private string _terminalText = string.Empty;

    /// <summary>
    /// Сервер прислал разбираемый снимок брони для переноса.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowServerUnknown))]
    private bool _hasServerSnapshot;

    /// <summary>
    /// Статус серверной брони.
    /// </summary>
    [ObservableProperty]
    private string _serverStatusText = string.Empty;

    /// <summary>
    /// Время серверной брони.
    /// </summary>
    [ObservableProperty]
    private string _serverMomentText = string.Empty;

    /// <summary>
    /// Цена серверной брони.
    /// </summary>
    [ObservableProperty]
    private string _serverPriceText = string.Empty;

    /// <summary>
    /// Пояснение отсутствия серверного снимка.
    /// </summary>
    [ObservableProperty]
    private string _serverUnknownText = string.Empty;

    /// <summary>
    /// Ошибка загрузки сетки слотов; <c>null</c>, когда сетка загрузилась.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSlotsError))]
    private string? _slotsError;

    /// <summary>
    /// Идёт чтение сетки слотов.
    /// </summary>
    [ObservableProperty]
    private bool _isLoadingSlots;

    /// <summary>
    /// Сетка на выбранную дату уже загрузилась.
    /// </summary>
    [ObservableProperty]
    private bool _isDayLoaded;

    /// <summary>
    /// Рабочий ли день у мастера.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyDayText))]
    private bool _isWorkingDay;

    /// <summary>
    /// Выбранная дата; привязывается к <c>DatePicker</c>.
    /// </summary>
    [ObservableProperty]
    private DateTime _selectedDate;

    /// <summary>
    /// Минимальная дата: сегодня в поясе салона.
    /// </summary>
    [ObservableProperty]
    private DateTime _minimumDate;

    /// <summary>
    /// Максимальная дата: сегодня плюс девяносто дней.
    /// </summary>
    [ObservableProperty]
    private DateTime _maximumDate;

    /// <summary>
    /// Выбранный слот; <c>null</c>, пока человек не выбрал время.
    /// </summary>
    [ObservableProperty]
    private BarberSlotOption? _selectedSlot;

    /// <summary>
    /// Идёт запись решения в очередь.
    /// </summary>
    [ObservableProperty]
    private bool _isSubmitting;

    /// <summary>
    /// Сетка альтернатив раскрыта.
    /// </summary>
    [ObservableProperty]
    private bool _areAlternativesVisible;

    /// <summary>
    /// Показывать индикатор чтения.
    /// </summary>
    public bool ShowLoading => IsLoading;

    /// <summary>
    /// Показывать состояние «конфликта больше нет».
    /// </summary>
    public bool ShowMissing => IsMissing && !IsLoading;

    /// <summary>
    /// Показывать причину и действия решения.
    /// </summary>
    public bool ShowConflict => !IsMissing && !IsLoading;

    /// <summary>
    /// Есть ошибка последнего действия.
    /// </summary>
    public bool HasError => ErrorMessage is not null;

    /// <summary>
    /// Есть ошибка загрузки слотов.
    /// </summary>
    public bool HasSlotsError => SlotsError is not null;

    /// <summary>
    /// Показывать пояснение об отсутствии серверного снимка у переноса.
    /// </summary>
    public bool ShowServerUnknown => IsReschedule && !HasServerSnapshot;

    /// <summary>
    /// Требуется сеть, чтобы выбрать другое время или получить новую цену.
    /// </summary>
    public bool ShowNetworkRequired =>
        !IsMissing
        && !IsLoading
        && _operation is not null
        && !_terminal
        && !IsOnline
        && (_supportsTimeChange || (IsCreate && _priceChanged));

    /// <summary>
    /// Кнопка выбора другого времени видна для конфликта, который можно исправить временем.
    /// </summary>
    /// <remarks>
    /// Без сети кнопка остаётся на экране, но недоступна: человек видит и действие, и пояснение,
    /// почему оно сейчас не работает, а не пустое место.
    /// </remarks>
    public bool ShowChooseAnotherTimeAction =>
        !IsMissing
        && !IsLoading
        && _operation is not null
        && !_terminal
        && !IsSubmitting
        && _supportsTimeChange;

    /// <summary>
    /// Можно открыть выбор другого времени.
    /// </summary>
    public bool CanChooseAnotherTime =>
        ShowChooseAnotherTimeAction
        && IsOnline
        && (!IsCreate || _cardLoaded);

    /// <summary>
    /// Можно записать изменённый вариант в ту же операцию.
    /// </summary>
    public bool CanSubmitChange
    {
        get
        {
            if (IsMissing || IsLoading || _operation is null || _terminal || IsSubmitting || !IsOnline)
            {
                return false;
            }

            if (IsCreate)
            {
                // Только после успешной проверки услуги: иначе можно повторить устаревшую цену.
                if (!_cardLoaded)
                {
                    return false;
                }

                // Новую цену сервер назвал сам (priceChanged), поэтому её можно принять и без
                // смены времени; при любом другом конфликте нужно выбрать новый слот.
                return SelectedSlot is not null || _priceChanged;
            }

            return IsReschedule && SelectedSlot is not null;
        }
    }

    /// <summary>
    /// Можно повторить перенос с версией из серверного снимка.
    /// </summary>
    public bool CanRetryMine =>
        !IsMissing
        && !IsLoading
        && _operation is not null
        && !_terminal
        && !IsSubmitting
        && IsReschedule
        && _supportsRetryMine;

    /// <summary>
    /// Можно удалить операцию, оставив серверное состояние.
    /// </summary>
    public bool CanKeepServer =>
        !IsMissing && !IsLoading && _operation is not null && !IsSubmitting;

    /// <summary>
    /// Надпись на кнопке записи изменённого варианта.
    /// </summary>
    public string SubmitText => IsCreate
        ? (ShowNewPrice ? Loc.T("Записаться по новой цене") : Loc.T("Записаться"))
        : Loc.T("Перенести визит");

    /// <summary>
    /// Надпись на кнопке «Оставить серверное»: создание просто отменяется.
    /// </summary>
    public string KeepServerText => IsCreate
        ? Loc.T("Отменить")
        : Loc.T("Оставить серверное");

    /// <summary>
    /// Показывать пустой день: рабочих часов нет или свободного времени не осталось.
    /// </summary>
    public bool ShowEmptyDay =>
        IsDayLoaded && !IsLoadingSlots && SlotsError is null && Slots.Count == 0;

    /// <summary>
    /// Объяснение пустого дня.
    /// </summary>
    public string EmptyDayText => IsWorkingDay
        ? Loc.T("Свободного времени на этот день нет.")
        : Loc.T("В этот день мастер не работает.");

    /// <summary>
    /// Платформа считает, что сеть есть; транспортный сбой учитывается отдельно.
    /// </summary>
    private bool IsOnline => (_connectivity?.IsOnline ?? true) && !_networkUnavailable;

    /// <summary>
    /// Читает операцию по идентификатору из маршрута и загружает онлайн-данные для решения.
    /// </summary>
    /// <param name="operationId">Идентификатор операции из query-параметра.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task InitializeAsync(
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        _operationId = operationId;
        IsLoading = true;
        ErrorMessage = null;

        try
        {
            IReadOnlyList<OutboxOperation>? operations;

            try
            {
                operations = await _outbox.GetOperationsAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                operations = null;
            }

            if (operations is null)
            {
                ApplyMissing(Loc.T("Нет изменений, требующих решения."));
                return;
            }

            var operation = operations.FirstOrDefault(candidate => candidate.Id == operationId);

            if (operation is null)
            {
                ApplyMissing(Loc.T("Нет изменений, требующих решения."));
                return;
            }

            // Чужой вид операции этому экрану не принадлежит: не показываем ложный конфликт.
            if (operation.Kind is not (OutboxOperationKind.CreateBooking
                or OutboxOperationKind.RescheduleBooking))
            {
                ApplyMissing(Loc.T("Нет изменений, требующих решения."));
                return;
            }

            // Операцию уже решили в другом месте: показываем это и ничего не меняем.
            if (operation.Status != OutboxOperationStatus.Conflict)
            {
                ApplyResolved();
                return;
            }

            if (!ApplyOperation(operation))
            {
                ApplyMissing(Loc.T("Нет изменений, требующих решения."));
                return;
            }

            await LoadContextAsync(cancellationToken);
        }
        finally
        {
            IsLoading = false;
            NotifyActions();
        }
    }

    /// <summary>
    /// Пересчитывает состояние по событию очереди для этой операции.
    /// </summary>
    /// <param name="e">Что изменилось в очереди.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public Task OnOutboxChangedAsync(
        OutboxChangedEventArgs e,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (_operationId is not { } operationId || e.Operation.Id != operationId)
        {
            return Task.CompletedTask;
        }

        if (e.Kind is OutboxChangeKind.Deleted
            or OutboxChangeKind.Completed
            or OutboxChangeKind.Retrying)
        {
            ApplyResolved();
            return Task.CompletedTask;
        }

        if (e.Operation.Status == OutboxOperationStatus.Conflict)
        {
            if (!ApplyOperation(e.Operation))
            {
                ApplyMissing(Loc.T("Нет изменений, требующих решения."));
            }
        }
        else
        {
            ApplyResolved();
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Раскрывает сетку альтернатив и при необходимости читает её онлайн.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand(CanExecute = nameof(CanChooseAnotherTime))]
    private async Task ChooseAnotherTimeAsync(CancellationToken cancellationToken)
    {
        if (!CanChooseAnotherTime)
        {
            return;
        }

        AreAlternativesVisible = true;

        if (!IsDayLoaded)
        {
            await LoadSlotsCoreAsync(DateOnly.FromDateTime(SelectedDate), cancellationToken);
        }
    }

    /// <summary>
    /// Записывает выбранное время или новую цену в ту же строку очереди и закрывает экран.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand(CanExecute = nameof(CanSubmitChange))]
    private async Task SubmitChangeAsync(CancellationToken cancellationToken)
    {
        if (!CanSubmitChange || _operation is null)
        {
            return;
        }

        var payloadJson = IsCreate
            ? BuildCreatePayloadJson(_createPayload)
            : BuildReschedulePayloadJson(_reschedulePayload);

        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            ErrorMessage = Loc.T("Изменение не отправлено из-за конфликта.");
            return;
        }

        ErrorMessage = null;
        IsSubmitting = true;

        bool resolved;

        try
        {
            resolved = await _resolver.EditAndRetryAsync(
                _operation.Id,
                payloadJson!,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            resolved = false;
        }
        finally
        {
            IsSubmitting = false;
        }

        if (!resolved)
        {
            ErrorMessage = Loc.T("Изменение не отправлено из-за конфликта.");
            return;
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Повторяет перенос с версией из серверного снимка, не меняя время и бронь.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand(CanExecute = nameof(CanRetryMine))]
    private async Task RetryMineAsync(CancellationToken cancellationToken)
    {
        if (!CanRetryMine || _operation is null)
        {
            return;
        }

        ErrorMessage = null;
        IsSubmitting = true;

        bool resolved;

        try
        {
            resolved = await _resolver.RetryMineAsync(_operation.Id, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            resolved = false;
        }
        finally
        {
            IsSubmitting = false;
        }

        if (!resolved)
        {
            ErrorMessage = Loc.T("Изменение не отправлено из-за конфликта.");
            return;
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Оставляет серверное состояние: удаляет конфликтную операцию из очереди.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand(CanExecute = nameof(CanKeepServer))]
    private async Task KeepServerAsync(CancellationToken cancellationToken)
    {
        if (!CanKeepServer || _operation is null)
        {
            return;
        }

        ErrorMessage = null;
        IsSubmitting = true;

        bool deleted;

        try
        {
            deleted = await _outbox.DeleteAsync(_operation.Id, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            deleted = false;
        }
        finally
        {
            IsSubmitting = false;
        }

        if (!deleted)
        {
            ErrorMessage = Loc.T("Изменение не отправлено. Повторите попытку.");
            return;
        }

        ApplyResolved();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Закрывает экран.
    /// </summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Повторяет чтение сетки после ошибки.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private Task RetrySlotsAsync(CancellationToken cancellationToken) =>
        _operation is not null
        && !_terminal
        && (_connectivity?.IsOnline ?? true)
            ? LoadSlotsCoreAsync(DateOnly.FromDateTime(SelectedDate), cancellationToken)
            : Task.CompletedTask;

    /// <summary>
    /// Выбирает слот; повторное нажатие на выбранный слот ничего не меняет.
    /// </summary>
    /// <param name="slot">Слот сетки.</param>
    [RelayCommand]
    private void SelectSlot(BarberSlotOption? slot)
    {
        if (slot is null || _terminal)
        {
            return;
        }

        foreach (var option in Slots)
        {
            option.IsSelected = ReferenceEquals(option, slot);
        }

        SelectedSlot = slot;
    }

    /// <summary>
    /// Применяет операцию в статусе <c>Conflict</c> и заполняет блоки экрана.
    /// </summary>
    /// <param name="operation">Конфликтная операция очереди.</param>
    /// <returns><c>true</c>, если payload разобран и состояние можно показывать.</returns>
    private bool ApplyOperation(OutboxOperation operation)
    {
        _operation = operation;
        _operationId = operation.Id;
        _terminal = false;
        _networkUnavailable = false;
        _cardLoaded = false;
        _newPrice = null;
        _priceChanged = false;
        _supportsTimeChange = false;
        _supportsRetryMine = false;
        _salonTimeZone = null;
        _createSalonTimeZoneId = null;
        _serverBooking = null;

        IsCreate = operation.Kind == OutboxOperationKind.CreateBooking;
        IsReschedule = operation.Kind == OutboxOperationKind.RescheduleBooking;
        ShowTerminal = false;
        TerminalText = string.Empty;
        ShowNewPrice = false;
        NewPriceText = string.Empty;
        ErrorMessage = null;
        MissingText = string.Empty;

        ResetAlternatives();
        ResetServer();

        var code = operation.Conflict?.Code ?? operation.LastErrorCode ?? string.Empty;

        if (IsCreate)
        {
            var payload = Deserialize<CreateBookingPayload>(operation.PayloadJson);

            if (payload is null || payload.RequestId == Guid.Empty)
            {
                return false;
            }

            _createPayload = payload;
            _reschedulePayload = null;
            _priceChanged = HasCode(code, ApiErrorCodes.Booking.CreatePriceChanged);
            _supportsTimeChange = true;
            _supportsRetryMine = false;

            BarberName = BookingOutboxText.BarberName(payload);
            ServiceName = BookingOutboxText.ServiceName(payload);
            SalonName = BookingOutboxText.SalonName(payload);
            _salonTimeZone = SalonClock.TryResolve(payload.SalonTimeZoneId);
            _createSalonTimeZoneId = payload.SalonTimeZoneId;
            MomentText = FormatMoment(payload.StartAt, _salonTimeZone);
            PriceText = payload.ExpectedPrice is { } price
                ? Loc.T("Предварительная цена: {0}", BarberText.Price(price))
                : Loc.T("Цена уточняется после подтверждения.");
            UpdateDateBounds(payload.SlotDate);
            YourMomentText = string.Empty;
        }
        else
        {
            var payload = Deserialize<RescheduleBookingPayload>(operation.PayloadJson);

            if (payload is null || payload.BookingId == Guid.Empty)
            {
                return false;
            }

            _reschedulePayload = payload;
            _createPayload = null;
            BarberName = string.Empty;
            ServiceName = string.Empty;
            SalonName = string.Empty;
            MomentText = string.Empty;
            PriceText = string.Empty;
            _supportsTimeChange = IsRescheduleTimeConflict(code);
            _supportsRetryMine = HasCode(code, ApiErrorCodes.Booking.UpdateConcurrencyConflict)
                && operation.Conflict?.CurrentUpdatedAt is not null;
            YourMomentText = FormatMoment(payload.StartAt, timeZone: null);
            UpdateDateBounds(payload.SlotDate);

            FillServerSnapshot(operation);
        }

        Description = BookingOutboxText.DescribeConflict(operation);
        IsMissing = false;

        if (IsReschedule)
        {
            ApplyRescheduleTerminal(operation, code);
        }

        NotifyActions();
        return true;
    }

    /// <summary>
    /// Загружает онлайн-данные, нужные для решения: карточку и слоты создания или слоты переноса.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task LoadContextAsync(CancellationToken cancellationToken)
    {
        if (_operation is null)
        {
            return;
        }

        if (!(_connectivity?.IsOnline ?? true))
        {
            _networkUnavailable = true;
            NotifyActions();
            return;
        }

        if (IsCreate && _createPayload is not null)
        {
            await LoadCreateCardAsync(_createPayload, cancellationToken);

            if (!_terminal
                && !_networkUnavailable
                && !cancellationToken.IsCancellationRequested)
            {
                await LoadSlotsCoreAsync(
                    DateOnly.FromDateTime(SelectedDate),
                    cancellationToken);
            }
        }
        else if (IsReschedule && _reschedulePayload is not null
            && _supportsTimeChange
            && !_terminal)
        {
            await LoadSlotsCoreAsync(DateOnly.FromDateTime(SelectedDate), cancellationToken);
        }

        NotifyActions();
    }

    /// <summary>
    /// Читает публичную карточку мастера: актуальную цену услуги и доступность салона.
    /// </summary>
    /// <param name="payload">Payload создания брони.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task LoadCreateCardAsync(
        CreateBookingPayload payload,
        CancellationToken cancellationToken)
    {
        try
        {
            var profile = await _searchApi.GetBarberProfileAsync(
                payload.BarberProfileId,
                cancellationToken);

            var service = (profile.Services ?? [])
                .FirstOrDefault(candidate => candidate.BarberServiceId == payload.BarberServiceId);
            var salon = (profile.Salons ?? [])
                .FirstOrDefault(candidate => candidate.SalonId == payload.SalonId);

            if (!profile.IsActive
                || service is null
                || !service.IsActive
                || salon is null)
            {
                ApplyTerminal(Loc.T("Эта услуга или салон больше недоступны."));
                return;
            }

            _cardLoaded = true;
            _networkUnavailable = false;

            // Названия не подменяются данными карточки: экран и новый payload сохраняют тот
            // снимок, который человек видел, а старый payload без названий показывает
            // нейтральные «Мастер»/«Услуга»/«Салон» вместо идентификаторов.
            _createSalonTimeZoneId = payload.SalonTimeZoneId ?? salon.TimeZoneId;
            _salonTimeZone = SalonClock.TryResolve(_createSalonTimeZoneId);
            UpdateDateBounds(payload.SlotDate);
            MomentText = FormatMoment(payload.StartAt, _salonTimeZone);

            // Сервер проверяет цену до слота, поэтому при priceChanged она почти наверняка
            // отличается; для остальных конфликтов показываем новую цену, только если она
            // успела измениться, и всё равно отправляем актуальную.
            if (_priceChanged || payload.ExpectedPrice != service.Price)
            {
                _newPrice = service.Price;
                NewPriceText = BarberText.Price(service.Price);
                ShowNewPrice = true;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (BarberSearchApiException exception) when (IsGone(exception))
        {
            ApplyTerminal(Loc.T("Эта услуга или салон больше недоступны."));
        }
        catch (BarberSearchApiException exception)
        {
            ErrorMessage = DescribeLoadError(exception, Loc.T("Не удалось создать запись."));
            _networkUnavailable = true;
        }
        catch (HttpRequestException)
        {
            _networkUnavailable = true;
        }
        catch (OperationCanceledException)
        {
            // Таймаут транспорта приходит отменой: для человека это отсутствие связи.
            _networkUnavailable = true;
        }
        catch (Exception)
        {
            ErrorMessage = Loc.T("Не удалось создать запись.");
        }
        finally
        {
            NotifyActions();
        }
    }

    /// <summary>
    /// Читает сетку слотов на салонную дату и заполняет коллекцию.
    /// </summary>
    /// <param name="day">Салонная дата запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task LoadSlotsCoreAsync(DateOnly day, CancellationToken cancellationToken)
    {
        if (_operation is null || (!IsCreate && !IsReschedule))
        {
            return;
        }

        if (!(_connectivity?.IsOnline ?? true))
        {
            _networkUnavailable = true;
            NotifyActions();
            return;
        }

        var generation = ++_slotsGeneration;

        IsLoadingSlots = true;
        SlotsError = null;
        Slots.Clear();
        SelectedSlot = null;
        IsDayLoaded = false;
        NotifySlotsState();

        try
        {
            BarberSlotsResponse response;

            if (IsCreate && _createPayload is not null)
            {
                response = await _searchApi.GetSlotsAsync(
                    _createPayload.BarberProfileId,
                    day,
                    _createPayload.HairServiceId,
                    _createPayload.SalonId,
                    cancellationToken);
            }
            else if (IsReschedule && _reschedulePayload is not null)
            {
                response = await _bookingsApi.GetRescheduleSlotsAsync(
                    _reschedulePayload.BookingId,
                    day,
                    cancellationToken);
            }
            else
            {
                return;
            }

            // Пока читали, дату сменили или конфликт стал терминальным: ответ не подменяет
            // более новый выбор.
            if (generation != _slotsGeneration || _terminal)
            {
                return;
            }

            _networkUnavailable = false;
            _slotsDate = day;
            _salonTimeZone = SalonClock.TryResolve(response.TimeZoneId) ?? _salonTimeZone;
            IsWorkingDay = response.IsWorkingDay;
            IsDayLoaded = true;

            var cutoff = _timeProvider.GetUtcNow() + StartTolerance;

            foreach (var slot in response.Slots ?? [])
            {
                if (slot.StartAt <= cutoff)
                {
                    continue;
                }

                Slots.Add(new BarberSlotOption(
                    slot.StartAt,
                    slot.EndAt,
                    SalonClock.FormatTimeRange(slot.StartAt, slot.EndAt, _salonTimeZone))
                {
                    SelectCommand = SelectSlotCommand,
                });
            }

            RefreshMoments();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (BarberSearchApiException exception) when (IsTerminalSlotsError(exception))
        {
            if (generation == _slotsGeneration && !_terminal)
            {
                ApplyTerminal(IsCreate
                    ? Loc.T("Эта услуга или салон больше недоступны.")
                    : RescheduleTerminalForSlots(exception));
            }
        }
        catch (BarberSearchApiException exception)
        {
            if (generation == _slotsGeneration && !_terminal)
            {
                SlotsError = DescribeLoadError(
                    exception,
                    Loc.T("Не удалось загрузить свободное время."));
            }
        }
        catch (HttpRequestException)
        {
            if (generation == _slotsGeneration && !_terminal)
            {
                _networkUnavailable = true;
            }
        }
        catch (OperationCanceledException)
        {
            // Таймаут транспорта приходит отменой: для человека это отсутствие связи.
            if (generation == _slotsGeneration && !_terminal)
            {
                _networkUnavailable = true;
            }
        }
        catch (Exception)
        {
            if (generation == _slotsGeneration && !_terminal)
            {
                SlotsError = Loc.T("Не удалось загрузить свободное время.");
            }
        }
        finally
        {
            if (generation == _slotsGeneration)
            {
                IsLoadingSlots = false;
                NotifySlotsState();
                NotifyActions();
            }
        }
    }

    /// <summary>
    /// Собирает payload создания с тем же <c>RequestId</c> через <see cref="OutboxOperations"/>.
    /// </summary>
    /// <param name="payload">Исходный payload операции либо <c>null</c>.</param>
    /// <returns>JSON payload либо <c>null</c>, если операция не подходит.</returns>
    private string? BuildCreatePayloadJson(CreateBookingPayload? payload)
    {
        if (payload is null)
        {
            return null;
        }

        var slotDate = SelectedSlot is null
            ? payload.SlotDate
            : _slotsDate ?? DateOnly.FromDateTime(SelectedDate);
        var startAt = SelectedSlot?.StartAt ?? payload.StartAt;

        // Фабрика создаёт новый RequestId; заменяем его исходным, иначе резолвер отвергнет
        // payload как чужой. Ключ идемпотентности живёт в строке очереди и здесь не участвует.
        var request = OutboxOperations.CreateBooking(
            payload.BarberProfileId,
            payload.BarberServiceId,
            payload.HairServiceId,
            payload.SalonId,
            slotDate,
            startAt,
            payload.CustomerNote,
            _newPrice ?? payload.ExpectedPrice,
            payload.BarberName,
            payload.ServiceName,
            payload.SalonName,
            _createSalonTimeZoneId ?? payload.SalonTimeZoneId);

        var built = Deserialize<CreateBookingPayload>(request.PayloadJson);

        return built is null
            ? null
            : Serialize(built with { RequestId = payload.RequestId });
    }

    /// <summary>
    /// Собирает payload переноса с выбранным слотом и версией из серверного снимка.
    /// </summary>
    /// <param name="payload">Исходный payload операции либо <c>null</c>.</param>
    /// <returns>JSON payload либо <c>null</c>, если операция не подходит.</returns>
    private string? BuildReschedulePayloadJson(RescheduleBookingPayload? payload)
    {
        if (payload is null || SelectedSlot is null)
        {
            return null;
        }

        // Версия берётся из снимка конфликта, если сервер её прислал; без снимка остаётся
        // версия, которую человек уже видел, — придумывать новую нельзя.
        var version = _operation?.Conflict?.CurrentUpdatedAt ?? payload.ExpectedUpdatedAt;
        var slotDate = _slotsDate ?? DateOnly.FromDateTime(SelectedDate);

        return OutboxOperations
            .RescheduleBooking(payload.BookingId, slotDate, SelectedSlot.StartAt, version)
            .PayloadJson;
    }

    /// <summary>
    /// Заполняет серверный блок переноса из <c>CurrentJson</c>.
    /// </summary>
    /// <param name="operation">Операция в конфликте.</param>
    private void FillServerSnapshot(OutboxOperation operation)
    {
        ResetServer();

        if (operation.Conflict?.CurrentDeleted == true)
        {
            ServerUnknownText = Loc.T("Запись не найдена.");
            return;
        }

        var booking = Deserialize<BookingResponse>(operation.Conflict?.CurrentJson);

        if (booking is null)
        {
            ServerUnknownText = Loc.T("Запись изменилась на сервере, пока приложение было без сети.");
            return;
        }

        _serverBooking = booking;
        HasServerSnapshot = true;
        ServerStatusText = BookingText.Status(booking.Status);
        ServerMomentText = booking.StartAt == default
            ? string.Empty
            : FormatMoment(booking.StartAt, _salonTimeZone);
        ServerPriceText = booking.Price > 0m
            ? BarberText.Price(booking.Price)
            : string.Empty;
    }

    /// <summary>
    /// Помечает перенос терминальным, если запись отменена, завершена или её нельзя двигать.
    /// </summary>
    /// <param name="operation">Операция в конфликте.</param>
    /// <param name="code">Публичный код конфликта.</param>
    private void ApplyRescheduleTerminal(OutboxOperation operation, string code)
    {
        if (operation.Conflict?.CurrentDeleted == true)
        {
            ApplyTerminal(Loc.T("Запись не найдена."));
            return;
        }

        if (_serverBooking is { Status: BookingStatus.Cancelled or BookingStatus.Completed or BookingStatus.NoShow })
        {
            ApplyTerminal(Loc.T("Запись больше нельзя перенести."));
            return;
        }

        if (HasCode(code, ApiErrorCodes.Booking.RescheduleStatus))
        {
            ApplyTerminal(Loc.T("Запись больше нельзя перенести."));
        }
    }

    /// <summary>
    /// Переводит экран в терминальное состояние: повтор и выбор времени больше недоступны.
    /// </summary>
    /// <param name="text">Пояснение для человека.</param>
    private void ApplyTerminal(string text)
    {
        _terminal = true;
        ShowTerminal = true;
        TerminalText = text;
        Slots.Clear();
        SelectedSlot = null;
        IsDayLoaded = false;
        IsLoadingSlots = false;
        SlotsError = null;
        NotifySlotsState();
        NotifyActions();
    }

    /// <summary>
    /// Показывает, что конфликта больше нет, и очищает данные операции.
    /// </summary>
    /// <param name="text">Текст состояния.</param>
    private void ApplyMissing(string text)
    {
        _operation = null;
        _createPayload = null;
        _reschedulePayload = null;
        _serverBooking = null;
        _terminal = false;
        _networkUnavailable = false;
        _cardLoaded = false;
        _newPrice = null;
        _priceChanged = false;
        _supportsTimeChange = false;
        _supportsRetryMine = false;

        IsCreate = false;
        IsReschedule = false;
        IsMissing = true;
        MissingText = text;
        ErrorMessage = null;
        Description = string.Empty;
        ShowTerminal = false;
        TerminalText = string.Empty;

        ResetAlternatives();
        ResetServer();
        NotifyActions();
    }

    /// <summary>
    /// Показывает, что конфликт уже решён в другом месте.
    /// </summary>
    private void ApplyResolved() => ApplyMissing(Loc.T("Конфликт уже решён."));

    /// <summary>
    /// Очищает коллекцию слотов и связанное состояние.
    /// </summary>
    private void ResetAlternatives()
    {
        Slots.Clear();
        SelectedSlot = null;
        AreAlternativesVisible = false;
        SlotsError = null;
        IsLoadingSlots = false;
        IsDayLoaded = false;
        IsWorkingDay = false;
        _slotsDate = null;
        NotifySlotsState();
    }

    /// <summary>
    /// Очищает серверный блок.
    /// </summary>
    private void ResetServer()
    {
        HasServerSnapshot = false;
        ServerStatusText = string.Empty;
        ServerMomentText = string.Empty;
        ServerPriceText = string.Empty;
        ServerUnknownText = string.Empty;
    }

    /// <summary>
    /// Пересчитывает границы дат в поясе салона и держит выбранную дату внутри окна.
    /// </summary>
    /// <param name="date">Дата по умолчанию.</param>
    private void UpdateDateBounds(DateOnly date)
    {
        var today = SalonClock.Today(_salonTimeZone, _timeProvider.GetUtcNow());

        MinimumDate = today.ToDateTime(TimeOnly.MinValue);
        MaximumDate = MinimumDate.AddDays(MaxDaysAhead);

        var target = date.ToDateTime(TimeOnly.MinValue);

        if (target < MinimumDate)
        {
            target = MinimumDate;
        }

        if (target > MaximumDate)
        {
            target = MaximumDate;
        }

        _isApplyingDate = true;

        try
        {
            SelectedDate = target;
        }
        finally
        {
            _isApplyingDate = false;
        }
    }

    /// <summary>
    /// Перечитывает моменты после того, как стал известен пояс салона.
    /// </summary>
    private void RefreshMoments()
    {
        if (_salonTimeZone is null)
        {
            return;
        }

        if (_createPayload is not null)
        {
            MomentText = FormatMoment(_createPayload.StartAt, _salonTimeZone);
        }

        if (_reschedulePayload is not null)
        {
            YourMomentText = FormatMoment(_reschedulePayload.StartAt, _salonTimeZone);
        }

        if (_serverBooking is not null && _serverBooking.StartAt != default)
        {
            ServerMomentText = FormatMoment(_serverBooking.StartAt, _salonTimeZone);
        }
    }

    /// <summary>
    /// Привязывает к дате изменение выбора: <c>DatePicker</c> меняет дату, экран читает сетку.
    /// </summary>
    /// <param name="value">Новая дата из <c>DatePicker</c>.</param>
    partial void OnSelectedDateChanged(DateTime value)
    {
        if (_isApplyingDate || IsLoading || _operation is null || _terminal)
        {
            return;
        }

        if (!CanChooseAnotherTime)
        {
            return;
        }

        _ = ChangeDateAsync(value);
    }

    /// <summary>
    /// Сообщает об изменении выбора слота: доступность кнопки записи зависит от него.
    /// </summary>
    /// <param name="value">Выбранный слот.</param>
    partial void OnSelectedSlotChanged(BarberSlotOption? value) => NotifyActions();

    /// <summary>
    /// Сообщает о начале и конце записи решения.
    /// </summary>
    /// <param name="value">Идёт запись.</param>
    partial void OnIsSubmittingChanged(bool value) => NotifyActions();

    /// <summary>
    /// Переходит на другую дату и читает сетку слотов.
    /// </summary>
    /// <param name="date">Выбранная дата.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task ChangeDateAsync(DateTime date, CancellationToken cancellationToken = default)
    {
        if (_operation is null || _terminal || IsLoading)
        {
            return;
        }

        if (!CanChooseAnotherTime)
        {
            return;
        }

        if (date < MinimumDate)
        {
            date = MinimumDate;
        }

        if (date > MaximumDate)
        {
            date = MaximumDate;
        }

        _isApplyingDate = true;

        try
        {
            SelectedDate = date;
        }
        finally
        {
            _isApplyingDate = false;
        }

        await LoadSlotsCoreAsync(DateOnly.FromDateTime(date), cancellationToken);
    }

    /// <summary>
    /// Поднимает уведомления о вычисляемых свойствах и доступности команд.
    /// </summary>
    private void NotifyActions()
    {
        OnPropertyChanged(nameof(ShowNetworkRequired));
        OnPropertyChanged(nameof(ShowChooseAnotherTimeAction));
        OnPropertyChanged(nameof(CanChooseAnotherTime));
        OnPropertyChanged(nameof(CanSubmitChange));
        OnPropertyChanged(nameof(CanRetryMine));
        OnPropertyChanged(nameof(CanKeepServer));
        OnPropertyChanged(nameof(SubmitText));
        OnPropertyChanged(nameof(KeepServerText));
        OnPropertyChanged(nameof(ShowServerUnknown));

        ChooseAnotherTimeCommand.NotifyCanExecuteChanged();
        SubmitChangeCommand.NotifyCanExecuteChanged();
        RetryMineCommand.NotifyCanExecuteChanged();
        KeepServerCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Поднимает уведомления о вычисляемых свойствах сетки.
    /// </summary>
    private void NotifySlotsState()
    {
        OnPropertyChanged(nameof(HasSlotsError));
        OnPropertyChanged(nameof(ShowEmptyDay));
        OnPropertyChanged(nameof(EmptyDayText));
    }

    /// <summary>
    /// Текст терминального состояния, когда сервер отказал в чтении слотов переноса.
    /// </summary>
    /// <param name="exception">Ответ API.</param>
    /// <returns>Пояснение для человека.</returns>
    private static string RescheduleTerminalForSlots(BarberSearchApiException exception) =>
        HasCode(exception.ErrorCodes, ApiErrorCodes.Booking.RescheduleStatus)
            ? Loc.T("Запись больше нельзя перенести.")
            : Loc.T("Запись не найдена.");

    /// <summary>
    /// Проверяет, что ответ означает исчезновение услуги, салона или мастера.
    /// </summary>
    /// <param name="exception">Ответ API.</param>
    /// <returns><c>true</c>, если ресурс больше недоступен.</returns>
    private static bool IsGone(BarberSearchApiException exception) =>
        exception.StatusCode == HttpStatusCode.NotFound
        || HasCode(exception.ErrorCodes, ApiErrorCodes.BarberProfile.NotFound)
        || HasCode(exception.ErrorCodes, ApiErrorCodes.BarberProfile.ServiceNotFound)
        || HasCode(exception.ErrorCodes, ApiErrorCodes.BarberProfile.FindSalonNotFound)
        || HasCode(exception.ErrorCodes, ApiErrorCodes.BarberProfile.SlotsNotFound);

    /// <summary>
    /// Проверяет, что ошибка чтения слотов терминальна и повтор бессмысленен.
    /// </summary>
    /// <param name="exception">Ответ API.</param>
    /// <returns><c>true</c>, если менять время уже нельзя.</returns>
    private bool IsTerminalSlotsError(BarberSearchApiException exception)
    {
        if (IsCreate)
        {
            return IsGone(exception);
        }

        return exception.StatusCode == HttpStatusCode.NotFound
            || HasCode(exception.ErrorCodes, ApiErrorCodes.Booking.RescheduleStatus)
            || HasCode(exception.ErrorCodes, ApiErrorCodes.Booking.NotFound);
    }

    /// <summary>
    /// Переводит ошибку чтения в текст, не показывая английский <c>detail</c>.
    /// </summary>
    /// <param name="exception">Ответ API.</param>
    /// <param name="fallback">Запасной текст для этого чтения.</param>
    /// <returns>Строка для человека.</returns>
    private static string DescribeLoadError(BarberSearchApiException exception, string fallback) =>
        exception.StatusCode switch
        {
            HttpStatusCode.TooManyRequests => Loc.T("Слишком много запросов. Подождите минуту и повторите."),
            HttpStatusCode.Unauthorized => Loc.T("Сессия истекла — войдите снова."),
            _ => fallback,
        };

    /// <summary>
    /// Проверяет код конфликта, при котором перенос можно поправить выбором времени.
    /// </summary>
    /// <param name="code">Публичный код.</param>
    /// <returns><c>true</c>, если выбор другого времени имеет смысл.</returns>
    private static bool IsRescheduleTimeConflict(string code) =>
        HasCode(code, ApiErrorCodes.Booking.RescheduleOverlap)
        || HasCode(code, ApiErrorCodes.Booking.RescheduleSlot)
        || HasCode(code, ApiErrorCodes.Booking.UpdateOverlap)
        || HasCode(code, ApiErrorCodes.Booking.UpdateConcurrencyConflict)
        || HasCode(code, ApiErrorCodes.Booking.RescheduleStartAtInPast)
        || HasCode(code, ApiErrorCodes.Booking.RescheduleStartAtTooFar);

    /// <summary>
    /// Проверяет наличие публичного кода.
    /// </summary>
    /// <param name="code">Код ответа.</param>
    /// <param name="expected">Ожидаемый код.</param>
    /// <returns><c>true</c>, если коды совпадают.</returns>
    private static bool HasCode(string code, string expected) =>
        string.Equals(code, expected, StringComparison.Ordinal);

    /// <summary>
    /// Проверяет наличие публичного кода в списке ответа.
    /// </summary>
    /// <param name="codes">Коды ответа.</param>
    /// <param name="expected">Ожидаемый код.</param>
    /// <returns><c>true</c>, если код есть.</returns>
    private static bool HasCode(IReadOnlyList<string> codes, string expected) =>
        codes.Contains(expected, StringComparer.Ordinal);

    /// <summary>
    /// Момент визита: в поясе салона, если он известен, иначе в поясе устройства.
    /// </summary>
    /// <param name="moment">Момент в UTC.</param>
    /// <param name="timeZone">Пояс салона либо <c>null</c>.</param>
    /// <returns>Дата и время для человека.</returns>
    private static string FormatMoment(DateTimeOffset moment, TimeZoneInfo? timeZone)
    {
        if (timeZone is not null)
        {
            return BookingText.Moment(moment, timeZone);
        }

        var local = moment.ToLocalTime();

        return Loc.T(
            "{0} в {1}",
            local.ToString("d MMMM yyyy", Loc.Culture),
            local.ToString("HH:mm", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Разбирает JSON тем же способом, что и API; битый или пустой — отсутствие данных.
    /// </summary>
    /// <typeparam name="T">Тип ответа или payload.</typeparam>
    /// <param name="json">JSON либо <c>null</c>.</param>
    /// <returns>Разобранное значение либо <c>null</c>.</returns>
    private static T? Deserialize<T>(string? json)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json, ApiJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Сериализует payload теми же настройками, что и остальные запросы API.
    /// </summary>
    /// <typeparam name="T">Тип payload.</typeparam>
    /// <param name="payload">Запись payload.</param>
    /// <returns>JSON строки.</returns>
    private static string Serialize<T>(T payload) =>
        JsonSerializer.Serialize(payload, ApiJson.Options);
}
