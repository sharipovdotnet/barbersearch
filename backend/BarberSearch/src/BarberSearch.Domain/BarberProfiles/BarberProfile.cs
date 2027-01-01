using System.Globalization;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.BarberProfiles.ValueObjects;
using BarberSearch.Domain.BarberSalons;
using BarberSearch.Domain.BarberServices;
using BarberSearch.Domain.BarberSpecializations;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Common.ValueObjects;
using BarberSearch.Domain.PortfolioPhotos;
using BarberSearch.Domain.TimeOffs;
using CSharpFunctionalExtensions;
using Shared;
using Entity = BarberSearch.Domain.Common.Entity;

namespace BarberSearch.Domain.BarberProfiles;

/// <summary>
/// Профиль барбера — агрегатный корень. Владеет салонами (вместе с расписанием),
/// услугами, специализациями, портфолио и отпусками.
/// </summary>
public class BarberProfile : AggregateRoot
{
    private readonly List<BarberSalon> _salons = [];
    private readonly List<BarberService> _services = [];
    private readonly List<PortfolioPhoto> _portfolioPhotos = [];
    private readonly List<BarberSpecialization> _barberSpecializations = [];
    private readonly List<TimeOff> _timeOffs = [];

    private List<PaymentMethod> _paymentMethods = [];
    private List<Language> _languages = [];
    private List<string> _certificatesAndTraining = [];
    private List<string> _goodies = [];
    private List<string> _achievements = [];
    private List<string> _communicationFormat = [];
    private List<string> _additionalServices = [];

    /// <summary>
    /// Публичный код ошибки <see cref="FindSalon"/>: салона с таким идентификатором нет в профиле.
    /// </summary>
    /// <remarks>
    /// Код продублирован в <c>ApiErrorCodes.BarberProfile.FindSalonNotFound</c>: домен не может
    /// ссылаться на Contracts, поэтому совпадение значений закреплено тестом
    /// <c>ApiErrorCodesTests.FindSalonNotFound_MatchesDomainConstant</c>.
    /// </remarks>
    public const string FIND_SALON_NOT_FOUND = "barberProfile.findSalon.notFound";

    /// <summary>
    /// Публичный код ошибки «блок «О себе» длиннее <see cref="Constants.MAX_TEXT_LENGTH"/>
    /// символов»; <c>400</c>.
    /// </summary>
    private const string BIO_TOO_LONG_CODE = "barberProfile.bio.tooLong";

    /// <summary>
    /// Публичный код ошибки «правило опозданий длиннее
    /// <see cref="Constants.MAX_LATE_POLICY_LENGTH"/> символов»; <c>400</c>.
    /// </summary>
    private const string LATE_POLICY_TOO_LONG_CODE = "barberProfile.latePolicy.tooLong";

    /// <summary>
    /// Длина SHA-256 в шестнадцатеричной записи для хеша кода подтверждения Telegram.
    /// </summary>
    private const int TELEGRAM_VERIFICATION_CODE_HASH_LENGTH = 64;

    /// <summary>
    /// Публичный код ошибки нарушения правила «ровно одно имя Telegram или MAX» при обновлении;
    /// <c>400</c>.
    /// </summary>
    private const string UPDATE_PROFILE_USERNAME_REQUIRED_CODE =
        "barberProfile.updateProfile.usernameRequired";

    public Guid UserId { get; private set; }

    /// <summary>
    /// Рабочий телефон мастера в каноническом виде <c>+7XXXXXXXXXX</c>; <c>null</c> — номер
    /// не задан (профиль создан до появления поля).
    /// </summary>
    /// <remarks>
    /// Это <b>не</b> личный телефон пользователя (<c>User.PhoneNumber</c>): тот принадлежит
    /// аккаунту и нужен для входа и связи с сервисом, а рабочий номер публикуется в карточке
    /// мастера, чтобы клиенты могли ему позвонить. Поэтому поле живёт на профиле барбера и
    /// меняется из кабинета независимо от личного номера. <c>null</c> допустим только у
    /// legacy-профилей, созданных до этой фичи: новый профиль без номера не создаётся
    /// (<c>CreateBarberProfileHandler</c> требует его заранее).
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
    /// необязательно: профиль может не иметь Telegram.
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
    /// необязательно: профиль может не иметь MAX.
    /// </remarks>
    public MaxUsername? MaxUsername { get; private set; }

    public DisplayName DisplayName { get; private set; } = null!;

    public Grade Grade { get; private set; }

    // О себе - 1-2 предложения: о философии мастера, его опыте или фишке
    public string? Bio { get; private set; }

    public IReadOnlyCollection<Language> Languages
        => _languages.AsReadOnly();

    public YearsOfExperience YearsOfExperience { get; private set; } = null!;

    public IReadOnlyCollection<string> CertificatesAndTraining
        => _certificatesAndTraining.AsReadOnly();

    /// <summary>
    /// Средний рейтинг барбера в шкале 1.00..5.00 — той же, что и <c>Review.Rating</c>.
    /// <c>null</c> означает «отзывов ещё нет»; значение и <see cref="ReviewsCount"/> меняются только вместе.
    /// </summary>
    public decimal? Rating { get; private set; }

    public int ReviewsCount { get; private set; }

    // Достижения: «Топ-10 в районе», «1000+ стрижек», «Быстрая запись», «Прошел верификацию»
    public IReadOnlyCollection<string> Achievements
        => _achievements.AsReadOnly();

    // Способы оплаты: Наличные, Карта, Перевод по номеру телефона, Оплата в приложении
    public IReadOnlyCollection<PaymentMethod> PaymentMethods
        => _paymentMethods.AsReadOnly();

