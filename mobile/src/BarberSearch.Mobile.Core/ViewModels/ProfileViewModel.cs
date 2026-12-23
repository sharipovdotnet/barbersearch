using System.Net;
using BarberSearch.Contracts.Admin;
using BarberSearch.Contracts.BarberRequests;
using BarberSearch.Contracts.BarberRequests.GetMyBarberRequest;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.BarberRequests;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Api.Auth;
using BarberSearch.Mobile.Core.Api.BarberRequests;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Media;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Push;
using BarberSearch.Mobile.Core.Sync;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Вкладка «Профиль»: форма входа без сессии и хаб аккаунта с сессией.
/// </summary>
/// <remarks>
/// <para>
/// Отдельной страницы входа нет: пока сессии нет, на экране форма, после входа — карточка
/// личности и переходы в разделы («Личные данные», «Мои отзывы», «Безопасность»). Экраны
/// разделов открываются обычными страницами Shell поверх стека «Профиля», поэтому вкладка
/// остаётся единственным экраном входа. Регистрация — исключение: это отдельная страница
/// поверх того же стека, и ссылка на неё стоит под формой входа. Запрос ссылки сброса
/// пароля — вторая такая страница, и открывается она оттуда же.
/// </para>
/// <para>
/// Состояний больше, чем у других вкладок, и они не пересекаются: проверяем сессию, форма
/// входа, загрузка профиля, профиль, ошибка загрузки. Профиль читается из
/// <c>GET api/users/me</c>, а не из <c>/auth/me</c>: второй — проекция claims и источник
/// <c>userId</c> для «Записей», а имя, телефон и подтверждения меняются без перевыпуска
/// токена. Без сессии не делается ни одного запроса.
/// </para>
/// <para>
/// Повторное появление вкладки обновляет профиль тихо: уже показанные данные не стираются,
/// а ошибка тихого обновления их не убирает — из аккаунта сбой сети не выкидывает. Тексты
/// ошибок входа — дословно из веба, порядок проверок сохранён: лимит (<c>429</c>) раньше
/// кодов, <c>401</c> — после них. Английский <c>detail</c> не показывается никогда.
/// </para>
/// <para>
/// Строка «Стать мастером» — второе, независимое чтение хаба: после профиля и только для
/// клиента читается своя заявка на роль мастера. У этого чтения нет ни индикатора, ни своей
/// ошибки на экране: сбой не прячет строку и не блокирует хаб, а подробности человек увидит
/// на странице заявки — она остаётся источником правды. У профиля и заявки свои циклы
/// автоповтора, и ошибка одного не взводит повтор другого.
/// </para>
/// <para>
/// Третье состояние — запечатанная сессия: пара лежит на диске за биометрией, и
/// <see cref="TokenSession.IsAuthenticated"/> честно равен <c>false</c>. Экран показывает
/// карточку «Вы вошли как …» с кнопкой разблокировки вместо формы входа, но ни одного запроса
/// не делает: имени и email хватает из настроек, записанных при включении. Карточка, форма и
/// хаб взаимоисключающие — три блока лежат в одной ячейке сетки и не должны накладываться.
/// </para>
/// </remarks>
public sealed partial class ProfileViewModel : ObservableObject, IPinSetupOwner
{
    // Коды, которые сервер отдаёт при входе. В Contracts есть только lockedOut,
    // остальные живут в обработчиках Application и на клиенте объявлены здесь.
    private const string InvalidCredentialsCode = "auth.login.invalidCredentials";
    private const string InactiveCode = "auth.login.inactive";

    private static string InvalidCredentialsText => Loc.T("Неверный email или пароль.");
    private static string TooManyAttemptsText => Loc.T("Слишком много попыток входа. Подождите минуту и повторите.");
    private static string LockedOutText => Loc.T("Слишком много неудачных попыток. Вход временно заблокирован — попробуйте позже.");
    private static string InactiveText => Loc.T("Аккаунт деактивирован. Восстановить доступ поможет поддержка.");
    private static string SignInFailedText => Loc.T("Не удалось войти. Попробуйте ещё раз.");
    private static string NetworkText => Loc.T("Нет связи с сервером. Проверьте подключение и повторите попытку.");

    /// <summary>
    /// Заголовок ошибки загрузки профиля — дословно из веб-кабинета.
    /// </summary>
    private static string ProfileLoadFailedTitle => Loc.T("Не удалось загрузить профиль");

    /// <summary>
    /// Причина ошибки второй строкой: тот же заголовок, но с точкой, как в вебе.
    /// </summary>
    private static string ProfileLoadFailedText => Loc.T("Не удалось загрузить профиль.");

    private static string SessionExpiredText => Loc.T("Сессия истекла — войдите снова.");

    private readonly IAuthApi _authApi;
    private readonly IAccountApi _accountApi;
    private readonly IBarberRequestsApi? _barberRequestsApi;
    private readonly IAdminSummaryApi? _adminSummaryApi;
    private readonly TokenSession _session;
    private readonly IPushRegistrar _push;

    /// <summary>
    /// Чтение через локальный кэш; <c>null</c> — экран собран без него, и чтения идут прямо
    /// в API, как до среза офлайн-режима.
    /// </summary>
    /// <remarks>
    /// Необязательный параметр в конце конструктора: существующие позиционные вызовы (DI и
    /// тесты без кэша) компилируются как раньше, а их поведение и тексты не меняются.
    /// </remarks>
    private readonly IOfflineReader? _offline;

    /// <summary>
    /// Быстрый вход: запечатанная сессия и политика попыток; <c>null</c> — экран собран без
    /// него (старые вызовы без новой зависимости), карточки разблокировки тогда нет.
    /// </summary>
    private readonly QuickSignInService? _quickSignIn;

    /// <summary>
    /// Очередь неотправленных операций; <c>null</c> — экран собран без неё (старые тесты и
    /// вызовы без DI), и выход ведёт себя как до среза: ни предупреждения, ни очистки.
    /// </summary>
    /// <remarks>
    /// Необязательный параметр в конце конструктора: существующие позиционные вызовы не
    /// меняются. Очередь чистится только явным выходом после подтверждения — завершение
    /// сессии (401/отказ refresh) её не трогает, потому что не является желанием человека.
    /// </remarks>
    private readonly IOutbox? _outbox;

    /// <summary>
    /// Очистка канонического слоя текущего владельца при явном выходе; <c>null</c> — экран
    /// собран без неё (старые вызовы и тесты), и выход ведёт себя как до среза.
    /// </summary>
    /// <remarks>
    /// Необязательный параметр в конце конструктора: существующие позиционные вызовы не
    /// меняются. Очистка идёт только при явном выходе, после очереди и до очистки токена,
    /// пока владелец ещё определяется. <c>401</c>/завершение сессии её не вызывают: данные
    /// синхронизации при этом обязаны сохраниться.
    /// </remarks>
    private readonly ISyncSessionCleaner? _syncCleaner;

    /// <summary>
    /// Состояние локальных баз; <c>null</c> — экран собран без него (старые вызовы и тесты),
    /// предупреждение о недоступном офлайн-режиме тогда не показывается.
    /// </summary>
    /// <remarks>
    /// Читается локально, без сети, при входе и при каждом появлении вкладки. Состояние
    /// <see cref="LocalDataState.Ready"/> — единственное, в котором офлайн-режим доступен;
    /// остальные значения (включая <see cref="LocalDataState.Migrating"/>) показывают
    /// предупреждение, чтобы экран не обещал функцию, которой ещё нет.
    /// </remarks>
    private readonly ILocalDataInitializer? _localData;

    /// <summary>
    /// Медиа-кэш устройства; <c>null</c> — экран собран без него (старые вызовы и тесты),
    /// очистки при выходе тогда нет.
    /// </summary>
    /// <remarks>
    /// Очищается только явным выходом: <c>401</c>/истечение сессии публичные файлы кэша не
    /// трогают. Сбой очистки не отменяет выход.
    /// </remarks>
    private readonly IMediaCache? _mediaCache;

    /// <summary>
    /// Очистка пользовательского пространства локального кэша (включая слоты переноса) при
    /// явном выходе; <c>null</c> — очищать нечего.
    /// </summary>
    /// <remarks>
    /// Тот же <see cref="ISessionDataCleaner"/>, что уже вызывает <see cref="TokenSession"/>:
    /// здесь очистка идёт до снятия пары, потому что выход обязан успеть до потери владельца.
    /// <c>401</c> этот путь не использует — там кэш пользователя чистит сама сессия.
    /// </remarks>
    private readonly ISessionDataCleaner? _sessionCleaner;

    /// <summary>
    /// Планировщик фоновой синхронизации; <c>null</c> — экран собран без него.
    /// </summary>
    /// <remarks>
    /// Явный выход отменяет фоновые задачи ОС до очистки пары, чтобы воркер не проснулся под
    /// уходящим владельцем. <c>401</c> отмену делает координатор delta по событию сессии.
    /// </remarks>
    private readonly IBackgroundSyncScheduler? _backgroundSync;

    /// <summary>
    /// Вход по 4-значному коду: привязка устройства и та же политика попыток; <c>null</c> —
    /// экран собран без него, карточки кода тогда нет.
    /// </summary>
    private readonly PinSignInService? _pinSignIn;

    /// <summary>
    /// Память о том, какой быстрый вход человек включал; <c>null</c> — предложения нет.
    /// </summary>
    /// <remarks>
    /// Запись не содержит секрета и переживает «Выйти». Она не делает тумблер включённым:
    /// привязка после выхода уничтожена, и карточка предложения — единственное, что из неё
    /// следует. Сравнение идёт по <see cref="MyProfileResponse.Id"/>, чтобы чужой аккаунт
    /// на том же телефоне не получил это предложение.
    /// </remarks>
    private readonly IQuickSignInIntentStore? _quickSignInIntent;

    /// <summary>
    /// Режим из запомненного выбора, пока карточка предложения видна; <c>null</c> — не видна.
    /// </summary>
    private QuickSignInMode? _pendingRestoreMode;

    /// <summary>
    /// Четыре точки и цифровая клавиатура карточки кода.
    /// </summary>
    private readonly PinKeypad _pinKeypad;

    /// <summary>
    /// Скрывает карточку после перехода в «вышли», пока хранилище не перечитано.
    /// </summary>
    /// <remarks>
    /// <see cref="TokenSession.ClearAsync"/> стирает блоб через хранилище, но сервис держит
    /// признак «блоб есть» в памяти до следующего <see cref="QuickSignInService.RefreshAsync"/>.
    /// Без этого флага истёкшая сессия показала бы карточку привязки, которой на диске уже нет:
    /// «вышли» — это всегда форма входа, а вопрос про привязку задаётся заново в
    /// <see cref="InitializeAsync"/>.
    /// </remarks>
    private bool _suppressLockedCard;

    /// <summary>
    /// Сколько ждём снятия устройства при выходе.
    /// </summary>
    /// <remarks>
    /// Снятие идёт с Bearer и должно случиться раньше, чем logout отзовёт пару, но сбой
    /// сети не имеет права задерживать выход: пять секунд — это уже щедро для одного
    /// <c>POST</c> без тела.
    /// </remarks>
    private static readonly TimeSpan PushUnregisterTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Профиль из базы; <c>null</c>, пока он не загружен или после выхода.
    /// </summary>
    private MyProfileResponse? _profile;

    /// <summary>
    /// Идёт тихое перечитывание хаба по delta-событию: второе чтение не запускается.
    /// </summary>
    /// <remarks>
    /// Пока оно идёт, пришедшее событие только взводит один отложенный проход. Так два
    /// изменения профиля подряд не порождают параллельных запросов, а последнее состояние
    /// всё равно будет прочитано.
    /// </remarks>
    private bool _isApplyingProfileSync;

    /// <summary>
    /// За время текущего delta-перечитывания пришло ещё одно событие профиля.
    /// </summary>
    private bool _isProfileSyncPending;

    /// <summary>
    /// Идёт чтение профиля (первая загрузка, тихий повтор или delta-обновление).
    /// </summary>
    /// <remarks>
    /// Отдельный признак, а не <see cref="IsProfileLoading"/>: тихие чтения не показывают
    /// индикатор, но второй параллельный запрос по delta-событию всё равно не нужен.
    /// </remarks>
    private bool _isProfileReading;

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
    /// Цикл автоповтора чтения заявки на роль мастера — второй, независимый от профильного.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Зеркалит <see cref="_autoRetry"/>, но ничего не рисует: у строки хаба нет своей ошибки
    /// на экране. Поэтому подписки на <see cref="AutoRetryLoop.StateChanged"/> у него нет —
    /// строка «Пробуем снова…» принадлежит сбою профиля, и связывать состояния двух циклов
    /// значило бы показывать чужой повтор.
    /// </para>
    /// <para>
    /// Ошибки циклов независимы: сбой заявки не взводит чтение профиля и наоборот. Общий у
    /// них только сигнал «вкладка видна» — его и раздают <c>StartAutoRetry</c> и
    /// <c>StopAutoRetry</c>.
    /// </para>
    /// </remarks>
    private readonly AutoRetryLoop _barberRequestRetry;

    /// <summary>
    /// Вид последнего сбоя чтения заявки; <c>null</c> — сбоя нет, повторять нечего.
    /// </summary>
    /// <remarks>
    /// В отличие от <see cref="_profileFailureKind"/>, здесь <c>null</c> — не «нет ошибки»
    /// ради единообразия, а единственный признак того, что цикл заявки можно взводить:
    /// своего текста ошибки у строки нет. Сбрасывается успехом и выходом, поэтому повтор
    /// не может родиться из сбоя прошлой сессии.
    /// </remarks>
    private ApiFailureKind? _barberRequestFailureKind;

    /// <summary>
    /// Вкладка сейчас видна: цикл автоповтора работает только пока это так.
    /// </summary>
    private bool _isPageVisible;

    /// <summary>
    /// Момент сохранения показанного профиля, если он пришёл из кэша; <c>null</c> — профиль
    /// свежий либо ещё не загружен.
    /// </summary>
    private DateTimeOffset? _profileCachedAt;

    /// <summary>
    /// Момент сохранения показанной строки заявки на роль мастера, если она из кэша.
    /// </summary>
    private DateTimeOffset? _barberRequestCachedAt;

    /// <summary>
    /// Момент сохранения показанного бейджа администрирования, если сводка из кэша.
    /// </summary>
    private DateTimeOffset? _adminSummaryCachedAt;

