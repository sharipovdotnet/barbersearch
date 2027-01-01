using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DomainPhoneNumber = BarberSearch.Domain.Common.ValueObjects.PhoneNumber;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Экран «Профиль» кабинета: карточка email, личные данные и служебные данные аккаунта.
/// </summary>
/// <remarks>
/// <para>
/// С офлайн-ридером чтение идёт под общим ключом <c>user:me</c> со сроком личных данных:
/// без сети форма заполняется последними сохранёнными значениями, а над содержимым появляется
/// пометка. Заявка на смену email остаётся сетевой: офлайн она показывает прежнюю ошибку связи
/// и не меняет ни форму, ни кэш.
/// </para>
/// <para>
/// С очередью исходящих изменений сохранение личных данных ставится в outbox и показывается
/// как неподтверждённое: «Ожидает отправки» или «Отправляется…». «Изменения сохранены.»
/// появляется только после события <see cref="OutboxChangeKind.Completed"/> и тихого
/// перечитывания; отклонённая операция показывает прежние тексты полей, повтор и удаление, а
/// удаление возвращает серверные значения профиля. Без очереди экран сохраняет напрямую, как
/// раньше.
/// </para>
/// <para>
/// Событие delta профиля запускает тихое перечитывание <c>/me</c>: baseline и версия
/// обновляются только по серверному ответу, а ожидающая операция очереди остаётся. Если
/// сервер вернул конфликт, строка сохраняет ввод и показывает «Нужно решить» с переходом на
/// сравнение; штатная форма, открытая с <c>conflictOperationId</c>, сохраняет правку через
/// резолвер и не создаёт вторую операцию.
/// </para>
/// <para>
/// Профиль читается при каждом появлении экрана: первый раз с индикатором, повторно — молча,
/// не стирая уже показанные значения и не затирая несохранённые правки формы. Ошибка тихого
/// обновления данные не убирает: из аккаунта сбой сети не выкидывает. <c>401</c> — исключение:
/// пара мертва, сессия гасится, и страница возвращает на вкладку «Профиль».
/// </para>
/// <para>
/// Аватар в этом срезе не показывается, но <c>avatarUrl</c> уходит обратно в каждом
/// сохранении: <c>PUT</c> заменяет тело целиком, и <c>null</c> стёр бы фото, загруженное
/// на вебе.
/// </para>
/// <para>
/// Смена email — заявка, а не мгновенная смена: <c>204</c> значит «письма поставлены в
/// очередь», а показанный адрес остаётся прежним до перехода по ссылке. Поэтому успех — это
/// подтверждение отправки и локальный кулдаун 60 секунд, а не догадка о новом адресе.
/// </para>
/// </remarks>
public sealed partial class AccountProfileViewModel : ObservableObject
{
    private static string LoadFailedText => Loc.T("Не удалось загрузить профиль.");
    private static string SaveFailedText => Loc.T("Не удалось сохранить профиль.");
    private static string SavedText => Loc.T("Изменения сохранены.");
    private static string NameRequiredText => Loc.T("Введите имя.");
    private static string LastNameRequiredText => Loc.T("Введите фамилию.");

    /// <summary>
    /// Причина отказа телефона: сервер принимает только российский мобильный, и человек
    /// должен увидеть формат, а не «не удалось сохранить».
    /// </summary>
    private static string PhoneInvalidText => PhoneInputText.Invalid;
    private static string TelegramUsernameInvalidText => Loc.T(
        "Имя пользователя Telegram — от 5 до 32 латинских букв, цифр и подчёркивания.");
    private static string MaxUsernameInvalidText => Loc.T(
        "Имя пользователя Max — от 5 до 32 латинских букв, цифр и подчёркивания.");
    private static string UsernamesRequiredText => Loc.T(
        "Укажите ровно одно из полей: Telegram или Max.");

    private static string NetworkText => Loc.T("Нет связи с сервером. Проверьте подключение и повторите попытку.");
    private static string TooManyRequestsText => Loc.T("Слишком много запросов. Подождите минуту и повторите.");
    private static string SessionExpiredText => Loc.T("Сессия истекла — войдите снова.");
    private static string ConflictFailedText => Loc.T("Изменение не отправлено из-за конфликта.");
    private static string ConflictMissingText => Loc.T("Нет изменений, требующих решения.");

    private static string EmailRequiredText => Loc.T("Введите email.");
    private static string EmailInvalidText => Loc.T("Похоже, в адресе опечатка.");
    private static string PasswordRequiredText => Loc.T("Введите текущий пароль.");
    private static string EmailChangeFailedText => Loc.T("Не удалось изменить email. Попробуйте позже.");
    private static string EmailChangeNewEmailCodeText => Loc.T("Проверьте email: нужен адрес вида name@example.com.");
    private static string EmailChangeSameEmailText => Loc.T("Этот адрес уже указан в профиле.");
    private static string EmailChangeInvalidPasswordText => Loc.T("Текущий пароль неверный.");
    private static string EmailChangeTakenText => Loc.T("Этот адрес уже занят. Укажите другой.");
    private static string EmailCooldownText => Loc.T("Письмо уже отправлено. Повторите через минуту.");
    private static string EmailUnavailableText => Loc.T("Отправка писем пока не настроена.");
    private static string EmailInvalidLinkText => Loc.T("Ссылка недействительна или устарела.");
    private static string EmailTooManyAttemptsText => Loc.T("Слишком много попыток. Подождите минуту и повторите.");

    private const string UpdateFirstNameCode = "user.updateProfile.firstName";
    private const string UpdateLastNameCode = "user.updateProfile.lastName";
    private const string UpdatePhoneCode = "user.updateProfile.phoneNumber";
    private const string UpdateTelegramUsernameCode = "user.updateProfile.telegramUsername";
    private const string UpdateMaxUsernameCode = "user.updateProfile.maxUsername";
    private const string UpdateUsernameRequiredCode = "user.updateProfile.usernameRequired";
    private const string ChangeEmailNewEmailCode = "user.changeEmail.newEmail";
    private const string ChangeEmailSameEmailCode = "user.changeEmail.sameEmail";
    private const string ChangeEmailInvalidPasswordCode = "auth.emailChange.invalidCurrentPassword";
    private const string ChangeEmailTakenCode = "user.changeEmail.emailTaken";
    private const string ChangeEmailCooldownCode = "auth.emailChange.cooldown";
    private const string ChangeEmailUnavailableCode = "auth.emailChange.unavailable";
    private const string ChangeEmailInvalidCode = "auth.emailChange.invalid";

    /// <summary>
    /// Простой шаблон адреса — тот же, что в вебе: пусто и один <c>@</c> уже отсеиваются.
    /// </summary>
    private static readonly Regex EmailPattern =
        new(@"^[^\s@]+@[^\s@]+\.[^\s@]+$", RegexOptions.CultureInvariant);

    private readonly IAccountApi _accountApi;
    private readonly TokenSession _session;

    /// <summary>
    /// Часы: правило «год только у момента не текущего года» проверяется без ожидания.
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Цикл автоповтора чтения профиля: под причиной ошибки видна строка «Пробуем снова…».
    /// </summary>
    private readonly AutoRetryLoop _autoRetry;

    /// <summary>
    /// Чтение профиля с переходом на локальный кэш; <c>null</c> — экран ходит в API напрямую.
    /// </summary>
    private readonly IOfflineReader? _offline;

    /// <summary>
    /// Очередь исходящих изменений; <c>null</c> — экран сохраняет напрямую, как раньше.
    /// </summary>
    private readonly IOutbox? _outbox;

    /// <summary>
    /// Движок отправки очереди: экран просит его проверить очередь при появлении.
    /// </summary>
    private readonly IOutboxSync? _outboxSync;

    /// <summary>
    /// Резолвер конфликтов очереди; <c>null</c> — экран не умеет изменять конфликтную операцию.
    /// </summary>
    private readonly IOutboxConflictResolver? _conflictResolver;

    /// <summary>
    /// Вид последнего сбоя чтения профиля: по нему цикл решает, повторять ли чтение.
    /// </summary>
    /// <remarks>
    /// Запоминается для каждого неуспеха, а не только для повторяемого: иначе «транспорт,
    /// потом 404» оставил бы в памяти старый <see cref="ApiFailureKind.Transport"/>, и
    /// «Повторить» снова запустила бы цикл на отказе, который не изменится.
    /// </remarks>
    private ApiFailureKind _profileFailureKind;

    /// <summary>
    /// Страница сейчас видна: цикл автоповтора работает только пока это так.
    /// </summary>
    private bool _isPageVisible;

    /// <summary>
    /// Момент сохранения показанных из кэша данных; <c>null</c>, когда данные свежие.
    /// </summary>
    private DateTimeOffset? _offlineSavedAt;

    private MyProfileResponse? _profile;

    /// <summary>
    /// Последняя операция сохранения личных данных в очереди; <c>null</c>, когда её нет.
    /// </summary>
    private OutboxOperation? _pendingOperation;

    /// <summary>
    /// Идёт ручной повтор или удаление операции: повторное нажатие игнорируется.
    /// </summary>
    private bool _isOutboxActionRunning;

    /// <summary>
    /// Идёт тихое перечитывание профиля (после события очереди или delta).
    /// </summary>
    private bool _isSilentRefreshRunning;

    /// <summary>
    /// Во время перечитывания пришло событие подтверждения очереди: после текущего чтения
    /// нужен ещё проход, который покажет «Изменения сохранены.».
    /// </summary>
    private bool _isOutboxRefreshPending;

    /// <summary>
    /// Во время перечитывания пришло событие delta: после текущего чтения нужен ещё проход.
    /// </summary>
    private bool _isSyncRefreshPending;

    /// <summary>
    /// Экран открыт из конфликта: сохранение идёт через резолвер, а не обычную постановку.
    /// </summary>
    private bool _isConflictMode;

    /// <summary>
    /// Идентификатор конфликтной операции, открытой для изменения.
    /// </summary>
    private Guid? _conflictOperationId;

    /// <summary>
    /// Найденная конфликтная операция пригодна для сохранения; иначе форма не сохраняется.
    /// </summary>
    private bool _hasConflictOperation;

    private string _baselineFirstName = string.Empty;
    private string _baselineLastName = string.Empty;
    private string _baselinePhone = string.Empty;
    private string _baselineTelegramUsername = string.Empty;
    private string _baselineMaxUsername = string.Empty;
    private DateTimeOffset? _baselineUpdatedAt;
    private bool _formInitialized;

