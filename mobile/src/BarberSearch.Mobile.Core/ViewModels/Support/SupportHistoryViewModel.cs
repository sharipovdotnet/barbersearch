using System.Collections.ObjectModel;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Mobile.Core.Api.Support;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Support;

/// <summary>
/// Страница истории закрытых обращений: список с догрузкой по непрозрачному курсору.
/// </summary>
/// <remarks>
/// <para>
/// Первая страница читается при появлении страницы; опроса здесь нет. Размер страницы —
/// <see cref="SupportText.HistoryPageSize"/> (10). Курсор возвращается серверу как есть;
/// догрузка добавляет строки без дублей и обновляет курсор только после успеха. Сбой
/// догрузки оставляет строки и курсор, поэтому повтор запрашивает ту же страницу.
/// </para>
/// <para>
/// Без сессии запросов нет. Смена аккаунта по <see cref="TokenSession.SessionGeneration"/>
/// забывает строки и курсор до загрузки нового пользователя; <c>401</c> гасит сессию и
/// показывает гейт входа.
/// </para>
/// <para>
/// История и её курсор сохраняются снимком в локальном кэше: после первой страницы и после
/// каждой успешной догрузки. Без сети экран показывает снимок с пометкой, а догрузка ведёт
/// себя как прежняя сетевая ошибка: сохранённый снимок — это уже показанные строки, а не
/// следующая страница.
/// </para>
/// </remarks>
public sealed partial class SupportHistoryViewModel : ObservableObject
{
    private static string LoadErrorText => Loc.T("Не удалось загрузить историю обращений.");
    private static string LoadMoreErrorText => Loc.T("Не удалось загрузить историю обращений.");
    private static string NetworkErrorText => Loc.T(
        "Нет связи с сервером. Проверьте подключение и повторите попытку.");

    /// <summary>
    /// Ключ снимка истории и курсора: один на пользователя, курсор лежит внутри снимка.
    /// </summary>
    private static readonly string CacheKey = CacheKeys.User("support:history");

    private readonly ISupportApi _supportApi;
    private readonly TokenSession _session;
    private readonly IOfflineReader? _offline;

    /// <summary>
    /// Сырые ответы показанных строк: из них собирается снимок для локального кэша.
    /// </summary>
    private List<SupportRequestSummaryResponse> _loadedSummaries = [];

    private string? _nextCursor;
    private int _generation;
    private int? _loadedGeneration;
    private int _syncReloadActive;
    private int _syncReloadPending;
    private bool _hasLoaded;

    /// <summary>
    /// Момент сохранения показанных данных из кэша; <c>null</c> — все показанные данные свежие.
    /// </summary>
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Создаёт страницу истории.
    /// </summary>
    /// <param name="supportApi">Чтение страниц истории.</param>
    /// <param name="session">Сессия — источник правды о входе.</param>
    /// <param name="offline">
    /// Чтение с переходом на локальный кэш; <c>null</c> — прежний прямой путь в API. Параметр
    /// необязательный и стоит последним, чтобы существующие позиционные вызовы (DI и тесты)
    /// не менялись.
    /// </param>
    public SupportHistoryViewModel(
        ISupportApi supportApi,
        TokenSession session,
        IOfflineReader? offline = null)
    {
        ArgumentNullException.ThrowIfNull(supportApi);
        ArgumentNullException.ThrowIfNull(session);

        _supportApi = supportApi;
        _session = session;
        _offline = offline;
    }

    /// <summary>
    /// Закрытые обращения в порядке ответа сервера: свежие сверху.
    /// </summary>
    public ObservableCollection<SupportHistoryItem> Items { get; } = [];

    /// <summary>
    /// Пользователь вошёл: показан список, а не гейт.
    /// </summary>
    [ObservableProperty]
    private bool _isSignedIn;

    /// <summary>
    /// Сессия истекла во время работы: гейт объясняет, что вход нужен заново.
    /// </summary>
    [ObservableProperty]
    private bool _isSessionExpired;

    /// <summary>
    /// Идёт загрузка первой страницы.
    /// </summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>
    /// Ошибка первой страницы; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    private string? _loadError;

    /// <summary>
    /// Идёт догрузка следующей страницы.
    /// </summary>
    [ObservableProperty]
    private bool _isLoadingMore;

    /// <summary>
    /// Ошибка догрузки: строки и курсор остаются, можно повторить.
    /// </summary>
    [ObservableProperty]
    private string? _loadMoreError;

    /// <summary>
    /// Показывать гейт входа вместо списка.
    /// </summary>
    public bool ShowGate => !IsSignedIn;

