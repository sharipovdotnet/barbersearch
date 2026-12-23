using System.Collections.ObjectModel;
using BarberSearch.Mobile.Core.Localization;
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
/// <see cref="ResolveRequested"/>, а страница открывает экран сравнения. Событие очереди
/// пересчитывает строки целиком: конфликт мог появиться, исчезнуть после решения или
/// смениться после повтора, и частичное обновление строки здесь ничего не выигрывает.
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
    /// Нажата «Решить» у строки: страница открывает экран сравнения.
    /// </summary>
    public event EventHandler<Guid>? ResolveRequested;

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
    /// Просит страницу открыть сравнение для строки.
    /// </summary>
    /// <param name="item">Строка списка.</param>
    [RelayCommand]
    private void Resolve(SyncConflictItem? item)
    {
        if (item is null)
        {
            return;
        }

        ResolveRequested?.Invoke(this, item.OperationId);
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
        KindText = KindLabel(operation.Kind);
        CreatedAt = operation.CreatedAt;
        CreatedAtText = operation.CreatedAt
            .ToLocalTime()
            .ToString("d MMM HH:mm", Loc.Culture);
        Description = OutboxText.DescribeConflict(operation);
        StatusText = OutboxText.Status(operation.Status);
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
    /// Человеческое название вида: «Отзыв», «Личные данные» или «Отмена записи».
    /// </summary>
    public string KindText { get; }

    /// <summary>
    /// Момент постановки в очередь.
    /// </summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// Момент постановки строкой: «2 дек. 14:30» в культуре выбранного языка.
    /// </summary>
    public string CreatedAtText { get; }

    /// <summary>
    /// Краткое объяснение конфликта из <see cref="OutboxText.DescribeConflict"/>.
    /// </summary>
    public string Description { get; }

    /// <summary>
    /// Подпись статуса: «Нужно решить».
    /// </summary>
    public string StatusText { get; }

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
        _ => Loc.T("Есть изменения, которые требуют решения."),
    };
}
