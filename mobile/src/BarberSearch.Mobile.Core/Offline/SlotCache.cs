using System.Runtime.ExceptionServices;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Bookings;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Кэш слотов поверх <see cref="ILocalCache"/>: онлайн-ответ, откат и фильтрация прошлого.
/// </summary>
/// <remarks>
/// <para>
/// Слоты создания хранятся в публичном пространстве (переживают выход), слоты переноса — в
/// пользовательском (очищаются при завершении сессии). Ключ дня строится через
/// <see cref="CacheKeys"/>, чтобы инвалидатор и экран удаляли одну и ту же запись.
/// </para>
/// <para>
/// Перед показом убираются слоты с началом не позже «сейчас + 5 минут» и слоты прошедшей
/// даты: даже свежий кэш мог быть снят в момент, когда слот уже начался. Исключение — отмена
/// вызывающего; сбой хранилища даёт <see cref="SlotCacheFreshness.Unavailable"/>.
/// </para>
/// </remarks>
public sealed class SlotCache : ISlotCache
{
    /// <summary>
    /// Допуск сервера к началу слота: слот, начавшийся не раньше чем пять минут назад,
    /// считается допустимым; экран скрывает даже более близкие к прошлому слоты.
    /// </summary>
    private static readonly TimeSpan StartTolerance = TimeSpan.FromMinutes(5);

    private readonly IBarberSearchApi _barberSearchApi;
    private readonly IBookingsApi _bookingsApi;
    private readonly ILocalCache _cache;
    private readonly IConnectivity _connectivity;
    private readonly TimeProvider _timeProvider;
    private readonly IOfflineDiagnostics? _diagnostics;

    /// <summary>
    /// Создаёт кэш слотов.
    /// </summary>
    /// <param name="barberSearchApi">Публичное чтение слотов мастера.</param>
    /// <param name="bookingsApi">Чтение слотов переноса записи.</param>
    /// <param name="cache">Локальное хранилище ответов.</param>
    /// <param name="connectivity">Подсказка о наличии сети.</param>
    /// <param name="timeProvider">Часы для свежести и фильтрации прошлого.</param>
    /// <param name="diagnostics">Обезличенный приёмник; может отсутствовать.</param>
    public SlotCache(
        IBarberSearchApi barberSearchApi,
        IBookingsApi bookingsApi,
        ILocalCache cache,
        IConnectivity connectivity,
        TimeProvider timeProvider,
        IOfflineDiagnostics? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(barberSearchApi);
        ArgumentNullException.ThrowIfNull(bookingsApi);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(connectivity);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _barberSearchApi = barberSearchApi;
        _bookingsApi = bookingsApi;
        _cache = cache;
        _connectivity = connectivity;
        _timeProvider = timeProvider;
        _diagnostics = diagnostics;
    }

    /// <inheritdoc />
    public async Task<SlotCacheResult> GetBarberSlotsAsync(
        Guid barberProfileId,
        DateOnly slotDate,
        Guid? hairServiceId,
        Guid salonId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var key = CacheKeys.Public(
            CacheKeys.BarberSlots(barberProfileId, salonId, hairServiceId, slotDate));

        if (_connectivity.IsOnline)
        {
            try
            {
                var response = await _barberSearchApi
                    .GetSlotsAsync(barberProfileId, slotDate, hairServiceId, salonId, cancellationToken)
                    .ConfigureAwait(false);

                await TryWriteAsync(key, response, cancellationToken).ConfigureAwait(false);

                var fresh = new SlotCacheResult(
                    Filter(response, slotDate, _timeProvider.GetUtcNow()),
                    SlotCacheFreshness.Fresh,
                    SavedAt: null);

                RecordSlots(fresh.Freshness);

                return fresh;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                if (!ApiFailureClassifier.Classify(exception, cancellationToken).IsRetryable())
                {
                    ExceptionDispatchInfo.Capture(exception).Throw();
                }
            }
        }

        var cached = await ReadCachedAsync<BarberSlotsResponse>(key, slotDate, cancellationToken)
            .ConfigureAwait(false);

        RecordSlots(cached.Freshness);

        return cached;
    }

    /// <inheritdoc />
    public async Task<SlotCacheResult> GetRescheduleSlotsAsync(
        Guid bookingId,
        DateOnly slotDate,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var key = CacheKeys.User(CacheKeys.RescheduleSlots(bookingId, slotDate));

        if (_connectivity.IsOnline)
        {
            try
            {
                var response = await _bookingsApi
                    .GetRescheduleSlotsAsync(bookingId, slotDate, cancellationToken)
                    .ConfigureAwait(false);

                await TryWriteAsync(key, response, cancellationToken).ConfigureAwait(false);

                var fresh = new SlotCacheResult(
                    Filter(response, slotDate, _timeProvider.GetUtcNow()),
                    SlotCacheFreshness.Fresh,
                    SavedAt: null);

                RecordSlots(fresh.Freshness);

                return fresh;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                if (!ApiFailureClassifier.Classify(exception, cancellationToken).IsRetryable())
                {
                    ExceptionDispatchInfo.Capture(exception).Throw();
                }
            }
        }

        var cached = await ReadCachedAsync<BarberSlotsResponse>(key, slotDate, cancellationToken)
            .ConfigureAwait(false);

        RecordSlots(cached.Freshness);

        return cached;
    }

