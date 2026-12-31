using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using BarberSearch.Contracts.Auth.Register;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Auth;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Legal;
using BarberSearch.Mobile.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Экран «Регистрация»: форма самостоятельного создания аккаунта клиента.
/// </summary>
/// <remarks>
/// <para>
/// Повторяет форму веба (<c>frontend/src/components/register-form.tsx</c>): порядок полей,
/// клиентские проверки, тексты и автовход после <c>201</c>. Регистрация не выдаёт пару,
/// поэтому после успешного создания сразу выполняется обычный вход тем же паролем — человек
/// не должен вводить его дважды.
/// </para>
/// <para>
/// Состояний два и они не пересекаются: форма и карточка «Аккаунт создан». Вторая нужна,
/// когда аккаунт создан, а автовход не удался: повторная отправка получила бы <c>409</c>,
/// поэтому форма заменяется объяснением и кнопкой «Войти».
/// </para>
/// <para>
/// Пароль не срезается: пробелы внутри и по краям для сервера значимы. Email и имена
/// срезаются только для проверки и отправки. Английский <c>detail</c> не показывается
/// никогда — ветвление идёт по статусу и публичным кодам, как в <see cref="ProfileViewModel"/>.
/// </para>
/// </remarks>
public sealed partial class RegisterViewModel : ObservableObject
{
    /// <summary>
    /// Минимальная длина пароля — та же, что проверяет сервер.
    /// </summary>
    public const int MinPasswordLength = 12;

    /// <summary>
    /// Максимальная длина пароля — та же, что проверяет сервер.
    /// </summary>
    public const int MaxPasswordLength = 128;

    /// <summary>
    /// Верхняя граница адреса — из серверного валидатора (3..254).
    /// </summary>
    private const int MaxEmailLength = 254;

    // Сообщения клиентских проверок и серверных кодов совпадают дословно: человек не должен
    // видеть два разных текста об одном и том же правиле.
    private static string FirstNameRequiredText => Loc.T("Введите имя.");
    private static string LastNameRequiredText => Loc.T("Введите фамилию.");
    private static string FirstNameTooLongText => Loc.T(
        "Имя — не длиннее {0} символов.",
        Constants.MAX_USER_FIRST_NAME_LENGTH);
    private static string LastNameTooLongText => Loc.T(
        "Фамилия — не длиннее {0} символов.",
        Constants.MAX_USER_LAST_NAME_LENGTH);
    private static string EmailRequiredText => Loc.T("Введите email.");
    private static string EmailInvalidText => Loc.T("Проверьте email: нужен адрес вида name@example.com.");
    private static string PasswordRequiredText => Loc.T("Введите пароль.");
    private static string PasswordTooShortText => Loc.T(
        "Пароль должен быть не короче {0} символов.",
        MinPasswordLength);
    private static string PasswordTooLongText => Loc.T(
        "Пароль должен быть не длиннее {0} символов.",
        MaxPasswordLength);
    private static string PasswordCommonText => Loc.T("Этот пароль слишком распространён. Выберите другой.");
    private static string PasswordEqualsEmailText => Loc.T("Пароль не должен совпадать с email.");
    private static string PasswordEqualsNameText => Loc.T("Пароль не должен совпадать с именем или фамилией.");
    private static string PasswordRepeatText => Loc.T("Пароли не совпадают.");
    private static string ConsentRequiredText => Loc.T("Отметьте согласие на обработку персональных данных.");
    private static string ConsentVersionText => Loc.T(
        "Политика обработки персональных данных обновилась. Обновите приложение и подтвердите согласие снова.");
    private static string EmailTakenText => Loc.T("Аккаунт с таким email уже есть. Войдите или укажите другой адрес.");
    private static string RateLimitText => Loc.T("Слишком много попыток регистрации. Подождите минуту и повторите.");
    private static string FallbackText => Loc.T("Не удалось создать аккаунт. Попробуйте ещё раз.");
    private static string NetworkText => Loc.T("Нет связи с сервером. Проверьте подключение и повторите попытку.");
    private static string TelegramUsernameInvalidText => Loc.T(
        "Имя пользователя Telegram — от 5 до 32 латинских букв, цифр и подчёркивания.");
    private static string MaxUsernameInvalidText => Loc.T(
        "Имя пользователя Max — от 5 до 32 латинских букв, цифр и подчёркивания.");

