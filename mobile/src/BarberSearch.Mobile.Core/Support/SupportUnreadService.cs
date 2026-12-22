using BarberSearch.Mobile.Core.Api.Support;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Support;

/// <summary>
/// Хранит число непрочитанных сообщений поддержки и обновляет его по сессии.
/// </summary>
/// <remarks>
/// <para>
/// Одно чтение счётчика на весь бейдж: вызывающие (вкладка, платформа) читают
/// <see cref="Count"/> и <see cref="BadgeText"/>, а обновление просят через
/// <see cref="RefreshAsync"/>. Ответы не применяются после смены
/// <see cref="TokenSession.SessionGeneration"/>: запоздалое число прежнего пользователя
/// не должно попасть в бейдж нового.
/// </para>
/// <para>
/// Чтение счётчика коалесцируется: пока одно чтение в полёте, одновременные вызовы
/// <see cref="RefreshAsync"/> не запускают параллельных запросов, а любой вызов во время
/// чтения заказывает ровно одно повторное чтение после него. Счётчик — подсказка, поэтому
/// наружу из <see cref="RefreshAsync"/> не выходит ничего: любая ошибка тихо гасит бейдж.
/// </para>
/// <para>
/// Число кэшируется в пользовательском пространстве локального кэша. Успешное чтение
/// сохраняет ответ, а офлайн или сетевой сбой отдают последнюю сохранённую копию, пока она
/// не устарела; без неё бейдж, как и раньше, гаснет. Пометки «сохранённые данные» у бейджа
/// нет: счётчик — подсказка, а не содержимое экрана.
/// </para>
/// <para>
/// <see cref="Changed"/> может подниматься с фонового потока: Core не знает про диспетчер
/// MAUI, и подписчик сам переходит на UI-поток перед обновлением интерфейса.
/// </para>
/// </remarks>
public sealed class SupportUnreadService : ISupportUnreadService, IDisposable
{
    private readonly ISupportApi _supportApi;
    private readonly TokenSession _session;

    /// <summary>
    /// Ридер локального кэша; <c>null</c> — прежнее поведение без кэша.
    /// </summary>
    private readonly IOfflineReader? _offline;

    /// <summary>
    /// Защищает счётчик и состояние коалесцирующего цикла обновления.
    /// </summary>
    private readonly object _sync = new();

    /// <summary>
    /// Последнее показанное число; читается и пишется без замка.
    /// </summary>
    private int _count;

    /// <summary>
    /// Текущий цикл обновления; <c>null</c>, когда чтений в работе нет.
    /// </summary>
    private TaskCompletionSource? _cycle;

    /// <summary>
    /// Токен первого вызова текущего цикла: им ограничены все чтения цикла.
    /// </summary>
    private CancellationToken _cycleToken;

    /// <summary>
    /// Пришёл вызов <see cref="RefreshAsync"/>, пока цикл уже шёл: после текущего чтения
    /// нужно выполнить ещё одно.
    /// </summary>
    private bool _pending;

    private int _disposed;

    /// <summary>
    /// Создаёт сервис счётчика над клиентом поддержки, сессией и необязательным ридером кэша.
    /// </summary>
    /// <param name="supportApi">Клиент поддержки, читающий число непрочитанных.</param>
    /// <param name="session">Сессия — источник правды о входе и смене пользователя.</param>
    /// <param name="offline">
    /// Ридер локального кэша; <c>null</c> оставляет прежнее поведение — только сетевой запрос
    /// и гашение бейджа при любом сбое.
    /// </param>
    public SupportUnreadService(
        ISupportApi supportApi,
        TokenSession session,
        IOfflineReader? offline = null)
    {
        ArgumentNullException.ThrowIfNull(supportApi);
        ArgumentNullException.ThrowIfNull(session);

        _supportApi = supportApi;
        _session = session;
        _offline = offline;

        _session.SessionEnded += OnSessionEnded;
        _session.SessionStarted += OnSessionStarted;
    }

    /// <inheritdoc />
    public int Count => Volatile.Read(ref _count);

    /// <inheritdoc />
    public bool HasUnread => Count > 0;

    /// <inheritdoc />
    public string BadgeText
    {
        get
        {
            var count = Count;

            return count == 0 ? string.Empty : SupportText.BadgeCount(count);
        }
    }

    /// <summary>
    /// Поднимается, когда <see cref="Count"/> действительно изменился.
    /// </summary>
    /// <remarks>
    /// Событие синхронное и может прийти с фонового потока: Core не знает про диспетчер
    /// MAUI, поэтому подписчик обязан сам перейти на UI-поток перед обновлением бейджа.
    /// </remarks>
    public event EventHandler? Changed;

    /// <inheritdoc />
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        Task cycle;
        var start = false;

        lock (_sync)
        {
            _pending = true;

            if (_cycle is null)
            {
                _cycle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _cycleToken = cancellationToken;
                start = true;
            }

            cycle = _cycle.Task;
        }

        if (start)
        {
            _ = RunCycleAsync();
        }

