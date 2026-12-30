using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Domain.SupportRequests;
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
/// Страница обращения поддержки, открытая из истории: только чтение переписки.
/// </summary>
/// <remarks>
/// <para>
/// Композера здесь нет: страница читает <c>GET /support/requests/{id}</c> и показывает тему,
/// статус и ленту. Если у обращения есть непрочитанные сообщения, страница тихо отмечает
/// его прочитанным; сбой отметки не мешает показу переписки, повторное чтение того же
/// состояния не шлёт второй запрос. <c>404</c> показывает «Обращение не найдено.» без
/// кнопки повтора, остальные сбои — с повтором.
/// </para>
/// <para>
/// Без сессии запросов нет. Смена аккаунта по <see cref="TokenSession.SessionGeneration"/>
/// забывает прошлое обращение до загрузки; <c>401</c> гасит сессию и показывает гейт входа.
/// </para>
/// <para>
/// С сохранённым <see cref="IOfflineReader"/> деталь читается через локальный кэш под ключом
/// <c>user:support:request:{id}</c>: в офлайне показывается последняя сохранённая переписка
/// с пометкой <see cref="OfflineNotice"/>, а без записи — прежняя ошибка или «не найдено».
/// Отметка прочтения отправляется только для свежего ответа сети: офлайн-просмотр кэша её не
/// вызывает. Без ридера (параметр не передан) поведение прежнее.
/// </para>
/// </remarks>
public sealed partial class SupportRequestViewModel : ObservableObject
{
    private static string LoadErrorText => Loc.T("Не удалось загрузить обращение.");

    private readonly ISupportApi _supportApi;
    private readonly TokenSession _session;
    private readonly IOfflineReader? _offline;
    private readonly SupportReadGate _readGate = new();

