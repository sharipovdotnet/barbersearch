using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Push;

namespace BarberSearch.Mobile.Navigation;

/// <summary>
/// Переводит мастера и администратора на их рабочий экран: после холодного запуска
/// с восстановленным входом и после нового входа или разблокировки быстрого входа.
/// </summary>
/// <remarks>
/// <para>
/// Стартовый экран — подсказка, а не обязанность: ошибки планирования, навигации и
/// отсутствие Shell здесь гасятся, чтобы приложение осталось на вкладке по умолчанию,
/// но не упало. Клиент и незнакомая роль маршрута не получают и остаются на «Поиске».
/// </para>
/// <para>
/// Холодный запуск планирует только <see cref="ScheduleStartup"/>: его вызывает окно,
/// когда Shell уже загружен. Подписка на <see cref="TokenSession.SessionStarted"/> ведёт
/// вход и разблокировку быстрого входа; смена языка и возврат в приложение стартовый
/// экран заново не запускают, поэтому роутер ни на что другое не подписывается.
/// </para>
/// </remarks>
public sealed class RoleLandingRouter : IDisposable
{
    private readonly TokenSession _session;
    private readonly RoleLandingPlanner _planner;
    private readonly NotificationTapRouter _notifications;
    private int _startupScheduled;
    private int _isRouting;
    private int _disposed;

    /// <summary>
    /// Создаёт роутер и подписывается на начало сессии.
    /// </summary>
    /// <param name="session">Сессия: её старт запускает выбор экрана после входа.</param>
    /// <param name="planner">Планировщик стартового маршрута по роли.</param>
    /// <param name="notifications">Нажатия уведомлений: их переход важнее стартового экрана.</param>
    /// <exception cref="ArgumentNullException">Любой аргумент равен <c>null</c>.</exception>
    public RoleLandingRouter(
        TokenSession session,
        RoleLandingPlanner planner,
        NotificationTapRouter notifications)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(planner);
        ArgumentNullException.ThrowIfNull(notifications);

        _session = session;
        _planner = planner;
        _notifications = notifications;

