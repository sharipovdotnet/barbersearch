using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Media;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Экран состояния локальных данных и офлайн-режима.
/// </summary>
/// <remarks>
/// <para>
/// Показывает только агрегаты: состояние локальных баз, счётчики очереди по статусам, размеры
/// медиа-кэша и счётчики процесса. Ни очередь, ни медиа-кэш не раскрывают здесь payload, URL,
/// идентификаторы операций/брони/владельца, имена и тексты. Последний публичный код ошибки
/// берётся из строки очереди и дополнительно проверяется на безопасный формат.
/// </para>
/// <para>
/// Сброс локальных данных — отложенный: команда лишь ставит флаг, а удаление баз и ключа
/// выполняет следующая инициализация до открытия сторов. Медиа-кэш не входит в SQLite и
/// очищается сразу; сессия и обычный кэш при этом не трогаются, поэтому вход сохраняется.
/// </para>
/// <para>
/// Все зависимости необязательны и стоят последними: экран собирается и в старых составах, где
/// ещё нет медиа-кэша, диагностики или сброса. Без зависимости соответствующая секция показывает
/// безопасное пустое состояние, а не падает.
/// </para>
/// </remarks>
public sealed partial class OfflineStatusViewModel : ObservableObject
{
    private readonly ILocalDataInitializer? _localData;
    private readonly IOutbox? _outbox;
    private readonly IMediaCache? _mediaCache;
    private readonly OfflineMetrics? _metrics;
    private readonly LocalDataResetService? _resetService;

    /// <summary>
    /// Последний снимок счётчиков процесса, если диагностика уже доступна.
    /// </summary>
    private OfflineMetricsSnapshot? _metricsSnapshot;

    /// <summary>
    /// Создаёт экран состояния локальных данных.
    /// </summary>
    /// <param name="localData">
    /// Инициализатор локальных баз — источник состояния; <c>null</c> — состояние неизвестно,
    /// экран остаётся в <c>Migrating</c> и не обещает офлайн-режим.
    /// </param>
    /// <param name="outbox">
    /// Очередь текущего владельца для счётчиков по статусам; <c>null</c> — очередь не читается.
    /// </param>
    /// <param name="mediaCache">
    /// Медиа-кэш устройства для размеров и счётчиков; <c>null</c> — секция пустая.
    /// </param>
    /// <param name="metrics">
    /// Счётчики процесса; <c>null</c> — процессные агрегаты недоступны.
    /// </param>
    /// <param name="resetService">
    /// Сервис отложенного сброса; <c>null</c> — кнопки сброса нет.
    /// </param>
    public OfflineStatusViewModel(
        ILocalDataInitializer? localData = null,
        IOutbox? outbox = null,
        IMediaCache? mediaCache = null,
        OfflineMetrics? metrics = null,
        LocalDataResetService? resetService = null)
    {
        _localData = localData;
        _outbox = outbox;
        _mediaCache = mediaCache;
        _metrics = metrics;
        _resetService = resetService;
    }

    /// <summary>
    /// Состояние локальных баз.
    /// </summary>
    /// <remarks>
    /// До первого чтения стоит <c>Migrating</c>: неизвестное состояние
    /// трактуется консервативно, чтобы экран не показывал доступный офлайн-режим раньше времени.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocalDataStateName))]
    [NotifyPropertyChangedFor(nameof(LocalDataStateText))]
    [NotifyPropertyChangedFor(nameof(HasLocalDataStateText))]
    [NotifyPropertyChangedFor(nameof(IsLocalDataUnavailable))]
    [NotifyPropertyChangedFor(nameof(ShowResetAction))]
    private LocalDataState _dataState = LocalDataState.Migrating;

    /// <summary>
    /// Машинное имя состояния для диагностического экрана: <c>Ready</c>, <c>Migrating</c>,
    /// <c>KeyMissing</c>, <c>KeyInvalid</c>, <c>StorageUnavailable</c> или <c>ResetPending</c>.
    /// </summary>
    /// <remarks>
    /// Показывается отдельно от пояснения: оно не переводится и не содержит пользовательских
    /// данных, а человеку, открывшему диагностику, важно видеть точное состояние.
    /// </remarks>
    public string LocalDataStateName => DataState.ToString();

