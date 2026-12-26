using System.Net;
using System.Net.Http.Headers;

namespace BarberSearch.Mobile.Core.Auth;

/// <summary>
/// Подставляет Bearer-токен и переживает истечение access-токена одним refresh и одним повтором.
/// </summary>
/// <remarks>
/// <para>
/// Проактивного продления по времени нет: приложение не хранит срок жизни токена и узнаёт
/// о нём только по <c>401</c>. Так клиентские часы не участвуют в решении, а лишних запросов
/// к серверу не появляется.
/// </para>
/// <para>
/// Refresh строго один на все параллельные <c>401</c> во всём приложении: сервер ротирует
/// refresh при каждом обмене, и два одновременных обмена предъявили бы один и тот же токен —
/// второй запрос получил бы <c>auth.refresh.reused</c>, и сервер отозвал бы всю цепочку.
/// Обменом управляет общий для приложения <see cref="TokenRefreshCoordinator"/>, а не сам
/// обработчик: у каждого типизированного клиента свой экземпляр обработчика, поэтому
/// собственный семафор одного экземпляра не защищал бы от соседнего клиента. После ожидания
/// пара перепроверяется: возможно, её уже обновил соседний запрос.
/// </para>
/// <para>
/// На <c>401</c> обработчик просит координатор обновить пару и повторяет запрос ровно один раз
/// с актуальным токеном. Второй <c>401</c> уходит наружу без нового обмена. Повтор возможен
/// только в пределах той же идентичности сессии: после выхода или входа другим аккаунтом
/// запрос не уходит с чужим токеном.
/// </para>
/// <para>
/// Отказ сервера (<c>401</c>) на refresh — единственный повод стирать сессию; это делает
/// координатор. <c>429</c>, <c>5xx</c> и обрыв сети — временные: токен жив, и через минуту
/// тот же запрос пройдёт.
/// </para>
/// </remarks>
public sealed class AuthenticatedHttpHandler : DelegatingHandler
{
    private readonly TokenRefreshCoordinator _refreshCoordinator;
    private readonly TokenSession _session;

    /// <summary>
    /// Создаёт обработчик поверх сессии и общего координатора refresh.
    /// </summary>
    /// <param name="refreshCoordinator">Общий для приложения координатор refresh.</param>
    /// <param name="session">Сессия, из которой берётся токен для заголовка.</param>
    public AuthenticatedHttpHandler(TokenRefreshCoordinator refreshCoordinator, TokenSession session)
    {
        ArgumentNullException.ThrowIfNull(refreshCoordinator);
        ArgumentNullException.ThrowIfNull(session);

        _refreshCoordinator = refreshCoordinator;
        _session = session;
    }

    /// <summary>
    /// Ставит заголовок, отправляет запрос и при <c>401</c> повторяет его после обновления пары.
    /// </summary>
    /// <param name="request">Запрос.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Ответ сервера; второй <c>401</c> уходит наружу без повторов.</returns>
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await _session.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);

        // Снимок до отправки: по нему потом видно, не обновил ли пару соседний запрос,
        // пока этот ждал свою очередь на refresh, и не сменилась ли идентичность сессии.
        var used = _session.Snapshot();

        if (used.AccessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", used.AccessToken);
        }

        // Тело приходится запомнить до отправки: повтору нужен новый HttpRequestMessage,
        // а первый уже израсходовал исходный контент.
        var content = request.Content is null
            ? null
            : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode != HttpStatusCode.Unauthorized || used.AccessToken is null)
        {
            return response;
        }

        var outcome = await _refreshCoordinator
            .RefreshIfStaleAsync(used, cancellationToken)
            .ConfigureAwait(false);

        if (outcome != TokenRefreshOutcome.Refreshed)
        {
            return response;
        }

        // Пока шёл обмен, сессия могла завершиться или войти другим аккаунтом: повтор
        // с чужим токеном недопустим, наружу уходит исходный 401.
        var current = _session.Snapshot();

        if (current.SessionGeneration != used.SessionGeneration || current.AccessToken is null)
        {
            return response;
        }

        var retry = Clone(request, content);
        retry.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.AccessToken);

        response.Dispose();

        return await base.SendAsync(retry, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Собирает запрос для повтора из метода, адреса, заголовков и запомненного тела.
    /// </summary>
    /// <remarks>
    /// Заголовок авторизации копируется вместе с остальными и сразу перезаписывается новым
    /// токеном — так у повтора не остаётся шанса уйти со старым.
    /// </remarks>
    private static HttpRequestMessage Clone(HttpRequestMessage request, byte[]? content)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Version = request.Version,
            VersionPolicy = request.VersionPolicy,
        };

        foreach (var header in request.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (content is not null && request.Content is not null)
        {
            var body = new ByteArrayContent(content);

            foreach (var header in request.Content.Headers)
            {
                body.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            clone.Content = body;
        }

        foreach (var option in request.Options)
        {
            clone.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
        }

        return clone;
    }
}
