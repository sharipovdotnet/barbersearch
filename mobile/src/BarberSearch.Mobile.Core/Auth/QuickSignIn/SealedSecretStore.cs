using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Конверт вокруг секрета: шифрует его ключом данных <c>K</c> и кладёт в блоб.
/// </summary>
/// <remarks>
/// <para>
/// Почему конверт, а не «шифровать пару ключом из Keystore напрямую»: пара перевыпускается на
/// каждом refresh, а ключ с подтверждением на каждое использование потребовал бы Face ID
/// каждые 15 минут. Подтверждение открывает <c>K</c> один раз за процесс, а записи идут уже
/// с копией в памяти и диалога не показывают.
/// </para>
/// <para>
/// Криптография — <see cref="AesGcm"/>: шифр с аутентификацией, то есть подмена блоба или
/// чужой ключ дают несовпадение тега, а не мусор в токенах. Формат версионируется полем
/// <c>v</c>: будущая версия, прочитанная старым приложением, — это «блоба нет», а не падение.
/// </para>
/// <para>
/// Ни одно повреждение не бросает исключение наружу: как и <c>SecureStorageTokenStore</c>,
/// хранилище считает испорченное значение отсутствием сессии, иначе приложение не запустится
/// после восстановления из резервной копии.
/// </para>
/// </remarks>
public sealed class SealedSecretStore
{
    /// <summary>
    /// Размер ключа данных <c>K</c>: AES-256.
    /// </summary>
    internal const int KeySize = 32;

    /// <summary>
    /// Размер одноразового числа: рекомендованный для GCM.
    /// </summary>
    private const int NonceSize = 12;

    /// <summary>
    /// Размер тега аутентификации GCM.
    /// </summary>
    private const int TagSize = 16;

    /// <summary>
    /// Текущая версия формата блоба: <c>v</c>.
    /// </summary>
    private const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions BlobJson = new(JsonSerializerDefaults.Web);

    private readonly ISessionKeyProvider _keyProvider;
    private readonly ISealedBlobStore _blobStore;

    /// <summary>
    /// Создаёт конверт над платформенным ключом и хранилищем блоба.
    /// </summary>
    /// <param name="keyProvider">Платформенный ключ <c>K</c>.</param>
    /// <param name="blobStore">Хранилище запечатанного блоба.</param>
    public SealedSecretStore(ISessionKeyProvider keyProvider, ISealedBlobStore blobStore)
    {
        ArgumentNullException.ThrowIfNull(keyProvider);
        ArgumentNullException.ThrowIfNull(blobStore);

        _keyProvider = keyProvider;
        _blobStore = blobStore;
    }

    /// <summary>
    /// Причина последнего неудачного <see cref="UnsealAsync"/>.
    /// </summary>
    public SealedReadFailure LastFailure { get; private set; }

    /// <summary>
    /// Запечатывает секрет ключом, уже разблокированным в этом процессе.
    /// </summary>
    /// <remarks>
    /// Диалог здесь не показывается никогда: метод вызывается и из фонового refresh, а
    /// системное подтверждение разрешено только трём явным действиям (включить, выключить,
    /// войти). Если ключ ещё не разблокирован — <c>false</c>, и вызывающий молча ничего не
    /// пишет.
    /// </remarks>
    /// <param name="secret">Секрет в открытом виде.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если блоб записан.</returns>
    public async Task<bool> SealAsync(string secret, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(secret);

        LastFailure = SealedReadFailure.None;

        var key = await _keyProvider.GetUnlockedKeyAsync(cancellationToken).ConfigureAwait(false);

        if (key is null || key.Length != KeySize)
        {
            LastFailure = SealedReadFailure.Missing;

            return false;
        }

        var plaintext = Encoding.UTF8.GetBytes(secret);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];

