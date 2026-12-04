using System.Globalization;
using System.Net;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Auth;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Экран «Безопасность»: смена пароля и подтверждение адреса электронной почты.
/// </summary>
/// <remarks>
/// <para>
/// Смена пароля — единственное место, где после <c>204</c> нужен повторный вход: сервер
/// отзывает все refresh-токены и ротирует <c>SecurityStamp</c>, поэтому текущая пара
/// перестаёт работать сразу, а не через пятнадцать минут. Пара меняется здесь же, через
/// <see cref="TokenSession.ApplyAsync"/>, и человек остаётся в аккаунте.
/// </para>
/// <para>
/// Подтверждение email — письмо со ссылкой: приложение её не открывает и не разбирает,
/// ссылка ведёт на веб. Для подтверждённого адреса кнопки отправки нет: сервер ответил бы
/// <c>204</c> и письма не послал.
/// </para>
/// <para>
/// Профиль читается при каждом появлении экрана — первый раз с индикатором, повторно молча.
/// Ошибка тихого обновления данные не убирает; <c>401</c> гасит сессию и возвращает на
/// вкладку «Профиль».
/// </para>
/// </remarks>
public sealed partial class SecurityViewModel : ObservableObject
{
    private static string LoadFailedText => Loc.T("Не удалось загрузить профиль.");
    private static string NetworkText => Loc.T("Нет связи с сервером. Проверьте подключение и повторите попытку.");
    private static string TooManyRequestsText => Loc.T("Слишком много запросов. Подождите минуту и повторите.");

    private static string CurrentPasswordRequiredText => Loc.T("Введите текущий пароль.");
    private static string NewPasswordRequiredText => Loc.T("Введите новый пароль.");
    private static string PasswordTooShortText => Loc.T("Минимум 12 символов.");
    private static string PasswordTooLongText => Loc.T("Максимум 128 символов.");
    private static string PasswordSameAsCurrentText => Loc.T("Новый пароль должен отличаться от текущего.");
    private static string PasswordMismatchText => Loc.T("Пароли не совпадают.");
    private static string InvalidCurrentPasswordText => Loc.T("Текущий пароль неверный.");
    private static string PasswordCommonText => Loc.T("Этот пароль слишком распространён.");
    private static string PasswordEqualsEmailText => Loc.T("Пароль не должен совпадать с email.");
    private static string PasswordEqualsNameText => Loc.T("Пароль не должен совпадать с именем или фамилией.");
    private static string ChangePasswordFailedText => Loc.T("Не удалось сменить пароль.");
    private static string PasswordChangedText => Loc.T(
        "Пароль изменён. Остальные сессии входа завершены — здесь вы остались.");

    private static string EmailCooldownText => Loc.T("Письмо уже отправлено. Повторите через минуту.");
    private static string EmailUnavailableText => Loc.T("Отправка писем пока не настроена.");
    private static string EmailSendFailedText => Loc.T("Не удалось отправить письмо. Попробуйте позже.");
    private static string EmailInvalidLinkText => Loc.T("Ссылка недействительна или устарела.");

    private const string InvalidCurrentPasswordCode = "auth.changePassword.invalidCurrentPassword";
    private const string PasswordRequiredCode = "auth.password.required";
    private const string PasswordTooShortCode = "auth.password.tooShort";
    private const string PasswordTooLongCode = "auth.password.tooLong";
    private const string PasswordCommonCode = "auth.password.common";
    private const string PasswordEqualsEmailCode = "auth.password.equalsEmail";
    private const string PasswordEqualsNameCode = "auth.password.equalsName";

    private const string VerificationCooldownCode = "auth.emailVerification.cooldown";
    private const string VerificationUnavailableCode = "auth.emailVerification.unavailable";
    private const string VerificationInvalidCode = "auth.emailVerification.invalid";

    /// <summary>
    /// Минимальная длина пароля — та же, что проверяет сервер.
    /// </summary>
    public const int MinPasswordLength = 12;

    /// <summary>
    /// Максимальная длина пароля — та же, что проверяет сервер.
    /// </summary>
    public const int MaxPasswordLength = 128;

    /// <summary>
    /// Длительность кулдауна отправки письма.
    /// </summary>
    private const int ResendCooldownSeconds = 60;

    private readonly IAccountApi _accountApi;
    private readonly IAuthApi _authApi;
    private readonly TokenSession _session;
    private readonly QuickSignInService _quickSignIn;

    /// <summary>
    /// Цикл автоповтора чтения профиля: под причиной ошибки видна строка «Пробуем снова…».
    /// </summary>
    private readonly AutoRetryLoop _autoRetry;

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

    private MyProfileResponse? _profile;

