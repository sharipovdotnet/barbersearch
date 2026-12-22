using System.Runtime.ExceptionServices;
using BarberSearch.Mobile.Core.Api;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Ридер, который отдаёт свежий ответ, а при сетевом сбое — последнюю сохранённую копию.
/// </summary>
/// <remarks>
/// <para>
/// Сохранённая запись читается только после неудачной сети, а не до неё: на обычном онлайн-
/// запросе лишнего чтения диска нет. Офлайн же сеть не трогается вовсе — экран получает кэш
/// мгновенно либо ошибку связи, если сохранять ещё нечего.
/// </para>
/// <para>
/// Терминальные ответы сервера и настоящая отмена не подменяются кэшем: <c>401</c> должен
/// завершить сессию, <c>404</c> — показать «не найдено», а отмена — остановить работу экрана.
/// Исходное исключение в этом случае пробрасывается с прежним стеком. Таймаут <c>HttpClient</c>
/// при живом токене классификатор считает <c>Transport</c>, поэтому кэш для него допустим.
/// </para>
/// <para>
/// Сбой чтения кэша — это «кэша нет», а не ошибка экрана; сбой записи после успешного
/// сетевого ответа тоже ни на что не влияет.
/// </para>
/// </remarks>
public sealed class OfflineReader : IOfflineReader
{
    private readonly ILocalCache _cache;
    private readonly IConnectivity _connectivity;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Создаёт ридер поверх кэша, подсказки о сети и часов.
    /// </summary>
    /// <param name="cache">Локальное хранилище ответов.</param>
    /// <param name="connectivity">Подсказка о наличии сети.</param>
    /// <param name="timeProvider">Часы для проверки срока жизни записи.</param>
    public OfflineReader(
        ILocalCache cache,
        IConnectivity connectivity,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(connectivity);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _cache = cache;
        _connectivity = connectivity;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public async Task<OfflineResult<T>> ReadAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> fetchAsync,
        TimeSpan maxAge,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(fetchAsync);

        if (maxAge <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxAge),
                maxAge,
                "Срок жизни сохранённой записи должен быть положительным.");
        }

        if (!_connectivity.IsOnline)
        {
            var cached = await ReadValidAsync<T>(key, maxAge, cancellationToken).ConfigureAwait(false);

            if (cached is not null)
            {
                return new OfflineResult<T>(cached.Value, true, cached.SavedAt);
            }

            // Тот же тип, что у сетевого сбоя: экран покажет своё «нет связи» и свой повтор.
            throw new HttpRequestException("Сети нет, а сохранённых данных нет.");
        }

        try
        {
            var value = await fetchAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await _cache.WriteAsync(key, value, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Кэш — вспомогательная копия: человек уже получил свежие данные, и сбой
                // записи не должен превращать успешное чтение в ошибку.
            }

            return new OfflineResult<T>(value, false, null);
        }
        catch (Exception exception)
        {
            if (ApiFailureClassifier.Classify(exception, cancellationToken).IsRetryable())
            {
                var cached = await ReadValidAsync<T>(key, maxAge, cancellationToken).ConfigureAwait(false);

                if (cached is not null)
                {
                    return new OfflineResult<T>(cached.Value, true, cached.SavedAt);
                }
            }

            // Терминальный отказ, отмена или кэша нет: исходное исключение и его стек
            // должны дойти до экрана ровно такими, какими их бросил запрос.
            ExceptionDispatchInfo.Capture(exception).Throw();
            throw;
        }
    }

    /// <summary>
    /// Читает запись и проверяет её срок жизни; любые сбои, кроме отмены, считает промахом.
    /// </summary>
    /// <param name="key">Ключ кэша.</param>
    /// <param name="maxAge">Допустимый возраст записи.</param>
    /// <param name="cancellationToken">Токен отмены вызывающего.</param>
    /// <returns>Действующая запись или <c>null</c>.</returns>
    private async Task<CacheEntry<T>?> ReadValidAsync<T>(
        string key,
        TimeSpan maxAge,
        CancellationToken cancellationToken)
    {
        try
        {
            var entry = await _cache.ReadAsync<T>(key, cancellationToken).ConfigureAwait(false);

            if (entry is null)
            {
                return null;
            }

            var age = _timeProvider.GetUtcNow() - entry.SavedAt;

            return age > maxAge ? null : entry;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Хранилище нарушило свой контракт или недоступно — для читателя это «кэша нет».
            return null;
        }
    }
}
