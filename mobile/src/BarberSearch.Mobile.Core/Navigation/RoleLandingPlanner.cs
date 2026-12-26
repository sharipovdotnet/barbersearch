using BarberSearch.Contracts.Users.Me;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Navigation;

/// <summary>
/// Выбирает стартовый маршрут по роли: холодный запуск читает только локальный кэш,
/// вход и разблокировка — через офлайн-читалку.
/// </summary>
/// <remarks>
/// <para>
/// Планировщик — подсказка, а не обязательство: ответ <c>null</c> значит «оставь вкладку по
/// умолчанию», поэтому любой сбой сессии, кэша или сети здесь превращается в <c>null</c> и
/// не может сломать запуск приложения.
/// </para>
/// <para>
/// Два сценария различаются ценой ошибки. При холодном запуске восстановленная сессия уже
/// имеет сохранённый профиль, и ждать сеть нельзя: поздний ответ сдвинул бы экран с уже
/// показанной вкладки, а без связи старт вообще не получил бы ответа. Поэтому
/// <see cref="PlanStartupAsync"/> читает только локальный кэш. После входа или разблокировки
/// быстрого входа надёжного свежего профиля ещё нет, зато сеть только что работала:
/// <see cref="PlanSessionStartAsync"/> читает <c>GET api/users/me</c> через
/// <see cref="IOfflineReader"/>, который офлайн отдаёт последнюю сохранённую копию.
/// </para>
/// </remarks>
public sealed class RoleLandingPlanner
{
    private readonly TokenSession _session;
    private readonly ILocalCache _cache;
    private readonly IOfflineReader _offline;
    private readonly IAccountApi _accountApi;

    /// <summary>
    /// Создаёт планировщик поверх сессии, кэша, офлайн-читалки и API аккаунта.
    /// </summary>
    /// <param name="session">Сессия: проверка восстановленного входа.</param>
    /// <param name="cache">Локальный кэш: холодный запуск читает профиль только отсюда.</param>
    /// <param name="offline">Читалка «сеть, при сбое кэш» для входа и разблокировки.</param>
    /// <param name="accountApi">API аккаунта: источник свежего профиля при входе.</param>
    /// <exception cref="ArgumentNullException">Любой аргумент равен <c>null</c>.</exception>
    public RoleLandingPlanner(
        TokenSession session,
        ILocalCache cache,
        IOfflineReader offline,
        IAccountApi accountApi)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(offline);
        ArgumentNullException.ThrowIfNull(accountApi);

        _session = session;
        _cache = cache;
        _offline = offline;
        _accountApi = accountApi;
    }

    /// <summary>
    /// Планирует стартовый маршрут холодного запуска с восстановленной сессией.
    /// </summary>
    /// <remarks>
    /// Сеть не трогается: профиль берётся только из локального кэша под ключом
    /// <see cref="CacheKeys.User"/>(<see cref="CacheKeys.Me"/>). Так экран не прыгает после
    /// запоздалого ответа сервера и старт работает без связи; если кэша нет или он повреждён,
    /// вкладка остаётся по умолчанию. Любой сбой, включая ошибку сессии или хранилища, даёт
    /// <c>null</c>.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Абсолютный маршрут Shell либо <c>null</c>.</returns>
    public async Task<string?> PlanStartupAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!await _session.IsAuthenticatedAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            var entry = await _cache
                .ReadAsync<MyProfileResponse>(CacheKeys.User(CacheKeys.Me), cancellationToken)
                .ConfigureAwait(false);

            return RoleLandingRoutes.RouteFor(entry?.Value);
        }
        catch (Exception)
        {
            // Стартовый экран — подсказка: сбой сессии или хранилища не должен ломать запуск.
            return null;
        }
    }

    /// <summary>
    /// Планирует стартовый маршрут после входа или разблокировки быстрого входа.
    /// </summary>
    /// <remarks>
    /// Свежий профиль читается через <see cref="IOfflineReader"/> с ключом
    /// <see cref="CacheKeys.User"/>(<see cref="CacheKeys.Me"/>), сроком
    /// <see cref="CacheDurations.UserData"/> и запросом <c>GET api/users/me</c>. После входа
    /// надёжного кэша ещё нет, поэтому онлайн нужен ответ сервера, а офлайн читалка сама
    /// отдаст последнюю сохранённую копию. Любой сбой даёт <c>null</c>.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Абсолютный маршрут Shell либо <c>null</c>.</returns>
    public async Task<string?> PlanSessionStartAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!await _session.IsAuthenticatedAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            var result = await _offline
                .ReadAsync(
                    CacheKeys.User(CacheKeys.Me),
                    token => _accountApi.GetMyProfileAsync(token),
                    CacheDurations.UserData,
                    cancellationToken)
                .ConfigureAwait(false);

            return RoleLandingRoutes.RouteFor(result.Value);
        }
        catch (Exception)
        {
            // Вход не должен падать из-за подсказки о стартовом экране: остаётся вкладка по умолчанию.
            return null;
        }
    }
}