    /// <summary>
    /// Пояснение к состоянию локальных данных на языке интерфейса.
    /// </summary>
    /// <remarks>
    /// Для <c>Ready</c> и <c>ResetPending</c> пусто:
    /// в первом случае достаточно имени состояния, во втором сообщение о следующем запуске
    /// показывает <see cref="ResetNoticeText"/>.
    /// </remarks>
    public string LocalDataStateText => DataState switch
    {
        LocalDataState.Ready => string.Empty,
        LocalDataState.Migrating => Loc.T("Загрузка…"),
        LocalDataState.ResetPending => string.Empty,
        _ => Loc.T("Локальные данные недоступны. Офлайн-режим отключён."),
    };

    /// <summary>
    /// Есть ли текстовое пояснение к состоянию.
    /// </summary>
    public bool HasLocalDataStateText => LocalDataStateText.Length > 0;

    /// <summary>
    /// Офлайн-режим недоступен: состояние не <c>Ready</c>.
    /// </summary>
    public bool IsLocalDataUnavailable => DataState != LocalDataState.Ready;

    /// <summary>
    /// Ожидает ли сброс локальных данных следующего запуска.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowResetAction))]
    [NotifyPropertyChangedFor(nameof(HasResetNotice))]
    private bool _isResetPending;

    /// <summary>
    /// Показывать ли сообщение об отложенном сбросе.
    /// </summary>
    public bool HasResetNotice => IsResetPending;

    /// <summary>
    /// Можно ли предложить сброс: локальные данные недоступны, сброс ещё не запрошен и сервис есть.
    /// </summary>
    /// <remarks>
    /// Во время миграции и при уже ожидающем сбросе кнопка не показывается: в первом случае
    /// инициализация ещё может завершиться сама, во втором запрос уже принят.
    /// </remarks>
    public bool ShowResetAction =>
        _resetService is not null
        && !IsResetPending
        && DataState is (LocalDataState.KeyMissing
            or LocalDataState.KeyInvalid
            or LocalDataState.StorageUnavailable);

    /// <summary>
    /// Сообщение, что сброс произойдёт при следующем запуске приложения.
    /// </summary>
    public string ResetNoticeText { get; } =
        Loc.T("Локальные данные будут сброшены при следующем запуске приложения.");

    /// <summary>
    /// Предупреждение в подтверждении сброса: неотправленные изменения будут потеряны.
    /// </summary>
    public string ResetConfirmationText { get; } = Loc.T("Неотправленные изменения будут потеряны.");

    /// <summary>
    /// Ошибка последнего действия; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionError))]
    private string? _actionErrorText;

    /// <summary>
    /// Есть ли ошибка действия, которую надо показать.
    /// </summary>
    public bool HasActionError => !string.IsNullOrEmpty(ActionErrorText);

    /// <summary>
    /// Последний публичный код ошибки очереди; <c>null</c> — кода нет или он отбракован.
    /// </summary>
    /// <remarks>
    /// Это только короткий публичный код вида <c>booking.create.priceChanged</c>/<c>transport</c>.
    /// Строки, похожие на URL, payload или идентификатор, не показываются.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastError))]
    private string? _lastErrorCode;

    /// <summary>
    /// Есть ли публичный код последней ошибки.
    /// </summary>
    public bool HasLastError => !string.IsNullOrEmpty(LastErrorCode);

    /// <summary>
    /// Сколько операций текущего владельца ждёт отправки.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueTotalCount))]
    [NotifyPropertyChangedFor(nameof(HasQueueItems))]
    [NotifyPropertyChangedFor(nameof(IsQueueEmpty))]
    [NotifyPropertyChangedFor(nameof(PendingText))]
    private int _pendingCount;

    /// <summary>
    /// Сколько операций текущего владельца сейчас в полёте.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueTotalCount))]
    [NotifyPropertyChangedFor(nameof(HasQueueItems))]
    [NotifyPropertyChangedFor(nameof(IsQueueEmpty))]
    [NotifyPropertyChangedFor(nameof(InFlightText))]
    private int _inFlightCount;

    /// <summary>
    /// Сколько операций текущего владельца не отправлено окончательно.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueTotalCount))]
    [NotifyPropertyChangedFor(nameof(HasQueueItems))]
    [NotifyPropertyChangedFor(nameof(IsQueueEmpty))]
    [NotifyPropertyChangedFor(nameof(FailedText))]
    private int _failedCount;

