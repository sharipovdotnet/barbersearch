using System.Text.Json;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Auth;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Определяет владельца очереди по текущей сессии.
/// </summary>
/// <remarks>
/// <para>
/// Порядок источников: claim <c>sub</c> access-токена (JWT разбирается без проверки подписи —
/// это локальная маршрутизация, сервер всё равно проверит токен), затем кэшированный
/// <c>GET auth/me</c>, затем кэшированный <c>GET users/me</c>, затем онлайн
/// <c>GET auth/me</c> с записью в кэш. Приватность держится на том, что кэш пользователя
/// стирается при завершении сессии, а строки outbox фильтруются по <c>owner_id</c>.
/// </para>
/// <para>
/// Результат запоминается в памяти до смены <see cref="TokenSession.SessionGeneration"/>:
/// вход, выход и разблокировка быстрого входа двигают поколение, ротация пары — нет.
/// Последний разрешённый владелец пишется в <c>outbox_meta.owner_id</c> для диагностики;
/// это не источник истины. Без сети онлайн-фолбэк не выполняется.
/// </para>
/// </remarks>
public sealed class OutboxOwnerProvider : IOutboxOwnerProvider, IDisposable
{
    private readonly TokenSession _session;
    private readonly ILocalCache _cache;
    private readonly IAccountApi _accountApi;
    private readonly IOutboxStore _store;
    private readonly TimeProvider _timeProvider;
    private readonly IConnectivity? _connectivity;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private int _cachedGeneration = -1;
    private Guid? _cachedOwner;
    private bool _hasCachedValue;

    /// <summary>
    /// Создаёт поставщика владельца.
    /// </summary>
    /// <param name="session">Текущая сессия приложения.</param>
    /// <param name="cache">Локальный кэш этапа 1 для <c>auth/me</c> и <c>users/me</c>.</param>
    /// <param name="accountApi">Онлайн-чтение <c>GET auth/me</c>.</param>
    /// <param name="store">Хранилище для служебной записи <c>owner_id</c>.</param>
    /// <param name="timeProvider">Часы для метки времени метаданных.</param>
    /// <param name="connectivity">
    /// Подсказка о сети; без неё онлайн-фолбэк считается разрешённым (удобно тестам).
    /// </param>
    public OutboxOwnerProvider(
        TokenSession session,
        ILocalCache cache,
        IAccountApi accountApi,
        IOutboxStore store,
        TimeProvider timeProvider,
        IConnectivity? connectivity = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(accountApi);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _session = session;
        _cache = cache;
        _accountApi = accountApi;
        _store = store;
        _timeProvider = timeProvider;
        _connectivity = connectivity;
    }

    /// <inheritdoc />
    public async Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await _session.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);

                var generation = _session.SessionGeneration;

                if (_hasCachedValue && _cachedGeneration == generation)
                {
                    return _cachedOwner;
                }

                if (!_session.IsAuthenticated)
                {
                    _cachedGeneration = generation;
                    _cachedOwner = null;
                    _hasCachedValue = true;

                    await TryWriteMetaAsync(null, cancellationToken).ConfigureAwait(false);

                    return null;
                }

                var ownerId = ReadSubject(_session.AccessToken);

                if (ownerId is null)
                {
                    ownerId = await ReadCachedAuthMeAsync(cancellationToken).ConfigureAwait(false);
                }

                if (ownerId is null)
                {
                    ownerId = await ReadCachedProfileAsync(cancellationToken).ConfigureAwait(false);
                }

                if (ownerId is null && _connectivity?.IsOnline != false)
                {
                    var me = await TryGetMeAsync(cancellationToken).ConfigureAwait(false);

                    if (me is not null && me.Id != Guid.Empty)
                    {
                        await _cache
                            .WriteAsync(CacheKeys.User(CacheKeys.AuthMe), me, cancellationToken)
                            .ConfigureAwait(false);
                        ownerId = me.Id;
                    }
                }

                if (ownerId is null || ownerId == Guid.Empty)
                {
                    return null;
                }

                _cachedGeneration = generation;
                _cachedOwner = ownerId;
                _hasCachedValue = true;

                await TryWriteMetaAsync(ownerId, cancellationToken).ConfigureAwait(false);

                return ownerId;
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Хранилище токенов или кэш недоступны — это не повод останавливать экран;
            // следующий вызов попробует снова.
            return null;
        }
    }

    /// <summary>
    /// Освобождает семафор.
    /// </summary>
    public void Dispose() => _gate.Dispose();

    /// <summary>
    /// Читает <c>sub</c> из payload JWT без проверки подписи и срока.
    /// </summary>
    /// <param name="accessToken">Access-токен.</param>
    /// <returns>Идентификатор пользователя либо <c>null</c>.</returns>
    private static Guid? ReadSubject(string? accessToken)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return null;
        }

        var parts = accessToken.Split('.');

        if (parts.Length < 2)
        {
            return null;
        }

        byte[] payload;

        try
        {
            payload = Base64UrlDecode(parts[1]);
        }
        catch (FormatException)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);

            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("sub", out var subject)
                || subject.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var value = subject.GetString();

            return Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Декодирует base64url без строгой проверки длины дополнения.
    /// </summary>
    /// <param name="value">Строка base64url.</param>
    /// <returns>Байты payload.</returns>
    private static byte[] Base64UrlDecode(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');

        normalized = (normalized.Length % 4) switch
        {
            2 => normalized + "==",
            3 => normalized + "=",
            _ => normalized,
        };

        return Convert.FromBase64String(normalized);
    }

    /// <summary>
    /// Читает кэшированный <c>GET auth/me</c>.
    /// </summary>
    private async Task<Guid?> ReadCachedAuthMeAsync(CancellationToken cancellationToken)
    {
        var entry = await _cache
            .ReadAsync<MeResponse>(CacheKeys.User(CacheKeys.AuthMe), cancellationToken)
            .ConfigureAwait(false);

        return entry?.Value is { } me && me.Id != Guid.Empty ? me.Id : null;
    }

    /// <summary>
    /// Читает кэшированный <c>GET users/me</c>.
    /// </summary>
    private async Task<Guid?> ReadCachedProfileAsync(CancellationToken cancellationToken)
    {
        var entry = await _cache
            .ReadAsync<MyProfileResponse>(CacheKeys.User(CacheKeys.Me), cancellationToken)
            .ConfigureAwait(false);

        return entry?.Value is { } profile && profile.Id != Guid.Empty ? profile.Id : null;
    }

    /// <summary>
    /// Онлайн-чтение владельца; сбой сети не роняет вызов и не кэшируется.
    /// </summary>
    private async Task<MeResponse?> TryGetMeAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _accountApi.GetMeAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Пишет последнего разрешённого владельца в <c>outbox_meta.owner_id</c>.
    /// </summary>
    /// <remarks>
    /// Запись диагностическая: её сбой не мешает определить владельца и не должен ломать
    /// постановку в очередь. Пустое значение означает «сессии нет».
    /// </remarks>
    private async Task TryWriteMetaAsync(Guid? ownerId, CancellationToken cancellationToken)
    {
        try
        {
            await _store
                .SetMetaAsync(
                    SqliteOutboxStore.OwnerIdMetaKey,
                    ownerId?.ToString("N") ?? string.Empty,
                    _timeProvider.GetUtcNow(),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Метаданные — диагностика, а не источник истины; ошибка записи не критична.
        }
    }
}
