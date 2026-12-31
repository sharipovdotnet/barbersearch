using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Sync;

/// <summary>
/// Экран сравнения конфликта: серверный снимок, вариант пользователя и решение.
/// </summary>
/// <remarks>
/// <para>
/// Экран не выбирает за человека: он разбирает серверный <c>current</c> из снимка конфликта
/// и payload операции теми же настройками JSON, что и API, и показывает оба варианта. Решение
/// остаётся за человеком: «Оставить серверное» — обычное удаление операции из очереди,
/// «Повторить моё» и «Удалить всё равно» — повтор с версией из конфликта через
/// <see cref="IOutboxConflictResolver"/>, «Изменить» — переход в штатную форму.
/// </para>
/// <para>
/// Для отмены брони, которую сервер уже завершил или отметил неявкой, повтора нет: операция
/// уже не имеет смысла, поэтому доступно только «Оставить серверное». Для удаления отзыва
/// повтор называется «Удалить всё равно» и не дублируется «Повторить моё».
/// </para>
/// <para>
/// Виды брони этапа 4 решаются на отдельном экране с альтернативами. Если такой конфликт
/// всё же открыт здесь, экран не показывает общее сравнение и не предлагает «Оставить
/// серверное» или «Повторить моё»: он только ведёт на <c>booking-conflict</c> и не меняет
/// payload и статус операции.
/// </para>
/// <para>
/// Подтверждения и переходы — забота страницы: ViewModel поднимает
/// <see cref="CloseRequested"/> и <see cref="EditRequested"/>, а сама остаётся проверяемой
/// без MAUI. События очереди пересчитывают состояние только для своей операции.
/// </para>
/// </remarks>
public sealed partial class SyncConflictViewModel : ObservableObject
{
    private static string RetryFailedText => Loc.T("Изменение не отправлено из-за конфликта.");
    private static string KeepFailedText => Loc.T("Изменение не отправлено. Повторите попытку.");

    private readonly IOutbox _outbox;
    private readonly IOutboxConflictResolver _resolver;

    private OutboxOperation? _operation;
    private Guid? _operationId;

    /// <summary>
    /// Создаёт экран сравнения конфликта.
    /// </summary>
    /// <param name="outbox">Очередь операций: по ней читается операция и удаляется серверное.</param>
    /// <param name="resolver">Повтор и изменение конфликтной операции.</param>
    public SyncConflictViewModel(IOutbox outbox, IOutboxConflictResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(resolver);

        _outbox = outbox;
        _resolver = resolver;
    }

    /// <summary>
    /// Нажата «Изменить»: страница открывает штатную форму правки.
    /// </summary>
    public event EventHandler<SyncConflictEditRequest>? EditRequested;

    /// <summary>
    /// Конфликт разрешён или экран просят закрыть: страница возвращает предыдущий экран.
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Конфликт брони нужно решить на отдельном экране этапа 4.
    /// </summary>
    public event EventHandler<SyncConflictResolveRequest>? BookingConflictRequested;

    /// <summary>
    /// Поля серверного варианта: подпись и значение.
    /// </summary>
    public ObservableCollection<SyncConflictField> ServerFields { get; } = [];

    /// <summary>
    /// Поля пользовательского варианта: подпись и значение.
    /// </summary>
    public ObservableCollection<SyncConflictField> LocalFields { get; } = [];

    /// <summary>
    /// Идёт чтение операции.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    [NotifyPropertyChangedFor(nameof(ShowMissing))]
    [NotifyPropertyChangedFor(nameof(ShowConflict))]
    [NotifyPropertyChangedFor(nameof(ShowBookingRedirect))]
    [NotifyPropertyChangedFor(nameof(HasConflict))]
    private bool _isLoading = true;

    /// <summary>
    /// Конфликт отсутствует: операция удалена, уже решена или не найдена.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMissing))]
    [NotifyPropertyChangedFor(nameof(ShowConflict))]
    [NotifyPropertyChangedFor(nameof(ShowBookingRedirect))]
    [NotifyPropertyChangedFor(nameof(IsBookingConflict))]
    [NotifyPropertyChangedFor(nameof(BookingConflictLocation))]
    [NotifyPropertyChangedFor(nameof(HasConflict))]
    private bool _isMissing = true;

