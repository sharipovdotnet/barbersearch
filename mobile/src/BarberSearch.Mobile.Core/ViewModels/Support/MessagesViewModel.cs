using System.Collections.ObjectModel;
using System.Text.Json;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Api;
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
/// Без очереди в ленте только данные сервера: приветствий, автоответов, «печатает…» и
/// оптимистичных сообщений нет. Опрос идёт таймером страницы через <see cref="PollAsync"/> — Core не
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
/// <para>
/// С подключённым <see cref="IOfflineReader"/> активное обращение и лента закрытого
/// обращения читаются с локальным кэшем: активное обращение — под ключом
/// <c>user:support:active</c>, деталь по идентификатору — под <c>user:support:request:{id}</c>
/// (общий ключ с экраном детали). Ответ <c>null</c> активного обращения — законный результат
/// и тоже сохраняется: офлайн по нему открывается вводный экран. Показанные данные из кэша
/// помечаются <see cref="OfflineNotice"/>; опрос офлайн читает кэш без сети и не стирает
/// ленту, а без очереди отправка, создание и отметка прочитанным остаются онлайн-операциями.
/// После успешной отправки или создания снимок активного обращения перезаписывается текущей
/// лентой, чтобы следующий офлайн-опрос её не откатил. Отметка прочитанным остаётся онлайн
/// и при включённой очереди.
/// </para>
/// <para>
/// С включённой очередью отправка сообщения и создание обращения сначала ложатся в outbox.
/// Экран показывает временную строку ленты со статусом операции, а после подтверждения
/// сервером тихо перечитывает обращение и заменяет её серверным сообщением. Неподтверждённое
/// состояние живёт только в памяти: в кэш этапа 1 оно не пишется.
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

    // Ключи ресурсов кэша. Префикс user: добавляет CacheKeys.User: пространство принадлежит
    // текущей сессии и очищается при её завершении.
    private const string ActiveResource = "support:active";

    private readonly ISupportApi _supportApi;
    private readonly TokenSession _session;
    private readonly IOfflineReader? _offline;
    private readonly IOutbox? _outbox;
    private readonly IOutboxSync? _outboxSync;
    private readonly SupportReadGate _readGate = new();

    private SupportRequestDetailResponse? _active;
    private SupportRequestDetailResponse? _closedRequest;
    private SendAttempt? _sendAttempt;
    private CreateAttempt? _createAttempt;
    private List<OutboxOperation> _pendingOperations = [];
    private readonly HashSet<Guid> _pendingDropsOnFreshLoad = [];
    private readonly HashSet<Guid> _completedOperations = [];
    private readonly HashSet<Guid> _alreadyActiveNotified = [];
    private int _activeGeneration;
    private int _stateVersion;
    private int? _loadedGeneration;
    private int _mutationEpoch;
    private int _outboxReloadActive;
    private int _syncReloadActive;
    private int _syncReloadPending;
    private bool _hasLoadedActive;
    private bool _isPollInFlight;
    private bool _isVisible = true;

    /// <summary>
    /// Момент сохранения данных из кэша, которые сейчас показаны; <c>null</c> — показаны
    /// свежие данные или переписки на экране нет.
    /// </summary>
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Создаёт экран сообщений.
    /// </summary>
    /// <param name="supportApi">Активное обращение, история, создание и сообщения.</param>
    /// <param name="session">Сессия — источник правды о входе.</param>
    /// <param name="offline">
    /// Ридер офлайн-чтения; <c>null</c> — чтение идёт прямо в API, как до появления кэша.
    /// Параметр последний и необязательный: существующие вызовы (DI и тесты) остаются прежними.
    /// </param>
    /// <param name="outbox">
    /// Очередь отправки сообщений и создания обращения; <c>null</c> — прежний прямой путь в API.
    /// </param>
    /// <param name="outboxSync">
    /// Движок отправки очереди; <c>null</c> — экран не просит прогон при появлении и опросе.
    /// </param>
    public MessagesViewModel(
        ISupportApi supportApi,
        TokenSession session,
        IOfflineReader? offline = null,
        IOutbox? outbox = null,
        IOutboxSync? outboxSync = null)
    {
        ArgumentNullException.ThrowIfNull(supportApi);
        ArgumentNullException.ThrowIfNull(session);

        _supportApi = supportApi;
        _session = session;
        _offline = offline;
        _outbox = outbox;
        _outboxSync = outboxSync;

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
        IsSignedIn
        && !IsLoading
        && LoadError is null
        && (VisibleDetail is not null || HasVisiblePendingCreate);

    /// <summary>
    /// Показывать вводный экран: обращений нет, можно написать новый вопрос.
    /// </summary>
    public bool ShowIntro =>
        IsSignedIn
        && !IsLoading
        && LoadError is null
        && VisibleDetail is null
        && !HasVisiblePendingCreate;

    /// <summary>
    /// Показывать форму ввода: открыт активный чат или вводный экран.
    /// </summary>
    public bool ShowComposer =>
        IsSignedIn
        && !IsLoading
        && LoadError is null
        && _closedRequest is null
        && !HasVisiblePendingCreate;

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
    public bool HasConversation => VisibleDetail is not null || HasVisiblePendingCreate;

    /// <summary>
    /// Показывать действие закрытого обращения: «Начать новое обращение».
    /// </summary>
    public bool ShowClosedActions =>
        IsSignedIn && !IsLoading && LoadError is null && _closedRequest is not null;

    /// <summary>
    /// Подпись темы видимого обращения; <c>null</c>, когда переписки нет.
    /// </summary>
    public string? VisibleTopicLabel =>
        VisibleDetail is { } detail
            ? SupportText.Topic(detail.Topic)
            : TryGetPendingCreate(out _, out var pending) ? SupportText.Topic(pending.Topic) : null;

    /// <summary>
    /// Подпись статуса видимого обращения; <c>null</c>, когда переписки нет.
    /// </summary>
    public string? VisibleStatusLabel =>
        VisibleDetail is { } detail
        ? SupportText.RequesterStatus(detail.Status)
            : TryGetPendingCreate(out var operation, out _)
                ? OutboxText.Status(operation.Status)
                : null;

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

    /// <summary>
    /// Пометка «показаны сохранённые данные» с датой сохранения; <c>null</c>, когда данные
    /// свежие или переписки на экране нет.
    /// </summary>
    public string? OfflineNotice => _offlineSavedAt is { } at ? OfflineText.Notice(at) : null;

    /// <summary>
    /// Показывать ли пометку о сохранённых данных.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// В ленте есть неподтверждённая строка очереди.
    /// </summary>
    public bool HasPendingOperation => PrimaryPendingItem is not null;

    /// <summary>
    /// Статус неподтверждённой строки: «Ожидает отправки», «Отправляется…» или «Не отправлено».
    /// </summary>
    public string? PendingStatusText => PrimaryPendingItem?.PendingStatusText;

    /// <summary>
    /// Причина окончательного отказа неподтверждённой строки; <c>null</c>, пока её нет.
    /// </summary>
    public string? PendingFailureText => PrimaryPendingItem is { HasPendingFailure: true } item
        ? item.PendingFailureText
        : null;

    private SupportRequestDetailResponse? VisibleDetail => _closedRequest ?? _active;

    /// <summary>
    /// Вводный экран с неподтверждённым обращением: вместо формы показывается временная лента.
    /// </summary>
    private bool HasVisiblePendingCreate =>
        VisibleDetail is null && TryGetPendingCreate(out _, out _);

    /// <summary>
    /// Последняя показанная неподтверждённая строка ленты.
    /// </summary>
    private SupportMessageItem? PrimaryPendingItem
    {
        get
        {
            var items = BuildPendingItems();

            return items.Count == 0 ? null : items[items.Count - 1];
        }
    }

    /// <summary>
    /// Ключ кэша активного обращения.
    /// </summary>
    private static string ActiveCacheKey => CacheKeys.User(ActiveResource);

    /// <summary>
    /// Ключ кэша детали обращения; совпадает с ключом экрана детали.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <returns>Ключ пользовательского пространства кэша.</returns>
    private static string RequestCacheKey(Guid requestId) =>
        CacheKeys.User($"support:request:{requestId:D}");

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

        if (_outbox is not null && IsSignedIn)
        {
            await ApplyOutboxOverlayAsync(cancellationToken);

            if (TryGetUnnotifiedAlreadyActiveCreate(out _))
            {
                Notice = Loc.T("У вас уже есть активное обращение.");

                if (_active is null)
                {
                    await LoadActiveAsync(quiet: true, cancellationToken);
                    await ApplyOutboxOverlayAsync(cancellationToken);
                }
            }

            _outboxSync?.RequestSync(OutboxSyncTrigger.PullToRefresh);
        }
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

        // Идёт тихое перечитывание по delta: следующий тик опроса подождёт его конца.
        // Второй параллельный запрос не нужен, данные всё равно придут этим чтением.
        if (Volatile.Read(ref _syncReloadActive) != 0)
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

            if (_outbox is not null && IsSignedIn)
            {
                await ApplyOutboxOverlayAsync(cancellationToken);
                _outboxSync?.RequestSync(OutboxSyncTrigger.PullToRefresh);
            }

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

        _isPollInFlight = true;

        try
        {
            if (_outbox is not null)
            {
                _outboxSync?.RequestSync(OutboxSyncTrigger.ScreenTimer);

                var hadPendingCreate = TryGetPendingCreate(out _, out _);

                await ApplyOutboxOverlayAsync(cancellationToken);

                if (_active is null || _closedRequest is not null)
                {
                    // Обращение могло завершиться, пока экран показывал вводный экран или
                    // закрытую переписку: тогда серверное чтение покажет созданное обращение.
                    if (hadPendingCreate && !TryGetPendingCreate(out _, out _))
                    {
                        await LoadActiveAsync(quiet: true, cancellationToken);
                        await ApplyOutboxOverlayAsync(cancellationToken);
                    }
                    else if (TryGetUnnotifiedAlreadyActiveCreate(out _))
                    {
                        Notice = Loc.T("У вас уже есть активное обращение.");
                        await LoadActiveAsync(quiet: true, cancellationToken);
                        await ApplyOutboxOverlayAsync(cancellationToken);
                    }

                    return;
                }
            }

            if (_active is null || _closedRequest is not null)
            {
                return;
            }

            await LoadActiveAsync(quiet: true, cancellationToken);

            if (_outbox is not null)
            {
                await ApplyOutboxOverlayAsync(cancellationToken);
            }
        }
        finally
        {
            _isPollInFlight = false;
        }
    }

    /// <summary>
    /// Тихо перечитывает видимую переписку после события delta-синхронизации.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ресурс <c>support</c> — единственный, на который реагирует экран; остальные события
    /// игнорируются. Чтение идёт штатным путём этапа 1 (с обновлением снимка), а очередь
    /// заново накладывается поверх свежих серверных сообщений: неподтверждённые строки не
    /// исчезают до подтверждения сервером, а совпадающие по идентификатору сообщения не
    /// дублируются. Успех очереди здесь не показывается — событие delta не является
    /// подтверждением операции.
    /// </para>
    /// <para>
    /// Пока идёт отправка, опрос или перечитывание очереди, событие только запоминается:
    /// после текущего чтения выполняется один отложенный проход, но не параллельный запрос.
    /// Ошибка чтения остаётся тихой и не стирает показанную ленту и пометку офлайна.
    /// </para>
    /// </remarks>
    /// <param name="resource">Ресурс, принятый delta-движком.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnSyncAppliedAsync(
        SyncResource resource,
        CancellationToken cancellationToken = default)
    {
        if (resource != SyncResource.Support
            || !_isVisible
            || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (_loadedGeneration is { } loaded && loaded != _session.SessionGeneration)
        {
            // Событие принадлежит другому поколению сессии: штатный показ экрана сам
            // перестроит состояние, читать чужую переписку здесь нельзя.
            return;
        }

        if (!IsSignedIn)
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
    /// Один тихий проход перечитывания по событию delta с повторным наложением очереди.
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

        if (IsLoading || IsSubmitting || _isPollInFlight
            || Volatile.Read(ref _outboxReloadActive) != 0)
        {
            return;
        }

        try
        {
            if (_closedRequest is { } closed)
            {
                await RefreshClosedRequestAsync(closed, cancellationToken);
            }
            else
            {
                await LoadActiveAsync(quiet: true, cancellationToken);
            }

            if (_outbox is not null)
            {
                await ApplyOutboxOverlayAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Уход со страницы или отмена: показанные данные и пометка офлайна остаются.
        }
        catch (Exception)
        {
            // Delta-перечитывание — фоновая попытка: сбой не должен ломать ленту.
        }
    }

    /// <summary>
    /// Тихо перечитывает открытое закрытое обращение и его ленту.
    /// </summary>
    /// <remarks>
    /// Закрытое обращение показывается только для чтения, но оператор мог успеть добавить
    /// последнее сообщение до закрытия. Свежий ответ сети применяется через общую сверку
    /// ленты, поэтому дубли по идентификатору не появляются, а временные строки очереди
    /// остаются хвостом. Ответ из кэша этапа 1 не применяется: он не содержит новых данных
    /// и не должен менять пометку офлайна.
    /// </remarks>
    private async Task RefreshClosedRequestAsync(
        SupportRequestDetailResponse closed,
        CancellationToken cancellationToken)
    {
        var stateVersion = _stateVersion;
        var mutationEpoch = _mutationEpoch;
        OfflineResult<SupportRequestDetailResponse> result;

        try
        {
            result = await ReadRequestDetailAsync(closed.Id, cancellationToken);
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

            return;
        }

        if (stateVersion != _stateVersion
            || mutationEpoch != _mutationEpoch
            || result.FromCache
            || _closedRequest is not { } current
            || current.Id != closed.Id)
        {
            return;
        }

        var detail = result.Value;

        if (detail.Status == SupportRequestStatus.Closed)
        {
            _closedRequest = detail;
        }
        else
        {
            _closedRequest = null;
            _active = detail;
        }

        _hasLoadedActive = true;
        SetOfflineSavedAt(null);
        ApplyLoadedMessages(true);
        NotifyViewState();
        await MarkReadIfNeededAsync(VisibleDetail, cancellationToken);
    }

    /// <summary>
    /// Отправляет сообщение в активное обращение или создаёт новое обращение.
    /// </summary>
    /// <remarks>
    /// Без очереди возвращает <c>true</c> только после успеха сервера. Ошибка оставляет
    /// черновик на месте; повтор после сетевого сбоя, <c>429</c> или <c>5xx</c> шлёт тот же
    /// <c>clientMessageId</c>, пока текст и адресат не изменились. Конфликты <c>409</c>
    /// показывают пояснение и тихо перечитывают состояние; <c>401</c> возвращает гейт.
    /// С очередью успешная постановка уже очищает черновик: отправку и повтор выполняет
    /// движок, а серверное подтверждение приходит событием и перечитыванием ленты.
    /// </remarks>
    /// <returns>
    /// <c>true</c>, если сообщение или обращение создано (без очереди) либо поставлено в неё.
    /// </returns>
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
            if (_outbox is not null)
            {
                return await SubmitThroughOutboxAsync(active, text, draft, stateVersion);
            }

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

        var closedWasVisible = _closedRequest is not null;
        _closedRequest = null;
        _sendAttempt = null;
        _createAttempt = null;
        Notice = null;
        MessageError = null;
        CanRetryMessage = false;

        // Закрытая переписка больше не на экране: пометка о её сохранённых данных снимается,
        // если показан вводный экран, а не активный чат.
        if (closedWasVisible && _active is null)
        {
            SetOfflineSavedAt(null);
        }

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
                await SyncActiveCacheAsync(_active);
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
            SetOfflineSavedAt(null);
            ApplyVisibleMessages();
            NotifyViewState();
            await SyncActiveCacheAsync(detail);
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

    /// <summary>
    /// Ставит отправку сообщения или создание обращения в очередь и показывает временную строку.
    /// </summary>
    /// <remarks>
    /// Черновик очищается только после успешной постановки. Отказ хранилища оставляет форму
    /// как есть и показывает существующий текст ошибки; отсутствие владельца возвращает
    /// состояние входа. Серверное подтверждение приходит позже событием очереди.
    /// </remarks>
    private async Task<bool> SubmitThroughOutboxAsync(
        SupportRequestDetailResponse? active,
        string text,
        string draft,
        int stateVersion)
    {
        var create = active is null;
        var request = create
            ? OutboxOperations.CreateSupportRequest(SelectedTopic, text)
            : OutboxOperations.SendSupportMessage(active!.Id, text);
        OutboxEnqueueResult result;

        try
        {
            result = await _outbox!.EnqueueAsync(request);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        if (stateVersion != _stateVersion)
        {
            return false;
        }

        if (result.Outcome == OutboxOperationOutcome.Enqueued)
        {
            if (create)
            {
                _createAttempt = null;
            }
            else
            {
                _sendAttempt = null;
            }

            if (result.Operation is { } operation)
            {
                MergePendingOperation(operation);
            }

            ClearDraftAfterSuccess(draft);
            return true;
        }

        if (result.Outcome == OutboxOperationOutcome.NoSession)
        {
            ApplySignedOutState();
            return false;
        }

        MessageError = create ? CreateErrorText : SendErrorText;
        CanRetryMessage = true;
        return false;
    }

    /// <summary>
    /// Добавляет или обновляет операцию в показанной очереди без чтения хранилища.
    /// </summary>
    /// <remarks>
    /// Операция, уже подтверждённая событием <c>Completed</c>, не возвращается: иначе поздний
    /// ответ постановки воскресил бы временную строку после её удаления из очереди.
    /// </remarks>
    private void MergePendingOperation(OutboxOperation operation)
    {
        if (!IsSupportOperation(operation) || _completedOperations.Contains(operation.Id))
        {
            return;
        }

        var pending = new List<OutboxOperation>(_pendingOperations);

        pending.RemoveAll(item => item.Id == operation.Id);
        pending.Add(operation);
        _pendingOperations = pending;

        ApplyVisibleMessages();
        NotifyViewState();
    }

    /// <summary>
    /// Пересчитывает неподтверждённые строки по событию очереди.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Событие приходит с того потока, где изменилась очередь; переход на UI-поток — работа
    /// страницы. При подтверждении отправки лента сначала читается с сервера и только потом
    /// снимается временная строка, чтобы сообщение не мигнуло и не задвоилось.
    /// </para>
    /// <para>
    /// Подтверждение создания нового обращения и конфликт <c>409 alreadyActive</c> тихо
    /// перечитывают активное обращение. Одновременно идёт не больше одного перечитывания.
    /// </para>
    /// </remarks>
    /// <param name="args">Что изменилось в очереди и с какой операцией.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnOutboxChangedAsync(
        OutboxChangedEventArgs args,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (_outbox is null || !IsSignedIn || !IsSupportOperation(args.Operation))
        {
            return;
        }

        try
        {
            if (args.Kind == OutboxChangeKind.Completed)
            {
                _completedOperations.Add(args.Operation.Id);
                _pendingDropsOnFreshLoad.Add(args.Operation.Id);
                await ReloadAfterOutboxCompletedAsync(cancellationToken);
                return;
            }

            await ApplyOutboxOverlayAsync(cancellationToken);

            if (args.Kind == OutboxChangeKind.Deleted)
            {
                Notice = null;
            }

            if (args.Kind == OutboxChangeKind.Failed
                && IsAlreadyActiveCreate(args.Operation))
            {
                _alreadyActiveNotified.Add(args.Operation.Id);
                Notice = Loc.T("У вас уже есть активное обращение.");
                await ReloadAfterOutboxCompletedAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Уход со страницы или отмена: следующий показ применит очередь заново.
        }
    }

    /// <summary>
    /// Тихо перечитывает активное обращение после подтверждения операции.
    /// </summary>
    private async Task ReloadAfterOutboxCompletedAsync(CancellationToken cancellationToken)
    {
        if (!IsSignedIn || Interlocked.CompareExchange(ref _outboxReloadActive, 1, 0) != 0)
        {
            return;
        }

        try
        {
            await LoadActiveAsync(quiet: true, cancellationToken);
            await ApplyOutboxOverlayAsync(cancellationToken);
        }
        finally
        {
            Interlocked.Exchange(ref _outboxReloadActive, 0);
        }
    }

    /// <summary>
    /// Читает операции поддержки и накладывает их на ленту.
    /// </summary>
    private async Task ApplyOutboxOverlayAsync(CancellationToken cancellationToken)
    {
        if (_outbox is null || !IsSignedIn)
        {
            return;
        }

        var stateVersion = _stateVersion;
        IReadOnlyList<OutboxOperation> operations;

        try
        {
            operations = await _outbox.GetOperationsAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            // Очередь — подсказка поверх ленты: сбой чтения не должен её стирать.
            return;
        }

        if (stateVersion != _stateVersion)
        {
            return;
        }

        var pending = new List<OutboxOperation>();

        foreach (var operation in operations)
        {
            if (IsSupportOperation(operation))
            {
                pending.Add(operation);
            }
        }

        // Подтверждённая операция остаётся в ленте до свежего серверного ответа: она исчезнет
        // вместе с перечитыванием, а не раньше, иначе сообщение мигнёт.
        foreach (var dropped in _pendingDropsOnFreshLoad)
        {
            if (pending.Any(operation => operation.Id == dropped))
            {
                continue;
            }

            var kept = _pendingOperations.FirstOrDefault(operation => operation.Id == dropped);

            if (kept is not null)
            {
                pending.Add(kept);
            }
        }

        _pendingOperations = pending;

        ApplyVisibleMessages();
        NotifyViewState();
    }

    /// <summary>
    /// Применяет свежий серверный ответ, снимая подтверждённые временные строки.
    /// </summary>
    /// <param name="fresh">Ответ получен от сервера, а не из кэша этапа 1.</param>
    private void ApplyLoadedMessages(bool fresh)
    {
        if (fresh && _pendingDropsOnFreshLoad.Count > 0)
        {
            _pendingOperations = _pendingOperations
                .Where(operation => !_pendingDropsOnFreshLoad.Contains(operation.Id))
                .ToList();
            _pendingDropsOnFreshLoad.Clear();
        }

        ApplyVisibleMessages();
    }

    /// <summary>
    /// Собирает временные строки ленты по операциям очереди.
    /// </summary>
    private List<SupportMessageItem> BuildPendingItems()
    {
        if (_outbox is null || _pendingOperations.Count == 0)
        {
            return [];
        }

        var items = new List<SupportMessageItem>();

        if (VisibleDetail is { } detail)
        {
            var entityKey = OutboxEntityKeys.SupportRequest(detail.Id);

            foreach (var operation in _pendingOperations)
            {
                if (operation.Kind != OutboxOperationKind.SupportMessageSend
                    || !string.Equals(operation.EntityKey, entityKey, StringComparison.Ordinal))
                {
                    continue;
                }

                SupportMessageSendPayload? payload;

                try
                {
                    payload = JsonSerializer.Deserialize<SupportMessageSendPayload>(
                        operation.PayloadJson,
                        ApiJson.Options);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (payload is null
                    || payload.RequestId != detail.Id
                    || string.IsNullOrEmpty(payload.Body))
                {
                    continue;
                }

                items.Add(SupportMessageItem.CreatePending(operation, payload.Body, _outbox));
            }

            return items;
        }

        if (TryGetPendingCreate(out var create, out var message))
        {
            items.Add(SupportMessageItem.CreatePending(create, message.Message, _outbox));
        }

        return items;
    }

    /// <summary>
    /// Ищет неподтверждённое создание обращения последним нажатием пользователя.
    /// </summary>
    private bool TryGetPendingCreate(
        out OutboxOperation operation,
        out SupportRequestCreatePayload payload)
    {
        for (var index = _pendingOperations.Count - 1; index >= 0; index--)
        {
            var candidate = _pendingOperations[index];

            if (candidate.Kind != OutboxOperationKind.SupportRequestCreate
                || !string.Equals(
                    candidate.EntityKey,
                    OutboxEntityKeys.NewSupportRequest,
                    StringComparison.Ordinal))
            {
                continue;
            }

            SupportRequestCreatePayload? parsed;

            try
            {
                parsed = JsonSerializer.Deserialize<SupportRequestCreatePayload>(
                    candidate.PayloadJson,
                    ApiJson.Options);
            }
            catch (JsonException)
            {
                continue;
            }

            if (parsed is null || string.IsNullOrEmpty(parsed.Message))
            {
                continue;
            }

            operation = candidate;
            payload = parsed;
            return true;
        }

        operation = null!;
        payload = null!;
        return false;
    }

    /// <summary>
    /// Виды операций, которые показываются на этом экране.
    /// </summary>
    private static bool IsSupportOperation(OutboxOperation operation) =>
        operation.Kind is OutboxOperationKind.SupportMessageSend
            or OutboxOperationKind.SupportRequestCreate;

    /// <summary>
    /// Сервер отклонил создание, потому что активное обращение уже есть.
    /// </summary>
    private static bool IsAlreadyActiveCreate(OutboxOperation operation) =>
        operation.Kind == OutboxOperationKind.SupportRequestCreate
        && (string.Equals(
                operation.LastErrorCode,
                ApiErrorCodes.Support.AlreadyActive,
                StringComparison.Ordinal)
            || operation.LastErrorCodes.Contains(
                ApiErrorCodes.Support.AlreadyActive,
                StringComparer.Ordinal));

    /// <summary>
    /// Находит ещё не обработанный конфликт <c>409 alreadyActive</c> в очереди.
    /// </summary>
    /// <remarks>
    /// Состояние хранится в памяти: один и тот же отказ не должен заставлять экран
    /// перечитывать активное обращение на каждом тике опроса.
    /// </remarks>
    private bool TryGetUnnotifiedAlreadyActiveCreate(out OutboxOperation operation)
    {
        foreach (var candidate in _pendingOperations)
        {
            if (IsAlreadyActiveCreate(candidate) && _alreadyActiveNotified.Add(candidate.Id))
            {
                operation = candidate;
                return true;
            }
        }

        operation = null!;
        return false;
    }

    private async Task<bool> LoadActiveAsync(bool quiet, CancellationToken cancellationToken)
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
            var activeResult = await ReadActiveRequestAsync(mutationEpoch, cancellationToken);

            if (generation != _activeGeneration || mutationEpoch != _mutationEpoch)
            {
                return false;
            }

            var request = activeResult.Value;
            var activeSavedAt = activeResult.FromCache ? activeResult.SavedAt : null;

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
                SetOfflineSavedAt(activeSavedAt);
                ApplyLoadedMessages(!activeResult.FromCache);
                NotifyViewState();
                await MarkReadIfNeededAsync(
                    VisibleDetail,
                    cancellationToken,
                    activeSavedAt is not null);
                return !activeResult.FromCache;
            }

            var previous = _active;

            if (previous is null || previous.Status == SupportRequestStatus.Closed)
            {
                _active = null;
                _hasLoadedActive = true;

                // Без видимой переписки экран показывает вводный. Если закрытое обращение уже
                // открыто и остаётся на экране, его происхождение пометка не меняет.
                if (_closedRequest is null)
                {
                    SetOfflineSavedAt(activeSavedAt);
                }

                ApplyLoadedMessages(!activeResult.FromCache);
                NotifyViewState();
                await MarkReadIfNeededAsync(
                    VisibleDetail,
                    cancellationToken,
                    activeSavedAt is not null || HasOfflineNotice);
                return !activeResult.FromCache;
            }

            SupportRequestDetailResponse detail;
            DateTimeOffset? detailSavedAt;
            var detailFromCache = false;

            try
            {
                var detailResult = await ReadRequestDetailAsync(previous.Id, cancellationToken);
                detail = detailResult.Value;
                detailFromCache = detailResult.FromCache;
                detailSavedAt = detailResult.FromCache ? detailResult.SavedAt : null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception exception)
            {
                if (generation != _activeGeneration)
                {
                    return false;
                }

                var failure = SupportErrors.Describe(exception, LoadErrorText);

                if (failure.RequiresSignIn)
                {
                    await EndSessionAsync();
                    return false;
                }

                if (mutationEpoch != _mutationEpoch)
                {
                    return false;
                }

                if (failure.IsNotFound)
                {
                    _active = null;
                    _closedRequest = null;
                    _hasLoadedActive = true;
                    SetOfflineSavedAt(null);
                    ApplyLoadedMessages(true);
                    NotifyViewState();
                    return true;
                }

                // Сеть или 5xx при чтении детали: ленту не трогаем, следующий тик повторит.
                return false;
            }

            if (generation != _activeGeneration || mutationEpoch != _mutationEpoch)
            {
                return false;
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
            SetOfflineSavedAt(detailSavedAt);
            ApplyLoadedMessages(!detailFromCache);
            NotifyViewState();
            await MarkReadIfNeededAsync(
                VisibleDetail,
                cancellationToken,
                detailSavedAt is not null);
            return !detailFromCache;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception)
        {
            if (generation != _activeGeneration)
            {
                return false;
            }

            var failure = SupportErrors.Describe(exception, LoadErrorText);

            if (failure.RequiresSignIn)
            {
                await EndSessionAsync();
                return false;
            }

            if (mutationEpoch != _mutationEpoch)
            {
                return false;
            }

            if (!quiet)
            {
                LoadError = failure.Message;
                SetOfflineSavedAt(null);
            }

            return false;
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

    /// <summary>
    /// Читает активное обращение через ридер, а без него — прямо из API.
    /// </summary>
    /// <remarks>
    /// Ответ <c>null</c> («активного обращения нет») — законный результат и сохраняется как
    /// есть, чтобы офлайн открывался вводный экран. Если за время запроса успешная отправка
    /// или создание уже изменили ленту, в кэш возвращается текущее показанное состояние:
    /// запоздалый ответ не должен откатить его в локальной копии (экран такой ответ всё равно
    /// отбрасывает по поколению изменения).
    /// </remarks>
    /// <param name="mutationEpoch">Поколение изменений ленты на старте загрузки.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Активное обращение и признак, пришло ли оно из кэша.</returns>
    private async Task<OfflineResult<SupportRequestDetailResponse?>> ReadActiveRequestAsync(
        int mutationEpoch,
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            var active = await _supportApi.GetActiveRequestAsync(cancellationToken);

            return new OfflineResult<SupportRequestDetailResponse?>(active, false, null);
        }

        return await _offline.ReadAsync(
            ActiveCacheKey,
            async ct =>
            {
                var active = await _supportApi.GetActiveRequestAsync(ct);

                return mutationEpoch != _mutationEpoch ? _active : active;
            },
            CacheDurations.UserData,
            cancellationToken);
    }

    /// <summary>
    /// Читает деталь обращения через ридер, а без него — прямо из API.
    /// </summary>
    /// <remarks>
    /// Ключ совпадает с ключом экрана детали: один ресурс — один ключ. Терминальные отказы
    /// (<c>401</c>, <c>404</c>) ридер кэшем не подменяет, поэтому закрытие и исчезновение
    /// обращения экран по-прежнему разбирает сам.
    /// </remarks>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Деталь обращения и признак, пришла ли она из кэша.</returns>
    private async Task<OfflineResult<SupportRequestDetailResponse>> ReadRequestDetailAsync(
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
            ct => _supportApi.GetRequestAsync(requestId, ct),
            CacheDurations.UserData,
            cancellationToken);
    }

    /// <summary>
    /// Перезаписывает сохранённое активное обращение текущей показанной лентой.
    /// </summary>
    /// <remarks>
    /// Нужен после успешной отправки или создания: иначе следующий офлайн-опрос отдал бы
    /// сохранённую ленту «до» действия и стёр бы новое сообщение с экрана. Ридер пишет кэш
    /// только при доступной сети; отсутствие ридера, сети или сбой записи не превращают
    /// состоявшееся действие в ошибку экрана.
    /// </remarks>
    /// <param name="active">Текущее активное обращение либо <c>null</c>.</param>
    private async Task SyncActiveCacheAsync(SupportRequestDetailResponse? active)
    {
        if (_offline is null || !_session.IsAuthenticated)
        {
            return;
        }

        try
        {
            await _offline.ReadAsync(
                ActiveCacheKey,
                _ => Task.FromResult(active),
                CacheDurations.UserData,
                CancellationToken.None);
        }
        catch (Exception)
        {
            // Кэш — вспомогательная копия: действие уже состоялось, и его результат не должен
            // зависеть от того, удалось ли перезаписать снимок.
        }
    }

    /// <summary>
    /// Запоминает момент сохранения показанных данных из кэша и поднимает уведомления пометки.
    /// </summary>
    /// <remarks>
    /// Свежее чтение или переход к локальному вводному экрану передают <c>null</c> и снимают
    /// пометку; сбой чтения её не трогает, потому что показанные данные при этом остаются
    /// прежними.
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

    /// <summary>
    /// Отмечает видимое обращение прочитанным, если это нужно и страница видима.
    /// </summary>
    /// <remarks>
    /// Показанные из кэша данные не отмечаются: отметка прочтения — онлайн-операция, а
    /// офлайн-опрос не должен уходить в сеть. Следующее свежее чтение отметит обращение как
    /// обычно.
    /// </remarks>
    /// <param name="detail">Видимое обращение.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <param name="fromCache">Обращение показано из локального кэша.</param>
    private async Task MarkReadIfNeededAsync(
        SupportRequestDetailResponse? detail,
        CancellationToken cancellationToken,
        bool fromCache = false)
    {
        if (detail is null || fromCache || !IsSignedIn || !_isVisible || !_readGate.TryBegin(detail))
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
        var changed = SupportMessageSync.Sync(
            Messages,
            VisibleDetail?.Messages ?? Array.Empty<SupportMessageResponse>());

        if (_outbox is not null)
        {
            changed |= SupportMessageSync.SyncPending(Messages, BuildPendingItems());
        }

        if (changed)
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
        _pendingOperations = [];
        _pendingDropsOnFreshLoad.Clear();
        _completedOperations.Clear();
        _alreadyActiveNotified.Clear();

        Messages.Clear();
        Draft = string.Empty;
        SelectedTopic = SupportText.DefaultTopic;
        IsLoading = false;
        LoadError = null;
        IsSubmitting = false;
        MessageError = null;
        CanRetryMessage = false;
        Notice = null;
        SetOfflineSavedAt(null);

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
        OnPropertyChanged(nameof(HasPendingOperation));
        OnPropertyChanged(nameof(PendingStatusText));
        OnPropertyChanged(nameof(PendingFailureText));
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