    /// <summary>
    /// Готовность платформенного ключа; <c>null</c> — ещё не читалась.
    /// </summary>
    /// <remarks>
    /// Отдельный ответ <see cref="SessionKeyAvailability"/> вместо флага: экран обязан
    /// различить «нет железа» (карточки нет вовсе) и «не добавлен отпечаток» (карточка есть,
    /// тумблер неактивен, строка говорит, что поправить в настройках телефона).
    /// </remarks>
    private SessionKeyAvailability? _quickSignInAvailability;

    /// <summary>
    /// Создаёт экран безопасности.
    /// </summary>
    /// <param name="accountApi">Профиль, смена пароля и письмо подтверждения.</param>
    /// <param name="authApi">Повторный вход после смены пароля.</param>
    /// <param name="session">Сессия — источник правды о входе и владелец пары.</param>
    /// <param name="quickSignIn">
    /// Быстрый вход по биометрии: переключатель карточки и состояние привязки.
    /// </param>
    /// <param name="autoRetry">
    /// Цикл автоповтора чтения профиля; <c>null</c> — собственный цикл с обычным расписанием.
    /// Параметр необязательный и стоит последним, чтобы существующие позиционные вызовы
    /// (DI и тесты) не менялись; <paramref name="quickSignIn"/> — последняя обязательная
    /// зависимость, потому что необязательный параметр не может стоять перед обязательным.
    /// </param>
    public SecurityViewModel(
        IAccountApi accountApi,
        IAuthApi authApi,
        TokenSession session,
        QuickSignInService quickSignIn,
        AutoRetryLoop? autoRetry = null)
    {
        ArgumentNullException.ThrowIfNull(accountApi);
        ArgumentNullException.ThrowIfNull(authApi);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(quickSignIn);

        _accountApi = accountApi;
        _authApi = authApi;
        _session = session;
        _quickSignIn = quickSignIn;

        _autoRetry = autoRetry ?? new AutoRetryLoop();
        _autoRetry.StateChanged += OnAutoRetryStateChanged;
    }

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
    /// Идёт первая загрузка профиля.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    [NotifyPropertyChangedFor(nameof(ShowResendButton))]
    [NotifyPropertyChangedFor(nameof(CanResend))]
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
    /// Адрес из профиля.
    /// </summary>
    [ObservableProperty]
    private string? _email;

    /// <summary>
    /// Подтверждён ли адрес.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmailVerifiedText))]
    [NotifyPropertyChangedFor(nameof(VerificationDescription))]
    [NotifyPropertyChangedFor(nameof(ShowResendButton))]
    [NotifyPropertyChangedFor(nameof(CanResend))]
    private bool _isEmailVerified;

    /// <summary>
    /// Раскрыта форма смены пароля.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOpenPasswordButton))]
    private bool _isPasswordFormOpen;

    /// <summary>
    /// Текущий пароль из формы.
    /// </summary>
    [ObservableProperty]
    private string _currentPassword = string.Empty;

    /// <summary>
    /// Новый пароль из формы.
    /// </summary>
    [ObservableProperty]
    private string _newPassword = string.Empty;

    /// <summary>
    /// Повтор нового пароля.
    /// </summary>
    [ObservableProperty]
    private string _confirmPassword = string.Empty;

    /// <summary>
    /// Ошибка поля «Текущий пароль».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentPasswordError))]
    private string? _currentPasswordError;

    /// <summary>
    /// Ошибка поля «Новый пароль».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewPasswordError))]
    private string? _newPasswordError;

    /// <summary>
    /// Ошибка поля «Повторите пароль».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConfirmPasswordError))]
    private string? _confirmPasswordError;

    /// <summary>
    /// Общая ошибка формы пароля.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPasswordFormError))]
    private string? _passwordFormError;

    /// <summary>
    /// Идёт смена пароля: повторное нажатие игнорируется.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangePassword))]
    [NotifyPropertyChangedFor(nameof(ChangePasswordButtonText))]
    private bool _isChangingPassword;

    /// <summary>
    /// Сообщение об успешной смене пароля.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPasswordAnnouncement))]
    private string? _passwordAnnouncement;

    /// <summary>
    /// Идёт отправка письма подтверждения.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowResendButton))]
    [NotifyPropertyChangedFor(nameof(ResendButtonText))]
    [NotifyPropertyChangedFor(nameof(CanResend))]
    private bool _isSendingVerification;

    /// <summary>
    /// Остаток кулдауна отправки письма; тикает таймер страницы.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCooldownActive))]
    [NotifyPropertyChangedFor(nameof(ResendButtonText))]
    [NotifyPropertyChangedFor(nameof(CanResend))]
    private int _cooldownRemaining;

    /// <summary>
    /// Подтверждение отправки письма: «Письмо отправлено на {email}.».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVerificationNotice))]
    private string? _verificationNotice;

    /// <summary>
    /// Ошибка отправки письма.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVerificationError))]
    private string? _verificationError;

    private bool _quickSignInEnabled;

