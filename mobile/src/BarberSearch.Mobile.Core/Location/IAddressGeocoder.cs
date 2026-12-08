namespace BarberSearch.Mobile.Core.Location;

/// <summary>
/// Перевод адреса в точку на карте — для маршрута к салону записи.
/// </summary>
/// <remarks>
/// <para>
/// Интерфейс отдельный от <see cref="ICityLocator"/>, потому что это обратное направление:
/// там точка становится городом, здесь адрес — точкой. Публичная карточка мастера отдаёт салон
/// без координат, поэтому экран «Записей» получает точку из системного геокодера по адресу,
/// который уже есть в строке записи.
/// </para>
/// <para>
/// Реализация не бросает исключений на отказ платформы и возвращает <c>null</c>: карта —
/// подсказка, а не данные экрана. Отмена вызывающего кода
/// (<see cref="OperationCanceledException"/>) пробрасывается, потому что это закрытый экран,
/// а не «точки нет».
/// </para>
/// </remarks>
public interface IAddressGeocoder
{
    /// <summary>
    /// Переводит адрес в координаты.
    /// </summary>
    /// <param name="address">Город и адрес салона одной строкой.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Первая найденная точка либо <c>null</c>, если геокодер её не знает.</returns>
    /// <exception cref="OperationCanceledException">Вызывающий код отменил чтение.</exception>
    Task<GeoPosition?> GetPositionAsync(string address, CancellationToken cancellationToken = default);
}
