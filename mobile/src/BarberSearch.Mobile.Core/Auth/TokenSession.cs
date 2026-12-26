using BarberSearch.Contracts.Auth.Login;

namespace BarberSearch.Mobile.Core.Auth;

/// <summary>
/// Сессия приложения: единственный владелец пары токенов в памяти.
/// </summary>
/// <remarks>
/// <para>
/// Состояние ленивое: хранилище читается при первом обращении, а не в конструкторе, потому что
/// конструктор не может быть асинхронным. Нужна именно пара, а не отдельные токены: сервер
/// ротирует refresh при каждом обмене, и половина пары быстро становится мёртвой.
/// </para>
/// <para>
/// <see cref="SessionEnded"/> поднимается только при переходе из «вошли» в «не вошли»:
/// выход и отказ сервера продлить пару. Экран по нему возвращается к форме входа; сам Core
/// про MAUI не знает, поэтому событие не пытается переключиться на UI-поток — это делает
/// подписчик на стороне приложения.
/// </para>
/// <para>
/// Пара, поколение идентичности и версия пары живут в одном неизменяемом состоянии, поэтому
/// <see cref="Snapshot"/> согласован. Условные <see cref="TryApplyRefreshAsync"/> и
/// <see cref="TryClearAsync"/> проверяют и меняют состояние под тем же замком, что и выход:
/// запоздалый refresh не может вернуть пару после выхода или подменить пару другого аккаунта.
/// </para>
/// </remarks>
public sealed class TokenSession : IDisposable
{
    private readonly ITokenStore _tokenStore;
    private readonly ISessionDataCleaner? _dataCleaner;

    /// <summary>
    /// Сериализует ленивую загрузку, записи и очистку: два запроса, стартовавших одновременно,
    /// не должны прочитать хранилище дважды, затереть только что записанную пару или вернуть
    /// запоздалый refresh поверх выхода.
    /// </summary>
    private readonly SemaphoreSlim _stateLock = new(1, 1);

    /// <summary>
    /// Неизменяемое состояние сессии; заменяется целиком под <see cref="_stateLock"/>.
    /// Свойства читают его одним <c>Volatile.Read</c>, чтобы пара, поколение и версия пары
    /// были согласованы между собой.
    /// </summary>
    private State _state = new(null, false, 0, 0);

    /// <summary>
    /// Согласованное состояние: текущая пара, признак загрузки, поколение идентичности
    /// и версия пары.
    /// </summary>
    /// <param name="Tokens">Пара токенов или <c>null</c>, если сессии нет.</param>
    /// <param name="IsLoaded">Хранилище уже прочитано или состояние явно изменено.</param>
    /// <param name="Generation">Поколение идентичности сессии.</param>
    /// <param name="PairVersion">Версия пары: растёт при каждой записи и очистке пары.</param>
    private sealed record State(StoredTokens? Tokens, bool IsLoaded, int Generation, long PairVersion);

    /// <summary>
    /// Создаёт сессию над хранилищем.
    /// </summary>
    /// <param name="tokenStore">Хранилище пары между запусками.</param>
    /// <param name="dataCleaner">
    /// Очистка пользовательского локального кэша при завершении сессии; <c>null</c> — кэша
    /// нет, сессия работает как раньше (старые вызовы и тесты).
    /// </param>
    public TokenSession(ITokenStore tokenStore, ISessionDataCleaner? dataCleaner = null)
    {
        ArgumentNullException.ThrowIfNull(tokenStore);

        _tokenStore = tokenStore;
        _dataCleaner = dataCleaner;
    }

    /// <summary>
    /// Сессия завершена: пары больше нет — вышел пользователь или сервер отказал в продлении.
    /// </summary>
    /// <remarks>
    /// Событие синхронное и поднимается на том потоке, который завершил сессию. Подписчик
    /// на стороне приложения обязан сам перейти на UI-поток: Core не знает про диспетчер MAUI.
    /// </remarks>
    public event EventHandler? SessionEnded;

    /// <summary>
    /// Сессия началась: пара появилась там, где её не было.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Поднимается только на переходе «не вошли» → «вошли», то есть при входе и регистрации,
    /// но не при продлении пары: <see cref="TokenRefreshCoordinator"/> применяет новую пару на
    /// каждом refresh, и событие на каждый refresh заставляло бы клиентов заново
    /// регистрировать устройство по несколько раз за сессию.
    /// </para>
    /// <para>
    /// Как и <see cref="SessionEnded"/>, событие синхронное и приходит на сетевом потоке:
    /// push-регистратору UI не нужен, а разрешение на уведомления запрашивает платформенный
    /// сервис, который сам переходит на главный поток.
    /// </para>
    /// </remarks>
    public event EventHandler? SessionStarted;