    /// <summary>
    /// Показывать индикатор первой загрузки.
    /// </summary>
    public bool ShowLoading => IsSignedIn && IsLoading;

    /// <summary>
    /// Показывать ошибку первой страницы с кнопкой «Повторить».
    /// </summary>
    public bool ShowError => IsSignedIn && !IsLoading && LoadError is not null;

    /// <summary>
    /// Показывать список: пользователь вошёл, загрузка закончилась, ошибки нет, строки есть.
    /// </summary>
    public bool ShowList =>
        IsSignedIn && !IsLoading && LoadError is null && Items.Count > 0;

    /// <summary>
    /// Показывать пустое состояние: первая страница загружена, строк нет.
    /// </summary>
    public bool ShowEmptyState =>
        IsSignedIn && !IsLoading && LoadError is null && _hasLoaded && Items.Count == 0;

    /// <summary>
    /// В списке есть строки.
    /// </summary>
    public bool HasItems => Items.Count > 0;

    /// <summary>
    /// Курсор следующей страницы; <c>null</c> — страниц больше нет.
    /// </summary>
    public string? NextCursor => _nextCursor;

    /// <summary>
    /// Есть следующая страница.
    /// </summary>
    public bool CanLoadMore => _nextCursor is not null;

    /// <summary>
    /// Есть следующая страница: псевдоним <see cref="CanLoadMore"/> для разметки.
    /// </summary>
    public bool HasMore => _nextCursor is not null;

    /// <summary>
    /// Показывать кнопку «Показать ещё».
    /// </summary>
    public bool ShowLoadMore =>
        IsSignedIn && !IsLoading && LoadError is null && Items.Count > 0 && CanLoadMore;

    /// <summary>
    /// Показывать ошибку догрузки в футере.
    /// </summary>
    public bool ShowLoadMoreError => LoadMoreError is not null;

    /// <summary>
    /// Пометка о показанных сохранённых данных; <c>null</c>, когда все данные свежие.
    /// </summary>
    public string? OfflineNotice => _offlineSavedAt is { } at ? OfflineText.Notice(at) : null;

    /// <summary>
    /// Показаны ли сохранённые данные: от этого зависит видимость пометки.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// Проверяет сессию и читает первую страницу истории.
    /// </summary>
    /// <remarks>
    /// Каждое появление страницы перечитывает первую страницу: пока пользователь был в
    /// чате, обращение могло закрыться и попасть в историю. Смена поколения сессии означает
    /// другой аккаунт: строки и курсор прошлого пользователя забываются до запроса.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _session.EnsureLoadedAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_loadedGeneration is { } loaded && loaded != _session.SessionGeneration)
        {
            ForgetAccountState();
        }

        if (!_session.IsAuthenticated)
        {
            ApplySignedOutState();
            return;
        }

        IsSignedIn = true;
        IsSessionExpired = false;
        _loadedGeneration = _session.SessionGeneration;

