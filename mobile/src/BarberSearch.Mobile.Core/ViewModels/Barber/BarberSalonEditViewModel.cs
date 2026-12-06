using System.ComponentModel;
using BarberSearch.Contracts.Addresses.SuggestAddresses;
using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Contracts.Salons.UpdateSalonContactInfo;
using BarberSearch.Contracts.Salons.UpdateSalonLocation;
using BarberSearch.Domain;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Salons;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DomainPhoneNumber = BarberSearch.Domain.Common.ValueObjects.PhoneNumber;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Форма «Изменить данные» карточки салона в кабинете мастера: адрес, контакты и часы работы.
/// </summary>
/// <remarks>
/// <para>
/// Повторяет правку владельца в вебе (<c>frontend/src/components/salon/salon-form.tsx</c>):
/// те же поля, те же два независимых <c>PUT</c> и та же осторожность при частичном сбое.
/// Название, тип места, видимость в каталоге и владелец здесь не меняются — в домене это
/// отдельные сценарии, и веб тоже показывает их только для чтения.
/// </para>
/// <para>
/// Запросов три, потому что и на сервере их три: <c>PUT api/salons/{id}/location</c>
/// (адрес, город, страна, часовой пояс и координаты), <c>PUT api/salons/{id}/contact-info</c>
/// (телефон и сайт) и <c>PUT|DELETE api/salons/{id}/working-hours</c> (рамка графика). Порядок
/// тот же, что в вебе: сначала адрес, затем контакты, затем часы. Если не прошёл адрес,
/// дальше ничего не отправляется вовсе — иначе телефон и сайт сохранились бы при старом
/// адресе, и человек не понял бы, какая половина формы применилась.
/// </para>
/// <para>
/// Часы — единственная часть, которую видит только владелец (<see cref="IsHoursVisible"/>):
/// рамку задаёт он, привязанному мастеру сервер ответил бы <c>403</c>. Секция
/// <see cref="Hours"/> сама решает, писать ли её: пустой ответ «часов нет» показывает шаблон,
/// но не записывает его без правки дня, а сразу после «Сбросить часы» запись пропускается,
/// чтобы сохранение контактов не вернуло снятую рамку.
/// </para>
/// <para>
/// Если адрес сохранён, а контакты нет, страница остаётся открытой и <see cref="Saved"/>
/// не поднимается: первый запрос уже применён, и объявление «Данные салона сохранены.»
/// было бы неправдой — тот же приём у веба в <c>onContactsFailed</c>. Так же и с часами:
/// их отказ остаётся причиной в секции, а адрес и контакты к этому моменту уже применены.
/// Список раздела перечитается сам, когда страница закроется.
/// </para>
/// <para>
/// Координаты не редактируются и не показываются: интерактивной карты на телефоне нет, а
/// отправка <c>0, 0</c> вместо настоящей точки сломала бы поиск «на карте» и сортировку по
/// расстоянию. Поэтому широта и долгота запоминаются из <see cref="BarberSalonItem"/> и
/// уходят в запрос без изменений — правка адреса не должна обнулять точку, которую владелец
/// когда-то поставил. Подсказка адреса тоже не трогает сохранённую точку: даже если
/// провайдер вернул свои координаты, они остаются за пределами формы.
/// </para>
/// <para>
/// Город и адрес подсказываются так же, как при создании салона: строки под полем, пауза
/// 250 мс и тихий отказ. Отличия правки в двух местах: поле адреса остаётся доступным и без
/// города — подсказки тогда просто не запрашиваются, а под полем стоит «Сначала выберите
/// город.», — и выбранная подсказка адреса заполняет почтовый индекс, который на правке
/// показан и правится руками.
/// </para>
/// <para>
/// Клиентские проверки — те же, что у создания салона и у веба
/// (<c>validateSalonForm</c> в <c>frontend/src/lib/salon-form.ts</c>): непустые город и адрес,
/// длины города, адреса, страны и часового пояса в пределах колонок домена, телефон не
/// длиннее 32 символов и, если в нём есть цифры национальной части, российский мобильный, и
/// необязательный сайт с доменной зоной (схема <c>http(s)</c> необязательна и дописывается
/// перед отправкой). Ошибки полей показываются под полями, а не общей строкой: так человек
/// видит, какое поле исправить. Это не заменяет серверную проверку, а не отправляет два
/// запроса заведомо зря; допустимость часового пояса по-прежнему проверяет домен.
/// </para>
/// </remarks>
public sealed partial class BarberSalonEditViewModel : ObservableObject
{
    /// <summary>
    /// Предел длины телефона: то же значение объявлено сервером для салона.
    /// </summary>
    private const int MaxPhoneLength = BarberSalonCreateViewModel.MaxPhoneLength;

    /// <summary>
    /// Предел длины названия: колонка <c>Salon.Name</c> домена.
    /// </summary>
    /// <remarks>
    /// Название на правке только для чтения, но предел объявлен здесь так же, как у
    /// создания: страница и тесты читают одно имя, а не собственное число.
    /// </remarks>
    public int MaxNameLength { get; } = Constants.MAX_SALON_NAME_LENGTH;

    /// <summary>
    /// Предел длины адреса: колонка <c>Salon.Address</c> домена.
    /// </summary>
    public int MaxAddressLength { get; } = Constants.MAX_SALON_ADDRESS_LENGTH;

    /// <summary>
    /// Предел длины города: колонка <c>Salon.City</c> домена.
    /// </summary>
    public int MaxCityLength { get; } = Constants.MAX_SALON_CITY_LENGTH;

    /// <summary>
    /// Предел длины страны: колонка <c>Salon.Country</c> домена.
    /// </summary>
    public int MaxCountryLength { get; } = Constants.MAX_SALON_COUNTRY_LENGTH;

    /// <summary>
    /// Предел длины идентификатора часового пояса: колонка <c>Salon.TimeZoneId</c> домена.
    /// </summary>
    public int MaxTimeZoneLength { get; } = Constants.MAX_TIME_ZONE_ID_LENGTH;

    /// <summary>
    /// Предел длины почтового индекса: колонка <c>Salon.PostalCode</c> домена.
    /// </summary>
    public int MaxPostalCodeLength { get; } = Constants.MAX_SALON_POSTAL_CODE_LENGTH;

