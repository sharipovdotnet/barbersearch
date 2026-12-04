using System.Security.Cryptography;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Hardware.Biometrics;
using Android.Hardware.Fingerprints;
using Android.OS;
using Android.Security.Keystore;
using AndroidX.Fragment.App;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;
using BarberSearch.Mobile.Core.Formatting;
using Java.Security;
using Java.Util.Concurrent;
using ICharSequence = Java.Lang.ICharSequence;
using Javax.Crypto;
using Javax.Crypto.Spec;
using Microsoft.Maui.ApplicationModel;
using JCipherMode = Javax.Crypto.CipherMode;

namespace BarberSearch.Mobile.Auth;

/// <summary>
/// Ключ данных <c>K</c> в Android Keystore: завёрнут ключом <c>K_auth</c>, который открывается
/// только системным диалогом.
/// </summary>
/// <remarks>
/// <para>
/// <c>K</c> — 32 случайных байта, которые создаются один раз при включении быстрого входа. На
/// диск он попадает только завёрнутым ключом Keystore: <c>SecureStorage</c> хранит шифротекст
/// и IV, а открытые байты живут в этом провайдере до конца процесса. Убийство процесса значит,
/// что следующий вход снова требует отпечаток или лицо.
/// </para>
/// <para>
/// Почему конверт, а не «шифровать пару ключом Keystore напрямую»: пара перевыпускается на
/// каждом refresh, а ключ с подтверждением на каждое использование показал бы диалог каждые
/// 15 минут. Подтверждение открывает <c>K</c> один раз, дальше записи идут с копией в памяти
/// (см. <see cref="GetUnlockedKeyAsync"/>) и диалога не показывают.
/// </para>
/// <para>
/// Почему диалог обязателен и для создания, и для чтения: ключ <c>K_auth</c> создан с
/// <c>SetUserAuthenticationRequired(true)</c>, и Keystore не даст им воспользоваться без
/// <see cref="BiometricPrompt.CryptoObject"/>. Просто «спросить отпечаток» и потом взять ключ
/// нельзя — шифр должен быть привязан к подтверждению до <c>DoFinal</c>.
/// </para>
/// <para>
/// Причина последнего отказа важна политике трёх попыток: неверный отпечаток и системный
/// локаут тратят попытку, а отказ и системная отмена — нет. Поэтому каждый путь возврата
/// выставляет <see cref="LastFailure"/>.
/// </para>
/// </remarks>
public sealed class KeystoreSessionKeyProvider : ISessionKeyProvider
{
    /// <summary>
    /// Имя провайдера Android Keystore.
    /// </summary>
    private const string AndroidKeyStoreProvider = "AndroidKeyStore";

    /// <summary>
    /// Псевдоним <c>K_auth</c>; префикс отделяет наш ключ от ключей библиотек.
    /// </summary>
    private const string KeyAlias = "barbersearch.quick.key";

    /// <summary>
    /// Единственное допустимое преобразование: AES-256-GCM с тегом в конце.
    /// </summary>
    private const string AesGcmTransformation = "AES/GCM/NoPadding";

    /// <summary>
    /// Ключ <see cref="SecureStorage"/> с завёрнутым <c>K</c>: блоб и IV лежат раздельно, потому
    /// что <c>SecureStorage</c> — хранилище строк, а не байтов.
    /// </summary>
    private const string WrappedKeyStorageKey = "auth.quick.wrappedkey";

    /// <summary>
    /// Ключ <see cref="SecureStorage"/> с IV шифрования <c>K</c>.
    /// </summary>
    private const string IvStorageKey = "auth.quick.iv";

    /// <summary>
    /// Размер ключа данных <c>K</c> в байтах: AES-256.
    /// </summary>
    private const int DataKeySize = 32;

    /// <summary>
    /// Размер <c>K_auth</c> в битах.
    /// </summary>
    private const int AuthKeySizeBits = 256;

    /// <summary>
    /// Длина тега GCM в битах.
    /// </summary>
    private const int TagSizeBits = 128;

    /// <summary>
    /// <c>BiometricPrompt.ERROR_HW_UNAVAILABLE</c>.
    /// </summary>
    private const int ErrorHardwareUnavailable = 1;

    /// <summary>
    /// <c>BiometricPrompt.ERROR_CANCELED</c>: системная отмена (звонок, уход в фон).
    /// </summary>
    private const int ErrorCanceled = 5;

    /// <summary>
    /// <c>BiometricPrompt.ERROR_LOCKOUT</c>.
    /// </summary>
    private const int ErrorLockout = 7;