    /// <summary>
    /// Самая ранняя метка сохранения среди реально показанных кэшированных данных; <c>null</c> —
    /// на экране только свежие данные.
    /// </summary>
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Создаёт экран профиля.
    /// </summary>
    /// <param name="authApi">Вход и выход.</param>
    /// <param name="accountApi">Профиль текущего пользователя.</param>
    /// <param name="session">Сессия — источник правды о входе.</param>
    /// <param name="push">Регистратор push: переключатель напоминаний.</param>
    /// <param name="autoRetry">
    /// Цикл автоповтора чтения профиля; <c>null</c> — собственный цикл с обычным расписанием.
    /// Параметр необязательный и стоит после обязательных, чтобы существующие позиционные
    /// вызовы (DI и тесты) не менялись.
    /// </param>
    /// <param name="barberRequestsApi">
    /// Заявка на роль мастера; <c>null</c> — второе чтение не делается. Параметр добавлен
    /// необязательным после <paramref name="autoRetry"/>: существующие вызовы без заявки
    /// собираются как раньше, а DI подставит зарегистрированный клиент.
    /// </param>
    /// <param name="barberRequestRetry">
    /// Цикл автоповтора чтения заявки; <c>null</c> — собственный цикл с обычным расписанием.
    /// Стоит последним: порядок уже существующих аргументов не меняется.
    /// </param>
    /// <param name="adminSummaryApi">
    /// Сводка очередей модерации для бейджа строки «Администрирование»; <c>null</c> — бейджа
    /// нет. Параметр добавлен необязательным в конец по той же причине, что и заявка:
    /// существующие вызовы собираются как раньше, а DI подставит зарегистрированный клиент.
    /// </param>
    /// <param name="quickSignIn">
    /// Быстрый вход по биометрии; <c>null</c> — карточки запечатанной сессии нет, и экран
    /// работает как до среза. Параметр стоит последним, чтобы прежние позиционные вызовы
    /// (DI и тесты) не менялись.
    /// </param>
    /// <param name="pinSignIn">
    /// Вход по 4-значному коду; <c>null</c> — карточки кода нет. Стоит после биометрии по той же
    /// причине: прежние вызовы остаются позиционно совместимыми.
    /// </param>
    /// <param name="quickSignInIntent">
    /// Память о выборе режима: по ней после входа по паролю показывается предложение включить
    /// быстрый вход снова. Необязательный параметр в конце: прежние вызовы не меняются.
    /// </param>
    /// <param name="offline">
    /// Чтение с переходом на локальный кэш; <c>null</c> — кэша нет, поведение экрана остаётся
    /// прежним. Стоит последним, чтобы прежние вызовы не менялись.
    /// </param>
    /// <param name="outbox">
    /// Очередь неотправленных операций; <c>null</c> — очереди нет, предупреждения и очистки
    /// при выходе нет, как до среза. Стоит последним, чтобы прежние вызовы не менялись.
    /// </param>
    /// <param name="syncCleaner">
    /// Очистка канонического слоя текущего владельца при явном выходе; <c>null</c> — очищать
    /// нечего. Стоит последним, чтобы прежние вызовы не менялись.
    /// </param>
    /// <param name="localData">
    /// Состояние локальных баз для предупреждения хаба; <c>null</c> — состояние неизвестно, и
    /// предупреждение не показывается. Необязательный параметр в конце: прежние вызовы не меняются.
    /// </param>
    /// <param name="mediaCache">
    /// Медиа-кэш устройства для очистки при явном выходе; <c>null</c> — очищать нечего.
    /// Необязательный параметр в конце: прежние вызовы не меняются.
    /// </param>
    /// <param name="sessionCleaner">
    /// Очистка пользовательского пространства локального кэша до снятия пары; <c>null</c> — нет.
    /// Необязательный параметр в конце: прежние вызовы не меняются.
    /// </param>
    /// <param name="backgroundSync">
    /// Планировщик фоновой синхронизации для отмены задач ОС при явном выходе; <c>null</c> — нет.
    /// Необязательный параметр в конце: прежние вызовы не меняются.
    /// </param>
    public ProfileViewModel(
        IAuthApi authApi,
        IAccountApi accountApi,
        TokenSession session,
        IPushRegistrar push,
        AutoRetryLoop? autoRetry = null,
        IBarberRequestsApi? barberRequestsApi = null,
        AutoRetryLoop? barberRequestRetry = null,
        IAdminSummaryApi? adminSummaryApi = null,
        QuickSignInService? quickSignIn = null,
        PinSignInService? pinSignIn = null,
        IQuickSignInIntentStore? quickSignInIntent = null,
        IOfflineReader? offline = null,
        IOutbox? outbox = null,
        ISyncSessionCleaner? syncCleaner = null,
        ILocalDataInitializer? localData = null,
        IMediaCache? mediaCache = null,
        ISessionDataCleaner? sessionCleaner = null,
        IBackgroundSyncScheduler? backgroundSync = null)
    {
        ArgumentNullException.ThrowIfNull(authApi);
        ArgumentNullException.ThrowIfNull(accountApi);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(push);

        _authApi = authApi;
        _accountApi = accountApi;
        _barberRequestsApi = barberRequestsApi;
        _adminSummaryApi = adminSummaryApi;
        _session = session;
        _push = push;
        _quickSignIn = quickSignIn;
        _pinSignIn = pinSignIn;
        _quickSignInIntent = quickSignInIntent;
        _offline = offline;
        _outbox = outbox;
        _syncCleaner = syncCleaner;
        _localData = localData;
        _mediaCache = mediaCache;
        _sessionCleaner = sessionCleaner;
        _backgroundSync = backgroundSync;

        _pinKeypad = new PinKeypad(CompletePinAsync);
        _pinKeypad.InputStarted += OnPinInputStarted;

        _autoRetry = autoRetry ?? new AutoRetryLoop();
        _autoRetry.StateChanged += OnAutoRetryStateChanged;

        _barberRequestRetry = barberRequestRetry ?? new AutoRetryLoop();
    }

    /// <summary>
    /// Нажата «Личные данные»: страница открывает экран профиля.
    /// </summary>
    public event EventHandler? EditProfileRequested;

    /// <summary>
    /// Нажаты «Мои отзывы»: страница открывает список отзывов.
    /// </summary>
    public event EventHandler? ReviewsRequested;

    /// <summary>
    /// Нажато «Избранное»: страница открывает сохранённых мастеров.
    /// </summary>
    /// <remarks>
    /// Событие, а не навигация: Core не знает о Shell. Экран живёт поверх стека «Профиля»,
    /// поэтому возврат оставляет хаб на месте — так же, как у «Моих отзывов».
    /// </remarks>
    public event EventHandler? FavoritesRequested;

    /// <summary>
    /// Нажата «Безопасность» (в том числе предупреждение о неподтверждённом email).
    /// </summary>
    public event EventHandler? SecurityRequested;

    /// <summary>
    /// Нажато «Задать код» в предложении восстановить быстрый вход: страница открывает
    /// задание кода, передавая ей этот экземпляр владельцем.
    /// </summary>
    /// <remarks>
    /// Событие, а не навигация: Core не знает про Shell. После успеха страница закрывается, а
    /// этот же экземпляр уже погасил предложение — возврат не ждёт повторного чтения.
    /// </remarks>
    public event EventHandler? PinSetupRequested;

    /// <summary>
    /// Нажата «Зарегистрироваться» под формой входа: страница открывает экран регистрации.
    /// </summary>
    public event EventHandler? RegisterRequested;

    /// <summary>
    /// Нажата «Забыли пароль?» под формой входа: страница открывает запрос ссылки сброса.
    /// </summary>
    /// <remarks>
    /// Сама ссылка из письма ведёт на веб-страницу сброса: приложение её не открывает и
    /// новый пароль не принимает — так же, как подтверждение email и смену адреса.
    /// </remarks>
    public event EventHandler? ForgotPasswordRequested;

    /// <summary>
    /// Нажата строка «Стать мастером»: страница открывает экран заявки.
    /// </summary>
    /// <remarks>
    /// Событие, а не навигация: Core не знает о Shell. Страница заявки живёт поверх стека
    /// «Профиля», поэтому возврат оставляет хаб на месте — так же, как у «Личных данных».
    /// </remarks>
    public event EventHandler? BarberRequestRequested;

    /// <summary>
    /// Нажата строка «Администрирование»: страница открывает хаб очередей модерации.
    /// </summary>
    /// <remarks>
    /// Событие, а не навигация: Core не знает о Shell. Хаб живёт поверх стека «Профиля»,
    /// поэтому возврат оставляет вкладку и загруженный профиль на месте.
    /// </remarks>
    public event EventHandler? AdminRequested;

    /// <summary>
    /// Нажата строка «Кабинет мастера»: страница открывает кабинет.
    /// </summary>
    /// <remarks>
    /// Кабинет — не вкладка, а страница поверх стека «Профиля», как администрирование:
    /// роль мастера редкая, и пятая вкладка занимала бы место у всех остальных. Событие,
    /// а не навигация: Core не знает о Shell.
    /// </remarks>
    public event EventHandler? BarberCabinetRequested;

    /// <summary>
    /// Нажата строка «Есть изменения, которые требуют решения»: страница открывает список
    /// конфликтов.
    /// </summary>
    /// <remarks>
    /// Событие, а не навигация: Core не знает о Shell. Список и сравнение живут поверх стека
    /// «Профиля», поэтому возврат оставляет хаб и загруженный профиль на месте.
    /// </remarks>
    public event EventHandler? ConflictsRequested;

    /// <summary>
    /// Нажата строка «Офлайн-режим»: страница открывает экран состояния локальных данных.
    /// </summary>
    /// <remarks>
    /// Событие, а не навигация: Core не знает о Shell. Экран диагностики живёт поверх стека
    /// «Профиля», поэтому возврат оставляет хаб и загруженный профиль на месте. Строка доступна
    /// только после входа: без сессии офлайн-режим нечего настраивать.
    /// </remarks>
    public event EventHandler? OfflineStatusRequested;

    /// <summary>
    /// Роль из профиля — мастер: строка «Кабинет мастера» видна.
    /// </summary>
    /// <remarks>
    /// Строка видна и мастеру без привязанного профиля: кабинет сам объяснит, что профиль
    /// ещё не создан, и предложит онбординг. Прятать вход из-за отсутствия профиля значило бы
    /// оставить нового мастера без единственного пути к его созданию.
    /// </remarks>
    [ObservableProperty]
    private bool _isBarber;

    /// <summary>
    /// Нажатие на строку «Кабинет мастера» принято: строка показывает индикатор, пока Shell
    /// не откроет кабинет.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Создание страницы кабинета занимает заметное время (около двух секунд), и без этого
    /// признака строка оставалась бы прежней: человек считал бы, что нажатие не засчитано,
    /// и жал снова. Индикатор подтверждает тап и закрывает второй переход.
    /// </para>
    /// <para>
    /// Флаг живёт только на время перехода: страница ставит его перед навигацией и снимает
    /// в <c>finally</c>, поэтому сбой навигации или возврат на вкладку не оставляют строку
    /// вращающейся. Своего тайм-аута нет — навигация конечна.
    /// </para>
    /// </remarks>
    [ObservableProperty]
    private bool _isCabinetOpening;

    /// <summary>
    /// Нажатие на строку «Администрирование» принято: строка показывает индикатор, пока Shell
    /// не откроет хаб администратора.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Создание страницы хаба занимает заметное время, и без этого признака строка оставалась бы
    /// прежней: человек считал бы, что нажатие не засчитано, и жал снова. Индикатор подтверждает
    /// тап и закрывает второй переход.
    /// </para>
    /// <para>
    /// Флаг живёт только на время перехода: страница ставит его перед навигацией и снимает
    /// в <c>finally</c>, поэтому сбой навигации или возврат на вкладку не оставляют строку
    /// вращающейся. Своего тайм-аута нет — навигация конечна.
    /// </para>
    /// </remarks>
    [ObservableProperty]
    private bool _isAdminOpening;

    /// <summary>
    /// Роль из профиля — администратор: строка администрирования видна.
    /// </summary>
    /// <remarks>
    /// Проверка роли на клиенте — только удобство: действия всё равно закрыты политикой
    /// <c>AdminOnly</c> на сервере, а сам хаб покажет отказ, если роль успели снять.
    /// </remarks>
    [ObservableProperty]
    private bool _isAdmin;