    private SupportRequestDetailResponse? _detail;
    private Guid? _requestId;
    private int _generation;
    private int _stateVersion;
    private int? _loadedGeneration;
    private int _syncReloadActive;
    private int _syncReloadPending;
    private bool _isVisible = true;
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Создаёт страницу обращения.
    /// </summary>
    /// <param name="supportApi">Чтение обращения и отметка прочтения.</param>
    /// <param name="session">Сессия — источник правды о входе.</param>
    /// <param name="offline">
    /// Ридер с локальным кэшем; <c>null</c> — читать напрямую из API, как до офлайн-режима.
    /// </param>
    public SupportRequestViewModel(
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
    /// Лента сообщений обращения.
    /// </summary>
    public ObservableCollection<SupportMessageItem> Messages { get; } = [];

    /// <summary>
    /// Пользователь вошёл: показано обращение, а не гейт.
    /// </summary>
    [ObservableProperty]
    private bool _isSignedIn;

    /// <summary>
    /// Сессия истекла во время работы: гейт объясняет, что вход нужен заново.
    /// </summary>
    [ObservableProperty]
    private bool _isSessionExpired;

    /// <summary>
    /// Идёт загрузка обращения.
    /// </summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>
    /// Ошибка загрузки; текст «Обращение не найдено.» при <c>404</c>.
    /// </summary>
    [ObservableProperty]
    private string? _loadError;

    /// <summary>
    /// Обращение не найдено или чужое: повтор бессмысленен.
    /// </summary>
    [ObservableProperty]
    private bool _isNotFound;

    /// <summary>
    /// Подпись темы обращения; <c>null</c>, пока обращения нет.
    /// </summary>
    [ObservableProperty]
    private string? _topicLabel;

    /// <summary>
    /// Подпись статуса обращения; <c>null</c>, пока обращения нет.
    /// </summary>
    [ObservableProperty]
    private string? _statusLabel;

    /// <summary>
    /// Обращение закрыто.
    /// </summary>
    [ObservableProperty]
    private bool _isClosed;

    /// <summary>
    /// Идентификатор открытого обращения; <c>null</c> до загрузки и после сброса.
    /// </summary>
    public Guid? RequestId => _requestId;

    /// <summary>
    /// Показывать гейт входа вместо обращения.
    /// </summary>
    public bool ShowGate => !IsSignedIn;

    /// <summary>
    /// Показывать индикатор загрузки.
    /// </summary>
    public bool ShowLoading => IsSignedIn && IsLoading;

    /// <summary>
    /// Показывать «Обращение не найдено.» без кнопки повтора.
    /// </summary>
    public bool ShowNotFound => IsSignedIn && !IsLoading && IsNotFound;

    /// <summary>
    /// Показывать ошибку загрузки с кнопкой «Повторить».
    /// </summary>
    public bool ShowError => IsSignedIn && !IsLoading && !IsNotFound && LoadError is not null;

    /// <summary>
    /// Показывать кнопку «Повторить» у ошибки загрузки.
    /// </summary>
    public bool ShowRetry => ShowError;

    /// <summary>
    /// Показывать переписку: обращение загружено, ошибки нет.
    /// </summary>
    public bool ShowContent =>
        IsSignedIn && !IsLoading && LoadError is null && _detail is not null;

    /// <summary>
    /// Пометка «данные из кэша» для показанной переписки; <c>null</c>, когда данные свежие.
    /// </summary>
    /// <remarks>
    /// Здесь показывается одна деталь обращения, поэтому это момент сохранения именно её
    /// копии. После свежего чтения сети пометка снимается.
    /// </remarks>
    public string? OfflineNotice => _offlineSavedAt is { } at ? OfflineText.Notice(at) : null;

    /// <summary>
    /// Показывать пометку о сохранённых данных.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// Страница только для чтения: композера у неё нет.
    /// </summary>
    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Свойство связано XAML: статическое свойство сломало бы привязку.")]
    public bool IsReadOnly => true;

    /// <summary>
    /// В ленте есть сообщения.
    /// </summary>
    public bool HasMessages => Messages.Count > 0;

    /// <summary>
    /// Показывать строку «Сообщений пока нет.» в загруженном пустом обращении.
    /// </summary>
    public bool ShowMessagesEmpty => ShowContent && Messages.Count == 0;

    /// <summary>
    /// Читает обращение по идентификатору.
    /// </summary>
    /// <remarks>
    /// Каждый вызов проверяет сессию и заново читает обращение. Смена поколения сессии
    /// означает другой аккаунт: прошлое обращение и лента забываются до запроса. Без
    /// сессии не уходит ни один запрос.
    /// </remarks>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task LoadAsync(Guid requestId, CancellationToken cancellationToken = default)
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
        _requestId = requestId;
        _detail = null;
        _offlineSavedAt = null;
        TopicLabel = null;
        StatusLabel = null;
        IsClosed = false;
        SupportMessageSync.Sync(Messages, Array.Empty<SupportMessageResponse>());
        NotifyViewState();

        await LoadDetailAsync(requestId, cancellationToken);
    }