    /// <summary>
    /// Предел длины адреса сайта: домен не принимает длиннее.
    /// </summary>
    /// <remarks>
    /// Сайт на правке редактируется тем же полем, что на создании, поэтому предел берётся
    /// из того же <see cref="WebsiteAddress.MaxLength"/>, а не из числа страницы.
    /// </remarks>
    public int MaxWebsiteLength { get; } = WebsiteAddress.MaxLength;

    private readonly ISalonsApi _salonsApi;

    private Guid _salonId;
    private string _salonName = string.Empty;
    private PlaceKind _kind;
    private bool _isListed;
    private double _latitude;
    private double _longitude;
    private IReadOnlyList<string> _timeZones;

    /// <summary>
    /// Провайдерский токен выбранного города: уточняет подсказки адреса и никогда не
    /// попадает в тело правки салона.
    /// </summary>
    private string? _cityProviderId;

    /// <summary>
    /// Что именно заполнила выбранная подсказка адреса: ручная правка адреса снимает только
    /// тот индекс, который всё ещё равен снимку, а смена города — адрес и индекс.
    /// </summary>
    private AddressSuggestionSnapshot? _addressSnapshot;

    /// <summary>
    /// Идёт <see cref="Initialize"/>: предзаполнение карточкой не должно запрашивать
    /// подсказки и открывать списки, которые на правке открываются только вводом.
    /// </summary>
    private bool _isInitializing;

    /// <summary>
    /// Ошибки контактов: показываются под полями телефона и сайта, как на создании салона.
    /// </summary>
    private string? _phoneNumberError;
    private string? _websiteError;

    /// <summary>
    /// Ошибка длины города: показывается под полем города.
    /// </summary>
    private string? _cityError;

    /// <summary>
    /// Ошибка длины адреса: показывается под полем адреса.
    /// </summary>
    private string? _addressError;

    /// <summary>
    /// Ошибка длины страны: показывается под полем страны.
    /// </summary>
    private string? _countryError;

    /// <summary>
    /// Ошибка длины часового пояса: показывается под пикером.
    /// </summary>
    private string? _timeZoneError;

    /// <summary>
    /// Ошибка длины почтового индекса: показывается под полем индекса.
    /// </summary>
    private string? _postalCodeError;

    /// <summary>
    /// Создаёт форму правки салона.
    /// </summary>
    /// <remarks>
    /// Экран берёт свежий экземпляр на каждый визит, а <see cref="Initialize"/> вызывается
    /// с выбранной карточкой: без неё адрес и контакты пришлось бы вводить заново.
    /// </remarks>
    /// <param name="salonsApi">Запись адреса, контактов и часов работы салона.</param>
    /// <param name="citySuggestions">Подсказки города (общий класс с фильтром «Поиск»).</param>
    /// <param name="addressSuggestions">Подсказки адреса внутри выбранного города.</param>
    public BarberSalonEditViewModel(
        ISalonsApi salonsApi,
        CitySuggestions citySuggestions,
        AddressSuggestions addressSuggestions)
    {
        ArgumentNullException.ThrowIfNull(salonsApi);
        ArgumentNullException.ThrowIfNull(citySuggestions);
        ArgumentNullException.ThrowIfNull(addressSuggestions);

        _salonsApi = salonsApi;
        CitySuggestions = citySuggestions;
        AddressSuggestions = addressSuggestions;

        // Секция часов живёт столько же, сколько форма: строки, ошибки и объявление о
        // мастерах за рамкой принадлежат одному визиту на страницу.
        Hours = new SalonHoursViewModel(salonsApi);
        Hours.PropertyChanged += OnHoursPropertyChanged;

        // Список нужен уже в конструкторе: привязка Picker читает его до Initialize,
        // а пояс устройства — единственное значение, которое известно без салона.
        _timeZones = SalonTimeZones.Build(TimeZoneInfo.Local.Id);
        _selectedTimeZone = _timeZones[0];
    }

    /// <summary>
    /// Идентификатор редактируемого салона.
    /// </summary>
    /// <remarks>
    /// Один экземпляр формы живёт один визит: <see cref="Initialize"/> задаёт салон перед
    /// показом страницы, и запросы уходят именно на него.
    /// </remarks>
    public Guid SalonId => _salonId;

    /// <summary>
    /// Название салона: поле только для чтения, менять его нельзя.
    /// </summary>
    /// <remarks>
    /// В домене нет переименования салона — то же ограничение у веба, где поле названия
    /// при правке только для чтения. Поэтому название показывается, но не редактируется.
    /// </remarks>
    public string SalonName => _salonName;

    /// <summary>
    /// Поле «Тип места» только для чтения: вид, видимость в каталоге и напоминание, что тип
    /// задаётся при создании.
    /// </summary>
    /// <remarks>
    /// Строку собирает <see cref="BarberSalonText.PlaceKindLine"/>: вид места и видимость —
    /// два разных признака карточки, и скрытый салон читается как «не в каталоге». Веб на
    /// правке показывает то же поле только для чтения.
    /// </remarks>
    public string PlaceKindLine => BarberSalonText.PlaceKindLine(_kind, _isListed);

    /// <summary>
    /// Секция «Часы работы»: семь дней, проверка «конец позже начала» и запись рамки.
    /// </summary>
    /// <remarks>
    /// Отдельный класс, а не поля формы: у секции своё чтение, своя ошибка и своё объявление,
    /// а страница привязывается к ней как к части той же формы — второй
    /// <c>BindingContext</c> здесь не заводится.
    /// </remarks>
    public SalonHoursViewModel Hours { get; }

    /// <summary>
    /// Секция часов видна только владельцу салона.
    /// </summary>
    /// <remarks>
    /// Правка салона и так открывается владельцу, и сервер отвечает <c>403</c> остальным.
    /// Флаг всё равно проверяется: карточка могла достаться другому аккаунту, и секция не
    /// должна предлагать действие, которое закончится отказом.
    /// </remarks>
    [ObservableProperty]
    private bool _isHoursVisible;

    /// <summary>
    /// Описание секции часов — слова диалога веба, с поясом салона ровно один раз.
    /// </summary>
    /// <remarks>
    /// Пояс берётся из выбранного значения формы, а не из карточки: владелец может сменить его
    /// в блоке адреса, и описание часов не должно показывать прежнюю зону. В строках дней
    /// пояса нет: он один на салон.
    /// </remarks>
    public string HoursDescription => Loc.T(
        "Салон «{0}»: задайте часы, в которые работают мастера. Время — в поясе салона {1}.",
        SalonName,
        SelectedTimeZone);