    /// <summary>
    /// Создаёт экран профиля кабинета.
    /// </summary>
    /// <param name="accountApi">Профиль и заявка на смену email.</param>
    /// <param name="session">Сессия — источник правды о входе.</param>
    /// <param name="timeProvider">Часы: служебные моменты сравниваются с «текущим годом».</param>
    /// <param name="autoRetry">
    /// Цикл автоповтора чтения профиля; <c>null</c> — собственный цикл с обычным расписанием.
    /// Параметр необязательный: существующие позиционные вызовы (DI и тесты) не меняются.
    /// </param>
    /// <param name="offline">
    /// Офлайн-чтение профиля; <c>null</c> — прежнее поведение без кэша. Параметр необязательный:
    /// существующие вызовы (DI и тесты) не меняются.
    /// </param>
    /// <param name="outbox">
    /// Очередь исходящих операций; <c>null</c> — прежний прямой <c>PUT</c>. Необязательный
    /// параметр стоит после параметров этапа 1, чтобы старые тесты и вызовы не менялись.
    /// </param>
    /// <param name="outboxSync">
    /// Движок отправки очереди; экран просит его проверить очередь при появлении. Необязательный
    /// параметр стоит после параметров этапа 1, чтобы прежние вызовы не менялись.
    /// </param>
    /// <param name="conflictResolver">
    /// Резолвер конфликтов: в режиме «Изменить» сохранение заменяет payload конфликтной
    /// операции и возвращает её в очередь. Необязательный параметр стоит последним, чтобы
    /// прежние вызовы и тесты не менялись; без него конфликтный режим показывает ошибку.
    /// </param>
    public AccountProfileViewModel(
        IAccountApi accountApi,
        TokenSession session,
        TimeProvider timeProvider,
        AutoRetryLoop? autoRetry = null,
        IOfflineReader? offline = null,
        IOutbox? outbox = null,
        IOutboxSync? outboxSync = null,
        IOutboxConflictResolver? conflictResolver = null)
    {
        ArgumentNullException.ThrowIfNull(accountApi);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _accountApi = accountApi;
        _session = session;
        _timeProvider = timeProvider;

        _autoRetry = autoRetry ?? new AutoRetryLoop();
        _autoRetry.StateChanged += OnAutoRetryStateChanged;
        _offline = offline;
        _outbox = outbox;
        _outboxSync = outboxSync;
        _conflictResolver = conflictResolver;
    }

    /// <summary>
    /// Нажата «Решить» у конфликтной операции: страница открывает экран сравнения.
    /// </summary>
    public event EventHandler<Guid>? ResolveConflictRequested;

    /// <summary>
    /// Конфликтная правка сохранена в очередь: страница возвращается назад.
    /// </summary>
    public event EventHandler? ConflictResolved;

    /// <summary>
    /// Максимальная длина имени и фамилии — как в вебе.
    /// </summary>
    public int MaxNameLength { get; } = 100;

    /// <summary>
    /// Максимальная длина телефона — предел входа домена, а не длина с форматированием.
    /// </summary>
    /// <remarks>
    /// Было 40 «как в вебе» (там <c>maxLength</c> поля профиля шире валидатора), но домен
    /// принимает не длиннее <see cref="DomainPhoneNumber.MAX_INPUT_LENGTH"/>, и любой номер
    /// длиннее этого всё равно отклоняется проверкой. Поле не должно давать набрать строку,
    /// которую сервер заведомо не примет.
    /// </remarks>
    public int MaxPhoneLength { get; } = DomainPhoneNumber.MAX_INPUT_LENGTH;

    /// <summary>
    /// Максимальная длина адреса — из серверного валидатора.
    /// </summary>
    public int MaxEmailLength { get; } = 254;

    /// <summary>
    /// Длительность кулдауна отправки письма.
    /// </summary>
    public int CooldownSeconds { get; } = 60;

    /// <summary>
    /// Идёт первая проверка сессии и профиля.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    private bool _isLoading = true;

    /// <summary>
    /// Пара токенов есть и принята сервером.
    /// </summary>
    /// <remarks>
    /// Экран открывается только из хаба, но пара могла исчезнуть между открытием и
    /// появлением: страница по этому признаку возвращает на вкладку «Профиль».
    /// </remarks>
    [ObservableProperty]
    private bool _isAuthenticated;

    /// <summary>
    /// Идёт первая загрузка профиля: карточек ещё нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    private bool _isProfileLoading;

    /// <summary>
    /// Цикл сам повторяет чтение профиля: под причиной ошибки видна строка «Пробуем снова…».
    /// </summary>
    /// <remarks>
    /// Состояние цикла, а не экрана: свойство переключается подпиской на
    /// <see cref="AutoRetryLoop.StateChanged"/> и ничего не решает само.
    /// </remarks>
    [ObservableProperty]
    private bool _isAutoRetrying;

    /// <summary>
    /// Ошибка чтения профиля; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    [NotifyPropertyChangedFor(nameof(ErrorMessage))]
    private string? _profileError;

    /// <summary>
    /// Имя из формы.
    /// </summary>
    [ObservableProperty]
    private string _firstName = string.Empty;

    /// <summary>
    /// Фамилия из формы.
    /// </summary>
    [ObservableProperty]
    private string _lastName = string.Empty;

    /// <summary>
    /// Телефон из формы; пустая строка — «поля нет», в запрос уходит <c>null</c>.
    /// </summary>
    [ObservableProperty]
    private string _phoneNumber = string.Empty;

    /// <summary>
    /// Имя пользователя Telegram из формы; пустая строка — «имени нет».
    /// </summary>
    [ObservableProperty]
    private string _telegramUsername = string.Empty;

    /// <summary>
    /// Имя пользователя MAX из формы; пустая строка — «имени нет».
    /// </summary>
    [ObservableProperty]
    private string _maxUsername = string.Empty;

    /// <summary>
    /// Ошибка поля «Имя».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFirstNameError))]
    private string? _firstNameError;

    /// <summary>
    /// Ошибка поля «Фамилия».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastNameError))]
    private string? _lastNameError;

    /// <summary>
    /// Ошибка поля «Телефон»: сервер отверг номер, потому что он не российский мобильный.
    /// </summary>
    /// <remarks>
    /// Показывается под полем, как ошибки имени и фамилии: общий текст «Не удалось
    /// сохранить профиль.» не объясняет, что именно исправить.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPhoneNumberError))]
    private string? _phoneNumberError;

    /// <summary>
    /// Ошибка поля «Telegram»: сервер или запасная проверка отвергли имя пользователя.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTelegramUsernameError))]
    private string? _telegramUsernameError;

    /// <summary>
    /// Ошибка поля «Max»: сервер или запасная проверка отвергли имя пользователя.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMaxUsernameError))]
    private string? _maxUsernameError;

    /// <summary>
    /// Ошибка пары «Telegram» и «Max»: оба имени пусты или оба заполнены.
    /// </summary>
    /// <remarks>
    /// Правило относится к паре полей, поэтому ошибка не встаёт под одним из них: человек
    /// должен оставить ровно одно из двух.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUsernamesError))]
    private string? _usernamesError;

    /// <summary>
    /// Общая ошибка формы личных данных.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFormError))]
    private string? _formError;

    /// <summary>
    /// Сообщение об успешном сохранении.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnnouncement))]
    private string? _announcement;

    /// <summary>
    /// Идёт сохранение: кнопки заблокированы, «Сохранить» называется «Сохраняем…».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveButtonText))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    private bool _isSaving;

    /// <summary>
    /// Раскрыта форма смены email.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartEmailChange))]
    private bool _isEmailFormOpen;

    /// <summary>
    /// Новый адрес из формы смены email.
    /// </summary>
    [ObservableProperty]
    private string _newEmail = string.Empty;

    /// <summary>
    /// Текущий пароль из формы смены email.
    /// </summary>
    [ObservableProperty]
    private string _emailCurrentPassword = string.Empty;

    /// <summary>
    /// Ошибка поля «Новый email».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewEmailError))]
    private string? _newEmailError;

    /// <summary>
    /// Ошибка поля «Текущий пароль».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEmailPasswordError))]
    private string? _emailPasswordError;

    /// <summary>
    /// Общая ошибка формы смены email.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEmailFormError))]
    private string? _emailFormError;

    /// <summary>
    /// Подтверждение отправки письма: «Письмо отправлено на {email}».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEmailAnnouncement))]
    private string? _emailAnnouncement;

    /// <summary>
    /// Идёт отправка заявки: повторное нажатие игнорируется.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SendEmailButtonText))]
    [NotifyPropertyChangedFor(nameof(CanSendEmail))]
    [NotifyPropertyChangedFor(nameof(CanStartEmailChange))]
    private bool _isSendingEmail;

    /// <summary>
    /// Остаток кулдауна в секундах; тикает таймер страницы.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCooldownActive))]
    [NotifyPropertyChangedFor(nameof(EmailButtonText))]
    [NotifyPropertyChangedFor(nameof(CanStartEmailChange))]
    private int _cooldownRemaining;

    /// <summary>
    /// Email из профиля; после заявки не меняется.
    /// </summary>
    [ObservableProperty]
    private string? _email;

    /// <summary>
    /// Подтверждён ли адрес.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmailStatusText))]
    [NotifyPropertyChangedFor(nameof(ShowEmailWarning))]
    private bool _isEmailVerified;

    /// <summary>
    /// Русская подпись роли.
    /// </summary>
    [ObservableProperty]
    private string _roleText = string.Empty;

    /// <summary>
    /// Когда создан аккаунт.
    /// </summary>
    [ObservableProperty]
    private string _createdAtText = string.Empty;

    /// <summary>
    /// Когда был последний вход.
    /// </summary>
    [ObservableProperty]
    private string _lastLoginText = AccountText.Never;

    /// <summary>
    /// Показывать индикатор: первая загрузка профиля.
    /// </summary>
    public bool ShowLoading => IsLoading || (IsProfileLoading && _profile is null);

    /// <summary>
    /// Показывать ошибку загрузки вместо карточек.
    /// </summary>
    public bool ShowError => !ShowLoading && _profile is null && ProfileError is not null;

    /// <summary>
    /// Показывать карточки.
    /// </summary>
    public bool ShowContent => _profile is not null;

    /// <summary>
    /// Причина ошибки второй строкой.
    /// </summary>
    public string? ErrorMessage => ProfileError;

    /// <summary>
    /// Пометка о показанных сохранённых данных; <c>null</c>, когда профиль свежий.
    /// </summary>
    /// <remarks>
    /// Текст собирается при чтении свойства, а не при загрузке: пометка следует за текущим
    /// языком интерфейса так же, как остальные подписи экрана.
    /// </remarks>
    public string? OfflineNotice => _offlineSavedAt is { } at ? OfflineText.Notice(at) : null;

