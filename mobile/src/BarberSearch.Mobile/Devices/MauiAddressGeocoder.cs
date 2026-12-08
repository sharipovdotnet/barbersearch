using BarberSearch.Mobile.Core.Location;
using Microsoft.Maui.Devices.Sensors;

namespace BarberSearch.Mobile.Devices;

/// <summary>
/// Адрес салона в точку на карте — для маршрута из «Записей».
/// </summary>
/// <remarks>
/// <para>
/// Прямое геокодирование платформы (<c>Geocoding.Default</c>) по строке «Город, адрес», которую
/// карточка мастера уже отдаёт в строке записи. Берётся первый результат: адрес содержит город,
/// поэтому неоднозначность между городами-тёзками снимается самим запросом.
/// </para>
/// <para>
/// Чтение ограничено таймаутом: у <c>GetLocationsAsync</c> нет токена отмены, а сетевой
/// геокодер iOS может отвечать секундами, тогда как нажатие на кнопку ждёт ответа. Точка
/// <c>0, 0</c> считается отсутствием результата: так платформа отвечает, когда адрес не найден,
/// а маршрут в Гвинейский залив хуже запасного поиска 2ГИС. Отмена вызывающего кода отличается
/// от таймаута и пробрасывается — экран уже ушёл.
/// </para>
/// </remarks>
public sealed class MauiAddressGeocoder : IAddressGeocoder
{
    /// <summary>
    /// Предел ожидания геокодера: нажатие не должно висеть дольше.
    /// </summary>
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public async Task<GeoPosition?> GetPositionAsync(
        string address,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        try
        {
            var locations = await Geocoding.Default
                .GetLocationsAsync(address.Trim())
                .WaitAsync(ReadTimeout, cancellationToken);

            var location = locations?.FirstOrDefault(candidate =>
                candidate.Latitude != 0 || candidate.Longitude != 0);

            return location is null
                ? null
                : new GeoPosition(location.Latitude, location.Longitude);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран ушёл: это не «точки нет».
            throw;
        }
        catch (Exception)
        {
            // Нет сервиса геокодера, нет сети, платформа ответила ошибкой или сработал
            // собственный таймаут. Для кнопки это один исход — точки нет.
            return null;
        }
    }
}