    /// <summary>
    /// Сколько операций текущего владельца ждёт решения человека.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueTotalCount))]
    [NotifyPropertyChangedFor(nameof(HasQueueItems))]
    [NotifyPropertyChangedFor(nameof(IsQueueEmpty))]
    [NotifyPropertyChangedFor(nameof(ConflictText))]
    private int _conflictCount;

    /// <summary>
    /// Всего строк очереди текущего владельца.
    /// </summary>
    public int QueueTotalCount => PendingCount + InFlightCount + FailedCount + ConflictCount;

    /// <summary>
    /// Есть ли строки очереди.
    /// </summary>
    public bool HasQueueItems => QueueTotalCount > 0;

    /// <summary>
    /// Очередь пуста — показывается безопасное пустое состояние.
    /// </summary>
    public bool IsQueueEmpty => !HasQueueItems;

    /// <summary>
    /// Строка «Ожидает отправки: N».
    /// </summary>
    public string PendingText =>
        $"{OutboxText.Status(OutboxOperationStatus.Pending)}: {PendingCount}";

    /// <summary>
    /// Строка «Отправляется…: N».
    /// </summary>
    public string InFlightText =>
        $"{OutboxText.Status(OutboxOperationStatus.InFlight)}: {InFlightCount}";

    /// <summary>
    /// Строка «Не отправлено: N».
    /// </summary>
    public string FailedText =>
        $"{OutboxText.Status(OutboxOperationStatus.Failed)}: {FailedCount}";

    /// <summary>
    /// Строка «Нужно решить: N».
    /// </summary>
    public string ConflictText =>
        $"{OutboxText.Status(OutboxOperationStatus.Conflict)}: {ConflictCount}";

    /// <summary>
    /// Текст пустой очереди.
    /// </summary>
    public string QueueEmptyText { get; } = Loc.T("Очередь пуста");

    /// <summary>
    /// Сколько файлов сейчас в медиа-кэше.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MediaSummaryText))]
    private int _mediaEntries;

    /// <summary>
    /// Суммарный размер медиа-кэша в байтах.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MediaSummaryText))]
    private long _mediaBytes;

    /// <summary>
    /// Настроенный предел медиа-кэша в байтах.
    /// </summary>
    [ObservableProperty]
    private long _mediaMaxBytes;

    /// <summary>
    /// Строка «Медиа-кэш: N · размер».
    /// </summary>
    public string MediaSummaryText =>
        $"{Loc.T("Медиа-кэш")}: {MediaEntries} · {FormatBytes(MediaBytes)}";

    /// <summary>
    /// Успешных отправок очереди за процесс.
    /// </summary>
    public long OutboxSuccessCount => _metricsSnapshot?.OutboxSuccess ?? 0;

    /// <summary>
    /// Ошибок и повторов очереди за процесс.
    /// </summary>
    public long OutboxErrorCount => _metricsSnapshot?.OutboxErrors ?? 0;

    /// <summary>
    /// Конфликтов очереди за процесс.
    /// </summary>
    public long OutboxConflictCount => _metricsSnapshot?.OutboxConflicts ?? 0;

    /// <summary>
    /// Запусков delta-синхронизации за процесс.
    /// </summary>
    public long DeltaRunCount => _metricsSnapshot?.DeltaRuns ?? 0;

    /// <summary>
    /// Ошибок delta-синхронизации за процесс.
    /// </summary>
    public long DeltaErrorCount => _metricsSnapshot?.DeltaErrors ?? 0;

    /// <summary>
    /// Попаданий в медиа-кэш за процесс.
    /// </summary>
    public long MediaHitCount => _metricsSnapshot?.MediaHits ?? 0;

    /// <summary>
    /// Промахов медиа-кэша за процесс.
    /// </summary>
    public long MediaMissCount => _metricsSnapshot?.MediaMisses ?? 0;

    /// <summary>
    /// Вытеснений из медиа-кэша за процесс.
    /// </summary>
    public long MediaEvictionCount => _metricsSnapshot?.MediaEvictions ?? 0;

    /// <summary>
    /// Доступны ли счётчики процесса.
    /// </summary>
    public bool HasMetrics => _metricsSnapshot is not null;