    /// <summary>
    /// Показывать ли пометку «данные из кэша» над содержимым.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// В очереди есть неподтверждённое сохранение личных данных.
    /// </summary>
    public bool HasPendingOperation => _pendingOperation is not null;

    /// <summary>
    /// Статус неподтверждённого сохранения: «Ожидает отправки», «Отправляется…»,
    /// «Не отправлено» или «Нужно решить».
    /// </summary>
    public string PendingStatusText =>
        _pendingOperation is { } operation ? OutboxText.Status(operation.Status) : string.Empty;

    /// <summary>
    /// Неподтверждённое сохранение окончательно отклонено сервером.
    /// </summary>
    public bool HasPendingFailure => _pendingOperation?.Status == OutboxOperationStatus.Failed;

    /// <summary>
    /// Неподтверждённое сохранение требует решения человека: сервер изменил профиль.
    /// </summary>
    public bool HasPendingConflict => _pendingOperation?.Status == OutboxOperationStatus.Conflict;

    /// <summary>
    /// Экран открыт в режиме изменения конфликтной операции.
    /// </summary>
    public bool IsConflictMode => _isConflictMode;

    /// <summary>
    /// Подпись статуса подтверждения email.
    /// </summary>
    public string EmailStatusText => IsEmailVerified
        ? Loc.T("Адрес подтверждён.")
        : Loc.T("Адрес не подтверждён.");

    /// <summary>
    /// Показывать предупреждение о неподтверждённом адресе в карточке email.
    /// </summary>
    public bool ShowEmailWarning => _profile is not null && !IsEmailVerified;

    /// <summary>
    /// Есть ошибка поля «Имя».
    /// </summary>
    public bool HasFirstNameError => !string.IsNullOrEmpty(FirstNameError);

    /// <summary>
    /// Есть ошибка поля «Фамилия».
    /// </summary>
    public bool HasLastNameError => !string.IsNullOrEmpty(LastNameError);

    /// <summary>
    /// Есть ошибка поля «Телефон».
    /// </summary>
    public bool HasPhoneNumberError => !string.IsNullOrEmpty(PhoneNumberError);

    /// <summary>
    /// Есть ошибка поля «Telegram».
    /// </summary>
    public bool HasTelegramUsernameError => !string.IsNullOrEmpty(TelegramUsernameError);

    /// <summary>
    /// Есть ошибка поля «Max».
    /// </summary>
    public bool HasMaxUsernameError => !string.IsNullOrEmpty(MaxUsernameError);

    /// <summary>
    /// Есть ошибка пары «Telegram» и «Max».
    /// </summary>
    public bool HasUsernamesError => !string.IsNullOrEmpty(UsernamesError);

    /// <summary>
    /// Есть общая ошибка формы личных данных.
    /// </summary>
    public bool HasFormError => !string.IsNullOrEmpty(FormError);

    /// <summary>
    /// Есть сообщение об успешном сохранении.
    /// </summary>
    public bool HasAnnouncement => !string.IsNullOrEmpty(Announcement);

    /// <summary>
    /// Есть ошибка поля «Новый email».
    /// </summary>
    public bool HasNewEmailError => !string.IsNullOrEmpty(NewEmailError);

    /// <summary>
    /// Есть ошибка поля «Текущий пароль».
    /// </summary>
    public bool HasEmailPasswordError => !string.IsNullOrEmpty(EmailPasswordError);

    /// <summary>
    /// Есть общая ошибка формы смены email.
    /// </summary>
    public bool HasEmailFormError => !string.IsNullOrEmpty(EmailFormError);

    /// <summary>
    /// Есть подтверждение отправки письма.
    /// </summary>
    public bool HasEmailAnnouncement => !string.IsNullOrEmpty(EmailAnnouncement);

    /// <summary>
    /// Идёт кулдаун отправки письма.
    /// </summary>
    public bool IsCooldownActive => CooldownRemaining > 0;

    /// <summary>
    /// Форма личных данных изменена относительно последнего сохранения.
    /// </summary>
    /// <remarks>
    /// Сравниваются сырые значения, как в вебе: правка одних пробелов тоже считается
    /// изменением, иначе кнопка «Сохранить» не дала бы отправить обрезанное значение.
    /// Исключение — нестираемое начало <c>+7</c> в пустом поле: оно появляется от одного
    /// фокуса, и без этого «Сохранить» просыпалась бы у нетронутой формы.
    /// </remarks>
    public bool IsDirty => _formInitialized
        && (FirstName != _baselineFirstName
            || LastName != _baselineLastName
            || ComparablePhone != _baselinePhone
            || TelegramUsername != _baselineTelegramUsername
            || MaxUsername != _baselineMaxUsername);

    /// <summary>
    /// Телефон для сравнения с сохранённым: начало <c>+7</c> без цифр — ещё не правка.
    /// </summary>
    private string ComparablePhone =>
        string.Equals(PhoneNumber, PhoneInput.MobilePrefix, StringComparison.Ordinal)
            ? string.Empty
            : PhoneNumber;

    /// <summary>
    /// Можно ли нажать «Сохранить».
    /// </summary>
    public bool CanSave => IsDirty
        && !IsSaving
        && (_isConflictMode
            ? _hasConflictOperation
            : _pendingOperation?.Status != OutboxOperationStatus.Conflict);

    /// <summary>
    /// Можно ли нажать «Отменить».
    /// </summary>
    public bool CanCancel => IsDirty && !IsSaving;

    /// <summary>
    /// Надпись на кнопке сохранения.
    /// </summary>
    public string SaveButtonText => IsSaving ? Loc.T("Сохраняем…") : Loc.T("Сохранить");

    /// <summary>
    /// Надпись на кнопке смены email: во время кулдауна — обратный отсчёт.
    /// </summary>
    public string EmailButtonText => IsCooldownActive
        ? Loc.T("Повторить через {0} с", CooldownRemaining.ToString(CultureInfo.InvariantCulture))
        : Loc.T("Изменить email");

    /// <summary>
    /// Надпись на кнопке отправки письма.
    /// </summary>
    public string SendEmailButtonText => IsSendingEmail
        ? Loc.T("Отправляем письмо…")
        : Loc.T("Отправить письмо");

    /// <summary>
    /// Можно ли нажать «Отправить письмо»: во время запроса кнопка заблокирована.
    /// </summary>
    public bool CanSendEmail => !IsSendingEmail;

    /// <summary>
    /// Можно ли раскрыть форму смены email.
    /// </summary>
    public bool CanStartEmailChange => !IsSendingEmail && !IsCooldownActive;

    /// <summary>
    /// Проверяет сессию и читает профиль при появлении экрана.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_profile is null)
        {
            IsLoading = true;
        }