    /// <summary>
    /// Коды, которые сервер отдаёт на регистрацию; в Contracts объявлены не все.
    /// </summary>
    private const string EmailTakenCode = "user.create.emailTaken";
    private const string EmailCode = "user.email";
    private const string FirstNameCode = "user.firstName";
    private const string FirstNameTooLongCode = "user.firstName.tooLong";
    private const string LastNameCode = "user.lastName";
    private const string LastNameTooLongCode = "user.lastName.tooLong";
    private const string PasswordRequiredCode = "auth.password.required";
    private const string PasswordTooShortCode = "auth.password.tooShort";
    private const string PasswordTooLongCode = "auth.password.tooLong";
    private const string PasswordCommonCode = "auth.password.common";
    private const string PasswordEqualsEmailCode = "auth.password.equalsEmail";
    private const string PasswordEqualsNameCode = "auth.password.equalsName";
    private const string TelegramUsernameCode = "user.telegramUsername";
    private const string MaxUsernameCode = "user.maxUsername";

    private readonly IAuthApi _authApi;
    private readonly TokenSession _session;
    private readonly LegalOptions _legal;
    private readonly string _privacyPolicyLinkText;

    /// <summary>
    /// Аккаунт уже создан этим экраном: вторую регистрацию отправлять нельзя.
    /// </summary>
    private bool _isRegistered;

    /// <summary>
    /// Создаёт форму регистрации.
    /// </summary>
    /// <param name="authApi">Создание аккаунта и автовход.</param>
    /// <param name="session">Сессия, в которую ложится пара после автовхода.</param>
    /// <param name="legal">Адрес публичного сайта с Политикой.</param>
    public RegisterViewModel(IAuthApi authApi, TokenSession session, LegalOptions legal)
    {
        ArgumentNullException.ThrowIfNull(authApi);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(legal);

        _authApi = authApi;
        _session = session;
        _legal = legal;

        var date = PrivacyPolicy.EditionDate.ToString("d MMMM yyyy", Loc.Culture);

        if (Loc.Locale == Locale.Ru)
        {
            date = string.Concat(date, " г.");
        }

        _privacyPolicyLinkText = Loc.T(
            "Политика обработки персональных данных (редакция от {0}).",
            date);
    }

    /// <summary>
    /// Аккаунт создан и пара сохранена: страница закрывает форму.
    /// </summary>
    public event EventHandler? Registered;

    /// <summary>
    /// Нажата «Войти» на карточке «Аккаунт создан»: страница возвращает форму входа.
    /// </summary>
    public event EventHandler? SignInRequested;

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
    /// Email из формы.
    /// </summary>
    [ObservableProperty]
    private string _email = string.Empty;

    /// <summary>
    /// Имя пользователя Telegram из формы; необязательно, пустое уходит как <c>null</c>.
    /// </summary>
    [ObservableProperty]
    private string _telegramUsername = string.Empty;

    /// <summary>
    /// Имя пользователя MAX из формы; необязательно, пустое уходит как <c>null</c>.
    /// </summary>
    [ObservableProperty]
    private string _maxUsername = string.Empty;

    /// <summary>
    /// Пароль из формы; стирается после создания аккаунта.
    /// </summary>
    [ObservableProperty]
    private string _password = string.Empty;

    /// <summary>
    /// Повтор пароля из формы.
    /// </summary>
    [ObservableProperty]
    private string _passwordRepeat = string.Empty;

    /// <summary>
    /// Отметка согласия на обработку персональных данных.
    /// </summary>
    [ObservableProperty]
    private bool _isConsentGiven;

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
    /// Ошибка поля «Email».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEmailError))]
    private string? _emailError;

    /// <summary>
    /// Ошибка поля «Telegram».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTelegramUsernameError))]
    private string? _telegramUsernameError;

    /// <summary>
    /// Ошибка поля «Max».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMaxUsernameError))]
    private string? _maxUsernameError;