        try
        {
            await cycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Вызывающий отменил ожидание: чтение продолжается в фоне и само обновит
            // счётчик либо погасит бейдж, а отменённый вызов не должен бросать.
        }
        catch (Exception)
        {
            // Страховка контракта «RefreshAsync ничего не бросает»: цикл обновления гасит
            // свои сбои сам, и ожидающий не должен упасть из-за непредвиденной ошибки.
        }
    }

    /// <inheritdoc />
    public void Clear() => SetCount(0);

    /// <summary>
    /// Отписывается от событий сессии.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _session.SessionEnded -= OnSessionEnded;
        _session.SessionStarted -= OnSessionStarted;
    }

    /// <summary>
    /// Сессия завершена: бейдж исчезает сразу, не дожидаясь запоздалого ответа.
    /// </summary>
    private void OnSessionEnded(object? sender, EventArgs e) => Clear();

    /// <summary>
    /// Новая сессия: число непрочитанных читается в фоне.
    /// </summary>
    /// <remarks>
    /// Событие приходит с сетевого потока; <see cref="RefreshAsync"/> сам не бросает,
    /// поэтому сбой чтения не уронит вход.
    /// </remarks>
    private void OnSessionStarted(object? sender, EventArgs e) => _ = RefreshAsync();

    /// <summary>
    /// Выполняет заказанные чтения, пока есть очередь, и завершает ожидающих цикла.
    /// </summary>
    /// <remarks>
    /// Один цикл обслуживает все одновременные вызовы <see cref="RefreshAsync"/>: пока он
    /// идёт, новый вызов только поднимает <see cref="_pending"/>, и после текущего чтения
    /// выполняется ровно одно дополнительное. Так параллельных <c>GET</c> не бывает, а
    /// явное обновление, пришедшее после начала чтения, не теряется.
    /// </remarks>
    private async Task RunCycleAsync()
    {
        try
        {
            while (true)
            {
                CancellationToken cancellationToken;

                lock (_sync)
                {
                    if (!_pending)
                    {
                        var cycle = _cycle;
                        _cycle = null;
                        cycle?.TrySetResult();
                        return;
                    }

                    _pending = false;
                    cancellationToken = _cycleToken;
                }

                await RefreshOnceAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // RefreshOnceAsync гасит свои сбои сам; это последняя страховка, чтобы ожидающие
            // не зависли навсегда из-за непредвиденной ошибки вне его try.
            TaskCompletionSource? cycle;

            lock (_sync)
            {
                cycle = _cycle;
                _cycle = null;
                _pending = false;
            }

            cycle?.TrySetResult();
        }
    }

    /// <summary>
    /// Одно чтение счётчика: ленивая загрузка сессии, запрос и применение ответа.
    /// </summary>
    /// <remarks>
    /// Поколение сессии снимается до загрузки и проверяется после ответа: запоздалое число
    /// или сбой прежнего пользователя не должны перезаписать бейдж нового. Без сессии
    /// запрос не уходит, а счётчик сбрасывается в ноль. Любое исключение остаётся здесь.
    /// С ридером чтение идёт через пользовательский кэш: офлайн и сетевой сбой отдают
    /// сохранённое число, а промах кэша и терминальный отказ, как и раньше, гасят бейдж.
    /// </remarks>
    private async Task RefreshOnceAsync(CancellationToken cancellationToken)
    {
        var generation = _session.SessionGeneration;

        try
        {
            await _session.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);

            if (!_session.IsAuthenticated)
            {
                SetCount(0);
                return;
            }

            if (generation != _session.SessionGeneration)
            {
                return;
            }

            var count = _offline is null
                ? await _supportApi
                    .GetUnreadCountAsync(cancellationToken)
                    .ConfigureAwait(false)
                : (await _offline
                    .ReadAsync(
                        CacheKeys.User(CacheKeys.SupportUnread),
                        token => FetchIfCurrentAsync(generation, token),
                        CacheDurations.UserData,
                        cancellationToken)
                    .ConfigureAwait(false)).Value;

            ApplyIfCurrent(generation, count);
        }
        catch (Exception)
        {
            // Сеть, 5xx, 401, отмена и любой другой сбой — не ошибка экрана: бейдж гаснет,
            // а вызывающий ничего не узнаёт. Запоздалый сбой прошлой сессии не стирает
            // число нового пользователя благодаря проверке поколения в ApplyIfCurrent.
            ApplyIfCurrent(generation, 0);
        }
    }

    /// <summary>
    /// Читает число из сети и не отдаёт его ридеру, если сессия сменилась за время запроса.
    /// </summary>
    /// <remarks>
    /// Проверка поколения в <see cref="ApplyIfCurrent"/> защищает только бейдж: без этого
    /// предохранителя ридер записал бы число прежнего пользователя в пользовательское
    /// пространство кэша нового, уже после его очистки. Терминальный сбой ридер кэшем не
    /// подменяет, поэтому устаревшее число не попадёт ни в бейдж, ни в кэш.
    /// </remarks>
    /// <param name="generation">Поколение сессии, снятое перед чтением.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Число непрочитанных текущей сессии.</returns>
    private async Task<int> FetchIfCurrentAsync(int generation, CancellationToken cancellationToken)
    {
        var count = await _supportApi
            .GetUnreadCountAsync(cancellationToken)
            .ConfigureAwait(false);

        if (generation != _session.SessionGeneration)
        {
            throw new InvalidOperationException("Сессия сменилась во время чтения счётчика.");
        }

        return count;
    }

    /// <summary>
    /// Применяет ответ, только если сессия не сменилась, и поднимает событие об изменении.
    /// </summary>
    /// <param name="generation">Поколение сессии, снятое перед чтением.</param>
    /// <param name="count">Число из ответа; отрицательное прижимается к нулю.</param>
    private void ApplyIfCurrent(int generation, int count)
    {
        var changed = false;

        lock (_sync)
        {
            if (generation != _session.SessionGeneration)
            {
                return;
            }

            var normalized = Math.Max(count, 0);

            if (_count != normalized)
            {
                Volatile.Write(ref _count, normalized);
                changed = true;
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Меняет счётчик и поднимает <see cref="Changed"/>, только если число изменилось.
    /// </summary>
    /// <param name="count">Новое число непрочитанных; отрицательным не бывает.</param>
    private void SetCount(int count)
    {
        var changed = false;

        lock (_sync)
        {
            if (_count != count)
            {
                Volatile.Write(ref _count, count);
                changed = true;
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