        await LoadFirstPageAsync(cancellationToken);
    }

    /// <summary>
    /// Сбрасывает экран в гейт входа и стирает строки пользователя.
    /// </summary>
    /// <remarks>
    /// Вызывается страницей по <see cref="TokenSession.SessionEnded"/> и самим ViewModel
    /// при <c>401</c>. Поколение сдвигается, поэтому запоздавшая страница не вернёт строки.
    /// </remarks>
    public void ApplySignedOutState()
    {
        ForgetAccountState();
        IsSignedIn = false;
    }

    partial void OnIsSignedInChanged(bool value) => NotifyViewState();

    partial void OnIsSessionExpiredChanged(bool value) => NotifyViewState();

    partial void OnIsLoadingChanged(bool value) => NotifyViewState();

    partial void OnLoadErrorChanged(string? value) => NotifyViewState();

    partial void OnIsLoadingMoreChanged(bool value) => NotifyViewState();

    partial void OnLoadMoreErrorChanged(string? value) => NotifyViewState();

    [RelayCommand]
    private async Task RetryAsync()
    {
        if (!IsSignedIn)
        {
            return;
        }

        if (!_session.IsAuthenticated)
        {
            ApplySignedOutState();
            return;
        }

        LoadError = null;
        await LoadFirstPageAsync(CancellationToken.None);
    }

    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (!IsSignedIn)
        {
            return;
        }

        if (!_session.IsAuthenticated)
        {
            ApplySignedOutState();
            return;
        }

        if (IsLoading || IsLoadingMore || _nextCursor is not { } cursor)
        {
            return;
        }

        await LoadMorePageAsync(cursor, CancellationToken.None);
    }

    [RelayCommand]
    private async Task RetryLoadMoreAsync() => await LoadMoreAsync();

    private async Task LoadFirstPageAsync(CancellationToken cancellationToken)
    {
        var generation = ++_generation;
        IsLoading = true;
        IsLoadingMore = false;
        LoadError = null;
        LoadMoreError = null;
        NotifyViewState();

        try
        {
            var result = await ReadHistoryAsync(
                async ct =>
                {
                    var page = await _supportApi.GetRequestsAsync(
                        cursor: null,
                        SupportText.HistoryPageSize,
                        ct);

                    return new SupportHistorySnapshot(page.Items, page.NextCursor);
                },
                cancellationToken);

            if (generation != _generation)
            {
                return;
            }

            var snapshot = result.Value;
            ReplaceItems(snapshot.Items);
            _nextCursor = snapshot.NextCursor;
            _hasLoaded = true;
            LoadError = null;
            LoadMoreError = null;
            SetOfflineSavedAt(result.FromCache ? result.SavedAt : null);
            NotifyViewState();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            if (generation != _generation)
            {
                return;
            }

            var failure = SupportErrors.Describe(exception, LoadErrorText);

            if (failure.RequiresSignIn)
            {
                await EndSessionAsync();
                return;
            }

            if (Items.Count == 0)
            {
                LoadError = failure.Message;
            }
        }
        finally
        {
            if (generation == _generation)
            {
                IsLoading = false;
                NotifyViewState();
            }
        }
    }

    /// <summary>
    /// Тихо перечитывает актуальную историю после события delta-синхронизации.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Реагирует только на ресурс <c>support</c>; события остальных ресурсов игнорируются.
    /// Первая страница читается штатным путём этапа 1 (с обновлением снимка), но уже
    /// загруженные следующие страницы не исчезают: новые строки встают в начало, а прежние
    /// строки, которых нет в свежей первой странице, остаются ниже без дублей по
    /// идентификатору. Курсор продолжения сохраняется, чтобы догрузка не перескочила уже
    /// показанные страницы.
    /// </para>
    /// <para>
    /// Индикатор загрузки и ошибки экрана не включаются: событие delta — фоновая попытка
    /// обновления, её сбой оставляет текущие строки, курсор и пометку офлайна. Пока идёт
    /// загрузка или догрузка, запрос не запускается параллельно; повторные события
    /// сливаются в один отложенный проход.
    /// </para>
    /// </remarks>
    /// <param name="resource">Ресурс, принятый delta-движком.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnSyncAppliedAsync(
        SyncResource resource,
        CancellationToken cancellationToken = default)
    {
        if (resource != SyncResource.Support
            || !IsSignedIn
            || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _syncReloadActive, 1, 0) != 0)
        {
            Interlocked.Exchange(ref _syncReloadPending, 1);

            return;
        }

        try
        {
            do
            {
                Interlocked.Exchange(ref _syncReloadPending, 0);
                await RefreshFirstPageForSyncAsync(cancellationToken);
            }
            while (Interlocked.Exchange(ref _syncReloadPending, 0) == 1);
        }
        finally
        {
            Interlocked.Exchange(ref _syncReloadActive, 0);
        }
    }

    /// <summary>
    /// Один тихий проход перечитывания первой страницы с сохранением уже показанных страниц.
    /// </summary>
    private async Task RefreshFirstPageForSyncAsync(CancellationToken cancellationToken)
    {
        if (!IsSignedIn)
        {
            return;
        }

        if (!_session.IsAuthenticated)
        {
            ApplySignedOutState();

            return;
        }

        if (IsLoading || IsLoadingMore)
        {
            return;
        }

        var generation = ++_generation;
        var loaded = _loadedSummaries.ToList();
        var loadedCursor = _nextCursor;

        try
        {
            var result = await ReadHistoryAsync(
                async ct =>
                {
                    var page = await _supportApi.GetRequestsAsync(
                        cursor: null,
                        SupportText.HistoryPageSize,
                        ct);

                    return new SupportHistorySnapshot(
                        MergeFirstPage(page.Items, loaded),
                        ChooseNextCursor(page.NextCursor, loadedCursor, loaded.Count));
                },
                cancellationToken);

            if (generation != _generation || result.FromCache)
            {
                // Ответ из кэша не приносит новых данных и не должен менять пометку офлайна.
                return;
            }

            var snapshot = result.Value;
            ReplaceItems(snapshot.Items);
            _nextCursor = snapshot.NextCursor;
            _hasLoaded = true;
            LoadError = null;
            LoadMoreError = null;
            SetOfflineSavedAt(null);
            NotifyViewState();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            if (generation != _generation)
            {
                return;
            }

            var failure = SupportErrors.Describe(exception, LoadErrorText);

            if (failure.RequiresSignIn)
            {
                await EndSessionAsync();
            }

            // Остальные отказы тихие: строки, курсор и пометка офлайна остаются прежними.
        }
    }

    private async Task LoadMorePageAsync(string cursor, CancellationToken cancellationToken)
    {
        var generation = _generation;
        IsLoadingMore = true;
        LoadMoreError = null;
        NotifyViewState();

        var loaded = _loadedSummaries.ToList();
        Exception? requestFailure = null;

        try
        {
            var result = await ReadHistoryAsync(
                async ct =>
                {
                    try
                    {
                        var page = await _supportApi.GetRequestsAsync(
                            cursor,
                            SupportText.HistoryPageSize,
                            ct);

                        return new SupportHistorySnapshot(
                            MergeLoaded(loaded, page.Items),
                            page.NextCursor);
                    }
                    catch (Exception exception)
                    {
                        // Причина сбоя нужна, чтобы офлайн-ветка показала прежний текст
                        // ошибки догрузки, а не подменила серверный отказ сетевым.
                        requestFailure = exception;
                        throw;
                    }
                },
                cancellationToken);

            if (generation != _generation || _nextCursor != cursor)
            {
                return;
            }

            if (result.FromCache)
            {
                // Кэш — это уже показанный снимок, а не следующая страница: принять его за
                // догрузку значило бы продублировать строки. Поэтому офлайн даёт прежнюю
                // ошибку догрузки, а строки и курсор остаются на месте.
                LoadMoreError = requestFailure is null
                    ? NetworkErrorText
                    : SupportErrors.Describe(requestFailure, LoadMoreErrorText).Message;
                NotifyViewState();
                return;
            }

            var snapshot = result.Value;
            AppendItems(snapshot.Items);
            _loadedSummaries = snapshot.Items.ToList();
            _nextCursor = snapshot.NextCursor;
            LoadMoreError = null;
            NotifyViewState();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            if (generation != _generation)
            {
                return;
            }

            var failure = SupportErrors.Describe(exception, LoadMoreErrorText);

            if (failure.RequiresSignIn)
            {
                await EndSessionAsync();
                return;
            }

            if (generation != _generation || _nextCursor != cursor)
            {
                return;
            }

            // Строки и курсор остаются: повтор запросит ту же страницу.
            LoadMoreError = failure.Message;
        }
        finally
        {
            if (generation == _generation)
            {
                IsLoadingMore = false;
                NotifyViewState();
            }
        }
    }

    private void ReplaceItems(IReadOnlyList<SupportRequestSummaryResponse> summaries)
    {
        Items.Clear();
        _loadedSummaries.Clear();

        foreach (var summary in summaries)
        {
            _loadedSummaries.Add(summary);
            Items.Add(new SupportHistoryItem(summary, TimeZoneInfo.Local));
        }
    }

    private void AppendItems(IReadOnlyList<SupportRequestSummaryResponse> summaries)
    {
        foreach (var summary in summaries)
        {
            if (Items.Any(item => item.Id == summary.Id))
            {
                continue;
            }

            _loadedSummaries.Add(summary);
            Items.Add(new SupportHistoryItem(summary, TimeZoneInfo.Local));
        }
    }

    /// <summary>
    /// Читает историю через ридер: онлайн — из API и с записью снимка, офлайн — из кэша.
    /// </summary>
    /// <remarks>
    /// Отключённый параметр <c>offline</c> возвращает прежний прямой путь в API: экран ведёт
    /// себя ровно как до этапа, без кэша и пометки.
    /// </remarks>
    /// <typeparam name="T">Тип значения, которое экран показывает.</typeparam>
    /// <param name="fetchAsync">Запрос к API, возвращающий значение для кэша.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Значение и признак, пришло ли оно из локального кэша.</returns>
    private async Task<OfflineResult<T>> ReadHistoryAsync<T>(
        Func<CancellationToken, Task<T>> fetchAsync,
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            var value = await fetchAsync(cancellationToken);

            return new OfflineResult<T>(value, false, null);
        }

        return await _offline.ReadAsync(CacheKey, fetchAsync, CacheDurations.UserData, cancellationToken);
    }

    /// <summary>
    /// Собирает снимок из уже загруженных строк и новой страницы без дублей.
    /// </summary>
    /// <remarks>
    /// Повтор упавшей догрузки тем же курсором может вернуть уже показанное обращение: в
    /// снимок оно попадает один раз и остаётся на своём месте в порядке списка.
    /// </remarks>
    /// <param name="loaded">Уже загруженные сырые ответы.</param>
    /// <param name="page">Строки новой страницы.</param>
    /// <returns>Склеенный список без повторов.</returns>
    private static List<SupportRequestSummaryResponse> MergeLoaded(
        IReadOnlyList<SupportRequestSummaryResponse> loaded,
        IReadOnlyList<SupportRequestSummaryResponse> page)
    {
        var merged = loaded.ToList();

        foreach (var summary in page)
        {
            if (merged.All(item => item.Id != summary.Id))
            {
                merged.Add(summary);
            }
        }

        return merged;
    }

    /// <summary>
    /// Собирает свежую первую страницу с уже загруженными следующими страницами без дублей.
    /// </summary>
    /// <param name="page">Свежие строки первой страницы.</param>
    /// <param name="loaded">Ранее загруженные строки в порядке показа.</param>
    /// <returns>Новый список: свежие строки сверху, прежние — ниже.</returns>
    private static List<SupportRequestSummaryResponse> MergeFirstPage(
        IReadOnlyList<SupportRequestSummaryResponse> page,
        List<SupportRequestSummaryResponse> loaded)
    {
        var merged = new List<SupportRequestSummaryResponse>(page.Count + loaded.Count);
        var seen = new HashSet<Guid>();

        foreach (var summary in page)
        {
            if (seen.Add(summary.Id))
            {
                merged.Add(summary);
            }
        }

        foreach (var summary in loaded)
        {
            if (seen.Add(summary.Id))
            {
                merged.Add(summary);
            }
        }

        return merged;
    }

    /// <summary>
    /// Выбирает курсор продолжения после тихого перечитывания первой страницы.
    /// </summary>
    /// <remarks>
    /// Если ранее были загружены следующие страницы, их курсор остаётся: иначе догрузка
    /// заново запросила бы уже показанные строки. Когда раньше страницы не было, берётся
    /// курсор свежей страницы.
    /// </remarks>
    private static string? ChooseNextCursor(
        string? pageCursor,
        string? loadedCursor,
        int loadedCount) =>
        loadedCount > 0 && loadedCursor is not null && pageCursor is not null
            ? loadedCursor
            : pageCursor;

    /// <summary>
    /// Запоминает момент сохранения показанных данных из кэша и поднимает уведомления пометки.
    /// </summary>
    /// <remarks>
    /// Свежее чтение передаёт <c>null</c> и снимает пометку; сбой чтения её не трогает, потому
    /// что показанные строки при этом остаются прежними.
    /// </remarks>
    /// <param name="savedAt">Момент сохранения кэша либо <c>null</c>, если данные свежие.</param>
    private void SetOfflineSavedAt(DateTimeOffset? savedAt)
    {
        if (_offlineSavedAt == savedAt)
        {
            return;
        }

        _offlineSavedAt = savedAt;
        OnPropertyChanged(nameof(OfflineNotice));
        OnPropertyChanged(nameof(HasOfflineNotice));
    }

    private void ForgetAccountState()
    {
        _generation++;
        _nextCursor = null;
        _hasLoaded = false;
        Items.Clear();
        _loadedSummaries.Clear();
        IsLoading = false;
        LoadError = null;
        IsLoadingMore = false;
        LoadMoreError = null;
        SetOfflineSavedAt(null);
        NotifyViewState();
    }

    private async Task EndSessionAsync()
    {
        ApplySignedOutState();
        await _session.ClearAsync(CancellationToken.None);
        IsSessionExpired = true;
    }

    private void NotifyViewState()
    {
        OnPropertyChanged(nameof(ShowGate));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(NextCursor));
        OnPropertyChanged(nameof(CanLoadMore));
        OnPropertyChanged(nameof(HasMore));
        OnPropertyChanged(nameof(ShowLoadMore));
        OnPropertyChanged(nameof(ShowLoadMoreError));
    }
}

/// <summary>
/// Снимок истории обращений для локального кэша: загруженные строки и курсор следующей страницы.
/// </summary>
/// <remarks>
/// Курсор лежит внутри снимка, а ключ кэша один на историю: так офлайн восстанавливаются и
/// строки, и догрузка. Хранятся сырые ответы API, чтобы после восстановления карточки
/// собирались тем же <see cref="SupportHistoryItem"/>, что и онлайн.
/// </remarks>
/// <param name="Items">Загруженные строки истории в порядке списка.</param>
/// <param name="NextCursor">Курсор следующей страницы либо <c>null</c>, если её нет.</param>
public sealed record SupportHistorySnapshot(
    IReadOnlyList<SupportRequestSummaryResponse> Items,
    string? NextCursor);