        try
        {
            await _session.EnsureLoadedAsync(cancellationToken);

            if (!_session.IsAuthenticated)
            {
                ApplySignedOutState();
                return;
            }

            IsAuthenticated = true;

            if (_outbox is not null)
            {
                // Появление экрана — ещё один повод проверить очередь; пауза повтора уважается.
                _outboxSync?.RequestSync(OutboxSyncTrigger.ScreenTimer);
            }

            await LoadProfileAsync(_profile is not null, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Отмена — не ошибка: экран просто закрыли.
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Сообщает, что страница видна, и запускает автоповтор неудачного чтения профиля.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Зовётся страницей при каждом появлении и каждом возврате из фона. Идемпотентен: без
    /// ошибки, при окончательном отказе или уже работающем цикле ничего не делает.
    /// </para>
    /// <para>
    /// Запуск и остановка обязаны идти из UI-потока: <see cref="AutoRetryLoop.StateChanged"/>
    /// синхронно меняет привязанный <see cref="IsAutoRetrying"/>. Поэтому метод зовут только
    /// из жизненного цикла страницы, а не из фонового <c>catch</c>.
    /// </para>
    /// </remarks>
    public void StartAutoRetry()
    {
        _isPageVisible = true;

        TryStartAutoRetry();
    }

    /// <summary>
    /// Сообщает, что страница скрыта, и останавливает автоповтор чтения профиля.
    /// </summary>
    /// <remarks>
    /// Идемпотентен. Остановка отменяет паузу и запрос в полёте, а <see cref="IsAutoRetrying"/>
    /// сразу становится <c>false</c>: скрытая страница не показывает работающий повтор и не
    /// ходит в сеть.
    /// </remarks>
    public void StopAutoRetry()
    {
        _isPageVisible = false;

        StopAutoRetryLoop();
    }

    /// <summary>
    /// Применяет событие очереди к экрану: пересчитывает неподтверждённое сохранение и после
    /// подтверждения тихо перечитывает профиль.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Событие приходит с потока, где изменилась очередь (часто фонового); переход на UI-поток —
    /// обязанность страницы. Чужие виды операций и другие сущности пропускаются: экран отвечает
    /// только за свой профиль.
    /// </para>
    /// <para>
    /// После <see cref="OutboxChangeKind.Completed"/> успех показывается только по ответу
    /// сервера: строка уже удалена из очереди, а профиль перечитывается. Если перечитывание не
    /// удалось, подтверждённое событие не откатывается.
    /// </para>
    /// <para>
    /// Тихое перечитывание одновременно одно: событие, пришедшее во время чтения, ставит ещё
    /// один проход после него.
    /// </para>
    /// </remarks>
    /// <param name="args">Событие очереди.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnOutboxChangedAsync(
        OutboxChangedEventArgs args,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (_outbox is null
            || args.Operation.Kind != OutboxOperationKind.ProfileUpdate
            || !string.Equals(args.Operation.EntityKey, OutboxEntityKeys.Profile, StringComparison.Ordinal))
        {
            return;
        }

        await RefreshPendingAsync(cancellationToken);

        if (args.Kind == OutboxChangeKind.Completed)
        {
            await RefreshAfterOutboxAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Применяет событие delta к экрану: для ресурса профиля тихо перечитывает <c>/me</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Событие — только логическая инвалидация: экран ничего не подставляет из него сам и
    /// после успешного чтения берёт поля, baseline и версию исключительно из серверного
    /// ответа. Ожидающая операция outbox и её базовая версия при этом не сбрасываются:
    /// существующее наложение pending сохраняется, а подтверждение операции по-прежнему
    /// приходит только от сервера.
    /// </para>
    /// <para>
    /// Чтение тихое: ошибка не показывается, текущие данные и пометка офлайна остаются.
    /// Параллельных перечитываний нет — событие во время чтения ставит один отложенный проход.
    /// </para>
    /// </remarks>
    /// <param name="resource">Ресурс, который сообщил об изменении.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnSyncAppliedAsync(
        SyncResource resource,
        CancellationToken cancellationToken = default)
    {
        if (resource != SyncResource.Profile)
        {
            return;
        }

        try
        {
            await RefreshAfterSyncAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Отмена — не ошибка: экран просто закрыли или ушли в фон.
        }
        catch (Exception)
        {
            // Сбой чтения после delta не должен ронять страницу: текущие данные остаются.
        }
    }

    /// <summary>
    /// Открывает экран в режиме изменения конфликтной операции профиля.
    /// </summary>
    /// <remarks>
    /// Сначала читается профиль штатным путём, затем находится операция из очереди. Поля
    /// формы заполняются из её payload, а сохранение уходит в резолвер, а не в обычную
    /// постановку. Отсутствующая, уже решённая или чужая по виду операции остаётся на
    /// экране понятной ошибкой: форма не сохраняется, как при конфликте, который исчез.
    /// </remarks>
    /// <param name="operationId">Идентификатор конфликтной операции из маршрута.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task InitializeConflictAsync(
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        _conflictOperationId = operationId;
        _isConflictMode = true;
        _hasConflictOperation = false;
        ClearFormErrors();
        Announcement = null;
        OnPropertyChanged(nameof(IsConflictMode));
        OnPropertyChanged(nameof(CanSave));

        await InitializeAsync(cancellationToken);

        if (!IsAuthenticated || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        await LoadConflictOperationAsync(operationId, cancellationToken);
    }

    /// <summary>
    /// Находит выбранную конфликтную операцию и заполняет по ней форму.
    /// </summary>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task LoadConflictOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken)
    {
        if (_outbox is null)
        {
            ApplyConflictUnavailable();
            return;
        }

        IReadOnlyList<OutboxOperation> operations;

        try
        {
            operations = await _outbox.GetOperationsAsync(
                OutboxOperationKind.ProfileUpdate,
                OutboxEntityKeys.Profile,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            ApplyConflictUnavailable();
            return;
        }

        var operation = operations.FirstOrDefault(candidate =>
            candidate.Id == operationId
            && candidate.Kind == OutboxOperationKind.ProfileUpdate
            && candidate.Status == OutboxOperationStatus.Conflict);

        var payload = operation is null ? null : ReadPendingPayload(operation);

        if (operation is null || payload is null)
        {
            ApplyConflictUnavailable();
            return;
        }

        _hasConflictOperation = true;
        FirstName = payload.FirstName;
        LastName = payload.LastName;
        PhoneNumber = payload.PhoneNumber ?? string.Empty;
        TelegramUsername = payload.TelegramUsername is null
            ? TelegramUsernameInput.Normalize(TelegramUsername)
            : TelegramUsernameInput.Normalize(payload.TelegramUsername);
        MaxUsername = payload.MaxUsername is null
            ? MaxUsernameInput.Normalize(MaxUsername)
            : MaxUsernameInput.Normalize(payload.MaxUsername);
        SetBaseline(FirstName, LastName, PhoneNumber, TelegramUsername, MaxUsername);
        _baselineUpdatedAt = NormalizeVersion(payload.ExpectedUpdatedAt);
        ClearFormErrors();
        Announcement = null;
        SetPendingOperation(operation);
        OnPropertyChanged(nameof(CanSave));
    }

    /// <summary>
    /// Показывает, что конфликтной операции для правки больше нет, и запрещает сохранение.
    /// </summary>
    private void ApplyConflictUnavailable()
    {
        _hasConflictOperation = false;
        FormError = ConflictMissingText;
        Announcement = null;

        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanCancel));
    }

    /// <summary>
    /// Завершается, когда цикл автоповтора останавливается: тесты ждут его вместо пауз.
    /// </summary>
    internal Task AutoRetryCompletion => _autoRetry.Completion;

    /// <summary>
    /// Цикл автоповтора: тестам нужен счётчик попыток, приложению — нет.
    /// </summary>
    internal AutoRetryLoop AutoRetry => _autoRetry;

    /// <summary>
    /// Разложить экран по последнему ответу сервера.
    /// </summary>
    /// <param name="profile">Профиль, если он уже есть в памяти.</param>
    public void ApplyProfile(MyProfileResponse profile)
    {
        ApplyProfile(profile, forceForm: false);
    }

    /// <summary>
    /// Раскладывает экран по последнему ответу сервера.
    /// </summary>
    /// <param name="profile">Профиль, если он уже есть в памяти.</param>
    /// <param name="forceForm">
    /// Перезаписать форму серверными значениями даже при несохранённых правках. Нужно только
    /// после удаления неотправленного сохранения: человек подтвердил потерю правок.
    /// </param>
    private void ApplyProfile(MyProfileResponse profile, bool forceForm)
    {
        ArgumentNullException.ThrowIfNull(profile);

        _profile = profile;
        Email = profile.Email;
        IsEmailVerified = profile.IsEmailVerified;
        RoleText = AccountText.RoleText(profile.Role);
        CreatedAtText = AccountText.Moment(profile.CreatedAt, TimeZoneInfo.Local, _timeProvider.GetUtcNow());
        LastLoginText = AccountText.MomentOrNever(
            profile.LastLoginAt,
            TimeZoneInfo.Local,
            _timeProvider.GetUtcNow());

        // Несохранённые правки не затираются тихим обновлением: форма принадлежит человеку,
        // а не последнему ответу сервера.
        if (forceForm || !IsDirty)
        {
            FirstName = profile.FirstName;
            LastName = profile.LastName;
            PhoneNumber = profile.PhoneNumber ?? string.Empty;
            TelegramUsername = TelegramUsernameInput.Normalize(profile.TelegramUsername);
            MaxUsername = MaxUsernameInput.Normalize(profile.MaxUsername);

            SetBaseline(FirstName, LastName, PhoneNumber, TelegramUsername, MaxUsername);
            _baselineUpdatedAt = NormalizeVersion(profile.UpdatedAt);
        }

        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(ShowEmailWarning));
    }

