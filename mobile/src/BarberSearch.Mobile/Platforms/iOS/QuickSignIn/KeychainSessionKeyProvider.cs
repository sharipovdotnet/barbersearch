using System.Security.Cryptography;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;
using Foundation;
using LocalAuthentication;
using Security;

namespace BarberSearch.Mobile.Auth;

/// <summary>
/// Ключ данных <c>K</c> в Keychain: элемент с <c>UserPresence</c>, который система открывает
/// Face ID, Touch ID или код-паролем устройства.
/// </summary>
/// <remarks>
/// <para>
/// Чтение закрывает сама система. Элемент создаётся с <c>SecAccessControl</c> и флагом
/// <c>UserPresence</c>, поэтому <c>SecItemCopyMatching</c> показывает системный диалог и отдаёт
/// байты только после подтверждения. <c>LAContext.EvaluatePolicy</c> для чтения не используется:
/// подтверждение принадлежит элементу Keychain, а «сначала подтвердить, потом прочитать»
/// оставляло бы в нашем коде окно, в котором байты доступны без подтверждения.
/// </para>
/// <para>
/// Запись и перезапись элемента диалога не показывают: ACL проверяется при чтении, а не при
/// записи. На этом держится инвариант про refresh — пара перевыпускается на каждом обновлении
/// токена, и Face ID каждые 15 минут был бы невыносим. Ключ читается один раз за процесс и
/// живёт в памяти до его конца; убийство процесса = следующий вход требует биометрии снова.
/// </para>
/// <para>
/// Чтение Keychain блокирует поток до закрытия системного диалога, поэтому уходит на поток пула:
/// иначе интерфейс замирал бы на всё время подтверждения. Запись и удаление — там же, чтобы
/// единообразно не зависеть от состояния вызывающего потока.
/// </para>
/// <para>
/// Ключ не пишется ни в лог, ни в исключение: в тексте ошибок его нет, а сам массив живёт только
/// в памяти и в защищённом элементе Keychain.
/// </para>
/// </remarks>
public sealed class KeychainSessionKeyProvider : ISessionKeyProvider
{
    /// <summary>
    /// Длина ключа данных <c>K</c>: 32 случайных байта, то есть AES-256.
    /// </summary>
    private const int KeyLength = 32;

    /// <summary>
    /// Имя элемента Keychain. Одно на приложение и одно на ключ: сервис отделяет его от чужих
    /// элементов, имя — от будущих записей вроде ключа уведомлений.
    /// </summary>
    private const string KeyAccount = "auth.quick.key";

    /// <summary>
    /// Сервис элемента — идентификатор бандла: после переименования пакета старый элемент просто
    /// перестаёт находиться, а не открывает чужой ключ.
    /// </summary>
    private static readonly string KeyService =
        NSBundle.MainBundle.BundleIdentifier ?? string.Empty;

    private readonly object _gate = new();

    private byte[]? _unlockedKey;
    private volatile SessionKeyFailure _lastFailure;
    private volatile BiometryKind _kind;

    /// <summary>
    /// Вид биометрии по последней проверке доступности.
    /// </summary>
    /// <remarks>
    /// <see cref="LAContext.BiometryType"/> надёжен только после <c>CanEvaluatePolicy</c>,
    /// поэтому значение запоминает <see cref="CheckAsync"/>, а не отдельный <c>LAContext</c>:
    /// до первой проверки честно <see cref="BiometryKind.Unknown"/> и кнопка говорит
    /// «Войти по биометрии».
    /// </remarks>
    public BiometryKind Kind => _kind;

    /// <summary>
    /// Причина последнего отказа <see cref="GetKeyAsync"/> или <see cref="CreateKeyAsync"/>.
    /// </summary>
    /// <remarks>
    /// Значение сбрасывается в <see cref="SessionKeyFailure.None"/> в начале каждого публичного
    /// вызова: иначе экран прочитал бы причину прошлого диалога.
    /// </remarks>
    public SessionKeyFailure LastFailure => _lastFailure;

    /// <summary>
    /// Проверяет готовность платформы, не показывая ни одного диалога.
    /// </summary>
    /// <remarks>
    /// Сначала спрашивается <see cref="LAPolicy.DeviceOwnerAuthentication"/>: его отказ с
    /// <see cref="LAStatus.PasscodeNotSet"/> означает, что кода-пароля нет, а без него
    /// <c>WhenPasscodeSetThisDeviceOnly</c> элемент не создаётся. Затем —
    /// <see cref="LAPolicy.DeviceOwnerAuthenticationWithBiometrics"/>: так различаются «датчика
    /// нет» и «датчик есть, но отпечаток или лицо не добавлены», и экран скажет, что именно
    /// поправить в настройках телефона.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Готовность и причина, если она не готова.</returns>
    public Task<SessionKeyAvailability> CheckAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _lastFailure = SessionKeyFailure.None;

