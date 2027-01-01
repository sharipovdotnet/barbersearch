using System.Net;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Common.ValueObjects;
using BarberSearch.Domain.FavoriteBarbers;
using BarberSearch.Domain.Users.ValueObjects;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Domain.Users;

/// <summary>
/// Пользователь — агрегатный корень. Владеет списком избранных барберов.
/// Профиль барбера — отдельный агрегат, здесь только его идентификатор.
/// </summary>
public class User : AggregateRoot
{
    /// <summary>
    /// Предохранитель счётчика неудач: больше этого значения он не растёт, поэтому показатель
    /// степени в <see cref="LockoutDelay"/> остаётся маленьким и <see cref="int"/> не переполняется.
    /// </summary>
    private const int FAILED_LOGIN_ATTEMPTS_CAP = Constants.MAX_FAILED_LOGIN_ATTEMPTS + 10;

    /// <summary>
    /// Показатель степени, после которого задержка заведомо упирается в
    /// <see cref="Constants.LOGIN_LOCKOUT_MAX_MINUTES"/>: 2^6 = 64 минуты при базе в 1 минуту.
    /// </summary>
    private const int MAX_LOCKOUT_EXPONENT = 6;

    /// <summary>
    /// Текст ошибки «имя пользователя пусто».
    /// </summary>
    private const string FIRST_NAME_REQUIRED = "First name cannot be empty.";

    /// <summary>
    /// Текст ошибки «фамилия пользователя пуста».
    /// </summary>
    private const string LAST_NAME_REQUIRED = "Last name cannot be empty.";

    /// <summary>
    /// Текст ошибки «хеш пароля пуст».
    /// </summary>
    private const string PASSWORD_HASH_REQUIRED = "Password hash cannot be empty.";

    /// <summary>
    /// Публичный код ошибки «имя длиннее <see cref="Constants.MAX_USER_FIRST_NAME_LENGTH"/>
    /// символов»; <c>400</c>.
    /// </summary>
    private const string FIRST_NAME_TOO_LONG_CODE = "user.firstName.tooLong";

    /// <summary>
    /// Публичный код ошибки «фамилия длиннее <see cref="Constants.MAX_USER_LAST_NAME_LENGTH"/>
    /// символов»; <c>400</c>.
    /// </summary>
    private const string LAST_NAME_TOO_LONG_CODE = "user.lastName.tooLong";

    /// <summary>
    /// Публичный код ошибки нарушения правила «ровно одно имя Telegram или MAX»; <c>400</c>.
    /// </summary>
    private const string USERNAME_REQUIRED_CODE = "user.updateProfile.usernameRequired";

    private const string AVATAR_MODERATION_NO_AVATAR_CODE = "user.avatarModeration.noAvatar";
    private const string AVATAR_MODERATION_INVALID_STATUS_CODE = "user.avatarModeration.invalidStatus";
    private const string AVATAR_MODERATION_REASON_REQUIRED_CODE = "user.avatarModeration.reasonRequired";
    private const string AVATAR_MODERATION_REASON_TOO_LONG_CODE = "user.avatarModeration.reasonTooLong";

    /// <summary>
    /// Длина SHA-256 в шестнадцатеричной записи для хеша кода подтверждения Telegram.
    /// </summary>
    private const int TELEGRAM_VERIFICATION_CODE_HASH_LENGTH = 64;

    private readonly List<FavoriteBarber> _favoriteBarbers = [];

    /// <summary>
    /// Адрес электронной почты в каноническом виде.
    /// </summary>
    /// <remarks>
    /// Хранится объект-значение <see cref="BarberSearch.Domain.Users.ValueObjects.Email"/>:
    /// нормализация и проверка синтаксиса живут в нём, а не в агрегате. В базе каноническое
    /// значение лежит в колонке <c>users.email</c> типа <c>citext</c>, поэтому уникальный
    /// индекс и вход сравнивают адрес без учёта регистра.
    /// </remarks>
    public Email Email { get; private set; } = null!;
    public string PasswordHash { get; private set; } = null!;

    public string FirstName { get; private set; } = null!;
    public string LastName { get; private set; } = null!;

    /// <summary>
    /// Телефон пользователя в каноническом виде <c>+7XXXXXXXXXX</c>; <c>null</c> — номер не задан.
    /// </summary>
    /// <remarks>
    /// Хранится объект-значение <see cref="BarberSearch.Domain.Common.ValueObjects.PhoneNumber"/>:
    /// в базе и в памяти лежит только канонический вид, поэтому сравнение номеров и поиск
    /// по ним не зависят от того, как номер ввели. Привычные записи (<c>8 (999) 123-45-67</c>,
    /// <c>+7 999 123-45-67</c>, <c>9991234567</c>) нормализует сам объект-значение.
    /// </remarks>
    public PhoneNumber? PhoneNumber { get; private set; }

    /// <summary>
    /// Имя пользователя Telegram в каноническом виде; <c>null</c> — имя не задано.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Хранится объект-значение
    /// <see cref="BarberSearch.Domain.Common.ValueObjects.TelegramUsername"/>: в базе и в памяти
    /// лежит только канонический вид без ведущего <c>@</c> и в нижнем регистре. Имя
    /// необязательно: аккаунт может не иметь Telegram.
    /// </para>
    /// <para>
    /// Имя — адрес доставки, а не доказательство владения: само по себе оно ничего не разрешает.
    /// Подтверждение владения — отдельный шаг (<see cref="IssueTelegramVerificationCode"/> и
    /// <see cref="VerifyTelegramUsername"/>): одноразовый код приходит только владельцу имени,
    /// а в агрегате лежит лишь его SHA-256, поэтому утечка строки не даёт готового кода.
    /// </para>
    /// </remarks>
    public TelegramUsername? TelegramUsername { get; private set; }

    /// <summary>
    /// Подтверждено ли владение текущим именем Telegram.
    /// </summary>
    /// <remarks>
    /// Сбрасывается при смене канонического имени (в том числе при очистке) и при выдаче нового
    /// кода. Повторная запись того же имени флаг сохраняет. Открытый код и его хеш здесь не
    /// хранятся, поэтому утечка таблицы не даёт его подобрать или использовать.
    /// </remarks>
    public bool IsTelegramUsernameVerified { get; private set; }

    /// <summary>
    /// SHA-256 от ожидающего проверки кода в нижнем регистре; <c>null</c> — кода нет.
    /// </summary>
    /// <remarks>
    /// Открытый код в домен и в базу не попадает: клиент получает его один раз, а сервер
    /// сверяет только хеш. Поле не отдаётся публичным API. Очищается при успешном подтверждении
    /// и при смене имени; неверный отправитель или истёкший срок ожидающий код не снимают.
    /// </remarks>
    public string? TelegramVerificationCodeHash { get; private set; }

