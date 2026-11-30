using BarberSearch.Domain.Salons;

namespace BarberSearch.Contracts.Salons.CreateSalon;

/// <summary>
/// Данные запроса на создание салона.
/// </summary>
/// <remarks>
/// Контракт слоя Application: команда <c>CreateSalonCommand</c> несёт его целиком, а не
/// десять позиционных параметров, поэтому поля невозможно перепутать местами при передаче
/// в <c>Salon.Create</c>. Обязательность и формат полей проверяет домен — здесь только состав.
/// <para>
/// <see cref="Kind"/>, <see cref="IsListed"/> и <see cref="Type"/> необязательны и по умолчанию
/// повторяют прежнее поведение (<c>Salon</c>, <c>true</c>, <c>Barbershop</c>): старый клиент,
/// не приславший их, создаёт обычный барбершоп, который проходит модерацию. Тип места и флаг
/// каталога фронтенд присылает явно; торговый формат пока присылают не все клиенты (мобильное
/// приложение и кабинет — следующий срез), поэтому серверный дефолт нужен для совместимости.
/// Тип места и торговый формат приходят именами перечислений (числа запрещены настройками JSON,
/// R-23), а совместимость типа и видимости и известность формата проверяет домен
/// (<c>salon.kind.unknown</c> / <c>salon.isListed.kind</c> / <c>salon.type.unknown</c>).
/// </para>
/// </remarks>
/// <param name="Kind">Вид места приёма; по умолчанию обычный барбершоп.</param>
/// <param name="IsListed">Показывать ли место в каталоге; по умолчанию <c>true</c>.</param>
/// <param name="Type">Торговый формат заведения; по умолчанию барбершоп.</param>
public record CreateSalonRequest(
    string Name,
    string Address,
    string City,
    string Country,
    string TimeZoneId,
    double Latitude,
    double Longitude,
    string? PostalCode,
    string? PhoneNumber,
    string? WebsiteUrl,
    PlaceKind Kind = PlaceKind.Salon,
    bool IsListed = true,
    SalonType Type = SalonType.Barbershop);