    /// <summary>
    /// Тихо перечитывает открытое обращение после события delta-синхронизации.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Реагирует только на ресурс <c>support</c>. Деталь читается штатным путём этапа 1 (с
    /// обновлением снимка) и применяется через общую сверку ленты: сообщения с одинаковым
    /// идентификатором не дублируются, а неподтверждённых строк очереди на этой странице
    /// нет — она только для чтения. Отметка прочтения остаётся онлайн-операцией и
    /// отправляется только для свежего ответа сети при видимой странице.
    /// </para>
    /// <para>
    /// Индикатор загрузки и ошибки экрана не включаются. Сбой чтения остаётся тихим и
    /// оставляет показанную переписку и пометку офлайна; <c>401</c> гасит сессию. Пока идёт
    /// загрузка, событие запоминается и выполняется одним отложенным проходом без
    /// параллельного запроса.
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
            || !_isVisible
            || _requestId is null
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
                await RefreshFromSyncAsync(cancellationToken);
            }
            while (Interlocked.Exchange(ref _syncReloadPending, 0) == 1);
        }
        finally
        {
            Interlocked.Exchange(ref _syncReloadActive, 0);
        }
    }

    /// <summary>
    /// Один тихий проход перечитывания детали без индикатора загрузки.
    /// </summary>
    private async Task RefreshFromSyncAsync(CancellationToken cancellationToken)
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

        if (IsLoading || _requestId is not { } requestId)
        {
            return;
        }

        // Поколение и версия состояния на старте: запоздавший ответ не должен перезаписать
        // более свежую загрузку или состояние нового аккаунта.
        var generation = _generation;
        var stateVersion = _stateVersion;

        try
        {
            var result = await ReadDetailAsync(requestId, cancellationToken);

            if (generation != _generation
                || stateVersion != _stateVersion
                || _requestId != requestId
                || result.FromCache)
            {
                return;
            }

            var detail = result.Value;

            _detail = detail;
            _offlineSavedAt = null;
            TopicLabel = SupportText.Topic(detail.Topic);
        StatusLabel = SupportText.RequesterStatus(detail.Status);
            IsClosed = detail.Status == SupportRequestStatus.Closed;
            SupportMessageSync.Sync(Messages, detail.Messages);
            NotifyViewState();
            await MarkReadIfNeededAsync(detail, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            if (stateVersion != _stateVersion)
            {
                return;
            }

            var failure = SupportErrors.Describe(exception, LoadErrorText);

            if (failure.RequiresSignIn)
            {
                await EndSessionAsync();
            }

            // Остальные отказы тихие: показанная переписка и пометка офлайна остаются.
        }
    }

    /// <summary>
    /// Сбрасывает экран в гейт входа и стирает данные пользователя.
    /// </summary>
    /// <remarks>
    /// Вызывается страницей по <see cref="TokenSession.SessionEnded"/> и самим ViewModel
    /// при <c>401</c>. Поколение сдвигается, поэтому запоздавший ответ не вернёт чужое
    /// обращение на экран.
    /// </remarks>
    public void ApplySignedOutState()
    {
        ForgetAccountState();
        IsSignedIn = false;
    }

    /// <summary>
    /// Сообщает, видна ли страница: скрытая страница не отмечает обращение прочитанным.
    /// </summary>
    /// <remarks>
    /// По умолчанию страница считается видимой. Если она скрылась, пока запрос уже летел,
    /// переписка загрузится, но отметка прочтения не отправится; когда страница снова
    /// станет видимой, обычная загрузка или повтор отметит обращение.
    /// </remarks>
    /// <param name="isVisible">Страница на экране.</param>
    public void SetVisible(bool isVisible) => _isVisible = isVisible;

    partial void OnIsSignedInChanged(bool value) => NotifyViewState();

    partial void OnIsSessionExpiredChanged(bool value) => NotifyViewState();

    partial void OnIsLoadingChanged(bool value) => NotifyViewState();

    partial void OnLoadErrorChanged(string? value) => NotifyViewState();

    partial void OnIsNotFoundChanged(bool value) => NotifyViewState();

    partial void OnTopicLabelChanged(string? value) => NotifyViewState();

    partial void OnStatusLabelChanged(string? value) => NotifyViewState();

    partial void OnIsClosedChanged(bool value) => NotifyViewState();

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

        if (IsNotFound || _requestId is not { } requestId)
        {
            return;
        }

        await LoadDetailAsync(requestId, CancellationToken.None);
    }

    private async Task LoadDetailAsync(Guid requestId, CancellationToken cancellationToken)
    {
        var generation = ++_generation;
        IsLoading = true;
        LoadError = null;
        IsNotFound = false;
        _offlineSavedAt = null;
        NotifyViewState();

        try
        {
            var result = await ReadDetailAsync(requestId, cancellationToken);

            if (generation != _generation)
            {
                return;
            }

            var detail = result.Value;

            _detail = detail;
            _offlineSavedAt = result.FromCache ? result.SavedAt : null;
            TopicLabel = SupportText.Topic(detail.Topic);
        StatusLabel = SupportText.RequesterStatus(detail.Status);
            IsClosed = detail.Status == SupportRequestStatus.Closed;
            SupportMessageSync.Sync(Messages, detail.Messages);
            NotifyViewState();

            // Отметка прочтения — сетевая запись: для переписки из кэша её не шлём, иначе
            // офлайн-просмотр молча пытался бы достучаться до сервера.
            if (!result.FromCache)
            {
                await MarkReadIfNeededAsync(detail, cancellationToken);
            }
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

            LoadError = failure.Message;
            IsNotFound = failure.IsNotFound;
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

    private async Task MarkReadIfNeededAsync(
        SupportRequestDetailResponse detail,
        CancellationToken cancellationToken)
    {
        if (!IsSignedIn || !_isVisible || !_readGate.TryBegin(detail))
        {
            return;
        }

        var stateVersion = _stateVersion;

        try
        {
            await _supportApi.MarkReadAsync(detail.Id, cancellationToken);

            if (stateVersion != _stateVersion)
            {
                return;
            }

            _readGate.Complete(detail);

            if (_detail is { HasUnread: true } current && current.Id == detail.Id)
            {
                _detail = current with { HasUnread = false };
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Отмена страницы: тихо.
        }
        catch (Exception exception)
        {
            if (stateVersion != _stateVersion)
            {
                return;
            }

            var failure = SupportErrors.Describe(exception, LoadErrorText);

            if (failure.RequiresSignIn)
            {
                await EndSessionAsync();
            }

            // Остальные отказы отметки тихие: переписка остаётся показанной.
        }
        finally
        {
            _readGate.Release(detail.Id);
        }
    }

    /// <summary>
    /// Читает деталь обращения из сети или из кэша.
    /// </summary>
    /// <remarks>
    /// Без ридера остаётся прежний прямой запрос, чтобы поведение и существующие тесты не
    /// менялись. С ридером ключ включает идентификатор обращения: у разных обращений своя
    /// сохранённая копия, а срок жизни общий для личных данных пользователя.
    /// </remarks>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Деталь и признак, взята ли она из кэша.</returns>
    private async Task<OfflineResult<SupportRequestDetailResponse>> ReadDetailAsync(
        Guid requestId,
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            var detail = await _supportApi.GetRequestAsync(requestId, cancellationToken);

            return new OfflineResult<SupportRequestDetailResponse>(detail, false, null);
        }

        return await _offline.ReadAsync(
            RequestCacheKey(requestId),
            token => _supportApi.GetRequestAsync(requestId, token),
            CacheDurations.UserData,
            cancellationToken);
    }

    /// <summary>
    /// Ключ кэша детали обращения в пользовательском пространстве.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <returns>Ключ <c>user:support:request:{id}</c>.</returns>
    private static string RequestCacheKey(Guid requestId) =>
        CacheKeys.User($"support:request:{requestId:D}");

    private void ForgetAccountState()
    {
        _stateVersion++;
        _generation++;
        _detail = null;
        _offlineSavedAt = null;
        _requestId = null;
        _readGate.Clear();
        Messages.Clear();
        TopicLabel = null;
        StatusLabel = null;
        IsClosed = false;
        IsLoading = false;
        LoadError = null;
        IsNotFound = false;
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
        OnPropertyChanged(nameof(RequestId));
        OnPropertyChanged(nameof(ShowGate));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowNotFound));
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(ShowRetry));
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(IsReadOnly));
        OnPropertyChanged(nameof(HasMessages));
        OnPropertyChanged(nameof(ShowMessagesEmpty));
        OnPropertyChanged(nameof(OfflineNotice));
        OnPropertyChanged(nameof(HasOfflineNotice));
    }
}