    /// <summary>
    /// Город.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddressHint))]
    private string _city = string.Empty;

    /// <summary>
    /// Подсказка под полем адреса, пока город пуст: без города подсказки не запрашиваются.
    /// </summary>
    /// <remarks>
    /// Поле адреса при этом остаётся доступным, как в вебе: выключить ввод ради подсказок
    /// значило бы запретить набрать адрес руками. Текст — тот же ключ, что у создания салона.
    /// </remarks>
    public string AddressHint => string.IsNullOrWhiteSpace(City)
        ? Loc.T("Сначала выберите город.")
        : string.Empty;

    /// <summary>
    /// Ошибка длины города под полем; <c>null</c>, когда ошибки нет.
    /// </summary>
    /// <remarks>
    /// Город приходит подсказкой или карточкой и может оказаться длиннее колонки домена:
    /// <c>MaxLength</c> поля ограничивает только ручной ввод. Строка не обрезается —
    /// подсказка не должна молча менять город.
    /// </remarks>
    public string? CityError => _cityError;

    /// <summary>
    /// Адрес: улица и дом без города.
    /// </summary>
    [ObservableProperty]
    private string _address = string.Empty;

    /// <summary>
    /// Ошибка длины адреса под полем; <c>null</c>, когда ошибки нет.
    /// </summary>
    /// <remarks>
    /// Адрес приносят подсказки и карточка, а <c>MaxLength</c> поля ограничивает только
    /// ручной ввод. Строка не обрезается: сервер отклонил бы её уже после запроса.
    /// </remarks>
    public string? AddressError => _addressError;

    /// <summary>
    /// Страна.
    /// </summary>
    [ObservableProperty]
    private string _country = string.Empty;

    /// <summary>
    /// Ошибка длины страны под полем; <c>null</c>, когда ошибки нет.
    /// </summary>
    /// <remarks>
    /// Страну подставляет подсказка города, и её длина проверяется перед отправкой так же,
    /// как у города и адреса: предела поля ввода для этого недостаточно.
    /// </remarks>
    public string? CountryError => _countryError;

    /// <summary>
    /// Телефон салона; пусто — поля нет.
    /// </summary>
    [ObservableProperty]
    private string _phoneNumber = string.Empty;

    /// <summary>
    /// Ошибка телефона под полем; <c>null</c>, когда ошибки нет.
    /// </summary>
    /// <remarks>
    /// Тексты те же, что у создания салона и веба: длина номера и российский мобильный —
    /// клиентская проверка, а серверный код <c>salon.phoneNumber</c> приходит уже после
    /// запроса. Пустое поле ошибкой не считается: телефон необязателен.
    /// </remarks>
    public string? PhoneNumberError => _phoneNumberError;

    /// <summary>
    /// Адрес сайта салона; пусто — поля нет.
    /// </summary>
    [ObservableProperty]
    private string _websiteUrl = string.Empty;

    /// <summary>
    /// Ошибка сайта под полем; <c>null</c>, когда ошибки нет.
    /// </summary>
    /// <remarks>
    /// Клиентская проверка говорит о доменной зоне, серверная (<c>salon.websiteUrl</c>) —
    /// о формате целиком: тексты повторяют веб (<c>SALON_FIELD_MESSAGES</c>).
    /// </remarks>
    public string? WebsiteError => _websiteError;

    /// <summary>
    /// Почтовый индекс; <c>null</c>, если его у салона нет.
    /// </summary>
    /// <remarks>
    /// Поле есть в контракте правки и правится на странице, как в вебе: индекс — часть
    /// адреса, и правка улицы не должна его стирать. У создания владельцем его прячут,
    /// потому что его приносят адресные подсказки; здесь он уже сохранён и виден, а
    /// выбранная подсказка адреса подставляет его сама.
    /// </remarks>
    [ObservableProperty]
    private string? _postalCode;

    /// <summary>
    /// Ошибка почтового индекса под полем; <c>null</c>, когда ошибки нет.
    /// </summary>
    /// <remarks>
    /// Индекс необязателен, поэтому пустое поле ошибкой не считается. Проверяется только
    /// длина: формат индекса — дело страны, и домен его не навязывает.
    /// </remarks>
    public string? PostalCodeError => _postalCodeError;

    /// <summary>
    /// Часовые пояса для пикера: пояс устройства первым.
    /// </summary>
    /// <remarks>
    /// Список курированный (<see cref="SalonTimeZones"/>), а не полный: нативный
    /// <c>Picker</c> не умеет искать по строке. Если пояс салона в него не попал, он
    /// вставляется вторым элементом, иначе <c>Picker</c> показал бы пустое значение у
    /// салона, созданного в другой зоне.
    /// </remarks>
    public IReadOnlyList<string> TimeZones => _timeZones;

    /// <summary>
    /// Часовой пояс салона (IANA).
    /// </summary>
    [ObservableProperty]
    private string _selectedTimeZone = string.Empty;

    /// <summary>
    /// Ошибка длины часового пояса под пикером; <c>null</c>, когда ошибки нет.
    /// </summary>
    /// <remarks>
    /// Пояс приходит из карточки салона и может быть длиннее колонки домена: пикер
    /// ограничивает только выбор из списка, поэтому длину проверяет сохранение.
    /// </remarks>
    public string? TimeZoneError => _timeZoneError;

    /// <summary>
    /// Идёт сохранение: кнопка не нажимается дважды.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveButtonText))]
    [NotifyPropertyChangedFor(nameof(IsSaveEnabled))]
    private bool _isSaving;

    /// <summary>
    /// Подпись кнопки сохранения: «Сохранить» или «Сохраняем…».
    /// </summary>
    public string SaveButtonText => IsSaving
        ? Loc.T("Сохраняем…")
        : Loc.T("Сохранить");

    /// <summary>
    /// Причина неудачи сохранения; <c>null</c>, когда ошибки нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    /// <summary>
    /// Есть что показать под формой.
    /// </summary>
    public bool HasError => ErrorMessage is not null;

