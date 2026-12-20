using System.Collections.ObjectModel;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Api.Support;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Support;

/// <summary>
/// Экран «Сообщения»: активное обращение поддержки, новый вопрос и лента ответов.
/// </summary>
/// <remarks>
/// <para>
/// Поведение повторяет веб (<c>frontend/src/hooks/use-support-chat.ts</c>,
/// <c>frontend/src/components/account/support-chat.tsx</c>) и переносит его на телефон:
/// история закрытых обращений живёт на отдельной странице, деталь открывается там же, а
/// здесь остаются активный чат, вводный экран и закрытое обращение для чтения.
/// </para>
/// <para>
/// В ленте только данные сервера: приветствий, автоответов, «печатает…» и оптимистичных
/// сообщений нет. Опрос идёт таймером страницы через <see cref="PollAsync"/> — Core не
/// знает про таймеры. Он работает только пока показан открытый активный чат, не во время
/// отправки, и не запускает второй запрос поверх идущего. Тихая ошибка опроса не стирает
/// ленту и не показывает ошибку: следующий тик попробует снова.
/// </para>
/// <para>
/// Закрытие обращения оператором обнаруживается опросом: <c>GET /active</c> отдаёт только
/// активное, поэтому при пустом ответе читается деталь прежнего обращения. Закрытое
/// показывается только для чтения; <c>404</c> очищает переписку, сетевой сбой оставляет
/// её как была.
/// </para>
/// <para>
/// Отправка идёт через <c>clientMessageId</c> на попытку: повтор после ошибки шлёт тот же
/// ключ, пока адресат, тема и текст не изменились, поэтому сервер не создаёт дубль.
/// Черновик не очищается при ошибке и очищается только после успеха. Поколение загрузки
/// сдвигается перед отправкой, чтобы запоздавший ответ опроса не вернул ленту «до».
/// </para>
/// <para>
/// Сессия — источник правды о входе: без пары токенов ни один запрос не уходит. Смена
/// аккаунта определяется по <see cref="TokenSession.SessionGeneration"/> при появлении
/// страницы (и на тике опроса): переписка, черновик, тема и отметки прочтения прошлого
/// пользователя забываются до загрузки нового. <c>401</c> гасит сессию и показывает гейт
/// входа, как у «Записей».
/// </para>
/// </remarks>
public sealed partial class MessagesViewModel : ObservableObject
{
    private static readonly SupportTopic[] TopicOrder =
    [
        SupportTopic.Booking,
        SupportTopic.Payment,
        SupportTopic.Account,
        SupportTopic.Other,
    ];

    private static string LoadErrorText => Loc.T("Не удалось загрузить обращения.");
    private static string SendErrorText => Loc.T("Не удалось отправить сообщение.");
    private static string CreateErrorText => Loc.T("Не удалось отправить обращение.");
    private static string MessageTooLongText => Loc.T(
        "Слишком длинное сообщение: максимум {0} символов.",
        SupportText.MessageMaxLength);
    private static string TopicInvalidText => Loc.T("Выберите тему обращения.");

    private readonly ISupportApi _supportApi;
    private readonly TokenSession _session;
    private readonly SupportReadGate _readGate = new();

    private SupportRequestDetailResponse? _active;
    private SupportRequestDetailResponse? _closedRequest;
    private SendAttempt? _sendAttempt;
    private CreateAttempt? _createAttempt;
    private int _activeGeneration;
    private int _stateVersion;
    private int? _loadedGeneration;
    private int _mutationEpoch;
    private bool _hasLoadedActive;
    private bool _isPollInFlight;
    private bool _isVisible = true;

    /// <summary>
    /// Создаёт экран сообщений.
    /// </summary>
    /// <param name="supportApi">Активное обращение, история, создание и сообщения.</param>
    /// <param name="session">Сессия — источник правды о входе.</param>
    public MessagesViewModel(ISupportApi supportApi, TokenSession session)
    {
        ArgumentNullException.ThrowIfNull(supportApi);
        ArgumentNullException.ThrowIfNull(session);

        _supportApi = supportApi;
        _session = session;

        foreach (var topic in TopicOrder)
        {
            TopicOptions.Add(new SupportTopicOption(topic) { IsSelected = topic == _selectedTopic });
        }
    }

