using System.Collections.ObjectModel;
using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Admin;

/// <summary>
/// Карточка обращения в поддержку для администратора: шапка, переписка, контекст клиента,
/// ответ, закрытие и переоткрытие.
/// </summary>
/// <remarks>
/// <para>
/// Повторяет веб-карточку (<c>frontend/src/components/admin/support-detail.tsx</c>,
/// <c>support-customer-context.tsx</c>, <c>hooks/use-admin-support-request.ts</c> и
/// <c>lib/admin-support.ts</c>): те же поля клиента, последние брони, пузыри переписки,
/// шаблоны ответа и правила ошибок <c>support.*</c>. Данные приходят отдельным запросом
/// <c>GET api/admin/support/requests/{id}</c> — локальной копии у карточки нет.
/// </para>
/// <para>
/// Отличия телефона от веба:
/// </para>
/// <list type="bullet">
/// <item><description>
/// Опрос раз в 12 секунд ведёт страница: Core не знает о видимости и таймерах, поэтому
/// страница зовёт <see cref="AutoRefreshAsync"/> только пока карточка на экране.
/// </description></item>
/// <item><description>
/// Контекст клиента на узком экране свёрнут по умолчанию и открывается вторым нажатием
/// (<see cref="ToggleCustomerContextCommand"/>), а не занимает колонку рядом с лентой.
/// </description></item>
/// <item><description>
/// Закрытие страница подтверждает своим диалогом, а переоткрытие выполняет сразу; ViewModel
/// только делает запрос и показывает результат, как веб показывает объявление
/// <c>role="status"</c>.
/// </description></item>
/// </list>
/// <para>
/// Введённый черновик, ошибка ответа, объявление и раскрытый контекст не трогаются тихим
/// обновлением: иначе опрос стирал бы текст, который человек набирает. Первое чтение и
/// «Повторить» показывают индикатор, возврат на страницу и тик таймера обновляют карточку
/// молча. Поколения отбрасывают запоздавшие ответы: они не должны вернуть чужую переписку
/// после смены обращения или завершения сессии.
/// </para>
/// <para>
/// С переданным <see cref="IOfflineReader"/> карточка целиком (шапка, контекст клиента, лента и
/// брони) читается через локальный кэш под ключом <c>user:admin:support-request:{id}</c>: в
/// офлайне показывается последняя сохранённая копия с пометкой <see cref="OfflineNotice"/>, а
/// терминальные ответы (<c>401</c>, <c>403</c>, <c>404</c>) кэшем не подменяются. Ответ,
/// закрытие, переоткрытие и отметка прочтения — записи и идут только в сеть: карточка из кэша
/// отметку прочтения не отправляет, а неудачное действие не меняет ни кэш, ни показанное
/// состояние. Без ридера (<c>offline: null</c>) поведение и тексты прежние.
/// </para>
/// </remarks>
public sealed partial class AdminSupportRequestViewModel : ObservableObject
{
    /// <summary>
    /// Наибольшая длина ответа оператора — тот же предел, что проверяет домен (1..2000).
    /// </summary>
    public const int MaxMessageLength = SupportText.MessageMaxLength;

    private static string LoadErrorText => Loc.T("Не удалось загрузить обращение.");

    private static string SendFailedText => Loc.T("Не удалось отправить ответ. Попробуйте ещё раз.");

    private static string CloseFailedText => Loc.T("Не удалось закрыть обращение. Попробуйте ещё раз.");

    private static string ReopenFailedText => Loc.T(
        "Не удалось переоткрыть обращение. Попробуйте ещё раз.");

    private static string SentText => Loc.T("Ответ отправлен.");

    private static string ClosedText => Loc.T("Обращение закрыто.");

    private static string ReopenedText => Loc.T("Обращение переоткрыто.");

    private readonly IAdminSupportApi _api;
    private readonly TokenSession _session;
    private readonly TimeProvider _timeProvider;
    private readonly AutoRetryLoop _autoRetry;
    private readonly IOfflineReader? _offline;

    private Guid _requestId;
    private bool _hasRequestId;
    private bool _hasLoaded;
    private int _generation;
    private bool _isPageVisible;
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Идёт чтение карточки: первое, тихое или попытка цикла.
    /// </summary>
    /// <remarks>
    /// Нужен отдельно от поколения и <see cref="ShowLoading"/>: тихое обновление не поднимает
    /// индикатор, поэтому <see cref="AutoRefreshAsync"/> по нему не узнал бы, что чтение уже
    /// летит. Флаг снимает только хозяин поколения, а действие, начавшее новое поколение,
    /// снимает его само — иначе запоздавший ответ прошлого чтения оставил бы флаг навсегда.
    /// </remarks>
    private bool _isLoadingDetail;

    /// <summary>
    /// Вид последнего сбоя первого чтения: по нему решает цикл автоповтора.
    /// </summary>
    /// <remarks>
    /// Запоминается для каждого неуспеха, а не только для повторяемого: иначе «транспорт,
    /// потом 403» оставил бы в памяти старый <see cref="ApiFailureKind.Transport"/>, и
    /// «Повторить» снова запустил бы цикл на отказе, который не изменится.
    /// </remarks>
    private ApiFailureKind _readFailureKind;

    /// <summary>
    /// Обращение, по которому отметка прочтения уже отправлялась в этой жизни экрана.
    /// </summary>
    /// <remarks>
    /// Веб хранит <c>readAttemptedRef</c> на экране: отметка уходит один раз на обращение,
    /// опрос с <c>hasUnread = false</c> запроса не делает. Повторное открытие карточки — это
    /// новая жизнь экрана, поэтому сбрасывается в <see cref="Initialize"/>.
    /// </remarks>
    private Guid? _readAttemptedFor;

    /// <summary>
    /// Ключ идемпотентности ответа: создаётся один раз на попытку и переиспользуется после
    /// сетевого сбоя, <c>429</c> и <c>5xx</c>.
    /// </summary>
    /// <remarks>
    /// Пока ключ жив, повтор с тем же текстом не создаёт дубль. Успех, неисправимый <c>4xx</c>,
    /// завершение сессии и смена обращения его забывают: следующая попытка — новое сообщение.
    /// </remarks>
    private string? _clientMessageId;