    /// <summary>
    /// Положение переключателя «Быстрый вход».
    /// </summary>
    /// <remarks>
    /// <para>
    /// Источник правды — <see cref="QuickSignInService.HasSealedSession"/>, а не
    /// <see cref="QuickSignInService.IsEnabled"/>: флаг «включено», переживший блоб, — это
    /// разорванная привязка, и человек входит по паролю. Тумблер, читающий такой флаг,
    /// обещал бы вход, которого нет.
    /// </para>
    /// <para>
    /// Свойство написано руками, а не через <c>[ObservableProperty]</c>: неудача обязана
    /// вернуть тумблер в прежнее положение, записав поле и подняв уведомление, без повторного
    /// запуска действия. Анализатор MVVM запрещает трогать поле, помеченное атрибутом.
    /// </para>
    /// </remarks>
    public bool QuickSignInEnabled
    {
        get => _quickSignInEnabled;
        set => SetProperty(ref _quickSignInEnabled, value);
    }

    /// <summary>
    /// Идёт системный диалог подтверждения.
    /// </summary>
    /// <remarks>
    /// Пока диалог открыт, тумблер неактивен и повторное нажатие ничего не запускает:
    /// второй диалог поверх первого не должен ни открыться, ни пройти сам.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuickSignInStatus))]
    [NotifyPropertyChangedFor(nameof(HasQuickSignInStatus))]
    [NotifyPropertyChangedFor(nameof(CanToggleQuickSignIn))]
    private bool _isQuickSignInBusy;

    /// <summary>
    /// Итог последнего действия: включено, выключено или включить не удалось.
    /// </summary>
    /// <remarks>
    /// Хранится отдельно от положения тумблера: при неудачном включении тумблер
    /// возвращается назад, а строка обязана объяснить, почему он не остался включённым.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuickSignInStatus))]
    [NotifyPropertyChangedFor(nameof(HasQuickSignInStatus))]
    private string? _quickSignInResult;

    /// <summary>
    /// Показывать карточку «Быстрый вход».
    /// </summary>
    /// <remarks>
    /// <para>
    /// Карточка живёт внутри блока с данными профиля: на «Безопасность» нельзя попасть без
    /// входа, но профиль мог не загрузиться, и тогда показывать настройку нечему.
    /// </para>
    /// <para>
    /// При <see cref="SessionKeyAvailability.NoHardware"/> карточки нет вовсе — как
    /// переключатель напоминаний без <c>push.json</c>: настройка, которой не существует,
    /// не предлагается. Остальные отказы платформы карточку оставляют и объясняют, что
    /// поправить в настройках телефона.
    /// </para>
    /// </remarks>
    public bool ShowQuickSignInCard =>
        ShowContent
        && _quickSignInAvailability is { } availability
        && availability != SessionKeyAvailability.NoHardware;

    /// <summary>
    /// Тумблер можно нажимать: платформа готова и диалог не идёт.
    /// </summary>
    public bool CanToggleQuickSignIn =>
        ShowQuickSignInCard
        && _quickSignInAvailability == SessionKeyAvailability.Available
        && !IsQuickSignInBusy;

    /// <summary>
    /// Строка состояния под тумблером.
    /// </summary>
    /// <remarks>
    /// Порядок старшинства: идущий диалог, затем недоступность платформы, затем итог
    /// последнего действия. Диалог важнее всего — он объясняет, почему тумблер замер;
    /// недоступность важнее итога, потому что «включено» на снятом отпечатке было бы ложью.
    /// </remarks>
    public string? QuickSignInStatus
    {
        get
        {
            if (IsQuickSignInBusy)
            {
                return QuickSignInText.Checking;
            }

            if (_quickSignInAvailability is { } availability
                && availability != SessionKeyAvailability.Available)
            {
                return QuickSignInText.Unavailable(availability);
            }

            return QuickSignInResult;
        }
    }

    /// <summary>
    /// Есть что показать в строке состояния.
    /// </summary>
    public bool HasQuickSignInStatus => !string.IsNullOrEmpty(QuickSignInStatus);

    /// <summary>
    /// Показывать индикатор первой загрузки.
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
    /// Подпись статуса: «Адрес подтверждён.» / «Адрес не подтверждён.».
    /// </summary>
    public string IsEmailVerifiedText => IsEmailVerified
        ? Loc.T("Адрес подтверждён.")
        : Loc.T("Адрес не подтверждён.");

    /// <summary>
    /// Объяснение под заголовком карточки подтверждения.
    /// </summary>
    public string VerificationDescription => IsEmailVerified
        ? Loc.T("Адрес подтверждён: на него можно получать письма о записях.")
        : Loc.T("Адрес пока не подтверждён. Подтвердите его по ссылке из письма — пароль и вход это не ограничивает.");