    /// <inheritdoc />
    public Task InvalidateBarberDayAsync(
        Guid barberProfileId,
        Guid salonId,
        Guid? hairServiceId,
        DateOnly slotDate,
        CancellationToken cancellationToken = default) =>
        RemoveAsync(
            CacheKeys.Public(
                CacheKeys.BarberSlots(barberProfileId, salonId, hairServiceId, slotDate)),
            cancellationToken);

    /// <inheritdoc />
    public Task InvalidateRescheduleAsync(
        Guid bookingId,
        DateOnly slotDate,
        CancellationToken cancellationToken = default) =>
        RemoveAsync(
            CacheKeys.User(CacheKeys.RescheduleSlots(bookingId, slotDate)),
            cancellationToken);

    /// <summary>
    /// Читает кэш и определяет свежесть; запись старше суток удаляется и считается промахом.
    /// </summary>
    private async Task<SlotCacheResult> ReadCachedAsync<T>(
        string key,
        DateOnly slotDate,
        CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            var entry = await _cache
                .ReadAsync<T>(key, cancellationToken)
                .ConfigureAwait(false);

            if (entry?.Value is not BarberSlotsResponse response)
            {
                return Unavailable();
            }

            var now = _timeProvider.GetUtcNow();
            var age = now - entry.SavedAt;

            if (age > CacheDurations.SlotsMaxAge)
            {
                await TryRemoveAsync(key, cancellationToken).ConfigureAwait(false);

                return Unavailable();
            }

            return new SlotCacheResult(
                Filter(response, slotDate, now),
                age <= CacheDurations.SlotsFresh
                    ? SlotCacheFreshness.CachedFresh
                    : SlotCacheFreshness.CachedStale,
                entry.SavedAt);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Сбой хранилища — «слотов нет», а не падение экрана.
            return Unavailable();
        }
    }

    /// <summary>
    /// Убирает из сетки прошедшие даты и слоты, которые уже начались или начнутся в
    /// ближайшие пять минут.
    /// </summary>
    private static BarberSlotsResponse Filter(
        BarberSlotsResponse response,
        DateOnly slotDate,
        DateTimeOffset now)
    {
        var slotDatePassed = slotDate < LocalDate(now, response.TimeZoneId);

        if (slotDatePassed)
        {
            return response with { Slots = [] };
        }

        var cutoff = now + StartTolerance;
        var slots = response.Slots ?? [];

        return response with
        {
            Slots = slots.Where(slot => slot.StartAt > cutoff).ToList(),
        };
    }

    /// <summary>
    /// Локальная дата салона по его поясу; неизвестный пояс даёт дату UTC.
    /// </summary>
    private static DateOnly LocalDate(DateTimeOffset now, string? timeZoneId)
    {
        if (!string.IsNullOrWhiteSpace(timeZoneId)
            && TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var zone))
        {
            return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        }

        return DateOnly.FromDateTime(now.UtcDateTime);
    }

    /// <summary>
    /// Пишет онлайн-ответ в кэш; сбой записи не превращает успешный ответ в ошибку.
    /// </summary>
    private async Task TryWriteAsync<T>(
        string key,
        T value,
        CancellationToken cancellationToken)
    {
        try
        {
            await _cache.WriteAsync(key, value, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Кэш необязателен: человек уже получил свежий ответ сервера.
        }
    }

    /// <summary>
    /// Удаляет запись кэша; ошибка хранилища не выходит наружу.
    /// </summary>
    private async Task RemoveAsync(string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _cache.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Инвалидация best-effort: следующий онлайн-запрос всё равно обновит сетку.
        }
    }

    /// <summary>
    /// Удаляет запись кэша при истёкшем сроке; ошибка удаления не меняет ответ.
    /// </summary>
    private Task TryRemoveAsync(string key, CancellationToken cancellationToken) =>
        RemoveAsync(key, cancellationToken);

    /// <summary>
    /// Результат «слотов нет».
    /// </summary>
    private static SlotCacheResult Unavailable() =>
        new(null, SlotCacheFreshness.Unavailable, SavedAt: null);

    /// <summary>
    /// Записывает обезличенный исход чтения слотов.
    /// </summary>
    /// <param name="freshness">Свежесть результата.</param>
    private void RecordSlots(SlotCacheFreshness freshness)
    {
        if (_diagnostics is null)
        {
            return;
        }

        try
        {
            _diagnostics.Record(new OfflineDiagnostic(
                OfflineDiagnosticArea.Slots,
                "Slots.Cache",
                Outcome: freshness.ToString()));
        }
        catch (Exception)
        {
            // Диагностика не должна влиять на чтение слотов.
        }
    }
}