    /// <summary>
    /// Раскрыт контекст клиента: на телефоне он свёрнут по умолчанию.
    /// </summary>
    private bool _isCustomerContextVisible;

    /// <summary>
    /// Создаёт карточку обращения.
    /// </summary>
    /// <param name="api">Чтение, ответ, отметка прочтения, закрытие и переоткрытие.</param>
    /// <param name="session">Сессия: <c>401</c> гасит пару и показывает состояние входа.</param>
    /// <param name="timeProvider">Часы: «Регистрация» и год момента считаются от них.</param>
    /// <param name="autoRetry">
    /// Цикл автоповтора чтения; <c>null</c> — собственный цикл с обычным расписанием.
    /// </param>
    /// <param name="offline">
    /// Ридер с локальным кэшем; <c>null</c> — читать карточку напрямую из API, как до
    /// офлайн-режима.
    /// </param>
    public AdminSupportRequestViewModel(
        IAdminSupportApi api,
        TokenSession session,
        TimeProvider? timeProvider = null,
        AutoRetryLoop? autoRetry = null,
        IOfflineReader? offline = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(session);

        _api = api;
        _session = session;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _offline = offline;

        _autoRetry = autoRetry ?? new AutoRetryLoop();
        _autoRetry.StateChanged += OnAutoRetryStateChanged;

        Templates = AdminSupportText.ReplyTemplates();
    }

    /// <summary>
    /// Лента переписки в порядке ответа сервера.
    /// </summary>
    /// <remarks>
    /// Синхронизируется минимальным изменением (<see cref="AdminSupportMessageSync"/>):
    /// неизменный опрос не поднимает <c>CollectionChanged</c> и не дёргает прокрутку.
    /// </remarks>
    public ObservableCollection<AdminSupportMessageItem> Messages { get; } = [];

    /// <summary>
    /// Последние брони клиента из ответа сервера; время каждой — в поясе её салона.
    /// </summary>
    /// <remarks>
    /// Коллекция пересобирается только когда изменились строки: тихий опрос с теми же
    /// бронями не должен сбрасывать список и мигать карточкой.
    /// </remarks>
    public ObservableCollection<AdminSupportBookingItem> RecentBookings { get; } = [];

    /// <summary>
    /// Три заготовки ответа оператора в порядке веба: приветствие, проверка, закрытие.
    /// </summary>
    public IReadOnlyList<AdminSupportReplyTemplate> Templates { get; }

    /// <summary>
    /// Идёт первая загрузка: индикатор вместо карточки.
    /// </summary>
    [ObservableProperty]
    private bool _showLoading = true;

    /// <summary>
    /// Ошибка первого чтения; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    private string? _readError;

    /// <summary>
    /// Цикл сам повторяет чтение: под причиной ошибки видна строка «Пробуем снова…».
    /// </summary>
    [ObservableProperty]
    private bool _isAutoRetrying;

    /// <summary>
    /// Чтение не удалось: причина и «Повторить».
    /// </summary>
    [ObservableProperty]
    private bool _showError;

    /// <summary>
    /// Обращения нет: возможно, ссылка устарела.
    /// </summary>
    [ObservableProperty]
    private bool _showNotFound;

    /// <summary>
    /// Сервер ответил <c>403</c>: роль не администратор, данные не показываются.
    /// </summary>
    [ObservableProperty]
    private bool _showForbidden;

    /// <summary>
    /// Сервер ответил <c>401</c>: пары токенов больше нет, нужен вход.
    /// </summary>
    [ObservableProperty]
    private bool _showSignInRequired;

    /// <summary>
    /// Карточка загружена и показывается.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    [NotifyPropertyChangedFor(nameof(ShowComposer))]
    [NotifyPropertyChangedFor(nameof(ShowClosedNotice))]
    private bool _showContent;

    /// <summary>
    /// Ошибка тихого обновления; карточка при этом остаётся на экране.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRefreshError))]
    private string? _refreshError;

    /// <summary>
    /// Имя клиента для шапки: полное имя, а если оно пусто — email.
    /// </summary>
    [ObservableProperty]
    private string _customerName = string.Empty;

    /// <summary>
    /// Email клиента из админского ответа.
    /// </summary>
    [ObservableProperty]
    private string _customerEmail = string.Empty;

    /// <summary>
    /// Инициалы для заглушки аватара: «ЕК» или первая буква email.
    /// </summary>
    [ObservableProperty]
    private string _initials = string.Empty;

    /// <summary>
    /// Подпись темы: «Запись», «Оплата», «Аккаунт» или «Другое».
    /// </summary>
    [ObservableProperty]
    private string _topicLabel = string.Empty;

    /// <summary>
    /// Подпись статуса обращения.
    /// </summary>
    [ObservableProperty]
    private string _statusLabel = string.Empty;

    /// <summary>
    /// Строка «Создано 10 дек. 10:05» в поясе устройства.
    /// </summary>
    [ObservableProperty]
    private string _createdText = string.Empty;

    /// <summary>
    /// Роль клиента: «Клиент», «Мастер» или «Администратор».
    /// </summary>
    [ObservableProperty]
    private string _roleText = string.Empty;

    /// <summary>
    /// Момент регистрации клиента в поясе устройства; год — только не текущий.
    /// </summary>
    [ObservableProperty]
    private string _registrationText = string.Empty;

    /// <summary>
    /// Подтверждение email: «Да» или «Нет».
    /// </summary>
    [ObservableProperty]
    private string _emailVerifiedText = string.Empty;

    /// <summary>
    /// Доступ к сервису: «Активен» или «Заблокирован».
    /// </summary>
    [ObservableProperty]
    private string _accessText = string.Empty;

    /// <summary>
    /// Обращение закрыто: композер прячется, вместо него подсказка о переоткрытии.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    [NotifyPropertyChangedFor(nameof(ShowComposer))]
    [NotifyPropertyChangedFor(nameof(ShowClosedNotice))]
    private bool _isClosed;

    /// <summary>
    /// Обращение ждёт ответа поддержки — рабочая очередь.
    /// </summary>
    [ObservableProperty]
    private bool _isAwaitingSupport;