    /// <summary>
    /// Сбрасывает экран после завершения сессии.
    /// </summary>
    public void ApplySignedOutState()
    {
        // Выход — это и есть «повторять больше нечего»: цикл мог ждать паузу, пока сессию
        // гасили, и без остановки сходил бы в сеть без токена.
        StopAutoRetryLoop();

        _profile = null;
        _formInitialized = false;
        IsAuthenticated = false;

        Email = null;
        IsEmailVerified = false;
        RoleText = string.Empty;
        CreatedAtText = string.Empty;
        LastLoginText = AccountText.Never;

        FirstName = string.Empty;
        LastName = string.Empty;
        PhoneNumber = string.Empty;
        TelegramUsername = string.Empty;
        MaxUsername = string.Empty;
        _baselineFirstName = string.Empty;
        _baselineLastName = string.Empty;
        _baselinePhone = string.Empty;
        _baselineTelegramUsername = string.Empty;
        _baselineMaxUsername = string.Empty;
        _baselineUpdatedAt = null;

        FirstNameError = null;
        LastNameError = null;
        PhoneNumberError = null;
        TelegramUsernameError = null;
        MaxUsernameError = null;
        UsernamesError = null;
        FormError = null;
        Announcement = null;

        IsEmailFormOpen = false;
        NewEmail = string.Empty;
        EmailCurrentPassword = string.Empty;
        NewEmailError = null;
        EmailPasswordError = null;
        EmailFormError = null;
        EmailAnnouncement = null;
        CooldownRemaining = 0;
        ProfileError = null;
        SetOfflineSavedAt(null);
        SetPendingOperation(null);
        _isOutboxRefreshPending = false;
        _isSyncRefreshPending = false;
        _isConflictMode = false;
        _conflictOperationId = null;
        _hasConflictOperation = false;

        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(IsConflictMode));
    }

    /// <summary>
    /// Уменьшает кулдаун на секунду; вызывается таймером страницы.
    /// </summary>
    public void TickCooldown()
    {
        if (CooldownRemaining > 0)
        {
            CooldownRemaining--;
        }
    }

    /// <summary>
    /// Повторяет чтение профиля после ошибки — сразу, по кнопке.
    /// </summary>
    /// <remarks>
    /// Кнопка «Повторить» значит «повторить сейчас»: сначала цикл автоповтора останавливается,
    /// затем профиль читается без паузы. Если сбой снова повторяемый, цикл запускается заново;
    /// успех цикл не запускает — повторять больше нечего.
    /// </remarks>
    [RelayCommand]
    private async Task RetryAsync()
    {
        StopAutoRetryLoop();

        ProfileError = null;

        await LoadProfileAsync(silent: false, CancellationToken.None);

        TryStartAutoRetry();
    }

    /// <summary>
    /// Сохраняет личные данные.
    /// </summary>
    /// <remarks>
    /// Локальные проверки выполняются при нажатии и показываются под полями. Телефон
    /// обрезается и пустой уходит <c>null</c>; начатый, но неполный номер отвергается здесь
    /// же, по общему доменному правилу, не дожидаясь <c>400</c>. Одно начало <c>+7</c> —
    /// это пустое поле, а не номер. Аватар передаётся обратно без изменений. Успех —
    /// <c>204</c>, затем локальные значения и baseline обновляются: повторный <c>GET</c>
    /// не нужен. Имена Telegram и Max проверяются по общему правилу, а в паре должно остаться
    /// ровно одно имя: и пустая пара, и пара из двух имён отклоняются.
    /// </remarks>
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!CanSave || (_profile is null && !_isConflictMode))
        {
            return;
        }

        var firstName = FirstName.Trim();
        var lastName = LastName.Trim();
        var phoneNumber = PhoneNumber.Trim();
        var telegramUsername = TelegramUsernameInput.Normalize(TelegramUsername);
        var maxUsername = MaxUsernameInput.Normalize(MaxUsername);

        ClearFormErrors();

        if (!PhoneInput.HasNationalDigits(phoneNumber))
        {
            // Начало +7 без единой цифры национальной части — это ещё не номер, а пустое
            // поле: телефон необязателен, и стирать префикс вручную человеку не нужно.
            phoneNumber = string.Empty;
        }
        else if (!DomainPhoneNumber.IsValid(phoneNumber))
        {
            PhoneNumberError = PhoneInvalidText;
        }

        if (firstName.Length == 0)
        {
            FirstNameError = NameRequiredText;
        }

        if (lastName.Length == 0)
        {
            LastNameError = LastNameRequiredText;
        }

        if (!TelegramUsernameInput.IsValid(telegramUsername))
        {
            TelegramUsernameError = TelegramUsernameInvalidText;
        }

        if (!MaxUsernameInput.IsValid(maxUsername))
        {
            MaxUsernameError = MaxUsernameInvalidText;
        }

        if ((telegramUsername.Length == 0) == (maxUsername.Length == 0))
        {
            UsernamesError = UsernamesRequiredText;
        }

        if (HasFirstNameError
            || HasLastNameError
            || HasPhoneNumberError
            || HasTelegramUsernameError
            || HasMaxUsernameError
            || HasUsernamesError)
        {
            return;
        }

        // null значит «не менять»: нетронутое поле не должно стирать уже сохранённое имя.
        var telegramUsernameUpdate = TelegramUsernameUpdateValue(telegramUsername);
        var maxUsernameUpdate = MaxUsernameUpdateValue(maxUsername);

        IsSaving = true;

        try
        {
            if (_isConflictMode)
            {
                await SaveConflictAsync(
                    firstName,
                    lastName,
                    phoneNumber,
                    telegramUsernameUpdate,
                    maxUsernameUpdate);

                return;
            }

            if (_outbox is not null)
            {
                await SaveToOutboxAsync(
                    firstName,
                    lastName,
                    phoneNumber,
                    telegramUsernameUpdate,
                    maxUsernameUpdate);

                return;
            }

            if (_profile is null)
            {
                return;
            }

            await _accountApi.UpdateProfileAsync(
                _profile.Id,
                firstName,
                lastName,
                phoneNumber.Length == 0 ? null : phoneNumber,
                _profile.AvatarUrl,
                expectedUpdatedAt: CurrentProfileVersion,
                telegramUsername: telegramUsernameUpdate,
                maxUsername: maxUsernameUpdate);

            FirstName = firstName;
            LastName = lastName;
            PhoneNumber = phoneNumber;
            TelegramUsername = telegramUsername;
            MaxUsername = maxUsername;
            SetBaseline(firstName, lastName, phoneNumber, telegramUsername, maxUsername);
            _baselineUpdatedAt = null;
            _profile = _profile with
            {
                TelegramUsername = telegramUsername.Length == 0 ? null : telegramUsername,
                MaxUsername = maxUsername.Length == 0 ? null : maxUsername,
            };

            Announcement = SavedText;
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            await EndSessionAsync();
        }
        catch (BarberSearchApiException exception)
        {
            ApplySaveFailure(exception);
        }
        catch (HttpRequestException)
        {
            FormError = NetworkText;
        }
        catch (OperationCanceledException)
        {
            // Таймаут транспорта приходит отменой: для человека это отсутствие связи.
            FormError = NetworkText;
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>
    /// Ставит сохранение личных данных в очередь и сразу отражает его в форме.
    /// </summary>
    /// <remarks>
    /// После успешной постановки форма и baseline равны новым значениям: человек видит то,
    /// что будет отправлено, а подтверждением служит только событие <c>Completed</c>. Без
    /// сессии экран переходит в состояние входа, сбой хранилища даёт прежний текст ошибки
    /// сохранения, а форма и правки остаются на месте.
    /// </remarks>
    /// <param name="firstName">Обрезанное имя.</param>
    /// <param name="lastName">Обрезанная фамилия.</param>
    /// <param name="phoneNumber">Обрезанный телефон или пустая строка.</param>
    /// <param name="telegramUsernameUpdate">Имя Telegram для PUT либо <c>null</c>, если не менять.</param>
    /// <param name="maxUsernameUpdate">Имя MAX для PUT либо <c>null</c>, если не менять.</param>
    private async Task SaveToOutboxAsync(
        string firstName,
        string lastName,
        string phoneNumber,
        string? telegramUsernameUpdate,
        string? maxUsernameUpdate)
    {
        var result = await _outbox!.EnqueueAsync(
            OutboxOperations.UpdateProfile(
                firstName,
                lastName,
                phoneNumber.Length == 0 ? null : phoneNumber,
                CurrentProfileVersion,
                telegramUsernameUpdate,
                maxUsernameUpdate),
            CancellationToken.None);

        if (result.Outcome == OutboxOperationOutcome.NoSession)
        {
            ApplySignedOutState();

            return;
        }

        if (result.Outcome != OutboxOperationOutcome.Enqueued)
        {
            FormError = SaveFailedText;

            return;
        }

        FirstName = firstName;
        LastName = lastName;
        PhoneNumber = phoneNumber;
        TelegramUsername = TelegramUsernameInput.Normalize(TelegramUsername);
        MaxUsername = MaxUsernameInput.Normalize(MaxUsername);
        SetBaseline(firstName, lastName, phoneNumber, TelegramUsername, MaxUsername);
        ClearFormErrors();
        Announcement = null;

        if (result.Operation is not null)
        {
            SetPendingOperation(result.Operation);

            if (result.Operation.Status == OutboxOperationStatus.Failed)
            {
                ApplyPendingFailure(result.Operation);
            }
        }
        else
        {
            await RefreshPendingAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// Сохраняет изменённый конфликтный профиль через резолвер и просит страницу закрыться.
    /// </summary>
    /// <remarks>
    /// Payload собирается той же фабрикой, что и обычная операция, но уходит не в
    /// <see cref="IOutbox.EnqueueAsync"/>, а в <see cref="IOutboxConflictResolver.EditAndRetryAsync"/>:
    /// серверную версию из снимка конфликта подставляет резолвер. Успех здесь означает лишь
    /// возврат строки в очередь; подтверждение снова придёт только от сервера. Сбой
    /// резолвера или хранилища показывается общим текстом и не роняет экран.
    /// </remarks>
    /// <param name="firstName">Обрезанное имя.</param>
    /// <param name="lastName">Обрезанная фамилия.</param>
    /// <param name="phoneNumber">Обрезанный телефон или пустая строка.</param>
    /// <param name="telegramUsernameUpdate">Имя Telegram для PUT либо <c>null</c>, если не менять.</param>
    /// <param name="maxUsernameUpdate">Имя MAX для PUT либо <c>null</c>, если не менять.</param>
    private async Task SaveConflictAsync(
        string firstName,
        string lastName,
        string phoneNumber,
        string? telegramUsernameUpdate,
        string? maxUsernameUpdate)
    {
        if (!_hasConflictOperation || _conflictOperationId is not { } operationId)
        {
            ApplyConflictUnavailable();
            return;
        }

        var resolver = _conflictResolver;

        if (resolver is null)
        {
            FormError = ConflictFailedText;
            return;
        }

        var request = OutboxOperations.UpdateProfile(
            firstName,
            lastName,
            phoneNumber.Length == 0 ? null : phoneNumber,
            CurrentProfileVersion,
            telegramUsernameUpdate,
            maxUsernameUpdate);

        bool resolved;

        try
        {
            resolved = await resolver.EditAndRetryAsync(
                operationId,
                request.PayloadJson,
                CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            FormError = ConflictFailedText;
            return;
        }
        catch (Exception)
        {
            FormError = ConflictFailedText;
            return;
        }

        if (!resolved)
        {
            FormError = ConflictFailedText;
            return;
        }

        FirstName = firstName;
        LastName = lastName;
        PhoneNumber = phoneNumber;
        TelegramUsername = TelegramUsernameInput.Normalize(TelegramUsername);
        MaxUsername = MaxUsernameInput.Normalize(MaxUsername);
        SetBaseline(firstName, lastName, phoneNumber, TelegramUsername, MaxUsername);
        ClearFormErrors();
        Announcement = null;
        ConflictResolved?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Версия серверного состояния, на котором основана показанная форма, либо <c>null</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Версия следует за baseline формы, а не за последним прочитанным ответом: если человек
    /// уже начал править поля, тихое перечитывание не подменяет их и не двигает базу — иначе
    /// правка поверх невидимого серверного изменения прошла бы без конфликта. После
    /// наложения pending baseline и версия берутся из его payload.
    /// </para>
    /// <para>
    /// Старый снимок этапа 1 мог не содержать <c>updatedAt</c>: его значение по умолчанию —
    /// не версия, а «версии нет». Такое значение уходит как <c>null</c>, сохраняя прежнее
    /// безусловное поведение до первого успешного онлайн-чтения <c>/me</c>.
    /// </para>
    /// </remarks>
    private DateTimeOffset? CurrentProfileVersion => _baselineUpdatedAt;

    /// <summary>
    /// Приводит версию из ответа или payload к значению, пригодному для запроса.
    /// </summary>
    /// <param name="updatedAt">Момент последнего изменения либо <c>null</c>.</param>
    /// <returns>Момент либо <c>null</c> для значения по умолчанию старого снимка.</returns>
    private static DateTimeOffset? NormalizeVersion(DateTimeOffset? updatedAt) =>
        updatedAt is { } value && value != default ? value : null;

    /// <summary>
    /// Значение Telegram для PUT: <c>null</c>, если оно совпадает с известным серверным,
    /// иначе каноническая строка (пустая — снять имя).
    /// </summary>
    /// <param name="normalized">Каноническое значение из формы.</param>
    private string? TelegramUsernameUpdateValue(string normalized) =>
        _profile is { } profile
            ? UsernameUpdateValue(normalized, TelegramUsernameInput.Normalize(profile.TelegramUsername))
            : UsernameUpdateValueWithoutServer(normalized, _baselineTelegramUsername);

    /// <summary>
    /// Значение MAX для PUT: <c>null</c>, если оно совпадает с известным серверным,
    /// иначе каноническая строка (пустая — снять имя).
    /// </summary>
    /// <param name="normalized">Каноническое значение из формы.</param>
    private string? MaxUsernameUpdateValue(string normalized) =>
        _profile is { } profile
            ? UsernameUpdateValue(normalized, MaxUsernameInput.Normalize(profile.MaxUsername))
            : UsernameUpdateValueWithoutServer(normalized, _baselineMaxUsername);

    /// <summary>
    /// Сравнивает желаемое имя с известным серверным значением: совпадение — «не менять».
    /// </summary>
    /// <param name="normalized">Каноническое значение из формы.</param>
    /// <param name="serverValue">Каноническое значение последнего ответа сервера.</param>
    /// <returns>Значение для PUT либо <c>null</c>.</returns>
    private static string? UsernameUpdateValue(string normalized, string serverValue) =>
        string.Equals(normalized, serverValue, StringComparison.Ordinal) ? null : normalized;

    /// <summary>
    /// Имя для PUT, когда серверный профиль ещё не прочитан: непустое намерение из payload
    /// сохраняется, а пустая форма без намерения остаётся «не менять».
    /// </summary>
    /// <param name="normalized">Каноническое значение из формы.</param>
    /// <param name="baseline">Последнее показанное/сохранённое значение формы.</param>
    /// <returns>Значение для PUT либо <c>null</c>.</returns>
    private static string? UsernameUpdateValueWithoutServer(string normalized, string baseline) =>
        normalized.Length == 0 && baseline.Length == 0 ? null : normalized;

    /// <summary>
    /// Возвращает поля к последнему сохранённому значению.
    /// </summary>
    [RelayCommand]
    private void Cancel()
    {
        if (!CanCancel)
        {
            return;
        }

        FirstName = _baselineFirstName;
        LastName = _baselineLastName;
        PhoneNumber = _baselinePhone;
        TelegramUsername = _baselineTelegramUsername;
        MaxUsername = _baselineMaxUsername;

        ClearFormErrors();
        Announcement = null;
    }

    /// <summary>
    /// Повторяет отклонённое сервером сохранение личных данных с тем же ключом.
    /// </summary>
    [RelayCommand]
    private async Task RetryPendingAsync()
    {
        if (_outbox is null || _pendingOperation is null || _isOutboxActionRunning)
        {
            return;
        }

        _isOutboxActionRunning = true;

        try
        {
            await _outbox.RetryAsync(_pendingOperation.Id, CancellationToken.None);

            await RefreshPendingAsync(CancellationToken.None);
        }
        finally
        {
            _isOutboxActionRunning = false;
        }
    }

    /// <summary>
    /// Удаляет неотправленное сохранение и возвращает значения профиля с сервера.
    /// </summary>
    /// <remarks>
    /// Подтверждение потери правок спрашивает страница: диалог — платформенный вызов, а Core
    /// про MAUI не знает. После удаления форма сбрасывается к серверным значениям
    /// принудительно, даже если человек успел что-то дописать: это и есть возврат к тому, что
    /// реально сохранено на сервере.
    /// </remarks>
    [RelayCommand]
    private async Task DeletePendingAsync()
    {
        if (_outbox is null || _pendingOperation is null || _isOutboxActionRunning)
        {
            return;
        }

        _isOutboxActionRunning = true;

        try
        {
            var deleted = await _outbox.DeleteAsync(_pendingOperation.Id, CancellationToken.None);

            if (!deleted)
            {
                return;
            }

            Announcement = null;

            await RefreshPendingAsync(CancellationToken.None);
            await LoadProfileAsync(
                silent: true,
                CancellationToken.None,
                forceForm: true);
        }
        finally
        {
            _isOutboxActionRunning = false;
        }
    }

    /// <summary>
    /// Просит страницу открыть экран сравнения для конфликтной операции профиля.
    /// </summary>
    /// <remarks>
    /// Навигация — забота страницы: ViewModel поднимает событие с идентификатором операции
    /// и остаётся проверяемой без MAUI. Для прежнего <c>Failed</c> эта команда не срабатывает:
    /// у него остаются «Повторить» и «Удалить».
    /// </remarks>
    [RelayCommand]
    private void ResolveConflict()
    {
        if (_pendingOperation is { Status: OutboxOperationStatus.Conflict } operation)
        {
            ResolveConflictRequested?.Invoke(this, operation.Id);
        }
    }

    /// <summary>
    /// Раскрывает форму смены email.
    /// </summary>
    /// <remarks>
    /// Во время кулдауна кнопка — обратный отсчёт, и нажатие ничего не делает: второе письмо
    /// сервер всё равно отвергнет, а лишний запрос тратит лимит.
    /// </remarks>
    [RelayCommand]
    private void StartEmailChange()
    {
        if (!CanStartEmailChange)
        {
            return;
        }

        NewEmail = string.Empty;
        EmailCurrentPassword = string.Empty;
        NewEmailError = null;
        EmailPasswordError = null;
        EmailFormError = null;
        EmailAnnouncement = null;
        IsEmailFormOpen = true;
    }

    /// <summary>
    /// Закрывает форму смены email без запроса.
    /// </summary>
    [RelayCommand]
    private void CancelEmailChange()
    {
        IsEmailFormOpen = false;
        NewEmail = string.Empty;
        EmailCurrentPassword = string.Empty;
        NewEmailError = null;
        EmailPasswordError = null;
        EmailFormError = null;
    }

    /// <summary>
    /// Отправляет заявку на смену адреса.
    /// </summary>
    /// <remarks>
    /// Показанный email после успеха не меняется: адрес изменится только после перехода по
    /// ссылке из письма, и до этого профиль честно показывает прежний. Кулдаун включается и
    /// по успеху, и по <c>409 auth.emailChange.cooldown</c>: оба случая значат «письмо уже
    /// ушло, повторите через минуту».
    /// </remarks>
    [RelayCommand]
    private async Task SendEmailChangeAsync()
    {
        if (IsSendingEmail)
        {
            return;
        }

        var newEmail = NewEmail.Trim();
        var currentPassword = EmailCurrentPassword;

        NewEmailError = null;
        EmailPasswordError = null;
        EmailFormError = null;

        if (newEmail.Length == 0)
        {
            NewEmailError = EmailRequiredText;
        }
        else if (!EmailPattern.IsMatch(newEmail))
        {
            NewEmailError = EmailInvalidText;
        }

        if (currentPassword.Length == 0)
        {
            EmailPasswordError = PasswordRequiredText;
        }

        if (HasNewEmailError || HasEmailPasswordError)
        {
            return;
        }

        IsSendingEmail = true;

        try
        {
            await _accountApi.RequestEmailChangeAsync(newEmail, currentPassword);

            IsEmailFormOpen = false;
            NewEmail = string.Empty;
            EmailCurrentPassword = string.Empty;
            EmailAnnouncement = Loc.T("Письмо отправлено на {0}", newEmail);

            StartCooldown();
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            await EndSessionAsync();
        }
        catch (BarberSearchApiException exception)
        {
            ApplyEmailChangeFailure(exception);
        }
        catch (HttpRequestException)
        {
            EmailFormError = NetworkText;
        }
        catch (OperationCanceledException)
        {
            EmailFormError = NetworkText;
        }
        finally
        {
            IsSendingEmail = false;
        }
    }

    /// <summary>
    /// Читает профиль и раскладывает его по экрану.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Тихое обновление не показывает индикатор и не стирает данные при ошибке. Первая
    /// загрузка без данных показывает состояние ошибки с «Повторить»; <c>401</c> гасит
    /// сессию, остальные ответы сессию не трогают.
    /// </para>
    /// <para>
    /// Причина ошибки не стирается в начале чтения, а индикатор первой загрузки не
    /// переключается: тихая попытка цикла не имеет права гасить блок с причиной и
    /// «Повторить», иначе на каждой паузе экран мигал бы пустым местом. Форма при этом тоже
    /// не сбрасывается — она принадлежит человеку, а не последнему ответу сервера.
    /// </para>
    /// </remarks>
    /// <param name="silent">Не показывать индикатор первой загрузки: данные уже на экране.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <param name="forceForm">
    /// Перезаписать форму серверными значениями даже при несохранённых правках.
    /// </param>
    /// <param name="freshOnly">
    /// Применять только ответ сервера: откат ридера на снимок этапа 1 не считается успешным
    /// чтением и не трогает показанные данные и базовую версию. Нужно событию delta: снимок
    /// не является серверным ответом, а экран уже показывает текущее состояние.
    /// </param>
    /// <param name="suppressError">
    /// Не показывать причину сбоя и не запускать автоповтор: тихая инвалидация delta не
    /// должна менять блок ошибки и текущие данные.
    /// </param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadProfileAsync(
        bool silent,
        CancellationToken cancellationToken,
        bool forceForm = false,
        bool freshOnly = false,
        bool suppressError = false)
    {
        if (!silent)
        {
            IsProfileLoading = true;
        }

        var kind = ApiFailureKind.None;

        try
        {
            var (profile, offlineSavedAt) = await ReadProfileAsync(cancellationToken);

            if (freshOnly && offlineSavedAt is not null)
            {
                // Откат на снимок этапа 1 — не серверный ответ: для delta-события он не должен
                // подменять текущие поля, baseline и версию устаревшим состоянием.
                return ApiFailureKind.Transport;
            }

            ProfileError = null;
            _profileFailureKind = ApiFailureKind.None;
            SetOfflineSavedAt(offlineSavedAt);
            ApplyProfile(profile, forceForm);

            if (_outbox is not null)
            {
                // Профиль с сервера мог не знать о неотправленной правке: показываем её поверх
                // сохранённых значений, но только если человек не пишет своё в форме.
                await RefreshPendingAsync(cancellationToken);
            }
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            kind = ApiFailureKind.Terminal;

            await EndSessionAsync();
        }
        catch (BarberSearchApiException exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (!suppressError)
            {
                ProfileError = exception.StatusCode == HttpStatusCode.TooManyRequests
                    ? TooManyRequestsText
                    : LoadFailedText;
            }
        }
        catch (HttpRequestException exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (!suppressError)
            {
                ProfileError = NetworkText;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Таймаут транспорта приходит отменой: для человека это отсутствие связи.
            kind = ApiFailureKind.Transport;

            if (!suppressError)
            {
                ProfileError = NetworkText;
            }
        }
        catch (InvalidOperationException)
        {
            // Пустой ответ сервера: для экрана это та же недоступность профиля.
            kind = ApiFailureKind.Terminal;

            if (!suppressError)
            {
                ProfileError = LoadFailedText;
            }
        }
        finally
        {
            // Тихая попытка не трогает флаг первой загрузки: он ей не принадлежит.
            if (!silent)
            {
                IsProfileLoading = false;
            }
        }

        if (kind == ApiFailureKind.None)
        {
            // Настоящая отмена уже прервала метод, поэтому сюда приходит только успех:
            // повторять больше нечего.
            return kind;
        }

        // Вид сбоя запоминается для каждого неуспеха, а не только для повторяемого.
        _profileFailureKind = kind;

        // Сбой пришёл, пока страница видна: цикл может повторить чтение сам. Если он уже
        // работает, Start ничего не сделает — второй цикл удвоил бы запросы.
        if (!suppressError)
        {
            TryStartAutoRetry();
        }

        return kind;
    }

    /// <summary>
    /// Читает профиль: напрямую или через локальный кэш, если экран открыт с ридером.
    /// </summary>
    /// <remarks>
    /// Без ридера экран ходит в API как раньше. С ридером профиль читается под общим ключом
    /// <c>user:me</c> со сроком личных данных: без сети форма получит последние сохранённые
    /// значения, а сбой сети без кэша придёт тем же исключением, что и прежде, поэтому ошибку,
    /// «Повторить» и цикл повтора экран показывает сам.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>
    /// Профиль и момент сохранения копии, если она взята из кэша; иначе <c>null</c>.
    /// </returns>
    private async Task<(MyProfileResponse Profile, DateTimeOffset? OfflineSavedAt)> ReadProfileAsync(
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            return (await _accountApi.GetMyProfileAsync(cancellationToken), null);
        }

        var result = await _offline.ReadAsync(
            CacheKeys.User(CacheKeys.Me),
            token => _accountApi.GetMyProfileAsync(token),
            CacheDurations.UserData,
            cancellationToken);

        return (result.Value, result.FromCache ? result.SavedAt : (DateTimeOffset?)null);
    }

    /// <summary>
    /// Одна попытка цикла: перечитать профиль, не гася причину ошибки и карточки.
    /// </summary>
    /// <remarks>
    /// Условия перепроверяются на момент попытки: пока цикл ждал паузу, ошибку могли снять
    /// или сессию могли погасить. Тогда повторять нечего, и цикл останавливается.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private Task<ApiFailureKind> RetryProfileAttemptAsync(CancellationToken cancellationToken)
    {
        // Профиля ещё нет — только тогда ошибка и «Повторить» видны на экране. У загруженного
        // профиля тихий сбой ничем не показан, и повторять его молча нельзя.
        if (_profile is not null || ProfileError is null || !_profileFailureKind.IsRetryable())
        {
            return Task.FromResult(ApiFailureKind.None);
        }

        return LoadProfileAsync(silent: true, cancellationToken);
    }

    /// <summary>
    /// Запускает цикл, если страница видна, а ошибка чтения профиля повторяемая.
    /// </summary>
    /// <remarks>
    /// Отдельный метод нужен потому, что «видна» — сигнал страницы, а не следствие нажатия:
    /// повтор после сбоя запускается и из завершения загрузки, но только пока страница видна.
    /// </remarks>
    private void TryStartAutoRetry()
    {
        if (!_isPageVisible || !IsAuthenticated || IsProfileLoading || _profile is not null)
        {
            return;
        }

        if (ProfileError is null || !_profileFailureKind.IsRetryable())
        {
            return;
        }

        _autoRetry.Start(RetryProfileAttemptAsync);
    }

    /// <summary>
    /// Останавливает цикл, не трогая признак «страница видна».
    /// </summary>
    /// <remarks>
    /// Нужен кнопке «Повторить»: она останавливает фон, но страница остаётся видимой, и после
    /// ответа цикл имеет право запуститься снова. Публичный <see cref="StopAutoRetry"/>
    /// дополнительно помечает страницу скрытой — для кнопки это неверно.
    /// </remarks>
    private void StopAutoRetryLoop() => _autoRetry.Stop();

    /// <summary>
    /// Переключает строку «Пробуем снова…» вслед за состоянием цикла.
    /// </summary>
    private void OnAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _autoRetry.IsRunning;

    /// <summary>
    /// Раскладывает отказ сохранения по полям и текстам.
    /// </summary>
    /// <remarks>
    /// Сервер собирает ошибки всех полей за один ответ, поэтому раскладываются все сразу:
    /// человек исправляет причину, а не проходит по одной ошибке за нажатие. Общий текст
    /// остаётся только для отказа, который не относится к известному полю.
    /// </remarks>
    private void ApplySaveFailure(BarberSearchApiException exception)
    {
        var hasFieldError = false;

        if (exception.ErrorCodes.Contains(UpdateFirstNameCode, StringComparer.Ordinal))
        {
            FirstNameError = NameRequiredText;
            hasFieldError = true;
        }

        if (exception.ErrorCodes.Contains(UpdateLastNameCode, StringComparer.Ordinal))
        {
            LastNameError = LastNameRequiredText;
            hasFieldError = true;
        }

        if (exception.ErrorCodes.Contains(UpdatePhoneCode, StringComparer.Ordinal))
        {
            PhoneNumberError = PhoneInvalidText;
            hasFieldError = true;
        }

        if (exception.ErrorCodes.Contains(UpdateTelegramUsernameCode, StringComparer.Ordinal))
        {
            TelegramUsernameError = TelegramUsernameInvalidText;
            hasFieldError = true;
        }

        if (exception.ErrorCodes.Contains(UpdateMaxUsernameCode, StringComparer.Ordinal))
        {
            MaxUsernameError = MaxUsernameInvalidText;
            hasFieldError = true;
        }

        if (exception.ErrorCodes.Contains(UpdateUsernameRequiredCode, StringComparer.Ordinal))
        {
            UsernamesError = UsernamesRequiredText;
            hasFieldError = true;
        }

        if (!hasFieldError)
        {
            FormError = Describe(exception, SaveFailedText);
        }
    }

    /// <summary>
    /// Пересчитывает неподтверждённое сохранение по очереди и накладывает его на форму.
    /// </summary>
    /// <remarks>
    /// Показывается последняя строка профиля в очереди: при слиянии и повторной правке она и
    /// есть желаемое состояние пользователя. Значения из payload применяются только к форме
    /// без собственных правок; ошибки сервера раскладываются по полям существующими текстами.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RefreshPendingAsync(CancellationToken cancellationToken)
    {
        if (_outbox is null)
        {
            return;
        }

        var operations = await _outbox.GetOperationsAsync(
            OutboxOperationKind.ProfileUpdate,
            OutboxEntityKeys.Profile,
            cancellationToken);

        var operation = operations.Count == 0 ? null : operations[^1];

        if (operation is not null && ReadPendingPayload(operation) is { } payload && !IsDirty)
        {
            ApplyPendingForm(payload);
        }

        SetPendingOperation(operation);

        if (operation is { Status: OutboxOperationStatus.Failed })
        {
            ApplyPendingFailure(operation);
        }
        else if (operation is { Status: OutboxOperationStatus.Conflict })
        {
            // Конфликт — не успех и не отказ этапа 2: прежнее «Изменения сохранены.» здесь
            // не должно висеть рядом с «Нужно решить».
            Announcement = null;
            ClearOperationFailure();
        }
        else
        {
            ClearOperationFailure();
        }
    }

    /// <summary>
    /// Тихо перечитывает профиль после подтверждения очереди, не более одного раза одновременно.
    /// </summary>
    /// <remarks>
    /// Событие, пришедшее во время чтения, ставит ещё один проход после него. «Изменения
    /// сохранены.» показывается только когда чтение удалось и в очереди не появилось новой
    /// неподтверждённой правки; сбой чтения подтверждённый успех не откатывает.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private Task RefreshAfterOutboxAsync(CancellationToken cancellationToken) =>
        RunSilentRefreshAsync(
            announceSuccess: true,
            freshOnly: false,
            suppressError: false,
            cancellationToken);

    /// <summary>
    /// Тихо перечитывает профиль после события delta, не более одного чтения одновременно.
    /// </summary>
    /// <remarks>
    /// Событие, пришедшее во время чтения, ставит один отложенный проход. Успех outbox здесь
    /// не показывается: delta не подтверждает операцию, а лишь сообщает, что ресурс изменился.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private Task RefreshAfterSyncAsync(CancellationToken cancellationToken) =>
        RunSilentRefreshAsync(
            announceSuccess: false,
            freshOnly: true,
            suppressError: true,
            cancellationToken);

    /// <summary>
    /// Общий цикл тихого перечитывания: одно чтение за раз и не больше одного отложенного
    /// прохода на все события очереди и delta.
    /// </summary>
    /// <param name="announceSuccess">
    /// Показывать «Изменения сохранены.» после успешного прохода: так завершается
    /// подтверждённая операция очереди, но не событие delta.
    /// </param>
    /// <param name="freshOnly">Применять только ответ сервера, а не снимок этапа 1.</param>
    /// <param name="suppressError">
    /// Не менять блок ошибки и не запускать автоповтор при сбое чтения.
    /// </param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RunSilentRefreshAsync(
        bool announceSuccess,
        bool freshOnly,
        bool suppressError,
        CancellationToken cancellationToken)
    {
        if (_isSilentRefreshRunning)
        {
            if (announceSuccess)
            {
                _isOutboxRefreshPending = true;
            }
            else
            {
                _isSyncRefreshPending = true;
            }

            return;
        }

        _isSilentRefreshRunning = true;
        var announce = announceSuccess;
        var requireFresh = freshOnly;
        var hideError = suppressError;

        try
        {
            while (true)
            {
                var outboxPass = announce || _isOutboxRefreshPending;
                var syncPass = _isSyncRefreshPending;
                var announceThisPass = outboxPass;
                var requireFreshThisPass = requireFresh || (syncPass && !outboxPass);
                var hideErrorThisPass = hideError || (syncPass && !outboxPass);

                _isOutboxRefreshPending = false;
                _isSyncRefreshPending = false;
                announce = false;
                requireFresh = false;
                hideError = false;

                var kind = await LoadProfileAsync(
                    silent: true,
                    cancellationToken,
                    freshOnly: requireFreshThisPass,
                    suppressError: hideErrorThisPass);

                if (announceThisPass && kind == ApiFailureKind.None && !IsDirty && _pendingOperation is null)
                {
                    Announcement = SavedText;
                }

                if (!_isOutboxRefreshPending && !_isSyncRefreshPending)
                {
                    break;
                }
            }
        }
        finally
        {
            _isSilentRefreshRunning = false;
        }
    }

    /// <summary>
    /// Накладывает значения неотправленного сохранения на форму и обновляет её baseline.
    /// </summary>
    /// <param name="payload">Тело операции сохранения профиля.</param>
    private void ApplyPendingForm(ProfileUpdatePayload payload)
    {
        FirstName = payload.FirstName;
        LastName = payload.LastName;
        PhoneNumber = payload.PhoneNumber ?? string.Empty;
        if (payload.TelegramUsername is not null)
        {
            TelegramUsername = TelegramUsernameInput.Normalize(payload.TelegramUsername);
        }

        if (payload.MaxUsername is not null)
        {
            MaxUsername = MaxUsernameInput.Normalize(payload.MaxUsername);
        }

        SetBaseline(FirstName, LastName, PhoneNumber, TelegramUsername, MaxUsername);
        _baselineUpdatedAt = NormalizeVersion(payload.ExpectedUpdatedAt);
    }

    /// <summary>
    /// Разбирает payload операции сохранения профиля.
    /// </summary>
    /// <param name="operation">Операция очереди.</param>
    /// <returns>Тело либо <c>null</c>, если формат не поддержан.</returns>
    private static ProfileUpdatePayload? ReadPendingPayload(OutboxOperation operation)
    {
        try
        {
            return JsonSerializer.Deserialize<ProfileUpdatePayload>(
                operation.PayloadJson,
                ApiJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Запоминает показанную операцию очереди и уведомляет привязки о смене состояния.
    /// </summary>
    /// <param name="operation">Операция либо <c>null</c>, когда очереди по профилю нет.</param>
    private void SetPendingOperation(OutboxOperation? operation)
    {
        _pendingOperation = operation;

        OnPropertyChanged(nameof(HasPendingOperation));
        OnPropertyChanged(nameof(PendingStatusText));
        OnPropertyChanged(nameof(HasPendingFailure));
        OnPropertyChanged(nameof(HasPendingConflict));
        OnPropertyChanged(nameof(CanSave));
    }

    /// <summary>
    /// Раскладывает окончательный отказ сохранения по полям существующими текстами.
    /// </summary>
    /// <remarks>
    /// Сервер может вернуть ошибки нескольких полей сразу; общий текст остаётся только для
    /// отказа, который не относится к известному полю. Английский <c>detail</c> не используется.
    /// </remarks>
    /// <param name="operation">Отклонённая операция очереди.</param>
    private void ApplyPendingFailure(OutboxOperation operation)
    {
        Announcement = null;
        ClearOperationFailure();

        var hasFieldError = false;

        if (HasOperationCode(operation, UpdateFirstNameCode))
        {
            FirstNameError = NameRequiredText;
            hasFieldError = true;
        }

        if (HasOperationCode(operation, UpdateLastNameCode))
        {
            LastNameError = LastNameRequiredText;
            hasFieldError = true;
        }

        if (HasOperationCode(operation, UpdatePhoneCode))
        {
            PhoneNumberError = PhoneInvalidText;
            hasFieldError = true;
        }

        if (HasOperationCode(operation, UpdateTelegramUsernameCode))
        {
            TelegramUsernameError = TelegramUsernameInvalidText;
            hasFieldError = true;
        }

        if (HasOperationCode(operation, UpdateMaxUsernameCode))
        {
            MaxUsernameError = MaxUsernameInvalidText;
            hasFieldError = true;
        }

        if (HasOperationCode(operation, UpdateUsernameRequiredCode))
        {
            UsernamesError = UsernamesRequiredText;
            hasFieldError = true;
        }

        if (!hasFieldError)
        {
            FormError = DescribeOperationFailure(operation);
        }
    }

    /// <summary>
    /// Переводит окончательный отказ очереди в текст по статусу, сохраняя прежние тексты экрана.
    /// </summary>
    /// <param name="operation">Отклонённая операция очереди.</param>
    /// <returns>Текст для человека.</returns>
    private static string DescribeOperationFailure(OutboxOperation operation) =>
        operation.LastHttpStatus switch
        {
            (int)HttpStatusCode.TooManyRequests => TooManyRequestsText,
            (int)HttpStatusCode.Unauthorized => SessionExpiredText,
            _ => OutboxText.DescribeFailure(operation),
        };

    /// <summary>
    /// Проверяет наличие публичного кода ошибки у операции очереди.
    /// </summary>
    /// <param name="operation">Операция очереди.</param>
    /// <param name="code">Публичный код.</param>
    /// <returns><c>true</c>, если код есть в первом коде или списке кодов.</returns>
    private static bool HasOperationCode(OutboxOperation operation, string code) =>
        string.Equals(operation.LastErrorCode, code, StringComparison.Ordinal)
        || operation.LastErrorCodes.Contains(code, StringComparer.Ordinal);

    /// <summary>
    /// Снимает ошибки формы, оставшиеся от отклонённой операции очереди.
    /// </summary>
    private void ClearOperationFailure()
    {
        FirstNameError = null;
        LastNameError = null;
        PhoneNumberError = null;
        TelegramUsernameError = null;
        MaxUsernameError = null;
        UsernamesError = null;
        FormError = null;
    }

    /// <summary>
    /// Раскладывает отказ смены email по полям, текстам и кулдауну.
    /// </summary>
    /// <remarks>
    /// Порядок повторяет веб: сначала публичные коды, потом <c>429</c>, потом общий текст.
    /// Занятый адрес показывается у поля: исправлять пользователю именно его.
    /// </remarks>
    private void ApplyEmailChangeFailure(BarberSearchApiException exception)
    {
        if (HasCode(exception, ChangeEmailNewEmailCode))
        {
            NewEmailError = EmailChangeNewEmailCodeText;
        }
        else if (HasCode(exception, ChangeEmailSameEmailCode))
        {
            NewEmailError = EmailChangeSameEmailText;
        }
        else if (HasCode(exception, ChangeEmailInvalidPasswordCode))
        {
            EmailPasswordError = EmailChangeInvalidPasswordText;
        }
        else if (HasCode(exception, ChangeEmailTakenCode))
        {
            NewEmailError = EmailChangeTakenText;
        }
        else if (HasCode(exception, ChangeEmailCooldownCode))
        {
            EmailFormError = EmailCooldownText;
            StartCooldown();
        }
        else if (HasCode(exception, ChangeEmailUnavailableCode))
        {
            EmailFormError = EmailUnavailableText;
        }
        else if (HasCode(exception, ChangeEmailInvalidCode))
        {
            EmailFormError = EmailInvalidLinkText;
        }
        else if (exception.StatusCode == HttpStatusCode.TooManyRequests)
        {
            EmailFormError = EmailTooManyAttemptsText;
        }
        else
        {
            EmailFormError = EmailChangeFailedText;
        }
    }

    /// <summary>
    /// Включает кулдаун на полную длину.
    /// </summary>
    private void StartCooldown() => CooldownRemaining = CooldownSeconds;

    /// <summary>
    /// Запоминает значения, к которым вернёт «Отменить».
    /// </summary>
    private void SetBaseline(
        string firstName,
        string lastName,
        string phoneNumber,
        string telegramUsername,
        string maxUsername)
    {
        _baselineFirstName = firstName;
        _baselineLastName = lastName;
        _baselinePhone = phoneNumber;
        _baselineTelegramUsername = telegramUsername;
        _baselineMaxUsername = maxUsername;
        _formInitialized = true;

        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanCancel));
    }

    /// <summary>
    /// Ставит или снимает пометку о показанных сохранённых данных.
    /// </summary>
    /// <remarks>
    /// Пометка следует за тем, что реально видно на экране: свежее чтение её снимает, чтение из
    /// кэша ставит с моментом сохранения, а сбой чтения уже показанные данные не трогает.
    /// </remarks>
    /// <param name="savedAt">Момент сохранения показанных данных; <c>null</c> — данные свежие.</param>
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
    /// Гасит сессию: пара мертва, страница вернёт на вкладку «Профиль».
    /// </summary>
    private async Task EndSessionAsync()
    {
        ApplySignedOutState();

        await _session.ClearAsync(CancellationToken.None);
    }

    /// <summary>
    /// Стирает ошибки формы личных данных.
    /// </summary>
    private void ClearFormErrors()
    {
        FirstNameError = null;
        LastNameError = null;
        PhoneNumberError = null;
        TelegramUsernameError = null;
        MaxUsernameError = null;
        UsernamesError = null;
        FormError = null;
    }

    /// <summary>
    /// Переводит сбой API в текст по статусу, не показывая английский <c>detail</c>.
    /// </summary>
    private static string Describe(BarberSearchApiException exception, string fallback) =>
        exception.StatusCode switch
        {
            HttpStatusCode.TooManyRequests => TooManyRequestsText,
            HttpStatusCode.Unauthorized => SessionExpiredText,
            _ => fallback,
        };

    /// <summary>
    /// Проверяет наличие публичного кода ошибки.
    /// </summary>
    private static bool HasCode(BarberSearchApiException exception, string code) =>
        exception.ErrorCodes.Contains(code, StringComparer.Ordinal);

    /// <summary>
    /// Правка поля сбрасывает ошибку под ним и прошлое сообщение об успехе.
    /// </summary>
    partial void OnFirstNameChanged(string value)
    {
        _ = value;

        FirstNameError = null;
        OnFormInputChanged();
    }

    /// <summary>
    /// Правка поля сбрасывает ошибку под ним и прошлое сообщение об успехе.
    /// </summary>
    partial void OnLastNameChanged(string value)
    {
        _ = value;

        LastNameError = null;
        OnFormInputChanged();
    }

    /// <summary>
    /// Правка имени Telegram снимает ошибку под полем и прошлое сообщение об успехе.
    /// </summary>
    /// <param name="value">Новое значение.</param>
    partial void OnTelegramUsernameChanged(string value)
    {
        _ = value;

        TelegramUsernameError = null;
        UsernamesError = null;
        OnFormInputChanged();
    }

    /// <summary>
    /// Правка имени MAX снимает ошибку под полем и прошлое сообщение об успехе.
    /// </summary>
    /// <param name="value">Новое значение.</param>
    partial void OnMaxUsernameChanged(string value)
    {
        _ = value;

        MaxUsernameError = null;
        UsernamesError = null;
        OnFormInputChanged();
    }

    /// <summary>
    /// Правка телефона дописывает код страны, сбрасывает ошибку под полем и прошлое
    /// сообщение об успехе.
    /// </summary>
    /// <remarks>
    /// Набранная национальная часть («9991234567») сразу получает <c>+7</c>, а нестираемое
    /// начало <c>+7</c> и курсор держит <c>PhonePrefixBehavior</c> — то же поле, что в
    /// «Записать клиента» и «Создать салон». Девятку первой цифры мобильного человек
    /// набирает сам. Повторный вход сюда после подстановки ничего не меняет и только тогда
    /// начинает новую логическую попытку: ошибка поля уже снята.
    /// </remarks>
    /// <param name="value">Новый телефон.</param>
    partial void OnPhoneNumberChanged(string value)
    {
        PhoneNumberError = null;

        var prefixed = PhoneInput.EnsureCountryCode(value);

        if (!string.Equals(prefixed, value, StringComparison.Ordinal))
        {
            PhoneNumber = prefixed;

            return;
        }

        OnFormInputChanged();
    }

    /// <summary>
    /// Общая реакция формы на правку: снять сообщения и пересчитать доступность кнопок.
    /// </summary>
    private void OnFormInputChanged()
    {
        Announcement = null;
        FormError = null;

        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanCancel));
    }

    /// <summary>
    /// Правка адреса снимает ошибку под полем.
    /// </summary>
    partial void OnNewEmailChanged(string value)
    {
        _ = value;
        NewEmailError = null;
        EmailFormError = null;
    }

    /// <summary>
    /// Правка пароля снимает ошибку под полем.
    /// </summary>
    partial void OnEmailCurrentPasswordChanged(string value)
    {
        _ = value;
        EmailPasswordError = null;
        EmailFormError = null;
    }
}
