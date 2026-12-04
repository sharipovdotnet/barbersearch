using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfileSalons;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Строка списка «Мои салоны»: место, статус модерации и мобильные подсказки.
/// </summary>
/// <remarks>
/// <para>
/// Салон — не витрина, а рабочий список: на проверке и отклонённый тоже видны, иначе мастер
/// не понял бы, почему его нет в поиске. Поэтому строка показывает и статус, и причину
/// отказа, а «Не в каталоге» стоит отдельным признаком: одобренный салон может быть скрыт
/// из каталога, и это другое состояние, а не другой статус.
/// </para>
/// <para>
/// Для телефона строка несёт данные, из которых страница делает действия: телефон — для
/// <c>tel:</c>, координаты и адрес — для карты. Правка данных, часы работы и состав салона
/// открываются отдельными страницами по <see cref="SalonId"/> и требуют владения
/// (<see cref="CanEdit"/>): список работы показывает и чужой салон, привязанный к профилю.
/// Кнопка часов дополнительно требует поля в ответе (<see cref="CanEditHours"/>): старый
/// бэкенд его не присылает, и действия, которого сервер не знает, быть не должно. Сам Core
/// MAUI не знает и никаких ссылок не собирает: он отдаёт значения, а решение «звонить или
/// открыть карту» остаётся у страницы.
/// </para>
/// </remarks>
public sealed class BarberSalonItem
{
    /// <summary>
    /// Создаёт строку из привязанного салона.
    /// </summary>
    /// <param name="salon">Салон из ответа «Мои салоны».</param>
    /// <param name="canEdit">
    /// Владелец салона — текущий пользователь: карточка показывает правку данных и состав.
    /// </param>
    public BarberSalonItem(BarberSalonSummaryResponse salon, bool canEdit = false)
    {
        ArgumentNullException.ThrowIfNull(salon);

        CanEdit = canEdit;
        OwnerUserId = salon.OwnerUserId;
        SalonId = salon.SalonId;
        Name = salon.Name;
        City = salon.City;
        Address = salon.Address;
        Country = salon.Country;
        PostalCode = salon.PostalCode;
        TimeZoneId = salon.TimeZoneId;
        Latitude = salon.Latitude;
        Longitude = salon.Longitude;
        PhoneNumber = salon.PhoneNumber;
        WebsiteUrl = salon.WebsiteUrl;
        IsPrimary = salon.IsPrimary;
        ModerationStatus = salon.ModerationStatus;
        IsListed = salon.IsListed;
        Kind = salon.Kind;
        RejectionReason = salon.RejectionReason;
        WorkingHours = salon.WorkingHours;
    }

    /// <summary>
    /// Идентификатор салона.
    /// </summary>
    public Guid SalonId { get; }

    /// <summary>
    /// Владелец салона; <c>null</c> у места, созданного администратором.
    /// </summary>
    /// <remarks>
    /// Владение — это <c>Salon.OwnerUserId</c>, а не привязка мастера: в одном салоне
    /// работают несколько мастеров, и данные места правит только его владелец. Салон,
    /// созданный администратором, владельца не имеет вовсе, поэтому правку не показывает
    /// никому, кроме админки, — как и в вебе.
    /// </remarks>
    public Guid? OwnerUserId { get; }

    /// <summary>
    /// Текущий пользователь владеет салоном: карточка показывает «Изменить данные» и
    /// «Мастера салона».
    /// </summary>
    /// <remarks>
    /// Признак выставляет раздел, когда уже знает идентификатор текущего аккаунта:
    /// ответ «Мои салоны» отдаёт владельца салона, но не говорит, кто смотрит список.
    /// Пока владелец неизвестен, кнопок нет — лучше не показать действие, чем показать
    /// его чужому мастеру и получить <c>403</c>.
    /// </remarks>
    public bool CanEdit { get; }

    /// <summary>
    /// Часы работы салона из ответа «Мои салоны»; <c>null</c>, если бэкенд поля не прислал.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Часы приходят вместе с карточкой, поэтому кнопку можно показать без отдельного чтения:
    /// поле — признак того, что сервер знает действие. Саму неделю страница всё равно читает
    /// своим <c>GET</c>, как и секция часов на правке данных: строка списка может быть
    /// устаревшей, а форма — нет. Время — локальное время салона, а не устройства.
    /// </para>
    /// <para>
    /// <c>null</c> и пустой список — не одно и то же. <c>null</c> значит «старый бэкенд поля не
    /// знает»: как и в вебе (<c>salon.workingHours !== null</c>), действия тогда нет, потому что
    /// <c>PUT</c> на таком сервере мог бы не существовать вовсе. Пустой список — законное «часы
    /// не заданы»: кнопка есть, а форма показывает шаблон будней.
    /// </para>
    /// </remarks>
    public IReadOnlyList<BarberScheduleDayResponse>? WorkingHours { get; }

    /// <summary>
    /// Ответ «Мои салоны» вообще содержит поле часов: <c>null</c> — старый бэкенд.
    /// </summary>
    /// <remarks>
    /// Отдельный признак, а не проверка на пустоту: пустая неделя — это «не задано», и
    /// действие должно остаться. Поле проверяется именно на <c>null</c>.
    /// </remarks>
    public bool HasWorkingHoursField => WorkingHours is not null;

    /// <summary>
    /// Владельцу есть что открыть: карточка показывает «Часы работы».
    /// </summary>
    /// <remarks>
    /// Складывает два условия, как карточка веба: владение салоном (<see cref="CanEdit"/>) и
    /// наличие поля в ответе (<see cref="HasWorkingHoursField"/>). Привязанному мастеру и
    /// старому бэкенду кнопки нет, а лишний <c>403</c> или <c>404</c> не показывается.
    /// </remarks>
    public bool CanEditHours => CanEdit && HasWorkingHoursField;