    /// <summary>
    /// Агрегаты процесса для диагностического экрана.
    /// </summary>
    /// <remarks>
    /// Только разрешённые счётчики: успехи/ошибки/конфликты очереди, запуски/ошибки delta и
    /// попадания/промахи/вытеснения медиа-кэша. Ни payload, ни URL, ни идентификаторов.
    /// </remarks>
    public string MetricsSummaryText
    {
        get
        {
            var snapshot = _metricsSnapshot;

            if (snapshot is null)
            {
                return string.Empty;
            }

            return string.Join(
                Environment.NewLine,
                $"{Loc.T("Успешно")}: {snapshot.OutboxSuccess}",
                $"{Loc.T("Ошибка")}: {snapshot.OutboxErrors}",
                $"{Loc.T("Конфликтов")}: {snapshot.OutboxConflicts}",
                $"{Loc.T("Синхронизация")}: {snapshot.DeltaRuns} / {snapshot.DeltaErrors}",
                $"{Loc.T("Медиа-кэш")}: {snapshot.MediaHits} / {snapshot.MediaMisses} / {snapshot.MediaEvictions}");
        }
    }

    /// <summary>
    /// Читает состояние баз, очередь, медиа-кэш и счётчики процесса.
    /// </summary>
    /// <remarks>
    /// Ошибки чтения не выходят наружу: секция остаётся в безопасном пустом состоянии. Отмена
    /// вызывающего пробрасывается, чтобы экран не продолжал работу после закрытия.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var state = DataState;

        if (_localData is not null)
        {
            try
            {
                state = _localData.State;
            }
            catch (Exception)
            {
                // Недоступное состояние инициализатора — недоступные локальные данные.
                state = LocalDataState.StorageUnavailable;
            }
        }

        var resetPending = false;

        if (_resetService is not null)
        {
            try
            {
                resetPending = await _resetService
                    .IsPendingAsync(cancellationToken)
                    .ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Флаг сброса — вспомогательный: недоступность настроек не мешает экрану.
            }
        }

        if (resetPending || state == LocalDataState.ResetPending)
        {
            state = LocalDataState.ResetPending;
        }

        DataState = state;
        IsResetPending = state == LocalDataState.ResetPending;

