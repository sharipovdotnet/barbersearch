using BarberSearch.Contracts.Salons.GetSalonDirectory;
using BarberSearch.Domain.Salons;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Строка публичного каталога салонов: то, что можно привязать к профилю.
/// </summary>
/// <remarks>
/// <para>
/// Каталог отдаёт ровно поля выбора — идентификатор, название, город, адрес, пояс и вид
/// места. Контактов и статуса модерации в нём нет: после привязки их покажет
/// <see cref="BarberSalonItem"/> из ответа «Мои салоны», а не догадка из каталога.
/// </para>
/// <para>
/// <see cref="IsSelected"/> — не выбор для отправки, а состояние кружка: <c>RadioButton</c>
/// на Android не передаёт своему <c>Content</c> контекст строки, поэтому подписи стоят
/// рядом с кружком, а сам кружок знает о выборе через это свойство.
/// </para>
/// </remarks>
public sealed partial class BarberSalonCatalogItem : ObservableObject
{
    /// <summary>
    /// Создаёт строку из элемента каталога.
    /// </summary>
    /// <param name="salon">Салон из публичного каталога.</param>
    public BarberSalonCatalogItem(SalonDirectoryItemResponse salon)
    {
        ArgumentNullException.ThrowIfNull(salon);

        Id = salon.Id;
        Name = salon.Name;
        City = salon.City;
        Address = salon.Address;
        TimeZoneId = salon.TimeZoneId;
        Kind = salon.Kind;
        Type = salon.Type;
    }

    /// <summary>
    /// Идентификатор салона для <c>POST …/salons</c>.
    /// </summary>
    public Guid Id { get; }

    /// <summary>
    /// Название салона.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Город салона.
    /// </summary>
    public string City { get; }

    /// <summary>
    /// Адрес салона.
    /// </summary>
    public string Address { get; }

    /// <summary>
    /// Город и адрес одной строкой: «Екатеринбург, Ленина, 10».
    /// </summary>
    public string FullAddress
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Address))
            {
                return City;
            }

            return string.IsNullOrWhiteSpace(City)
                ? Address
                : string.Concat(City, ", ", Address);
        }
    }

    /// <summary>
    /// Часовой пояс салона (IANA).
    /// </summary>
    public string TimeZoneId { get; }

    /// <summary>
    /// Вид места приёма.
    /// </summary>
    public PlaceKind Kind { get; }

    /// <summary>
    /// Подпись вида места — та же, что у привязанного салона.
    /// </summary>
    public string KindText => BarberSalonItem.PlaceKindText(Kind);

    /// <summary>
    /// Торговый формат заведения из каталога.
    /// </summary>
    public SalonType Type { get; }

    /// <summary>
    /// Подпись формата: «Барбершоп», «Парикмахерская», «Студия колористики», «Салон красоты».
    /// </summary>
    /// <remarks>
    /// Словарь подписей один — <see cref="BarberSalonTypeOption.LabelFor(SalonType)"/>,
    /// поэтому формулировки формы и каталога не разъезжаются. Неизвестное значение
    /// подписывается «Барбершоп»: это серверный дефолт исторических строк.
    /// </remarks>
    public string TypeText => BarberSalonTypeOption.LabelFor(Type);

    /// <summary>
    /// Строка выбрана радиокнопкой: <c>true</c> только у одного результата за раз.
    /// </summary>
    [ObservableProperty]
    private bool _isSelected;
}
