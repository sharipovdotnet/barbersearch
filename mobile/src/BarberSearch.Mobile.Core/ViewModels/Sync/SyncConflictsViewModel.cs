using System.Collections.ObjectModel;
using System.Globalization;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Sync;

/// <summary>
/// Экран списка конфликтов outbox: операции, которым нужно решение человека.
/// </summary>
/// <remarks>
/// <para>
/// Строки берутся из <see cref="IOutbox.GetOperationsAsync"/> и фильтруются по статусу
/// <see cref="OutboxOperationStatus.Conflict"/>. Остальные статусы экрану не принадлежат:
/// ожидающие операции показывают экраны-источники, а хаб «Профиля» считает только конфликты.
/// </para>
/// <para>
/// Список ничего не решает сам: кнопка «Решить» только поднимает
/// <see cref="ResolveRequested"/> с адресом экрана решения, а страница его открывает.
/// Виды брони этапа 4 ведут на отдельный экран <c>booking-conflict</c>, прежние виды — на
/// сравнение этапа 3. Событие очереди пересчитывает строки целиком: конфликт мог появиться,
/// исчезнуть после решения или смениться после повтора, и частичное обновление строки здесь
/// ничего не выигрывает.
/// </para>
/// <para>
/// Сбой хранилища не роняет экран: <see cref="IOutbox"/> и сам возвращает пустой список при
/// сбое, а исключение неожиданного хранилища-двойника превращается в пустое состояние.
/// Уже показанные строки при тихом пересчёте по событию не стираются.
/// </para>
/// </remarks>
public sealed partial class SyncConflictsViewModel : ObservableObject
{
    private readonly IOutbox _outbox;

    /// <summary>
    /// Создаёт экран списка конфликтов.
    /// </summary>
    /// <param name="outbox">Очередь операций текущего пользователя.</param>
    public SyncConflictsViewModel(IOutbox outbox)
    {
        ArgumentNullException.ThrowIfNull(outbox);

        _outbox = outbox;
    }

    /// <summary>
    /// Нажата «Решить» у строки: страница открывает экран решения по адресу из запроса.
    /// </summary>
    public event EventHandler<SyncConflictResolveRequest>? ResolveRequested;

    /// <summary>
    /// Строки конфликтных операций в порядке убывания момента постановки.
    /// </summary>
    public ObservableCollection<SyncConflictItem> Items { get; } = [];

    /// <summary>
    /// Текст пустого состояния.
    /// </summary>
    public string EmptyText { get; } = Loc.T("Нет изменений, требующих решения.");

    /// <summary>
    /// Число конфликтных операций на экране.
    /// </summary>
    public int Count => Items.Count;

    /// <summary>
    /// Есть ли строки.
    /// </summary>
    public bool HasItems => Items.Count > 0;

    /// <summary>
    /// Идёт первая загрузка.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _isLoading;

    /// <summary>
    /// Список уже читался: пустое состояние показывается только после ответа хранилища.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _hasLoaded;

    /// <summary>
    /// Показывать индикатор первой загрузки.
    /// </summary>
    public bool ShowLoading => IsLoading && !HasLoaded;

    /// <summary>
    /// Показывать карточки конфликтов.
    /// </summary>
    public bool ShowList => HasLoaded && HasItems;

    /// <summary>
    /// Показывать пустое состояние: загрузка закончилась, конфликтов нет.
    /// </summary>
    public bool ShowEmptyState => HasLoaded && !IsLoading && !HasItems;