    /// <summary>
    /// Обращение ждёт ответа клиента.
    /// </summary>
    [ObservableProperty]
    private bool _isAwaitingCustomer;

    /// <summary>
    /// Черновик ответа оператора: единственное поле, которое сохраняет ввод.
    /// </summary>
    /// <remarks>
    /// Двусторонняя привязка: правка снимает старую ошибку отправки, потому что она
    /// относилась к прежнему тексту. Ключ идемпотентности при правке не сбрасывается — веб
    /// тоже держит его до успеха или неисправимого отказа.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    private string _draft = string.Empty;

    /// <summary>
    /// Ошибка отправки ответа; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReplyError))]
    private string? _replyError;

    /// <summary>
    /// Ошибка закрытия или переоткрытия; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionError))]
    private string? _actionError;

    /// <summary>
    /// Успешное объявление шапки: «Ответ отправлен.», «Обращение закрыто.» и т. п.
    /// </summary>
    /// <remarks>
    /// Сбрасывается в начале следующего действия и не трогается тихим обновлением, чтобы
    /// объявление не исчезало на ближайшем тике опроса.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnnouncement))]
    private string? _announcement;

    /// <summary>
    /// Ответ отправляется: повторное нажатие игнорируется.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    private bool _isSending;

    /// <summary>
    /// Идёт закрытие или переоткрытие: повторное нажатие игнорируется.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    private bool _isActing;

    /// <summary>
    /// Ошибка тихого обновления есть.
    /// </summary>
    public bool HasRefreshError => !string.IsNullOrEmpty(RefreshError);

    /// <summary>
    /// Контекст клиента раскрыт: по умолчанию свёрнут, открывается командой.
    /// </summary>
    /// <remarks>
    /// Тихий опрос не меняет это решение человека; сбрасывается только при открытии другого
    /// обращения и завершении сессии.
    /// </remarks>
    public bool IsCustomerContextVisible
    {
        get => _isCustomerContextVisible;
        private set
        {
            if (SetProperty(ref _isCustomerContextVisible, value))
            {
                OnPropertyChanged(nameof(CustomerContextToggleText));
            }
        }
    }

    /// <summary>
    /// Подпись кнопки контекста клиента: «Клиент и брони» в свёрнутом виде и
    /// «Скрыть клиента и брони» в раскрытом.
    /// </summary>
    /// <remarks>
    /// Экран привязывает к этому тексту настоящую кнопку, поэтому подпись служит и её
    /// доступным именем для экранного диктора: человек слышит действие, которое выполнит
    /// нажатие, а не только название раздела. Текст меняется вместе с
    /// <see cref="IsCustomerContextVisible"/> и читает язык при каждом обращении, как
    /// остальные подписи экрана.
    /// </remarks>
    public string CustomerContextToggleText => IsCustomerContextVisible
        ? Loc.T("Скрыть клиента и брони")
        : Loc.T("Клиент и брони");

    /// <summary>
    /// Есть последние брони клиента.
    /// </summary>
    public bool HasRecentBookings => RecentBookings.Count > 0;

    /// <summary>
    /// Последних броней нет: карточка объясняет пустое место, как веб.
    /// </summary>
    public bool HasNoRecentBookings => RecentBookings.Count == 0;

    /// <summary>
    /// Есть ошибка ответа.
    /// </summary>
    public bool HasReplyError => !string.IsNullOrEmpty(ReplyError);

    /// <summary>
    /// Есть ошибка закрытия или переоткрытия.
    /// </summary>
    public bool HasActionError => !string.IsNullOrEmpty(ActionError);

    /// <summary>
    /// Есть объявление об успехе.
    /// </summary>
    public bool HasAnnouncement => !string.IsNullOrEmpty(Announcement);

    /// <summary>
    /// Идёт запрос: ответ, закрытие или переоткрытие.
    /// </summary>
    public bool IsBusy => IsSending || IsActing;

    /// <summary>
    /// Ответ можно отправить: карточка показана, обращение открыто, запрос не летит и
    /// черновик не пустой.
    /// </summary>
    public bool CanSend =>
        ShowContent && !IsClosed && !IsBusy && Draft.Trim().Length > 0;

    /// <summary>
    /// Действие с обращением доступно: карточка показана и запрос не летит.
    /// </summary>
    public bool CanAct => ShowContent && !IsBusy;

    /// <summary>
    /// Композер ответа виден: карточка показана и обращение не закрыто.
    /// </summary>
    public bool ShowComposer => ShowContent && !IsClosed;

    /// <summary>
    /// Подсказка «Обращение закрыто. Переоткройте, чтобы ответить.» видна.
    /// </summary>
    public bool ShowClosedNotice => ShowContent && IsClosed;

    /// <summary>
    /// Пометка «данные из кэша» для показанной карточки; <c>null</c>, когда карточка свежая.
    /// </summary>
    /// <remarks>
    /// Карточка читается одной деталью, поэтому это момент сохранения именно её копии — со
    /// всей перепиской и контекстом клиента. Пометка снимается после свежего чтения сети, а
    /// также когда карточка скрыта (сбой, отказ, «не найдено», вход) или заменена ответом
    /// действия: она объясняет только реально показанные сохранённые данные.
    /// </remarks>
    public string? OfflineNotice => _offlineSavedAt is { } at ? OfflineText.Notice(at) : null;

    /// <summary>
    /// Показывать пометку о сохранённых данных.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// Завершается, когда цикл автоповтора останавливается: тесты ждут его вместо пауз.
    /// </summary>
    internal Task AutoRetryCompletion => _autoRetry.Completion;

    /// <summary>
    /// Цикл автоповтора чтения: тестам нужен счётчик попыток.
    /// </summary>
    internal AutoRetryLoop AutoRetry => _autoRetry;

