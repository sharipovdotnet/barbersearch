using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Auth;

/// <summary>
/// Хранилище пары, которое прячет её за биометрией, когда быстрый вход включён.
/// </summary>
/// <remarks>
/// <para>
/// Это тот самый <see cref="ITokenStore"/>, который получает <see cref="TokenSession"/>: иначе
/// при включённом быстром входе пара утекла бы в обычное хранилище, и инвариант «пока включено,
/// обычное хранилище пусто» не выполнялся бы. Внутри — обычный
/// <see cref="SecureStorageTokenStore"/> и конверт <see cref="SealedSecretStore"/>.
/// </para>
/// <para>
/// Три состояния и три разных поведения:
/// выключено — обычное хранилище;
/// включено и ключ в памяти — пара пишется только запечатанной, диалога нет;
/// включено, а ключ потерян (его нет в этом процессе) — запись молча пропускается: живая пара
/// в памяти и мёртвый ключ одновременно невозможны, а уронить пару в открытое хранилище нельзя.
/// </para>
/// </remarks>
public sealed class SealedTokenStore : ISealedTokenStore
{
    private readonly SecureStorageTokenStore _ordinary;
    private readonly SealedSecretStore _secrets;
    private readonly IQuickSignInSettingsStore _settings;

    private bool _hasSealedBlob;

    /// <summary>
    /// Создаёт хранилище над обычным хранилищем, конвертом и настройками.
    /// </summary>
    /// <param name="ordinary">Обычное хранилище пары.</param>
    /// <param name="secrets">Конверт блоба.</param>
    /// <param name="settings">Настройки быстрого входа.</param>
    public SealedTokenStore(
        SecureStorageTokenStore ordinary,
        SealedSecretStore secrets,
        IQuickSignInSettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(ordinary);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(settings);

        _ordinary = ordinary;
        _secrets = secrets;
        _settings = settings;
    }

    /// <inheritdoc />
    public bool HasSealedSession => _settings.Read().Enabled && _hasSealedBlob;

    /// <inheritdoc />
    public SealedReadFailure LastReadFailure { get; private set; }

    /// <inheritdoc />
    public async Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (_settings.Read().Enabled)
        {
            // Честно: пока пара запечатана, читать её без биометрии нельзя.
            LastReadFailure = SealedReadFailure.None;

            return null;
        }

        return await _ordinary.ReadAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        if (!_settings.Read().Enabled)
        {
            await _ordinary.SaveAsync(tokens, cancellationToken).ConfigureAwait(false);

            return;
        }

        // Без разблокированного ключа записи нет: пара остаётся в памяти до конца процесса.
        await SaveSealedAsync(tokens, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        // Обычное хранилище чистит всё содержимое SecureStorage, и блоб уходит вместе с парой.
        await _ordinary.ClearAsync(cancellationToken).ConfigureAwait(false);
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
            // защищённая запись ключа данных и блоб живут в том же SecureStorage, и RemoveAll
            // обычного хранилища стёр бы их вместе с парой.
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
    /// Запись не разбирается: блоб уже не станет парой, держать его незачем.
    /// </summary>
    private async Task FailCorruptAsync(CancellationToken cancellationToken)
    {
        LastReadFailure = SealedReadFailure.Corrupt;
        _hasSealedBlob = false;

        await _secrets.ClearAsync(cancellationToken).ConfigureAwait(false);
    }
}