    /// <summary>
    /// Ошибка последнего действия; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    /// <summary>
    /// Название вида операции: «Отзыв», «Личные данные» или «Отмена записи».
    /// </summary>
    [ObservableProperty]
    private string _kindText = string.Empty;

    /// <summary>
    /// Объяснение конфликта из <see cref="OutboxText.DescribeConflict"/>.
    /// </summary>
    [ObservableProperty]
    private string _description = string.Empty;

    /// <summary>
    /// Пояснение серверного блока, когда отдельных полей нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasServerSummary))]
    private string? _serverSummary;

    /// <summary>
    /// Текст отзыва в серверном варианте.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasServerBody))]
    private string? _serverBody;

    /// <summary>
    /// Пояснение пользовательского блока, когда отдельных полей нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalSummary))]
    private string? _localSummary;

    /// <summary>
    /// Текст отзыва в пользовательском варианте.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalBody))]
    private string? _localBody;

    /// <summary>
    /// Есть действующий конфликт.
    /// </summary>
    public bool HasConflict => !IsMissing;

    /// <summary>
    /// Показывать индикатор чтения.
    /// </summary>
    public bool ShowLoading => IsLoading;

    /// <summary>
    /// Показывать сообщение об отсутствующем или уже решённом конфликте.
    /// </summary>
    public bool ShowMissing => IsMissing && !IsLoading;

    /// <summary>
    /// Показывать сравнение и кнопки решения.
    /// </summary>
    public bool ShowConflict => !IsMissing && !IsLoading && !IsBookingConflict;

    /// <summary>
    /// Показывать переход на отдельный экран решения конфликта брони.
    /// </summary>
    public bool ShowBookingRedirect => IsBookingConflict && !IsLoading;

    /// <summary>
    /// Конфликт относится к видам брони этапа 4 и решается на отдельном экране.
    /// </summary>
    public bool IsBookingConflict =>
        !IsMissing
        && _operation is
        {
            Kind: OutboxOperationKind.CreateBooking or OutboxOperationKind.RescheduleBooking,
        };

    /// <summary>
    /// Адрес экрана решения конфликта брони либо <c>null</c> для прежних видов.
    /// </summary>
    public string? BookingConflictLocation =>
        IsBookingConflict && _operationId is { } operationId && _operation is { } operation
            ? SyncConflictNavigation.Location(operationId, operation.Kind)
            : null;

    /// <summary>
    /// Есть ошибка последнего действия.
    /// </summary>
    public bool HasError => ErrorMessage is not null;

    /// <summary>
    /// Текст отсутствующего конфликта.
    /// </summary>
    public string MissingText { get; } = Loc.T("Нет изменений, требующих решения.");

    /// <summary>
    /// Показывать пояснение серверного блока.
    /// </summary>
    public bool HasServerSummary => !string.IsNullOrWhiteSpace(ServerSummary);

    /// <summary>
    /// Показывать текст отзыва серверного блока.
    /// </summary>
    public bool HasServerBody => !string.IsNullOrWhiteSpace(ServerBody);

    /// <summary>
    /// Показывать пояснение пользовательского блока.
    /// </summary>
    public bool HasLocalSummary => !string.IsNullOrWhiteSpace(LocalSummary);

    /// <summary>
    /// Показывать текст отзыва пользовательского блока.
    /// </summary>
    public bool HasLocalBody => !string.IsNullOrWhiteSpace(LocalBody);

    /// <summary>
    /// «Оставить серверное» доступно у любого существующего конфликта прежних видов.
    /// </summary>
    public bool CanKeepServer => !IsMissing && _operation is not null && !IsBookingConflict;

    /// <summary>
    /// «Повторить моё» доступно для правки отзыва и профиля с серверной версией.
    /// </summary>
    public bool CanRetryMine => CanRetryOrEdit;