    /// <summary>
    /// Видимая лента сообщений активного или закрытого обращения.
    /// </summary>
    /// <remarks>
    /// Коллекция обновляется только при реальном изменении ленты: неизменный опрос не
    /// вызывает <c>CollectionChanged</c>, новое сообщение добавляется одной операцией.
    /// </remarks>
    public ObservableCollection<SupportMessageItem> Messages { get; } = [];

    /// <summary>
    /// Чипы тем в порядке веба: «Запись», «Оплата», «Аккаунт», «Другое».
    /// </summary>
    public ObservableCollection<SupportTopicOption> TopicOptions { get; } = [];

    /// <summary>
    /// Пользователь вошёл: показана переписка или вводный экран, а не гейт.
    /// </summary>
    [ObservableProperty]
    private bool _isSignedIn;

    /// <summary>
    /// Сессия истекла во время работы: гейт объясняет, что вход нужен заново.
    /// </summary>
    [ObservableProperty]
    private bool _isSessionExpired;

    /// <summary>
    /// Идёт первая загрузка активного обращения.
    /// </summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>
    /// Ошибка загрузки активного обращения; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    private string? _loadError;

    /// <summary>
    /// Черновик сообщения; опрос его не трогает.
    /// </summary>
    [ObservableProperty]
    private string _draft = string.Empty;

    /// <summary>
    /// Выбранная тема нового обращения; по умолчанию «Другое».
    /// </summary>
    [ObservableProperty]
    private SupportTopic _selectedTopic = SupportText.DefaultTopic;

    /// <summary>
    /// Идёт отправка или создание обращения.
    /// </summary>
    [ObservableProperty]
    private bool _isSubmitting;

    /// <summary>
    /// Ошибка отправки; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    private string? _messageError;

    /// <summary>
    /// Ошибку отправки можно повторить тем же ключом идемпотентности.
    /// </summary>
    [ObservableProperty]
    private bool _canRetryMessage;

    /// <summary>
    /// Пояснение после конфликта (<c>409</c>): что произошло и что показано.
    /// </summary>
    [ObservableProperty]
    private string? _notice;

    /// <summary>
    /// Показывать гейт входа вместо переписки.
    /// </summary>
    public bool ShowGate => !IsSignedIn;

    /// <summary>
    /// Показывать индикатор первой загрузки переписки.
    /// </summary>
    public bool ShowLoading => IsSignedIn && IsLoading;

    /// <summary>
    /// Показывать ошибку загрузки с кнопкой «Повторить».
    /// </summary>
    public bool ShowLoadError => IsSignedIn && !IsLoading && LoadError is not null;

    /// <summary>
    /// Показывать ленту сообщений активного или закрытого обращения.
    /// </summary>
    public bool ShowThread =>
        IsSignedIn && !IsLoading && LoadError is null && VisibleDetail is not null;

    /// <summary>
    /// Показывать вводный экран: обращений нет, можно написать новый вопрос.
    /// </summary>
    public bool ShowIntro =>
        IsSignedIn && !IsLoading && LoadError is null && VisibleDetail is null;

    /// <summary>
    /// Показывать форму ввода: открыт активный чат или вводный экран.
    /// </summary>
    public bool ShowComposer =>
        IsSignedIn && !IsLoading && LoadError is null && _closedRequest is null;

    /// <summary>
    /// Показывать выбор темы: форма видна, активного обращения нет.
    /// </summary>
    public bool ShowTopicPicker => ShowComposer && _active is null;

    /// <summary>
    /// Показано закрытое обращение для чтения.
    /// </summary>
    public bool IsClosedView => _closedRequest is not null;

    /// <summary>
    /// Переписка только для чтения: обращение закрыто, ввод недоступен.
    /// </summary>
    public bool IsReadOnly => _closedRequest is not null;

    /// <summary>
    /// Открыто активное обращение.
    /// </summary>
    public bool IsActiveChatOpen => _active is not null;

    /// <summary>
    /// Есть что показать в шапке: тема и статус видимого обращения.
    /// </summary>
    public bool HasConversation => VisibleDetail is not null;