    /// <summary>
    /// Показывать кнопку повторной отправки: только для неподтверждённого и загруженного профиля.
    /// </summary>
    /// <remarks>
    /// Пока профиль грузится, кнопки нет: статус может оказаться «подтверждён», а лишний
    /// запрос тратит лимит и сбивает человека с толку.
    /// </remarks>
    public bool ShowResendButton =>
        _profile is not null
        && !IsEmailVerified
        && !IsProfileLoading;

    /// <summary>
    /// Можно ли отправить письмо ещё раз.
    /// </summary>
    public bool CanResend => ShowResendButton && !IsCooldownActive && !IsSendingVerification;

    /// <summary>
    /// Надпись на кнопке отправки письма.
    /// </summary>
    public string ResendButtonText => IsSendingVerification
        ? Loc.T("Отправляем письмо…")
        : IsCooldownActive
            ? Loc.T("Повторить через {0} с", CooldownRemaining.ToString(CultureInfo.InvariantCulture))
            : Loc.T("Отправить письмо ещё раз");

    /// <summary>
    /// Идёт кулдаун отправки письма.
    /// </summary>
    public bool IsCooldownActive => CooldownRemaining > 0;

    /// <summary>
    /// Есть ошибка поля «Текущий пароль».
    /// </summary>
    public bool HasCurrentPasswordError => !string.IsNullOrEmpty(CurrentPasswordError);

    /// <summary>
    /// Есть ошибка поля «Новый пароль».
    /// </summary>
    public bool HasNewPasswordError => !string.IsNullOrEmpty(NewPasswordError);

    /// <summary>
    /// Есть ошибка поля «Повторите пароль».
    /// </summary>
    public bool HasConfirmPasswordError => !string.IsNullOrEmpty(ConfirmPasswordError);

    /// <summary>
    /// Есть общая ошибка формы пароля.
    /// </summary>
    public bool HasPasswordFormError => !string.IsNullOrEmpty(PasswordFormError);

    /// <summary>
    /// Есть сообщение об успешной смене пароля.
    /// </summary>
    public bool HasPasswordAnnouncement => !string.IsNullOrEmpty(PasswordAnnouncement);

    /// <summary>
    /// Есть подтверждение отправки письма.
    /// </summary>
    public bool HasVerificationNotice => !string.IsNullOrEmpty(VerificationNotice);

    /// <summary>
    /// Есть ошибка отправки письма.
    /// </summary>
    public bool HasVerificationError => !string.IsNullOrEmpty(VerificationError);

    /// <summary>
    /// Можно ли нажать «Сменить пароль».
    /// </summary>
    public bool CanChangePassword => !IsChangingPassword;

    /// <summary>
    /// Показывать кнопку, раскрывающую форму: сама форма уже открыта.
    /// </summary>
    public bool ShowOpenPasswordButton => !IsPasswordFormOpen;

    /// <summary>
    /// Надпись на кнопке смены пароля.
    /// </summary>
    public string ChangePasswordButtonText => IsChangingPassword
        ? Loc.T("Сохраняем…")
        : Loc.T("Сменить пароль");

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

            await PrepareQuickSignInAsync(cancellationToken);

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
    /// Сбрасывает экран после завершения сессии.
    /// </summary>
    public void ApplySignedOutState()
    {
        // Выход — это и есть «повторять больше нечего»: цикл мог ждать паузу, пока сессию
        // гасили, и без остановки сходил бы в сеть без токена.
        StopAutoRetryLoop();

        _profile = null;
        IsAuthenticated = false;

        Email = null;
        IsEmailVerified = false;

        CurrentPassword = string.Empty;
        NewPassword = string.Empty;
        ConfirmPassword = string.Empty;
        CurrentPasswordError = null;
        NewPasswordError = null;
        ConfirmPasswordError = null;
        PasswordFormError = null;
        PasswordAnnouncement = null;
        IsPasswordFormOpen = false;

        CooldownRemaining = 0;
        VerificationNotice = null;
        VerificationError = null;
        IsSendingVerification = false;
        ProfileError = null;

        _quickSignInAvailability = null;
        IsQuickSignInBusy = false;
        SyncQuickSignInSwitch(false);
        QuickSignInResult = null;

        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(ShowContent));
        RaiseQuickSignInStateChanged();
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
    /// Завершается, когда цикл автоповтора останавливается: тесты ждут его вместо пауз.
    /// </summary>
    internal Task AutoRetryCompletion => _autoRetry.Completion;

    /// <summary>
    /// Цикл автоповтора: тестам нужен счётчик попыток, приложению — нет.
    /// </summary>
    internal AutoRetryLoop AutoRetry => _autoRetry;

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
    /// Раскрывает форму смены пароля с чистыми полями.
    /// </summary>
    [RelayCommand]
    private void OpenPasswordForm()
    {
        ClearPasswordFields();

        PasswordFormError = null;
        PasswordAnnouncement = null;
        IsPasswordFormOpen = true;
    }

