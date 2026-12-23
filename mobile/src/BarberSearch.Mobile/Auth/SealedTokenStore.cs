using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Auth;

/// <summary>
/// Хранилище пары, которое прячет её за быстрым входом, когда он включён.
/// </summary>
/// <remarks>
/// <para>
/// Это тот самый <see cref="ITokenStore"/>, который получает <see cref="TokenSession"/>: иначе
/// при включённом быстром входе пара утекла бы в обычное хранилище, и инвариант «пока включено,
/// обычное хранилище пусто» не выполнялся бы. Внутри — обычный
/// <see cref="SecureStorageTokenStore"/> и конверт <see cref="SealedSecretStore"/>.
/// </para>
/// <para>
/// Решение «читать / писать / ничего» принимает <see cref="QuickSignInStoragePolicy"/>: режимов
/// два, они взаимоисключающие, и правило проверяется xunit без MAUI. Хранилище только исполняет
/// решение. В режиме кода оно не пишет на диск ничего: пара живёт в памяти процесса и умирает
/// вместе с ним.
/// </para>
/// <para>
/// <c>ClearAsync</c> убирает обычную пару и блоб (и ключ данных, который существовал только ради
/// блоба), но не привязку кода: ключ устройства — способ входа, а не сессия, и после <c>401</c>
/// человек сможет войти кодом заново. Привязку снимают только выход по кнопке, «Войти по
/// паролю», выключение в «Безопасности» и смена пароля.
/// </para>
/// </remarks>
public sealed class SealedTokenStore : ISealedTokenStore
{
    private readonly SecureStorageTokenStore _ordinary;
    private readonly SealedSecretStore _secrets;
    private readonly IQuickSignInSettingsStore _settings;
    private readonly IPinSignInSettingsStore _pinSettings;

    private bool _hasSealedBlob;

    /// <summary>
    /// Создаёт хранилище над обычным хранилищем, конвертом и настройками обоих режимов.
    /// </summary>
    /// <param name="ordinary">Обычное хранилище пары.</param>
    /// <param name="secrets">Конверт блоба.</param>
    /// <param name="settings">Настройки быстрого входа по биометрии.</param>
    /// <param name="pinSettings">Настройки входа по 4-значному коду.</param>
    public SealedTokenStore(
        SecureStorageTokenStore ordinary,
        SealedSecretStore secrets,
        IQuickSignInSettingsStore settings,
        IPinSignInSettingsStore pinSettings)
    {
        ArgumentNullException.ThrowIfNull(ordinary);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(pinSettings);

        _ordinary = ordinary;
        _secrets = secrets;
        _settings = settings;
        _pinSettings = pinSettings;
    }

    /// <inheritdoc />
    public bool HasSealedSession => _settings.Read().Enabled && _hasSealedBlob;

    /// <inheritdoc />
    public SealedReadFailure LastReadFailure { get; private set; }

    /// <inheritdoc />
    public async Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (Decide().Read != QuickSignInStorageMode.Ordinary)
        {
            // Честно: пока быстрый вход включён, читать пару на диске нельзя.
            LastReadFailure = SealedReadFailure.None;

            return null;
        }

        return await _ordinary.ReadAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        switch (Decide().Save)
        {
            case QuickSignInStorageMode.Ordinary:
                await _ordinary.SaveAsync(tokens, cancellationToken).ConfigureAwait(false);

                return;

            case QuickSignInStorageMode.Sealed:
                // Без разблокированного ключа записи нет: пара остаётся в памяти до конца запуска.
                await SaveSealedAsync(tokens, cancellationToken).ConfigureAwait(false);

                return;

            default:
                // Вход по коду: пара на диск не пишется ни в каком виде.
                return;
        }
    }

    /// <inheritdoc />
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        // Привязка кода живёт отдельной записью и переживает конец сессии: ClearAsync — про пару.
        await ClearStoredAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ClearStoredAsync(CancellationToken cancellationToken = default)
    {
        // Только пара и блоб: RemovePairAsync вместо обычного ClearAsync, потому что тот стирает
        // всё содержимое SecureStorage, а там же лежит ключ устройства входа по коду.
        await SecureStorageTokenStore.RemovePairAsync(cancellationToken).ConfigureAwait(false);
        await _secrets.ClearAsync(cancellationToken).ConfigureAwait(false);

        _hasSealedBlob = false;
        LastReadFailure = SealedReadFailure.None;
    }

    /// <inheritdoc />
    public async Task<bool> HasSealedSessionAsync(CancellationToken cancellationToken = default)
    {
        _hasSealedBlob = await _secrets.ExistsAsync(cancellationToken).ConfigureAwait(false);

        return _hasSealedBlob;
    }

    /// <inheritdoc />
    public async Task<bool> SaveSealedAsync(
        StoredTokens tokens,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        if (!_hasSealedBlob)
        {
            _hasSealedBlob = await _secrets.ExistsAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!_hasSealedBlob)
        {
            // Первая запись при включении: с диска уходит открытая пара, но только она одна —
            // защищённая запись ключа данных, блоб и ключ локальных баз живут в том же
            // SecureStorage, поэтому удаляется ровно запись auth.tokens.
            await SecureStorageTokenStore.RemovePairAsync(cancellationToken).ConfigureAwait(false);
        }

        var json = JsonSerializer.Serialize(tokens, ApiJson.Options);

        if (!await _secrets.SealAsync(json, cancellationToken).ConfigureAwait(false))
        {
            _hasSealedBlob = false;

            return false;
        }

        _hasSealedBlob = true;

        return true;
    }

    /// <inheritdoc />
    public async Task<StoredTokens?> ReadSealedAsync(
        string reason,
        CancellationToken cancellationToken = default)
    {
        LastReadFailure = SealedReadFailure.None;

        var json = await _secrets.UnsealAsync(reason, cancellationToken).ConfigureAwait(false);

        if (json is null)
        {
            LastReadFailure = _secrets.LastFailure;

            if (LastReadFailure is SealedReadFailure.Corrupt or SealedReadFailure.Missing)
            {
                _hasSealedBlob = false;
            }

            return null;
        }

        try
        {
            var tokens = JsonSerializer.Deserialize<StoredTokens>(json, ApiJson.Options);

            if (tokens is null
                || string.IsNullOrEmpty(tokens.AccessToken)
                || string.IsNullOrEmpty(tokens.RefreshToken))
            {
                await FailCorruptAsync(cancellationToken).ConfigureAwait(false);

                return null;
            }

            _hasSealedBlob = true;

            return tokens;
        }
        catch (JsonException)
        {
            await FailCorruptAsync(cancellationToken).ConfigureAwait(false);

            return null;
        }
    }

    /// <inheritdoc />
    public async Task DeleteSealedAsync(CancellationToken cancellationToken = default)
    {
        await _secrets.ClearAsync(cancellationToken).ConfigureAwait(false);

        _hasSealedBlob = false;
        LastReadFailure = SealedReadFailure.None;
    }

    /// <summary>
    /// Читает флаги обоих режимов и спрашивает политику, что делать с парой.
    /// </summary>
    private QuickSignInStorageDecision Decide() =>
        QuickSignInStoragePolicy.Decide(
            _settings.Read().Enabled,
            _pinSettings.Read().Enabled);

    /// <summary>
    /// Запись не разбирается: блоб уже не станет парой, держать его незачем.
    /// </summary>
    private async Task FailCorruptAsync(CancellationToken cancellationToken)
    {
        LastReadFailure = SealedReadFailure.Corrupt;
        _hasSealedBlob = false;

        await _secrets.ClearAsync(cancellationToken).ConfigureAwait(false);
    }
}