    /// <summary>
    /// Ошибка поля «Пароль».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPasswordError))]
    private string? _passwordError;

    /// <summary>
    /// Ошибка поля «Повтор пароля».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPasswordRepeatError))]
    private string? _passwordRepeatError;

    /// <summary>
    /// Ошибка отметки согласия.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConsentError))]
    private string? _consentError;

    /// <summary>
    /// Общая ошибка формы; <c>null</c>, когда всё разложено по полям.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFormError))]
    private string? _formError;

    /// <summary>
    /// Идёт отправка: кнопка называется «Создаём аккаунт…» и заблокирована.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFormEnabled))]
    [NotifyPropertyChangedFor(nameof(RegisterButtonText))]
    private bool _isSubmitting;

    /// <summary>
    /// Аккаунт создан, но автовход не удался: показана карточка успеха вместо формы.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowForm))]
    [NotifyPropertyChangedFor(nameof(ShowCreatedCard))]
    private bool _isAccountCreated;

    /// <summary>
    /// Видна ли форма регистрации.
    /// </summary>
    public bool ShowForm => !IsAccountCreated;

    /// <summary>
    /// Видна ли карточка «Аккаунт создан».
    /// </summary>
    public bool ShowCreatedCard => IsAccountCreated;

    /// <summary>
    /// Можно ли править поля и нажимать «Зарегистрироваться».
    /// </summary>
    public bool IsFormEnabled => !IsSubmitting;

    /// <summary>
    /// Максимальная длина имени — предел домена (<c>User.FirstName</c>).
    /// </summary>
    public int MaxFirstNameLength { get; } = Constants.MAX_USER_FIRST_NAME_LENGTH;

    /// <summary>
    /// Максимальная длина фамилии — предел домена (<c>User.LastName</c>).
    /// </summary>
    public int MaxLastNameLength { get; } = Constants.MAX_USER_LAST_NAME_LENGTH;

    /// <summary>
    /// Надпись на кнопке регистрации: во время запроса — «Создаём аккаунт…».
    /// </summary>
    public string RegisterButtonText => IsSubmitting
        ? Loc.T("Создаём аккаунт…")
        : Loc.T("Зарегистрироваться");

    /// <summary>
    /// Есть ошибка поля «Имя».
    /// </summary>
    public bool HasFirstNameError => !string.IsNullOrEmpty(FirstNameError);

    /// <summary>
    /// Есть ошибка поля «Фамилия».
    /// </summary>
    public bool HasLastNameError => !string.IsNullOrEmpty(LastNameError);

    /// <summary>
    /// Есть ошибка поля «Email».
    /// </summary>
    public bool HasEmailError => !string.IsNullOrEmpty(EmailError);

    /// <summary>
    /// Есть ошибка поля «Telegram».
    /// </summary>
    public bool HasTelegramUsernameError => !string.IsNullOrEmpty(TelegramUsernameError);

    /// <summary>
    /// Есть ошибка поля «Max».
    /// </summary>
    public bool HasMaxUsernameError => !string.IsNullOrEmpty(MaxUsernameError);

    /// <summary>
    /// Есть ошибка поля «Пароль».
    /// </summary>
    public bool HasPasswordError => !string.IsNullOrEmpty(PasswordError);

    /// <summary>
    /// Есть ошибка поля «Повтор пароля».
    /// </summary>
    public bool HasPasswordRepeatError => !string.IsNullOrEmpty(PasswordRepeatError);

    /// <summary>
    /// Есть ошибка отметки согласия.
    /// </summary>
    public bool HasConsentError => !string.IsNullOrEmpty(ConsentError);

    /// <summary>
    /// Есть общая ошибка формы.
    /// </summary>
    public bool HasFormError => !string.IsNullOrEmpty(FormError);

    /// <summary>
    /// Подпись ссылки на Политику с датой редакции.
    /// </summary>
    /// <remarks>
    /// Формат — длинная дата выбранной культуры: русская версия добавляет «г.», как
    /// <c>Intl.DateTimeFormat</c> веба, английская обходится без него. Редакция — константа
    /// сборки; смена языка пересобирает экран, и подпись пересчитывается.
    /// </remarks>
    public string PrivacyPolicyLinkText => _privacyPolicyLinkText;

