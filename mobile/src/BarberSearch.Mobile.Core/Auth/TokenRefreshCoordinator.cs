using System.Net;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Auth;

namespace BarberSearch.Mobile.Core.Auth;

/// <summary>
/// Исход запроса на обмен пары токенов.
/// </summary>
public enum TokenRefreshOutcome
{
    /// <summary>Пара обновлена или в сессии уже лежит пара новее использованной.</summary>
    Refreshed,

    /// <summary>Сервер ответил 401 на refresh; сессия завершена (одна очистка, один SessionEnded).</summary>
    Unauthorized,

    /// <summary>Временная ошибка (сеть, 429, 5xx, таймаут refresh-клиента): сессия жива.</summary>
    TemporaryFailure,

    /// <summary>Сессии или refresh-токена нет.</summary>
    NoSession,

    /// <summary>Пока шло ожидание/обмен, сессия сменила идентичность или пару.</summary>
    SessionChanged,
}

/// <summary>
/// Общий для приложения single-flight обмен refresh-пары.
/// </summary>
/// <remarks>
/// <para>
/// На одну <see cref="TokenSession"/> в каждый момент идёт не более одного вызова
/// <see cref="IAuthApi.RefreshAsync"/>: координатор один на приложение (singleton в DI), а не на
/// экземпляр HTTP-обработчика или типизированный клиент. Сервер ротирует refresh при каждом
/// обмене, поэтому параллельные обмены одной пары отзывают всю цепочку.
/// </para>
/// <para>
/// Обмен всегда выполняется с <c>CancellationToken.None</c>: отмена или таймаут одного
/// вызывающего прекращают только его ожидание, а начатый обмен доводится до применения или
/// очистки. Применение и очистка привязаны к снимку предъявленной пары, поэтому запоздалый ответ
/// не воскрешает сессию после выхода и не подменяет пару другого аккаунта.
/// </para>
/// </remarks>
public sealed class TokenRefreshCoordinator
{
    private readonly IAuthApi _authApi;
    private readonly TokenSession _session;

    /// <summary>
    /// Защищает чтение и замену <see cref="_inFlight"/>; никогда не удерживается во время
    /// <c>await</c>, сетевого вызова или поднятия событий сессии.
    /// </summary>
    private readonly object _sync = new();

    /// <summary>
    /// Единственный текущий обмен или <c>null</c>, если обмена нет.
    /// </summary>
    private InFlight? _inFlight;

    /// <summary>
    /// Создаёт координатор поверх API авторизации и сессии.
    /// </summary>
    /// <param name="authApi">
    /// Клиент refresh; намеренно без <c>AuthenticatedHttpHandler</c> в цепочке.
    /// </param>
    /// <param name="session">Сессия, пара которой обменивается.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="authApi"/> или <paramref name="session"/> равен <c>null</c>.
    /// </exception>
    public TokenRefreshCoordinator(IAuthApi authApi, TokenSession session)
    {
        ArgumentNullException.ThrowIfNull(authApi);
        ArgumentNullException.ThrowIfNull(session);

        _authApi = authApi;
        _session = session;
    }

    /// <summary>
    /// Режим (а): обменять пару, только если она всё ещё та, с которой ушёл запрос.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Если обмен за эту же пару уже идёт, вызывающий дожидается его исхода и не запускает
    /// второй. Если пару уже обновила другая операция той же сессии, возвращается
    /// <see cref="TokenRefreshOutcome.Refreshed"/> без нового сетевого вызова.
    /// </para>
    /// <para>
    /// Отмена <paramref name="cancellationToken"/> прекращает только ожидание этого вызывающего;
    /// начатый обмен продолжается и применяет или очищает пару.
    /// </para>
    /// </remarks>
    /// <param name="used">Снимок сессии, с которым запрос ушёл на сервер.</param>
    /// <param name="cancellationToken">Токен отмены ожидания.</param>
    /// <returns>Исход обмена или отсутствия необходимости в нём.</returns>
    public async Task<TokenRefreshOutcome> RefreshIfStaleAsync(
        TokenSessionSnapshot used,
        CancellationToken cancellationToken = default)
    {
        await _session.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);