    /// <summary>
    /// Закрывает форму смены пароля без запроса.
    /// </summary>
    [RelayCommand]
    private void CancelPasswordChange()
    {
        ClearPasswordFields();
        PasswordFormError = null;
        IsPasswordFormOpen = false;
    }

    /// <summary>
    /// Меняет пароль и, если сервер принял, сразу входит с новым паролем.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Локальные проверки выполняются при нажатии: все три поля заполнены, новый пароль
    /// 12..128 символов, отличается от текущего, подтверждение совпадает.
    /// </para>
    /// <para>
    /// Повторный вход обязателен: <c>204</c> отозвал refresh-токены и ротировал
    /// <c>SecurityStamp</c>, поэтому старая пара мертва. Возвращаемое значение говорит
    /// странице, что делать дальше; при <see cref="PasswordChangeOutcome.NeedsSignIn"/> она
    /// показывает сообщение и просит ViewModel завершить сессию.
    /// </para>
    /// </remarks>
    /// <returns>Итог смены пароля.</returns>
    public async Task<PasswordChangeOutcome> ChangePasswordAsync()
    {
        if (IsChangingPassword || _profile is null)
        {
            return PasswordChangeOutcome.Failed;
        }

        CurrentPasswordError = null;
        NewPasswordError = null;
        ConfirmPasswordError = null;
        PasswordFormError = null;
        PasswordAnnouncement = null;

        if (CurrentPassword.Length == 0)
        {
            CurrentPasswordError = CurrentPasswordRequiredText;
        }

        if (NewPassword.Length == 0)
        {
            NewPasswordError = NewPasswordRequiredText;
        }
        else if (NewPassword.Length < MinPasswordLength)
        {
            NewPasswordError = PasswordTooShortText;
        }
        else if (NewPassword.Length > MaxPasswordLength)
        {
            NewPasswordError = PasswordTooLongText;
        }
        else if (NewPassword == CurrentPassword)
        {
            NewPasswordError = PasswordSameAsCurrentText;
        }

        if (ConfirmPassword != NewPassword)
        {
            ConfirmPasswordError = PasswordMismatchText;
        }

        if (HasCurrentPasswordError || HasNewPasswordError || HasConfirmPasswordError)
        {
            return PasswordChangeOutcome.Failed;
        }

        IsChangingPassword = true;

        var passwordChanged = false;

        try
        {
            await _accountApi.ChangePasswordAsync(CurrentPassword, NewPassword);

            passwordChanged = true;
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            await EndSessionAsync();

            return PasswordChangeOutcome.Failed;
        }
        catch (BarberSearchApiException exception)
        {
            ApplyPasswordFailure(exception);

            return PasswordChangeOutcome.Failed;
        }
        catch (HttpRequestException)
        {
            PasswordFormError = NetworkText;

            return PasswordChangeOutcome.Failed;
        }
        catch (OperationCanceledException)
        {
            // Таймаут транспорта приходит отменой: для человека это отсутствие связи.
            PasswordFormError = NetworkText;

            return PasswordChangeOutcome.Failed;
        }
        finally
        {
            // Пока пароль не изменён, повторное нажатие игнорируется. После успеха флаг
            // держится до конца повторного входа: вторая смена пароля начаться не должна.
            IsChangingPassword = passwordChanged;
        }

        try
        {
            var outcome = await SignInWithNewPasswordAsync();

            if (outcome == PasswordChangeOutcome.Changed)
            {
                ClearPasswordFields();
                IsPasswordFormOpen = false;
                PasswordAnnouncement = PasswordChangedText;
            }

            return outcome;
        }
        finally
        {
            IsChangingPassword = false;
        }
    }

    /// <summary>
    /// Завершает сессию по просьбе страницы: пара уже мертва, вход нужен заново.
    /// </summary>
    /// <remarks>
    /// Вызывается после <see cref="PasswordChangeOutcome.NeedsSignIn"/>, когда страница
    /// показала сообщение. Отмена не передаётся: выход должен состояться в любом случае.
    /// </remarks>
    public async Task SignOutAsync()
    {
        ApplySignedOutState();

        await _session.ClearAsync(CancellationToken.None);
    }

