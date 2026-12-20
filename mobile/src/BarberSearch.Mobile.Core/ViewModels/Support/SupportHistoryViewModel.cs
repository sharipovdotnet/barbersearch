using System.Collections.ObjectModel;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Mobile.Core.Api.Support;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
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
/// </remarks>
public sealed partial class SupportHistoryViewModel : ObservableObject
{
    private static string LoadErrorText => Loc.T("Не удалось загрузить историю обращений.");
    private static string LoadMoreErrorText => Loc.T("Не удалось загрузить историю обращений.");

    private readonly ISupportApi _supportApi;
    private readonly TokenSession _session;

    private string? _nextCursor;
    private int _generation;
    private int? _loadedGeneration;
    private bool _hasLoaded;

    /// <summary>
    /// Создаёт страницу истории.
    /// </summary>
    /// <param name="supportApi">Чтение страниц истории.</param>
    /// <param name="session">Сессия — источник правды о входе.</param>
    public SupportHistoryViewModel(ISupportApi supportApi, TokenSession session)
    {
        ArgumentNullException.ThrowIfNull(supportApi);
        ArgumentNullException.ThrowIfNull(session);

        _supportApi = supportApi;
        _session = session;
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
            var page = await _supportApi.GetRequestsAsync(
                cursor: null,
                SupportText.HistoryPageSize,
                cancellationToken);

            if (generation != _generation)
            {
                return;
            }

            ReplaceItems(page.Items);
            _nextCursor = page.NextCursor;
            _hasLoaded = true;
            LoadError = null;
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

    private async Task LoadMorePageAsync(string cursor, CancellationToken cancellationToken)
    {
        var generation = _generation;
        IsLoadingMore = true;
        LoadMoreError = null;
        NotifyViewState();

        try
        {
            var page = await _supportApi.GetRequestsAsync(
                cursor,
                SupportText.HistoryPageSize,
                cancellationToken);

            if (generation != _generation || _nextCursor != cursor)
            {
                return;
            }

            AppendItems(page.Items);
            _nextCursor = page.NextCursor;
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

        foreach (var summary in summaries)
        {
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

            Items.Add(new SupportHistoryItem(summary, TimeZoneInfo.Local));
        }
    }

    private void ForgetAccountState()
    {
        _generation++;
        _nextCursor = null;
        _hasLoaded = false;
        Items.Clear();
        IsLoading = false;
        LoadError = null;
        IsLoadingMore = false;
        LoadMoreError = null;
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