    /// <summary>
    /// Запоминает обращение, которое показывает страница, и сбрасывает карточку.
    /// </summary>
    /// <remarks>
    /// Идентификатор приходит из маршрута Shell, а не из ответа: карточка всегда читается
    /// отдельным запросом. Запрос здесь не отправляется — его делает
    /// <see cref="InitializeAsync"/>; сброс нужен, чтобы при переходе к другому обращению
    /// старые строки, черновик и ошибки не мелькали под новым заголовком.
    /// </remarks>
    /// <param name="requestId">Идентификатор обращения из маршрута.</param>
    /// <exception cref="ArgumentException">Идентификатор пустой.</exception>
    public void Initialize(Guid requestId)
    {
        if (requestId == Guid.Empty)
        {
            throw new ArgumentException(
                "Идентификатор обращения не может быть пустым.",
                nameof(requestId));
        }

        StopAutoRetryLoop();

        _requestId = requestId;
        _hasRequestId = true;
        _hasLoaded = false;
        _generation++;
        _readAttemptedFor = null;
        _readFailureKind = ApiFailureKind.None;
        _isLoadingDetail = false;
        _clientMessageId = null;

        IsSending = false;
        IsActing = false;
        ReadError = null;
        RefreshError = null;
        Draft = string.Empty;
        ReplyError = null;
        ActionError = null;
        Announcement = null;
        IsCustomerContextVisible = false;

        ClearDetail();

        ApplyState(PageState.Loading);
    }

    /// <summary>
    /// Читает карточку: первый раз с индикатором, при возврате на страницу — тихо.
    /// </summary>
    /// <remarks>
    /// Вызывается при каждом появлении страницы. Возврат из другого экрана — это и есть
    /// обновление: переписка, статус и контекст приходят с сервера. Тихий повтор оставляет
    /// введённый черновик и раскрытый контекст.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача чтения.</returns>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (!_hasRequestId)
        {
            return;
        }

        StopAutoRetryLoop();