    /// <summary>
    /// Есть ли действующая пара.
    /// </summary>
    /// <remarks>
    /// До <see cref="EnsureLoadedAsync"/> свойство отражает только состояние в памяти; экран
    /// сначала ждёт загрузку, иначе на старте он на мгновение показал бы форму входа.
    /// </remarks>
    public bool IsAuthenticated => Volatile.Read(ref _state).Tokens is not null;

    /// <summary>
    /// Проверяет сессию, при необходимости прочитав её из хранилища.
    /// </summary>
    /// <remarks>
    /// Единственный корректный способ спросить «есть ли вход» у фонового клиента (push-регистратор,
    /// старт приложения): <see cref="IsAuthenticated"/> до <see cref="EnsureLoadedAsync"/> видит
    /// только память и на первом запуске ответил бы «нет» при живой сохранённой паре.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если пара есть.</returns>
    public async Task<bool> IsAuthenticatedAsync(CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);

        return IsAuthenticated;
    }

    /// <summary>
    /// Текущий access-токен или <c>null</c>, если сессии нет.
    /// </summary>
    public string? AccessToken => Volatile.Read(ref _state).Tokens?.AccessToken;

    /// <summary>
    /// Текущий refresh-токен или <c>null</c>, если сессии нет.
    /// </summary>
    public string? RefreshToken => Volatile.Read(ref _state).Tokens?.RefreshToken;

    /// <summary>
    /// Поколение идентичности сессии: меняется только когда пара появляется или исчезает.
    /// </summary>
    /// <remarks>
    /// Ротация пары (<see cref="TokenRefreshCoordinator"/> через <see cref="TryApplyRefreshAsync"/>)
    /// поколение не двигает: это тот же пользователь. Поколение живёт в памяти процесса: после
    /// перезапуска ViewModel'и создаются заново, и сравнивать нечего.
    /// </remarks>
    public int SessionGeneration => Volatile.Read(ref _state).Generation;

    /// <summary>
    /// Возвращает согласованный снимок текущего состояния сессии: пару, поколение и версию пары.
    /// </summary>
    /// <remarks>
    /// Все четыре значения читаются из одного неизменяемого состояния, поэтому снимок не может
    /// смешать пару одного момента с поколением или версией другого.
    /// </remarks>
    /// <returns>Снимок сессии на момент вызова.</returns>
    public TokenSessionSnapshot Snapshot()
    {
        var state = Volatile.Read(ref _state);

        return new TokenSessionSnapshot(
            state.Tokens?.AccessToken,
            state.Tokens?.RefreshToken,
            state.Generation,
            state.PairVersion);
    }

    /// <summary>
    /// Читает пару из хранилища ровно один раз.
    /// </summary>
    /// <remarks>
    /// Повторные вызовы ничего не делают: после первой загрузки источником правды становится
    /// память, иначе после выхода (сессия стёрта) следующий обработчик вернул бы старую пару.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task EnsureLoadedAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _state).IsLoaded)
        {
            return;
        }

        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var state = Volatile.Read(ref _state);

            if (state.IsLoaded)
            {
                return;
            }

            var tokens = await _tokenStore.ReadAsync(cancellationToken).ConfigureAwait(false);

            Volatile.Write(ref _state, new State(tokens, true, state.Generation, state.PairVersion));
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>
    /// Принимает новую пару от сервера и сохраняет её.
    /// </summary>
    /// <remarks>
    /// Память обновляется до записи: сессия уже действует, и сбой хранилища не должен
    /// оставлять приложение в состоянии «токены есть, но непонятно где». Состояние и хранилище
    /// меняются под одним замком: выход не может вклиниться между ними и оставить в хранилище
    /// пару, которой уже нет в памяти. Применение безусловное; для refresh координатор использует
    /// <see cref="TryApplyRefreshAsync"/>.
    /// </remarks>
    /// <param name="tokens">Ответ <c>login</c> или <c>refresh</c>.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <exception cref="InvalidOperationException">
    /// Сервер вернул access-токен без refresh: для внешнего клиента это нарушение контракта,
    /// и продолжать с половиной пары нельзя.
    /// </exception>
    public async Task ApplyAsync(TokenResponse tokens, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        if (string.IsNullOrWhiteSpace(tokens.RefreshToken))
        {
            throw new InvalidOperationException("The API returned an access token without a refresh token.");
        }

        var stored = new StoredTokens(tokens.AccessToken, tokens.RefreshToken);

        bool wasAuthenticated;

        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var state = Volatile.Read(ref _state);

            wasAuthenticated = state.Tokens is not null;

            Volatile.Write(
                ref _state,
                new State(
                    stored,
                    true,
                    wasAuthenticated ? state.Generation : state.Generation + 1,
                    state.PairVersion + 1));

            await _tokenStore.SaveAsync(stored, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _stateLock.Release();
        }

        if (!wasAuthenticated)
        {
            SessionStarted?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Принимает уже сохранённую пару после разблокировки быстрого входа.
    /// </summary>
    /// <remarks>
    /// Отличие от <see cref="ApplyAsync"/> одно: пара не пишется в хранилище, потому что она
    /// оттуда и пришла — запечатанный блоб уже лежит на диске, и повторная запись открытой пары
    /// нарушила бы инвариант «пока быстрый вход включён, обычное хранилище пусто».
    /// <see cref="SessionStarted"/> поднимается так же, как при входе: подписчики (push-регистратор,
    /// экраны) не должны различать, откуда взялась пара.
    /// </remarks>
    /// <param name="tokens">Распечатанная пара.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task AdoptAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        bool wasAuthenticated;

        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var state = Volatile.Read(ref _state);

            wasAuthenticated = state.Tokens is not null;

            Volatile.Write(
                ref _state,
                new State(
                    tokens,
                    true,
                    wasAuthenticated ? state.Generation : state.Generation + 1,
                    state.PairVersion + 1));
        }
        finally
        {
            _stateLock.Release();
        }

        if (!wasAuthenticated)
        {
            SessionStarted?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Завершает сессию и стирает пару.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Хранилище чистится в любом случае, даже если в памяти пары уже нет: refresh мог остаться
    /// с прошлого запуска, когда загрузка ещё не успела произойти.
    /// </para>
    /// <para>
    /// Очистка безусловная; очистку, привязанную к предъявленной паре, делает
    /// <see cref="TryClearAsync"/>.
    /// </para>
    /// <para>
    /// После хранилища пары стирается пользовательский локальный кэш, если передан очиститель.
    /// Очистка не отменяется вместе с сессией и её сбой не отменяет <see cref="SessionEnded"/>:
    /// пользовательские данные не должны пережить выход, а сам кэш — вспомогательная копия.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        bool wasAuthenticated;

        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var state = Volatile.Read(ref _state);

            wasAuthenticated = state.Tokens is not null;

            Volatile.Write(
                ref _state,
                new State(
                    null,
                    true,
                    wasAuthenticated ? state.Generation + 1 : state.Generation,
                    state.PairVersion + 1));

            await _tokenStore.ClearAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _stateLock.Release();
        }

        await FinishClearAsync(wasAuthenticated).ConfigureAwait(false);
    }

    /// <summary>
    /// Применяет пару, выданную refresh, только если сессия всё ещё содержит ту же пару
    /// (ожидаемый снимок) и поколение. Ротация не двигает <see cref="SessionGeneration"/>
    /// и не поднимает события.
    /// </summary>
    /// <remarks>
    /// Проверка и запись идут под тем же замком, что и <see cref="ClearAsync"/>: выход или вход
    /// другого аккаунта после предъявления пары серверу не может быть перекрыт запоздалым
    /// ответом refresh.
    /// </remarks>
    /// <param name="expected">Снимок, с которым refresh ушёл на сервер.</param>
    /// <param name="tokens">Ответ сервера на refresh.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>
    /// <c>true</c>, если пара применена; <c>false</c>, если сессия уже держит другую пару.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="tokens"/> равен <c>null</c>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Сервер вернул access-токен без refresh: продолжать с половиной пары нельзя.
    /// </exception>
    public async Task<bool> TryApplyRefreshAsync(
        TokenSessionSnapshot expected,
        TokenResponse tokens,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        if (string.IsNullOrWhiteSpace(tokens.RefreshToken))
        {
            throw new InvalidOperationException("The API returned an access token without a refresh token.");
        }

        var stored = new StoredTokens(tokens.AccessToken, tokens.RefreshToken);

        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var state = Volatile.Read(ref _state);

            if (!Matches(state, expected))
            {
                return false;
            }

            Volatile.Write(
                ref _state,
                new State(stored, true, state.Generation, state.PairVersion + 1));

            await _tokenStore.SaveAsync(stored, cancellationToken).ConfigureAwait(false);

            return true;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>
    /// Очищает сессию, только если она всё ещё та же пара/поколение, что предъявлялась в refresh.
    /// Возвращает <c>true</c>, если очистка выполнена (и <see cref="SessionEnded"/> поднят как
    /// в <see cref="ClearAsync"/>).
    /// </summary>
    /// <remarks>
    /// Условная очистка не даёт запоздалому <c>401</c> завершить сессию, которая уже сменилась:
    /// проверка и запись идут под тем же замком, что и <see cref="ClearAsync"/>, поэтому
    /// <see cref="SessionEnded"/> поднимается ровно один раз для той пары, которая была предъявлена.
    /// </remarks>
    /// <param name="expected">Снимок пары, предъявленной серверу.</param>
    /// <param name="cancellationToken">Токен отмены; при <c>401</c> координатор передаёт <c>None</c>.</param>
    /// <returns>
    /// <c>true</c>, если сессия очищена; <c>false</c>, если она уже другого поколения или пары.
    /// </returns>
    public async Task<bool> TryClearAsync(
        TokenSessionSnapshot expected,
        CancellationToken cancellationToken = default)
    {
        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var state = Volatile.Read(ref _state);

            if (!Matches(state, expected))
            {
                return false;
            }

            Volatile.Write(
                ref _state,
                new State(null, true, state.Generation + 1, state.PairVersion + 1));

            await _tokenStore.ClearAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _stateLock.Release();
        }

        await FinishClearAsync(wasAuthenticated: true).ConfigureAwait(false);

        return true;
    }

    /// <summary>
    /// Проверяет, что состояние всё ещё держит пару из ожидаемого снимка.
    /// </summary>
    private static bool Matches(State state, TokenSessionSnapshot expected) =>
        state.Tokens is not null
        && !string.IsNullOrEmpty(expected.RefreshToken)
        && state.Generation == expected.SessionGeneration
        && state.PairVersion == expected.PairVersion
        && string.Equals(state.Tokens.RefreshToken, expected.RefreshToken, StringComparison.Ordinal);

    /// <summary>
    /// Доводит завершение сессии: чистит пользовательский кэш и поднимает <see cref="SessionEnded"/>.
    /// </summary>
    /// <remarks>
    /// Вызывается после освобождения <see cref="_stateLock"/>: очиститель и подписчики не должны
    /// выполняться под замком, который сами могут попытаться взять.
    /// </remarks>
    private async Task FinishClearAsync(bool wasAuthenticated)
    {
        if (_dataCleaner is not null)
        {
            try
            {
                // Кэш чистится без отмены: иначе мёртвые пользовательские данные пережили бы
                // выход, если экран уже закрыт. Сбой базы тоже не должен отменять выход.
                await _dataCleaner.ClearAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Пользовательский кэш — вспомогательная копия; SessionEnded поднимается ниже.
            }
        }

        if (wasAuthenticated)
        {
            SessionEnded?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Освобождает семафор состояния.
    /// </summary>
    /// <remarks>
    /// Сессия живёт столько же, сколько приложение (singleton в композиционном корне), поэтому
    /// метод нужен скорее анализатору и тестам, чем рабочему коду: освобождать есть что,
    /// а держать <see cref="SemaphoreSlim"/> без владельца — утечка.
    /// </remarks>
    public void Dispose() => _stateLock.Dispose();
}

/// <summary>
/// Снимок сессии: пара, идентичность и версия пары.
/// </summary>
/// <param name="AccessToken">Access-токен на момент снимка или <c>null</c>, если сессии нет.</param>
/// <param name="RefreshToken">Refresh-токен на момент снимка или <c>null</c>, если сессии нет.</param>
/// <param name="SessionGeneration">Поколение идентичности сессии на момент снимка.</param>
/// <param name="PairVersion">Версия пары: растёт при каждой записи и очистке пары.</param>
public readonly record struct TokenSessionSnapshot(
    string? AccessToken,
    string? RefreshToken,
    int SessionGeneration,
    long PairVersion);