    /// <summary>
    /// Адрес страницы Политики: страница открывает его в браузере.
    /// </summary>
    public Uri PrivacyPolicyUrl => _legal.PrivacyPolicyUrl;

    /// <summary>
    /// Проверяет поля, создаёт аккаунт и входит тем же паролем.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Повторное нажатие и нажатие после <c>201</c> игнорируются: второй запрос получил бы
    /// <c>409</c>, а аккаунт уже создан.
    /// </para>
    /// <para>
    /// Таймаут транспорта приходит отменой без отмены жизненного цикла — для человека это
    /// отсутствие связи, а не отказ.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RegisterAsync(CancellationToken cancellationToken)
    {
        if (IsSubmitting || _isRegistered)
        {
            return;
        }

        FormError = null;

        if (!Validate())
        {
            return;
        }

        var email = Email.Trim();
        var password = Password;

        var request = new RegisterRequest(
            email,
            password,
            FirstName.Trim(),
            LastName.Trim(),
            PrivacyPolicy.Version,
            TelegramUsernameInput.ToCreateValue(TelegramUsername),
            MaxUsernameInput.ToCreateValue(MaxUsername));

        IsSubmitting = true;

        var isCreated = false;

        try
        {
            await _authApi.RegisterAsync(request, cancellationToken);

            isCreated = true;
            _isRegistered = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран закрыли — не ошибка.
        }
        catch (OperationCanceledException)
        {
            FormError = NetworkText;
        }
        catch (BarberSearchApiException exception)
        {
            ApplyFailure(exception);
        }
        catch (HttpRequestException)
        {
            FormError = NetworkText;
        }
        catch (InvalidOperationException)
        {
            // Пустой ответ: сервер нарушил контракт, но экран падать не должен.
            FormError = FallbackText;
        }
        finally
        {
            if (!isCreated)
            {
                IsSubmitting = false;
            }
        }

        if (!isCreated)
        {
            return;
        }

        ClearSecrets();

        try
        {
            var tokens = await _authApi.LoginAsync(email, password, cancellationToken);

            await _session.ApplyAsync(tokens, cancellationToken);

            Registered?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Пара не получена, но аккаунт есть: повторять регистрацию нельзя.
            IsAccountCreated = true;
        }
        catch (OperationCanceledException)
        {
            IsAccountCreated = true;
        }
        catch (BarberSearchApiException)
        {
            IsAccountCreated = true;
        }
        catch (HttpRequestException)
        {
            IsAccountCreated = true;
        }
        catch (InvalidOperationException)
        {
            // Пара без refresh: войти можно только заново.
            IsAccountCreated = true;
        }
        finally
        {
            IsSubmitting = false;
        }
    }

    /// <summary>
    /// Просит страницу вернуться к форме входа.
    /// </summary>
    [RelayCommand]
    private void SignIn() => SignInRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Проверяет поля формы и раскладывает ошибки по полям.
    /// </summary>
    /// <returns><c>true</c>, если запрос можно отправлять.</returns>
    private bool Validate()
    {
        var firstName = FirstName.Trim();
        var lastName = LastName.Trim();
        var email = Email.Trim();

        // Длина считается по той же строке, что уходит на сервер: пробелы по краям
        // срезаются, поэтому имя из 100 символов с пробелами остаётся валидным.
        FirstNameError = string.IsNullOrEmpty(firstName)
            ? FirstNameRequiredText
            : firstName.Length > MaxFirstNameLength
                ? FirstNameTooLongText
                : null;
        LastNameError = string.IsNullOrEmpty(lastName)
            ? LastNameRequiredText
            : lastName.Length > MaxLastNameLength
                ? LastNameTooLongText
                : null;
        EmailError = string.IsNullOrEmpty(email)
            ? EmailRequiredText
            : email.Length > MaxEmailLength || !EmailPattern().IsMatch(email)
                ? EmailInvalidText
                : null;
        PasswordError = DescribePassword(Password, email);
        PasswordRepeatError = PasswordRepeat == Password ? null : PasswordRepeatText;
        TelegramUsernameError = TelegramUsernameInput.IsValid(TelegramUsername)
            ? null
            : TelegramUsernameInvalidText;
        MaxUsernameError = MaxUsernameInput.IsValid(MaxUsername)
            ? null
            : MaxUsernameInvalidText;
        ConsentError = IsConsentGiven ? null : ConsentRequiredText;

        return !HasFirstNameError
            && !HasLastNameError
            && !HasEmailError
            && !HasPasswordError
            && !HasPasswordRepeatError
            && !HasTelegramUsernameError
            && !HasMaxUsernameError
            && !HasConsentError;
    }