        while (true)
        {
            InFlight? existing;
            InFlight? started = null;
            TaskCompletionSource<TokenRefreshOutcome>? completion = null;

            lock (_sync)
            {
                var current = _session.Snapshot();

                if (current.SessionGeneration != used.SessionGeneration)
                {
                    return TokenRefreshOutcome.SessionChanged;
                }

                if (current.RefreshToken is null)
                {
                    return TokenRefreshOutcome.NoSession;
                }

                if (current.PairVersion != used.PairVersion)
                {
                    return TokenRefreshOutcome.Refreshed;
                }

                existing = _inFlight;

                if (existing is null)
                {
                    completion = new TaskCompletionSource<TokenRefreshOutcome>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    started = new InFlight(current, completion.Task);
                    _inFlight = started;
                }
            }

            if (started is not null)
            {
                StartExchange(started, completion!);

                return await WaitForOutcomeAsync(started.Completion, cancellationToken).ConfigureAwait(false);
            }

            if (existing!.Snapshot.PairVersion == used.PairVersion
                && existing.Snapshot.SessionGeneration == used.SessionGeneration)
            {
                // Тот же обмен за ту же пару: его исход и есть ответ этому вызывающему.
                return await WaitForOutcomeAsync(existing.Completion, cancellationToken).ConfigureAwait(false);
            }

            // Чужой обмен: дожидаемся его только чтобы не запускать параллельный, затем
            // перепроверяем пару и решаем заново.
            await WaitForOutcomeAsync(existing.Completion, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Режим (б): обязательно выполнить собственный обмен после ожидания чужого.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Если обмен уже идёт, вызывающий дожидается его окончания и затем всё равно выполняет
    /// свой обмен: результат чужого обмена не поглощает обязательный обмен (онбординг после
    /// создания профиля должен получить токен, выданный после этого события).
    /// </para>
    /// <para>
    /// Отмена <paramref name="cancellationToken"/> прекращает только ожидание этого вызывающего;
    /// начатый обмен продолжается и применяет или очищает пару.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены ожидания.</param>
    /// <returns>Исход собственного обмена.</returns>
    public async Task<TokenRefreshOutcome> RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _session.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);

        var start = _session.Snapshot();

        if (start.RefreshToken is null)
        {
            return TokenRefreshOutcome.NoSession;
        }

        while (true)
        {
            InFlight? existing;
            InFlight? started = null;
            TaskCompletionSource<TokenRefreshOutcome>? completion = null;

            lock (_sync)
            {
                var current = _session.Snapshot();

                if (current.SessionGeneration != start.SessionGeneration)
                {
                    return TokenRefreshOutcome.SessionChanged;
                }

                if (current.RefreshToken is null)
                {
                    return TokenRefreshOutcome.NoSession;
                }

                existing = _inFlight;

                if (existing is null)
                {
                    completion = new TaskCompletionSource<TokenRefreshOutcome>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    started = new InFlight(current, completion.Task);
                    _inFlight = started;
                }
            }

            if (started is not null)
            {
                StartExchange(started, completion!);

                return await WaitForOutcomeAsync(started.Completion, cancellationToken).ConfigureAwait(false);
            }

            // Чужой обмен этого же поколения: его исход не отменяет обязательный собственный
            // обмен. Дожидаемся окончания и повторяем попытку начать свой.
            await WaitForOutcomeAsync(existing!.Completion, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Запускает обмен вне <see cref="_sync"/>.
    /// </summary>
    /// <remarks>
    /// Задача обмена не должна бросать исключения наружу: её результат приходит только через
    /// <paramref name="completion"/>, поэтому потерянная задача не оставляет необработанных
    /// исключений, даже если все ожидающие уже отменились.
    /// </remarks>
    private void StartExchange(
        InFlight inFlight,
        TaskCompletionSource<TokenRefreshOutcome> completion)
    {
        _ = RunExchangeAsync(inFlight, completion);
    }

    /// <summary>
    /// Дожидается исхода общего обмена, отменяя только ожидание этого вызывающего.
    /// </summary>
    private static Task<TokenRefreshOutcome> WaitForOutcomeAsync(
        Task<TokenRefreshOutcome> completion,
        CancellationToken cancellationToken) =>
        completion.WaitAsync(cancellationToken);

    /// <summary>
    /// Выполняет обмен и освобождает состояние «обмен идёт» на всех путях.
    /// </summary>
    /// <remarks>
    /// Обмен никогда не бросает наружу: любое исключение превращается в
    /// <see cref="TokenRefreshOutcome.TemporaryFailure"/>. Сначала под замком снимается
    /// <see cref="_inFlight"/>, затем вне замка завершается задача ожидающих, поэтому
    /// продолжения ожидающих не выполняются под <see cref="_sync"/>.
    /// </remarks>
    private async Task RunExchangeAsync(
        InFlight inFlight,
        TaskCompletionSource<TokenRefreshOutcome> completion)
    {
        var outcome = TokenRefreshOutcome.TemporaryFailure;

        try
        {
            try
            {
                outcome = await ExchangeAsync(inFlight.Snapshot).ConfigureAwait(false);
            }
            catch (Exception)
            {
                outcome = TokenRefreshOutcome.TemporaryFailure;
            }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_inFlight, inFlight))
                    {
                        _inFlight = null;
                    }
                }
            }
        }
        finally
        {
            completion.TrySetResult(outcome);
        }
    }

    /// <summary>
    /// Единственное место, которое вызывает <see cref="IAuthApi.RefreshAsync"/> и применяет
    /// результат обмена.
    /// </summary>
    private async Task<TokenRefreshOutcome> ExchangeAsync(TokenSessionSnapshot snapshot)
    {
        var presented = snapshot.RefreshToken!;

        TokenResponse tokens;

        try
        {
            tokens = await _authApi
                .RefreshAsync(presented, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Токен мёртв: очистка привязана к предъявленной паре и не отменяется вместе с
            // запросом. Если сессия уже сменилась, очищать нечего и это SessionChanged.
            var cleared = await _session
                .TryClearAsync(snapshot, CancellationToken.None)
                .ConfigureAwait(false);

            return cleared ? TokenRefreshOutcome.Unauthorized : TokenRefreshOutcome.SessionChanged;
        }
        catch (Exception)
        {
            // Сеть, 429, 5xx, таймаут refresh-клиента и прочие ошибки: пара не признана
            // сервером мёртвой, сессия остаётся живой.
            return TokenRefreshOutcome.TemporaryFailure;
        }

        try
        {
            return await _session
                .TryApplyRefreshAsync(snapshot, tokens, CancellationToken.None)
                .ConfigureAwait(false)
                ? TokenRefreshOutcome.Refreshed
                : TokenRefreshOutcome.SessionChanged;
        }
        catch (Exception)
        {
            return TokenRefreshOutcome.TemporaryFailure;
        }
    }

    /// <summary>
    /// Один обмен: снимок, для которого он начат, и стабильная задача с его исходом.
    /// </summary>
    /// <param name="Snapshot">Снимок сессии, предъявленный серверу.</param>
    /// <param name="Completion">Задача, завершающаяся исходом обмена для всех ожидающих.</param>
    private sealed record InFlight(
        TokenSessionSnapshot Snapshot,
        Task<TokenRefreshOutcome> Completion);
}