    // Формат общения: «Люблю поболтать», «Могу помолчать (Silent mode)», «Обсуждаем футбол/игры»
    public IReadOnlyCollection<string> CommunicationFormat
        => _communicationFormat.AsReadOnly();

    // Комфорт в кресле: «Предлагаю кофе/виски», «Есть PlayStation / Netflix во время стрижки»
    public IReadOnlyCollection<string> Goodies
        => _goodies.AsReadOnly();

    /// <summary>
    /// Дополнительные услуги: свободные строки, которые барбер заполняет сам
    /// («Бритьё головы», «Камуфляж седины»). Это не прайс: услуга из справочника
    /// живёт отдельной сущностью <c>BarberService</c> с ценой и длительностью.
    /// </summary>
    /// <remarks>
    /// Значения нормализуются при записи — обрезаются пробелы, пустые строки
    /// отбрасываются, повторы без учёта регистра схлопываются. Список — ключ поиска
    /// на витрине, поэтому поле не должно содержать «шум».
    /// </remarks>
    public IReadOnlyCollection<string> AdditionalServices
        => _additionalServices.AsReadOnly();

    // Отношение к опозданиям, например, «Жду максимум 10 минут»
    public string LatePolicy { get; private set; } = string.Empty;

    public bool IsActive { get; private set; }
    public bool IsVerified { get; private set; }

    /// <summary>
    /// Перерыв между клиентами в минутах: сдвигает следующий доступный старт и резервирует
    /// время после визита, но не входит в длительность визита и в <c>Booking.EndAt</c>.
    /// </summary>
    /// <remarks>
    /// Буфер — операционная настройка мастера, а не свойство визита: в брони он не снимается
    /// snapshot'ом, поэтому изменение влияет только на будущий расчёт слотов, а уже созданные
    /// визиты не инвалидируются. Один перерыв на профиль, не на услугу.
    /// </remarks>
    public int BufferMinutes { get; private set; }

    public IReadOnlyCollection<BarberSalon> Salons
        => _salons.AsReadOnly();

    public IReadOnlyCollection<BarberService> Services
        => _services.AsReadOnly();

    public IReadOnlyCollection<PortfolioPhoto> PortfolioPhotos
        => _portfolioPhotos.AsReadOnly();

    public IReadOnlyCollection<BarberSpecialization> BarberSpecializations
        => _barberSpecializations.AsReadOnly();

    public IReadOnlyCollection<TimeOff> TimeOffs
        => _timeOffs.AsReadOnly();

    /// <summary>
    /// Пустой конструктор для материализации EF Core (и для прокси).
    /// </summary>
    private BarberProfile()
    {
    }

    /// <summary>
    /// Создаёт профиль барбера. Данные приходят значениями, а не записью: запись-контракт
    /// (<c>BarberProfileCreateRequest</c>) живёт в слое Contracts, на который домен не ссылается.
    /// </summary>
    /// <remarks>
    /// Грейд приходит при создании и по умолчанию равен <see cref="Grade.None"/>: так профиль,
    /// созданный старым клиентом или административным сценарием без грейда, не меняет поведение.
    /// Дальше грейд меняется только через <see cref="ChangeGrade"/>.
    /// <para>
    /// Буфер между клиентами необязателен и по умолчанию равен нулю: старый клиент, не приславший
    /// поле, получает прежнее поведение сетки. Буфер не входит в длительность визита и не
    /// снимается в snapshot брони — это операционная настройка профиля.
    /// </para>
    /// <para>
    /// <paramref name="phoneNumber"/> — рабочий номер мастера, необязательный на уровне домена:
    /// профили, созданные до появления поля, остаются без него. Обязательность для нового
    /// профиля обеспечивает <c>CreateBarberProfileHandler</c>: кабинет не создаёт профиль
    /// без рабочего телефона. Значение нормализуется в <see cref="PhoneNumber"/>; недопустимая
    /// запись — <c>400 barberProfile.phoneNumber</c>.
    /// </para>
    /// </remarks>
    public static Result<BarberProfile, Failure> Create(
        Guid userId,
        string displayName,
        int yearsOfExperience,
        string? bio,
        List<Language>? languages,
        List<string>? certificatesAndTraining,
        List<string>? achievements,
        List<PaymentMethod>? paymentMethods,
        List<string>? communicationFormat,
        List<string>? goodies,
        string? latePolicy,
        Grade grade = Grade.None,
        List<string>? additionalServices = null,
        int bufferMinutes = 0,
        string? phoneNumber = null,
        string? telegramUsername = null,
        string? maxUsername = null)
    {
        if (!Enum.IsDefined(grade))
        {
            return new Failure(Error.Validation(
                "barberProfile.grade.unknown",
                $"Unknown barber grade value {(int)grade}.",
                nameof(grade)));
        }

        var phoneNumberError = PhoneNumber.Validate(
            phoneNumber,
            "barberProfile.phoneNumber",
            nameof(phoneNumber),
            out var validPhoneNumber);
        if (phoneNumberError is not null)
        {
            return new Failure(phoneNumberError);
        }

        var inputResult = ValidateInput(
            displayName,
            yearsOfExperience,
            languages,
            paymentMethods,
            bufferMinutes,
            bio,
            latePolicy,
            telegramUsername,
            maxUsername,
            "barberProfile.maxUsername",
            usernameRequiredCode: null,
            currentTelegramUsername: null,
            currentMaxUsername: null,
            out var validTelegramUsername,
            out var validMaxUsername);
        if (inputResult.IsFailure)
        {
            return inputResult.Error;
        }

        var (validDisplayName, validYearsOfExperience) = inputResult.Value;

        return new BarberProfile
        {
            UserId = userId,
            PhoneNumber = validPhoneNumber,
            TelegramUsername = validTelegramUsername,
            MaxUsername = validMaxUsername,
            DisplayName = validDisplayName,
            YearsOfExperience = validYearsOfExperience,
            Bio = bio,
            _languages = languages ?? [Language.Ru],
            _certificatesAndTraining = certificatesAndTraining ?? [],
            _achievements = achievements ?? [],
            _paymentMethods = paymentMethods ?? [],
            _communicationFormat = communicationFormat ?? [],
            _goodies = goodies ?? [],
            _additionalServices = NormalizeAdditionalServices(additionalServices),
            LatePolicy = latePolicy ?? string.Empty,
            Grade = grade,
            // Буфер влияет только на будущий расчёт слотов; длина визита из него не растёт.
            BufferMinutes = bufferMinutes,
            // null = отзывов ещё нет. Ноль в этом поле больше не пишется: это второе
            // представление «нет отзывов» в одном и том же поле.
            Rating = null,
            ReviewsCount = Constants.MIN_REVIEWS_COUNT,
            IsActive = true,
            IsVerified = false
        };
    }