    /// <summary>
    /// Показывать действие закрытого обращения: «Начать новое обращение».
    /// </summary>
    public bool ShowClosedActions =>
        IsSignedIn && !IsLoading && LoadError is null && _closedRequest is not null;

    /// <summary>
    /// Подпись темы видимого обращения; <c>null</c>, когда переписки нет.
    /// </summary>
    public string? VisibleTopicLabel =>
        VisibleDetail is { } detail ? SupportText.Topic(detail.Topic) : null;

    /// <summary>
    /// Подпись статуса видимого обращения; <c>null</c>, когда переписки нет.
    /// </summary>
    public string? VisibleStatusLabel =>
        VisibleDetail is { } detail ? SupportText.Status(detail.Status) : null;

    /// <summary>
    /// Можно ли нажать «Отправить».
    /// </summary>
    public bool CanSend =>
        IsSignedIn
        && !IsSubmitting
        && ShowComposer
        && !string.IsNullOrWhiteSpace(Draft);

    /// <summary>
    /// Есть ошибка отправки, которую надо показать.
    /// </summary>
    public bool HasMessageError => ShowComposer && MessageError is not null;

    /// <summary>
    /// Показывать кнопку «Повторить» у ошибки отправки.
    /// </summary>
    public bool ShowMessageRetry => ShowComposer && MessageError is not null && CanRetryMessage;

    /// <summary>
    /// Есть пояснение после конфликта.
    /// </summary>
    public bool HasNotice => Notice is not null;

    /// <summary>
    /// В ленте есть сообщения.
    /// </summary>
    public bool HasMessages => Messages.Count > 0;

    /// <summary>
    /// Показывать строку «Сообщений пока нет.» в загруженной пустой переписке.
    /// </summary>
    public bool ShowMessagesEmpty => ShowThread && Messages.Count == 0;

    private SupportRequestDetailResponse? VisibleDetail => _closedRequest ?? _active;

    /// <summary>
    /// Проверяет сессию и читает активное обращение при появлении страницы.
    /// </summary>
    /// <remarks>
    /// Первый заход показывает индикатор, повторный — обновляет молча, оставляя ленту до
    /// ответа. Смена поколения сессии означает другой аккаунт: состояние прошлого
    /// пользователя забывается до любых запросов. Без сессии не уходит ни один запрос.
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