        // Роутер — синглтон, резолвится при сборке окна и живёт всё приложение: подписка
        // на вход не должна зависеть от того, какой экран открыт в этот момент.
        _session.SessionStarted += OnSessionStarted;
    }

    /// <summary>
    /// Планирует стартовый экран холодного запуска один раз за процесс.
    /// </summary>
    /// <remarks>
    /// Метод идемпотентен: <c>Shell.Loaded</c> срабатывает и после пересборки Shell при
    /// смене языка, но стартовый экран там уже не актуален, поэтому повторный вызов
    /// ничего не делает. Переход ставится в очередь главного потока: окно зовёт метод
    /// из события загрузки, а Shell и навигация живут только на UI-потоке.
    /// </remarks>
    public void ScheduleStartup()
    {
        if (Interlocked.Exchange(ref _startupScheduled, 1) != 0)
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(RouteStartupOnMainThread);
    }

    /// <summary>
    /// Отписывается от события сессии.
    /// </summary>
    /// <remarks>
    /// Роутер — синглтон и живёт столько же, сколько приложение, поэтому в рабочем коде
    /// метод не вызывается: он снимает подписку, если экземпляр когда-нибудь освободят.
    /// </remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _session.SessionStarted -= OnSessionStarted;
    }

    /// <summary>
    /// Принимает начало сессии с сетевого потока и передаёт работу главному.
    /// </summary>
    /// <param name="sender">Сессия.</param>
    /// <param name="e">Аргументы события.</param>
    private void OnSessionStarted(object? sender, EventArgs e)
    {
        // Событие сессии синхронное и приходит с сетевого потока: Shell и его адрес
        // трогать можно только на главном потоке, поэтому переход ставится в его очередь.
        MainThread.BeginInvokeOnMainThread(RouteSessionStartOnMainThread);
    }

    /// <summary>
    /// Запускает стартовый переход главного потока, не бросая исключений наружу.
    /// </summary>
    private void RouteStartupOnMainThread() => _ = RouteStartupAsync();

    /// <summary>
    /// Запускает переход после входа главного потока, не бросая исключений наружу.
    /// </summary>
    private void RouteSessionStartOnMainThread() => _ = RouteSessionStartAsync();

    /// <summary>
    /// Переводит холодный запуск на экран роли, если пользователь ещё никуда не ушёл.
    /// </summary>
    /// <returns>Задача перехода.</returns>
    private async Task RouteStartupAsync()
    {
        try
        {
            if (Interlocked.Exchange(ref _isRouting, 1) != 0)
            {
                return;
            }

            try
            {
                var shell = Shell.Current;

                // Нажатие уведомления важнее роли: Shell может ещё стоять на «Поиске»,
                // пока цель нажатия ждёт своей очереди.
                if (_notifications.HasReceivedRoute
                    || shell is null
                    || !IsStartupLocation(LocationOf(shell)))
                {
                    return;
                }

                var sessionGeneration = _session.SessionGeneration;
                var route = await _planner.PlanStartupAsync();

                if (string.IsNullOrWhiteSpace(route))
                {
                    return;
                }

                // Пока планировщик читал кэш, человек мог уйти с «Поиска», прийти
                // нажатие уведомления или смениться сессия: переход не должен спорить
                // с уже выбранным экраном и чужой ролью.
                if (_notifications.HasReceivedRoute)
                {
                    return;
                }

                shell = Shell.Current;

                if (shell is null || !IsStartupLocation(LocationOf(shell)))
                {
                    return;
                }

                // Выход или смена аккаунта за время планирования делают маршрут чужим:
                // роль из кэша принадлежала уже другой сессии.
                if (_session.SessionGeneration != sessionGeneration)
                {
                    return;
                }

                await shell.GoToAsync(route);
            }
            finally
            {
                Volatile.Write(ref _isRouting, 0);
            }
        }
        catch (Exception)
        {
            // Стартовый экран — подсказка: сбой навигации не должен ронять приложение.
        }
    }

    /// <summary>
    /// Переводит приложение на экран роли после входа, если оно стоит на корне «Профиля».
    /// </summary>
    /// <returns>Задача перехода.</returns>
    /// <remarks>
    /// Переход выполняется только с корня «Профиля»: вход и разблокировка быстрого входа
    /// происходят там, а с другой вкладки или дочернего экрана человек уже выбрал, куда
    /// идти. Адрес проверяется до планирования, чтобы не делать лишнего запроса профиля.
    /// </remarks>
    private async Task RouteSessionStartAsync()
    {
        try
        {
            if (Interlocked.Exchange(ref _isRouting, 1) != 0)
            {
                return;
            }

            try
            {
                var shell = Shell.Current;

                if (shell is null
                    || !RoleLandingRoutes.IsAtTab(LocationOf(shell), RoleLandingRoutes.ProfileTab))
                {
                    return;
                }

                var sessionGeneration = _session.SessionGeneration;
                var route = await _planner.PlanSessionStartAsync();

                if (string.IsNullOrWhiteSpace(route))
                {
                    return;
                }

                // Пока читался профиль, экран мог смениться или сессия — выйти либо
                // стать другой: переходим, только если человек всё ещё стоит на корне
                // «Профиля» и та же сессия жива.
                shell = Shell.Current;

                if (shell is null
                    || !RoleLandingRoutes.IsAtTab(LocationOf(shell), RoleLandingRoutes.ProfileTab))
                {
                    return;
                }

                // Выход или смена аккаунта за время запроса делают роль чуждой текущей
                // сессии: чужой маршрут не должен открыться.
                if (_session.SessionGeneration != sessionGeneration)
                {
                    return;
                }

                await shell.GoToAsync(route);
            }
            finally
            {
                Volatile.Write(ref _isRouting, 0);
            }
        }
        catch (Exception)
        {
            // Экран после входа — подсказка: сбой навигации не должен ронять приложение.
        }
    }

    /// <summary>
    /// Возвращает адрес Shell или <c>null</c>, если состояние ещё не задано.
    /// </summary>
    /// <param name="shell">Текущий Shell.</param>
    /// <returns>Адрес навигации Shell.</returns>
    private static string? LocationOf(Shell shell) =>
        shell.CurrentState?.Location?.OriginalString;

    /// <summary>
    /// Считается ли адрес стартовым: пустой или корень «Поиска».
    /// </summary>
    /// <remarks>
    /// Пустой адрес значит, что Shell ещё не выбрал вкладку: это тоже старт, а не
    /// намерение пользователя, поэтому переход по роли здесь разрешён.
    /// </remarks>
    /// <param name="location">Адрес Shell или <c>null</c>.</param>
    /// <returns><c>true</c>, если человек ещё никуда не ушёл.</returns>
    private static bool IsStartupLocation(string? location) =>
        string.IsNullOrWhiteSpace(location)
        || RoleLandingRoutes.IsAtTab(location, RoleLandingRoutes.SearchTab);
}