    /// <summary>
    /// Сколько всего ждёт решения администратора.
    /// </summary>
    /// <remarks>
    /// Сумма очередей из сводки — только для бейджа строки. Числа считает сервер
    /// (<c>GET api/admin/summary</c>), клиент их не пересчитывает: разбивка по разделам
    /// видна в самом хабе, а здесь нужно одно число «сколько накопилось».
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAdminPending))]
    [NotifyPropertyChangedFor(nameof(AdminPendingText))]
    [NotifyPropertyChangedFor(nameof(AdminDescription))]
    private int _adminPendingCount;

    /// <summary>
    /// Есть ли что показывать бейджем: при нуле бейджа нет.
    /// </summary>
    public bool HasAdminPending => AdminPendingCount > 0;

    /// <summary>
    /// Подпись бейджа: до 99 цифрами, дальше «99+».
    /// </summary>
    public string AdminPendingText => AdminText.BadgeCount(AdminPendingCount);

    /// <summary>
    /// Имя строки для скринридера: число ждущих входит в него словами.
    /// </summary>
    /// <remarks>
    /// Цифра в кружке — сосед названия, а не его часть, поэтому без этой строки скринридер
    /// прочитал бы только «Администрирование» и не сказал бы, что там что-то ждёт.
    /// </remarks>
    public string AdminDescription => HasAdminPending
        ? Loc.T("Администрирование, ждёт решения: {0}", AdminPendingCount)
        : Loc.T("Администрирование");

    /// <summary>
    /// Идёт проверка сессии при открытии экрана.
    /// </summary>
    /// <remarks>
    /// Стартует взведённым: до первой загрузки на экране должен быть индикатор, а не форма
    /// входа, которая через мгновение исчезнет.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFormVisible))]
    [NotifyPropertyChangedFor(nameof(IsProfileVisible))]
    [NotifyPropertyChangedFor(nameof(IsLockedVisible))]
    [NotifyPropertyChangedFor(nameof(IsPinLockVisible))]
    [NotifyPropertyChangedFor(nameof(IsBiometricLockVisible))]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    [NotifyPropertyChangedFor(nameof(ShowProfileLoading))]
    [NotifyPropertyChangedFor(nameof(ShowProfileError))]
    private bool _isLoading = true;

    /// <summary>
    /// Показывать ли аккаунт вместо формы входа.
    /// </summary>
    /// <remarks>
    /// <c>true</c> только когда пара есть и сервер её принял — хотя бы одним ответом.
    /// Пара в хранилище без подтверждения — ещё не повод показывать аккаунт: email
    /// показывать нечем, а врать пустой строкой хуже, чем попросить войти.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFormVisible))]
    [NotifyPropertyChangedFor(nameof(IsProfileVisible))]
    [NotifyPropertyChangedFor(nameof(IsLockedVisible))]
    [NotifyPropertyChangedFor(nameof(IsPinLockVisible))]
    [NotifyPropertyChangedFor(nameof(IsBiometricLockVisible))]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    [NotifyPropertyChangedFor(nameof(ShowProfileLoading))]
    [NotifyPropertyChangedFor(nameof(ShowProfileError))]
    [NotifyPropertyChangedFor(nameof(IsOfflineModeAvailable))]
    private bool _isAuthenticated;

    /// <summary>
    /// Идёт чтение профиля.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProfileVisible))]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    [NotifyPropertyChangedFor(nameof(ShowProfileLoading))]
    [NotifyPropertyChangedFor(nameof(ShowProfileError))]
    private bool _isProfileLoading;

    /// <summary>
    /// Ошибка чтения профиля; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfileError))]
    [NotifyPropertyChangedFor(nameof(ShowProfileError))]
    private string? _profileError;

    /// <summary>
    /// Идёт вход: кнопка называется «Входим…» и заблокирована.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoginButtonText))]
    [NotifyPropertyChangedFor(nameof(IsFormEnabled))]
    private bool _isSigningIn;

    /// <summary>
    /// Идёт выход: кнопка называется «Выходим…» и заблокирована.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogoutButtonText))]
    private bool _isSigningOut;

    /// <summary>
    /// Идёт подтверждение личности для разблокировки: кнопка называется «Проверяем…».
    /// </summary>
    /// <remarks>
    /// Пока системный диалог открыт, карточка остаётся на экране, кнопка неактивна, а
    /// «Войти по паролю» не должна стирать блоб под работающим диалогом.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnlockButtonText))]
    [NotifyPropertyChangedFor(nameof(IsQuickSignInActionEnabled))]
    [NotifyPropertyChangedFor(nameof(PinStatusText))]
    [NotifyPropertyChangedFor(nameof(HasPinStatus))]
    private bool _isUnlocking;

    /// <summary>
    /// Строка ошибки под кнопкой разблокировки: приходит из сервиса после неудачной попытки.
    /// </summary>
    /// <remarks>
    /// Стирается в начале каждой попытки и при выборе пароля: отказ прошлого раза не должен
    /// висеть над новым. На третьей неудаче карточка исчезает, поэтому текст переезжает на
    /// форму входа — в <see cref="SignInNoticeText"/>.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLockError))]
    private string? _lockErrorText;

    /// <summary>
    /// Почему платформа сейчас не может подтвердить личность; пусто — кнопка доступна.
    /// </summary>
    /// <remarks>
    /// Биометрия снята или ключ мёртв, а блоб ещё на месте: кнопка разблокировки обречена,
    /// поэтому вместо неё карточка объясняет причину и оставляет «Войти по паролю».
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnlockButtonVisible))]
    [NotifyPropertyChangedFor(nameof(HasLockedUnavailable))]
    private string _lockedUnavailableText = string.Empty;

    /// <summary>
    /// Объяснение на форме входа: привязка отключена после трёх попыток или мёртвый ключ.
    /// </summary>
    /// <remarks>
    /// Отдельная строка, а не <see cref="ErrorMessage"/>: это не отказ входа по паролю, а
    /// причина, по которой пароль теперь единственный путь.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSignInNotice))]
    private string? _signInNoticeText;

    /// <summary>
    /// Видна карточка «включите быстрый вход снова» после входа по паролю.
    /// </summary>
    /// <remarks>
    /// Карточка не включает режим и не трогает тумблер «Безопасности»: привязки после выхода
    /// нет, и показывать «включено» было бы ложью. Она только предлагает одно нажатие — системный
    /// диалог для биометрии или страницу задания кода для PIN.
    /// </remarks>
    [ObservableProperty]
    private bool _showQuickSignInRestoreOffer;

    /// <summary>
    /// Почему восстановить быстрый вход не удалось; <c>null</c> — ошибки нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuickSignInRestoreError))]
    private string? _quickSignInRestoreError;

    /// <summary>
    /// Идёт системный диалог включения биометрии: кнопка предложения неактивна.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestoreQuickSignIn))]
    [NotifyPropertyChangedFor(nameof(QuickSignInRestoreActionText))]
    private bool _isRestoringQuickSignIn;

    /// <summary>
    /// Есть ли ошибка предложения: строка под текстом.
    /// </summary>
    public bool HasQuickSignInRestoreError => !string.IsNullOrEmpty(QuickSignInRestoreError);

    /// <summary>
    /// Можно ли нажать кнопку предложения.
    /// </summary>
    public bool CanRestoreQuickSignIn => !IsRestoringQuickSignIn;

    /// <summary>
    /// Заголовок предложения: биометрия или код.
    /// </summary>
    public string QuickSignInRestoreTitle => _pendingRestoreMode == QuickSignInMode.Pin
        ? PinSignInText.RestoreTitle
        : QuickSignInText.RestoreTitle;

    /// <summary>
    /// Текст предложения с названием телефона или режима.
    /// </summary>
    public string QuickSignInRestoreText => _pendingRestoreMode == QuickSignInMode.Pin
        ? PinSignInText.RestoreOffer
        : QuickSignInText.RestoreOffer(_quickSignIn?.Biometry ?? BiometryKind.Unknown);

    /// <summary>
    /// Подпись кнопки предложения: «Включить» или «Задать код».
    /// </summary>
    public string QuickSignInRestoreActionText => _pendingRestoreMode == QuickSignInMode.Pin
        ? PinSignInText.RestoreAction
        : IsRestoringQuickSignIn
            ? QuickSignInText.RestoreBusy
            : QuickSignInText.RestoreAction;

    /// <summary>
    /// Включён ли сейчас хоть один быстрый вход: по этому признаку «Выйти» предупреждает,
    /// что привязка будет отключена.
    /// </summary>
    /// <remarks>
    /// Читается флаг сервиса, а не наличие блоба: к моменту нажатия «Выйти» сессия открыта, и
    /// для предупреждения достаточно самого намерения. После выхода флаг станет <c>false</c>,
    /// и повторный диалог не появится.
    /// </remarks>
    public bool HasQuickSignInBinding =>
        _quickSignIn?.IsEnabled == true || _pinSignIn?.IsEnabled == true;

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
    /// Введённый email.
    /// </summary>
    [ObservableProperty]
    private string _email = string.Empty;

    /// <summary>
    /// Введённый пароль; стирается сразу после успешного входа.
    /// </summary>
    [ObservableProperty]
    private string _password = string.Empty;

    /// <summary>
    /// Email вошедшего пользователя: из профиля либо из формы, пока профиль не ответил.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProfileVisible))]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    [NotifyPropertyChangedFor(nameof(ShowProfileLoading))]
    [NotifyPropertyChangedFor(nameof(ShowProfileError))]
    private string? _profileEmail;

    /// <summary>
    /// Имя и фамилия для шапки хаба.
    /// </summary>
    [ObservableProperty]
    private string _displayName = string.Empty;

    /// <summary>
    /// Инициалы для круглой подписи вместо аватара.
    /// </summary>
    [ObservableProperty]
    private string _initials = string.Empty;

    /// <summary>
    /// Русская подпись роли: «Клиент», «Мастер», «Администратор».
    /// </summary>
    [ObservableProperty]
    private string _roleText = string.Empty;

    /// <summary>
    /// Статус подтверждения email: «Адрес подтверждён.» или «Адрес не подтверждён.».
    /// </summary>
    [ObservableProperty]
    private string _emailStatusText = string.Empty;

    /// <summary>
    /// Подтверждён ли адрес; <c>false</c> до загрузки профиля.
    /// </summary>
    [ObservableProperty]
    private bool _isEmailVerified;

    /// <summary>
    /// Видна ли строка «Стать мастером»: профиль загружен и роль — клиент.
    /// </summary>
    /// <remarks>
    /// Строка обещает действие, которое сервер разрешает только клиенту: мастеру и
    /// администратору <c>POST api/barber-requests</c> ответил бы <c>403</c>. Поэтому чужая
    /// роль не просто прячет строку — заявка для неё и не читается. Пересчитывается там,
    /// где применяется профиль, и гаснет при выходе.
    /// </remarks>
    [ObservableProperty]
    private bool _canRequestBarberRole;

    /// <summary>
    /// Заголовок строки: состояние заявки, а без заявки — приглашение.
    /// </summary>
    /// <remarks>
    /// Второй строки у карточки нет: статус читается одним взглядом, а подробности живут на
    /// странице заявки. Заголовок — единственное, что меняет тихое чтение, и сбой чтения его
    /// не трогает: «Стать мастером» остаётся входом в заявку, даже когда сеть упала.
    /// </remarks>
    [ObservableProperty]
    private string _barberRequestTitle = Loc.T("Стать мастером");

    /// <summary>
    /// Текст ошибки для пользователя; <c>null</c>, когда ошибки нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    /// <summary>
    /// Есть ли ошибка, которую надо показать.
    /// </summary>
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>
    /// Настроен ли push: строка «Присылать напоминания» видна только тогда.
    /// </summary>
    /// <remarks>
    /// Без <c>push.json</c> приложение не показывает ни переключателя, ни разрешений: обещать
    /// настройку, которой нет, хуже, чем не показывать её вовсе.
    /// </remarks>
    public bool IsPushConfigured => _push.IsConfigured;

    /// <summary>
    /// Переключатель «Присылать напоминания».
    /// </summary>
    /// <remarks>
    /// Значение — выбор человека, а не фактическая доставка: при запрещённом разрешении
    /// переключатель остаётся включённым, а <see cref="NotificationsStatusText"/> объясняет,
    /// что именно нужно разрешить.
    /// </remarks>
    [ObservableProperty]
    private bool _notificationsEnabled;

    /// <summary>
    /// Подсказка под переключателем: почему напоминания не придут.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotificationsStatus))]
    private string _notificationsStatusText = string.Empty;

    /// <summary>
    /// Показывать ли «Открыть настройки»: только когда разрешение запрещено.
    /// </summary>
    [ObservableProperty]
    private bool _showNotificationSettings;

    /// <summary>
    /// Есть ли подсказка о состоянии уведомлений.
    /// </summary>
    public bool HasNotificationsStatus => !string.IsNullOrEmpty(NotificationsStatusText);

    /// <summary>
    /// Видна ли карточка быстрого входа: вход есть, но пара закрыта биометрией или кодом.
    /// </summary>
    /// <remarks>
    /// Взаимоисключающе с формой и хабом. Проверка <see cref="_suppressLockedCard"/> закрывает
    /// окно сразу после выхода: хранилище уже стёрло блоб, а сервис узнает об этом только на
    /// следующей <see cref="InitializeAsync"/>.
    /// </remarks>
    public bool IsLockedVisible => !_suppressLockedCard
        && (_quickSignIn?.HasSealedSession == true || _pinSignIn?.HasBinding == true)
        && !IsAuthenticated
        && !IsLoading;

    /// <summary>
    /// Видна ли карточка входа по коду: привязка кода главнее биометрии.
    /// </summary>
    /// <remarks>
    /// Мусорное «оба режима включены» разрешается в пользу кода: <c>RefreshAsync</c> сервисов
    /// его вычищает, а до этого карточка не должна показывать биометрию, блоб которой в режиме
    /// кода нечем открыть.
    /// </remarks>
    public bool IsPinLockVisible => !_suppressLockedCard
        && _pinSignIn?.HasBinding == true
        && !IsAuthenticated
        && !IsLoading;

    /// <summary>
    /// Видна ли карточка биометрии: запечатанная сессия и никакого кода.
    /// </summary>
    public bool IsBiometricLockVisible => IsLockedVisible && !IsPinLockVisible;

    /// <summary>
    /// Четыре точки и цифровая клавиатура карточки кода; ввод — не <c>Entry</c>.
    /// </summary>
    public PinKeypad Keypad => _pinKeypad;

    /// <summary>
    /// Инициалы карточки кода: имя из настроек, а без него — email.
    /// </summary>
    public string PinInitials => BarberText.Initials(PinHint ?? string.Empty);

    /// <summary>
    /// Подпись карточки кода: имя и email взяты при включении, не из сети.
    /// </summary>
    public string PinSignedInAs => PinHint is { } hint && !string.IsNullOrWhiteSpace(hint)
        ? PinSignInText.SignedInAs(hint)
        : string.Empty;

    /// <summary>
    /// Строка ошибки под клавиатурой: остаток попыток, сеть или <c>429</c>.
    /// </summary>
    /// <remarks>
    /// Текст берётся у сервиса: остаток попыток посчитал сервер, а экран его не дублирует.
    /// На третьей неудаче карточка исчезает, и причина переезжает на форму входа —
    /// в <see cref="SignInNoticeText"/>.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinStatusText))]
    [NotifyPropertyChangedFor(nameof(HasPinStatus))]
    private string? _pinErrorText;

    /// <summary>
    /// Имя либо email из настроек кода.
    /// </summary>
    private string? PinHint => _pinSignIn?.HintName ?? _pinSignIn?.HintEmail;

    /// <summary>
    /// Что показать под клавиатурой: «Проверяем…» во время проверки, иначе ошибку.
    /// </summary>
    public string? PinStatusText => IsUnlocking ? PinSignInText.Checking : PinErrorText;

    /// <summary>
    /// Есть что показать под клавиатурой.
    /// </summary>
    public bool HasPinStatus => !string.IsNullOrEmpty(PinStatusText);

    /// <summary>
    /// Видна ли форма входа; вычисляется из состояния экрана.
    /// </summary>
    /// <remarks>
    /// Запечатанная сессия — не форма: карточка разблокировки занимает то же место, и два
    /// блока в одной ячейке сетки наложились бы друг на друга.
    /// </remarks>
    public bool IsFormVisible => !IsAuthenticated && !IsLoading && !IsLockedVisible;

    /// <summary>
    /// Виден ли хаб аккаунта: сессия подтверждена, профиль загружен либо показан email из формы.
    /// </summary>
    public bool IsProfileVisible =>
        IsAuthenticated && !IsLoading && !ShowProfileLoading && !ShowProfileError;

    /// <summary>
    /// Инициалы карточки запечатанной сессии: из имени, а без него — из email в настройках.
    /// </summary>
    public string LockedInitials => BarberText.Initials(LockedHint ?? string.Empty);

    /// <summary>
    /// Подпись карточки запечатанной сессии: имя и email взяты при включении, не из сети.
    /// </summary>
    public string LockedSignedInAs => LockedHint is { } hint && !string.IsNullOrWhiteSpace(hint)
        ? QuickSignInText.SignedInAs(hint)
        : string.Empty;

    /// <summary>
    /// Надпись на кнопке разблокировки; во время диалога — «Проверяем…».
    /// </summary>
    public string UnlockButtonText => IsUnlocking
        ? QuickSignInText.Checking
        : QuickSignInText.UnlockButton(_quickSignIn?.Biometry ?? BiometryKind.Unknown);

    /// <summary>
    /// Есть ли кнопка разблокировки: при недоступной платформе её заменяет объяснение.
    /// </summary>
    public bool IsUnlockButtonVisible => !HasLockedUnavailable;

    /// <summary>
    /// Есть ли объяснение недоступности вместо кнопки разблокировки.
    /// </summary>
    public bool HasLockedUnavailable => !string.IsNullOrEmpty(LockedUnavailableText);

    /// <summary>
    /// Можно ли начинать подтверждение и выбирать пароль: во время диалога — нет.
    /// </summary>
    public bool IsQuickSignInActionEnabled => !IsUnlocking;

    /// <summary>
    /// Есть ли строка ошибки под кнопкой разблокировки.
    /// </summary>
    public bool HasLockError => !string.IsNullOrEmpty(LockErrorText);

    /// <summary>
    /// Есть ли объяснение на форме входа.
    /// </summary>
    public bool HasSignInNotice => !string.IsNullOrEmpty(SignInNoticeText);

    /// <summary>
    /// Имя либо email из настроек быстрого входа: сеть до разблокировки недоступна.
    /// </summary>
    private string? LockedHint => _quickSignIn?.HintName ?? _quickSignIn?.HintEmail;

    /// <summary>
    /// Виден ли индикатор загрузки: проверка сессии либо первая загрузка профиля.
    /// </summary>
    /// <remarks>
    /// Одно состояние на оба шага. На старте проверка сессии идёт без паузы, и отдельный
    /// спиннер профиля оказывался на экране вместе с общим: две окружности в одной ячейке
    /// сетки пересекались. Тихое обновление сюда не входит — данные уже показаны, и
    /// подменять их спиннером значит мигать при каждом возврате на вкладку.
    /// </remarks>
    public bool ShowLoading => IsLoading || ShowProfileLoading;

    /// <summary>
    /// Идёт первая загрузка профиля: карточки ещё нечего показать.
    /// </summary>
    /// <remarks>
    /// Тихое обновление не показывает индикатор: данные на экране уже есть, и подменять их
    /// спиннером значит мигать при каждом возврате на вкладку.
    /// </remarks>
    public bool ShowProfileLoading => IsAuthenticated
        && IsProfileLoading
        && _profile is null
        && ProfileEmail is null;

    /// <summary>
    /// Профиль не загрузился, и показать нечего: ошибка с «Повторить» вместо хаба.
    /// </summary>
    /// <remarks>
    /// Если после только что выполненного входа известен email, хаб всё равно показывается:
    /// вход состоялся, и терять его из-за показа имени нельзя.
    /// </remarks>
    public bool ShowProfileError => IsAuthenticated
        && !IsProfileLoading
        && ProfileError is not null
        && _profile is null
        && ProfileEmail is null;

    /// <summary>
    /// Ошибка чтения профиля при уже показанном хабе: строка и «Повторить» под карточкой.
    /// </summary>
    public bool HasProfileError => ProfileError is not null;

    /// <summary>
    /// Пометка о показанных сохранённых данных; <c>null</c>, когда на экране только свежие
    /// данные или кэша нет.
    /// </summary>
    public string? OfflineNotice => _offlineSavedAt is { } savedAt ? OfflineText.Notice(savedAt) : null;

    /// <summary>
    /// Видна ли пометка о показанных сохранённых данных.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// Сколько операций текущего владельца ещё не подтверждено сервером.
    /// </summary>
    /// <remarks>
    /// Число не показывается на экране: глобального счётчика в этапе нет. Оно нужно только
    /// для предупреждения при явном выходе, поэтому читается заново прямо перед ним.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsentChanges))]
    private int _unsentCount;

    /// <summary>
    /// Есть ли в очереди операции, которые пропадут при выходе.
    /// </summary>
    public bool HasUnsentChanges => UnsentCount > 0;

    /// <summary>
    /// Сколько операций текущего владельца ждут решения человека (<c>Conflict</c>).
    /// </summary>
    /// <remarks>
    /// Число читается из очереди при появлении страницы, возврате из фона и по событиям
    /// <c>IOutboxEvents</c>. Хаб показывает его строкой «Есть изменения, которые требуют
    /// решения (N)»; при нуле строка скрыта. Свой счётчик не хранит конфликтующие payload'ы
    /// и не является подтверждением outbox.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConflicts))]
    [NotifyPropertyChangedFor(nameof(ConflictHubText))]
    private int _conflictCount;

    /// <summary>
    /// Есть ли конфликты, требующие решения: при нуле строка хаба скрыта.
    /// </summary>
    public bool HasConflicts => ConflictCount > 0;

    /// <summary>
    /// Текст строки хаба со счётчиком конфликтов.
    /// </summary>
    public string ConflictHubText => Loc.T(
        "Есть изменения, которые требуют решения ({0})",
        ConflictCount);

    /// <summary>
    /// Видна ли строка «Офлайн-режим»: только после входа.
    /// </summary>
    /// <remarks>
    /// До входа локальные данные ещё не принадлежат конкретной сессии, а диагностический экран
    /// нечего открывать: сброс и очередь относятся к текущему владельцу.
    /// </remarks>
    public bool IsOfflineModeAvailable => IsAuthenticated;

    /// <summary>
    /// Локальные данные недоступны: офлайн-режим отключён до восстановления.
    /// </summary>
    /// <remarks>
    /// <c>false</c>, если инициализатор не передан: старые вызовы не получают предупреждение,
    /// которого раньше не было. Любое состояние, кроме <see cref="LocalDataState.Ready"/>,
    /// включая миграцию и ожидающий сброс, считается недоступностью для строки хаба.
    /// </remarks>
    [ObservableProperty]
    private bool _isLocalDataUnavailable;

    /// <summary>
    /// Текст предупреждения о недоступных локальных данных.
    /// </summary>
    public string LocalDataWarningText { get; } =
        Loc.T("Локальные данные недоступны. Офлайн-режим отключён.");

    /// <summary>
    /// Можно ли править поля и нажимать «Войти».
    /// </summary>
    public bool IsFormEnabled => !IsSigningIn;

    /// <summary>
    /// Надпись на кнопке входа: во время запроса — «Входим…».
    /// </summary>
    public string LoginButtonText => IsSigningIn ? Loc.T("Входим…") : Loc.T("Войти");

    /// <summary>
    /// Надпись на кнопке выхода: во время запроса — «Выходим…».
    /// </summary>
    public string LogoutButtonText => IsSigningOut ? Loc.T("Выходим…") : Loc.T("Выйти");

    /// <summary>
    /// Проверяет сохранённую сессию и тихо обновляет профиль при каждом появлении вкладки.
    /// </summary>
    /// <remarks>
    /// Без сохранённой пары сеть не трогается вовсе: на старте без входа не должно быть
    /// ни одного запроса. С парой экран читает профиль — первый раз с индикатором, повторно
    /// молча, не стирая уже показанные данные. После профиля, и только клиенту, тихо
    /// читается своя заявка: это второе, независимое чтение, и его сбой хаб не блокирует
    /// и не прячет — строка остаётся «Стать мастером».
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAuthenticated && _profile is null && ProfileEmail is null)
        {
            IsLoading = true;
        }

        ErrorMessage = null;

        try
        {
            await _session.EnsureLoadedAsync(cancellationToken);

            if (!_session.IsAuthenticated)
            {
                ApplySignedOutState();

                // Порядок не ломаем: сначала сессия, и только при её отсутствии — вопрос про
                // запечатанную привязку. RefreshAsync заодно вычищает мусор «включено, а блоба
                // нет» и решает, показывать ли карточку вместо формы.
                await RefreshQuickSignInAsync(cancellationToken);

                return;
            }

            IsAuthenticated = true;

            // Состояние локальных баз читается локально: от него зависит предупреждение
            // строки «Офлайн-режим», и оно не должно ждать чтения профиля из сети.
            RefreshLocalDataState();

            await LoadProfileAsync(silent: _profile is not null || ProfileEmail is not null, cancellationToken);

            // Счётчик конфликтов — локальное чтение очереди, а не сеть: строка хаба должна
            // появиться и тогда, когда профиль не загрузился из-за обрыва связи.
            await RefreshConflictCountAsync(cancellationToken);

            // Хаб уже можно показывать: статус заявки — вспомогательная подпись, и держать
            // из-за неё индикатор профиля значит задерживать экран ради второго чтения.
            IsLoading = false;

            // Заявка читается молча: сбой ничего не прячет и не блокирует, а подробности
            // человек увидит на странице заявки.
            await LoadBarberRequestAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Отмена — не ошибка: экран просто закрыли.
        }
        finally
        {
            IsLoading = false;
        }

        // Push не держит экран в состоянии загрузки: диалог разрешения и токен FCM могут
        // занять секунды, а индикатор профиля уже не нужен. Регистрацию ведут старт
        // приложения и вход; здесь только тихо обновляется строка состояния.
        if (IsAuthenticated)
        {
            _ = RefreshNotificationsAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// Перечитывает число неотправленных операций текущего владельца для предупреждения о выходе.
    /// </summary>
    /// <remarks>
    /// Чтение очереди — best-effort: сбой хранилища не роняет экран и не отменяет выход.
    /// Уже показанное число при сбое сохраняется, чтобы не сбросить предупреждение молча.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task RefreshUnsentAsync(CancellationToken cancellationToken = default)
    {
        if (_outbox is null)
        {
            UnsentCount = 0;

            return;
        }

        try
        {
            UnsentCount = await _outbox.CountUnsentAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Отмена — не сбой: число остаётся прежним, экран просто закрыли.
        }
        catch (Exception)
        {
            // Сбой хранилища не должен мешать выходу: прежнее число остаётся как было.
        }
    }

    /// <summary>
    /// Перечитывает число конфликтных операций текущего владельца для строки хаба.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Чтение очереди — best-effort: без очереди или без владельца счётчик становится нулём,
    /// а при неожиданном сбое хранилища последнее показанное число сохраняется, чтобы
    /// предупреждение не исчезло молча. Уже показанные данные экрана это не трогает.
    /// </para>
    /// <para>
    /// Конфликт — не ошибка сети и не подтверждение операции: считаются только строки
    /// <see cref="OutboxOperationStatus.Conflict"/>, остальные статусы остаются экранам-источникам.
    /// Вид операции не важен: конфликты брони этапа 4 входят в то же число, что и конфликты
    /// отзывов/профиля/отмены этапа 3.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task RefreshConflictCountAsync(CancellationToken cancellationToken = default)
    {
        if (_outbox is null)
        {
            ConflictCount = 0;

            return;
        }

        IReadOnlyList<OutboxOperation> operations;

        try
        {
            operations = await _outbox.GetOperationsAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Отмена — не сбой: число остаётся прежним, экран просто закрыли.
            return;
        }
        catch (Exception)
        {
            // Сбой хранилища не должен ронять хаб и молча снимать предупреждение:
            // последнее показанное число остаётся, а следующее чтение попробует снова.
            return;
        }

        ConflictCount = operations.Count(
            operation => operation.Status == OutboxOperationStatus.Conflict);
    }

    /// <summary>
    /// Перечитывает признак недоступности локальных данных для предупреждения хаба.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Чтение состояния синхронное и не обращается к сети. Сбой инициализатора считается
    /// недоступностью: обещать офлайн-режим, который не открывается, хуже, чем показать
    /// предупреждение.
    /// </para>
    /// <para>
    /// Без инициализатора (старые вызовы и тесты) предупреждение не показывается, как до среза.
    /// </para>
    /// </remarks>
    public void RefreshLocalDataState()
    {
        if (_localData is null)
        {
            IsLocalDataUnavailable = false;

            return;
        }

        try
        {
            IsLocalDataUnavailable = _localData.State != LocalDataState.Ready;
        }
        catch (Exception)
        {
            // Недоступное состояние инициализатора — та же недоступность офлайн-режима.
            IsLocalDataUnavailable = true;
        }
    }

    /// <summary>
    /// Пересчитывает строку конфликтов после изменения очереди.
    /// </summary>
    /// <remarks>
    /// Событие приходит с того потока, где изменилась очередь; страница передаёт его сюда
    /// уже в UI-потоке. Вид изменения не важен: конфликт мог появиться, разрешиться или
    /// исчезнуть, поэтому строка пересчитывается целиком.
    /// </remarks>
    /// <param name="e">Что изменилось в очереди.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnOutboxChangedAsync(
        OutboxChangedEventArgs e,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(e);

        await RefreshConflictCountAsync(cancellationToken);
    }

    /// <summary>
    /// Обновляет хаб после применённых delta-изменений ресурса.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Хабу принадлежит только профиль: его чтение штатно обновляет имя, email, роль и
    /// статусы, не сбрасывая pending-состояние очереди и уже показанные данные. Остальные
    /// ресурсы этот экран не показывает, поэтому событие по ним ничего не делает.
    /// </para>
    /// <para>
    /// Параллельное чтение не запускается: событие, пришедшее во время уже идущего
    /// обновления, запоминается как один отложенный проход. Ошибка чтения не выходит
    /// наружу — остаются текущие данные, а успех outbox на экране не показывается.
    /// </para>
    /// </remarks>
    /// <param name="resource">Ресурс, который изменился в каноническом слое.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnSyncAppliedAsync(
        SyncResource resource,
        CancellationToken cancellationToken = default)
    {
        if (resource != SyncResource.Profile || !IsAuthenticated)
        {
            return;
        }

        if (_isApplyingProfileSync)
        {
            _isProfileSyncPending = true;

            return;
        }

        // Идёт другое чтение профиля (первая загрузка, ручной повтор или цикл): параллельное
        // не запускается. Следующее событие или возврат на вкладку прочитают свежее состояние.
        if (_isProfileReading)
        {
            return;
        }

        _isApplyingProfileSync = true;

        try
        {
            do
            {
                _isProfileSyncPending = false;

                try
                {
                    await LoadProfileAsync(silent: true, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception)
                {
                    // Тихий reread не имеет права ронять экран: текущие данные остаются.
                }
            }
            while (_isProfileSyncPending && IsAuthenticated && !cancellationToken.IsCancellationRequested);
        }
        finally
        {
            _isApplyingProfileSync = false;
        }
    }

    /// <summary>
    /// Сообщает, что вкладка видна, и запускает автоповтор неудачных чтений профиля и заявки.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Зовётся страницей при каждом появлении и каждом возврате из фона. Идемпотентен: без
    /// ошибки, при окончательном отказе или уже работающем цикле ничего не делает.
    /// </para>
    /// <para>
    /// Циклов два, и они независимы: у профиля и у заявки свои сбои. Вместе они запускаются
    /// только потому, что «вкладка видна» — общий для них сигнал; ошибка одного не взводит
    /// повтор другого.
    /// </para>
    /// <para>
    /// Запуск и остановка обязаны идти из UI-потока: <see cref="AutoRetryLoop.StateChanged"/>
    /// профильного цикла синхронно меняет привязанный <see cref="IsAutoRetrying"/>. Поэтому
    /// метод зовут только из жизненного цикла страницы, а не из фонового <c>catch</c>.
    /// </para>
    /// </remarks>
    public void StartAutoRetry()
    {
        _isPageVisible = true;

        TryStartAutoRetry();
        TryStartBarberRequestAutoRetry();
    }

    /// <summary>
    /// Сообщает, что вкладка скрыта, и останавливает оба цикла автоповтора.
    /// </summary>
    /// <remarks>
    /// Идемпотентен. Остановка отменяет паузу и запрос в полёте, а <see cref="IsAutoRetrying"/>
    /// профильного цикла сразу становится <c>false</c>: скрытая вкладка не показывает
    /// работающий повтор и не ходит в сеть. Цикл заявки останавливается здесь же — иначе он
    /// продолжил бы читать статус под открытым дочерним экраном, которого человек не просил.
    /// </remarks>
    public void StopAutoRetry()
    {
        _isPageVisible = false;

        StopAutoRetryLoop();
        _barberRequestRetry.Stop();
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
    /// Цикл автоповтора заявки: тестам нужен счётчик попыток, приложению — нет.
    /// </summary>
    internal AutoRetryLoop BarberRequestAutoRetry => _barberRequestRetry;

    /// <summary>
    /// Возвращает экран к форме входа после завершения сессии.
    /// </summary>
    /// <remarks>
    /// Вызывается страницей по событию <see cref="TokenSession.SessionEnded"/>: событие
    /// приходит с сетевого потока, а менять привязки можно только на UI-потоке, о котором
    /// Core не знает. Заодно стирает пароль, профиль и адреса — данные прошлого пользователя
    /// не должны остаться на экране.
    /// </remarks>
    public void ApplySignedOutState()
    {
        // Выход — это и есть «повторять больше нечего»: цикл мог ждать паузу, пока сессию
        // гасили, и без остановки сходил бы в сеть без токена. Второй цикл — по той же
        // причине: заявка читается с Bearer, которого после выхода уже нет.
        StopAutoRetryLoop();
        _barberRequestRetry.Stop();

        // «Вышли» — это всегда форма входа: блоб только что стёрло хранилище, а сервис ещё
        // помнит его наличие. Флаг снимает следующая InitializeAsync, когда перечитает блоб.
        _suppressLockedCard = true;

        IsAuthenticated = false;
        _profile = null;
        ProfileEmail = null;
        DisplayName = string.Empty;
        Initials = string.Empty;
        RoleText = string.Empty;
        EmailStatusText = string.Empty;
        IsEmailVerified = false;
        ProfileError = null;

        // Строка заявки гаснет вместе с профилем: роль прошлого пользователя больше не
        // известна, а показывать его статус следующему человеку нельзя. Вид сбоя обнулён,
        // иначе повтор после нового входа взвёлся бы по чужой ошибке.
        CanRequestBarberRole = false;
        BarberRequestTitle = Loc.T("Стать мастером");
        _barberRequestFailureKind = null;

        // Строка кабинета — тоже: роль прошлого пользователя больше не известна.
        IsBarber = false;

        // Строка администрирования — тоже: чужую очередь модерации показывать нельзя.
        IsAdmin = false;
        AdminPendingCount = 0;

        Email = string.Empty;
        Password = string.Empty;

        // Переключатель возвращается к сохранённому выбору: после следующего входа устройство
        // зарегистрируется за новым пользователем, и строка не должна показывать чужое состояние.
        NotificationsEnabled = _push.IsUserEnabled;
        NotificationsStatusText = string.Empty;
        ShowNotificationSettings = false;

        // Запечатанное состояние прошлого пользователя не остаётся на экране: строка ошибки и
        // недоступность гаснут, а объяснение на форме — только если привязка правда отключена
        // политикой попыток. Текст читается из настроек, которые к этому моменту уже чисты.
        LockErrorText = null;
        LockedUnavailableText = string.Empty;
        PinErrorText = null;
        _pinKeypad.Clear();
        _pinKeypad.IsKeypadEnabled = true;

        // Предложение принадлежит прошлому аккаунту: на форме входа его быть не может.
        HideRestoreOffer();

        // Политика трёх попыток — не повод предлагать включить снова сразу после входа.
        if (_pinSignIn?.BlockedNotice == true || _quickSignIn?.BlockedNotice == true)
        {
            _quickSignInIntent?.Clear();
        }

        SignInNoticeText = _pinSignIn?.BlockedNotice == true
            ? PinSignInText.Blocked
            : _quickSignIn?.BlockedNotice == true
                ? QuickSignInText.Blocked
                : null;

        // Данные прошлого пользователя на экране не остаются, поэтому и метки кэшированных
        // копий забываются вместе с профилем: пометка не переживает выход.
        _profileCachedAt = null;
        _barberRequestCachedAt = null;
        _adminSummaryCachedAt = null;

        // Выход и завершение сессии обнуляют и счётчик очереди: под новой сессией он
        // будет прочитан заново, а показывать число прошлого владельца нельзя.
        UnsentCount = 0;
        ConflictCount = 0;

        UpdateOfflineNotice();
    }

    /// <summary>
    /// После появления сессии перечитывает доступность локальных данных.
    /// </summary>
    /// <remarks>
    /// Вход, разблокировка и вход по коду ставят <see cref="IsAuthenticated"/> в <c>true</c>
    /// разными путями; общий хук обновляет предупреждение хаба сразу, не дожидаясь чтения
    /// профиля из сети. Уход в <c>false</c> ничего не читает: строка хаба уже скрыта.
    /// </remarks>
    /// <param name="value">Новое значение признака входа.</param>
    partial void OnIsAuthenticatedChanged(bool value)
    {
        if (value)
        {
            RefreshLocalDataState();
        }
    }

    /// <summary>
    /// Возвращает форму входа по событию завершения сессии.
    /// </summary>
    /// <remarks>
    /// <paramref name="isExpired"/> отличает истёкшую сессию от собственного выхода: в первом
    /// случае человеку нужно объяснить, почему его выкинуло, во втором он сам этого хотел и
    /// сообщение было бы шумом. Событие <see cref="TokenSession.SessionEnded"/> причины не несёт,
    /// поэтому решение принимает страница — она знает, был ли это выход.
    /// </remarks>
    /// <param name="isExpired"><c>true</c>, если сессия завершилась не по желанию пользователя.</param>
    public void ApplySessionEndedState(bool isExpired)
    {
        ApplySignedOutState();

        if (isExpired)
        {
            ErrorMessage = SessionExpiredText;
        }
    }

    /// <summary>
    /// Входит по email и паролю.
    /// </summary>
    /// <remarks>
    /// Пароль стирается сразу после того, как сервер выдал пару: держать его в памяти
    /// дольше не для чего, а после выхода он не должен утечь повторно. Профиль читается
    /// молча: email из формы уже показывается, и хаб не должен ждать второго запроса.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task LoginAsync(CancellationToken cancellationToken)
    {
        IsSigningIn = true;
        ErrorMessage = null;

        var email = Email.Trim();

        try
        {
            var tokens = await _authApi.LoginAsync(email, Password, cancellationToken);

            await _session.ApplyAsync(tokens, cancellationToken);

            Password = string.Empty;
            ProfileEmail = email;
            IsAuthenticated = true;

            // Успешный вход снимает объяснение «включено было отключено»: сервис уже сбросил
            // флаг по SessionStarted, и строка на будущей форме не должна воскреснуть.
            SignInNoticeText = null;

            await LoadProfileAsync(silent: true, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Отмена пользователем или жизненным циклом экрана — не ошибка.
        }
        catch (OperationCanceledException)
        {
            // Таймаут транспорта тоже приходит отменой: для человека это отсутствие связи.
            ErrorMessage = NetworkText;
        }
        catch (BarberSearchApiException exception)
        {
            ErrorMessage = DescribeSignInError(exception);
        }
        catch (HttpRequestException)
        {
            ErrorMessage = NetworkText;
        }
        catch (InvalidOperationException)
        {
            // Пустой ответ или пара без refresh: сервер нарушил контракт, но экран
            // не должен падать из-за этого.
            ErrorMessage = SignInFailedText;
        }
        finally
        {
            IsSigningIn = false;
        }

        // Регистрация после входа идёт своим ходом: системный диалог разрешения и ответ FCM
        // не должны держать кнопку «Входим…» — вход уже состоялся.
        if (IsAuthenticated)
        {
            _ = RefreshNotificationsAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// Разблокирует запечатанную сессию по биометрии.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Успех повторяет путь входа паролем: сессия становится авторизованной, email из настроек
    /// сразу показывается, а профиль читается молча — ждать второго запроса, чтобы убрать
    /// карточку, незачем. Событие <see cref="TokenSession.SessionStarted"/> уже поднимает
    /// <see cref="TokenSession.AdoptAsync"/> внутри сервиса, поэтому push и остальные
    /// подписчики узнают о входе без участия экрана.
    /// </para>
    /// <para>
    /// Неудача с живой привязкой оставляет карточку и показывает строку с остатком попыток.
    /// Неудача, после которой блоб исчез (третья попытка, мёртвый ключ), переводит на форму
    /// входа: карточке больше нечего открывать, а причина уходит в <see cref="SignInNoticeText"/>.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task UnlockAsync(CancellationToken cancellationToken)
    {
        if (_quickSignIn is null || IsUnlocking || IsAuthenticated)
        {
            return;
        }

        IsUnlocking = true;
        LockErrorText = null;

        try
        {
            if (!await _quickSignIn.UnlockAsync(cancellationToken))
            {
                await ApplyUnlockFailureAsync(cancellationToken);

                return;
            }

            IsAuthenticated = true;
            ProfileEmail = _quickSignIn.HintEmail;
            SignInNoticeText = null;

            await LoadProfileAsync(silent: true, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран закрыли — это не отказ подтверждения.
        }
        catch (OperationCanceledException)
        {
            if (!IsAuthenticated)
            {
                LockErrorText = QuickSignInText.UnlockFailed;
            }
        }
        catch (Exception)
        {
            // Сбой платформенного ключа не должен ронять экран: инвариант «недоступность
            // объясняется, а не бросает» важнее конкретной причины.
            if (!IsAuthenticated)
            {
                LockErrorText = QuickSignInText.UnlockFailed;
            }
        }
        finally
        {
            IsUnlocking = false;
        }

        // Та же строка, что и после входа паролем: разрешение и токен push не должны держать
        // кнопку, а состояние строки напоминаний всё равно надо перечитать.
        if (IsAuthenticated)
        {
            _ = RefreshNotificationsAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// Проверяет набранный код на сервере и впускает в аккаунт.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Четвёртая цифра зовёт этот метод сама, поэтому кнопки проверки на карточке нет. На время
    /// запроса клавиатура неактивна, а строка под ней говорит «Проверяем…»; успех повторяет путь
    /// входа паролем — сессия становится авторизованной, email из настроек сразу показывается,
    /// профиль читается молча.
    /// </para>
    /// <para>
    /// Неудача с живой привязкой оставляет карточку и показывает строку сервиса: остаток
    /// попыток или «нет связи». Когда привязка снята (третья неудача, отзыв, чужой ключ),
    /// карточке больше нечего открывать — причина уходит на форму входа.
    /// </para>
    /// </remarks>
    /// <param name="pin">Код из четырёх цифр.</param>
    private async Task CompletePinAsync(string pin)
    {
        if (_pinSignIn is null || IsUnlocking || IsAuthenticated)
        {
            _pinKeypad.Clear();
            _pinKeypad.IsKeypadEnabled = true;

            return;
        }

        IsUnlocking = true;
        PinErrorText = null;

        try
        {
            if (!await _pinSignIn.UnlockAsync(pin, CancellationToken.None))
            {
                ApplyPinUnlockFailure();

                return;
            }

            IsAuthenticated = true;
            ProfileEmail = _pinSignIn.HintEmail;
            SignInNoticeText = null;

            await LoadProfileAsync(silent: true, CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            // Таймаут транспорта приходит отменой: для человека это отсутствие связи.
            PinErrorText = PinSignInText.Network;
        }
        catch (Exception)
        {
            // Сбой сервиса не должен ронять экран: карточка объясняет причину и остаётся.
            PinErrorText = PinSignInText.Network;
        }
        finally
        {
            // Точки очищаются в любом случае: код не остаётся на экране после попытки.
            _pinKeypad.Clear();
            _pinKeypad.IsKeypadEnabled = true;
            IsUnlocking = false;
        }

        if (IsAuthenticated)
        {
            _ = RefreshNotificationsAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// Раскладывает неудачу проверки кода по состояниям экрана.
    /// </summary>
    /// <remarks>
    /// Пока привязка жива — строка под клавиатурой (остаток попыток посчитал сервер). Если
    /// сервис снял привязку, карточки больше нет: <see cref="PinSignInService.BlockedNotice"/>
    /// объясняет три неудачи, а текст сервиса — мёртвый ключ или отзыв с другого устройства.
    /// </remarks>
    private void ApplyPinUnlockFailure()
    {
        if (_pinSignIn is null)
        {
            return;
        }

        if (!_pinSignIn.HasBinding)
        {
            PinErrorText = null;
            SignInNoticeText = _pinSignIn.BlockedNotice
                ? PinSignInText.Blocked
                : _pinSignIn.UnlockError;
        }
        else
        {
            PinErrorText = _pinSignIn.UnlockError;
        }

        NotifyQuickSignInChanged();
    }

    /// <summary>
    /// Человек начал новый код: строка прошлой ошибки гаснет.
    /// </summary>
    private void OnPinInputStarted(object? sender, EventArgs e)
    {
        if (PinErrorText is not null)
        {
            PinErrorText = null;
        }
    }

    /// <summary>
    /// Показывает форму входа вместо карточки и забывает привязку.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Email из настроек подставляется до уборки: человек выбрал пароль, и второй раз вводить
    /// свой адрес он не должен. Сама форма не меняется — это то же состояние, что и без
    /// карточки быстрого входа.
    /// </para>
    /// <para>
    /// Карточка кода снимает привязку на сервере (<see cref="PinSignInService.DisableAsync"/>
    /// безопасен без сессии: полномочие даёт ключ устройства), карточка биометрии забывает блоб.
    /// Оба пути осознанно отказываются от быстрого входа: человек выбрал пароль.
    /// </para>
    /// </remarks>
    [RelayCommand]
    private async Task UsePasswordAsync()
    {
        if (IsUnlocking || (_quickSignIn is null && _pinSignIn is null))
        {
            return;
        }

        var hadPin = IsPinLockVisible;
        var hadBiometrics = IsBiometricLockVisible
            || (hadPin && _quickSignIn?.HasSealedSession == true);
        var hint = hadPin ? _pinSignIn?.HintEmail : _quickSignIn?.HintEmail;

        if (!string.IsNullOrWhiteSpace(hint))
        {
            Email = hint;
        }

        // Снимаем уборкой именно тот режим, карточка которого была на экране. «Оба включены» —
        // мусор, который RefreshAsync вычищает в пользу кода; страховка не даёт оставить живой
        // вторую привязку, если мусор всё же дошёл до экрана. DisableAsync у кода ещё и
        // отзывает привязку на сервере — полномочие даёт ключ устройства, сессия не нужна.
        if (hadPin && _pinSignIn is not null)
        {
            await _pinSignIn.DisableAsync(CancellationToken.None);
        }

        if (hadBiometrics && _quickSignIn is not null)
        {
            await _quickSignIn.ForgetAsync(CancellationToken.None);
        }

        // «Войти по паролю» — осознанный отказ от быстрого входа: предложение включать его
        // после следующего входа противоречило бы выбору человека.
        _quickSignInIntent?.Clear();

        LockErrorText = null;
        PinErrorText = null;
        LockedUnavailableText = string.Empty;
        SignInNoticeText = null;
        _pinKeypad.Clear();

        NotifyQuickSignInChanged();
    }

    /// <summary>
    /// Включает быстрый вход из предложения на «Профиле».
    /// </summary>
    /// <remarks>
    /// <para>
    /// Для биометрии это системный диалог и запечатывание текущей пары; для кода — открытие
    /// страницы задания, потому что старый код отозван и восстановить его нельзя.
    /// </para>
    /// <para>
    /// Успех не стирает запись о выборе: человек по-прежнему хочет быстрый вход, и следующий
    /// выход снова оставит предложение. Стирает её только отказ или ручное выключение режима.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RestoreQuickSignInAsync(CancellationToken cancellationToken)
    {
        if (IsRestoringQuickSignIn || !ShowQuickSignInRestoreOffer)
        {
            return;
        }

        if (_pendingRestoreMode == QuickSignInMode.Pin)
        {
            PinSetupRequested?.Invoke(this, EventArgs.Empty);

            return;
        }

        if (_quickSignIn is null || _profile is null)
        {
            return;
        }

        IsRestoringQuickSignIn = true;
        QuickSignInRestoreError = null;

        try
        {
            if (await _quickSignIn.EnableAsync(
                    _profile.Email,
                    AccountText.DisplayName(_profile),
                    cancellationToken))
            {
                HideRestoreOffer();

                return;
            }

            QuickSignInRestoreError = QuickSignInText.EnableFailed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран закрыли — это не отказ подтверждения.
        }
        catch (Exception)
        {
            // Сбой ключа не роняет хаб: строка предложения объясняет, что включить не удалось.
            QuickSignInRestoreError = QuickSignInText.EnableFailed;
        }
        finally
        {
            IsRestoringQuickSignIn = false;
        }
    }

    /// <summary>
    /// Отказывается от предложения и больше не показывает его.
    /// </summary>
    /// <remarks>
    /// «Не сейчас» — это отказ, а не пауза: запись стирается, иначе карточка возвращалась бы
    /// на каждый вход и превратилась бы в навязчивое напоминание.
    /// </remarks>
    [RelayCommand]
    private void DismissQuickSignInRestore()
    {
        _quickSignInIntent?.Clear();

        HideRestoreOffer();
    }

    /// <summary>
    /// Задаёт код со страницы задания, открытой из предложения на «Профиле».
    /// </summary>
    /// <remarks>
    /// Тот же путь, что и у «Безопасности»: <see cref="PinSignInService.SetPinAsync"/> сам решает,
    /// включать привязку или менять код. Успех гасит предложение здесь же, поэтому возврат не
    /// ждёт повторного чтения профиля.
    /// </remarks>
    /// <param name="pin">Код из четырёх цифр.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Итог для строки ошибки страницы задания.</returns>
    public async Task<PinEnableResult> SetPinAsync(
        string pin,
        CancellationToken cancellationToken = default)
    {
        if (_pinSignIn is null)
        {
            return new PinEnableResult.Failed();
        }

        try
        {
            var result = await _pinSignIn.SetPinAsync(
                pin,
                _profile?.Email ?? Email,
                _profile is null ? null : AccountText.DisplayName(_profile),
                cancellationToken);

            if (result is PinEnableResult.Success)
            {
                HideRestoreOffer();
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Сбой сервиса не роняет страницу: она покажет строку и даст повторить.
            return new PinEnableResult.Failed();
        }
    }

    /// <summary>
    /// Решает, показывать ли предложение включить быстрый вход снова.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Привязка после выхода уничтожена, поэтому «уже включено» проверяется по живым сервисам,
    /// а не по запомненному флагу: после успешного включения предложение должно исчезнуть, а
    /// после ручного выключения — не вернуться.
    /// </para>
    /// <para>
    /// Чужой аккаунт стирает запись: предложение относится к конкретному человеку, а не к
    /// телефону. Недоступная биометрия (её сняли в настройках) тоже прячет карточку — обещать
    /// включение, которое заведомо не сработает, нельзя.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RefreshQuickSignInRestoreAsync(CancellationToken cancellationToken)
    {
        if (_quickSignInIntent is null || !IsAuthenticated || _profile is null)
        {
            HideRestoreOffer();

            return;
        }

        QuickSignInIntent? intent;

        try
        {
            intent = _quickSignInIntent.Read();
        }
        catch (Exception)
        {
            HideRestoreOffer();

            return;
        }

        if (intent is null)
        {
            HideRestoreOffer();

            return;
        }

        if (intent.AccountId != _profile.Id)
        {
            _quickSignInIntent.Clear();
            HideRestoreOffer();

            return;
        }

        try
        {
            // Порядок как на «Безопасности»: сначала код, потом биометрия. RefreshAsync не
            // показывает системный диалог и заодно вычищает разорванные привязки.
            if (_pinSignIn is not null)
            {
                await _pinSignIn.RefreshAsync(cancellationToken);
            }

            if (_quickSignIn is not null)
            {
                await _quickSignIn.RefreshAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            HideRestoreOffer();

            return;
        }

        if (_quickSignIn?.HasSealedSession == true || _pinSignIn?.HasBinding == true)
        {
            HideRestoreOffer();

            return;
        }

        if (_quickSignIn?.BlockedNotice == true || _pinSignIn?.BlockedNotice == true)
        {
            _quickSignInIntent.Clear();
            HideRestoreOffer();

            return;
        }

        if (intent.Mode == QuickSignInMode.Pin)
        {
            if (_pinSignIn is null)
            {
                HideRestoreOffer();

                return;
            }
        }
        else
        {
            if (_quickSignIn is null)
            {
                HideRestoreOffer();

                return;
            }

            SessionKeyAvailability availability;

            try
            {
                availability = await _quickSignIn.GetAvailabilityAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                HideRestoreOffer();

                return;
            }

            if (availability != SessionKeyAvailability.Available)
            {
                HideRestoreOffer();

                return;
            }
        }

        if (_pendingRestoreMode != intent.Mode)
        {
            _pendingRestoreMode = intent.Mode;

            OnPropertyChanged(nameof(QuickSignInRestoreTitle));
            OnPropertyChanged(nameof(QuickSignInRestoreText));
            OnPropertyChanged(nameof(QuickSignInRestoreActionText));
        }

        ShowQuickSignInRestoreOffer = true;
    }

    /// <summary>
    /// Прячет предложение, не трогая запомненный выбор.
    /// </summary>
    private void HideRestoreOffer()
    {
        _pendingRestoreMode = null;
        ShowQuickSignInRestoreOffer = false;
        QuickSignInRestoreError = null;
        IsRestoringQuickSignIn = false;

        OnPropertyChanged(nameof(QuickSignInRestoreTitle));
        OnPropertyChanged(nameof(QuickSignInRestoreText));
        OnPropertyChanged(nameof(QuickSignInRestoreActionText));
    }

    /// <summary>
    /// Перечитывает настройки обоих режимов и решает, что показать: карточку, форму или ничего.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Порядок важен: сначала код, потом биометрия. <see cref="PinSignInService.RefreshAsync"/>
    /// вычищает мусорное «оба включены» (у биометрии удаляется блоб и сбрасывается флаг), и
    /// биометрический сервис читает уже исправленное состояние.
    /// </para>
    /// <para>
    /// Сбой чтения не должен ронять форму входа: при ошибке карточка не показывается, и человек
    /// входит паролем. Отмена пробрасывается — экран просто закрыли.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RefreshQuickSignInAsync(CancellationToken cancellationToken)
    {
        LockErrorText = null;
        PinErrorText = null;
        _pinKeypad.Clear();

        if (_quickSignIn is null && _pinSignIn is null)
        {
            LockedUnavailableText = string.Empty;
            NotifyQuickSignInChanged();

            return;
        }

        try
        {
            if (_pinSignIn is not null)
            {
                await _pinSignIn.RefreshAsync(cancellationToken);
            }

            if (_quickSignIn is not null)
            {
                await _quickSignIn.RefreshAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Сбой настроек или ключа — не повод не пустить в аккаунт паролем.
            LockedUnavailableText = string.Empty;
            NotifyQuickSignInChanged();

            return;
        }

        _suppressLockedCard = false;

        await RefreshLockAvailabilityAsync(cancellationToken);

        SignInNoticeText = _pinSignIn?.BlockedNotice == true
            ? PinSignInText.Blocked
            : _quickSignIn?.BlockedNotice == true
                ? QuickSignInText.Blocked
                : null;

        NotifyQuickSignInChanged();
    }

    /// <summary>
    /// Сверяет готовность платформы: биометрия могла исчезнуть после включения.
    /// </summary>
    /// <remarks>
    /// Проверка идёт без системного диалога. Если она сама сломалась, карточка объясняет
    /// недоступность, а не зовёт в кнопку, которая заведомо не сработает.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RefreshLockAvailabilityAsync(CancellationToken cancellationToken)
    {
        if (_quickSignIn is null || !_quickSignIn.HasSealedSession)
        {
            LockedUnavailableText = string.Empty;

            return;
        }

        SessionKeyAvailability availability;

        try
        {
            availability = await _quickSignIn.GetAvailabilityAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            availability = SessionKeyAvailability.NoHardware;
        }

        LockedUnavailableText = availability == SessionKeyAvailability.Available
            ? string.Empty
            : QuickSignInText.Unavailable(availability);
    }

    /// <summary>
    /// Раскладывает неудачу разблокировки по состояниям экрана.
    /// </summary>
    /// <remarks>
    /// Пока блоб на месте — строка под кнопкой и остаток попыток. Если сервис снял привязку,
    /// карточки больше нет: третья неудача оставляет <see cref="QuickSignInService.BlockedNotice"/>,
    /// мёртвый ключ — текст «Биометрия изменилась…», и оба принадлежат форме входа.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task ApplyUnlockFailureAsync(CancellationToken cancellationToken)
    {
        if (_quickSignIn is null)
        {
            return;
        }

        if (!_quickSignIn.HasSealedSession)
        {
            LockErrorText = null;
            LockedUnavailableText = string.Empty;
            SignInNoticeText = _quickSignIn.BlockedNotice
                ? QuickSignInText.Blocked
                : _quickSignIn.UnlockError;

            NotifyQuickSignInChanged();

            return;
        }

        LockErrorText = _quickSignIn.UnlockError;

        await RefreshLockAvailabilityAsync(cancellationToken);

        NotifyQuickSignInChanged();
    }

    /// <summary>
    /// Сообщает привязкам, что запечатанное состояние могло смениться.
    /// </summary>
    private void NotifyQuickSignInChanged()
    {
        OnPropertyChanged(nameof(IsLockedVisible));
        OnPropertyChanged(nameof(IsFormVisible));
        OnPropertyChanged(nameof(IsBiometricLockVisible));
        OnPropertyChanged(nameof(IsPinLockVisible));
        OnPropertyChanged(nameof(LockedInitials));
        OnPropertyChanged(nameof(LockedSignedInAs));
        OnPropertyChanged(nameof(UnlockButtonText));
        OnPropertyChanged(nameof(PinInitials));
        OnPropertyChanged(nameof(PinSignedInAs));
    }

    /// <summary>
    /// Выходит из аккаунта.
    /// </summary>
    /// <remarks>
    /// Локальная сессия гасится всегда, даже если сервер отказал или сети нет: иначе
    /// «Выйти» на чужом телефоне работало бы только при хорошей связи. Ошибка сервера
    /// при этом не показывается — пользователь просил выйти, а не узнать причину.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task LogoutAsync(CancellationToken cancellationToken)
    {
        IsSigningOut = true;

        try
        {
            var refreshToken = _session.RefreshToken;

            // Снимать устройство нужно до запроса выхода: POST unregister идёт с Bearer,
            // а logout отзывает refresh-токен — после него пара мертва и запрос получил бы
            // 401, оставив токен за вышедшим аккаунтом. Таймаут короткий: сбой push не
            // должен задерживать выход.
            using (var pushTimeout = new CancellationTokenSource(PushUnregisterTimeout))
            {
                await _push.UnregisterAsync(pushTimeout.Token);
            }

            // Привязка кода снимается тоже до logout — отзыв идёт по ключу устройства, но
            // access-токен ещё жив, и уборка должна случиться, даже если сеть подведёт.
            // Отдельный короткий таймаут и запасная локальная уборка: отменённый отзыв не
            // имеет права оставить привязку, которая открывала бы аккаунт после «Выйти».
            if (_pinSignIn is not null)
            {
                using var pinTimeout = new CancellationTokenSource(PushUnregisterTimeout);

                try
                {
                    await _pinSignIn.DisableAsync(pinTimeout.Token);
                }
                catch (Exception)
                {
                    // Отзыв не удался или не успел — привязка всё равно уходит с телефона.
                    await _pinSignIn.ForgetAsync(CancellationToken.None);
                }
            }

            try
            {
                await _authApi.LogoutAsync(refreshToken, cancellationToken);
            }
            catch (BarberSearchApiException)
            {
                // Сервер не отозвал токен — выход всё равно локальный.
            }
            catch (HttpRequestException)
            {
                // Сети нет — токен останется жить до истечения срока, сессия гаснет локально.
            }
            catch (OperationCanceledException)
            {
                // Таймаут транспорта приходит отменой; токен остаётся жить, выход всё равно локальный.
            }
            finally
            {
                // Очередь принадлежит уходящему владельцу: чистим её до сессии, пока владелец
                // ещё определяется, и только после подтверждения диалога (это делает страница).
                // Сбой очистки не отменяет выход и не показывается: строки остаются
                // привязаны к владельцу и чужому аккаунту не видны.
                if (_outbox is not null)
                {
                    try
                    {
                        await _outbox.ClearCurrentOwnerAsync(CancellationToken.None);
                    }
                    catch (Exception)
                    {
                        // Очередь не удалилась — локальный выход всё равно продолжается.
                    }
                }

                // Канонический слой текущего владельца чистится тем же явным выходом, что и
                // очередь, и до очистки токена: после неё владелец уже не определяется.
                // Сбой очистки sync не мешает выходу: строки остаются за своим владельцем
                // и чужому аккаунту не видны.
                if (_syncCleaner is not null)
                {
                    try
                    {
                        await _syncCleaner.ClearCurrentOwnerAsync(CancellationToken.None);
                    }
                    catch (Exception)
                    {
                        // Очистка sync не удалась — локальный выход всё равно продолжается.
                    }
                }

                // Пользовательское пространство кэша (включая слоты переноса) чистится тем же
                // явным выходом, что и очередь, и до снятия пары: после неё владельца уже нет.
                // Тот же очиститель вызовет и TokenSession, но здесь это происходит раньше и не
                // зависит от того, успела ли сессия дойти до своей уборки.
                if (_sessionCleaner is not null)
                {
                    try
                    {
                        await _sessionCleaner.ClearAsync(CancellationToken.None);
                    }
                    catch (Exception)
                    {
                        // Пользовательский кэш — вспомогательная копия; выход всё равно продолжается.
                    }
                }

                // Медиа-кэш устройства принадлежит уходящему человеку: очищается только явным
                // выходом. Публичные файлы не шифруются и не переживают смену владельца.
                if (_mediaCache is not null)
                {
                    try
                    {
                        await _mediaCache.ClearAsync(CancellationToken.None);
                    }
                    catch (Exception)
                    {
                        // Недоступный медиа-кэш не имеет права задержать выход.
                    }
                }

                // Фоновые задачи ОС отменяются до снятия пары: воркер не должен проснуться под
                // уходящим владельцем. Сбой отмены не отменяет выход; следующий вход снова
                // поставит периодическую работу.
                if (_backgroundSync is not null)
                {
                    try
                    {
                        await _backgroundSync.CancelAsync(CancellationToken.None);
                    }
                    catch (Exception)
                    {
                        // Планировщик недоступен — локальный выход важнее фоновой работы.
                    }
                }

                // Очистка намеренно не отменяется вместе с запросом (CancellationToken.None):
                // иначе отменённый выход оставил бы пару в хранилище.
                await _session.ClearAsync(CancellationToken.None);

                // Только после пары: ForgetAsync до ClearAsync оставил бы блоб, а полагаться
                // на то, что ClearAsync уберёт его вторым проходом, нельзя — уборка явная.
                // Вместе с парой умирают блоб и настройки, иначе Enabled остался бы включённым.
                if (_quickSignIn is not null)
                {
                    await _quickSignIn.ForgetAsync(CancellationToken.None);
                }
            }
        }
        finally
        {
            ApplySignedOutState();
            ErrorMessage = null;
            IsSigningOut = false;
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
    private async Task RetryProfileAsync()
    {
        if (!IsAuthenticated || IsProfileLoading)
        {
            return;
        }

        StopAutoRetryLoop();

        ProfileError = null;

        await LoadProfileAsync(silent: false, CancellationToken.None);

        TryStartAutoRetry();
    }

    /// <summary>
    /// Просит страницу открыть «Личные данные».
    /// </summary>
    [RelayCommand]
    private void EditProfile() => EditProfileRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Просит страницу открыть список конфликтов.
    /// </summary>
    [RelayCommand]
    private void OpenConflicts() => ConflictsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Просит страницу открыть экран состояния локальных данных.
    /// </summary>
    [RelayCommand]
    private void OpenOfflineStatus() => OfflineStatusRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Просит страницу открыть «Мои отзывы».
    /// </summary>
    [RelayCommand]
    private void Reviews() => ReviewsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Просит страницу открыть «Избранное».
    /// </summary>
    [RelayCommand]
    private void Favorites() => FavoritesRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Просит страницу открыть «Безопасность».
    /// </summary>
    [RelayCommand]
    private void Security() => SecurityRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Просит страницу открыть регистрацию.
    /// </summary>
    /// <remarks>
    /// Регистрация — отдельный экран, а не состояние формы входа: полей у неё вдвое больше,
    /// и возврат с неё должен оставлять вкладку «Профиль» на месте.
    /// </remarks>
    [RelayCommand]
    private void Register() => RegisterRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Просит страницу открыть «Забыли пароль?».
    /// </summary>
    /// <remarks>
    /// Ссылка стоит под полем пароля, как в диалоге входа веба: человек, который не помнит
    /// пароль, ищет её именно там. Страница живёт поверх стека «Профиля», поэтому возврат
    /// оставляет форму входа на месте.
    /// </remarks>
    [RelayCommand]
    private void ForgotPassword() => ForgotPasswordRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Просит страницу открыть заявку на роль мастера.
    /// </summary>
    /// <remarks>
    /// Строка хаба — единственный вход в заявку, поэтому команда только поднимает событие:
    /// остановка повторов, навигация и сама страница — работа страницы, а не Core.
    /// </remarks>
    [RelayCommand]
    private void OpenBarberRequest() => BarberRequestRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Просит страницу открыть администрирование.
    /// </summary>
    /// <remarks>
    /// Команда только поднимает событие: навигация и остановка повторов — работа страницы,
    /// а Core про Shell не знает.
    /// </remarks>
    [RelayCommand]
    private void OpenAdmin() => AdminRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Просит страницу открыть кабинет мастера.
    /// </summary>
    /// <remarks>
    /// Команда только поднимает событие: остановка повторов и навигация — работа страницы,
    /// а Core про Shell не знает.
    /// </remarks>
    [RelayCommand]
    private void OpenBarberCabinet() => BarberCabinetRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Включает или выключает напоминания по переключателю «Присылать напоминания».
    /// </summary>
    /// <remarks>
    /// Команда не показывает ошибку: включение без разрешения — нормальное состояние,
    /// а не сбой, и объясняется строкой под переключателем. Значение переключателя
    /// возвращается к сохранённому выбору регистратора — человек мог не дать разрешение,
    /// но сам выбор остаётся его.
    /// </remarks>
    /// <param name="enabled">Новое положение переключателя.</param>
    [RelayCommand]
    private async Task ToggleNotificationsAsync(bool enabled)
    {
        if (!_push.IsConfigured)
        {
            return;
        }

        NotificationsEnabled = enabled;

        var result = await _push.SetEnabledAsync(enabled);

        NotificationsEnabled = _push.IsUserEnabled;
        ApplyPushResult(result);
    }

    /// <summary>
    /// Открывает настройки телефона, где включаются уведомления приложения.
    /// </summary>
    [RelayCommand]
    private void OpenNotificationSettings() => _push.OpenSettings();

    /// <summary>
    /// Читает профиль и раскладывает его по свойствам экрана.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Тихой ошибкой считается ошибка при уже показанных данных: текст остаётся в
    /// <see cref="ProfileError"/>, но карточки не стираются. Первая загрузка без данных
    /// показывает состояние ошибки с «Повторить».
    /// </para>
    /// <para>
    /// Причина ошибки не стирается в начале чтения, а индикатор первой загрузки не
    /// переключается: тихая попытка цикла не имеет права гасить блок с причиной и
    /// «Повторить», иначе на каждой паузе экран мигал бы пустым местом.
    /// </para>
    /// <para>
    /// <c>401</c> — единственный ответ, который гасит сессию: пара мертва, и показывать
    /// аккаунт дальше нельзя. Сеть, <c>429</c> и <c>5xx</c> сессию не трогают.
    /// </para>
    /// </remarks>
    /// <param name="silent">Не показывать индикатор первой загрузки: данные уже на экране.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadProfileAsync(bool silent, CancellationToken cancellationToken)
    {
        _isProfileReading = true;

        if (!silent)
        {
            IsProfileLoading = true;
        }

        var kind = ApiFailureKind.None;

        try
        {
            var profile = await ReadProfileAsync(cancellationToken);

            _profileCachedAt = profile.FromCache ? profile.SavedAt : null;

            ApplyProfile(profile.Value);
            ProfileError = null;
            _profileFailureKind = ApiFailureKind.None;

            // Счётчик конфликтов — локальное чтение очереди: вход, разблокировка и delta
            // обновляют строку хаба тем же путём, что и появление страницы.
            await RefreshConflictCountAsync(cancellationToken);

            // Локальные данные могли инициализироваться или сброситься, пока экран был
            // скрыт: предупреждение хаба пересчитывается вместе с профилем.
            RefreshLocalDataState();

            // Счётчик очередей читается вторым запросом и только администратору: сводка
            // закрыта ролью, а остальным бейдж не нужен. Его сбой не портит профиль.
            await RefreshAdminPendingAsync(cancellationToken);
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Обработчик уже пробовал продлить пару: второй <c>401</c> значит, что токен мёртв.
            kind = ApiFailureKind.Terminal;

            await _session.ClearAsync(CancellationToken.None);

            ApplySignedOutState();
            ErrorMessage = SessionExpiredText;
        }
        catch (BarberSearchApiException exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);
            ProfileError = DescribeFailure(exception, ProfileLoadFailedText);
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
            ProfileError = ProfileLoadFailedText;
        }
        finally
        {
            _isProfileReading = false;

            // Тихая попытка не трогает флаг первой загрузки: он ей не принадлежит.
            if (!silent)
            {
                IsProfileLoading = false;
            }
        }

        if (kind == ApiFailureKind.None)
        {
            // Профиль уже разложен по экрану: только теперь известно, тому ли аккаунту
            // принадлежит запомненный выбор, и можно показать предложение.
            await RefreshQuickSignInRestoreAsync(cancellationToken);

            // Настоящая отмена уже прервала метод, поэтому сюда приходит только успех:
            // повторять больше нечего.
            return kind;
        }

        // Вид сбоя запоминается для каждого неуспеха, а не только для повторяемого.
        _profileFailureKind = kind;

        // Сбой пришёл, пока вкладка видна: цикл может повторить чтение сам. Если он уже
        // работает, Start ничего не сделает — второй цикл удвоил бы запросы.
        TryStartAutoRetry();

        return kind;
    }

    /// <summary>
    /// Читает профиль через кэш либо напрямую, если кэш экрану не передан.
    /// </summary>
    /// <remarks>
    /// Без <see cref="_offline"/> остаётся прежний прямой запрос: тесты и старые вызовы без
    /// кэша должны вести себя ровно так же, как до среза.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Профиль и сведения о том, взят ли он из кэша.</returns>
    private async Task<OfflineResult<MyProfileResponse>> ReadProfileAsync(CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            return new OfflineResult<MyProfileResponse>(
                await _accountApi.GetMyProfileAsync(cancellationToken),
                false,
                null);
        }

        return await _offline.ReadAsync(
            CacheKeys.User(CacheKeys.Me),
            token => _accountApi.GetMyProfileAsync(token),
            CacheDurations.UserData,
            cancellationToken);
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
        if (ProfileError is null || !_profileFailureKind.IsRetryable())
        {
            return Task.FromResult(ApiFailureKind.None);
        }

        return LoadProfileAsync(silent: true, cancellationToken);
    }

    /// <summary>
    /// Запускает цикл, если вкладка видна, а ошибка чтения профиля повторяемая.
    /// </summary>
    /// <remarks>
    /// Отдельный метод нужен потому, что «видна» — сигнал страницы, а не следствие нажатия:
    /// повтор после сбоя запускается и из завершения загрузки, но только пока вкладка видна.
    /// </remarks>
    private void TryStartAutoRetry()
    {
        if (!_isPageVisible || !IsAuthenticated || IsProfileLoading)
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
    /// Останавливает цикл, не трогая признак «вкладка видна».
    /// </summary>
    /// <remarks>
    /// Нужен кнопке «Повторить» и навигации в дочерние экраны: они останавливают фон, но
    /// вкладка остаётся видимой, и после ответа цикл имеет право запуститься снова. Публичный
    /// <see cref="StopAutoRetry"/> дополнительно помечает вкладку скрытой — для них это неверно.
    /// </remarks>
    private void StopAutoRetryLoop() => _autoRetry.Stop();

    /// <summary>
    /// Переключает строку «Пробуем снова…» вслед за состоянием цикла.
    /// </summary>
    private void OnAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _autoRetry.IsRunning;

    /// <summary>
    /// Тихо читает свою заявку на роль мастера и вносит её статус в заголовок строки.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Чтение вспомогательное: у него нет ни индикатора, ни своей ошибки на экране. Поэтому
    /// сбой ничего не прячет и не блокирует — заголовок остаётся прежним, а человек всё равно
    /// открывает страницу заявки, где ошибка показана с «Повторить».
    /// </para>
    /// <para>
    /// <c>401</c> сессию не гасит: пару проверяет чтение профиля, и второй <c>401</c> от
    /// заявки не должен выкидывать человека из аккаунта раньше профильного цикла. Для той же
    /// цели окончательный отказ, <c>401</c> в том числе, цикл заявки не взводит: повтор лишь
    /// повторит отказ.
    /// </para>
    /// <para>
    /// Мастеру и администратору заявка не читается вовсе: сервер ответил бы <c>403</c>, а
    /// строка им не показывается. Без клиента API (старый вызов без него) — тоже молча.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadBarberRequestAsync(CancellationToken cancellationToken)
    {
        if (_barberRequestsApi is null || !CanRequestBarberRole)
        {
            _barberRequestCachedAt = null;
            UpdateOfflineNotice();

            return ApiFailureKind.None;
        }

        var kind = ApiFailureKind.None;

        try
        {
            var response = await ReadBarberRequestAsync(cancellationToken);

            _barberRequestFailureKind = null;
            _barberRequestCachedAt = response.FromCache ? response.SavedAt : null;
            ApplyBarberRequest(response.Value.Request);
            UpdateOfflineNotice();
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Сессию гасит профильное чтение: заявка — вспомогательная подпись, и решать
            // судьбу входа по ней нельзя. Окончательный отказ цикла не взводит.
            kind = ApiFailureKind.Terminal;
        }
        catch (BarberSearchApiException exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Таймаут транспорта приходит отменой: для цикла это отсутствие связи.
            kind = ApiFailureKind.Transport;
        }
        catch (InvalidOperationException)
        {
            // Пустое тело ответа — нарушение контракта; повтор его не исправит.
            kind = ApiFailureKind.Terminal;
        }

        if (kind == ApiFailureKind.None)
        {
            return kind;
        }

        _barberRequestFailureKind = kind;

        // Сбой пришёл, пока вкладка видна: цикл заявки повторит именно это чтение. Профильный
        // цикл здесь не трогается — у него своя ошибка и своё состояние.
        TryStartBarberRequestAutoRetry();

        return kind;
    }

    /// <summary>
    /// Читает свою заявку через кэш либо напрямую, если кэш экрану не передан.
    /// </summary>
    /// <remarks>
    /// Отсутствие заявки — законный ответ, поэтому <c>null</c> в кэше тоже валидная запись:
    /// офлайн-хаб не теряет строку и не выдаёт чужой статус за свежий.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Заявка и сведения о том, взята ли она из кэша.</returns>
    private async Task<OfflineResult<MyBarberRequestResponse>> ReadBarberRequestAsync(
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            return new OfflineResult<MyBarberRequestResponse>(
                await _barberRequestsApi!.GetMineAsync(cancellationToken),
                false,
                null);
        }

        return await _offline.ReadAsync(
            CacheKeys.User(CacheKeys.BarberRequestMine),
            token => _barberRequestsApi!.GetMineAsync(token),
            CacheDurations.UserData,
            cancellationToken);
    }

    /// <summary>
    /// Одна попытка цикла заявки: перечитать свою заявку, не трогая профиль.
    /// </summary>
    /// <remarks>
    /// Условия перепроверяются на момент попытки: пока цикл ждал паузу, человек мог выйти, а
    /// роль могла перестать быть клиентской. Тогда повторять нечего, и цикл останавливается.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private Task<ApiFailureKind> RetryBarberRequestAttemptAsync(CancellationToken cancellationToken)
    {
        if (_barberRequestFailureKind?.IsRetryable() != true || !CanRequestBarberRole)
        {
            return Task.FromResult(ApiFailureKind.None);
        }

        return LoadBarberRequestAsync(cancellationToken);
    }

    /// <summary>
    /// Запускает цикл заявки, если вкладка видна, роль клиентская, а сбой повторяемый.
    /// </summary>
    /// <remarks>
    /// Отдельный метод зеркалит <see cref="TryStartAutoRetry"/>: «видна» — сигнал страницы, а
    /// не следствие нажатия, поэтому повтор запускается и из завершения чтения. Профильный
    /// цикл это не взводит: состояние заявки живёт только здесь.
    /// </remarks>
    private void TryStartBarberRequestAutoRetry()
    {
        if (!_isPageVisible || !IsAuthenticated || _barberRequestsApi is null || !CanRequestBarberRole)
        {
            return;
        }

        if (_barberRequestFailureKind?.IsRetryable() != true)
        {
            return;
        }

        _barberRequestRetry.Start(RetryBarberRequestAttemptAsync);
    }

    /// <summary>
    /// Переводит статус заявки в заголовок строки хаба.
    /// </summary>
    /// <remarks>
    /// Тексты — из таблицы веба (<c>frontend/src/components/barber/barber-request-status.tsx</c>):
    /// заявки нет — приглашение, дальше три решения администратора. Неизвестный статус
    /// показывается как «заявки нет»: выдумывать подпись для значения, которого клиент не
    /// знает, хуже, чем оставить вход в заявку.
    /// </remarks>
    /// <param name="request">Заявка из ответа либо <c>null</c>, если её нет.</param>
    private void ApplyBarberRequest(BarberRequestResponse? request)
    {
        if (request is null)
        {
            BarberRequestTitle = Loc.T("Стать мастером");

            return;
        }

        BarberRequestTitle = request.Status switch
        {
            BarberRequestStatus.Pending => Loc.T("Заявка на рассмотрении"),
            BarberRequestStatus.Approved => Loc.T("Заявка одобрена"),
            BarberRequestStatus.Rejected => Loc.T("Заявка отклонена"),
            _ => Loc.T("Стать мастером"),
        };
    }

    /// <summary>
    /// Читает сводку очередей для бейджа строки «Администрирование».
    /// </summary>
    /// <remarks>
    /// <para>
    /// Запрос второй и необязательный: у роли не администратора сводка закрыта, поэтому
    /// без роли он не делается вовсе. Сбой не попадает ни в <see cref="ProfileError"/>,
    /// ни в цикл автоповтора: бейдж — подсказка, а не данные экрана, и без сети строка
    /// просто остаётся без числа.
    /// </para>
    /// <para>
    /// Сумма считается здесь, а не на сервере: сводке нужен один ответ на все разделы,
    /// а хабу — разбивка, поэтому сервер отдаёт очереди по отдельности.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RefreshAdminPendingAsync(CancellationToken cancellationToken)
    {
        if (_adminSummaryApi is null || !IsAdmin)
        {
            AdminPendingCount = 0;
            _adminSummaryCachedAt = null;
            UpdateOfflineNotice();

            return;
        }

        try
        {
            var summary = await ReadAdminSummaryAsync(cancellationToken);

            _adminSummaryCachedAt = summary.FromCache ? summary.SavedAt : null;
            AdminPendingCount = summary.Value.Reviews.PendingCount
                + summary.Value.Photos.PendingAvatarsCount
                + summary.Value.Photos.PendingPortfolioCount
                + summary.Value.Barbers.UnverifiedCount
                + summary.Value.BarberRequests.PendingCount;
        }
        catch (Exception)
        {
            // Молча: сводка — украшение строки, у неё нет ни своего состояния, ни «Повторить».
            AdminPendingCount = 0;
            _adminSummaryCachedAt = null;
        }

        UpdateOfflineNotice();
    }

    /// <summary>
    /// Читает сводку очередей через кэш либо напрямую, если кэш экрану не передан.
    /// </summary>
    /// <remarks>
    /// Сводка — единственный источник бейджа, поэтому офлайн она показывает последнее
    /// сохранённое число, а не обнуляет строку; сбой чтения по-прежнему молча даёт ноль.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Сводка и сведения о том, взята ли она из кэша.</returns>
    private async Task<OfflineResult<AdminSummaryResponse>> ReadAdminSummaryAsync(
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            return new OfflineResult<AdminSummaryResponse>(
                await _adminSummaryApi!.GetSummaryAsync(cancellationToken),
                false,
                null);
        }

        return await _offline.ReadAsync(
            CacheKeys.User(CacheKeys.AdminSummary),
            token => _adminSummaryApi!.GetSummaryAsync(token),
            CacheDurations.UserData,
            cancellationToken);
    }

    /// <summary>
    /// Пересчитывает пометку о сохранённых данных по тому, что реально показано на экране.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Учитываются только видимые источники: профиль (без него хаба нет), строка заявки у
    /// клиента и бейдж у администратора. Профиль без роли клиента или администратора не
    /// показывает ни заявки, ни бейджа, поэтому их кэшированные копии пометку не включают.
    /// </para>
    /// <para>
    /// Если показано несколько кэшированных копий, берётся самая старая: пометка должна
    /// честно говорить о худшем возрасте данных на экране, а не о лучшем.
    /// </para>
    /// </remarks>
    private void UpdateOfflineNotice()
    {
        DateTimeOffset? earliest = _profile is null ? null : _profileCachedAt;

        if (CanRequestBarberRole)
        {
            earliest = Earliest(earliest, _barberRequestCachedAt);
        }

        if (IsAdmin && HasAdminPending)
        {
            earliest = Earliest(earliest, _adminSummaryCachedAt);
        }

        if (earliest == _offlineSavedAt)
        {
            return;
        }

        _offlineSavedAt = earliest;

        OnPropertyChanged(nameof(OfflineNotice));
        OnPropertyChanged(nameof(HasOfflineNotice));
    }

    /// <summary>
    /// Выбирает более ранний из двух моментов сохранения.
    /// </summary>
    /// <param name="left">Первый момент или <c>null</c>.</param>
    /// <param name="right">Второй момент или <c>null</c>.</param>
    /// <returns>Самый ранний из заданных моментов либо <c>null</c>.</returns>
    private static DateTimeOffset? Earliest(DateTimeOffset? left, DateTimeOffset? right)
    {
        if (left is null)
        {
            return right;
        }

        if (right is null)
        {
            return left;
        }

        return left <= right ? left : right;
    }

    /// <summary>
    /// Раскладывает профиль по свойствам хаба.
    /// </summary>
    private void ApplyProfile(MyProfileResponse profile)
    {
        _profile = profile;

        ProfileEmail = profile.Email;
        DisplayName = AccountText.DisplayName(profile);
        Initials = AccountText.Initials(profile);
        RoleText = AccountText.RoleText(profile.Role);
        IsEmailVerified = profile.IsEmailVerified;
        EmailStatusText = profile.IsEmailVerified
            ? Loc.T("Адрес подтверждён.")
            : Loc.T("Адрес не подтверждён.");

        // Строка «Стать мастером» — только клиенту: мастеру и администратору сервер ответил бы
        // 403, и предлагать действие, которое запрещено, нельзя.
        CanRequestBarberRole = profile.Role == UserRole.Customer;

        // Кабинет — только мастеру. Профиль мастера может быть ещё не создан: кабинет
        // объяснит это сам и предложит онбординг, поэтому одного признака роли достаточно.
        IsBarber = profile.Role == UserRole.Barber;

        // Строка администрирования — только администратору: раздел закрыт политикой AdminOnly,
        // а строка, ведущая на «нет доступа», обещает то, чего нет.
        IsAdmin = profile.Role == UserRole.Admin;

        if (!IsAdmin)
        {
            AdminPendingCount = 0;
        }

        // Показ хаба зависит от наличия профиля и email: одно уведомление на оба.
        OnPropertyChanged(nameof(IsProfileVisible));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowProfileLoading));
        OnPropertyChanged(nameof(ShowProfileError));

        // Пометка зависит от роли и загруженности профиля: пересчитываем после их смены.
        UpdateOfflineNotice();
    }

    /// <summary>
    /// Сверяет состояние push с телефоном и сервером.
    /// </summary>
    /// <remarks>
    /// Первый вызов после входа — единственное место, где запрашивается разрешение на
    /// уведомления: <c>EnsureRegisteredAsync</c> делает это сам, а экран только показывает
    /// результат. Без <c>push.json</c> метод не делает ничего, поэтому настройка не появляется
    /// и разрешение не спрашивается.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RefreshNotificationsAsync(CancellationToken cancellationToken)
    {
        if (!_push.IsConfigured)
        {
            return;
        }

        try
        {
            NotificationsEnabled = _push.IsUserEnabled;

            var result = await _push.EnsureRegisteredAsync(cancellationToken);

            ApplyPushResult(result);
        }
        catch (Exception)
        {
            // Метод запускается без ожидания: сбой push не должен становиться
            // необработанным исключением в фоне. Регистратор и сам не бросает — это страховка.
        }
    }

    /// <summary>
    /// Переводит состояние токена в строку под переключателем.
    /// </summary>
    /// <remarks>
    /// Тексты — только для двух случаев, когда человеку есть что сделать: запрещённое
    /// разрешение (включить в настройках) и устройство без сервисов Google Play. Временный
    /// сбой сети, успех и выключенный переключатель молчат: подсказка на каждый визит была
    /// бы шумом, а «недоступно на устройстве» было бы неправдой при обычном обрыве связи.
    /// </remarks>
    private void ApplyPushResult(PushTokenResult result)
    {
        switch (result.Status)
        {
            case PushTokenStatus.Denied:
                NotificationsStatusText = Loc.T(
                    "Уведомления выключены в настройках телефона. Разрешите их, чтобы получать напоминания.");
                ShowNotificationSettings = true;
                break;

            case PushTokenStatus.Unavailable:
                NotificationsStatusText = Loc.T("Уведомления недоступны на этом устройстве");
                ShowNotificationSettings = false;
                break;

            default:
                // Available, Disabled и TransientFailure: показывать нечего, попытка повторится.
                NotificationsStatusText = string.Empty;
                ShowNotificationSettings = false;
                break;
        }
    }

    /// <summary>
    /// Переводит отказ входа в текст для пользователя.
    /// </summary>
    /// <remarks>
    /// Ветвление только по статусу и публичным кодам, никогда по <c>detail</c>. Порядок
    /// проверок повторяет веб: лимит раньше кодов, <c>401</c> — после них.
    /// </remarks>
    private static string DescribeSignInError(BarberSearchApiException exception)
    {
        if (exception.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return TooManyAttemptsText;
        }

        if (exception.ErrorCodes.Contains(ApiErrorCodes.Auth.LockedOut, StringComparer.Ordinal))
        {
            return LockedOutText;
        }

        if (exception.ErrorCodes.Contains(InactiveCode, StringComparer.Ordinal))
        {
            return InactiveText;
        }

        if (exception.ErrorCodes.Contains(InvalidCredentialsCode, StringComparer.Ordinal)
            || exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            return InvalidCredentialsText;
        }

        return SignInFailedText;
    }

    /// <summary>
    /// Переводит сбой чтения профиля в текст, не показывая английский <c>detail</c>.
    /// </summary>
    private static string DescribeFailure(BarberSearchApiException exception, string fallback) =>
        exception.StatusCode == HttpStatusCode.TooManyRequests
            ? Loc.T("Слишком много запросов. Подождите минуту и повторите.")
            : fallback;
}