    /// <summary>
    /// Кнопка сохранения доступна: форма не отправляется, часы не противоречат сами себе и не
    /// снимаются прямо сейчас.
    /// </summary>
    /// <remarks>
    /// Невалидный день блокирует всю страницу: адрес, контакты и часы уходят одной формой, и
    /// сохранять её половину, пока вторая заведомо отклонена, нельзя. Чтение часов кнопку не
    /// держит: форму адреса можно сохранить, не дожидаясь рамки, — секция в этот момент ещё не
    /// показывает строки и запись часов пропускает.
    /// </remarks>
    public bool IsSaveEnabled => !IsSaving && Hours.IsValid && !Hours.IsBusy;

    /// <summary>
    /// Подсказки города (тот же класс, что у фильтра «Поиск»).
    /// </summary>
    public CitySuggestions CitySuggestions { get; }

    /// <summary>
    /// Подсказки адреса внутри выбранного города.
    /// </summary>
    public AddressSuggestions AddressSuggestions { get; }

    /// <summary>
    /// Завершение последнего запроса подсказок города — тестам, чтобы не ждать паузу.
    /// </summary>
    internal Task CityQueryCompletion { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Завершение последнего запроса подсказок адреса — тестам, чтобы не ждать паузу.
    /// </summary>
    internal Task AddressQueryCompletion { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Завершение чтения часов работы — тестам, чтобы не ждать сеть.
    /// </summary>
    internal Task HoursLoadCompletion { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Правка сохранена: страница объявляет сообщение в разделе и закрывается.
    /// </summary>
    /// <remarks>
    /// Аргумент — «Данные салона сохранены.» или объявление часов: «Часы работы сохранены.»
    /// либо список мастеров, вышедших за новую рамку. Событие не поднимается, если сохранилась
    /// только часть формы: тогда страница остаётся открытой с причиной отказа контактов или
    /// часов.
    /// </remarks>
    public event EventHandler<string>? Saved;

    /// <summary>
    /// Заполняет форму выбранным салоном.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Координаты запоминаются здесь и дальше не меняются: на телефоне их негде править, а
    /// без них запрос адреса обнулил бы точку салона на карте. Пояс салона вставляется в
    /// список вторым, после пояса устройства, — так <c>Picker</c> показывает текущее
    /// значение, даже если зоны нет в курированном списке.
    /// </para>
    /// <para>
    /// Подсказки при предзаполнении не запрашиваются и не открываются: список над пустым
    /// полем сразу после входа читался бы как готовый ответ. Оба списка закрываются, а
    /// провайдер и снимок подсказки сбрасываются: город и адрес пришли из карточки, а не из
    /// подсказки, и ручная правка не должна снимать чужие значения.
    /// </para>
    /// <para>
    /// Часы работы карточка не несёт, поэтому секция читает их отдельным <c>GET</c> сразу
    /// после предзаполнения и только для владельца. Чтение идёт в фоне: страница показывает
    /// адрес, не дожидаясь сети, а секция сама сменяет индикатор чтения на форму.
    /// </para>
    /// </remarks>
    /// <param name="salon">Карточка салона из раздела «Мои салоны».</param>
    public void Initialize(BarberSalonItem salon)
    {
        ArgumentNullException.ThrowIfNull(salon);

        _isInitializing = true;

        try
        {
            // Списки и подсказки живут дольше одного открытия формы: сброс идёт первым,
            // чтобы предзаполнение не унаследовало выбор прошлого салона.
            CitySuggestions.Close();
            AddressSuggestions.Close();
            _cityProviderId = null;
            _addressSnapshot = null;

            _salonId = salon.SalonId;
            _salonName = salon.Name;
            _kind = salon.Kind;
            _isListed = salon.IsListed;
            _latitude = salon.Latitude;
            _longitude = salon.Longitude;

            City = salon.City;
            Address = salon.Address;
            Country = salon.Country;
            PhoneNumber = salon.PhoneNumber ?? string.Empty;
            WebsiteUrl = salon.WebsiteUrl ?? string.Empty;
            PostalCode = salon.PostalCode;

            var salonTimeZone = string.IsNullOrWhiteSpace(salon.TimeZoneId)
                ? string.Empty
                : salon.TimeZoneId.Trim();

            var zones = SalonTimeZones.Build(TimeZoneInfo.Local.Id);

            if (salonTimeZone.Length > 0
                && !zones.Contains(salonTimeZone, StringComparer.Ordinal))
            {
                zones = InsertAfterDeviceZone(zones, salonTimeZone);
            }

            _timeZones = zones;
            SelectedTimeZone = salonTimeZone.Length == 0 ? zones[0] : salonTimeZone;

            IsSaving = false;
            ClearContactErrors();
            ClearLocationLengthErrors();
            SetError(ref _postalCodeError, nameof(PostalCodeError));
            ErrorMessage = null;
        }
        finally
        {
            _isInitializing = false;
        }

        // Свойства без сеттера меняются здесь, а страница может быть уже привязана:
        // без уведомлений название, тип места и список зон остались бы от прежнего салона.
        OnPropertyChanged(nameof(SalonId));
        OnPropertyChanged(nameof(SalonName));
        OnPropertyChanged(nameof(PlaceKindLine));
        OnPropertyChanged(nameof(TimeZones));
        OnPropertyChanged(nameof(HoursDescription));

        // Часы читает только владелец: привязанному мастеру рамка недоступна, и запрос
        // закончился бы <c>403</c>. Пустой ответ — законное «не заданы», а не отказ.
        IsHoursVisible = salon.CanEdit;
        HoursLoadCompletion = IsHoursVisible
            ? LoadHoursAsync(salon.SalonId)
            : Task.CompletedTask;
    }

    /// <summary>
    /// Читает часы салона после предзаполнения формы.
    /// </summary>
    /// <remarks>
    /// Отказ не выходит наружу: причина остаётся в секции, а адрес и контакты открываются
    /// как обычно. Завершение хранится в <see cref="HoursLoadCompletion"/> — тестам не нужно
    /// ждать сеть, чтобы увидеть предзаполненные строки.
    /// </remarks>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <returns>Завершение чтения.</returns>
    private Task LoadHoursAsync(Guid salonId) => Hours.LoadAsync(salonId);

    /// <summary>
    /// Выбирает город из подсказки: подставляет город и страну и запоминает провайдера.
    /// </summary>
    /// <remarks>
    /// Подсказанный адрес снимается по снимку: если он всё ещё совпадает с прежней
    /// подсказкой, он относился к другому городу. Страна из пустой подсказки введённую
    /// руками не затирает — то же правило у веба. Провайдерский токен ставится после
    /// подстановки города: сеттер города сбрасывает его как ручную правку.
    /// </remarks>
    /// <param name="suggestion">Выбранная подсказка города.</param>
    [RelayCommand]
    private void UseCitySuggestion(CitySuggestionResponse suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);

        // Выбор запоминается до подстановки: повторный запрос для того же города не нужен
        // и снова открыл бы список сразу после выбора.
        CitySuggestions.Select(suggestion);

        ClearSuggestedAddressFields();

        City = suggestion.City;

        if (!string.IsNullOrWhiteSpace(suggestion.Country))
        {
            Country = suggestion.Country;
        }

        _cityProviderId = suggestion.ProviderId;

        AddressSuggestions.Close();
        ErrorMessage = null;
    }

    /// <summary>
    /// Выбирает адрес из подсказки: подставляет улицу и почтовый индекс.
    /// </summary>
    /// <remarks>
    /// Координаты не подставляются и не сбрасываются: страница правки их не показывает и не
    /// редактирует, поэтому сохранённая точка салона остаётся прежней. Индекс запоминается
    /// снимком: ручная правка улицы снимет его, потому что он относился к выбранному дому, а
    /// введённый руками останется.
    /// </remarks>
    /// <param name="suggestion">Выбранная подсказка адреса.</param>
    [RelayCommand]
    private void UseAddressSuggestion(AddressSuggestionResponse suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);

        AddressSuggestions.Select(suggestion);

        // Пока человек выбирает адрес, подсказки города не нужны: открытый городской список
        // над полем адреса остался бы висеть поверх формы.
        CitySuggestions.Close();

        // Старый снимок снимается до подстановки: новые значения не должны «отцепиться»
        // логикой ручной правки, которая срабатывает на изменение поля адреса.
        _addressSnapshot = null;

        var address = AddressSuggestions.SuggestedValue(suggestion);
        var postalCode = string.IsNullOrWhiteSpace(suggestion.PostalCode)
            ? null
            : suggestion.PostalCode;

        Address = address;

        if (postalCode is not null)
        {
            PostalCode = postalCode;
        }

        _addressSnapshot = new AddressSuggestionSnapshot(address, postalCode);

        ErrorMessage = null;
    }

    /// <summary>
    /// Сохраняет адрес, контакты и часы работы салона тремя запросами.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Первыми проверяются длины города, адреса, страны и часового пояса: подсказка города
    /// или адреса и предзаполнение карточкой кладут строку в обход <c>MaxLength</c> поля, и
    /// без этой проверки значение ушло бы в <c>PUT</c> и вернулось <c>400</c>. Затем
    /// проверяются город и адрес: без них домен откажет, а второй запрос (контакты) всё
    /// равно не должен уходить при неудавшемся первом. Следом проверяются контакты — телефон
    /// и сайт: их ошибки видны под полями, и при них не уходит ни один запрос, иначе адрес
    /// сохранился бы, а контакты нет. Пустые телефон и сайт отправляются как <c>null</c> —
    /// так их понимает сервер: «поля нет»; так же уходит одно начало <c>+7</c> без цифр
    /// национальной части.
    /// </para>
    /// <para>
    /// Часы идут последними и только когда секции есть что писать: она сама пропускает
    /// запись, если часы не задавали или их только что сняли, и сама показывает причину
    /// отказа. Кнопка сохранения погашена, пока день невалиден (<see cref="IsSaveEnabled"/>),
    /// поэтому до отправки форма с заведомо отклонённой неделей не доходит.
    /// </para>
    /// <para>
    /// Запись не повторяется сама: после сбоя первого <c>PUT</c> неизвестно, применён ли он,
    /// и человек сам решает, отправить ли ещё раз. Отмена страницей ошибкой не считается.
    /// </para>
    /// <para>
    /// Если упал адрес — дальше ничего не отправляется. Если сохранён адрес, но упали
    /// контакты, показывается причина отказа контактов, <see cref="Saved"/> не поднимается, а
    /// <see cref="IsSaving"/> снимается: страница остаётся открытой и позволяет повторить.
    /// Так же с часами: их причина остаётся в секции.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены, который приходит из команды страницы.</param>
    [RelayCommand]
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        if (!IsSaveEnabled)
        {
            return;
        }

        ErrorMessage = null;

        // Ошибки контактов снимаются до новой проверки: прошлый отказ не должен висеть под
        // полем, которое человек уже исправил.
        ClearContactErrors();
        ClearLocationLengthErrors();
        SetError(ref _postalCodeError, nameof(PostalCodeError));

        // Длины полей адреса проверяются до формирования тел запросов: подсказка города или
        // адреса и предзаполнение карточкой кладут строку в обход MaxLength поля, и PUT
        // вернул бы 400 уже после запроса. Проверки считаются все сразу, чтобы человек
        // увидел под полями всё, что нужно исправить, а не по одной ошибке за нажатие.
        // Строки не обрезаются — ошибка встаёт под своим полем.
        var hasLocationLengthError = !ValidateLocationLengths();
        var hasPostalCodeError = !ValidatePostalCode();
        var hasContactError = !ValidateContacts();

        if (string.IsNullOrWhiteSpace(City) || string.IsNullOrWhiteSpace(Address))
        {
            ErrorMessage = BarberSalonText.EditLocationRequired;

            return;
        }

        if (hasLocationLengthError || hasContactError || hasPostalCodeError)
        {
            // Клиентская причина уже стоит под полем; общая строка не поднимается, иначе
            // человек искал бы её в конце формы, а поле осталось бы без объяснения.
            return;
        }

        var location = new UpdateSalonLocationRequest(
            Address.Trim(),
            City.Trim(),
            Country.Trim(),
            SelectedTimeZone.Trim(),
            _latitude,
            _longitude,
            Optional(PostalCode));

        var contacts = new UpdateSalonContactInfoRequest(
            OptionalPhone(PhoneNumber),
            WebsiteAddress.Normalize(WebsiteUrl));

        IsSaving = true;

        try
        {
            await _salonsApi
                .UpdateLocationAsync(_salonId, location, cancellationToken)
                .ConfigureAwait(true);

            try
            {
                await _salonsApi
                    .UpdateContactInfoAsync(_salonId, contacts, cancellationToken)
                    .ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Экран ушёл: ошибку показывать некому, а адрес уже сохранён.
                return;
            }
            catch (Exception exception)
            {
                // Адрес уже применён: страница остаётся открытой с причиной отказа контактов,
                // а серверные коды полей встают под телефон и сайт.
                ErrorMessage = BarberSalonText.EditError(exception);

                if (exception is BarberSearchApiException apiException)
                {
                    ApplyContactServerErrors(apiException);
                }

                return;
            }

            // Часы — третья запись, уже после адреса и контактов, и только у владельца: секция
            // сама решает, писать ли её (после «Сбросить часы» — нет), и сама держит причину
            // отказа. Не владельцу секция не показывается, и запрос не уходит вовсе.
            string? hoursMessage = null;

            if (IsHoursVisible)
            {
                try
                {
                    hoursMessage = await Hours
                        .SaveAsync(_salonId, cancellationToken: cancellationToken)
                        .ConfigureAwait(true);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Экран ушёл: адрес и контакты уже сохранены, показывать причину некому.
                    return;
                }

                if (Hours.HasError)
                {
                    // Адрес и контакты применены, часы — нет: страница остаётся открытой с
                    // причиной в секции, чтобы владелец поправил день и повторил.
                    return;
                }
            }

            // Флаг снимается до события: страница в обработчике уже закрывает форму.
            IsSaving = false;

            // Объявление часов важнее общего: если рамка записалась, владелец должен увидеть
            // имена мастеров, вышедших за неё, а не «данные сохранены».
            Saved?.Invoke(this, hoursMessage ?? BarberSalonText.EditSaved);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран ушёл: ошибку показывать некому.
        }
        catch (Exception exception)
        {
            ErrorMessage = BarberSalonText.EditError(exception);

            // Отказ адреса тоже может назвать контактное поле: обработка общая, чтобы код
            // сервера не потерялся из-за того, какой из запросов его вернул.
            if (exception is BarberSearchApiException apiException)
            {
                ApplyContactServerErrors(apiException);
            }
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>
    /// Город изменился вручную: провайдер и подсказанный адрес больше не действительны, а
    /// ошибка длины снимается.
    /// </summary>
    /// <remarks>
    /// Снимаются только поля, которые всё ещё равны подсказке: введённое руками остаётся.
    /// Список подсказок адреса закрывается, а подсказки города запрашиваются с паузой.
    /// Предзаполнение карточкой (<see cref="Initialize"/>) сюда не доходит.
    /// </remarks>
    /// <param name="value">Новый город.</param>
    partial void OnCityChanged(string value)
    {
        if (_isInitializing)
        {
            return;
        }

        ErrorMessage = null;
        SetError(ref _cityError, nameof(CityError));
        _cityProviderId = null;

        ClearSuggestedAddressFields();
        AddressSuggestions.Close();

        CityQueryCompletion = CitySuggestions.QueryAsync(value);
    }

    /// <summary>
    /// Адрес изменился вручную: индекс выбранного дома к нему больше не относится, а ошибка
    /// длины снимается.
    /// </summary>
    /// <remarks>
    /// Подсказки адреса ищутся внутри города, поэтому без города запрос не уходит, а список
    /// закрывается: сервер искал бы по всей стране, тогда как под полем уже сказано, что
    /// сначала нужен город. Само поле при этом не выключается — адрес можно набрать руками.
    /// Провайдерский токен города уточняет поиск, когда он есть. Список городов закрывается:
    /// два открытых списка под полями читались бы как одна подсказка.
    /// </remarks>
    /// <param name="value">Новый адрес.</param>
    partial void OnAddressChanged(string value)
    {
        if (_isInitializing)
        {
            return;
        }

        ErrorMessage = null;
        SetError(ref _addressError, nameof(AddressError));

        CitySuggestions.Close();
        DetachSuggestedPostalCode();

        if (string.IsNullOrWhiteSpace(City))
        {
            AddressSuggestions.Close();
            AddressQueryCompletion = Task.CompletedTask;

            return;
        }

        AddressQueryCompletion = AddressSuggestions.QueryAsync(value, City, _cityProviderId);
    }

    /// <summary>
    /// Страна изменилась: прошлая причина отказа и ошибка длины снимаются.
    /// </summary>
    /// <param name="value">Новая страна.</param>
    partial void OnCountryChanged(string value)
    {
        SetError(ref _countryError, nameof(CountryError));
        ErrorMessage = null;
    }

    /// <summary>
    /// Телефон изменился: ошибка поля и прошлая причина отказа снимаются.
    /// </summary>
    /// <remarks>
    /// Ошибка снимается только у своего поля: соседний сайт остаётся помеченным, пока его
    /// не исправят. Загруженный номер при открытии не переписывается:
    /// <see cref="PhonePrefixBehavior"/> нормализует поле только при вводе, поэтому
    /// каноническая запись появляется после первой правки, а не при показе страницы.
    /// </remarks>
    /// <param name="value">Новый телефон.</param>
    partial void OnPhoneNumberChanged(string value)
    {
        SetError(ref _phoneNumberError, nameof(PhoneNumberError));
        ErrorMessage = null;
    }

    /// <summary>
    /// Сайт изменился: ошибка поля и прошлая причина отказа снимаются.
    /// </summary>
    /// <param name="value">Новый адрес сайта.</param>
    partial void OnWebsiteUrlChanged(string value)
    {
        SetError(ref _websiteError, nameof(WebsiteError));
        ErrorMessage = null;
    }

    /// <summary>
    /// Почтовый индекс изменился: прошлая причина отказа снимается.
    /// </summary>
    /// <param name="value">Новый индекс; <c>null</c> — поля нет.</param>
    partial void OnPostalCodeChanged(string? value)
    {
        ErrorMessage = null;
        SetError(ref _postalCodeError, nameof(PostalCodeError));
    }

    /// <summary>
    /// Часовой пояс изменился: прошлая причина отказа и ошибка длины снимаются, описание
    /// часов обновляется.
    /// </summary>
    /// <remarks>
    /// Пояс подставляется в <see cref="HoursDescription"/>, поэтому смена зоны в блоке адреса
    /// не должна оставлять в секции прежнюю. Сами часы не пересчитываются: время в форме —
    /// локальное время салона, а не инстанты.
    /// </remarks>
    /// <param name="value">Новый пояс.</param>
    partial void OnSelectedTimeZoneChanged(string value)
    {
        ErrorMessage = null;
        SetError(ref _timeZoneError, nameof(TimeZoneError));
        OnPropertyChanged(nameof(HoursDescription));
    }

    /// <summary>
    /// Состояние секции часов изменилось: от него зависит доступность сохранения страницы.
    /// </summary>
    /// <param name="sender">Секция часов.</param>
    /// <param name="e">Изменённое свойство.</param>
    private void OnHoursPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SalonHoursViewModel.IsValid)
            or nameof(SalonHoursViewModel.IsBusy))
        {
            OnPropertyChanged(nameof(IsSaveEnabled));
        }
    }

    /// <summary>
    /// Проверяет необязательные контакты перед отправкой.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Правила те же, что у создания салона и у веба
    /// (<c>validateSalonForm</c> в <c>frontend/src/lib/salon-form.ts</c>): телефон не длиннее
    /// 32 символов и, если в нём есть цифры национальной части, российский мобильный; сайт —
    /// домен с зоной (схема <c>http(s)</c> необязательна). Одно начало <c>+7</c> без цифр
    /// номером не считается: веб отправляет его как <c>null</c>, и правка делает так же.
    /// </para>
    /// <para>
    /// Ошибки встают под поля, а общий <see cref="ErrorMessage"/> для них не поднимается: это
    /// клиентская проверка, и человек должен видеть, какое поле исправить. Ошибки прошлой
    /// попытки снимаются вызывающим до вызова — как и у создания салона.
    /// </para>
    /// </remarks>
    /// <returns><c>true</c>, если контакты можно отправлять.</returns>
    private bool ValidateContacts()
    {
        var isValid = true;

        if (PhoneNumber.Trim().Length > MaxPhoneLength)
        {
            SetError(
                ref _phoneNumberError,
                nameof(PhoneNumberError),
                Loc.T("Не длиннее 32 символов."));
            isValid = false;
        }
        else if (PhoneInput.HasNationalDigits(PhoneNumber)
            && !DomainPhoneNumber.IsValid(PhoneNumber.Trim()))
        {
            // Телефон необязателен, но начатый номер обязан быть российским мобильным:
            // без этой проверки он ушёл бы на сервер и вернулся тем же отказом после
            // сохранения адреса, то есть после половины правки.
            SetError(
                ref _phoneNumberError,
                nameof(PhoneNumberError),
                PhoneInputText.Invalid);
            isValid = false;
        }

        if (!string.IsNullOrWhiteSpace(WebsiteUrl)
            && !WebsiteAddress.IsValid(WebsiteUrl))
        {
            SetError(
                ref _websiteError,
                nameof(WebsiteError),
                BarberSalonText.WebsiteInvalid);
            isValid = false;
        }

        return isValid;
    }

    /// <summary>
    /// Проверяет длины города, адреса, страны и часового пояса перед отправкой.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Пределы — колонки домена, те же, что у создания салона. Поле с <c>MaxLength</c>
    /// ограничивает только ручной ввод, а подсказка города или адреса и предзаполнение
    /// карточкой кладут строку в обход него: без этой проверки значение ушло бы в <c>PUT</c>
    /// и вернулось <c>400</c> вместо сообщения под полем.
    /// </para>
    /// <para>
    /// Строки не обрезаются: обрезка молча изменила бы адрес. Ошибка встаёт под своим полем,
    /// а общий <see cref="ErrorMessage"/> не поднимается — это клиентская причина. Пустые
    /// город и адрес здесь проходят: их обязательность проверяется ниже, как и раньше.
    /// </para>
    /// </remarks>
    /// <returns><c>true</c>, если все длины в пределах колонок домена.</returns>
    private bool ValidateLocationLengths()
    {
        var isValid = true;

        if (City.Trim().Length > MaxCityLength)
        {
            SetError(ref _cityError, nameof(CityError), BarberSalonCreateText.CityTooLong);
            isValid = false;
        }

        if (Address.Trim().Length > MaxAddressLength)
        {
            SetError(
                ref _addressError,
                nameof(AddressError),
                BarberSalonCreateText.AddressTooLong);
            isValid = false;
        }

        if (Country.Trim().Length > MaxCountryLength)
        {
            SetError(
                ref _countryError,
                nameof(CountryError),
                BarberSalonCreateText.CountryTooLong);
            isValid = false;
        }

        if (SelectedTimeZone.Trim().Length > MaxTimeZoneLength)
        {
            SetError(
                ref _timeZoneError,
                nameof(TimeZoneError),
                BarberSalonCreateText.TimeZoneTooLong);
            isValid = false;
        }

        return isValid;
    }

    /// <summary>
    /// Проверяет длину почтового индекса перед отправкой.
    /// </summary>
    /// <remarks>
    /// Индекс необязателен: пустое поле и строка из пробелов проходят, как и у создания
    /// салона, где <see cref="Optional"/> превращает их в <c>null</c>. Длина — предел
    /// колонки домена; строка не обрезается, ошибка встаёт под полем, и запрос не уходит.
    /// </remarks>
    /// <returns><c>true</c>, если индекс можно отправлять.</returns>
    private bool ValidatePostalCode()
    {
        if ((PostalCode?.Trim().Length ?? 0) <= MaxPostalCodeLength)
        {
            return true;
        }

        SetError(
            ref _postalCodeError,
            nameof(PostalCodeError),
            BarberSalonText.PostalCodeTooLong);

        return false;
    }

    /// <summary>
    /// Раскладывает отказ сервера по контактным полям.
    /// </summary>
    /// <remarks>
    /// Домен называет поля кодами <c>salon.phoneNumber</c> и <c>salon.websiteUrl</c>; без
    /// разбора человек искал бы причину в общей строке. Тексты — те же, что у веба
    /// (<c>SALON_FIELD_MESSAGES</c> в <c>frontend/src/lib/salon-form.ts</c>): телефон общий с
    /// профилем и созданием салона, сайт — серверная формулировка, потому что клиентская
    /// говорит только о доменной зоне. Общий <see cref="ErrorMessage"/> выставляется рядом,
    /// как и раньше: поле объясняет причину, а страница остаётся открытой.
    /// </remarks>
    /// <param name="exception">Отказ API.</param>
    private void ApplyContactServerErrors(BarberSearchApiException exception)
    {
        if (exception.ErrorCodes.Contains("salon.phoneNumber", StringComparer.Ordinal))
        {
            SetError(
                ref _phoneNumberError,
                nameof(PhoneNumberError),
                PhoneInputText.Invalid);
        }

        if (exception.ErrorCodes.Contains("salon.websiteUrl", StringComparer.Ordinal))
        {
            SetError(
                ref _websiteError,
                nameof(WebsiteError),
                BarberSalonText.WebsiteServerInvalid);
        }
    }

    /// <summary>
    /// Снимает ошибки контактов перед новой проверкой или предзаполнением.
    /// </summary>
    private void ClearContactErrors()
    {
        SetError(ref _phoneNumberError, nameof(PhoneNumberError));
        SetError(ref _websiteError, nameof(WebsiteError));
    }

    /// <summary>
    /// Снимает ошибки длин города, адреса, страны и часового пояса перед новой проверкой
    /// или предзаполнением.
    /// </summary>
    private void ClearLocationLengthErrors()
    {
        SetError(ref _cityError, nameof(CityError));
        SetError(ref _addressError, nameof(AddressError));
        SetError(ref _countryError, nameof(CountryError));
        SetError(ref _timeZoneError, nameof(TimeZoneError));
    }

    /// <summary>
    /// Снимает поля, которые всё ещё равны выбранной подсказке адреса.
    /// </summary>
    /// <remarks>
    /// Введённое руками остаётся: снимок помнит значения подсказки, а не происхождение поля.
    /// Снимок обнуляется до правки, чтобы изменение поля адреса не отцепило индекс повторно.
    /// </remarks>
    private void ClearSuggestedAddressFields()
    {
        var snapshot = _addressSnapshot;

        _addressSnapshot = null;

        if (snapshot is null)
        {
            return;
        }

        if (string.Equals(Address, snapshot.Address, StringComparison.Ordinal))
        {
            Address = string.Empty;
        }

        if (snapshot.PostalCode is { } postalCode
            && string.Equals(PostalCode, postalCode, StringComparison.Ordinal))
        {
            PostalCode = null;
        }
    }

    /// <summary>
    /// Ручная правка адреса снимает индекс выбранного дома.
    /// </summary>
    /// <remarks>
    /// Индекс, введённый руками, не трогается: его нет в снимке. Снимок после правки
    /// обнуляется — поле больше не подсказанное.
    /// </remarks>
    private void DetachSuggestedPostalCode()
    {
        var snapshot = _addressSnapshot;

        _addressSnapshot = null;

        if (snapshot?.PostalCode is { } postalCode
            && string.Equals(PostalCode, postalCode, StringComparison.Ordinal))
        {
            PostalCode = null;
        }
    }

    /// <summary>
    /// Ставит пояс салона сразу после пояса устройства.
    /// </summary>
    /// <remarks>
    /// Пояс устройства остаётся первым: по нему форма в остальных местах выбирает значение
    /// по умолчанию. Пояс салона, которого нет в курированном списке, оказался бы в конце
    /// или пропал бы вовсе, и <c>Picker</c> показал бы пустую строку вместо текущей зоны.
    /// </remarks>
    /// <param name="zones">Список с поясом устройства первым.</param>
    /// <param name="timeZone">Пояс салона, которого в списке нет.</param>
    /// <returns>Список с вставленным поясом на второй позиции.</returns>
    private static List<string> InsertAfterDeviceZone(
        IReadOnlyList<string> zones,
        string timeZone)
    {
        var extended = new List<string>(zones.Count + 1)
        {
            zones[0],
            timeZone,
        };

        for (var index = 1; index < zones.Count; index++)
        {
            extended.Add(zones[index]);
        }

        return extended;
    }

    /// <summary>
    /// Пустая строка не отправляется: сервер понимает <c>null</c> как «поля нет».
    /// </summary>
    /// <param name="value">Значение поля; <c>null</c> — поля нет.</param>
    /// <returns>Очищенное значение либо <c>null</c>.</returns>
    private static string? Optional(string? value)
    {
        var trimmed = value?.Trim();

        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>
    /// Телефон для запроса: одно начало <c>+7</c> без единой набранной цифры — это ещё не номер.
    /// </summary>
    /// <remarks>
    /// Поле ведёт <c>PhonePrefixBehavior</c>, но загруженный номер при открытии не
    /// переписывается: нормализация происходит при первой правке. Человек может стереть
    /// номер до начала <c>+7</c>, и тогда на сервер должен уйти <c>null</c>, а не
    /// недонабранный номер — так же его понимает веб
    /// (<c>salonContactInput</c> в <c>frontend/src/lib/salon-form.ts</c>).
    /// </remarks>
    /// <param name="value">Текст поля телефона.</param>
    /// <returns>Очищенный номер либо <c>null</c>, если номера нет.</returns>
    private static string? OptionalPhone(string? value) =>
        PhoneInput.HasNationalDigits(value) ? Optional(value) : null;

    /// <summary>
    /// Меняет текст ошибки поля и уведомляет привязку только при реальном изменении.
    /// </summary>
    /// <param name="field">Поле ошибки.</param>
    /// <param name="propertyName">Имя публичного свойства ошибки.</param>
    /// <param name="value">Новый текст; <c>null</c> — ошибки нет.</param>
    private void SetError(ref string? field, string propertyName, string? value = null)
    {
        if (string.Equals(field, value, StringComparison.Ordinal))
        {
            return;
        }

        field = value;
        OnPropertyChanged(propertyName);
    }

    /// <summary>
    /// Что именно заполнила выбранная подсказка адреса.
    /// </summary>
    /// <param name="Address">Подставленный адрес.</param>
    /// <param name="PostalCode">Подставленный индекс; <c>null</c> — подсказка его не дала.</param>
    private sealed record AddressSuggestionSnapshot(
        string Address,
        string? PostalCode);
}