    /// <summary>
    /// «Изменить» доступно для правки отзыва и профиля с серверной версией.
    /// </summary>
    public bool CanEdit => CanRetryOrEdit;

    /// <summary>
    /// «Удалить всё равно» доступно только для удаления отзыва с серверной версией.
    /// </summary>
    public bool CanDeleteAnyway =>
        !IsMissing
        && _operation is { } operation
        && operation.Kind == OutboxOperationKind.ReviewDelete
        && operation.Conflict?.CurrentUpdatedAt is not null;

    /// <summary>
    /// Переход на отдельный экран доступен только для конфликтов брони.
    /// </summary>
    public bool CanOpenBookingConflict => IsBookingConflict;

    /// <summary>
    /// Повтор и правка возможны только для операций, у которых есть ожидаемая версия.
    /// </summary>
    private bool CanRetryOrEdit =>
        !IsMissing
        && _operation is { } operation
        && operation.Kind is OutboxOperationKind.ReviewUpdate or OutboxOperationKind.ProfileUpdate
        && operation.Conflict?.CurrentUpdatedAt is not null;

    /// <summary>
    /// Читает операцию и строит сравнение.
    /// </summary>
    /// <param name="operationId">Идентификатор операции из маршрута.</param>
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

            var operation = operations?.FirstOrDefault(
                operation => operation.Id == operationId
                    && operation.Status == OutboxOperationStatus.Conflict);

            if (operation is null)
            {
                ApplyMissing();
                return;
            }