    /// <summary>
    /// Проверяет пароль по правилам сервера, доступным без словаря частых паролей.
    /// </summary>
    /// <remarks>
    /// Порядок проверок повторяет веб: пустой, короткий, длинный, совпадает с email (или его
    /// local-part), совпадает с именем или фамилией. Словарь частых паролей на клиенте не
    /// воспроизводится — <c>auth.password.common</c> приходит только от сервера.
    /// </remarks>
    private string? DescribePassword(string password, string email)
    {
        if (password.Length == 0)
        {
            return PasswordRequiredText;
        }

        if (password.Length < MinPasswordLength)
        {
            return PasswordTooShortText;
        }

        if (password.Length > MaxPasswordLength)
        {
            return PasswordTooLongText;
        }

        if (string.Equals(password, email, StringComparison.Ordinal)
            || string.Equals(password, EmailLocalPart(email), StringComparison.Ordinal))
        {
            return PasswordEqualsEmailText;
        }

        if (string.Equals(password, FirstName.Trim(), StringComparison.Ordinal)
            || string.Equals(password, LastName.Trim(), StringComparison.Ordinal))
        {
            return PasswordEqualsNameText;
        }

        return null;
    }

    /// <summary>
    /// Раскладывает отказ сервера по полям и общей строке формы.
    /// </summary>
    /// <remarks>
    /// <c>429</c> и занятый адрес проверяются раньше кодов: лимитер и уникальность — это
    /// одна ошибка формы, показывать её под полем бессмысленно. Устаревшая редакция Политики
    /// авторитетна: приложение просит обновиться, а не повторять отправку.
    /// </remarks>
    private void ApplyFailure(BarberSearchApiException exception)
    {
        if (exception.StatusCode == HttpStatusCode.TooManyRequests)
        {
            FormError = RateLimitText;

            return;
        }

        if (HasCode(exception, EmailTakenCode))
        {
            FormError = EmailTakenText;

            return;
        }

        var hasFieldError = false;
        var hasUnknownCode = false;
        var isPolicyOutdated = false;

        foreach (var code in exception.ErrorCodes)
        {
            switch (code)
            {
                case PasswordRequiredCode:
                    PasswordError = PasswordRequiredText;
                    hasFieldError = true;
                    break;
                case PasswordTooShortCode:
                    PasswordError = PasswordTooShortText;
                    hasFieldError = true;
                    break;
                case PasswordTooLongCode:
                    PasswordError = PasswordTooLongText;
                    hasFieldError = true;
                    break;
                case PasswordCommonCode:
                    PasswordError = PasswordCommonText;
                    hasFieldError = true;
                    break;
                case PasswordEqualsEmailCode:
                    PasswordError = PasswordEqualsEmailText;
                    hasFieldError = true;
                    break;
                case PasswordEqualsNameCode:
                    PasswordError = PasswordEqualsNameText;
                    hasFieldError = true;
                    break;
                case EmailCode:
                    EmailError = EmailInvalidText;
                    hasFieldError = true;
                    break;
                case FirstNameCode:
                    FirstNameError = FirstNameRequiredText;
                    hasFieldError = true;
                    break;
                case FirstNameTooLongCode:
                    FirstNameError = FirstNameTooLongText;
                    hasFieldError = true;
                    break;
                case LastNameCode:
                    LastNameError = LastNameRequiredText;
                    hasFieldError = true;
                    break;
                case LastNameTooLongCode:
                    LastNameError = LastNameTooLongText;
                    hasFieldError = true;
                    break;
                case TelegramUsernameCode:
                    TelegramUsernameError = TelegramUsernameInvalidText;
                    hasFieldError = true;
                    break;
                case MaxUsernameCode:
                    MaxUsernameError = MaxUsernameInvalidText;
                    hasFieldError = true;
                    break;
                case ApiErrorCodes.Auth.RegisterConsentRequired:
                    ConsentError = ConsentRequiredText;
                    hasFieldError = true;
                    break;
                case ApiErrorCodes.Auth.RegisterConsentVersion:
                    isPolicyOutdated = true;
                    break;
                default:
                    hasUnknownCode = true;
                    break;
            }
        }

        FormError = isPolicyOutdated
            ? ConsentVersionText
            : hasUnknownCode || !hasFieldError
                ? FallbackText
                : null;
    }