    /// <summary>
    /// Включает или выключает быстрый вход по биометрии.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Включение берёт email и имя из уже загруженного профиля: сети до разблокировки нет,
    /// а карточка «Профиля» показывает подсказку из настроек, поэтому второго запроса быть
    /// не должно. Выключение возвращает пару в обычное хранилище: отказ от подтверждения
    /// отменяет и выключение, иначе человек остался бы без сессии.
    /// </para>
    /// <para>
    /// Пока идёт диалог, повторное нажатие ничего не запускает, а тумблер остаётся
    /// неактивным. Неудача возвращает тумблер в прежнее положение без повторного запуска
    /// действия: свойство выставляется полем, а не сеттером.
    /// </para>
    /// </remarks>
    /// <param name="enabled">Новое положение тумблера.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task SetQuickSignInEnabledAsync(
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        // Недоступная платформа и идущий диалог — не повод запускать действие: тумблер
        // возвращается в положение из привязки, чтобы нажатие не «залипло».
        if (IsQuickSignInBusy || !CanToggleQuickSignIn || _profile is null)
        {
            SyncQuickSignInSwitch(QuickSignInEnabled);

            return;
        }

        if (enabled == QuickSignInEnabled)
        {
            return;
        }

        var previous = QuickSignInEnabled;

        IsQuickSignInBusy = true;

        var succeeded = false;

        try
        {
            succeeded = enabled
                ? await _quickSignIn.EnableAsync(
                    _profile.Email,
                    AccountText.DisplayName(_profile),
                    cancellationToken)
                : await _quickSignIn.DisableAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Таймаут платформенного диалога — для человека та же неудача.
            succeeded = false;
        }
        catch (Exception)
        {
            // Инвариант «сбой ключа не роняет экран»: Keystore/Keychain может отказать,
            // а страница обязана остаться и объяснить, что быстрый вход не включился.
            succeeded = false;
        }
        finally
        {
            IsQuickSignInBusy = false;
        }

        if (succeeded)
        {
            // Успех перечитывает привязку, а не верит флагу: HasSealedSession — настоящий
            // ответ на вопрос «пара запечатана и её можно открыть».
            SyncQuickSignInSwitch(_quickSignIn.HasSealedSession);
            QuickSignInResult = enabled ? QuickSignInText.Enabled : QuickSignInText.Disabled;

            return;
        }

        SyncQuickSignInSwitch(previous);

        if (enabled)
        {
            QuickSignInResult = QuickSignInText.EnableFailed;
        }