            ApplyOperation(operation);
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Пересчитывает состояние по событию очереди.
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
            ApplyMissing();
            return Task.CompletedTask;
        }

        if (e.Operation.Status == OutboxOperationStatus.Conflict)
        {
            ApplyOperation(e.Operation);
            return Task.CompletedTask;
        }

        ApplyMissing();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Оставляет серверное: удаляет конфликтную операцию из очереди.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand(CanExecute = nameof(CanKeepServer))]
    private async Task KeepServerAsync(CancellationToken cancellationToken)
    {
        if (_operationId is not { } operationId)
        {
            return;
        }

        if (_operation is { } kept && SyncConflictNavigation.IsBookingKind(kept.Kind))
        {
            // Бронь этапа 4 решается на своём экране: удаление здесь потеряло бы операцию.
            return;
        }

        ErrorMessage = null;

        bool deleted;

        try
        {
            deleted = await _outbox.DeleteAsync(operationId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            ErrorMessage = KeepFailedText;
            return;
        }

        if (!deleted)
        {
            ErrorMessage = KeepFailedText;
            return;
        }

        ApplyMissing();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Повторяет пользовательский вариант поверх серверной версии.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand(CanExecute = nameof(CanRetryMine))]
    private Task RetryMineAsync(CancellationToken cancellationToken) =>
        RetryOperationAsync(cancellationToken);

    /// <summary>
    /// Удаляет отзыв поверх серверной версии.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand(CanExecute = nameof(CanDeleteAnyway))]
    private Task DeleteAnywayAsync(CancellationToken cancellationToken) =>
        RetryOperationAsync(cancellationToken);

    /// <summary>
    /// Открывает штатную форму правки для операции.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Edit()
    {
        if (_operationId is { } operationId
            && _operation is { } operation
            && !SyncConflictNavigation.IsBookingKind(operation.Kind))
        {
            EditRequested?.Invoke(
                this,
                new SyncConflictEditRequest(operationId, operation.Kind));
        }
    }

    /// <summary>
    /// Открывает экран решения конфликта брони этапа 4.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenBookingConflict))]
    private void OpenBookingConflict()
    {
        if (_operationId is { } operationId
            && _operation is { } operation
            && SyncConflictNavigation.IsBookingKind(operation.Kind))
        {
            BookingConflictRequested?.Invoke(
                this,
                new SyncConflictResolveRequest(
                    operationId,
                    operation.Kind,
                    SyncConflictNavigation.Location(operationId, operation.Kind)));
        }
    }

    /// <summary>
    /// Просит страницу закрыться.
    /// </summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Повторяет операцию через резолвер и закрывает экран при успехе.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RetryOperationAsync(CancellationToken cancellationToken)
    {
        if (_operationId is not { } operationId)
        {
            return;
        }

        if (_operation is { } retried && SyncConflictNavigation.IsBookingKind(retried.Kind))
        {
            // Виды брони не повторяются из общего сравнения: это сделает booking-conflict.
            return;
        }

        ErrorMessage = null;

        bool resolved;

        try
        {
            resolved = await _resolver.RetryMineAsync(operationId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            ErrorMessage = RetryFailedText;
            return;
        }

        if (!resolved)
        {
            ErrorMessage = RetryFailedText;
            return;
        }

        ApplyMissing();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Применяет операцию и заполняет блоки сравнения.
    /// </summary>
    /// <param name="operation">Конфликтная операция.</param>
    private void ApplyOperation(OutboxOperation operation)
    {
        _operation = operation;
        _operationId = operation.Id;

        ErrorMessage = null;
        KindText = SyncConflictItem.KindLabel(operation.Kind);
        Description = SyncConflictNavigation.IsBookingKind(operation.Kind)
            ? BookingOutboxText.DescribeConflict(operation)
            : OutboxText.DescribeConflict(operation);
        IsMissing = false;

        ServerFields.Clear();
        LocalFields.Clear();
        ServerSummary = null;
        ServerBody = null;
        LocalSummary = null;
        LocalBody = null;

        // Виды брони не разбирают общий снимок: их payload и альтернативы показывает
        // booking-conflict, а этот экран только безопасно ведёт на него.
        if (!SyncConflictNavigation.IsBookingKind(operation.Kind))
        {
            FillServer(operation, operation.Conflict);
            FillLocal(operation);
        }

        NotifyCommands();
    }

    /// <summary>
    /// Показывает состояние «конфликта больше нет».
    /// </summary>
    private void ApplyMissing()
    {
        _operation = null;

        ErrorMessage = null;
        KindText = string.Empty;
        Description = string.Empty;
        ServerFields.Clear();
        LocalFields.Clear();
        ServerSummary = null;
        ServerBody = null;
        LocalSummary = null;
        LocalBody = null;
        IsMissing = true;

        NotifyCommands();
    }

    /// <summary>
    /// Заполняет серверный блок по виду ресурса.
    /// </summary>
    /// <param name="operation">Операция очереди.</param>
    /// <param name="conflict">Снимок конфликта либо <c>null</c>.</param>
    private void FillServer(OutboxOperation operation, OutboxConflict? conflict)
    {
        var snapshot = SnapshotFor(operation.Kind, conflict?.Resource);

        if (conflict?.CurrentDeleted == true)
        {
            ServerSummary = DeletedSummary(snapshot);
            return;
        }

        var json = conflict?.CurrentJson;

        if (string.IsNullOrWhiteSpace(json))
        {
            ServerSummary = GenericConflictText;
            return;
        }

        switch (snapshot)
        {
            case SnapshotKind.Review:
            {
                var review = Deserialize<MyReviewResponse>(json);

                if (review is null)
                {
                    ServerSummary = GenericConflictText;
                    return;
                }

                ServerFields.Add(new SyncConflictField(
                    Loc.T("Оценка"),
                    ReviewText.Rating(review.Rating)));
                ServerBody = ReviewText.Body(review.Text);
                return;
            }

            case SnapshotKind.Profile:
            {
                var profile = Deserialize<MyProfileResponse>(json);

                if (profile is null)
                {
                    ServerSummary = GenericConflictText;
                    return;
                }

                ServerFields.Add(new SyncConflictField(Loc.T("Имя"), profile.FirstName));
                ServerFields.Add(new SyncConflictField(Loc.T("Фамилия"), profile.LastName));
                ServerFields.Add(new SyncConflictField(
                    Loc.T("Телефон"),
                    ValueOrNotSpecified(profile.PhoneNumber)));
                ServerFields.Add(new SyncConflictField(
                    Loc.T("Аватар"),
                    ValueOrNotSpecified(profile.AvatarUrl)));
                ServerFields.Add(new SyncConflictField(
                    Loc.T("Telegram"),
                    ValueOrNotSpecified(profile.TelegramUsername)));
                ServerFields.Add(new SyncConflictField(
                    Loc.T("Max"),
                    ValueOrNotSpecified(profile.MaxUsername)));
                return;
            }

            case SnapshotKind.Booking:
            {
                var booking = Deserialize<BookingResponse>(json);

                if (booking is null)
                {
                    ServerSummary = GenericConflictText;
                    return;
                }

                ServerFields.Add(new SyncConflictField(
                    Loc.T("Запись"),
                    BookingText.Status(booking.Status)));

                if (booking.StartAt != default)
                {
                    ServerFields.Add(new SyncConflictField(
                        Loc.T("Дата"),
                        FormatMoment(booking.StartAt)));
                }

                if (booking.Price > 0m)
                {
                    ServerFields.Add(new SyncConflictField(
                        Loc.T("Цена"),
                        BarberText.Price(booking.Price)));
                }

                return;
            }

            default:
                ServerSummary = GenericConflictText;
                return;
        }
    }

    /// <summary>
    /// Заполняет пользовательский блок из payload операции.
    /// </summary>
    /// <param name="operation">Операция очереди.</param>
    private void FillLocal(OutboxOperation operation)
    {
        switch (operation.Kind)
        {
            case OutboxOperationKind.ReviewUpdate:
            {
                var payload = Deserialize<ReviewUpdatePayload>(operation.PayloadJson);

                if (payload is null)
                {
                    LocalSummary = GenericConflictText;
                    return;
                }

                LocalFields.Add(new SyncConflictField(
                    Loc.T("Оценка"),
                    ReviewText.Rating(payload.Rating)));
                LocalBody = ReviewText.Body(payload.Text);
                return;
            }

            case OutboxOperationKind.ReviewDelete:
                LocalSummary = Loc.T("Удалить отзыв");
                return;

            case OutboxOperationKind.ProfileUpdate:
            {
                var payload = Deserialize<ProfileUpdatePayload>(operation.PayloadJson);

                if (payload is null)
                {
                    LocalSummary = GenericConflictText;
                    return;
                }

                LocalFields.Add(new SyncConflictField(Loc.T("Имя"), payload.FirstName));
                LocalFields.Add(new SyncConflictField(Loc.T("Фамилия"), payload.LastName));
                LocalFields.Add(new SyncConflictField(
                    Loc.T("Телефон"),
                    ValueOrNotSpecified(payload.PhoneNumber)));

                if (payload.TelegramUsername is not null)
                {
                    LocalFields.Add(new SyncConflictField(
                        Loc.T("Telegram"),
                        ValueOrNotSpecified(payload.TelegramUsername)));
                }

                if (payload.MaxUsername is not null)
                {
                    LocalFields.Add(new SyncConflictField(
                        Loc.T("Max"),
                        ValueOrNotSpecified(payload.MaxUsername)));
                }

                return;
            }

            case OutboxOperationKind.BookingCancel:
                LocalSummary = Loc.T("Отмена записи");
                return;

            default:
                LocalSummary = GenericConflictText;
                return;
        }
    }

    /// <summary>
    /// Определяет формулу серверного снимка по виду операции, а для неизвестного вида — по имени
    /// ресурса из <c>current</c>.
    /// </summary>
    /// <param name="kind">Вид операции.</param>
    /// <param name="resource">Имя ресурса из снимка либо <c>null</c>.</param>
    /// <returns>Каким DTO разбирать <c>data</c>.</returns>
    private static SnapshotKind SnapshotFor(OutboxOperationKind kind, string? resource) => kind switch
    {
        OutboxOperationKind.ReviewUpdate or OutboxOperationKind.ReviewDelete => SnapshotKind.Review,
        OutboxOperationKind.ProfileUpdate => SnapshotKind.Profile,
        OutboxOperationKind.BookingCancel => SnapshotKind.Booking,
        _ => resource?.ToLowerInvariant() switch
        {
            "reviews" => SnapshotKind.Review,
            "profile" => SnapshotKind.Profile,
            "bookings" => SnapshotKind.Booking,
            _ => SnapshotKind.None,
        },
    };

    /// <summary>
    /// Текст серверного блока для удалённой сущности.
    /// </summary>
    /// <param name="snapshot">Форма ресурса.</param>
    /// <returns>Строка для человека.</returns>
    private static string DeletedSummary(SnapshotKind snapshot) => snapshot switch
    {
        SnapshotKind.Review => Loc.T("Отзыв больше не существует."),
        SnapshotKind.Profile => Loc.T("Профиль больше не существует. Обновите список."),
        SnapshotKind.Booking => Loc.T("Запись не найдена."),
        _ => GenericConflictText,
    };

    /// <summary>
    /// Разбирает JSON тем же способом, что и API; битый снимок — отсутствие данных, а не падение.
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
    /// Значение поля либо «Не указан».
    /// </summary>
    /// <param name="value">Значение поля.</param>
    /// <returns>Значение без краёв либо подпись пустого поля.</returns>
    private static string ValueOrNotSpecified(string? value) =>
        string.IsNullOrWhiteSpace(value) ? Loc.T("Не указан") : value.Trim();

    /// <summary>
    /// Момент визита в поясе устройства: «15 ноября 2026 в 18:30».
    /// </summary>
    /// <param name="moment">Момент в UTC.</param>
    /// <returns>Дата и время для человека.</returns>
    private static string FormatMoment(DateTimeOffset moment)
    {
        var local = moment.ToLocalTime();

        return Loc.T(
            "{0} в {1}",
            local.ToString("d MMMM yyyy", Loc.Culture),
            local.ToString("HH:mm", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Поднимает уведомления о доступности команд решения.
    /// </summary>
    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(IsBookingConflict));
        OnPropertyChanged(nameof(BookingConflictLocation));
        OnPropertyChanged(nameof(ShowBookingRedirect));
        OnPropertyChanged(nameof(ShowConflict));
        OnPropertyChanged(nameof(CanOpenBookingConflict));
        OnPropertyChanged(nameof(CanKeepServer));
        OnPropertyChanged(nameof(CanRetryMine));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanDeleteAnyway));

        KeepServerCommand.NotifyCanExecuteChanged();
        RetryMineCommand.NotifyCanExecuteChanged();
        EditCommand.NotifyCanExecuteChanged();
        DeleteAnywayCommand.NotifyCanExecuteChanged();
        OpenBookingConflictCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Общая подпись неопределённого конфликта.
    /// </summary>
    private static string GenericConflictText =>
        Loc.T("Есть изменения, которые требуют решения.");

    /// <summary>
    /// Форма серверного снимка, которую умеет разбирать экран.
    /// </summary>
    private enum SnapshotKind
    {
        /// <summary>Ресурс неизвестен.</summary>
        None,

        /// <summary>Отзыв: <c>MyReviewResponse</c>.</summary>
        Review,

        /// <summary>Профиль: <c>MyProfileResponse</c>.</summary>
        Profile,

        /// <summary>Бронь: <c>BookingResponse</c>.</summary>
        Booking,
    }
}

/// <summary>
/// Поле сравнения: подпись и значение.
/// </summary>
/// <param name="Label">Подпись поля.</param>
/// <param name="Value">Значение поля.</param>
public sealed record SyncConflictField(string Label, string Value);

/// <summary>
/// Запрос странице открыть штатную форму для конфликтной операции.
/// </summary>
/// <param name="OperationId">Идентификатор операции outbox.</param>
/// <param name="Kind">Вид операции — по нему страница выбирает форму.</param>
public sealed record SyncConflictEditRequest(Guid OperationId, OutboxOperationKind Kind);