    /// <summary>
    /// Читает конфликты при появлении экрана.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await LoadAsync(showLoading: !HasLoaded, cancellationToken);
    }

    /// <summary>
    /// Пересчитывает список после изменения очереди.
    /// </summary>
    /// <param name="e">Что изменилось в очереди.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnOutboxChangedAsync(
        OutboxChangedEventArgs e,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(e);

        await LoadAsync(showLoading: false, cancellationToken);
    }

    /// <summary>
    /// Просит страницу открыть экран решения для строки.
    /// </summary>
    /// <param name="item">Строка списка.</param>
    [RelayCommand]
    private void Resolve(SyncConflictItem? item)
    {
        if (item is null)
        {
            return;
        }

        ResolveRequested?.Invoke(
            this,
            new SyncConflictResolveRequest(item.OperationId, item.Kind, item.Location));
    }

    /// <summary>
    /// Читает очередь и заменяет строки конфликтами.
    /// </summary>
    /// <param name="showLoading">Показать индикатор первой загрузки.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task LoadAsync(bool showLoading, CancellationToken cancellationToken)
    {
        if (showLoading)
        {
            IsLoading = true;
        }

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
        finally
        {
            if (showLoading)
            {
                IsLoading = false;
            }
        }

        if (operations is null)
        {
            // Тихий пересчёт по событию не стирает уже показанные строки: последний удачный
            // ответ остаётся на экране, а следующее событие попробует прочитать очередь снова.
            if (showLoading)
            {
                Items.Clear();
                NotifyItemsChanged();
            }

            HasLoaded = true;
            return;
        }

        Items.Clear();

        foreach (var operation in operations
                     .Where(operation => operation.Status == OutboxOperationStatus.Conflict)
                     .OrderByDescending(operation => operation.CreatedAt)
                     .ThenBy(operation => operation.Id))
        {
            Items.Add(new SyncConflictItem(operation));
        }

        HasLoaded = true;
        NotifyItemsChanged();
    }

    /// <summary>
    /// Сообщает привязкам об изменении числа и видимости строк.
    /// </summary>
    private void NotifyItemsChanged()
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowEmptyState));
    }
}

/// <summary>
/// Строка списка конфликтов: вид операции, время постановки и краткое объяснение.
/// </summary>
/// <remarks>
/// Строка неизменяемая: она собирается из снимка операции на момент чтения очереди. Экран
/// сравнения не получает её и перечитывает операцию сам — так между списком и деталью не
/// возникает второго источника правды.
/// </remarks>
public sealed class SyncConflictItem
{
    /// <summary>
    /// Создаёт строку из конфликтной операции.
    /// </summary>
    /// <param name="operation">Операция в статусе <c>Conflict</c>.</param>
    public SyncConflictItem(OutboxOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        OperationId = operation.Id;
        Kind = operation.Kind;
        IsBookingKind = SyncConflictNavigation.IsBookingKind(operation.Kind);
        KindText = KindLabel(operation.Kind);
        CreatedAt = operation.CreatedAt;
        CreatedAtText = operation.CreatedAt
            .ToLocalTime()
            .ToString("d MMM HH:mm", Loc.Culture);
        Description = IsBookingKind
            ? BookingOutboxText.DescribeConflict(operation)
            : OutboxText.DescribeConflict(operation);
        StatusText = IsBookingKind
            ? BookingOutboxText.Status(operation)
            : OutboxText.Status(operation.Status);
        EntityText = EntityLabel(operation);
        Location = SyncConflictNavigation.Location(operation.Id, operation.Kind);
    }

    /// <summary>
    /// Идентификатор операции — по нему открывается сравнение.
    /// </summary>
    public Guid OperationId { get; }

    /// <summary>
    /// Вид операции.
    /// </summary>
    public OutboxOperationKind Kind { get; }

    /// <summary>
    /// Человеческое название вида: «Отзыв», «Личные данные», «Отмена записи»,
    /// «Создание записи» или «Перенос записи».
    /// </summary>
    public string KindText { get; }

    /// <summary>
    /// Вид относится к офлайн-брони этапа 4 и решается на отдельном экране.
    /// </summary>
    public bool IsBookingKind { get; }

    /// <summary>
    /// Момент постановки в очередь.
    /// </summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// Момент постановки строкой: «2 дек. 14:30» в культуре выбранного языка.
    /// </summary>
    public string CreatedAtText { get; }

    /// <summary>
    /// Краткое объяснение конфликта из <see cref="OutboxText.DescribeConflict"/> либо
    /// <see cref="BookingOutboxText.DescribeConflict"/> для видов брони.
    /// </summary>
    public string Description { get; }

    /// <summary>
    /// Подпись статуса: «Нужно решить».
    /// </summary>
    public string StatusText { get; }

    /// <summary>
    /// Нейтральная подпись сущности для видов брони: услуга и салон либо новое время переноса.
    /// У прежних видов пуста, поэтому строка этапа 3 не меняется.
    /// </summary>
    public string EntityText { get; }

    /// <summary>
    /// Показывать подпись сущности: она есть только у видов брони.
    /// </summary>
    public bool HasEntityText => !string.IsNullOrEmpty(EntityText);

    /// <summary>
    /// Адрес экрана решения: <c>booking-conflict?id=…</c> для брони и
    /// <c>sync-conflict?id=…</c> для прежних видов.
    /// </summary>
    public string Location { get; }