    /// <summary>
    /// Срок действия ожидающего кода подтверждения; <c>null</c> — кода нет.
    /// </summary>
    /// <remarks>
    /// Сравнивается строго: в момент срока код уже недействителен. Время приходит параметром
    /// из Application — домен не читает часы.
    /// </remarks>
    public DateTimeOffset? TelegramVerificationExpiresAt { get; private set; }

    /// <summary>
    /// Имя пользователя MAX в каноническом виде; <c>null</c> — имя не задано.
    /// </summary>
    /// <remarks>
    /// Хранится объект-значение
    /// <see cref="BarberSearch.Domain.Common.ValueObjects.MaxUsername"/>: в базе и в памяти
    /// лежит только канонический вид без ведущего <c>@</c> и в нижнем регистре. Имя
    /// необязательно: аккаунт может не иметь MAX.
    /// </remarks>
    public MaxUsername? MaxUsername { get; private set; }

    public string? AvatarUrl { get; private set; }

    /// <summary>
    /// Скрыт ли аватар администратором.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Флаг живёт на пользователе, а не на отдельной строке файла: у аккаунта один аватар
    /// и отдельной таблицы для него нет. Скрытие — это маска на чтении, а не удаление:
    /// <see cref="AvatarUrl"/> и файл остаются на месте, поэтому «Вернуть фото» отдаёт
    /// тот же кадр, а публичные чтения получают <c>null</c>.
    /// </para>
    /// <para>
    /// Маска не заменяет <see cref="AvatarModerationStatus"/>: публичный кадр требует и
    /// <see cref="PhotoModerationStatus.Approved"/>, и отсутствия блокировки. Реальная смена
    /// <see cref="AvatarUrl"/> снимает флаг, потому что это новый файл, — но новый кадр
    /// теперь ждёт проверки. Повторная запись того же URL флаг сохраняет: иначе сохранение
    /// имени в кабинете разблокировало бы скрытое фото.
    /// </para>
    /// </remarks>
    public bool IsAvatarBlocked { get; private set; }

    /// <summary>
    /// Допуск аватара к публикации: решение администратора о самом кадре.
    /// </summary>
    /// <remarks>
    /// Значение по умолчанию — <see cref="PhotoModerationStatus.Approved"/>: у аккаунта
    /// без аватара проверять нечего, а существующие кадры миграция не перепроверяет.
    /// Реальная загрузка ставит <see cref="PhotoModerationStatus.Pending"/>. Публичный
    /// кадр — это <see cref="PhotoModerationStatus.Approved"/> и
    /// <see cref="IsAvatarBlocked"/> = <c>false</c>.
    /// </remarks>
    public PhotoModerationStatus AvatarModerationStatus { get; private set; }
        = PhotoModerationStatus.Approved;

    /// <summary>
    /// Техническая метка поступления кадра в очередь проверки; <c>null</c> — аватара нет.
    /// </summary>
    /// <remarks>
    /// Пишется системными часами, как <see cref="Entity.CreatedAt"/>: значение не участвует
    /// в бизнес-инвариантах, а решение администратора приходит параметром. По этой метке
    /// очередь строится в порядке FIFO.
    /// </remarks>
    public DateTimeOffset? AvatarSubmittedAt { get; private set; }

    /// <summary>
    /// Когда администратор принял решение по аватару; <c>null</c> — кадр ещё ждёт проверки.
    /// </summary>
    public DateTimeOffset? AvatarReviewedAt { get; private set; }

    /// <summary>
    /// Кто принял решение по аватару; <c>null</c> — кадр ещё ждёт проверки.
    /// </summary>
    public Guid? AvatarReviewedByUserId { get; private set; }

    /// <summary>
    /// Причина отказа из <see cref="RejectAvatar"/>; <c>null</c> — кадр не отклонён.
    /// </summary>
    public string? AvatarRejectionReason { get; private set; }

    /// <summary>
    /// Подтверждён ли email. Неподтверждённый адрес блокирует доступ после
    /// <see cref="EmailVerificationDeadline"/>: проверка входит в security-stamp на каждом
    /// запросе и в обработчики входа, refresh-токена и быстрого входа.
    /// </summary>
    public bool IsEmailVerified { get; private set; }

    /// <summary>
    /// Момент, начиная с которого неподтверждённый email закрывает доступ к аккаунту;
    /// <c>null</c> — срок не задан (адрес уже подтверждён либо аккаунт создан до появления срока).
    /// </summary>
    /// <remarks>
    /// Срок задаётся при создании пользователя как «сейчас + 3 дня»
    /// (<c>EmailVerificationLifetime.GRACE_PERIOD</c>). Фонового воркера нет: блокировка
    /// вычисляется из этого значения при каждом входе и проверке сессии, а подтверждение
    /// адреса обнуляет срок и сразу возвращает доступ. У подтверждённого аккаунта значение
    /// всегда <c>null</c>.
    /// </remarks>
    public DateTimeOffset? EmailVerificationDeadline { get; private set; }

    public bool IsPhoneVerified { get; private set; }

    public UserRole Role { get; private set; }

    public bool IsActive { get; private set; }

    /// <summary>
    /// Отпечаток состояния учётных данных. Попадает в claims access-токена и cookie,
    /// поэтому смена пароля, роли или деактивация делают уже выданные токены недействительными.
    /// </summary>
    public string SecurityStamp { get; private set; } = null!;

    public DateTimeOffset? LastLoginAt { get; private set; }

    /// <summary>
    /// Сколько неудачных попыток входа подряд зафиксировано у аккаунта.
    /// </summary>
    public int FailedLoginAttempts { get; private set; }

    /// <summary>
    /// Момент последней неудачной попытки. По нему решается, начинать счёт заново
    /// (пауза больше <see cref="Constants.LOGIN_FAILURE_RESET_MINUTES"/> минут) или продолжать.
    /// </summary>
    public DateTimeOffset? LastFailedLoginAt { get; private set; }

    /// <summary>
    /// Конец текущей блокировки входа. <c>null</c> — блокировки нет; прошедшее значение
    /// блокировкой уже не является (<see cref="IsLockedOut"/>).
    /// </summary>
    public DateTimeOffset? LockoutEnd { get; private set; }

    /// <summary>
    /// Идентификатор профиля барбера, если пользователь в роли барбера.
    /// Навигации на <c>BarberProfile</c> нет — это граница другого агрегата.
    /// </summary>
    public Guid? BarberProfileId { get; private set; }

    /// <summary>
    /// Редакция Политики, на которую дано согласие при регистрации; <c>null</c> — записи нет.
    /// </summary>
    /// <remarks>
    /// Записи нет у аккаунтов, созданных до этапа #42 и администратором: согласие нельзя
    /// доказать задним числом, поэтому backfill не делается, а UI честно говорит «Записи нет».
    /// </remarks>
    public string? ConsentPolicyVersion { get; private set; }

    /// <summary>
    /// Момент согласия в UTC; <c>null</c> — записи нет.
    /// </summary>
    public DateTimeOffset? ConsentedAt { get; private set; }