    /// <summary>
    /// Стирает пароли из памяти после <c>201</c>.
    /// </summary>
    /// <remarks>
    /// Автовход использует локальную копию пароля до конца метода; в свойствах ему делать
    /// нечего — после выхода он не должен всплыть повторно.
    /// </remarks>
    private void ClearSecrets()
    {
        Password = string.Empty;
        PasswordRepeat = string.Empty;
    }

    /// <summary>
    /// Local-part адреса: сервер не разрешает пароль, совпадающий с ним.
    /// </summary>
    private static string EmailLocalPart(string email)
    {
        var at = email.LastIndexOf('@');

        return at > 0 ? email[..at] : email;
    }

    /// <summary>
    /// Проверяет наличие публичного кода ошибки.
    /// </summary>
    private static bool HasCode(BarberSearchApiException exception, string code) =>
        exception.ErrorCodes.Contains(code, StringComparer.Ordinal);

    /// <summary>
    /// Адрес вида <c>name@example.com</c>: та же проверка, что в вебе.
    /// </summary>
    [GeneratedRegex(@"^[^\s@]+@[^\s@]+\.[^\s@]+$")]
    private static partial Regex EmailPattern();

    /// <summary>
    /// Правка поля снимает ошибку под ним и общую ошибку формы.
    /// </summary>
    partial void OnFirstNameChanged(string value)
    {
        _ = value;
        FirstNameError = null;
        FormError = null;
    }

    /// <summary>
    /// Правка поля снимает ошибку под ним и общую ошибку формы.
    /// </summary>
    partial void OnLastNameChanged(string value)
    {
        _ = value;
        LastNameError = null;
        FormError = null;
    }

    /// <summary>
    /// Правка поля снимает ошибку под ним и общую ошибку формы.
    /// </summary>
    partial void OnEmailChanged(string value)
    {
        _ = value;
        EmailError = null;
        FormError = null;
    }

    /// <summary>
    /// Правка поля снимает ошибку под ним и общую ошибку формы.
    /// </summary>
    partial void OnTelegramUsernameChanged(string value)
    {
        _ = value;
        TelegramUsernameError = null;
        FormError = null;
    }

    /// <summary>
    /// Правка поля снимает ошибку под ним и общую ошибку формы.
    /// </summary>
    partial void OnMaxUsernameChanged(string value)
    {
        _ = value;
        MaxUsernameError = null;
        FormError = null;
    }

    /// <summary>
    /// Правка поля снимает ошибку под ним и общую ошибку формы.
    /// </summary>
    partial void OnPasswordChanged(string value)
    {
        _ = value;
        PasswordError = null;
        FormError = null;
    }

    /// <summary>
    /// Правка поля снимает ошибку под ним и общую ошибку формы.
    /// </summary>
    partial void OnPasswordRepeatChanged(string value)
    {
        _ = value;
        PasswordRepeatError = null;
        FormError = null;
    }

    /// <summary>
    /// Отметка согласия снимает ошибку под ней.
    /// </summary>
    partial void OnIsConsentGivenChanged(bool value)
    {
        _ = value;

        if (value)
        {
            ConsentError = null;
        }
    }
}