        using (var aes = new AesGcm(key, TagSize))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
        }

        var payload = new BlobPayload(
            CurrentVersion,
            Convert.ToBase64String(nonce),
            Convert.ToBase64String(ciphertext),
            Convert.ToBase64String(tag));

        await _blobStore.SetAsync(JsonSerializer.Serialize(payload, BlobJson), cancellationToken)
            .ConfigureAwait(false);

        return true;
    }

    /// <summary>
    /// Распечатывает секрет; при необходимости просит ключ у человека.
    /// </summary>
    /// <remarks>
    /// Повреждённый блоб, чужая версия формата, несовпадение тега и мёртвый ключ дают <c>null</c>
    /// и очистку: держать на диске то, что уже не расшифровать, бессмысленно. Отказ человека —
    /// тоже <c>null</c>, но блоб остаётся: он не виноват в том, что палец был не тот.
    /// </remarks>
    /// <param name="reason">Описание для системного диалога.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Секрет или <c>null</c>; причина — в <see cref="LastFailure"/>.</returns>
    public async Task<string?> UnsealAsync(string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reason);

        LastFailure = SealedReadFailure.None;

        string? raw;

        try
        {
            raw = await _blobStore.GetAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            LastFailure = SealedReadFailure.Missing;

            return null;
        }

        if (string.IsNullOrEmpty(raw))
        {
            LastFailure = SealedReadFailure.Missing;

            return null;
        }

        var payload = TryParse(raw);

        if (payload is null)
        {
            await FailAsync(SealedReadFailure.Corrupt, cancellationToken).ConfigureAwait(false);

            return null;
        }

        var key = await _keyProvider.GetUnlockedKeyAsync(cancellationToken).ConfigureAwait(false);

        if (key is null)
        {
            key = await _keyProvider.GetKeyAsync(reason, cancellationToken).ConfigureAwait(false);

            if (key is null)
            {
                LastFailure = Map(_keyProvider.LastFailure);

                return null;
            }
        }

        if (key.Length != KeySize)
        {
            await FailAsync(SealedReadFailure.Corrupt, cancellationToken).ConfigureAwait(false);

            return null;
        }

        try
        {
            var nonce = Convert.FromBase64String(payload.Nonce);
            var ciphertext = Convert.FromBase64String(payload.Ciphertext);
            var tag = Convert.FromBase64String(payload.Tag);

            if (nonce.Length != NonceSize || tag.Length != TagSize)
            {
                await FailAsync(SealedReadFailure.Corrupt, cancellationToken).ConfigureAwait(false);

                return null;
            }

            var plaintext = new byte[ciphertext.Length];

            using (var aes = new AesGcm(key, TagSize))
            {
                aes.Decrypt(nonce, ciphertext, tag, plaintext);
            }

            return Encoding.UTF8.GetString(plaintext);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            await FailAsync(SealedReadFailure.Corrupt, cancellationToken).ConfigureAwait(false);

            return null;
        }
    }

    /// <summary>
    /// Удаляет блоб и ключ, который существовал только ради него.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _blobStore.RemoveAsync(cancellationToken).ConfigureAwait(false);
        await _keyProvider.DeleteKeyAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Проверяет, есть ли блоб.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если блоб есть.</returns>
    public Task<bool> ExistsAsync(CancellationToken cancellationToken = default) =>
        _blobStore.ExistsAsync(cancellationToken);

    /// <summary>
    /// Разбирает блоб; чужая версия формата считается повреждением.
    /// </summary>
    private static BlobPayload? TryParse(string raw)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<BlobPayload>(raw, BlobJson);

            return payload is { Version: CurrentVersion } ? payload : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Запоминает причину и убирает блоб, который уже не расшифровать.
    /// </summary>
    private async Task FailAsync(SealedReadFailure failure, CancellationToken cancellationToken)
    {
        LastFailure = failure;

        await ClearAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Переводит причину отказа платформы в причину чтения блоба.
    /// </summary>
    private static SealedReadFailure Map(SessionKeyFailure failure) => failure switch
    {
        SessionKeyFailure.Failed => SealedReadFailure.Failed,
        SessionKeyFailure.LockedOut => SealedReadFailure.LockedOut,
        SessionKeyFailure.Invalidated => SealedReadFailure.Invalidated,
        SessionKeyFailure.Unavailable => SealedReadFailure.Unavailable,
        SessionKeyFailure.Denied => SealedReadFailure.Denied,
        _ => SealedReadFailure.Denied,
    };

    /// <summary>
    /// Блоб в формате <c>v</c>: версия, одноразовое число, шифротекст, тег.
    /// </summary>
    private sealed record BlobPayload(
        [property: JsonPropertyName("v")] int Version,
        [property: JsonPropertyName("nonce")] string Nonce,
        [property: JsonPropertyName("ciphertext")] string Ciphertext,
        [property: JsonPropertyName("tag")] string Tag);
}