        await LoadDetailAsync(_hasLoaded ? LoadMode.Silent : LoadMode.Initial, cancellationToken);
    }

    /// <summary>
    /// Тихо перечитывает карточку по таймеру страницы.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Повторяет веб-опрос раз в 12 секунд (<c>useAdminSupportRequest</c> / <c>useAutoRefresh</c>):
    /// сам таймер живёт на странице, потому что Core не знает о её видимости. Индикатор не
    /// показывается, черновик, объявление и контекст остаются на месте до ответа.
    /// </para>
    /// <para>
    /// Опрос пропускается, когда карточка ещё не прочитана, показана не она (ошибка, отказ,
    /// «не найдено», вход), идёт ответ или действие, первое или тихое чтение уже летит либо
    /// работает цикл автоповтора. Успех обновляет карточку, сбой оставляет её и показывает
    /// <see cref="RefreshError"/>; <c>401</c>, <c>403</c> и <c>404</c> меняют состояние
    /// страницы, как при первом чтении.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача тихого чтения.</returns>
    public async Task AutoRefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!_hasRequestId
            || !_hasLoaded
            || !ShowContent
            || IsBusy
            || _isLoadingDetail
            || _autoRetry.IsRunning)
        {
            return;
        }

        await LoadDetailAsync(LoadMode.Silent, cancellationToken);
    }

    /// <summary>
    /// Включает автоповтор: страница видна.
    /// </summary>
    public void StartAutoRetry()
    {
        _isPageVisible = true;

        TryStartAutoRetry();
    }

    /// <summary>
    /// Выключает автоповтор: страница скрыта.
    /// </summary>
    public void StopAutoRetry()
    {
        _isPageVisible = false;

        StopAutoRetryLoop();
    }

    /// <summary>
    /// Сбрасывает экран после завершения сессии.
    /// </summary>
    /// <remarks>
    /// Поколение сдвигается, поэтому ответ, который ещё летит, не вернёт карточку прошлого
    /// пользователя. Данные и черновик стираются, состояние показывает вход, а запросы
    /// в полёте больше не могут поднять индикатор занятости: иначе после нового входа
    /// кнопки остались бы выключенными.
    /// </remarks>
    public void ApplySignedOutState()
    {
        StopAutoRetryLoop();

        _generation++;
        _readFailureKind = ApiFailureKind.None;
        _isLoadingDetail = false;
        _clientMessageId = null;
        _readAttemptedFor = null;
        _hasLoaded = false;

        IsSending = false;
        IsActing = false;
        ReadError = null;
        RefreshError = null;
        Draft = string.Empty;
        ReplyError = null;
        ActionError = null;
        Announcement = null;
        IsCustomerContextVisible = false;

        ClearDetail();

        ApplyState(PageState.SignInRequired);
    }

    /// <summary>
    /// Закрывает обращение после подтверждения на странице.
    /// </summary>
    /// <remarks>
    /// Успех применяет карточку, которую вернул сервер, и объявляет «Обращение закрыто.».
    /// <c>401</c> гасит сессию, <c>403</c>/<c>auth.forbidden</c> показывает отказ доступа,
    /// остальные сбои — текст действия; <c>409</c>, <c>404</c> и коды устаревшего состояния
    /// заставляют тихо перечитать карточку, как <c>onReload</c> веба. Пока запрос летит,
    /// повторное нажатие игнорируется.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача действия.</returns>
    public Task CloseAsync(CancellationToken cancellationToken = default)
    {
        if (!ShowContent || IsBusy || IsClosed)
        {
            return Task.CompletedTask;
        }

        return RunActionAsync(isClose: true, cancellationToken);
    }

    /// <summary>
    /// Переоткрывает закрытое обращение сразу, без подтверждения на странице.
    /// </summary>
    /// <remarks>
    /// Успех применяет карточку, которую вернул сервер, и объявляет «Обращение переоткрыто.».
    /// Обработка сбоев та же, что у <see cref="CloseAsync"/>, с текстом
    /// «Не удалось переоткрыть обращение. Попробуйте ещё раз.».
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача действия.</returns>
    public Task ReopenAsync(CancellationToken cancellationToken = default)
    {
        if (!ShowContent || IsBusy || !IsClosed)
        {
            return Task.CompletedTask;
        }

        return RunActionAsync(isClose: false, cancellationToken);
    }

    /// <summary>
    /// Отправляет ответ из черновика.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Повторяет <c>submitReply</c> веба: текст обрезается по краям, ключ идемпотентности
    /// создаётся один раз на попытку и остаётся при сетевом сбое, <c>429</c> и <c>5xx</c>,
    /// чтобы повтор не создал дубль. Успех очищает черновик, объявляет «Ответ отправлен.» и
    /// тихо перечитывает карточку — статус и новый пузырь приходят с сервера. Ошибка текста
    /// или <c>409</c> ключ забывает, а <c>409</c>/<c>404</c> ещё и перечитывают карточку.
    /// </para>
    /// <para>
    /// <c>401</c> гасит сессию, <c>403</c>/<c>auth.forbidden</c> показывает отказ доступа.
    /// Отмена (уход со страницы или отмена команды) ошибкой не считается: черновик и ключ
    /// остаются, текст ошибки не показывается.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены команды.</param>
    [RelayCommand]
    private async Task SendAsync(CancellationToken cancellationToken)
    {
        if (!ShowContent || IsClosed || IsBusy || Draft.Trim().Length == 0)
        {
            return;
        }

        var body = Draft.Trim();
        var clientMessageId = _clientMessageId ??= Guid.NewGuid().ToString("N");

        IsSending = true;
        ReplyError = null;
        Announcement = null;

        var generation = BeginMutation();

        try
        {
            await _api.SendMessageAsync(_requestId, body, clientMessageId, cancellationToken);

            if (generation != _generation)
            {
                return;
            }

            _clientMessageId = null;
            Draft = string.Empty;
            Announcement = SentText;

            // Ответ меняет статус и ленту: тихое чтение приносит их, не стирая объявление.
            await LoadDetailAsync(LoadMode.Silent, CancellationToken.None);
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            await EndSessionAsync();
        }
        catch (BarberSearchApiException exception) when (IsForbidden(exception))
        {
            if (generation == _generation)
            {
                _clientMessageId = null;
                ClearReadFailure();
                ApplyState(PageState.Forbidden);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Отправку отменили: текст и ключ остаются, ошибку показывать некому.
        }
        catch (Exception exception)
        {
            if (generation != _generation)
            {
                return;
            }

            if (!AdminSupportErrors.CanRetryReply(exception))
            {
                _clientMessageId = null;
            }

            ReplyError = AdminSupportErrors.Action(exception, SendFailedText);

            if (AdminSupportErrors.ShouldReloadAfterAction(exception))
            {
                await LoadDetailAsync(LoadMode.Silent, CancellationToken.None);
            }
        }
        finally
        {
            IsSending = false;
        }
    }

    /// <summary>
    /// Повторяет первое чтение после ошибки — сразу, по кнопке.
    /// </summary>
    /// <remarks>
    /// «Повторить» значит «повторить сейчас»: цикл останавливается, карточка читается с
    /// индикатором, а цикл возвращается к жизни, только если страница видна и сбой снова
    /// повторяемый.
    /// </remarks>
    /// <returns>Задача чтения.</returns>
    [RelayCommand]
    private async Task RetryReadAsync()
    {
        if (!_hasRequestId)
        {
            return;
        }

        StopAutoRetryLoop();

        ReadError = null;
        RefreshError = null;
        _readFailureKind = ApiFailureKind.None;

        await LoadDetailAsync(LoadMode.Initial, CancellationToken.None);

        TryStartAutoRetry();
    }

    /// <summary>
    /// Вставляет шаблон ответа в черновик, ничего не отправляя.
    /// </summary>
    /// <remarks>
    /// Повторяет веб: к непустому черновику текст добавляется через перевод строки, к пустому
    /// или состоящему из пробелов — без него; результат обрезается до
    /// <see cref="MaxMessageLength"/>. Нажатие не отправляет сообщение — оператор дописывает
    /// детали сам. На закрытом обращении и во время запроса шаблон не вставляется.
    /// </remarks>
    /// <param name="template">Выбранный шаблон либо <c>null</c>.</param>
    [RelayCommand]
    private void InsertTemplate(AdminSupportReplyTemplate? template)
    {
        if (template is null || IsClosed || IsBusy)
        {
            return;
        }

        var current = Draft;
        var prefix = current.Trim().Length == 0 ? string.Empty : string.Concat(current, "\n");
        var next = string.Concat(prefix, template.Text);

        Draft = next.Length > MaxMessageLength
            ? next[..MaxMessageLength]
            : next;

        ReplyError = null;
    }

    /// <summary>
    /// Открывает или сворачивает контекст клиента.
    /// </summary>
    /// <remarks>
    /// На телефоне контекст свёрнут по умолчанию: он не помещается рядом с лентой, как в
    /// веб-колонке. Состояние — выбор человека и тихим опросом не сбрасывается.
    /// </remarks>
    [RelayCommand]
    private void ToggleCustomerContext() =>
        IsCustomerContextVisible = !IsCustomerContextVisible;

    /// <summary>
    /// Правка черновика снимает старую ошибку отправки: она относилась к прежнему тексту.
    /// </summary>
    /// <param name="value">Новый текст черновика.</param>
    partial void OnDraftChanged(string value)
    {
        if (ReplyError is not null)
        {
            ReplyError = null;
        }
    }

    /// <summary>
    /// Закрывает или переоткрывает обращение и показывает результат.
    /// </summary>
    /// <param name="isClose"><c>true</c> — закрытие, <c>false</c> — переоткрытие.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача действия.</returns>
    private async Task RunActionAsync(bool isClose, CancellationToken cancellationToken)
    {
        IsActing = true;
        ActionError = null;
        Announcement = null;

        var generation = BeginMutation();

        try
        {
            var detail = isClose
                ? await _api.CloseRequestAsync(_requestId, cancellationToken)
                : await _api.ReopenRequestAsync(_requestId, cancellationToken);

            if (generation != _generation)
            {
                return;
            }

            _hasLoaded = true;
            _readFailureKind = ApiFailureKind.None;
            ReadError = null;
            RefreshError = null;

            ApplyDetail(detail);
            ApplyState(PageState.Content);
            SetOfflineSavedAt(null);
            Announcement = isClose ? ClosedText : ReopenedText;

            // Сервер вернул обновлённую карточку, отдельного чтения после действия нет:
            // без этой записи офлайн показал бы состояние «до» закрытия или переоткрытия.
            await SyncDetailCacheAsync(_requestId, detail);
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            await EndSessionAsync();
        }
        catch (BarberSearchApiException exception) when (IsForbidden(exception))
        {
            if (generation == _generation)
            {
                ClearReadFailure();
                ApplyState(PageState.Forbidden);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Действие отменили: ошибку показывать некому.
        }
        catch (Exception exception)
        {
            if (generation != _generation)
            {
                return;
            }

            ActionError = AdminSupportErrors.Action(
                exception,
                isClose ? CloseFailedText : ReopenFailedText);

            if (AdminSupportErrors.ShouldReloadAfterAction(exception))
            {
                await LoadDetailAsync(LoadMode.Silent, CancellationToken.None);
            }
        }
        finally
        {
            IsActing = false;
        }
    }

    /// <summary>
    /// Читает карточку и раскладывает ответ по экрану.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Поколение сдвигается на старте: ответ, пришедший после смены обращения, завершения
    /// сессии или начатого действия, отбрасывается. Попытка цикла (<see cref="LoadMode.Retry"/>)
    /// не стирает причину ошибки и не показывает индикатор: иначе экран мигал бы пустым
    /// местом на каждой паузе.
    /// </para>
    /// <para>
    /// После успешного чтения непрочитанное обращение отмечается прочитанным один раз за
    /// жизнь экрана. Контент показывается до отметки: ожидание её ответа не должно задерживать
    /// карточку, а сбой отметки, кроме <c>401</c>/<c>403</c>, молча игнорируется. Карточка,
    /// показанная из кэша, отметку не отправляет: это сетевая запись, и следующее свежее
    /// чтение отметит обращение как обычно.
    /// </para>
    /// </remarks>
    /// <param name="mode">Показать индикатор, обновить молча или повторить в фоне.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadDetailAsync(
        LoadMode mode,
        CancellationToken cancellationToken)
    {
        _generation++;
        var generation = _generation;
        _isLoadingDetail = true;

        if (mode != LoadMode.Retry)
        {
            ReadError = null;
            _readFailureKind = ApiFailureKind.None;

            if (mode == LoadMode.Initial)
            {
                RefreshError = null;
            }
        }

        if (mode == LoadMode.Initial)
        {
            ApplyState(PageState.Loading);
        }

        var kind = ApiFailureKind.None;

        try
        {
            var result = await ReadDetailAsync(cancellationToken);

            if (generation != _generation)
            {
                return ApiFailureKind.None;
            }

            var detail = result.Value;

            ApplyDetail(detail);
            _hasLoaded = true;
            _readFailureKind = ApiFailureKind.None;
            ReadError = null;
            RefreshError = null;

            ApplyState(PageState.Content);
            SetOfflineSavedAt(result.FromCache ? result.SavedAt : null);

            // Отметка прочтения — сетевая запись: для карточки из кэша её не шлём, иначе
            // офлайн-просмотр пытался бы достучаться до сервера и запомнил бы попытку до
            // того, как обращение действительно увидено в сети.
            await MarkReadOnceAsync(
                detail.HasUnread && !result.FromCache,
                generation,
                cancellationToken);
        }
        catch (Exception exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind == ApiFailureKind.None)
            {
                // Настоящая отмена: страницу закрыли — ошибку показывать некому.
                return ApiFailureKind.None;
            }

            if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Unauthorized })
            {
                await EndSessionAsync();

                return kind;
            }

            if (generation != _generation)
            {
                return kind;
            }

            if (IsForbidden(exception))
            {
                ClearReadFailure();
                ApplyState(PageState.Forbidden);
            }
            else if (IsNotFound(exception))
            {
                ClearReadFailure();
                ApplyState(PageState.NotFound);
            }
            else if (mode == LoadMode.Silent)
            {
                // Тихий сбой не стирает карточку: причина видна строкой над содержимым.
                RefreshError = AdminSupportErrors.ReadDetail(exception, kind, LoadErrorText);
            }
            else
            {
                ReadError = AdminSupportErrors.ReadDetail(exception, kind, LoadErrorText);
                _readFailureKind = kind;
                ApplyState(PageState.Error);
            }
        }
        finally
        {
            if (generation == _generation)
            {
                _isLoadingDetail = false;
            }
        }

        if (kind != ApiFailureKind.None)
        {
            TryStartAutoRetry();
        }

        return kind;
    }

    /// <summary>
    /// Одна попытка цикла: перечитать карточку, не гася причину ошибки.
    /// </summary>
    /// <remarks>
    /// Причина остаётся на экране до успеха: человек видит, что именно повторяется.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private Task<ApiFailureKind> RetryReadAttemptAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(ReadError) || !_readFailureKind.IsRetryable())
        {
            return Task.FromResult(ApiFailureKind.None);
        }

        return LoadDetailAsync(LoadMode.Retry, cancellationToken);
    }

    /// <summary>
    /// Читает карточку из сети или из кэша.
    /// </summary>
    /// <remarks>
    /// Без ридера остаётся прежний прямой запрос, чтобы поведение и существующие тесты не
    /// менялись. С ридером ключ включает идентификатор обращения: у разных обращений своя
    /// сохранённая копия, а срок жизни общий для личных данных текущей сессии. Терминальные
    /// отказы ридер кэшем не подменяет, поэтому состояния «не найдено», «отказ» и «вход»
    /// экран по-прежнему разбирает сам.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Деталь обращения и признак, взята ли она из кэша.</returns>
    private async Task<OfflineResult<AdminSupportRequestDetailResponse>> ReadDetailAsync(
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            var detail = await _api.GetRequestAsync(_requestId, cancellationToken);

            return new OfflineResult<AdminSupportRequestDetailResponse>(detail, false, null);
        }

        return await _offline.ReadAsync(
            DetailCacheKey(_requestId),
            token => _api.GetRequestAsync(_requestId, token),
            CacheDurations.UserData,
            cancellationToken);
    }

    /// <summary>
    /// Ключ кэша карточки обращения в пользовательском пространстве.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <returns>Ключ <c>user:admin:support-request:{id}</c>.</returns>
    private static string DetailCacheKey(Guid requestId) =>
        CacheKeys.User($"admin:support-request:{requestId:D}");

    /// <summary>
    /// Перезаписывает сохранённую карточку снимком, который вернуло успешное действие.
    /// </summary>
    /// <remarks>
    /// Закрытие и переоткрытие отвечают обновлённой карточкой и не перечитывают её, поэтому
    /// без этой записи офлайн-копия осталась бы со старым статусом. Ридер пишет её только при
    /// доступной сети; отсутствие ридера, сети или сбой записи не превращают состоявшееся
    /// действие в ошибку экрана, а неудачное действие сюда не попадает вовсе.
    /// </remarks>
    /// <param name="requestId">Обращение, к которому относится снимок.</param>
    /// <param name="detail">Карточка из ответа действия.</param>
    /// <returns>Задача записи.</returns>
    private async Task SyncDetailCacheAsync(
        Guid requestId,
        AdminSupportRequestDetailResponse detail)
    {
        if (_offline is null)
        {
            return;
        }

        try
        {
            await _offline.ReadAsync(
                DetailCacheKey(requestId),
                _ => Task.FromResult(detail),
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
    /// Свежее чтение или скрытие карточки передают <c>null</c> и снимают пометку; сбой тихого
    /// чтения её не трогает, потому что показанные данные при этом остаются прежними.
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
    /// Запускает цикл, если страница видна, а ошибка чтения повторяемая.
    /// </summary>
    private void TryStartAutoRetry()
    {
        if (!_isPageVisible || ShowLoading || ShowForbidden || ShowSignInRequired || ShowNotFound)
        {
            return;
        }

        if (string.IsNullOrEmpty(ReadError) || !_readFailureKind.IsRetryable())
        {
            return;
        }

        _autoRetry.Start(RetryReadAttemptAsync);
    }

    /// <summary>
    /// Останавливает цикл, не трогая признак «страница видна».
    /// </summary>
    private void StopAutoRetryLoop() => _autoRetry.Stop();

    /// <summary>
    /// Переключает строку «Пробуем снова…» вслед за состоянием цикла.
    /// </summary>
    /// <param name="sender">Цикл.</param>
    /// <param name="e">Признак изменения.</param>
    private void OnAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _autoRetry.IsRunning;

    /// <summary>
    /// Отмечает обращение прочитанным один раз за жизнь экрана.
    /// </summary>
    /// <remarks>
    /// Повторяет эффект <c>support-screen.tsx</c>: запрос уходит только при
    /// <c>hasUnread = true</c> и только один раз на обращение. Опрос с уже снятым флагом
    /// запросов не делает. Сбой, кроме потери сессии и отказа доступа, молчалив: карточка
    /// уже показана, а отметка прочтения — не то, ради чего человек открыл обращение.
    /// </remarks>
    /// <param name="hasUnread">Есть ли непрочитанные сообщения клиента в ответе.</param>
    /// <param name="generation">Поколение чтения, принёсшего ответ.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача отметки.</returns>
    private async Task MarkReadOnceAsync(
        bool hasUnread,
        int generation,
        CancellationToken cancellationToken)
    {
        if (!hasUnread || _readAttemptedFor == _requestId)
        {
            return;
        }

        _readAttemptedFor = _requestId;

        try
        {
            await _api.MarkReadAsync(_requestId, cancellationToken);
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            await EndSessionAsync();
        }
        catch (BarberSearchApiException exception) when (IsForbidden(exception))
        {
            if (generation == _generation)
            {
                ClearReadFailure();
                ApplyState(PageState.Forbidden);
            }
        }
        catch (OperationCanceledException)
        {
            // Страница закрылась: ошибку показывать некому.
        }
        catch (Exception)
        {
            // Сбой отметки не должен портить уже показанную карточку.
        }
    }

    /// <summary>
    /// Раскладывает карточку обращения по экрану.
    /// </summary>
    /// <remarks>
    /// Черновик, ошибки ответа, объявление и раскрытый контекст не трогаются: это состояние
    /// человека, а не сервера, и тихий опрос не должен его сбрасывать. Новые строки ленты и
    /// броней получают пояс устройства, как <c>formatShortDateTime</c> веба; время брони
    /// остаётся в поясе её салона.
    /// </remarks>
    /// <param name="detail">Карточка из ответа API.</param>
    private void ApplyDetail(AdminSupportRequestDetailResponse detail)
    {
        ArgumentNullException.ThrowIfNull(detail);

        var now = _timeProvider.GetUtcNow();
        var customer = detail.Customer;
        var customerName = AdminSupportText.CustomerName(customer.FullName, customer.Email);

        CustomerName = customerName;
        CustomerEmail = customer.Email;
        Initials = AdminSupportText.CustomerInitials(customer.FullName, customer.Email);
        TopicLabel = SupportText.Topic(detail.Topic);
        StatusLabel = SupportText.Status(detail.Status);
        CreatedText = SupportText.HistoryCreated(detail.CreatedAt, TimeZoneInfo.Local);
        RoleText = AdminSupportText.RoleText(customer.Role);
        RegistrationText = AccountText.Moment(customer.CreatedAt, TimeZoneInfo.Local, now);
        EmailVerifiedText = AdminSupportText.EmailVerifiedText(customer.IsEmailVerified);
        AccessText = AdminSupportText.AccessText(customer.IsActive);

        IsClosed = detail.Status == SupportRequestStatus.Closed;
        IsAwaitingSupport = detail.Status == SupportRequestStatus.AwaitingSupport;
        IsAwaitingCustomer = detail.Status == SupportRequestStatus.AwaitingCustomer;

        AdminSupportMessageSync.Sync(
            Messages,
            detail.Messages,
            customerName,
            TimeZoneInfo.Local);

        SyncRecentBookings(detail.RecentBookings);
    }

    /// <summary>
    /// Обновляет последние брони, не пересобирая неизменный список.
    /// </summary>
    /// <remarks>
    /// Строки броней неизменяемы: равенство проверяется по полям (<see cref="AdminSupportBookingItem.Matches"/>).
    /// Тихий опрос с теми же бронями оставляет коллекцию как есть, поэтому <c>CollectionView</c>
    /// не сбрасывается и не мигает.
    /// </remarks>
    /// <param name="bookings">Брони из нового ответа сервера.</param>
    private void SyncRecentBookings(IReadOnlyList<AdminSupportRecentBookingResponse> bookings)
    {
        var isSame = RecentBookings.Count == bookings.Count;

        if (isSame)
        {
            for (var index = 0; index < bookings.Count; index++)
            {
                if (!RecentBookings[index].Matches(bookings[index]))
                {
                    isSame = false;
                    break;
                }
            }
        }

        if (!isSame)
        {
            RecentBookings.Clear();

            foreach (var booking in bookings)
            {
                RecentBookings.Add(new AdminSupportBookingItem(booking, TimeZoneInfo.Local));
            }
        }

        OnPropertyChanged(nameof(HasRecentBookings));
        OnPropertyChanged(nameof(HasNoRecentBookings));
    }

    /// <summary>
    /// Начинает действие и делает запоздавшие чтения устаревшими.
    /// </summary>
    /// <remarks>
    /// Действие меняет карточку само (ответ возвращает её, закрытие и переоткрытие — тоже),
    /// поэтому чтение, начатое до него, уже не должно применяться. Флаг чтения снимается
    /// здесь же: иначе запоздавший ответ прошлого чтения оставил бы его поднятым навсегда
    /// и заблокировал тихое обновление.
    /// </remarks>
    /// <returns>Поколение действия.</returns>
    private int BeginMutation()
    {
        _generation++;
        _isLoadingDetail = false;

        return _generation;
    }

    /// <summary>
    /// Забывает причину сбоя чтения: экран уходит из состояния ошибки.
    /// </summary>
    private void ClearReadFailure()
    {
        ReadError = null;
        _readFailureKind = ApiFailureKind.None;
    }

    /// <summary>
    /// Очищает шапку, переписку и контекст клиента.
    /// </summary>
    private void ClearDetail()
    {
        CustomerName = string.Empty;
        CustomerEmail = string.Empty;
        Initials = string.Empty;
        TopicLabel = string.Empty;
        StatusLabel = string.Empty;
        CreatedText = string.Empty;
        RoleText = string.Empty;
        RegistrationText = string.Empty;
        EmailVerifiedText = string.Empty;
        AccessText = string.Empty;
        IsClosed = false;
        IsAwaitingSupport = false;
        IsAwaitingCustomer = false;

        Messages.Clear();
        RecentBookings.Clear();

        OnPropertyChanged(nameof(HasRecentBookings));
        OnPropertyChanged(nameof(HasNoRecentBookings));
    }

    /// <summary>
    /// Показывает ровно одно состояние страницы.
    /// </summary>
    /// <param name="state">Состояние, которое должно остаться единственным видимым.</param>
    private void ApplyState(PageState state)
    {
        if (state != PageState.Content)
        {
            // Ошибка тихого обновления и пометка о сохранённых данных относятся к содержимому;
            // без него они не нужны.
            RefreshError = null;
            SetOfflineSavedAt(null);
        }

        ShowLoading = state == PageState.Loading;
        ShowContent = state == PageState.Content;
        ShowError = state == PageState.Error;
        ShowNotFound = state == PageState.NotFound;
        ShowForbidden = state == PageState.Forbidden;
        ShowSignInRequired = state == PageState.SignInRequired;
    }

    /// <summary>
    /// Проверяет отказ доступа: статус <c>403</c> или код <c>auth.forbidden</c>.
    /// </summary>
    /// <param name="exception">Исключение запроса.</param>
    /// <returns><c>true</c>, если раздел закрыт для этого пользователя.</returns>
    private static bool IsForbidden(Exception exception) =>
        exception is BarberSearchApiException apiException
        && (apiException.StatusCode == HttpStatusCode.Forbidden
            || HasCode(apiException, ApiErrorCodes.Auth.Forbidden));

    /// <summary>
    /// Проверяет отсутствие обращения: статус <c>404</c> или код
    /// <c>support.request.notFound</c>.
    /// </summary>
    /// <param name="exception">Исключение запроса.</param>
    /// <returns><c>true</c>, если обращения больше нет.</returns>
    private static bool IsNotFound(Exception exception) =>
        exception is BarberSearchApiException apiException
        && (apiException.StatusCode == HttpStatusCode.NotFound
            || HasCode(apiException, ApiErrorCodes.Support.NotFound));

    /// <summary>
    /// Проверяет наличие публичного кода ошибки.
    /// </summary>
    /// <remarks>
    /// Сравнение порядковое: коды — идентификаторы контракта, а не текст для человека.
    /// </remarks>
    /// <param name="exception">Отказ сервера.</param>
    /// <param name="code">Публичный код.</param>
    /// <returns><c>true</c>, если код есть в ответе.</returns>
    private static bool HasCode(BarberSearchApiException exception, string code) =>
        exception.ErrorCodes.Contains(code, StringComparer.Ordinal);

    /// <summary>
    /// Гасит сессию: пара мертва, карточка показывает состояние входа.
    /// </summary>
    /// <returns>Задача очистки.</returns>
    private async Task EndSessionAsync()
    {
        ApplySignedOutState();

        await _session.ClearAsync(CancellationToken.None);
    }

    /// <summary>
    /// Состояние карточки: ровно одно из шести.
    /// </summary>
    private enum PageState
    {
        /// <summary>
        /// Обращение читается: индикатор вместо карточки.
        /// </summary>
        Loading,

        /// <summary>
        /// Обращение загружено: шапка, лента, контекст и действия.
        /// </summary>
        Content,

        /// <summary>
        /// Первое чтение не удалось: причина и «Повторить».
        /// </summary>
        Error,

        /// <summary>
        /// Обращения нет: ссылка устарела.
        /// </summary>
        NotFound,

        /// <summary>
        /// Роль не администратор: повторять нечего.
        /// </summary>
        Forbidden,

        /// <summary>
        /// Пара токенов мертва: нужен вход.
        /// </summary>
        SignInRequired,
    }

    /// <summary>
    /// Режим чтения: показать индикатор, обновить молча или повторить в фоне.
    /// </summary>
    private enum LoadMode
    {
        /// <summary>
        /// Первое чтение и «Повторить»: экран показывает индикатор.
        /// </summary>
        Initial,

        /// <summary>
        /// Тихое чтение при возврате на страницу, по таймеру и после действия.
        /// </summary>
        Silent,

        /// <summary>
        /// Попытка цикла автоповтора: ошибка не стирается до ответа.
        /// </summary>
        Retry,
    }
}