        // Отказ при выключении — не ошибка (§7): доводы остаются, строка не меняется.
    }

    /// <summary>
    /// Отправляет письмо подтверждения на текущий адрес.
    /// </summary>
    /// <remarks>
    /// <c>204</c> — письмо поставлено в отправку; <c>429</c> и код кулдауна включают тот же
    /// локальный отсчёт, потому что оба значат «письмо уже ушло»
    /// </remarks>
    [RelayCommand]
    private async Task ResendVerificationAsync()
    {
        if (!CanResend || _profile is null)
        {
            return;
        }

        VerificationError = null;
        VerificationNotice = null;
        IsSendingVerification = true;

        try
        {
            await _accountApi.RequestEmailVerificationAsync();

            VerificationNotice = Loc.T("Письмо отправлено на {0}.", Email);
            StartCooldown();
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            await EndSessionAsync();
        }
        catch (BarberSearchApiException exception)
        {
            ApplyVerificationFailure(exception);
        }
        catch (HttpRequestException)
        {
            VerificationError = NetworkText;
        }
        catch (OperationCanceledException)
        {
            VerificationError = NetworkText;
        }
        finally
        {
            IsSendingVerification = false;
        }
    }

    /// <summary>
    /// Перечитывает настройки быстрого входа и готовность платформы при появлении экрана.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="QuickSignInService.RefreshAsync"/> обязателен до чтения
    /// <see cref="QuickSignInService.HasSealedSession"/>: он вычищает мусорные состояния
    /// «включено без блоба» и «блоб без включённого флага», иначе тумблер показал бы
    /// привязку, которой нет.
    /// </para>
    /// <para>
    /// Проверка готовности идёт без системного диалога. Сбой ключа не роняет экран:
    /// карточка просто не показывается, и человек входит по паролю.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task PrepareQuickSignInAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _quickSignIn.RefreshAsync(cancellationToken);

            _quickSignInAvailability = await _quickSignIn.GetAvailabilityAsync(cancellationToken);

            SyncQuickSignInSwitch(_quickSignIn.HasSealedSession);

            QuickSignInResult = _quickSignIn.HasSealedSession
                ? QuickSignInText.Enabled
                : QuickSignInText.Disabled;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Сбой платформенного ключа — это «недоступен», а не падение экрана. Карточку не
            // показываем: без железа настройки нет, и обещать её нельзя.
            _quickSignInAvailability = SessionKeyAvailability.NoHardware;
        }
        finally
        {
            RaiseQuickSignInStateChanged();
        }
    }

    /// <summary>
    /// Ставит тумблер, не запуская действие повторно.
    /// </summary>
    /// <remarks>
    /// Сеттер <see cref="QuickSignInEnabled"/> здесь намеренно не используется: неудачное
    /// включение должно вернуть тумблер в прежнее положение, а не начать новую попытку.
    /// Уведомление поднимается даже когда значение не изменилось: привязка односторонняя,
    /// и без него тумблер, сдвинутый человеком, остался бы в положении, которое ViewModel
    /// не приняла.
    /// </remarks>
    /// <param name="enabled">Положение тумблера.</param>
    private void SyncQuickSignInSwitch(bool enabled)
    {
        _quickSignInEnabled = enabled;
        OnPropertyChanged(nameof(QuickSignInEnabled));
    }

    /// <summary>
    /// Поднимает уведомления обо всём, что зависит от готовности и итога действия.
    /// </summary>
    private void RaiseQuickSignInStateChanged()
    {
        OnPropertyChanged(nameof(ShowQuickSignInCard));
        OnPropertyChanged(nameof(CanToggleQuickSignIn));
        OnPropertyChanged(nameof(QuickSignInStatus));
        OnPropertyChanged(nameof(HasQuickSignInStatus));
    }

    /// <summary>
    /// Читает профиль и раскладывает его по экрану.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Тихое обновление не показывает индикатор и не стирает данные при ошибке. Первая
    /// загрузка без данных показывает состояние ошибки с «Повторить».
    /// </para>
    /// <para>
    /// Причина ошибки не стирается в начале чтения, а индикатор первой загрузки не
    /// переключается: тихая попытка цикла не имеет права гасить блок с причиной и
    /// «Повторить», иначе на каждой паузе экран мигал бы пустым местом. Кулдаун отправки
    /// письма — правило записи: чтение профиля его не трогает.
    /// </para>
    /// </remarks>
    /// <param name="silent">Не показывать индикатор первой загрузки: данные уже на экране.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadProfileAsync(bool silent, CancellationToken cancellationToken)
    {
        if (!silent)
        {
            IsProfileLoading = true;
        }

        var kind = ApiFailureKind.None;

        try
        {
            var profile = await _accountApi.GetMyProfileAsync(cancellationToken);

            ProfileError = null;
            _profileFailureKind = ApiFailureKind.None;
            _profile = profile;

            Email = profile.Email;
            IsEmailVerified = profile.IsEmailVerified;

            OnPropertyChanged(nameof(ShowContent));
            OnPropertyChanged(nameof(ShowLoading));
            OnPropertyChanged(nameof(ShowError));
            OnPropertyChanged(nameof(ShowQuickSignInCard));
            OnPropertyChanged(nameof(CanToggleQuickSignIn));
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            kind = ApiFailureKind.Terminal;

            await EndSessionAsync();
        }
        catch (BarberSearchApiException exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);
            ProfileError = exception.StatusCode == HttpStatusCode.TooManyRequests
                ? TooManyRequestsText
                : LoadFailedText;
        }
        catch (HttpRequestException exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);
            ProfileError = NetworkText;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Таймаут транспорта приходит отменой: для человека это отсутствие связи.
            kind = ApiFailureKind.Transport;
            ProfileError = NetworkText;
        }
        catch (InvalidOperationException)
        {
            // Пустой ответ сервера: для экрана это та же недоступность профиля.
            kind = ApiFailureKind.Terminal;
            ProfileError = LoadFailedText;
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
        TryStartAutoRetry();

        return kind;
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
    /// Входит с новым паролем и заменяет пару.
    /// </summary>
    /// <remarks>
    /// Ошибка здесь не означает, что пароль не сменился: он сменился, но новой пары нет,
    /// и продолжать работу нельзя. Страница объяснит это человеку и завершит сессию.
    /// </remarks>
    private async Task<PasswordChangeOutcome> SignInWithNewPasswordAsync()
    {
        if (string.IsNullOrWhiteSpace(Email))
        {
            return PasswordChangeOutcome.NeedsSignIn;
        }

        try
        {
            TokenResponse tokens = await _authApi.LoginAsync(Email, NewPassword);

            await _session.ApplyAsync(tokens, CancellationToken.None);

            return PasswordChangeOutcome.Changed;
        }
        catch (BarberSearchApiException)
        {
            return PasswordChangeOutcome.NeedsSignIn;
        }
        catch (HttpRequestException)
        {
            return PasswordChangeOutcome.NeedsSignIn;
        }
        catch (OperationCanceledException)
        {
            return PasswordChangeOutcome.NeedsSignIn;
        }
        catch (InvalidOperationException)
        {
            // Пара без refresh-токена: продолжать с половиной пары нельзя.
            return PasswordChangeOutcome.NeedsSignIn;
        }
    }

    /// <summary>
    /// Раскладывает отказ смены пароля по полям и текстам.
    /// </summary>
    /// <remarks>
    /// Порядок повторяет веб: публичные коды, потом статус. Код <c>equalsName</c> в вебе
    /// не переведён — текст добавлен здесь, чтобы серверный отказ не превращался в общий.
    /// </remarks>
    private void ApplyPasswordFailure(BarberSearchApiException exception)
    {
        if (HasCode(exception, InvalidCurrentPasswordCode))
        {
            CurrentPasswordError = InvalidCurrentPasswordText;
        }
        else if (HasCode(exception, PasswordRequiredCode))
        {
            NewPasswordError = NewPasswordRequiredText;
        }
        else if (HasCode(exception, PasswordTooShortCode))
        {
            NewPasswordError = PasswordTooShortText;
        }
        else if (HasCode(exception, PasswordTooLongCode))
        {
            NewPasswordError = PasswordTooLongText;
        }
        else if (HasCode(exception, PasswordCommonCode))
        {
            NewPasswordError = PasswordCommonText;
        }
        else if (HasCode(exception, PasswordEqualsEmailCode))
        {
            NewPasswordError = PasswordEqualsEmailText;
        }
        else if (HasCode(exception, PasswordEqualsNameCode))
        {
            NewPasswordError = PasswordEqualsNameText;
        }
        else
        {
            PasswordFormError = exception.StatusCode == HttpStatusCode.TooManyRequests
                ? TooManyRequestsText
                : ChangePasswordFailedText;
        }
    }

    /// <summary>
    /// Раскладывает отказ отправки письма по статусам и кодам.
    /// </summary>
    /// <remarks>
    /// <c>429</c> проверяется раньше кодов: лимитер и код кулдауна значат одно и то же.
    /// Сбой отправки — <c>5xx</c> или <c>sendFailed</c>: токен уже сохранён, повторить
    /// можно после кулдауна.
    /// </remarks>
    private void ApplyVerificationFailure(BarberSearchApiException exception)
    {
        if (exception.StatusCode == HttpStatusCode.TooManyRequests)
        {
            VerificationError = EmailCooldownText;
            StartCooldown();

            return;
        }

        if (HasCode(exception, VerificationCooldownCode))
        {
            VerificationError = EmailCooldownText;
            StartCooldown();
        }
        else if (HasCode(exception, VerificationUnavailableCode))
        {
            VerificationError = EmailUnavailableText;
        }
        else if (HasCode(exception, VerificationInvalidCode))
        {
            VerificationError = EmailInvalidLinkText;
        }
        else
        {
            // sendFailed и 5xx: сервер принял запрос, но письмо не ушло. Для человека это
            // одна ситуация — «попробуйте позже», лишний запрос ничего не изменит.
            VerificationError = EmailSendFailedText;
        }
    }

    /// <summary>
    /// Включает кулдаун на полную длину.
    /// </summary>
    private void StartCooldown() => CooldownRemaining = ResendCooldownSeconds;

    /// <summary>
    /// Гасит сессию: пара мертва, страница вернёт на вкладку «Профиль».
    /// </summary>
    private async Task EndSessionAsync()
    {
        ApplySignedOutState();

        await _session.ClearAsync(CancellationToken.None);
    }

    /// <summary>
    /// Очищает поля формы пароля.
    /// </summary>
    private void ClearPasswordFields()
    {
        CurrentPassword = string.Empty;
        NewPassword = string.Empty;
        ConfirmPassword = string.Empty;
        CurrentPasswordError = null;
        NewPasswordError = null;
        ConfirmPasswordError = null;
    }

    /// <summary>
    /// Проверяет наличие публичного кода ошибки.
    /// </summary>
    private static bool HasCode(BarberSearchApiException exception, string code) =>
        exception.ErrorCodes.Contains(code, StringComparer.Ordinal);

    /// <summary>
    /// Правка поля снимает ошибку под ним и общую ошибку формы.
    /// </summary>
    partial void OnCurrentPasswordChanged(string value)
    {
        _ = value;
        CurrentPasswordError = null;
        PasswordFormError = null;
    }

    /// <summary>
    /// Правка поля снимает ошибку под ним и общую ошибку формы.
    /// </summary>
    partial void OnNewPasswordChanged(string value)
    {
        _ = value;
        NewPasswordError = null;
        PasswordFormError = null;
    }

    /// <summary>
    /// Правка поля снимает ошибку под ним и общую ошибку формы.
    /// </summary>
    partial void OnConfirmPasswordChanged(string value)
    {
        _ = value;
        ConfirmPasswordError = null;
        PasswordFormError = null;
    }
}

/// <summary>
/// Итог смены пароля: страница решает по нему, показывать успех или просить войти заново.
/// </summary>
public enum PasswordChangeOutcome
{
    /// <summary>
    /// Пароль изменён, пара заменена — сессия жива.
    /// </summary>
    Changed,

    /// <summary>
    /// Пароль изменён, но повторный вход не удался: нужна форма входа.
    /// </summary>
    NeedsSignIn,

    /// <summary>
    /// Пароль не изменён: причина уже разложена по полям или строке формы.
    /// </summary>
    Failed,
}
