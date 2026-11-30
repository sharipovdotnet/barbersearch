using BarberSearch.Domain.Salons;

namespace BarberSearch.Contracts.Salons.GetSalonDirectory;

/// <summary>
/// Строка публичного каталога салонов для выбора в кабинете барбера.
/// </summary>
/// <remarks>
/// Полей ровно столько, сколько нужно списку выбора: идентификатор, название, город,
/// адрес, часовой пояс, вид места и торговый формат. Контакты, координаты и статус остаются
/// в админском <c>AdminSalonResponse</c>: каталог — не форма редактирования. Каталог отдаёт
/// только перечисленные места (<c>is_listed = true</c>); скрытое место видно лишь с карточки
/// барбера.
/// <para>
/// Вид места и торговый формат — разные поля: первое описывает устройство приёма (салон
/// со штатом, кабинет, дом, выезд), второе — само заведение (барбершоп, парикмахерская,
/// студия колористики, салон красоты). Каталог показывает оба, иначе барбер не увидит,
/// куда именно он примыкает.
/// </para>
/// </remarks>
/// <param name="Id">Идентификатор салона.</param>
/// <param name="Name">Название.</param>
/// <param name="City">Город.</param>
/// <param name="Address">Адрес.</param>
/// <param name="TimeZoneId">Часовой пояс салона (<c>IANA</c>).</param>
/// <param name="Kind">Вид места приёма: барберу видно, куда он примыкает.</param>
/// <param name="Type">
/// Торговый формат заведения: барбершоп, парикмахерская, студия колористики или салон
/// красоты; не то же самое, что <paramref name="Kind"/> (вид места приёма).
/// </param>
public record SalonDirectoryItemResponse(
    Guid Id,
    string Name,
    string City,
    string Address,
    string TimeZoneId,
    PlaceKind Kind,
    SalonType Type);