    /// <summary>
    /// Название салона.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Город салона.
    /// </summary>
    public string City { get; }

    /// <summary>
    /// Адрес салона из ответа.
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
    /// Адрес заполнен: страница может показать «На карте» и скопировать строку.
    /// </summary>
    public bool HasAddress => !string.IsNullOrWhiteSpace(FullAddress);

    /// <summary>
    /// Страна салона.
    /// </summary>
    public string Country { get; }

    /// <summary>
    /// Почтовый индекс; <c>null</c>, если его нет.
    /// </summary>
    public string? PostalCode { get; }

    /// <summary>
    /// Часовой пояс салона (IANA): по нему строится расписание пары.
    /// </summary>
    public string TimeZoneId { get; }

    /// <summary>
    /// Пояс салона строкой для карточки: «Часовой пояс: Asia/Yekaterinburg».
    /// </summary>
    public string TimeZoneText => Loc.T("Часовой пояс: {0}", TimeZoneId);

    /// <summary>
    /// Широта салона: из неё страница собирает точку на карте.
    /// </summary>
    public double Latitude { get; }

    /// <summary>
    /// Долгота салона: из неё страница собирает точку на карте.
    /// </summary>
    public double Longitude { get; }

    /// <summary>
    /// Координаты заполнены: <c>0, 0</c> считается отсутствием точки.
    /// </summary>
    public bool HasCoordinates => Latitude != 0 || Longitude != 0;

    /// <summary>
    /// Телефон салона; <c>null</c>, если его нет.
    /// </summary>
    public string? PhoneNumber { get; }

    /// <summary>
    /// Телефон есть: страница может показать «Позвонить» и собрать <c>tel:</c>.
    /// </summary>
    public bool HasPhoneNumber => !string.IsNullOrWhiteSpace(PhoneNumber);

    /// <summary>
    /// Сайт салона; <c>null</c>, если его нет.
    /// </summary>
    public string? WebsiteUrl { get; }

    /// <summary>
    /// Сайт есть: страница может открыть его в браузере.
    /// </summary>
    public bool HasWebsiteUrl => !string.IsNullOrWhiteSpace(WebsiteUrl);

    /// <summary>
    /// Салон основной: записи и расписание по умолчанию открываются на нём.
    /// </summary>
    public bool IsPrimary { get; }

    /// <summary>
    /// Подпись «Основной»; пустая строка, если салон не основной.
    /// </summary>
    public string PrimaryBadgeText => IsPrimary ? Loc.T("Основной") : string.Empty;

    /// <summary>
    /// Состояние проверки салона администратором.
    /// </summary>
    public SalonModerationStatus ModerationStatus { get; }

    /// <summary>
    /// Салон показан в каталоге: видимость в поиске — отдельный признак модерации.
    /// </summary>
    public bool IsListed { get; }

    /// <summary>
    /// Салон скрыт из каталога: «Не в каталоге» вместо статуса проверки.
    /// </summary>
    public bool IsNotListed => !IsListed;

    /// <summary>
    /// Состояние салона словом: «Одобрен», «На проверке», «Отклонён» или «Не в каталоге».
    /// </summary>
    public string StatusText => IsListed
        ? BarberSalonText.ModerationText(ModerationStatus)
        : BarberSalonText.NotListed;

    /// <summary>
    /// Короткий ключ состояния для класса строки в разметке.
    /// </summary>
    public string StatusKind => !IsListed
        ? "notlisted"
        : ModerationStatus switch
        {
            SalonModerationStatus.Active => "approved",
            SalonModerationStatus.Rejected => "rejected",
            _ => "pending",
        };

    /// <summary>
    /// Салон одобрен, но ещё не в поиске: подсказка объясняет, что делать.
    /// </summary>
    public string PendingHint => IsListed && ModerationStatus == SalonModerationStatus.Pending
        ? BarberSalonText.PendingHint
        : string.Empty;

    /// <summary>
    /// Салон отклонён: карточка показывает причину.
    /// </summary>
    public bool IsRejected => ModerationStatus == SalonModerationStatus.Rejected;

    /// <summary>
    /// Причина отказа администратора; <c>null</c>, если салон не отклонён.
    /// </summary>
    public string? RejectionReason { get; }

    /// <summary>
    /// Подписанная причина отказа либо «Причина отказа: не указана».
    /// </summary>
    public string RejectionReasonText
    {
        get
        {
            if (!IsRejected)
            {
                return string.Empty;
            }

            return string.IsNullOrWhiteSpace(RejectionReason)
                ? Loc.T("Причина отказа: не указана")
                : BarberSalonText.Rejection(RejectionReason);
        }
    }

    /// <summary>
    /// Вид места приёма из ответа.
    /// </summary>
    public PlaceKind Kind { get; }

    /// <summary>
    /// Подпись вида места: «Салон», «Студия», «Кабинет», «На дому», «Выезд».
    /// </summary>
    public string KindText => PlaceKindText(Kind);

    /// <summary>
    /// Русская подпись вида места — общая для списка и каталога.
    /// </summary>
    /// <remarks>
    /// Единственный источник подписи — <see cref="BarberText.PlaceKindText"/>: списки
    /// «Мои салоны» и каталог не должны разъезжаться в формулировках. Тип заведения
    /// (<c>SalonType</c>) здесь не показывается: «Мои салоны» его не отдают.
    /// </remarks>
    /// <param name="kind">Вид места из ответа.</param>
    /// <returns>Подпись для карточки.</returns>
    public static string PlaceKindText(PlaceKind kind) => BarberText.PlaceKindText(kind);
}