    /// <summary>
    /// Название вида операции для карточки и экрана сравнения.
    /// </summary>
    /// <param name="kind">Вид операции.</param>
    /// <returns>Русская строка-ключ каталога для известного вида.</returns>
    public static string KindLabel(OutboxOperationKind kind) => kind switch
    {
        OutboxOperationKind.ReviewUpdate or OutboxOperationKind.ReviewDelete =>
            Loc.T("Отзыв"),
        OutboxOperationKind.ProfileUpdate => Loc.T("Личные данные"),
        OutboxOperationKind.BookingCancel => Loc.T("Отмена записи"),
        OutboxOperationKind.CreateBooking => Loc.T("Создание записи"),
        OutboxOperationKind.RescheduleBooking => Loc.T("Перенос записи"),
        _ => Loc.T("Есть изменения, которые требуют решения."),
    };

    /// <summary>
    /// Подпись сущности для видов брони без сырых идентификаторов.
    /// </summary>
    /// <param name="operation">Операция очереди.</param>
    /// <returns>
    /// Для создания — «Услуга · Салон» с публичными названиями из payload, для переноса —
    /// «Запись · новое время»; при старом или битом payload показывается нейтральный запасной
    /// текст.
    /// </returns>
    private static string EntityLabel(OutboxOperation operation)
    {
        switch (operation.Kind)
        {
            case OutboxOperationKind.CreateBooking:
            {
                CreateBookingPayload? payload = BookingSlotOverlay.TryReadCreateBooking(
                    operation,
                    out var create)
                    ? create
                    : null;

                return Loc.T(
                    "{0} · {1}",
                    BookingOutboxText.ServiceName(payload),
                    BookingOutboxText.SalonName(payload));
            }

            case OutboxOperationKind.RescheduleBooking:
            {
                if (!BookingSlotOverlay.TryReadRescheduleBooking(operation, out var reschedule)
                    || reschedule.StartAt == default)
                {
                    return Loc.T("Запись");
                }

                var local = reschedule.StartAt.ToLocalTime();

                return Loc.T(
                    "{0} · {1}",
                    Loc.T("Запись"),
                    Loc.T(
                        "{0} в {1}",
                        local.ToString("d MMMM yyyy", Loc.Culture),
                        local.ToString("HH:mm", CultureInfo.InvariantCulture)));
            }

            default:
                return string.Empty;
        }
    }
}

/// <summary>
/// Запрос странице открыть экран решения конфликта.
/// </summary>
/// <param name="OperationId">Идентификатор операции outbox.</param>
/// <param name="Kind">Вид операции.</param>
/// <param name="Location">Адрес экрана решения для этого вида.</param>
public sealed record SyncConflictResolveRequest(
    Guid OperationId,
    OutboxOperationKind Kind,
    string Location);

/// <summary>
/// Выбор экрана решения конфликта: прежние виды остаются на сравнении этапа 3, а офлайн-бронь
/// этапа 4 открывается на отдельном экране с альтернативами.
/// </summary>
/// <remarks>
/// Оба экрана и ViewModel'и — в этом же наборе этапа 4, поэтому константы маршрутов берутся из
/// <see cref="OfflineRoutes"/> и <see cref="SyncRoutes"/>, а не дублируются строками.
/// </remarks>
public static class SyncConflictNavigation
{
    /// <summary>
    /// Относится ли вид операции к офлайн-брони этапа 4.
    /// </summary>
    /// <param name="kind">Вид операции.</param>
    /// <returns><c>true</c> для <c>CreateBooking</c> и <c>RescheduleBooking</c>.</returns>
    public static bool IsBookingKind(OutboxOperationKind kind) =>
        kind is OutboxOperationKind.CreateBooking or OutboxOperationKind.RescheduleBooking;

    /// <summary>
    /// Собирает адрес экрана решения для операции.
    /// </summary>
    /// <param name="operationId">Идентификатор операции outbox.</param>
    /// <param name="kind">Вид операции.</param>
    /// <returns>
    /// <c>booking-conflict?id=…</c> для видов брони либо <c>sync-conflict?id=…</c> для прежних.
    /// </returns>
    public static string Location(Guid operationId, OutboxOperationKind kind) =>
        IsBookingKind(kind)
            ? string.Concat(
                OfflineRoutes.BookingConflict,
                "?",
                OfflineRoutes.BookingConflictQuery,
                "=",
                operationId.ToString("D"))
            : SyncRoutes.ConflictLocation(operationId);
}