        await LoadActiveAsync(quiet: _hasLoadedActive, cancellationToken);
    }

    /// <summary>
    /// Тихо обновляет активный чат по таймеру страницы.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Вызывается страницей, пока она видима. Работает только когда показан открытый
    /// активный чат, не идёт отправка и нет уже идущего опроса. Тихий сбой не стирает
    /// переписку и не показывает ошибку; <c>401</c> гасит сессию и возвращает гейт.
    /// </para>
    /// <para>
    /// Если за время между тиками сменился аккаунт, состояние прошлого пользователя
    /// забывается, а новое читается с индикатором: опрашивать чужую переписку нельзя.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task PollAsync(CancellationToken cancellationToken = default)
    {
        if (!_isVisible)
        {
            return;
        }

        if (_loadedGeneration is { } loaded && loaded != _session.SessionGeneration)
        {
            ForgetAccountState();

            if (!_session.IsAuthenticated)
            {
                ApplySignedOutState();
                return;
            }

            IsSignedIn = true;
            IsSessionExpired = false;
            _loadedGeneration = _session.SessionGeneration;

            await LoadActiveAsync(quiet: false, cancellationToken);
            return;
        }

        if (!IsSignedIn)
        {
            return;
        }

        if (!_session.IsAuthenticated)
        {
            ApplySignedOutState();
            return;
        }

        if (IsSubmitting || _isPollInFlight)
        {
            return;
        }

        if (_active is null || _closedRequest is not null)
        {
            return;
        }

        _isPollInFlight = true;

        try
        {
            await LoadActiveAsync(quiet: true, cancellationToken);
        }
        finally
        {
            _isPollInFlight = false;
        }
    }

    /// <summary>
    /// Отправляет сообщение в активное обращение или создаёт новое обращение.
    /// </summary>
    /// <remarks>
    /// Возвращает <c>true</c> только после успеха сервера. Ошибка оставляет черновик на
    /// месте; повтор после сетевого сбоя, <c>429</c> или <c>5xx</c> шлёт тот же
    /// <c>clientMessageId</c>, пока текст и адресат не изменились. Конфликты <c>409</c>
    /// показывают пояснение и тихо перечитывают состояние; <c>401</c> возвращает гейт.
    /// </remarks>
    /// <returns><c>true</c>, если сообщение или обращение создано.</returns>
    public async Task<bool> SubmitAsync()
    {
        if (!IsSignedIn)
        {
            return false;
        }

        if (!_session.IsAuthenticated)
        {
            ApplySignedOutState();
            return false;
        }

        if (IsSubmitting)
        {
            return false;
        }

        if (_closedRequest is not null)
        {
            return false;
        }

        var text = Draft.Trim();

        if (text.Length == 0)
        {
            return false;
        }

        if (text.Length > SupportText.MessageMaxLength)
        {
            MessageError = MessageTooLongText;
            CanRetryMessage = false;
            return false;
        }

        if (!Enum.IsDefined(SelectedTopic))
        {
            MessageError = TopicInvalidText;
            CanRetryMessage = false;
            return false;
        }

        var stateVersion = _stateVersion;
        var active = _active;
        var draft = Draft;
        IsSubmitting = true;
        MessageError = null;
        CanRetryMessage = false;
        Notice = null;
        _activeGeneration++;

        try
        {
            if (active is not null)
            {
                return await SendToActiveAsync(active, text, draft, stateVersion);
            }

            return await CreateNewAsync(text, draft, stateVersion);
        }
        finally
        {
            if (stateVersion == _stateVersion)
            {
                IsSubmitting = false;
            }
        }
    }

    /// <summary>
    /// Выбирает тему обращения.
    /// </summary>
    /// <param name="topic">Тема из контракта API.</param>
    public void SelectTopic(SupportTopic topic) => SelectedTopic = topic;

    /// <summary>
    /// Сбрасывает экран в гейт входа и стирает данные пользователя.
    /// </summary>
    /// <remarks>
    /// Вызывается страницей по <see cref="TokenSession.SessionEnded"/> и самим ViewModel
    /// при <c>401</c>. Поколения сдвигаются, поэтому запоздавшие ответы не вернут чужую
    /// переписку; незавершённая отправка не тронет состояние нового аккаунта.
    /// </remarks>
    public void ApplySignedOutState()
    {
        ForgetAccountState();
        IsSignedIn = false;
    }

    /// <summary>
    /// Сообщает, видна ли страница: скрытая страница не отмечает обращения прочитанными.
    /// </summary>
    /// <remarks>
    /// По умолчанию страница считается видимой. Если она скрылась, пока запрос уже летел,
    /// ответ всё равно применится к ленте, но отметка прочтения не отправится; когда
    /// страница снова станет видимой, обычный опрос или загрузка отметит обращение.
    /// </remarks>
    /// <param name="isVisible">Страница на экране.</param>
    public void SetVisible(bool isVisible) => _isVisible = isVisible;

    partial void OnIsSignedInChanged(bool value) => NotifyViewState();

    partial void OnIsSessionExpiredChanged(bool value) => NotifyViewState();

    partial void OnIsLoadingChanged(bool value) => NotifyViewState();

    partial void OnLoadErrorChanged(string? value) => NotifyViewState();

    partial void OnDraftChanged(string value)
    {
        // Любая правка текста — новая попытка: старый ключ идемпотентности больше не подходит.
        _sendAttempt = null;
        _createAttempt = null;

        if (MessageError is not null)
        {
            MessageError = null;
        }

        if (CanRetryMessage)
        {
            CanRetryMessage = false;
        }

        NotifyViewState();
    }

    partial void OnSelectedTopicChanged(SupportTopic value)
    {
        foreach (var option in TopicOptions)
        {
            option.IsSelected = option.Topic == value;
        }

        _createAttempt = null;

        if (MessageError is not null)
        {
            MessageError = null;
        }

        if (CanRetryMessage)
        {
            CanRetryMessage = false;
        }

        NotifyViewState();
    }

    partial void OnIsSubmittingChanged(bool value) => NotifyViewState();

    partial void OnMessageErrorChanged(string? value) => NotifyViewState();

    partial void OnCanRetryMessageChanged(bool value) => NotifyViewState();

    partial void OnNoticeChanged(string? value) => NotifyViewState();

    [RelayCommand]
    private async Task SendAsync() => await SubmitAsync();

    [RelayCommand]
    private async Task RetryMessageAsync()
    {
        if (!ShowComposer || MessageError is null || !CanRetryMessage)
        {
            return;
        }

        await SubmitAsync();
    }

    [RelayCommand]
    private async Task RetryLoadAsync()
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
        await LoadActiveAsync(quiet: false, CancellationToken.None);
    }

    [RelayCommand]
    private void SelectTopic(SupportTopicOption? option)
    {
        if (option is null)
        {
            return;
        }

        SelectedTopic = option.Topic;
    }

    [RelayCommand]
    private async Task StartNewRequestAsync()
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

        _closedRequest = null;
        _sendAttempt = null;
        _createAttempt = null;
        Notice = null;
        MessageError = null;
        CanRetryMessage = false;
        ApplyVisibleMessages();
        NotifyViewState();

        if (_active is not null)
        {
            await LoadActiveAsync(quiet: true, CancellationToken.None);
        }
    }

    private async Task<bool> SendToActiveAsync(
        SupportRequestDetailResponse active,
        string text,
        string draft,
        int stateVersion)
    {
        var attempt = _sendAttempt;

        if (attempt is null
            || attempt.RequestId != active.Id
            || !string.Equals(attempt.Body, text, StringComparison.Ordinal))
        {
            attempt = new SendAttempt(active.Id, text, Guid.NewGuid().ToString("N"));
            _sendAttempt = attempt;
        }

        try
        {
            var message = await _supportApi.SendMessageAsync(
                active.Id,
                new SendSupportMessageRequest(attempt.Body, attempt.ClientMessageId));

            if (stateVersion != _stateVersion)
            {
                return false;
            }

            _mutationEpoch++;
            _sendAttempt = null;

            if (_active is { } live && live.Id == active.Id)
            {
                IReadOnlyList<SupportMessageResponse> messages = live.Messages.Any(
                    item => item.Id == message.Id)
                    ? live.Messages
                    : [.. live.Messages, message];

                _active = live with
                {
                    Status = SupportRequestStatus.AwaitingSupport,
                    LastMessageAt = message.CreatedAt,
                    Messages = messages,
                };

                ApplyVisibleMessages();
                NotifyViewState();
            }

            ClearDraftAfterSuccess(draft);

            return true;
        }
        catch (Exception exception)
        {
            return await HandleSendFailureAsync(exception, stateVersion);
        }
    }

    private async Task<bool> HandleSendFailureAsync(Exception exception, int stateVersion)
    {
        if (stateVersion != _stateVersion)
        {
            return false;
        }

        var failure = SupportErrors.Describe(exception, SendErrorText);

        if (failure.RequiresSignIn)
        {
            await EndSessionAsync();
            return false;
        }

        if (failure.IsClosed)
        {
            _sendAttempt = null;
            Notice = failure.Message;
            await LoadActiveAsync(quiet: true, CancellationToken.None);
            return false;
        }

        if (failure.IsNotFound)
        {
            _sendAttempt = null;
            MessageError = failure.Message;
            CanRetryMessage = false;
            await LoadActiveAsync(quiet: true, CancellationToken.None);
            return false;
        }

        if (failure.AlreadyActive
            || failure.Kind is SupportFailureKind.InvalidStatus or SupportFailureKind.Conflict)
        {
            _sendAttempt = null;
            Notice = failure.Message;
            await LoadActiveAsync(quiet: true, CancellationToken.None);
            return false;
        }

        MessageError = failure.Message;
        CanRetryMessage = failure.CanRetry;
        return false;
    }

    private async Task<bool> CreateNewAsync(string text, string draft, int stateVersion)
    {
        var topic = SelectedTopic;
        var attempt = _createAttempt;

        if (attempt is null
            || attempt.Topic != topic
            || !string.Equals(attempt.Message, text, StringComparison.Ordinal))
        {
            attempt = new CreateAttempt(topic, text, Guid.NewGuid().ToString("N"));
            _createAttempt = attempt;
        }

        try
        {
            var detail = await _supportApi.CreateRequestAsync(
                new CreateSupportRequestRequest(
                    attempt.Topic,
                    attempt.Message,
                    attempt.ClientMessageId));

            if (stateVersion != _stateVersion)
            {
                return false;
            }

            _mutationEpoch++;
            _createAttempt = null;
            _sendAttempt = null;
            _closedRequest = null;
            _active = detail;
            _hasLoadedActive = true;
            ApplyVisibleMessages();
            NotifyViewState();
            ClearDraftAfterSuccess(draft);
            await MarkReadIfNeededAsync(VisibleDetail, CancellationToken.None);
            return true;
        }
        catch (Exception exception)
        {
            return await HandleCreateFailureAsync(exception, stateVersion);
        }
    }

    private async Task<bool> HandleCreateFailureAsync(Exception exception, int stateVersion)
    {
        if (stateVersion != _stateVersion)
        {
            return false;
        }

        var failure = SupportErrors.Describe(exception, CreateErrorText);

        if (failure.RequiresSignIn)
        {
            await EndSessionAsync();
            return false;
        }

        if (failure.AlreadyActive)
        {
            _createAttempt = null;
            Notice = failure.Message;
            MessageError = null;
            CanRetryMessage = false;
            await LoadActiveAsync(quiet: true, CancellationToken.None);
            return false;
        }

        if (failure.IsClosed
            || failure.Kind is SupportFailureKind.InvalidStatus or SupportFailureKind.Conflict)
        {
            _createAttempt = null;
            Notice = failure.Message;
            await LoadActiveAsync(quiet: true, CancellationToken.None);
            return false;
        }

        if (failure.IsNotFound)
        {
            _createAttempt = null;
            MessageError = failure.Message;
            CanRetryMessage = false;
            await LoadActiveAsync(quiet: true, CancellationToken.None);
            return false;
        }

        MessageError = failure.Message;
        CanRetryMessage = failure.CanRetry;
        return false;
    }

    private async Task LoadActiveAsync(bool quiet, CancellationToken cancellationToken)
    {
        var generation = ++_activeGeneration;
        var mutationEpoch = _mutationEpoch;

        if (!quiet)
        {
            IsLoading = true;
            LoadError = null;
        }

        try
        {
            var request = await _supportApi.GetActiveRequestAsync(cancellationToken);

            if (generation != _activeGeneration || mutationEpoch != _mutationEpoch)
            {
                return;
            }

            if (request is not null)
            {
                if (request.Status == SupportRequestStatus.Closed)
                {
                    _active = null;
                    _closedRequest = request;
                    MessageError = null;
                    CanRetryMessage = false;
                }
                else
                {
                    _closedRequest = null;
                    _active = request;
                }

                _hasLoadedActive = true;
                ApplyVisibleMessages();
                NotifyViewState();
                await MarkReadIfNeededAsync(VisibleDetail, cancellationToken);
                return;
            }

            var previous = _active;

            if (previous is null || previous.Status == SupportRequestStatus.Closed)
            {
                _active = null;
                _hasLoadedActive = true;
                ApplyVisibleMessages();
                NotifyViewState();
                await MarkReadIfNeededAsync(VisibleDetail, cancellationToken);
                return;
            }

            SupportRequestDetailResponse detail;

            try
            {
                detail = await _supportApi.GetRequestAsync(previous.Id, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                if (generation != _activeGeneration)
                {
                    return;
                }

                var failure = SupportErrors.Describe(exception, LoadErrorText);

                if (failure.RequiresSignIn)
                {
                    await EndSessionAsync();
                    return;
                }

                if (mutationEpoch != _mutationEpoch)
                {
                    return;
                }

                if (failure.IsNotFound)
                {
                    _active = null;
                    _closedRequest = null;
                    _hasLoadedActive = true;
                    ApplyVisibleMessages();
                    NotifyViewState();
                }

                // Сеть или 5xx при чтении детали: ленту не трогаем, следующий тик повторит.
                return;
            }

            if (generation != _activeGeneration || mutationEpoch != _mutationEpoch)
            {
                return;
            }

            if (detail.Status == SupportRequestStatus.Closed)
            {
                _active = null;
                _closedRequest = detail;
                MessageError = null;
                CanRetryMessage = false;
            }
            else
            {
                _closedRequest = null;
                _active = detail;
            }

            _hasLoadedActive = true;
            ApplyVisibleMessages();
            NotifyViewState();
            await MarkReadIfNeededAsync(VisibleDetail, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            if (generation != _activeGeneration)
            {
                return;
            }

            var failure = SupportErrors.Describe(exception, LoadErrorText);

            if (failure.RequiresSignIn)
            {
                await EndSessionAsync();
                return;
            }

            if (mutationEpoch != _mutationEpoch)
            {
                return;
            }

            if (!quiet)
            {
                LoadError = failure.Message;
            }
        }
        finally
        {
            if (generation == _activeGeneration && !quiet)
            {
                IsLoading = false;
                NotifyViewState();
            }
        }
    }

    private async Task MarkReadIfNeededAsync(
        SupportRequestDetailResponse? detail,
        CancellationToken cancellationToken)
    {
        if (detail is null || !IsSignedIn || !_isVisible || !_readGate.TryBegin(detail))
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
            ClearLocalUnread(detail.Id);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Отмена страницы: тихо, следующий опрос попробует снова.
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

            // Остальные отказы отметки тихие: лента и ошибка загрузки не меняются.
        }
        finally
        {
            _readGate.Release(detail.Id);
        }
    }

    private void ClearLocalUnread(Guid requestId)
    {
        if (_active is { HasUnread: true } active && active.Id == requestId)
        {
            _active = active with { HasUnread = false };
        }

        if (_closedRequest is { HasUnread: true } closed && closed.Id == requestId)
        {
            _closedRequest = closed with { HasUnread = false };
        }
    }

    private void ClearDraftAfterSuccess(string draft)
    {
        if (string.Equals(Draft, draft, StringComparison.Ordinal))
        {
            Draft = string.Empty;
        }
    }

    private void ApplyVisibleMessages()
    {
        if (SupportMessageSync.Sync(
            Messages,
            VisibleDetail?.Messages ?? Array.Empty<SupportMessageResponse>()))
        {
            NotifyMessagesState();
        }
    }

    private void ForgetAccountState()
    {
        _stateVersion++;
        _activeGeneration++;
        _mutationEpoch++;
        _active = null;
        _closedRequest = null;
        _hasLoadedActive = false;
        _sendAttempt = null;
        _createAttempt = null;
        _readGate.Clear();

        Messages.Clear();
        Draft = string.Empty;
        SelectedTopic = SupportText.DefaultTopic;
        IsLoading = false;
        LoadError = null;
        IsSubmitting = false;
        MessageError = null;
        CanRetryMessage = false;
        Notice = null;

        NotifyViewState();
    }

    private async Task EndSessionAsync()
    {
        ApplySignedOutState();
        await _session.ClearAsync(CancellationToken.None);
        IsSessionExpired = true;
    }

    private void NotifyMessagesState()
    {
        OnPropertyChanged(nameof(HasMessages));
        OnPropertyChanged(nameof(ShowMessagesEmpty));
    }

    private void NotifyViewState()
    {
        OnPropertyChanged(nameof(ShowGate));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowLoadError));
        OnPropertyChanged(nameof(ShowThread));
        OnPropertyChanged(nameof(ShowIntro));
        OnPropertyChanged(nameof(ShowComposer));
        OnPropertyChanged(nameof(ShowTopicPicker));
        OnPropertyChanged(nameof(IsClosedView));
        OnPropertyChanged(nameof(IsReadOnly));
        OnPropertyChanged(nameof(IsActiveChatOpen));
        OnPropertyChanged(nameof(HasConversation));
        OnPropertyChanged(nameof(ShowClosedActions));
        OnPropertyChanged(nameof(VisibleTopicLabel));
        OnPropertyChanged(nameof(VisibleStatusLabel));
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(HasMessageError));
        OnPropertyChanged(nameof(ShowMessageRetry));
        OnPropertyChanged(nameof(HasNotice));
        OnPropertyChanged(nameof(HasMessages));
        OnPropertyChanged(nameof(ShowMessagesEmpty));
    }

    private sealed record SendAttempt(Guid RequestId, string Body, string ClientMessageId);

    private sealed record CreateAttempt(SupportTopic Topic, string Message, string ClientMessageId);
}