    /// <summary>
    /// <c>BiometricPrompt.ERROR_LOCKOUT_PERMANENT</c>.
    /// </summary>
    private const int ErrorLockoutPermanent = 9;

    /// <summary>
    /// <c>BiometricPrompt.ERROR_USER_CANCELED</c>.
    /// </summary>
    private const int ErrorUserCanceled = 10;

    /// <summary>
    /// <c>BiometricPrompt.ERROR_NO_BIOMETRICS</c>.
    /// </summary>
    private const int ErrorNoBiometrics = 11;

    /// <summary>
    /// <c>BiometricPrompt.ERROR_HW_NOT_PRESENT</c>.
    /// </summary>
    private const int ErrorHardwareNotPresent = 12;

    /// <summary>
    /// <c>BiometricPrompt.ERROR_NEGATIVE_BUTTON</c>.
    /// </summary>
    /// <remarks>
    /// В перечислении <see cref="BiometricErrorCode"/> этого значения нет, хотя система его
    /// присылает, если негативная кнопка задана текстом. Наша кнопка задана слушателем, но
    /// число поддерживается на случай, если платформа всё же пришлёт ошибку.
    /// </remarks>
    private const int ErrorNegativeButton = 13;

    /// <summary>
    /// Развёрнутый <c>K</c> этого процесса; <c>null</c> — ключ ещё не разблокирован.
    /// </summary>
    /// <remarks>
    /// Поле меняется только целиком через <see cref="Interlocked"/>/<see cref="Volatile"/>:
    /// массив после создания не изменяется, поэтому читателю достаточно ссылки. Наружу
    /// отдаётся копия, чтобы вызывающий не мог случайно затереть кэш.
    /// </remarks>
    private byte[]? _unlockedKey;

    /// <inheritdoc />
    public BiometryKind Kind
    {
        get
        {
            var packageManager = Platform.AppContext.PackageManager;

            if (packageManager is null)
            {
                return BiometryKind.Unknown;
            }

            var hasFingerprint = packageManager.HasSystemFeature(PackageManager.FeatureFingerprint);
            var hasFace = packageManager.HasSystemFeature(PackageManager.FeatureFace);

            // Лицо называем лицом, только если отпечатка в телефоне нет: на устройствах с обоими
            // датчиками системный диалог чаще подписан отпечатком, и «Войти по Face ID» было бы
            // неправдой.
            if (hasFace && !hasFingerprint)
            {
                return BiometryKind.Face;
            }

            return hasFingerprint ? BiometryKind.Fingerprint : BiometryKind.Unknown;
        }
    }

    /// <inheritdoc />
    public SessionKeyFailure LastFailure { get; private set; }

    /// <inheritdoc />
    public Task<SessionKeyAvailability> CheckAsync(CancellationToken cancellationToken = default)
    {
        LastFailure = SessionKeyFailure.None;
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(CheckAvailability());
    }

    /// <inheritdoc />
    public async Task<byte[]?> GetKeyAsync(string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reason);

        LastFailure = SessionKeyFailure.None;
        cancellationToken.ThrowIfCancellationRequested();

        // Ключ уже разблокирован в этом процессе — диалога нет. Именно на этом держится refresh:
        // пара перевыпускается каждые несколько минут, и подтверждение на каждую запись было бы
        // невыносимым.
        var unlocked = CopyUnlockedKey();

        if (unlocked is not null)
        {
            return unlocked;
        }

        if (CheckAvailability() != SessionKeyAvailability.Available)
        {
            // Причину «чего именно не хватает» экран берёт из CheckAsync: здесь достаточно
            // того, что подтверждение сейчас невозможно.
            LastFailure = SessionKeyFailure.Unavailable;

            return null;
        }

        var (wrapped, iv) = await ReadWrappedAsync().ConfigureAwait(false);

        if (wrapped is null || iv is null)
        {
            // Конверта нет или он не разбирается: ключ существовал только ради блоба, и
            // оставлять мусор в Keystore и SecureStorage незачем.
            LastFailure = SessionKeyFailure.Invalidated;
            DeleteKeyMaterials();

            return null;
        }

        IKey? key;

        try
        {
            key = LoadKeystoreKey();
        }
        catch (Exception)
        {
            // Ключ есть в SecureStorage, но Keystore его не отдаёт: он мёртв или уничтожен.
            key = null;
        }

        if (key is null)
        {
            LastFailure = SessionKeyFailure.Invalidated;
            DeleteKeyMaterials();

            return null;
        }