    /// <summary>
    /// Обновляет редактируемые барбером поля. Коллекции заменяются целиком, а не дополняются.
    /// Грейд здесь не меняется — см. <see cref="ChangeGrade"/>.
    /// </summary>
    /// <remarks>
    /// <paramref name="bufferMinutes"/> = <c>null</c> означает «не менять»: старый клиент,
    /// не приславший поле, не должен сбрасывать настроенный перерыв в ноль.
    /// <para>
    /// <paramref name="phoneNumber"/> = <c>null</c> означает «не менять»: старый клиент не знает
    /// о рабочем телефоне и не должен его очищать. Пустая и пробельная строка — ошибка
    /// <c>400 barberProfile.phoneNumber</c>, а не «очистить»: снять рабочий номер нельзя,
    /// иначе клиент не сможет связаться с мастером. Допустимое значение заменяет текущее
    /// и хранится в каноническом виде <c>+7XXXXXXXXXX</c>.
    /// </para>
    /// <para>
    /// <paramref name="telegramUsername"/> = <c>null</c> означает «не менять»: старый клиент
    /// не знает о поле и не должен его очищать. Пустая и пробельная строка явно снимают имя,
    /// непустая — нормализуется и заменяет текущее; недопустимое значение даёт
    /// <c>400 barberProfile.telegramUsername</c>. Флаг подтверждения и ожидающий код
    /// сбрасываются только при смене канонического имени, повторная запись того же значения
    /// их сохраняет.
    /// </para>
    /// <para>
    /// <paramref name="maxUsername"/> = <c>null</c> означает «не менять»: старый клиент
    /// не знает о поле и не должен его очищать. Пустая и пробельная строка явно снимают имя,
    /// непустая — нормализуется и заменяет текущее; недопустимое значение даёт
    /// <c>400 barberProfile.updateProfile.maxUsername</c>.
    /// </para>
    /// <para>
    /// Итоговый профиль обязан иметь ровно одно имя мессенджера: если после слияния
    /// отсутствуют оба имени или заданы и <see cref="TelegramUsername"/>, и
    /// <see cref="MaxUsername"/>, операция
    /// возвращает <c>400 barberProfile.updateProfile.usernameRequired</c>. Ошибка относится
    /// ко всему профилю и не указывает одно поле.
    /// </para>
    /// </remarks>
    public UnitResult<Failure> UpdateProfile(
        string displayName,
        int yearsOfExperience,
        string? bio,
        List<Language>? languages,
        List<string>? certificatesAndTraining,
        List<string>? achievements,
        List<PaymentMethod>? paymentMethods,
        List<string>? communicationFormat,
        List<string>? goodies,
        string? latePolicy,
        List<string>? additionalServices,
        int? bufferMinutes = null,
        string? phoneNumber = null,
        string? telegramUsername = null,
        string? maxUsername = null)
    {
        var inputResult = ValidateInput(
            displayName,
            yearsOfExperience,
            languages,
            paymentMethods,
            bufferMinutes,
            bio,
            latePolicy,
            telegramUsername,
            maxUsername,
            "barberProfile.updateProfile.maxUsername",
            usernameRequiredCode: UPDATE_PROFILE_USERNAME_REQUIRED_CODE,
            currentTelegramUsername: TelegramUsername,
            currentMaxUsername: MaxUsername,
            out var parsedTelegramUsername,
            out var parsedMaxUsername);
        if (inputResult.IsFailure)
        {
            return inputResult.Error;
        }

        var (validDisplayName, validYearsOfExperience) = inputResult.Value;

        // null — «не менять». Пустое значение — не «очистить»: рабочий телефон обязателен
        // для нового профиля, поэтому снятие номера отклоняется так же, как неверный формат.
        var validPhoneNumber = PhoneNumber;

        if (phoneNumber is not null)
        {
            if (string.IsNullOrWhiteSpace(phoneNumber))
            {
                return new Failure(Error.Validation(
                    "barberProfile.phoneNumber",
                    "Phone number cannot be empty.",
                    nameof(phoneNumber)));
            }

            var phoneNumberError = PhoneNumber.Validate(
                phoneNumber,
                "barberProfile.phoneNumber",
                nameof(phoneNumber),
                out var parsedPhoneNumber);
            if (phoneNumberError is not null)
            {
                return new Failure(phoneNumberError);
            }

            validPhoneNumber = parsedPhoneNumber;
        }

        DisplayName = validDisplayName;
        YearsOfExperience = validYearsOfExperience;
        Bio = bio;
        LatePolicy = latePolicy ?? string.Empty;
        PhoneNumber = validPhoneNumber;

        // Смена канонического имени — это новое неподтверждённое имя: старый флаг и ожидающий
        // код к нему не относятся. Повторная запись того же имени (кабинет присылает текущее
        // значение обратно) сохраняет и флаг, и ожидающий код.
        if (telegramUsername is not null && TelegramUsername != parsedTelegramUsername)
        {
            TelegramUsername = parsedTelegramUsername;
            IsTelegramUsernameVerified = false;
            TelegramVerificationCodeHash = null;
            TelegramVerificationExpiresAt = null;
        }

        // null — «не менять»: старый клиент не знает о поле и не должен его очищать.
        // Пустая и пробельная строка явно снимают имя.
        if (maxUsername is not null)
        {
            MaxUsername = parsedMaxUsername;
        }

        if (bufferMinutes is { } newBufferMinutes)
        {
            BufferMinutes = newBufferMinutes;
        }

        Replace(_languages, languages);
        Replace(_certificatesAndTraining, certificatesAndTraining);
        Replace(_achievements, achievements);
        Replace(_paymentMethods, paymentMethods);
        Replace(_communicationFormat, communicationFormat);
        Replace(_goodies, goodies);
        Replace(_additionalServices, NormalizeAdditionalServices(additionalServices));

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
                "barberProfile.telegramVerification.usernameRequired",
                "A Telegram username must be set before a verification code can be issued.",
                "telegramUsername"));
        }

        if (string.IsNullOrWhiteSpace(codeHash) ||
            codeHash.Length != TELEGRAM_VERIFICATION_CODE_HASH_LENGTH ||
            !codeHash.All(char.IsAsciiHexDigitLower))
        {
            errors.Add(Error.Validation(
                "barberProfile.telegramVerification.codeHash",
                $"""
                 The Telegram verification code hash must be a
                 {TELEGRAM_VERIFICATION_CODE_HASH_LENGTH}-character lower-case hexadecimal string.
                 """,
                nameof(codeHash)));
        }

        if (expiresAt <= now)
        {
            errors.Add(Error.Validation(
                "barberProfile.telegramVerification.expiresAt",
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
    /// Любая несостоявшаяся проверка — одна ошибка
    /// <c>barberProfile.telegramVerification.invalid</c> без подробностей: по ответу нельзя
    /// понять, какое именно условие не выполнено. Неверный отправитель и истёкший срок
    /// ожидающий код не потребляют и не очищают: код остаётся до успешной проверки либо
    /// до смены имени.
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
                "barberProfile.telegramVerification.invalid",
                "The Telegram username could not be verified."));
        }

        IsTelegramUsernameVerified = true;
        TelegramVerificationCodeHash = null;
        TelegramVerificationExpiresAt = null;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Меняет грейд барбера. Отдельный метод, потому что это административное действие,
    /// а не часть обычного редактирования профиля.
    /// </summary>
    public UnitResult<Failure> ChangeGrade(Grade grade)
    {
        if (!Enum.IsDefined(grade))
        {
            return new Failure(Error.Validation(
                "barberProfile.changeGrade",
                $"Unknown barber grade value {(int)grade}.",
                nameof(grade)));
        }

        Grade = grade;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Пересчитывает рейтинг по отзывам. <paramref name="rating"/> = <c>null</c> вместе с
    /// <paramref name="reviewsCount"/> = 0 означает «отзывов нет».
    /// </summary>
    public UnitResult<Failure> UpdateRating(decimal? rating, int reviewsCount)
    {
        if (reviewsCount < Constants.MIN_REVIEWS_COUNT)
        {
            return new Failure(Error.Validation(
                "barberProfile.updateRating.reviewsCount",
                "Reviews count cannot be negative.",
                nameof(reviewsCount)));
        }

        if (reviewsCount == 0)
        {
            Rating = null;
            ReviewsCount = 0;
            MarkUpdated();

            return DomainErrors.Ok();
        }

        if (rating is null ||
            rating < Constants.MIN_RATING ||
            rating > Constants.MAX_RATING)
        {
            return new Failure(Error.Validation(
                "barberProfile.updateRating.rating",
                $"""
                 Rating must be between {Constants.MIN_RATING} and {Constants.MAX_RATING} 
                 when there are reviews (reviews count = {reviewsCount}).
                 """,
                nameof(rating)));
        }

        Rating = Math.Round(rating.Value, Constants.NUMBER_DECIMAL_PLACES);
        ReviewsCount = reviewsCount;

        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Подтверждает профиль. Неактивного барбера верифицировать нельзя.
    /// </summary>
    public UnitResult<Failure> Verify()
    {
        if (IsVerified)
        {
            return DomainErrors.Ok();
        }

        if (!IsActive)
        {
            return new Failure(Error.Conflict(
                "barberProfile.verify.inactive",
                "An inactive barber profile cannot be verified."));
        }

        IsVerified = true;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Снимает верификацию.
    /// </summary>
    public UnitResult<Failure> Unverify()
    {
        if (!IsVerified)
        {
            return DomainErrors.Ok();
        }

        IsVerified = false;
        MarkUpdated();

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
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Добавляет фотографию в портфолио. Агрегат сам создаёт ребёнка, поэтому
    /// прикрепить фотографию чужого барбера невозможно.
    /// </summary>
    /// <remarks>
    /// Премодерация: и внешняя ссылка, и загруженный файл создаются в статусе
    /// <c>Pending</c> и появляются публично только после решения администратора.
    /// </remarks>
    public UnitResult<Failure> AddPhoto(
        string url,
        string? thumbnailUrl = null,
        string? description = null)
    {
        var errors = DomainErrors.Collect();

        var urlError = UrlValidator.Validate(
            url,
            "barberProfile.addPhoto.url",
            nameof(url),
            required: true,
            out var normalizedUrl);
        if (urlError is not null)
        {
            errors.Add(urlError);
        }

        var thumbnailError = UrlValidator.Validate(
            thumbnailUrl,
            "barberProfile.addPhoto.thumbnailUrl",
            nameof(thumbnailUrl),
            required: false,
            out var normalizedThumbnailUrl);
        if (thumbnailError is not null)
        {
            errors.Add(thumbnailError);
        }

        if (description is not null && description.Length > Constants.MAX_TEXT_LENGTH)
        {
            errors.Add(Error.Validation(
                "barberProfile.addPhoto.description",
                DomainMessages.PHOTO_DESCRIPTION_TOO_LONG,
                nameof(description)));
        }

        if (errors.Count != 0)
        {
            return new Failure(errors);
        }

        if (_portfolioPhotos.Count >= Constants.MAX_PHOTOS_COUNT)
        {
            return new Failure(Error.Conflict(
                "barberProfile.addPhoto.limit",
                DomainMessages.PHOTO_LIMIT_REACHED));
        }

        _portfolioPhotos.Add(PortfolioPhoto.Create(
            Id,
            normalizedUrl!,
            normalizedThumbnailUrl,
            description,
            NextSortOrder()));
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Добавляет фотографию, загруженную в хранилище проекта. Отличается от
    /// <see cref="AddPhoto"/> источником URL: здесь допустим только относительный
    /// media-URL этого профиля, а не внешняя http(s)-ссылка.
    /// </summary>
    /// <remarks>
    /// Загруженная фотография создаётся в статусе <c>Pending</c> и ждёт решения
    /// администратора — постмодерации больше нет. До одобрения кадр виден только владельцу
    /// профиля и администратору; порядок — следующий за максимальным, как и у
    /// <see cref="AddPhoto"/>.
    /// </remarks>
    /// <param name="url">Относительный URL вида <c>/api/media/portfolio/{profileId:D}/…</c>.</param>
    /// <param name="description">Подпись; пробелы обрезаются, пустая становится <c>null</c>.</param>
    public UnitResult<Failure> AddUploadedPhoto(string url, string? description)
    {
        var errors = DomainErrors.Collect();

        if (!PortfolioMediaUrl.TryParse(url, Id, out _, out _))
        {
            errors.Add(Error.Validation(
                "barberProfile.uploadPhoto.url",
                DomainMessages.UPLOADED_PHOTO_URL_INVALID,
                nameof(url)));
        }

        var normalizedDescription = string.IsNullOrWhiteSpace(description)
            ? null
            : description.Trim();

        if (normalizedDescription is not null
            && normalizedDescription.Length > Constants.MAX_TEXT_LENGTH)
        {
            errors.Add(Error.Validation(
                "barberProfile.addPhoto.description",
                DomainMessages.PHOTO_DESCRIPTION_TOO_LONG,
                nameof(description)));
        }

        if (errors.Count != 0)
        {
            return new Failure(errors);
        }

        if (_portfolioPhotos.Count >= Constants.MAX_PHOTOS_COUNT)
        {
            return new Failure(Error.Conflict(
                "barberProfile.addPhoto.limit",
                DomainMessages.PHOTO_LIMIT_REACHED));
        }

        _portfolioPhotos.Add(PortfolioPhoto.Create(
            Id,
            url,
            null,
            normalizedDescription,
            NextSortOrder()));
        MarkUpdated();

        return DomainErrors.Ok();
    }

    public UnitResult<Failure> RemovePhoto(Guid photoId)
        => RemoveChild(
            _portfolioPhotos,
            photoId,
            "barberProfile.removePhoto.notFound",
            DomainMessages.PHOTO_NOT_FOUND);

    /// <summary>
    /// Меняет порядок фотографии в портфолио.
    /// </summary>
    public UnitResult<Failure> ReorderPhoto(Guid photoId, int sortOrder)
    {
        var photo = _portfolioPhotos.FirstOrDefault(p => p.Id == photoId);

        if (photo is null)
        {
            return new Failure(Error.NotFound(
                "barberProfile.reorderPhoto.notFound",
                DomainMessages.PHOTO_NOT_FOUND,
                photoId));
        }

        photo.Reorder(sortOrder);
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Задаёт порядок всего портфолио одним вызовом: <paramref name="photoIds"/> — полный
    /// список фотографий профиля без дублей, порядок элементов становится <c>SortOrder</c>.
    /// </summary>
    /// <remarks>
    /// Bulk-операция вместо двух одиночных перестановок: частичный сбой пары запросов
    /// оставил бы в портфолио дубли <c>SortOrder</c>. Любое расхождение с текущим
    /// составом портфолио — <c>400 barberProfile.reorderPhotos.invalid</c>.
    /// </remarks>
    /// <param name="photoIds">Полный упорядоченный список идентификаторов фотографий.</param>
    public UnitResult<Failure> ReorderPhotos(IReadOnlyList<Guid> photoIds)
    {
        if (!IsCompletePhotoOrder(photoIds))
        {
            return new Failure(Error.Validation(
                "barberProfile.reorderPhotos.invalid",
                DomainMessages.REORDER_PHOTOS_INVALID,
                nameof(photoIds)));
        }

        for (var index = 0; index < photoIds.Count; index++)
        {
            var photoId = photoIds[index];
            var photo = _portfolioPhotos.First(p => p.Id == photoId);

            photo.Reorder(index);
        }

        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Добавляет салон. Дубликат определяется по <c>SalonId</c>, а не по <c>Id</c> записи.
    /// </summary>
    public UnitResult<Failure> AddSalon(Guid salonId, bool isPrimary = false)
    {
        if (_salons.Any(s => s.SalonId == salonId))
        {
            return new Failure(Error.Conflict(
                "barberProfile.addSalon.duplicate",
                "This salon already exists in the barber profile."));
        }

        if (isPrimary)
        {
            foreach (var existing in _salons)
            {
                existing.SetAsSecondary();
            }
        }

        _salons.Add(BarberSalon.Create(Id, salonId, isPrimary));
        MarkUpdated();

        return DomainErrors.Ok();
    }

    public UnitResult<Failure> RemoveSalon(Guid salonId)
    {
        var removed = _salons.RemoveAll(s => s.SalonId == salonId);

        if (removed == 0)
        {
            return new Failure(Error.NotFound(
                "barberProfile.removeSalon.notFound",
                DomainMessages.BARBER_NOT_IN_SALON,
                salonId));
        }

        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Назначает основной салон. У профиля одновременно может быть только один основной салон.
    /// </summary>
    public UnitResult<Failure> SetPrimarySalon(Guid salonId)
    {
        if (_salons.All(s => s.SalonId != salonId))
        {
            return new Failure(Error.NotFound(
                "barberProfile.setPrimarySalon.notFound",
                DomainMessages.BARBER_NOT_IN_SALON,
                salonId));
        }

        foreach (var salon in _salons)
        {
            if (salon.SalonId == salonId)
            {
                salon.SetAsPrimary();
            }
            else
            {
                salon.SetAsSecondary();
            }
        }

        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Находит салон барбера по идентификатору салона — точка входа для работы с расписанием.
    /// </summary>
    public Result<BarberSalon, Failure> FindSalon(Guid salonId)
    {
        var salon = _salons.FirstOrDefault(s => s.SalonId == salonId);

        if (salon is null)
        {
            return new Failure(Error.NotFound(
                FIND_SALON_NOT_FOUND,
                DomainMessages.BARBER_NOT_IN_SALON,
                salonId));
        }

        return salon;
    }

    /// <summary>
    /// Добавляет услугу барбера. Дубликат определяется по <c>HairServiceId</c>.
    /// </summary>
    /// <remarks>
    /// Строка услуги живёт до конца жизни профиля: «удаление» — это
    /// <see cref="DeactivateService"/>, а повторное добавление той же услуги реактивирует
    /// существующую строку и перезаписывает цену и длительность. Дубликатом считается только
    /// <b>активная</b> строка; выключенная — это та же услуга, которую возвращают в прайс.
    /// <para>
    /// Валидация цены и длительности идёт до <c>Activate()</c>: при ошибке строка обязана
    /// остаться выключенной, иначе агрегат останется в противоречии с ответом клиенту.
    /// </para>
    /// </remarks>
    public UnitResult<Failure> AddService(
        Guid hairServiceId,
        decimal price,
        int durationMinutes)
    {
        var existing = _services.FirstOrDefault(s => s.HairServiceId == hairServiceId);

        if (existing is not null)
        {
            if (existing.IsActive)
            {
                return new Failure(Error.Conflict(
                    "barberProfile.addService.duplicate",
                    "This service already exists in the barber profile."));
            }

            var priceUpdated = existing.UpdatePrice(price);
            if (priceUpdated.IsFailure)
            {
                return priceUpdated.Error;
            }

            var durationUpdated = existing.UpdateDuration(durationMinutes);
            if (durationUpdated.IsFailure)
            {
                return durationUpdated.Error;
            }

            existing.Activate();
            MarkUpdated();

            return DomainErrors.Ok();
        }

        var errors = DomainErrors.Collect();

        if (price < 0)
        {
            errors.Add(Error.Validation(
                "barberProfile.addService.price",
                DomainMessages.PRICE_NEGATIVE,
                nameof(price)));
        }

        if (durationMinutes < Constants.MIN_DURATION_MINUTES ||
            durationMinutes > Constants.MAX_DURATION_MINUTES)
        {
            errors.Add(Error.Validation(
                "barberProfile.addService.duration",
                $"""
                 Duration must be between {Constants.MIN_DURATION_MINUTES} 
                 and {Constants.MAX_DURATION_MINUTES} minutes.
                 """,
                nameof(durationMinutes)));
        }

        if (errors.Count != 0)
        {
            return new Failure(errors);
        }

        _services.Add(BarberService.Create(Id, hairServiceId, price, durationMinutes));
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Меняет цену и длительность уже добавленной услуги — активной или выключенной.
    /// </summary>
    /// <remarks>
    /// Отдельный метод, чтобы правка прайса не проходила парой «скрыть и добавить заново»:
    /// скрытие меняло бы состояние услуги, а повторное добавление — историю. Неизвестный
    /// <paramref name="hairServiceId"/> — <c>barberProfile.updateService.notFound</c>.
    /// </remarks>
    public UnitResult<Failure> UpdateService(
        Guid hairServiceId,
        decimal price,
        int durationMinutes)
    {
        var service = _services.FirstOrDefault(s => s.HairServiceId == hairServiceId);

        if (service is null)
        {
            return new Failure(Error.NotFound(
                "barberProfile.updateService.notFound",
                "The barber does not provide this service.",
                hairServiceId));
        }

        var priceUpdated = service.UpdatePrice(price);
        if (priceUpdated.IsFailure)
        {
            return priceUpdated.Error;
        }

        var durationUpdated = service.UpdateDuration(durationMinutes);
        if (durationUpdated.IsFailure)
        {
            return durationUpdated.Error;
        }

        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Скрывает услугу из прайса: строка остаётся в агрегате и в БД.
    /// </summary>
    /// <remarks>
    /// Физическое удаление строки <c>barber_services</c> выкидывало бы сделанные на неё брони
    /// из списков клиента, барбера и админки: те строятся внутренними join'ами
    /// <c>bookings → barber_services → hair_services</c>. Поэтому «удаление» — это
    /// <c>IsActive = false</c>. Повторный вызов идемпотентен: уже выключенная строка — успех.
    /// </remarks>
    public UnitResult<Failure> DeactivateService(Guid hairServiceId)
    {
        var service = _services.FirstOrDefault(s => s.HairServiceId == hairServiceId);

        if (service is null)
        {
            return new Failure(Error.NotFound(
                "barberProfile.removeService.notFound",
                "The barber does not provide this service.",
                hairServiceId));
        }

        service.Deactivate();
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Добавляет специализацию. Дубликат определяется по <c>SpecializationId</c>.
    /// </summary>
    public UnitResult<Failure> AddSpecialization(Guid specializationId)
    {
        if (_barberSpecializations.Any(s => s.SpecializationId == specializationId))
        {
            return new Failure(Error.Conflict(
                "barberProfile.addSpecialization.duplicate",
                "This specialization already exists in the barber profile."));
        }

        _barberSpecializations.Add(BarberSpecialization.Create(Id, specializationId));
        MarkUpdated();

        return DomainErrors.Ok();
    }

    public UnitResult<Failure> RemoveSpecialization(Guid specializationId)
    {
        var removed = _barberSpecializations.RemoveAll(
            s => s.SpecializationId == specializationId);

        if (removed == 0)
        {
            return new Failure(Error.NotFound(
                "barberProfile.removeSpecialization.notFound",
                "The barber specialization was not found.",
                specializationId));
        }

        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Добавляет нерабочий период (отпуск). Интервалы отпусков не пересекаются.
    /// </summary>
    public UnitResult<Failure> AddTimeOff(
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        string? reason = null)
    {
        if (endAt <= startAt)
        {
            return new Failure(Error.Validation(
                "barberProfile.addTimeOff.period",
                "Time off end must be after its start.",
                nameof(endAt)));
        }

        if (reason is { Length: > Constants.MAX_SCHEDULE_REASON_LENGTH })
        {
            return new Failure(Error.Validation(
                "barberProfile.addTimeOff.reasonTooLong",
                $"Time off reason cannot be longer than {Constants.MAX_SCHEDULE_REASON_LENGTH} characters.",
                nameof(reason)));
        }

        if (_timeOffs.Any(t => t.Overlaps(startAt, endAt)))
        {
            return new Failure(Error.Conflict(
                "barberProfile.addTimeOff.overlap",
                "This time off period overlaps with an existing one."));
        }

        _timeOffs.Add(TimeOff.Create(Id, startAt, endAt, reason));
        MarkUpdated();

        return DomainErrors.Ok();
    }

    public UnitResult<Failure> RemoveTimeOff(Guid timeOffId)
        => RemoveChild(
            _timeOffs,
            timeOffId,
            "barberProfile.removeTimeOff.notFound",
            "The barber time off was not found.");

    /// <summary>
    /// Следующий порядковый номер фотографии: <c>0</c> для первой, иначе максимум + 1.
    /// </summary>
    /// <remarks>
    /// Считается по максимуму, а не по количеству: строки, сохранённые со старым порядком
    /// (нули у всех фотографий), не дают дублей, а новая фотография встаёт в конец.
    /// </remarks>
    private int NextSortOrder()
        => _portfolioPhotos.Count == 0
            ? 0
            : _portfolioPhotos.Max(photo => photo.SortOrder) + 1;

    /// <summary>
    /// Проверяет, что список — это ровно все фотографии профиля, каждая один раз.
    /// </summary>
    private bool IsCompletePhotoOrder(IReadOnlyList<Guid>? photoIds)
    {
        if (photoIds is null || photoIds.Count != _portfolioPhotos.Count)
        {
            return false;
        }

        var distinctIds = new HashSet<Guid>(photoIds);

        return distinctIds.Count == photoIds.Count
               && _portfolioPhotos.All(photo => distinctIds.Contains(photo.Id));
    }

    private static Result<(DisplayName, YearsOfExperience), Failure> ValidateInput(
        string displayName,
        int yearsOfExperience,
        IEnumerable<Language>? languages,
        IEnumerable<PaymentMethod>? paymentMethods,
        int? bufferMinutes,
        string? bio,
        string? latePolicy,
        string? telegramUsername,
        string? maxUsername,
        string maxUsernameCode,
        string? usernameRequiredCode,
        TelegramUsername? currentTelegramUsername,
        MaxUsername? currentMaxUsername,
        out TelegramUsername? parsedTelegramUsername,
        out MaxUsername? parsedMaxUsername)
    {
        var errors = DomainErrors.Collect();

        var telegramUsernameError = TelegramUsername.Validate(
            telegramUsername,
            "barberProfile.telegramUsername",
            nameof(telegramUsername),
            out parsedTelegramUsername);
        if (telegramUsernameError is not null)
        {
            errors.Add(telegramUsernameError);
        }

        var maxUsernameError = MaxUsername.Validate(
            maxUsername,
            maxUsernameCode,
            nameof(maxUsername),
            out parsedMaxUsername);
        if (maxUsernameError is not null)
        {
            errors.Add(maxUsernameError);
        }

        // Требование «ровно одно имя» проверяется по итоговому состоянию после слияния. Если формат
        // присланного имени неверен, итоговое значение не определено — ошибку формата
        // уже дал разбор выше. Создание передаёт usernameRequiredCode = null и остаётся
        // необязательным.
        if (usernameRequiredCode is not null
            && telegramUsernameError is null
            && maxUsernameError is null)
        {
            var finalTelegramUsername = telegramUsername is not null
                ? parsedTelegramUsername
                : currentTelegramUsername;
            var finalMaxUsername = maxUsername is not null
                ? parsedMaxUsername
                : currentMaxUsername;
            var usernameRuleError = MessengerUsernames.ExactlyOneError(
                usernameRequiredCode,
                finalTelegramUsername,
                finalMaxUsername);
            if (usernameRuleError is not null)
            {
                errors.Add(usernameRuleError);
            }
        }

        var displayNameResult = DisplayName.Create(displayName);
        if (displayNameResult.IsFailure)
        {
            errors.Add(displayNameResult.Error);
        }

        var yearsOfExperienceResult = YearsOfExperience.Create(yearsOfExperience);
        if (yearsOfExperienceResult.IsFailure)
        {
            errors.Add(yearsOfExperienceResult.Error);
        }

        if (ValidateBufferMinutes(bufferMinutes) is { } bufferError)
        {
            errors.Add(bufferError);
        }

        if (bio is { Length: > Constants.MAX_TEXT_LENGTH })
        {
            errors.Add(Error.Validation(
                BIO_TOO_LONG_CODE,
                $"Barber bio cannot be longer than {Constants.MAX_TEXT_LENGTH} characters.",
                nameof(bio)));
        }

        if (latePolicy is { Length: > Constants.MAX_LATE_POLICY_LENGTH })
        {
            errors.Add(Error.Validation(
                LATE_POLICY_TOO_LONG_CODE,
                $"Late policy cannot be longer than {Constants.MAX_LATE_POLICY_LENGTH} characters.",
                nameof(latePolicy)));
        }

        CollectUnknownEnumErrors(
            errors,
            languages,
            "barberProfile.languages.unknown",
            "languages",
            "language");
        CollectUnknownEnumErrors(
            errors,
            paymentMethods,
            "barberProfile.paymentMethods.unknown",
            "paymentMethods",
            "payment method");

        if (errors.Count != 0)
        {
            return new Failure(errors);
        }

        return (displayNameResult.Value, yearsOfExperienceResult.Value);
    }

    /// <summary>
    /// Проверяет перерыв между клиентами. <c>null</c> — «не менять», это не ошибка.
    /// </summary>
    /// <remarks>
    /// Диапазон берётся из доменных констант, а не из схемы: 0 — «перерыва нет»,
    /// 60 — верхняя граница, которую ещё можно объяснить одним часом.
    /// </remarks>
    private static Error? ValidateBufferMinutes(int? bufferMinutes)
        => bufferMinutes is { } value
           && (value < Constants.MIN_BUFFER_MINUTES || value > Constants.MAX_BUFFER_MINUTES)
            ? Error.Validation(
                "barberProfile.bufferMinutes.range",
                $"Buffer must be between {Constants.MIN_BUFFER_MINUTES} and {Constants.MAX_BUFFER_MINUTES} minutes.",
                nameof(bufferMinutes))
            : null;

    /// <summary>
    /// Добавляет ошибку на каждое значение перечисления, которого нет в определении типа.
    /// <c>null</c>-коллекция допустима: у неё есть собственное значение по умолчанию
    /// (<see cref="Create"/> подставляет <see cref="Language.Ru"/> для языков и пустой список
    /// для способов оплаты), а пустая коллекция допустима всегда.
    /// </summary>
    private static void CollectUnknownEnumErrors<TEnum>(
        List<Error> errors,
        IEnumerable<TEnum>? values,
        string errorCode,
        string invalidField,
        string valueName)
        where TEnum : struct, Enum
    {
        if (values is null)
        {
            return;
        }

        foreach (var value in values)
        {
            if (!Enum.IsDefined(value))
            {
                errors.Add(Error.Validation(
                    errorCode,
                    $"Unknown {valueName} value {Convert.ToInt32(value, CultureInfo.InvariantCulture)}.",
                    invalidField));
            }
        }
    }

    /// <summary>
    /// Нормализует дополнительные услуги: обрезает пробелы, отбрасывает пустые строки
    /// и схлопывает повторы без учёта регистра. Порядок первого вхождения сохраняется.
    /// </summary>
    /// <remarks>
    /// Пустое значение не является ошибкой: список необязательный, а <c>null</c>
    /// и пустая коллекция означают одно и то же — «дополнительных услуг нет».
    /// </remarks>
    private static List<string> NormalizeAdditionalServices(IEnumerable<string>? values)
    {
        var normalized = new List<string>();

        if (values is null)
        {
            return normalized;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            var trimmed = value.Trim();

            if (seen.Add(trimmed))
            {
                normalized.Add(trimmed);
            }
        }

        return normalized;
    }

    /// <summary>
    /// Полная замена содержимого коллекции: <c>Clear()</c> перед <c>AddRange()</c>.
    /// </summary>
    private static void Replace<T>(List<T> target, IEnumerable<T>? source)
    {
        target.Clear();

        if (source is not null)
        {
            target.AddRange(source);
        }
    }

    private UnitResult<Failure> RemoveChild<T>(
        List<T> collection,
        Guid entityId,
        string errorCode,
        string errorMessage) where T : Entity
    {
        var removed = collection.RemoveAll(e => e.Id == entityId);

        if (removed == 0)
        {
            return new Failure(Error.NotFound(errorCode, errorMessage, entityId));
        }

        MarkUpdated();

        return DomainErrors.Ok();
    }
}