        await RefreshQueueAsync(cancellationToken).ConfigureAwait(true);
        await RefreshMediaAsync(cancellationToken).ConfigureAwait(true);
        ApplyMetrics();
    }

    /// <summary>
    /// Запрашивает отложенный сброс локальных данных.
    /// </summary>
    /// <remarks>
    /// Ставит флаг и показывает сообщение о следующем запуске; базы, ключ и сессия сейчас не
    /// удаляются, а медиа-кэш очищается сразу. Ошибка установки флага показывается строкой, а не
    /// бросается наружу.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task ResetLocalDataAsync(CancellationToken cancellationToken)
    {
        if (!ShowResetAction || _resetService is null)
        {
            return;
        }

        ActionErrorText = null;

        try
        {
            await _resetService.RequestAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            ActionErrorText = Loc.T(
                "Не удалось запросить сброс локальных данных. Попробуйте ещё раз.");

            return;
        }

        DataState = LocalDataState.ResetPending;
        IsResetPending = true;

        // Медиа-кэш не входит в SQLite и пережил бы отложенный сброс баз. Это публичные
        // файлы, поэтому их можно убрать сразу; сбой не отменяет уже поставленный флаг.
        if (_mediaCache is not null)
        {
            try
            {
                await _mediaCache.ClearAsync(CancellationToken.None).ConfigureAwait(true);
                MediaEntries = 0;
                MediaBytes = 0;
            }
            catch (Exception)
            {
                // Файлы удалятся при следующем сбросе/выходе; вход и флаг сброса не страдают.
            }
        }
    }

    /// <summary>
    /// Читает строки текущего владельца и раскладывает их по статусам.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RefreshQueueAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<OutboxOperation> operations = [];

        if (_outbox is not null)
        {
            try
            {
                operations = await _outbox
                    .GetOperationsAsync(cancellationToken)
                    .ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Недоступная очередь — безопасное пустое состояние, а не падение экрана.
                operations = [];
            }
        }

        PendingCount = operations.Count(
            operation => operation.Status == OutboxOperationStatus.Pending);
        InFlightCount = operations.Count(
            operation => operation.Status == OutboxOperationStatus.InFlight);
        FailedCount = operations.Count(
            operation => operation.Status == OutboxOperationStatus.Failed);
        ConflictCount = operations.Count(
            operation => operation.Status == OutboxOperationStatus.Conflict);
        LastErrorCode = LastSafeErrorCode(operations);
    }

    /// <summary>
    /// Читает размеры медиа-кэша.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RefreshMediaAsync(CancellationToken cancellationToken)
    {
        MediaCacheStats? stats = null;

        if (_mediaCache is not null)
        {
            try
            {
                stats = await _mediaCache.GetStatsAsync(cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Недоступный медиа-кэш — нулевые размеры, а не падение экрана.
                stats = null;
            }
        }

        MediaEntries = stats?.Entries ?? 0;
        MediaBytes = stats?.Bytes ?? 0;
        MediaMaxBytes = stats?.MaxBytes ?? 0;
    }

    /// <summary>
    /// Перечитывает снимок счётчиков процесса.
    /// </summary>
    private void ApplyMetrics()
    {
        OfflineMetricsSnapshot? snapshot = null;

        if (_metrics is not null)
        {
            try
            {
                snapshot = _metrics.GetSnapshot();
            }
            catch (Exception)
            {
                // Счётчики — вспомогательная диагностика: их сбой не роняет экран.
                snapshot = null;
            }
        }

        _metricsSnapshot = snapshot;

        OnPropertyChanged(nameof(HasMetrics));
        OnPropertyChanged(nameof(MetricsSummaryText));
        OnPropertyChanged(nameof(OutboxSuccessCount));
        OnPropertyChanged(nameof(OutboxErrorCount));
        OnPropertyChanged(nameof(OutboxConflictCount));
        OnPropertyChanged(nameof(DeltaRunCount));
        OnPropertyChanged(nameof(DeltaErrorCount));
        OnPropertyChanged(nameof(MediaHitCount));
        OnPropertyChanged(nameof(MediaMissCount));
        OnPropertyChanged(nameof(MediaEvictionCount));
    }

    /// <summary>
    /// Возвращает последний безопасный публичный код ошибки очереди.
    /// </summary>
    /// <param name="operations">Строки очереди в порядке <c>seq</c>.</param>
    /// <returns>Короткий публичный код либо <c>null</c>.</returns>
    /// <remarks>
    /// Берётся последняя строка с подходящим кодом. Код с пробелами, <c>/</c>, <c>:</c> или
    /// слишком длинный не показывается: так случайный URL, payload или идентификатор не попадёт
    /// на диагностический экран даже при ошибке хранилища.
    /// </remarks>
    private static string? LastSafeErrorCode(IReadOnlyList<OutboxOperation> operations)
    {
        for (var index = operations.Count - 1; index >= 0; index--)
        {
            var code = operations[index].LastErrorCode;

            if (!IsSafePublicCode(code))
            {
                // У строки конфликта код мог остаться только в снимке: он тоже публичный.
                code = operations[index].Conflict?.Code;
            }

            if (IsSafePublicCode(code))
            {
                return code;
            }
        }

        return null;
    }

    /// <summary>
    /// Проверяет, что код похож на короткий публичный код API.
    /// </summary>
    /// <param name="code">Проверяемое значение.</param>
    /// <returns><c>true</c>, если значение безопасно показывать.</returns>
    private static bool IsSafePublicCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 128)
        {
            return false;
        }

        foreach (var character in code)
        {
            if (!char.IsLetterOrDigit(character)
                && character != '.'
                && character != '_'
                && character != '-')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Форматирует размер для диагностической строки.
    /// </summary>
    /// <param name="bytes">Размер в байтах.</param>
    /// <returns>Число с единицей измерения на культуре интерфейса.</returns>
    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        var kilobytes = bytes / 1024d;

        if (kilobytes < 1024)
        {
            return $"{kilobytes.ToString("0.#", Loc.Culture)} KB";
        }

        var megabytes = kilobytes / 1024d;

        if (megabytes < 1024)
        {
            return $"{megabytes.ToString("0.#", Loc.Culture)} MB";
        }

        return $"{(megabytes / 1024d).ToString("0.#", Loc.Culture)} GB";
    }
}