    /// <summary>
    /// IP-адрес, с которого дано согласие; <c>null</c> — записи нет либо адрес неизвестен.
    /// </summary>
    /// <remarks>
    /// Это персональные данные: поле не входит в API-ответы, в allowlist аудита и в логи.
    /// </remarks>
    public IPAddress? ConsentIp { get; private set; }

    public IReadOnlyCollection<FavoriteBarber> FavoriteBarbers
        => _favoriteBarbers.AsReadOnly();

    private User()
    {
    }

    public static Result<User, Failure> Create(
        string email,
        string passwordHash,
        string firstName,
        string lastName,
        UserRole role = UserRole.Customer,
        UserConsent? consent = null,
        DateTimeOffset? emailVerificationDeadline = null,
        string? telegramUsername = null,
        string? maxUsername = null)
    {
        var errors = DomainErrors.Collect();

        Validate(
            email,
            passwordHash,
            firstName,
            lastName,
            role,
            telegramUsername,
            maxUsername,
            errors,
            out var parsedEmail,
            out var parsedTelegramUsername,
            out var parsedMaxUsername);

        if (errors.Count != 0)
        {
            return new Failure(errors);
        }

        return new User
        {
            Email = parsedEmail!,
            TelegramUsername = parsedTelegramUsername,
            MaxUsername = parsedMaxUsername,
            PasswordHash = passwordHash,
            FirstName = firstName,
            LastName = lastName,
            Role = role,
            IsActive = true,
            SecurityStamp = NewSecurityStamp(),
            ConsentPolicyVersion = consent?.PolicyVersion,
            ConsentedAt = consent?.ConsentedAt,
            ConsentIp = consent?.IpAddress,
            EmailVerificationDeadline = emailVerificationDeadline
        };
    }

    /// <summary>
    /// Приводит адрес к каноническому виду: срезает пробелы по краям и переводит в нижний регистр.
    /// </summary>
    /// <remarks>
    /// Канонический вид — часть контракта хранения: по нему строится уникальный индекс,
    /// и в нём адрес сравнивается при входе. Без нормализации <c>User@x</c> и <c>user@x</c>
    /// становились двумя пользователями, а аккаунт с пробелом по краям нельзя было открыть
    /// для входа (R-03). Правило живёт в объекте-значении
    /// <see cref="BarberSearch.Domain.Users.ValueObjects.Email"/>; метод оставлен точкой входа
    /// для Application, которой нужен канонический адрес до создания агрегата.
    /// </remarks>
    public static string NormalizeEmail(string? email)
        => Email.Normalize(email);