        return Task.FromResult(EvaluateAvailability());
    }

    /// <summary>
    /// Отдаёт ключ: копию из памяти без диалога или байты из Keychain после подтверждения.
    /// </summary>
    /// <remarks>
    /// Копия в памяти — главный путь: после первого подтверждения пара пишется ключом из памяти,
    /// и фоновый refresh не показывает диалог (инвариант 4). Keychain спрашивается только пока
    /// ключа этого запуска нет.
    /// </remarks>
    /// <param name="reason">
    /// Описание для системного диалога. На iOS не используется: текст диалога задаёт ACL элемента,
    /// а не приложение. Параметр остаётся ради общего порта.
    /// </param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Копия ключа или <c>null</c>; причина — в <see cref="LastFailure"/>.</returns>
    public async Task<byte[]?> GetKeyAsync(
        string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reason);

        cancellationToken.ThrowIfCancellationRequested();

        _lastFailure = SessionKeyFailure.None;

        if (TryGetUnlockedKey() is { } unlocked)
        {
            return unlocked;
        }

        var key = await Task.Run(ReadKey, cancellationToken).ConfigureAwait(false);

        if (key is null)
        {
            return null;
        }

        StoreUnlockedKey(key);

        return (byte[])key.Clone();
    }

    /// <summary>
    /// Создаёт новый <c>K</c>, заменяя прежний элемент, и оставляет его разблокированным.
    /// </summary>
    /// <remarks>
    /// Диалога нет, и это не упущение: запись элемента с ACL подтверждения не требует.
    /// Без кэша в памяти первый же <c>SealAsync</c> не смог бы зашифровать пару — он берёт ключ
    /// через <see cref="GetUnlockedKeyAsync"/> и диалог там запрещён.
    /// </remarks>
    /// <param name="reason">
    /// Описание для системного диалога. На iOS не используется: диалога при записи нет.
    /// Параметр остаётся ради общего порта.
    /// </param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Новый ключ или <c>null</c>; причина — в <see cref="LastFailure"/>.</returns>
    public async Task<byte[]?> CreateKeyAsync(
        string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reason);

        cancellationToken.ThrowIfCancellationRequested();

        _lastFailure = SessionKeyFailure.None;

        var key = RandomNumberGenerator.GetBytes(KeyLength);

        if (!await Task.Run(() => WriteKey(key), cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        StoreUnlockedKey(key);

        return (byte[])key.Clone();
    }

    /// <summary>
    /// Возвращает уже разблокированный ключ этого запуска, не трогая Keychain.
    /// </summary>
    /// <remarks>
    /// Отдельный путь, а не <see cref="GetKeyAsync"/> с пустой причиной: запись пары идёт из
    /// фонового refresh, где системный диалог запрещён. <c>null</c> означает «ключ этого запуска
    /// ещё не разблокирован», и запись обязана молча ничего не делать.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Копия ключа или <c>null</c>.</returns>
    public Task<byte[]?> GetUnlockedKeyAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _lastFailure = SessionKeyFailure.None;

        return Task.FromResult(TryGetUnlockedKey());
    }

    /// <summary>
    /// Уничтожает элемент Keychain и копию ключа в памяти.
    /// </summary>
    /// <remarks>
    /// Копия в памяти чистится в любом случае, даже если Keychain не отдал элемент на удаление:
    /// иначе следующий <c>SealAsync</c> записал бы блоб ключом, защищённой копии которого на
    /// диске уже нет, и после перезапуска такая пара не открылась бы. Неудача удаления при этом
    /// не попадает в <see cref="LastFailure"/>: порт описывает его как причину отказа чтения и
    /// создания, а осиротевший элемент без блоба ничего не открывает.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task DeleteKeyAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _lastFailure = SessionKeyFailure.None;

        ClearUnlockedKey();

        await Task.Run(RemoveKey, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Спрашивает у системы, можно ли подтвердить личность, и запоминает вид биометрии.
    /// </summary>
    /// <remarks>
    /// <c>CanEvaluatePolicy</c> диалога не показывает — это и нужно проверке доступности.
    /// Исключение LocalAuthentication не роняет экран (§2, инвариант 9): «нет железа» — тот же
    /// ответ, при котором настройку быстрого входа не показывают.
    /// </remarks>
    private SessionKeyAvailability EvaluateAvailability()
    {
        try
        {
            using var context = new LAContext();

            var deviceOwner = context.CanEvaluatePolicy(
                LAPolicy.DeviceOwnerAuthentication,
                out var deviceOwnerError);

            // Вид биометрии известен только после первой проверки политики.
            _kind = MapBiometryKind(context.BiometryType);

            if (!deviceOwner && IsError(deviceOwnerError, LAStatus.PasscodeNotSet))
            {
                return SessionKeyAvailability.NoDeviceCredential;
            }

            var biometrics = context.CanEvaluatePolicy(
                LAPolicy.DeviceOwnerAuthenticationWithBiometrics,
                out var biometricsError);

            if (biometrics)
            {
                return SessionKeyAvailability.Available;
            }

            return IsError(biometricsError, LAStatus.BiometryNotEnrolled)
                ? SessionKeyAvailability.NothingEnrolled
                : SessionKeyAvailability.NoHardware;
        }
        catch (Exception)
        {
            return SessionKeyAvailability.NoHardware;
        }
    }

    /// <summary>
    /// Читает элемент Keychain; систему диалога не обойти.
    /// </summary>
    private byte[]? ReadKey()
    {
        try
        {
            using var query = CreateQuery();

            // Запрос возвращает данные элемента, а не его атрибуты: QueryAsRecord сам просит
            // kSecReturnData и один результат. ACL на элементе заставляет систему спросить
            // Face ID / Touch ID / код-пароль прежде, чем отдать эти байты.
            using var match = SecKeyChain.QueryAsRecord(query, out var status);

            if (status != SecStatusCode.Success)
            {
                _lastFailure = MapReadFailure(status);

                return null;
            }

            using var data = match?.ValueData;

            if (data is null || data.Length != (nuint)KeyLength)
            {
                // Элемент есть, но ключ в нём не наш: расшифровать блоб таким ключом нельзя,
                // а «привязка жива» было бы неправдой. Мусор уберёт DeleteKeyAsync вызывающего.
                _lastFailure = SessionKeyFailure.Unavailable;

                return null;
            }

            return data.ToArray();
        }
        catch (Exception)
        {
            // Сбой платформы — «быстрый вход недоступен», а не падение экрана (§2, инвариант 9).
            _lastFailure = SessionKeyFailure.Unavailable;

            return null;
        }
    }

    /// <summary>
    /// Записывает элемент с <c>UserPresence</c>, не показывая диалога.
    /// </summary>
    /// <remarks>
    /// Перезапись — это удалить и добавить: <c>SecItemUpdate</c> не меняет ACL, а с ним и правило
    /// подтверждения. Ни удаление, ни добавление пользователя не спрашивают.
    /// </remarks>
    private bool WriteKey(byte[] key)
    {
        try
        {
            // Доступность задаётся внутри SecAccessControl: kSecAttrAccessible и
            // kSecAttrAccessControl взаимоисключающие, вместе они дают errSecParam (-50).
            using var accessControl = new SecAccessControl(
                SecAccessible.WhenPasscodeSetThisDeviceOnly,
                SecAccessControlCreateFlags.UserPresence);

            using var value = NSData.FromArray(key);

            using var record = new SecRecord(SecKind.GenericPassword)
            {
                Service = KeyService,
                Account = KeyAccount,
                AccessControl = accessControl,
                ValueData = value,
            };

            using var search = CreateQuery();

            SecKeyChain.Remove(search);

            var status = SecKeyChain.Add(record);

            if (status == SecStatusCode.DuplicateItem)
            {
                // Удаление могло не пройти (например, устройство заперто): пробуем ещё раз,
                // иначе старый ключ остался бы рядом с новым блобом и не открыл бы его.
                SecKeyChain.Remove(search);
                status = SecKeyChain.Add(record);
            }

            if (status != SecStatusCode.Success)
            {
                // Элемент WhenPasscodeSetThisDeviceOnly не создаётся без кода-пароля: Keychain
                // отвечает errSecAuthFailed (-25293). Любая неудача записи значит одно — ключа
                // нет, и быстрый вход включать не на чем.
                _lastFailure = SessionKeyFailure.Unavailable;

                return false;
            }

            return true;
        }
        catch (Exception)
        {
            _lastFailure = SessionKeyFailure.Unavailable;

            return false;
        }
    }

    /// <summary>
    /// Удаляет элемент; «элемента нет» — не ошибка.
    /// </summary>
    private bool RemoveKey()
    {
        try
        {
            using var query = CreateQuery();

            var status = SecKeyChain.Remove(query);

            return status is SecStatusCode.Success or SecStatusCode.ItemNotFound;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Собирает запрос на наш единственный элемент: класс, сервис и имя.
    /// </summary>
    private static SecRecord CreateQuery() =>
        new(SecKind.GenericPassword)
        {
            Service = KeyService,
            Account = KeyAccount,
        };

    /// <summary>
    /// Проверяет, что <c>NSError</c> — ожидаемый отказ LocalAuthentication.
    /// </summary>
    private static bool IsError(NSError? error, LAStatus status) =>
        error is not null && (long)error.Code == (long)status;

    /// <summary>
    /// Переводит <see cref="LABiometryType"/> в вид биометрии для подписи кнопки.
    /// </summary>
    /// <remarks>
    /// <c>OpticId</c> на телефонах не встречается, а <c>Iris</c> в порте есть на будущее: здесь
    /// он не отображается, и кнопка честно говорит «Войти по биометрии».
    /// </remarks>
    private static BiometryKind MapBiometryKind(LABiometryType type) => type switch
    {
        LABiometryType.FaceId => BiometryKind.Face,
        LABiometryType.TouchId => BiometryKind.Fingerprint,
        _ => BiometryKind.Unknown,
    };

    /// <summary>
    /// Переводит статус Keychain в причину отказа.
    /// </summary>
    /// <remarks>
    /// Соответствие намеренно неполное, потому что коды Keychain беднее наших состояний:
    /// <list type="bullet">
    /// <item><c>errSecUserCanceled</c> (-128) — человек нажал «Отмена»; <c>errSecInteractionNotAllowed</c>
    /// (-25308) — диалог был невозможен (устройство заперто, приложение в фоне). Оба —
    /// <see cref="SessionKeyFailure.Denied"/>: попытку не тратим, блоб остаётся;</item>
    /// <item><c>errSecAuthFailed</c> (-25293) — не тот палец или лицо:
    /// <see cref="SessionKeyFailure.Failed"/>, попытку тратим;</item>
    /// <item><c>errSecItemNotFound</c> (-25300) — элемента нет, в том числе после удаления
    /// кода-пароля: Keychain сам уничтожает элементы <c>WhenPasscodeSetThisDeviceOnly</c>.
    /// Отдельного «Missing» в <see cref="SessionKeyFailure"/> нет, поэтому
    /// <see cref="SessionKeyFailure.Unavailable"/>: привязка сломана, человек входит по паролю;</item>
    /// <item>всё остальное (<c>errSecParam</c>, отсутствие доступа) —
    /// <see cref="SessionKeyFailure.Unavailable"/>: подтверждение сейчас невозможно.</item>
    /// </list>
    /// <see cref="SessionKeyFailure.LockedOut"/> и <see cref="SessionKeyFailure.Invalidated"/>
    /// здесь не появляются: <c>UserPresence</c> сразу предлагает код-пароль вместо блокировки, а
    /// новый отпечаток в системе не инвалидирует элемент <c>UserPresence</c> — для этого нужен
    /// <c>BiometryCurrentSet</c>, который сломал бы перезапись блоба без диалога.
    /// </remarks>
    private static SessionKeyFailure MapReadFailure(SecStatusCode status) => status switch
    {
        SecStatusCode.UserCanceled => SessionKeyFailure.Denied,
        SecStatusCode.InteractionNotAllowed => SessionKeyFailure.Denied,
        SecStatusCode.AuthFailed => SessionKeyFailure.Failed,
        SecStatusCode.ItemNotFound => SessionKeyFailure.Unavailable,
        _ => SessionKeyFailure.Unavailable,
    };

    /// <summary>
    /// Отдаёт копию разблокированного ключа: массив в кэше не должен меняться вызывающим.
    /// </summary>
    private byte[]? TryGetUnlockedKey()
    {
        lock (_gate)
        {
            return _unlockedKey is null ? null : (byte[])_unlockedKey.Clone();
        }
    }

    /// <summary>
    /// Запоминает ключ до конца процесса.
    /// </summary>
    private void StoreUnlockedKey(byte[] key)
    {
        lock (_gate)
        {
            _unlockedKey = key;
        }
    }

    /// <summary>
    /// Забывает ключ этого запуска: следующий вход снова спросит биометрию.
    /// </summary>
    private void ClearUnlockedKey()
    {
        lock (_gate)
        {
            _unlockedKey = null;
        }
    }
}