        try
        {
            var cipher = Cipher.GetInstance(AesGcmTransformation);

            if (cipher is null)
            {
                LastFailure = SessionKeyFailure.Unavailable;

                return null;
            }

            // GCM в JCE проверяет тег в DoFinal. IV берём из конверта: без него расшифровать
            // блоб нельзя, и параметр должен быть выставлен до диалога, чтобы CryptoObject
            // относился уже к операции расшифрования.
            cipher.Init(JCipherMode.DecryptMode, key, new GCMParameterSpec(TagSizeBits, iv));

            var result = await AuthenticateAsync(cipher, wrapped, reason, cancellationToken)
                .ConfigureAwait(false);

            if (result.Failure != SessionKeyFailure.None)
            {
                LastFailure = result.Failure;

                return null;
            }

            var plaintext = result.Output;

            if (plaintext is null || plaintext.Length != DataKeySize)
            {
                if (plaintext is not null)
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }

                LastFailure = SessionKeyFailure.Failed;

                return null;
            }

            SetUnlockedKey(plaintext);

            return (byte[])plaintext.Clone();
        }
        catch (KeyPermanentlyInvalidatedException)
        {
            // В системе появилась новая биометрия: ключ уже не оживить, привязку надо снимать.
            LastFailure = SessionKeyFailure.Invalidated;
            DeleteKeyMaterials();

            return null;
        }
        catch (GeneralSecurityException)
        {
            // Сюда попадают несовпадение тега, испорченный IV и прочие отказы шифра: попытка
            // считается, привязку не трогаем, но ключ наружу не отдаём.
            LastFailure = SessionKeyFailure.Failed;

            return null;
        }
        catch (Exception)
        {
            LastFailure = SessionKeyFailure.Unavailable;

            return null;
        }
    }

    /// <inheritdoc />
    public async Task<byte[]?> CreateKeyAsync(string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reason);

        LastFailure = SessionKeyFailure.None;
        cancellationToken.ThrowIfCancellationRequested();

        if (CheckAvailability() != SessionKeyAvailability.Available)
        {
            LastFailure = SessionKeyFailure.Unavailable;

            return null;
        }

        // Старый ключ и его конверт больше не нужны: новый K заменяет прежний целиком.
        DeleteKeyMaterials();

        var key = RandomNumberGenerator.GetBytes(DataKeySize);
        var created = false;

        try
        {
            var authKey = CreateKeystoreKey();

            if (authKey is null)
            {
                LastFailure = SessionKeyFailure.Unavailable;

                return null;
            }

            var cipher = Cipher.GetInstance(AesGcmTransformation);

            if (cipher is null)
            {
                LastFailure = SessionKeyFailure.Unavailable;

                return null;
            }

            // Для шифрования GCM сам генерирует IV при Init: задавать его здесь нельзя, иначе
            // IV перестал бы быть случайным, а его всё равно надо сохранить вместе с блобом.
            cipher.Init(JCipherMode.EncryptMode, authKey);

            // K шифруется только после успешного подтверждения: CryptoObject в диалоге — это
            // тот же шифр, и Keystore разрешит DoFinal лишь после отпечатка или лица.
            var result = await AuthenticateAsync(cipher, key, reason, cancellationToken)
                .ConfigureAwait(false);

            if (result.Failure != SessionKeyFailure.None)
            {
                LastFailure = result.Failure;
                DeleteKeyMaterials();

                return null;
            }

            var wrapped = result.Output;
            var iv = result.Iv;

            if (wrapped is null || iv is null)
            {
                LastFailure = SessionKeyFailure.Failed;
                DeleteKeyMaterials();

                return null;
            }

            try
            {
                await StoreWrappedAsync(wrapped, iv).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Записи нет — считать ключ созданным нельзя: после перезапуска конверта не
                // будет, и привязка окажется флагом, который врёт.
                LastFailure = SessionKeyFailure.Failed;
                DeleteKeyMaterials();

                return null;
            }

            // Созданный ключ остаётся разблокированным до конца процесса: иначе первый же
            // SealAsync сразу после включения не смог бы зашифровать пару без нового диалога.
            SetUnlockedKey(key);
            created = true;

            return (byte[])key.Clone();
        }
        catch (KeyPermanentlyInvalidatedException)
        {
            LastFailure = SessionKeyFailure.Invalidated;
            DeleteKeyMaterials();

            return null;
        }
        catch (GeneralSecurityException)
        {
            LastFailure = SessionKeyFailure.Failed;
            DeleteKeyMaterials();

            return null;
        }
        catch (Exception)
        {
            LastFailure = SessionKeyFailure.Unavailable;
            DeleteKeyMaterials();

            return null;
        }
        finally
        {
            if (!created)
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    /// <inheritdoc />
    public Task<byte[]?> GetUnlockedKeyAsync(CancellationToken cancellationToken = default)
    {
        LastFailure = SessionKeyFailure.None;
        cancellationToken.ThrowIfCancellationRequested();

        // Никакого диалога: этот метод зовёт фоновый refresh, а системное подтверждение
        // разрешено только трём явным действиям (включить, выключить, войти).
        return Task.FromResult(CopyUnlockedKey());
    }

    /// <inheritdoc />
    public Task DeleteKeyAsync(CancellationToken cancellationToken = default)
    {
        LastFailure = SessionKeyFailure.None;
        cancellationToken.ThrowIfCancellationRequested();

        DeleteKeyMaterials();

        return Task.CompletedTask;
    }

    /// <summary>
    /// Проверяет доступность биометрии без диалога.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ниже API 28 системного <see cref="BiometricPrompt"/> нет вовсе, поэтому там честный
    /// <see cref="SessionKeyAvailability.NoHardware"/>: переключатель показывать нечем.
    /// </para>
    /// <para>
    /// Без кода-пароля Keystore не создаст ключ с обязательным подтверждением, поэтому
    /// <see cref="KeyguardManager.IsDeviceSecure"/> проверяется раньше зарегистрированной
    /// биометрии: «добавьте отпечаток» на телефоне без блокировки было бы советом не по адресу.
    /// </para>
    /// </remarks>
    private static SessionKeyAvailability CheckAvailability()
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.P)
        {
            return SessionKeyAvailability.NoHardware;
        }

        var context = Platform.AppContext;
        var keyguard = context.GetSystemService(Context.KeyguardService) as KeyguardManager;

        if (keyguard is null || !keyguard.IsDeviceSecure)
        {
            return SessionKeyAvailability.NoDeviceCredential;
        }

        var packageManager = context.PackageManager;
        var hasFingerprintHardware =
            packageManager?.HasSystemFeature(PackageManager.FeatureFingerprint) == true;

        // FeatureFace появился в API 29; на 28 лицо через framework BiometricPrompt всё равно
        // не считается сильной биометрией, поэтому там остаётся только отпечаток.
        var hasFaceHardware = Build.VERSION.SdkInt >= BuildVersionCodes.Q
            && packageManager?.HasSystemFeature(PackageManager.FeatureFace) == true;

        if (!hasFingerprintHardware && !hasFaceHardware)
        {
            return SessionKeyAvailability.NoHardware;
        }

        // Наличие датчика лица на 29+ считаем достаточным: отдельного «лицо добавлено» в
        // PackageManager нет, а if-none-enrolled система ответит ERROR_NO_BIOMETRICS уже в
        // диалоге. Отпечаток проверяем по-настоящему — это основной путь.
        if (hasFaceHardware || HasEnrolledFingerprint(context))
        {
            return SessionKeyAvailability.Available;
        }

        return SessionKeyAvailability.NothingEnrolled;
    }

    /// <summary>
    /// Спрашивает у системы, добавлен ли хотя бы один отпечаток.
    /// </summary>
    /// <remarks>
    /// <see cref="FingerprintManager"/> устарел, но остаётся единственным способом узнать про
    /// отпечаток без диалога и без AndroidX. Манифест объявляет только
    /// <c>USE_BIOMETRIC</c> (постановка: ниже API 28 приложение не поддерживается), поэтому
    /// вызов обёрнут в <c>catch</c>: отказ в доступе не должен ронять экран «Безопасности».
    /// </remarks>
    private static bool HasEnrolledFingerprint(Context context)
    {
        var manager = context.GetSystemService(Context.FingerprintService) as FingerprintManager;

        if (manager is null)
        {
            return false;
        }

        try
        {
            return manager.HasEnrolledFingerprints;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Показывает системный диалог и выполняет <c>DoFinal</c> с разрешённым ключом.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Диалог создаётся и запускается на главном потоке: <see cref="BiometricPrompt"/> на
    /// активности, а не на контексте приложения. <see cref="MauiAppCompatActivity"/> — это
    /// <see cref="FragmentActivity"/>, поэтому каст безопасен; если активности сейчас нет,
    /// честно возвращаем <see cref="SessionKeyFailure.Unavailable"/>.
    /// </para>
    /// <para>
    /// Executor — свой на вызов и гасится в <c>finally</c>: общий поток на приложение пережил бы
    /// экран и удерживал ссылки на колбэки. <see cref="CancellationSignal"/> тоже свой: отмена
    /// одного диалога не должна закрывать другой.
    /// </para>
    /// <para>
    /// Уход приложения в фон Android закрывает диалог ошибкой <c>ERROR_CANCELED</c>; и
    /// <see cref="PromptCallback.OnAuthenticationError"/>, и отмена токена завершают
    /// <see cref="TaskCompletionSource{TResult}"/>, поэтому ожидание не может зависнуть.
    /// </para>
    /// </remarks>
    private static async Task<PromptResult> AuthenticateAsync(
        Cipher cipher,
        byte[] payload,
        string reason,
        CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<PromptResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationSignal = new CancellationSignal();
        var executor = Executors.NewSingleThreadExecutor();

        if (executor is null)
        {
            return PromptResult.Fail(SessionKeyFailure.Unavailable);
        }

        try
        {
            var prompt = await MainThread.InvokeOnMainThreadAsync(
                () => CreatePrompt(executor, completion, reason)).ConfigureAwait(false);

            if (prompt is null)
            {
                return PromptResult.Fail(SessionKeyFailure.Unavailable);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return PromptResult.Fail(SessionKeyFailure.Denied);
            }

            // Отмена закрывает системный диалог и завершает задачу даже на устройствах, где
            // платформа почему-то не прислала ERROR_CANCELED.
            using var registration = cancellationToken.Register(
                static state => ((CancellationState)state!).Cancel(),
                new CancellationState(cancellationSignal, completion));

            await MainThread.InvokeOnMainThreadAsync(
                () => prompt.Authenticate(
                    new BiometricPrompt.CryptoObject(cipher),
                    cancellationSignal,
                    executor,
                    new PromptCallback(cipher, payload, completion))).ConfigureAwait(false);

            var result = await completion.Task.ConfigureAwait(false);

            if (result.Failure != SessionKeyFailure.None)
            {
                // Неверный отпечаток и отказ должны закрыть диалог: политика трёх попыток живёт
                // в нашем счётчике, а системный диалог позволил бы повторять попытки бесконечно.
                cancellationSignal.Cancel();
            }

            return result;
        }
        catch (Exception)
        {
            // Активность уже ушла, система не дала показать диалог, платформа бросила
            // исключение — всё это «подтверждение сейчас невозможно», а не падение экрана.
            return completion.Task.IsCompletedSuccessfully
                ? completion.Task.Result
                : PromptResult.Fail(SessionKeyFailure.Unavailable);
        }
        finally
        {
            executor.Shutdown();
        }
    }

    /// <summary>
    /// Собирает <see cref="BiometricPrompt"/> на главном потоке.
    /// </summary>
    /// <remarks>
    /// Тексты — наши: заголовок из <see cref="QuickSignInText"/>, описание — причина, негативная
    /// кнопка «Войти по паролю». Негативная кнопка означает отказ, а не ошибку: политика
    /// попыток такой вход не считает.
    /// </remarks>
    private static BiometricPrompt? CreatePrompt(
        IExecutor executor,
        TaskCompletionSource<PromptResult> completion,
        string reason)
    {
        if (Platform.CurrentActivity is not FragmentActivity activity)
        {
            return null;
        }

        return new BiometricPrompt.Builder(activity)
            .SetTitle(QuickSignInText.DialogTitle)
            .SetDescription(reason)
            .SetNegativeButton(
                QuickSignInText.NegativeButton,
                executor,
                new NegativeButtonListener(completion))
            .Build();
    }

    /// <summary>
    /// Создаёт <c>K_auth</c> в Keystore.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>SetUserAuthenticationRequired(true)</c> и <c>SetInvalidatedByBiometricEnrollment(true)</c>
    /// — два обязательных условия: без первого ключ открывался бы без подтверждения, без
    /// второго новый отпечаток в системе оставлял бы старый ключ живым.
    /// </para>
    /// <para>
    /// Почему две ветки подтверждения: <c>SetUserAuthenticationParameters(0, AuthBiometricStrong)</c>
    /// появился только в API 30 и является заменой устаревшего
    /// <c>SetUserAuthenticationValidityDurationSeconds(-1)</c>. Значение -1 означает «подтверждение
    /// на каждое использование», то есть ровно то же поведение на API 28–29, где нового метода
    /// ещё нет. Оставлять только новый нельзя (упадёт на 28–29), только старый — значит
    /// пользоваться устаревшим API там, где система сама рекомендует замену.
    /// </para>
    /// </remarks>
    private static ISecretKey? CreateKeystoreKey()
    {
        var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, AndroidKeyStoreProvider);

        if (generator is null)
        {
            return null;
        }

        var builder = new KeyGenParameterSpec.Builder(
                KeyAlias,
                KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
            .SetKeySize(AuthKeySizeBits)
            .SetUserAuthenticationRequired(true)
            .SetInvalidatedByBiometricEnrollment(true);

        if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
        {
            // В .NET-привязке к API 36 константа KeyProperties.AuthBiometricStrong объявлена
            // устаревшей на уровне ошибки и заменена перечислением KeyPropertiesAuthType;
            // значение то же самое, поэтому приводим его к int, которого ждёт метод.
            builder.SetUserAuthenticationParameters(
                0,
                (int)KeyPropertiesAuthType.BiometricStrong);
        }
        else
        {
            builder.SetUserAuthenticationValidityDurationSeconds(-1);
        }

        generator.Init(builder.Build());

        return generator.GenerateKey();
    }

    /// <summary>
    /// Достаёт <c>K_auth</c> из Keystore.
    /// </summary>
    /// <returns>Ключ или <c>null</c>, если записи уже нет.</returns>
    private static IKey? LoadKeystoreKey()
    {
        var keyStore = KeyStore.GetInstance(AndroidKeyStoreProvider);

        if (keyStore is null)
        {
            return null;
        }

        keyStore.Load(null, null);

        return keyStore.GetKey(KeyAlias, null);
    }

    /// <summary>
    /// Удаляет псевдоним <c>K_auth</c> из Keystore.
    /// </summary>
    /// <remarks>
    /// Keystore может быть недоступен или уже пуст; для вызывающего это одно и то же — ключа
    /// больше нет, и падать из-за уборки нельзя.
    /// </remarks>
    private static void DeleteKeystoreAlias()
    {
        try
        {
            var keyStore = KeyStore.GetInstance(AndroidKeyStoreProvider);

            if (keyStore is null)
            {
                return;
            }

            keyStore.Load(null, null);

            if (keyStore.ContainsAlias(KeyAlias))
            {
                keyStore.DeleteEntry(KeyAlias);
            }
        }
        catch (Exception)
        {
            // Уборка не должна мешать включению, выключению или входу.
        }
    }

    /// <summary>
    /// Читает завёрнутый <c>K</c> и его IV из <see cref="SecureStorage"/>.
    /// </summary>
    /// <remarks>
    /// Обе записи читаются вместе: конверт без IV бесполезен, и считать половину конверта
    /// валидной нельзя. Ошибка хранилища — тот же ответ, что и отсутствие записей.
    /// </remarks>
    private static async Task<(byte[]? Wrapped, byte[]? Iv)> ReadWrappedAsync()
    {
        try
        {
            var wrapped = await SecureStorage.Default.GetAsync(WrappedKeyStorageKey)
                .ConfigureAwait(false);
            var iv = await SecureStorage.Default.GetAsync(IvStorageKey).ConfigureAwait(false);

            return (TryDecode(wrapped), TryDecode(iv));
        }
        catch (Exception)
        {
            return (null, null);
        }
    }

    /// <summary>
    /// Записывает завёрнутый <c>K</c> и его IV в <see cref="SecureStorage"/>.
    /// </summary>
    /// <remarks>
    /// base64 — потому что хранилище строковое; открытых байтов <c>K</c> здесь нет, только
    /// шифротекст и IV, которые без Keystore ничего не дают.
    /// </remarks>
    private static async Task StoreWrappedAsync(byte[] wrapped, byte[] iv)
    {
        await SecureStorage.Default
            .SetAsync(WrappedKeyStorageKey, Convert.ToBase64String(wrapped))
            .ConfigureAwait(false);
        await SecureStorage.Default
            .SetAsync(IvStorageKey, Convert.ToBase64String(iv))
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Удаляет завёрнутый <c>K</c> и IV из <see cref="SecureStorage"/>.
    /// </summary>
    private static void RemoveStoredMaterials()
    {
        try
        {
            SecureStorage.Default.Remove(WrappedKeyStorageKey);
            SecureStorage.Default.Remove(IvStorageKey);
        }
        catch (Exception)
        {
            // Хранилище может не отдавать запись по ключу; тогда удалять нечего.
        }
    }

    /// <summary>
    /// Разбирает base64 из <see cref="SecureStorage"/>.
    /// </summary>
    /// <returns>Байты или <c>null</c>, если значение пустое или испорчено.</returns>
    private static byte[]? TryDecode(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Удаляет всё, что относится к <c>K</c>: псевдоним, конверт и копию в памяти.
    /// </summary>
    /// <remarks>
    /// После этого <see cref="GetUnlockedKeyAsync"/> обязан вернуть <c>null</c>, иначе
    /// <c>SealAsync</c> записал бы блоб ключом, защищённой копии которого на диске уже нет.
    /// </remarks>
    private void DeleteKeyMaterials()
    {
        ClearUnlockedKey();
        DeleteKeystoreAlias();
        RemoveStoredMaterials();
    }

    /// <summary>
    /// Кладёт разблокированный <c>K</c> в память, затирая прежний.
    /// </summary>
    private void SetUnlockedKey(byte[] key)
    {
        var previous = Interlocked.Exchange(ref _unlockedKey, key);

        if (previous is not null && !ReferenceEquals(previous, key))
        {
            CryptographicOperations.ZeroMemory(previous);
        }
    }

    /// <summary>
    /// Возвращает копию разблокированного <c>K</c> или <c>null</c>.
    /// </summary>
    private byte[]? CopyUnlockedKey()
    {
        var key = Volatile.Read(ref _unlockedKey);

        return key is null ? null : (byte[])key.Clone();
    }

    /// <summary>
    /// Уничтожает копию <c>K</c> в памяти.
    /// </summary>
    private void ClearUnlockedKey()
    {
        var key = Interlocked.Exchange(ref _unlockedKey, null);

        if (key is not null)
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Результат диалога: либо разрешённый шифр с готовым результатом <c>DoFinal</c>, либо
    /// причина отказа.
    /// </summary>
    /// <remarks>
    /// Зачем свой тип, а не <see cref="Nullable{T}"/> байтов: для создания ключа нужен ещё и IV,
    /// а он известен только у шифра, который выполнил <c>DoFinal</c>. Причина едет вместе с
    /// результатом, чтобы не зависеть от поля, которое может переписать параллельный вызов.
    /// </remarks>
    private sealed class PromptResult
    {
        private PromptResult(
            SessionKeyFailure failure,
            Cipher? cipher,
            byte[]? output,
            byte[]? iv)
        {
            Failure = failure;
            Cipher = cipher;
            Output = output;
            Iv = iv;
        }

        /// <summary>
        /// Причина отказа; <see cref="SessionKeyFailure.None"/> — успех.
        /// </summary>
        public SessionKeyFailure Failure { get; }

        /// <summary>
        /// Шифр, которым система разрешила операцию.
        /// </summary>
        public Cipher? Cipher { get; }

        /// <summary>
        /// Результат <c>DoFinal</c>: завёрнутый <c>K</c> или открытый <c>K</c>.
        /// </summary>
        public byte[]? Output { get; }

        /// <summary>
        /// IV, с которым работал шифр; для расшифрования не нужен.
        /// </summary>
        public byte[]? Iv { get; }

        /// <summary>
        /// Создаёт успешный результат.
        /// </summary>
        public static PromptResult Succeeded(Cipher cipher, byte[] output, byte[]? iv) =>
            new(SessionKeyFailure.None, cipher, output, iv);

        /// <summary>
        /// Создаёт отказ.
        /// </summary>
        public static PromptResult Fail(SessionKeyFailure failure) =>
            new(failure, null, null, null);
    }

    /// <summary>
    /// Колбэк системного диалога: выполняет <c>DoFinal</c> и всегда завершает задачу.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>DoFinal</c> вызывается здесь, а не после <c>await</c>: CryptoObject разрешает ключ
    /// только внутри колбэка успеха, и вынести операцию из него — значит получить отказ
    /// Keystore. Исключения шифра превращаются в <see cref="SessionKeyFailure"/> и не покидают
    /// поток executor'а.
    /// </para>
    /// <para>
    /// Неверный отпечаток завершает задачу сразу, хотя система готова дать человеку ещё одну
    /// попытку: счётчик трёх попыток наш, и продолжение диалога обошло бы его.
    /// </para>
    /// </remarks>
    private sealed class PromptCallback : BiometricPrompt.AuthenticationCallback
    {
        private readonly TaskCompletionSource<PromptResult> _completion;
        private readonly Cipher _cipher;
        private readonly byte[] _payload;

        /// <summary>
        /// Создаёт колбэк над шифром и данными, которые надо зашифровать или расшифровать.
        /// </summary>
        public PromptCallback(
            Cipher cipher,
            byte[] payload,
            TaskCompletionSource<PromptResult> completion)
        {
            _cipher = cipher;
            _payload = payload;
            _completion = completion;
        }

        /// <inheritdoc />
        public override void OnAuthenticationSucceeded(BiometricPrompt.AuthenticationResult? result)
        {
            try
            {
                // Система возвращает тот же шифр, но может обернуть его заново; берём её
                // экземпляр, а наш — только запасной вариант.
                var cipher = result?.CryptoObject?.Cipher ?? _cipher;
                var iv = cipher.GetIV();
                var output = cipher.DoFinal(_payload);

                if (output is null)
                {
                    _completion.TrySetResult(PromptResult.Fail(SessionKeyFailure.Failed));

                    return;
                }

                _completion.TrySetResult(PromptResult.Succeeded(cipher, output, iv));
            }
            catch (KeyPermanentlyInvalidatedException)
            {
                _completion.TrySetResult(PromptResult.Fail(SessionKeyFailure.Invalidated));
            }
            catch (GeneralSecurityException)
            {
                // Несовпадение тега GCM и прочие отказы шифра: ключ не тот или блоб испорчен.
                _completion.TrySetResult(PromptResult.Fail(SessionKeyFailure.Failed));
            }
            catch (Exception)
            {
                // Колбэк идёт на потоке executor'а: исключение отсюда уронило бы процесс, а
                // вызывающий так и не дождался бы ответа.
                _completion.TrySetResult(PromptResult.Fail(SessionKeyFailure.Failed));
            }
        }

        /// <inheritdoc />
        public override void OnAuthenticationError(BiometricErrorCode errorCode, ICharSequence? errString)
        {
            _completion.TrySetResult(PromptResult.Fail(MapError((int)errorCode)));
        }

        /// <inheritdoc />
        public override void OnAuthenticationFailed()
        {
            // Один неверный отпечаток — одна попытка: диалог закрывает вызывающий.
            _completion.TrySetResult(PromptResult.Fail(SessionKeyFailure.Failed));
        }

        /// <summary>
        /// Переводит код ошибки платформы в причину отказа.
        /// </summary>
        /// <remarks>
        /// Значения совпадают с <c>BiometricPrompt.ERROR_*</c>; перечисление
        /// <see cref="BiometricErrorCode"/> не содержит только <c>ERROR_NEGATIVE_BUTTON</c>,
        /// поэтому сравнение идёт по числу.
        /// </remarks>
        private static SessionKeyFailure MapError(int errorCode) => errorCode switch
        {
            ErrorCanceled or ErrorUserCanceled or ErrorNegativeButton => SessionKeyFailure.Denied,
            ErrorLockout or ErrorLockoutPermanent => SessionKeyFailure.LockedOut,
            ErrorHardwareUnavailable or ErrorNoBiometrics or ErrorHardwareNotPresent =>
                SessionKeyFailure.Unavailable,
            _ => SessionKeyFailure.Failed,
        };
    }

    /// <summary>
    /// Негативная кнопка диалога: отказ человека, а не ошибка.
    /// </summary>
    /// <remarks>
    /// Отдельный слушатель нужен потому, что в этих привязках у
    /// <see cref="BiometricPrompt.Builder"/> есть только <c>SetNegativeButton</c> с executor'ом
    /// и слушателем; текстового <c>SetNegativeButtonText</c> нет. Нажатие завершает задачу
    /// отказом — политика попыток его не считает, и экран сменит карточку на форму входа.
    /// </remarks>
    private sealed class NegativeButtonListener : Java.Lang.Object, IDialogInterfaceOnClickListener
    {
        private readonly TaskCompletionSource<PromptResult> _completion;

        /// <summary>
        /// Создаёт слушатель над общей задачей диалога.
        /// </summary>
        public NegativeButtonListener(TaskCompletionSource<PromptResult> completion) =>
            _completion = completion;

        /// <inheritdoc />
        public void OnClick(IDialogInterface? dialog, int which)
        {
            _completion.TrySetResult(PromptResult.Fail(SessionKeyFailure.Denied));
        }
    }

    /// <summary>
    /// Отмена токена: закрывает диалог и завершает задачу, даже если платформа молчит.
    /// </summary>
    private sealed class CancellationState
    {
        private readonly CancellationSignal _signal;
        private readonly TaskCompletionSource<PromptResult> _completion;

        /// <summary>
        /// Создаёт состояние отмены для одного диалога.
        /// </summary>
        public CancellationState(
            CancellationSignal signal,
            TaskCompletionSource<PromptResult> completion)
        {
            _signal = signal;
            _completion = completion;
        }

        /// <summary>
        /// Закрывает системный диалог и возвращает отказ.
        /// </summary>
        public void Cancel()
        {
            try
            {
                _signal.Cancel();
            }
            catch (Exception)
            {
                // Сигнал мог быть уже отменён системой; задача всё равно должна завершиться.
            }

            _completion.TrySetResult(PromptResult.Fail(SessionKeyFailure.Denied));
        }
    }
}