    /// <summary>
    /// Обновляет имя, фамилию, телефон, аватар, имя Telegram и имя MAX пользователя одной операцией.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Телефон нормализуется в объект-значение
    /// <see cref="BarberSearch.Domain.Common.ValueObjects.PhoneNumber"/>: в агрегате всегда
    /// лежит канонический вид <c>+7XXXXXXXXXX</c>. <c>null</c> и пустая строка снимают номер,
    /// а недопустимое значение возвращает <c>400 user.updateProfile.phoneNumber</c> и не
    /// меняет ни одного поля.
    /// </para>
    /// <para>
    /// Смена канонического значения снимает <see cref="IsPhoneVerified"/>: новый номер ещё
    /// не подтверждён. Повторная запись того же номера в другой записи флаг сохраняет.
    /// </para>
    /// <para>
    /// <paramref name="telegramUsername"/> = <c>null</c> означает «не менять»: старый клиент
    /// не знает о поле и не должен его очищать. Пустая и пробельная строка явно снимают имя,
    /// непустая — нормализуется и заменяет текущее; недопустимое значение даёт
    /// <c>400 user.updateProfile.telegramUsername</c>. Флаг подтверждения и ожидающий код
    /// сбрасываются только при смене канонического имени, повторная запись того же значения
    /// их сохраняет.
    /// </para>
    /// <para>
    /// <paramref name="maxUsername"/> = <c>null</c> означает «не менять»: старый клиент
    /// не знает о поле и не должен его очищать. Пустая и пробельная строка явно снимают имя,
    /// непустая — нормализуется и заменяет текущее; недопустимое значение даёт
    /// <c>400 user.updateProfile.maxUsername</c>.
    /// </para>
    /// <para>
    /// Итоговый профиль обязан иметь ровно одно имя мессенджера: если после слияния
    /// отсутствуют оба имени или заданы и <see cref="TelegramUsername"/>, и
    /// <see cref="MaxUsername"/>, операция
    /// возвращает <c>400 user.updateProfile.usernameRequired</c>. Ошибка относится ко всему
    /// профилю и не указывает одно поле.
    /// </para>
    /// <para>
    /// Ошибки собираются по всем полям сразу; изменения применяются только когда ошибок нет.
    /// </para>
    /// </remarks>
    /// <param name="firstName">Новое имя.</param>
    /// <param name="lastName">Новая фамилия.</param>
    /// <param name="phoneNumber">
    /// Номер в любой поддерживаемой записи либо <c>null</c>/пустая строка, чтобы снять его.
    /// </param>
    /// <param name="avatarUrl">Новый URL аватара либо <c>null</c>/пустая строка.</param>
    /// <param name="telegramUsername">
    /// Имя Telegram: <c>null</c> — не менять, пустая строка — снять, иначе новое имя.
    /// </param>
    /// <param name="maxUsername">
    /// Имя MAX: <c>null</c> — не менять, пустая строка — снять, иначе новое имя.
    /// </param>
    public UnitResult<Failure> UpdateProfile(
        string firstName,
        string lastName,
        string? phoneNumber,
        string? avatarUrl,
        string? telegramUsername = null,
        string? maxUsername = null)
    {
        var errors = DomainErrors.Collect();

        if (string.IsNullOrWhiteSpace(firstName))
        {
            errors.Add(Error.Validation(
                "user.updateProfile.firstName",
                FIRST_NAME_REQUIRED,
                nameof(firstName)));
        }

        if (string.IsNullOrWhiteSpace(lastName))
        {
            errors.Add(Error.Validation(
                "user.updateProfile.lastName",
                LAST_NAME_REQUIRED,
                nameof(lastName)));
        }

        ValidateNameLengths(firstName, lastName, errors);

        var phoneNumberError = PhoneNumber.Validate(
            phoneNumber,
            "user.updateProfile.phoneNumber",
            nameof(phoneNumber),
            out var parsedPhoneNumber);
        if (phoneNumberError is not null)
        {
            errors.Add(phoneNumberError);
        }

        var avatarUrlError = ValidateAvatarUrl(
            avatarUrl,
            "user.updateProfile.avatarUrl",
            out var normalizedAvatarUrl);
        if (avatarUrlError is not null)
        {
            errors.Add(avatarUrlError);
        }

        var telegramUsernameProvided = telegramUsername is not null;
        TelegramUsername? parsedTelegramUsername = null;
        Error? telegramUsernameError = null;

        if (telegramUsernameProvided)
        {
            telegramUsernameError = TelegramUsername.Validate(
                telegramUsername,
                "user.updateProfile.telegramUsername",
                nameof(telegramUsername),
                out parsedTelegramUsername);
            if (telegramUsernameError is not null)
            {
                errors.Add(telegramUsernameError);
            }
        }

        var maxUsernameProvided = maxUsername is not null;
        MaxUsername? parsedMaxUsername = null;
        Error? maxUsernameError = null;

        if (maxUsernameProvided)
        {
            maxUsernameError = MaxUsername.Validate(
                maxUsername,
                "user.updateProfile.maxUsername",
                nameof(maxUsername),
                out parsedMaxUsername);
            if (maxUsernameError is not null)
            {
                errors.Add(maxUsernameError);
            }
        }

        // Требование «ровно одно имя» проверяется по итоговому состоянию после слияния. Если формат
        // присланного имени неверен, итоговое значение не определено — ошибку формата
        // уже дал разбор выше.
        if (telegramUsernameError is null && maxUsernameError is null)
        {
            var finalTelegramUsername = telegramUsernameProvided
                ? parsedTelegramUsername
                : TelegramUsername;
            var finalMaxUsername = maxUsernameProvided ? parsedMaxUsername : MaxUsername;
            var usernameRuleError = MessengerUsernames.ExactlyOneError(
                USERNAME_REQUIRED_CODE,
                finalTelegramUsername,
                finalMaxUsername);
            if (usernameRuleError is not null)
            {
                errors.Add(usernameRuleError);
            }
        }

        if (errors.Count != 0)
        {
            return new Failure(errors);
        }

        FirstName = firstName;
        LastName = lastName;

        // Смена номера — это новый неподтверждённый телефон: старый флаг проверки
        // к нему не относится. Повторная запись того же канонического значения
        // (кабинет присылает текущий телефон обратно) флаг сохраняет.
        if (PhoneNumber != parsedPhoneNumber)
        {
            PhoneNumber = parsedPhoneNumber;
            IsPhoneVerified = false;
        }

        // Смена канонического имени — это новое неподтверждённое имя: старый флаг и ожидающий
        // код к нему не относятся. Повторная запись того же имени (кабинет присылает текущее
        // значение обратно) сохраняет и флаг, и ожидающий код.
        if (telegramUsernameProvided && TelegramUsername != parsedTelegramUsername)
        {
            TelegramUsername = parsedTelegramUsername;
            IsTelegramUsernameVerified = false;
            TelegramVerificationCodeHash = null;
            TelegramVerificationExpiresAt = null;
        }

        // null — «не менять»: старый клиент не знает о поле и не должен его очищать.
        // Пустая и пробельная строка явно снимают имя.
        if (maxUsernameProvided)
        {
            MaxUsername = parsedMaxUsername;
        }

        // Та же логика смены аватара, что у SetAvatar: сохранение имени с текущим URL
        // не трогает ни статус проверки, ни блокировку, а новый кадр уходит в Pending.
        ApplyAvatarChange(normalizedAvatarUrl);

        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Устанавливает или снимает аватар пользователя.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Принимаются три вида значения: <c>null</c> или пустая строка — аватар снимается;
    /// <b>собственный</b> media-URL (разобранный <see cref="UserAvatarMediaUrl.TryParse"/> с
    /// идентификатором этого пользователя) — сохраняется как есть; абсолютный <c>http(s)</c>
    /// URL — легаси-путь администратора, который исторически умеет внешнюю ссылку, — проходит
    /// через <see cref="UrlValidator"/>. Любое другое значение отклоняется
    /// <c>400 user.setAvatar.avatarUrl</c> с <see cref="Error.InvalidField"/> = <c>avatarUrl</c>:
    /// относительный путь чужого файла не должен попасть в <c>img src</c>.
    /// </para>
    /// <para>
    /// Байты изображения домен не проверяет — это делает <c>ImageFileInspector</c> в
    /// Application до сохранения файла. <see cref="Entity.UpdatedAt"/> меняется только при
    /// реальном изменении значения: повторная запись того же URL не создаёт правку.
    /// </para>
    /// <para>
    /// Реальная смена значения переводит кадр в <see cref="PhotoModerationStatus.Pending"/>
    /// и снимает <see cref="IsAvatarBlocked"/>: это новый файл, который ещё не публиковался.
    /// Публично новый кадр появится только после <see cref="ApproveAvatar"/>. <c>null</c>
    /// означает удаление: аватара нет, скрывать и проверять нечего. Повторная запись того же
    /// URL (ранний возврат ниже) не трогает ни статус, ни флаг.
    /// </para>
    /// </remarks>
    /// <param name="avatarUrl">Новый URL аватара либо <c>null</c>/пустая строка.</param>
    public UnitResult<Failure> SetAvatar(string? avatarUrl)
    {
        var avatarUrlError = ValidateAvatarUrl(
            avatarUrl,
            "user.setAvatar.avatarUrl",
            out var normalizedAvatarUrl);
        if (avatarUrlError is not null)
        {
            return new Failure(avatarUrlError);
        }

        // Повторная запись того же значения — не изменение: UpdatedAt не трогаем,
        // статус проверки и административную блокировку не меняем.
        if (!ApplyAvatarChange(normalizedAvatarUrl))
        {
            return DomainErrors.Ok();
        }

        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Скрывает аватар администратором: публичные чтения отдают <c>null</c>, а раздача файла
    /// отвечает <c>404</c> всем, кроме администратора.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Скрывать нечего, если аватар не загружен, — это конфликт
    /// <c>user.blockAvatar.noAvatar</c>, а не успех: действие администратора ни на что
    /// не влияет. Повторная блокировка идемпотентна и не меняет
    /// <see cref="Entity.UpdatedAt"/>: иначе аудит писал бы строку без изменения флага.
    /// </para>
    /// <para>
    /// Ни <see cref="IsActive"/>, ни <see cref="Role"/>, ни <see cref="SecurityStamp"/>
    /// не меняются: это модерация контента, а не блокировка доступа.
    /// </para>
    /// </remarks>
    public UnitResult<Failure> BlockAvatar()
    {
        if (AvatarUrl is null)
        {
            return new Failure(Error.Conflict(
                "user.blockAvatar.noAvatar",
                "The user has no avatar to block."));
        }

        if (IsAvatarBlocked)
        {
            return DomainErrors.Ok();
        }

        IsAvatarBlocked = true;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Возвращает скрытый аватар: флаг снимается, а URL и файл не менялись и остаются прежними.
    /// </summary>
    /// <remarks>
    /// Идемпотентен: повторный вызов — успех без <see cref="Entity.UpdatedAt"/> и без строки
    /// аудита. Наличие URL не проверяется: скрывать без аватара нельзя
    /// (<see cref="BlockAvatar"/>), а удаление аватара снимает флаг само, поэтому
    /// заблокированный аккаунт без URL невозможен.
    /// </remarks>
    public UnitResult<Failure> UnblockAvatar()
    {
        if (!IsAvatarBlocked)
        {
            return DomainErrors.Ok();
        }

        IsAvatarBlocked = false;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Одобряет аватар: кадр допускается к публикации, если он не заблокирован.
    /// </summary>
    /// <remarks>
    /// Проверки идут в порядке контракта: сначала «аватара нет» —
    /// <c>409 user.avatarModeration.noAvatar</c> (проверять нечего), затем «уже не
    /// <see cref="PhotoModerationStatus.Pending"/>» — <c>409 user.avatarModeration.invalidStatus</c>.
    /// Повторное решение — ошибка, а не успех. Причина отклонения очищается.
    /// </remarks>
    /// <param name="adminId">Администратор, принявший решение.</param>
    /// <param name="now">Момент решения в UTC.</param>
    public UnitResult<Failure> ApproveAvatar(Guid adminId, DateTimeOffset now)
    {
        if (AvatarUrl is null)
        {
            return AvatarModerationNoAvatar();
        }

        if (AvatarModerationStatus != PhotoModerationStatus.Pending)
        {
            return AvatarModerationInvalidStatus();
        }

        AvatarModerationStatus = PhotoModerationStatus.Approved;
        AvatarRejectionReason = null;
        AvatarReviewedByUserId = adminId;
        AvatarReviewedAt = now;

        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Отклоняет аватар с обязательной причиной: публично кадр не показывается.
    /// </summary>
    /// <remarks>
    /// Проверки те же, что у <see cref="ApproveAvatar"/>: нет URL —
    /// <c>409 user.avatarModeration.noAvatar</c>, кадр уже не
    /// <see cref="PhotoModerationStatus.Pending"/> — <c>409 user.avatarModeration.invalidStatus</c>.
    /// Причина тримится, обязательна и ограничена
    /// <see cref="Constants.MAX_PHOTO_REJECTION_REASON_LENGTH"/> символами:
    /// <c>400 user.avatarModeration.reasonRequired</c> /
    /// <c>400 user.avatarModeration.reasonTooLong</c> с
    /// <see cref="Error.InvalidField"/> = <c>reason</c>.
    /// </remarks>
    /// <param name="adminId">Администратор, принявший решение.</param>
    /// <param name="reason">Причина отказа.</param>
    /// <param name="now">Момент решения в UTC.</param>
    public UnitResult<Failure> RejectAvatar(Guid adminId, string? reason, DateTimeOffset now)
    {
        if (AvatarUrl is null)
        {
            return AvatarModerationNoAvatar();
        }

        if (AvatarModerationStatus != PhotoModerationStatus.Pending)
        {
            return AvatarModerationInvalidStatus();
        }

        var normalizedReason = reason?.Trim();

        if (string.IsNullOrEmpty(normalizedReason))
        {
            return new Failure(Error.Validation(
                AVATAR_MODERATION_REASON_REQUIRED_CODE,
                "A rejection reason is required.",
                nameof(reason)));
        }

        if (normalizedReason.Length > Constants.MAX_PHOTO_REJECTION_REASON_LENGTH)
        {
            return new Failure(Error.Validation(
                AVATAR_MODERATION_REASON_TOO_LONG_CODE,
                $"""
                 A rejection reason cannot be longer than
                 {Constants.MAX_PHOTO_REJECTION_REASON_LENGTH} characters.
                 """,
                nameof(reason)));
        }

        AvatarModerationStatus = PhotoModerationStatus.Rejected;
        AvatarRejectionReason = normalizedReason;
        AvatarReviewedByUserId = adminId;
        AvatarReviewedAt = now;

        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Применяет реальную смену аватара — общая логика <see cref="SetAvatar"/> и
    /// <see cref="UpdateProfile"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Сравнение с текущим значением — <see cref="StringComparison.Ordinal"/> и до
    /// присваивания: повторная запись того же URL (кабинет отправляет текущий
    /// <c>avatarUrl</c> обратно в <c>PUT users/{id}/profile</c>) не меняет ни статус, ни
    /// блокировку, ни метки времени. Один приватный метод на две операции, чтобы правила
    /// не разошлись.
    /// </para>
    /// <para>
    /// Новый кадр — это премодерация: <see cref="PhotoModerationStatus.Pending"/>,
    /// техническая метка <see cref="AvatarSubmittedAt"/> и очистка прошлого решения.
    /// Административная блокировка снимается: новый файл ещё не публиковался. <c>null</c>
    /// (удаление) — проверять нечего: <see cref="PhotoModerationStatus.Approved"/>
    /// и пустые метки, как у аккаунта без аватара.
    /// </para>
    /// </remarks>
    /// <param name="normalizedAvatarUrl">Нормализованный URL или <c>null</c>.</param>
    /// <returns><c>true</c>, если значение действительно изменилось.</returns>
    private bool ApplyAvatarChange(string? normalizedAvatarUrl)
    {
        if (string.Equals(AvatarUrl, normalizedAvatarUrl, StringComparison.Ordinal))
        {
            return false;
        }

        AvatarUrl = normalizedAvatarUrl;
        IsAvatarBlocked = false;
        AvatarReviewedAt = null;
        AvatarReviewedByUserId = null;
        AvatarRejectionReason = null;

        if (normalizedAvatarUrl is null)
        {
            AvatarModerationStatus = PhotoModerationStatus.Approved;
            AvatarSubmittedAt = null;
        }
        else
        {
            AvatarModerationStatus = PhotoModerationStatus.Pending;

            // Техническая метка поступления в очередь, как Entity.CreatedAt: бизнес-«сейчас»
            // домен не читает, решение администратора приходит параметром.
            AvatarSubmittedAt = DateTimeOffset.UtcNow;
        }

        return true;
    }

    /// <summary>
    /// Проверяет аватар по общим для <see cref="SetAvatar"/> и <see cref="UpdateProfile"/>
    /// правилам и возвращает нормализованное значение.
    /// </summary>
    /// <remarks>
    /// Один приватный метод на две операции: кабинет отправляет текущий <c>avatarUrl</c> обратно
    /// в <c>PUT users/{id}/profile</c>, и сохранение имени не должно падать на собственном
    /// media-URL. Код ошибки передаётся вызывающим: у методов он разный и является частью
    /// HTTP-контракта. Абсолютный URL проверяет <see cref="UrlValidator"/> — его правила
    /// (схема, хост, <c>userinfo</c>, длина) здесь не ослабляются.
    /// </remarks>
    /// <param name="avatarUrl">Проверяемое значение.</param>
    /// <param name="code">Код ошибки для недопустимого значения.</param>
    /// <param name="normalized">
    /// Обрезанное значение при успехе; <c>null</c> для пустого значения и при ошибке.
    /// </param>
    private Error? ValidateAvatarUrl(string? avatarUrl, string code, out string? normalized)
    {
        normalized = null;

        var candidate = avatarUrl?.Trim();

        if (string.IsNullOrEmpty(candidate))
        {
            return null;
        }

        // Свой загруженный файл: root-relative URL, собранный UserAvatarMediaUrl.Build.
        if (UserAvatarMediaUrl.TryParse(candidate, Id, out _, out _))
        {
            normalized = candidate;

            return null;
        }

        // Внешняя ссылка (легаси-путь администратора) — по общим правилам UrlValidator.
        return UrlValidator.Validate(
            candidate,
            code,
            nameof(avatarUrl),
            required: false,
            out normalized);
    }

    /// <summary>
    /// Меняет адрес электронной почты после подтверждения владения новым адресом.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Один доменный шаг: адрес нормализуется и проверяется, затем помечается подтверждённым
    /// (<see cref="IsEmailVerified"/>), срок подтверждения <see cref="EmailVerificationDeadline"/>
    /// очищается, а отпечаток учётных данных ротируется, поэтому все выданные cookie и
    /// access-токены перестают проходить проверку. Отзыв refresh-токенов — задача Application:
    /// у домена нет доступа к чужому агрегату.
    /// </para>
    /// <para>
    /// Синтаксис проверяется до сравнения с текущим адресом: кривой ввод не должен получать
    /// ответ «адрес совпадает». При ошибке адрес, флаг и stamp не меняются.
    /// </para>
    /// </remarks>
    /// <param name="email">Новый адрес; нормализуется и проверяется объектом-значением.</param>
    public UnitResult<Failure> ChangeEmail(string email)
    {
        var emailError = Email.Validate(
            email,
            "user.changeEmail.newEmail",
            "newEmail",
            out var parsedEmail);
        if (emailError is not null)
        {
            return new Failure(emailError);
        }

        if (Email == parsedEmail)
        {
            return new Failure(Error.Validation(
                "user.changeEmail.sameEmail",
                "The new email is the same as the current one.",
                "newEmail"));
        }

        Email = parsedEmail!;
        IsEmailVerified = true;
        EmailVerificationDeadline = null;

        // Ротация stamp — единственный механизм, который гасит уже выданные cookie и
        // access-токены; без неё старая сессия пережила бы смену адреса (AGENT.md §17.10).
        RotateSecurityStamp();

        return DomainErrors.Ok();
    }

    public UnitResult<Failure> MarkEmailAsVerified()
    {
        if (IsEmailVerified)
        {
            return DomainErrors.Ok();
        }

        IsEmailVerified = true;
        EmailVerificationDeadline = null;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Помечает телефон подтверждённым.
    /// </summary>
    /// <remarks>
    /// Требует заданный <see cref="PhoneNumber"/>: подтверждать нечего, если номер не сохранён.
    /// </remarks>
    public UnitResult<Failure> MarkPhoneAsVerified()
    {
        if (PhoneNumber is null)
        {
            return new Failure(Error.Validation(
                "user.markPhoneAsVerified.phoneNumber",
                "A phone number must be set before it can be verified."));
        }

        if (IsPhoneVerified)
        {
            return DomainErrors.Ok();
        }

        IsPhoneVerified = true;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Выдаёт одноразовый код подтверждения владения именем Telegram: сохраняет только его
    /// SHA-256 и срок, открытый код остаётся у клиента.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Код приходит пользователю в Telegram, поэтому владение именем доказывается ответом
    /// отправителя. В агрегате хранятся лишь хеш (SHA-256 в нижнем регистре) и срок действия:
    /// утечка таблицы не даёт готового кода, а домен никогда не видит открытый код.
    /// </para>
    /// <para>
    /// Требуется заданное <see cref="TelegramUsername"/> — подтверждать нечего, если имени нет.
    /// Хеш обязан быть ровно 64 строчными hex-символами, срок — строго позже
    /// <paramref name="now"/>. Все ошибки собираются сразу; при любой из них состояние
    /// не меняется. Успешная выдача снимает <see cref="IsTelegramUsernameVerified"/>: имя
    /// считается подтверждённым только после <see cref="VerifyTelegramUsername"/>.
    /// </para>
    /// </remarks>
    /// <param name="codeHash">SHA-256 от открытого кода; ровно 64 строчных hex-символа.</param>
    /// <param name="expiresAt">Срок действия кода в UTC.</param>
    /// <param name="now">Текущий момент в UTC.</param>
    public UnitResult<Failure> IssueTelegramVerificationCode(
        string codeHash,
        DateTimeOffset expiresAt,
        DateTimeOffset now)
    {
        var errors = DomainErrors.Collect();

        if (TelegramUsername is null)
        {
            errors.Add(Error.Validation(
                "user.telegramVerification.usernameRequired",
                "A Telegram username must be set before a verification code can be issued.",
                "telegramUsername"));
        }

        if (string.IsNullOrWhiteSpace(codeHash) ||
            codeHash.Length != TELEGRAM_VERIFICATION_CODE_HASH_LENGTH ||
            !codeHash.All(char.IsAsciiHexDigitLower))
        {
            errors.Add(Error.Validation(
                "user.telegramVerification.codeHash",
                $"""
                 The Telegram verification code hash must be a
                 {TELEGRAM_VERIFICATION_CODE_HASH_LENGTH}-character lower-case hexadecimal string.
                 """,
                nameof(codeHash)));
        }

        if (expiresAt <= now)
        {
            errors.Add(Error.Validation(
                "user.telegramVerification.expiresAt",
                "The Telegram verification code expiration time must be later than the current time.",
                nameof(expiresAt)));
        }

        if (errors.Count != 0)
        {
            return new Failure(errors);
        }

        TelegramVerificationCodeHash = codeHash;
        TelegramVerificationExpiresAt = expiresAt;
        IsTelegramUsernameVerified = false;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Подтверждает владение именем Telegram по имени отправителя сообщения.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Успех требует одновременно: заданное <see cref="TelegramUsername"/>, ожидающий код
    /// (<see cref="TelegramVerificationCodeHash"/> и <see cref="TelegramVerificationExpiresAt"/>),
    /// неистёкший срок (<c>now &lt; expiresAt</c>, строго) и совпадение
    /// <paramref name="senderUsername"/> с текущим именем после нормализации. Открытый код
    /// сверяет Application; домен проверяет владение именем и срок ожидания.
    /// </para>
    /// <para>
    /// Любая несостоявшаяся проверка — одна ошибка <c>user.telegramVerification.invalid</c>
    /// без подробностей: по ответу нельзя понять, какое именно условие не выполнено. Неверный
    /// отправитель и истёкший срок ожидающий код не потребляют и не очищают: код остаётся
    /// до успешной проверки либо до смены имени.
    /// </para>
    /// </remarks>
    /// <param name="senderUsername">Имя отправителя из Telegram; можно с ведущим <c>@</c>.</param>
    /// <param name="now">Текущий момент в UTC.</param>
    public UnitResult<Failure> VerifyTelegramUsername(string senderUsername, DateTimeOffset now)
    {
        var currentUsername = TelegramUsername;

        if (currentUsername is null ||
            TelegramVerificationCodeHash is null ||
            TelegramVerificationExpiresAt is not { } expiresAt ||
            now >= expiresAt ||
            !string.Equals(
                currentUsername.Value,
                TelegramUsername.Normalize(senderUsername),
                StringComparison.Ordinal))
        {
            return new Failure(Error.Validation(
                "user.telegramVerification.invalid",
                "The Telegram username could not be verified."));
        }

        IsTelegramUsernameVerified = true;
        TelegramVerificationCodeHash = null;
        TelegramVerificationExpiresAt = null;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Меняет роль пользователя.
    /// </summary>
    public UnitResult<Failure> ChangeRole(UserRole role)
    {
        if (!Enum.IsDefined(role))
        {
            return new Failure(Error.Validation(
                "user.changeRole",
                UnknownRole(role),
                nameof(role)));
        }

        Role = role;
        RotateSecurityStamp();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Привязывает профиль барбера к пользователю.
    /// </summary>
    public UnitResult<Failure> LinkBarberProfile(Guid barberProfileId)
    {
        if (barberProfileId == Guid.Empty)
        {
            return new Failure(Error.Validation(
                "user.linkBarberProfile",
                DomainMessages.BARBER_PROFILE_ID_REQUIRED,
                nameof(barberProfileId)));
        }

        BarberProfileId = barberProfileId;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Добавляет барбера в избранное. Повторное добавление — конфликт.
    /// Правило «нельзя добавить в избранное себя» проверяется в Application:
    /// домен не знает, какой профиль барбера принадлежит этому пользователю.
    /// </summary>
    public UnitResult<Failure> AddFavorite(Guid barberProfileId)
    {
        if (_favoriteBarbers.Any(f => f.BarberProfileId == barberProfileId))
        {
            return new Failure(Error.Conflict(
                "user.addFavorite.duplicate",
                "This barber is already in the user's favorites."));
        }

        _favoriteBarbers.Add(FavoriteBarber.Create(Id, barberProfileId));
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Убирает барбера из избранного.
    /// </summary>
    public UnitResult<Failure> RemoveFavorite(Guid barberProfileId)
    {
        var removed = _favoriteBarbers.RemoveAll(f => f.BarberProfileId == barberProfileId);

        if (removed == 0)
        {
            return new Failure(Error.NotFound(
                "user.removeFavorite.notFound",
                "This barber is not in the user's favorites.",
                barberProfileId));
        }

        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Отмечает вход пользователя: ставит <see cref="LastLoginAt"/> и обновляет
    /// <see cref="Entity.UpdatedAt"/>.
    /// </summary>
    /// <remarks>
    /// Время берётся системными часами: это техническая метка аудита, а не бизнес-«сейчас».
    /// Домен сознательно не знает про <c>TimeProvider</c> (политика R-27, <c>AGENT.md</c> §7.6);
    /// управляемое время живёт в Application/Web, где принимаются зависящие от времени решения.
    /// </remarks>
    public UnitResult<Failure> RecordLogin()
    {
        LastLoginAt = DateTimeOffset.UtcNow;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Сообщает, заблокирован ли вход на момент <paramref name="now"/>.
    /// </summary>
    /// <remarks>
    /// Сравнение строгое: в момент <see cref="LockoutEnd"/> блокировка уже закончилась.
    /// Иначе клиент, дождавшийся конца задержки, получал бы отказ ещё раз.
    /// </remarks>
    public bool IsLockedOut(DateTimeOffset now)
        => LockoutEnd is { } lockoutEnd && lockoutEnd > now;

    /// <summary>
    /// Закрыт ли доступ к аккаунту из-за неподтверждённого email на момент <paramref name="now"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Условие: адрес не подтверждён, срок задан и наступил. Сравнение нестрогое: в момент
    /// <see cref="EmailVerificationDeadline"/> доступ уже закрыт. Подтверждённый адрес не
    /// блокируется никогда, даже если в строке остался старый срок.
    /// </para>
    /// <para>
    /// Статическая перегрузка нужна узкой проекции (<c>UserSecurityStamp</c>), которая не
    /// материализует агрегат: у неё есть только флаг и срок, а правило должно жить в одном
    /// месте — здесь. Часы приходят параметром, домен не читает <c>TimeProvider</c> (R-27).
    /// </para>
    /// </remarks>
    /// <param name="isEmailVerified">Подтверждён ли email.</param>
    /// <param name="emailVerificationDeadline">Срок подтверждения; <c>null</c> — срока нет.</param>
    /// <param name="now">Текущий момент в UTC.</param>
    public static bool IsEmailVerificationExpired(
        bool isEmailVerified,
        DateTimeOffset? emailVerificationDeadline,
        DateTimeOffset now)
        => !isEmailVerified
           && emailVerificationDeadline is { } deadline
           && now >= deadline;

    /// <summary>
    /// Закрыт ли доступ к этому аккаунту из-за неподтверждённого email на момент
    /// <paramref name="now"/>.
    /// </summary>
    /// <param name="now">Текущий момент в UTC.</param>
    public bool IsEmailVerificationExpired(DateTimeOffset now)
        => IsEmailVerificationExpired(IsEmailVerified, EmailVerificationDeadline, now);

    /// <summary>
    /// Регистрирует неудачную попытку входа и, начиная с
    /// <see cref="Constants.MAX_FAILED_LOGIN_ATTEMPTS"/>-й подряд, блокирует вход.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Метод не может провалиться: это фиксация факта, а не бизнес-проверка. Решение «вход
    /// заблокирован» принимает вызывающий через <see cref="IsLockedOut"/>.
    /// </para>
    /// <para>
    /// Пауза больше <see cref="Constants.LOGIN_FAILURE_RESET_MINUTES"/> минут после предыдущей
    /// неудачи начинает счёт заново. Задержка после порога растёт как
    /// <c>LOGIN_LOCKOUT_BASE_MINUTES * 2^(attempts - MAX_FAILED_LOGIN_ATTEMPTS)</c> и ограничена
    /// <see cref="Constants.LOGIN_LOCKOUT_MAX_MINUTES"/>; счётчик тоже ограничен сверху, чтобы
    /// степень двойки не переполнила <see cref="int"/>.
    /// </para>
    /// </remarks>
    public UnitResult<Failure> RegisterFailedLogin(DateTimeOffset now)
    {
        if (LastFailedLoginAt is { } lastFailedAt &&
            now - lastFailedAt > TimeSpan.FromMinutes(Constants.LOGIN_FAILURE_RESET_MINUTES))
        {
            FailedLoginAttempts = 0;
            LockoutEnd = null;
        }

        FailedLoginAttempts = Math.Min(FailedLoginAttempts + 1, FAILED_LOGIN_ATTEMPTS_CAP);
        LastFailedLoginAt = now;

        if (FailedLoginAttempts >= Constants.MAX_FAILED_LOGIN_ATTEMPTS)
        {
            LockoutEnd = now + LockoutDelay(FailedLoginAttempts);
        }

        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Сбрасывает счётчик неудач и снимает блокировку — вызывается после успешного входа.
    /// </summary>
    /// <remarks>
    /// Идемпотентен: если сбрасывать нечего, <see cref="Entity.UpdatedAt"/> не меняется.
    /// </remarks>
    public UnitResult<Failure> ResetFailedLogin()
    {
        if (FailedLoginAttempts == 0 && LastFailedLoginAt is null && LockoutEnd is null)
        {
            return DomainErrors.Ok();
        }

        FailedLoginAttempts = 0;
        LastFailedLoginAt = null;
        LockoutEnd = null;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Заменяет хеш пароля. Открытый пароль в домен не попадает: хеширование — задача слоя Web.
    /// </summary>
    /// <remarks>
    /// Вызывается при смене пароля и при перехешировании, когда <c>IPasswordHasher</c>
    /// сообщает, что формат хеша устарел.
    /// </remarks>
    public UnitResult<Failure> ChangePasswordHash(string passwordHash)
    {
        if (string.IsNullOrWhiteSpace(passwordHash))
        {
            return new Failure(Error.Validation(
                "user.changePasswordHash",
                PASSWORD_HASH_REQUIRED,
                nameof(passwordHash)));
        }

        PasswordHash = passwordHash;
        RotateSecurityStamp();

        return DomainErrors.Ok();
    }

    public UnitResult<Failure> Activate()
    {
        if (IsActive)
        {
            return DomainErrors.Ok();
        }

        IsActive = true;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    public UnitResult<Failure> Deactivate()
    {
        if (!IsActive)
        {
            return DomainErrors.Ok();
        }

        IsActive = false;
        RotateSecurityStamp();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Меняет отпечаток учётных данных. Уже выданные access-токен и cookie перестают проходить
    /// проверку: claim <c>security_stamp</c> в них больше не совпадает с сохранённым значением.
    /// </summary>
    /// <remarks>
    /// Метод не может провалиться и не возвращает результат: новое значение всегда непустое,
    /// а проверка токена живёт в слое Web.
    /// </remarks>
    public void RotateSecurityStamp()
    {
        SecurityStamp = NewSecurityStamp();
        MarkUpdated();
    }

    private static string NewSecurityStamp() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// Задержка после <paramref name="attempts"/>-й неудачи подряд: 1, 2, 4, … минут,
    /// но не больше <see cref="Constants.LOGIN_LOCKOUT_MAX_MINUTES"/>.
    /// </summary>
    private static TimeSpan LockoutDelay(int attempts)
    {
        var exponent = Math.Min(
            attempts - Constants.MAX_FAILED_LOGIN_ATTEMPTS,
            MAX_LOCKOUT_EXPONENT);

        var minutes = Math.Min(
            (long)Constants.LOGIN_LOCKOUT_BASE_MINUTES << exponent,
            Constants.LOGIN_LOCKOUT_MAX_MINUTES);

        return TimeSpan.FromMinutes(minutes);
    }

    private static void Validate(
        string email,
        string? passwordHash,
        string? firstName,
        string? lastName,
        UserRole role,
        string? telegramUsername,
        string? maxUsername,
        List<Error> errors,
        out Email? parsedEmail,
        out TelegramUsername? parsedTelegramUsername,
        out MaxUsername? parsedMaxUsername)
    {
        var emailError = Email.Validate(email, "user.email", nameof(email), out parsedEmail);
        if (emailError is not null)
        {
            errors.Add(emailError);
        }

        if (string.IsNullOrWhiteSpace(passwordHash))
        {
            errors.Add(Error.Validation(
                "user.passwordHash",
                PASSWORD_HASH_REQUIRED,
                nameof(passwordHash)));
        }

        if (string.IsNullOrWhiteSpace(firstName))
        {
            errors.Add(Error.Validation(
                "user.firstName",
                FIRST_NAME_REQUIRED,
                nameof(firstName)));
        }

        if (string.IsNullOrWhiteSpace(lastName))
        {
            errors.Add(Error.Validation(
                "user.lastName",
                LAST_NAME_REQUIRED,
                nameof(lastName)));
        }

        ValidateNameLengths(firstName, lastName, errors);

        if (!Enum.IsDefined(role))
        {
            errors.Add(Error.Validation(
                "user.role",
                UnknownRole(role),
                nameof(role)));
        }

        var telegramUsernameError = TelegramUsername.Validate(
            telegramUsername,
            "user.telegramUsername",
            nameof(telegramUsername),
            out parsedTelegramUsername);
        if (telegramUsernameError is not null)
        {
            errors.Add(telegramUsernameError);
        }

        var maxUsernameError = MaxUsername.Validate(
            maxUsername,
            "user.maxUsername",
            nameof(maxUsername),
            out parsedMaxUsername);
        if (maxUsernameError is not null)
        {
            errors.Add(maxUsernameError);
        }
    }

    /// <summary>
    /// Текст ошибки «значение роли не определено в <see cref="UserRole"/>».
    /// </summary>
    /// <param name="role">Некорректная роль.</param>
    private static string UnknownRole(UserRole role)
        => $"Unknown user role value {(int)role}.";

    /// <summary>
    /// Проверяет длину имени и фамилии — общее правило <see cref="Create"/> и
    /// <see cref="UpdateProfile"/>.
    /// </summary>
    /// <remarks>
    /// Проверяется исходная строка без обрезки: домен не подменяет ввод пользователя.
    /// Пустое значение здесь не проверяется — за него отвечают отдельные коды
    /// <c>user.firstName</c>/<c>user.lastName</c> вызывающего сценария.
    /// </remarks>
    /// <param name="firstName">Имя.</param>
    /// <param name="lastName">Фамилия.</param>
    /// <param name="errors">Список найденных ошибок.</param>
    private static void ValidateNameLengths(
        string? firstName,
        string? lastName,
        List<Error> errors)
    {
        if (firstName is { Length: > Constants.MAX_USER_FIRST_NAME_LENGTH })
        {
            errors.Add(Error.Validation(
                FIRST_NAME_TOO_LONG_CODE,
                $"User first name cannot be longer than {Constants.MAX_USER_FIRST_NAME_LENGTH} characters.",
                nameof(firstName)));
        }

        if (lastName is { Length: > Constants.MAX_USER_LAST_NAME_LENGTH })
        {
            errors.Add(Error.Validation(
                LAST_NAME_TOO_LONG_CODE,
                $"User last name cannot be longer than {Constants.MAX_USER_LAST_NAME_LENGTH} characters.",
                nameof(lastName)));
        }
    }

    private static Failure AvatarModerationNoAvatar()
        => new(Error.Conflict(
            AVATAR_MODERATION_NO_AVATAR_CODE,
            "The user has no avatar to review."));

    private static Failure AvatarModerationInvalidStatus()
        => new(Error.Conflict(
            AVATAR_MODERATION_INVALID_STATUS_CODE,
            "Only a pending avatar can be reviewed."));
}
