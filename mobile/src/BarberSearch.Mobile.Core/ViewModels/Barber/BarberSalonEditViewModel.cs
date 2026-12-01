using BarberSearch.Contracts.Salons.UpdateSalonContactInfo;
using BarberSearch.Contracts.Salons.UpdateSalonLocation;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api.Salons;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Форма «Изменить данные» карточки салона в кабинете мастера: адрес и контакты.
/// </summary>
/// <remarks>
/// <para>
/// Повторяет правку владельца в вебе (<c>frontend/src/components/salon/salon-form.tsx</c>):
/// те же поля, те же два независимых <c>PUT</c> и та же осторожность при частичном сбое.
/// Название, тип места, видимость в каталоге и владелец здесь не меняются — в домене это
/// отдельные сценарии, и веб тоже показывает их только для чтения.
/// </para>
/// <para>
/// Запросов два, потому что и на сервере их два: <c>PUT api/salons/{id}/location</c>
/// (адрес, город, страна, часовой пояс и координаты) и <c>PUT api/salons/{id}/contact-info</c>
/// (телефон и сайт). Порядок тот же, что в вебе: сначала адрес, затем контакты. Если не
/// прошёл адрес, контакты не отправляются вовсе — иначе телефон и сайт сохранились бы при
/// старом адресе, и человек не понял бы, какая половина формы применилась.
/// </para>
/// <para>
/// Если адрес сохранён, а контакты нет, страница остаётся открытой и <see cref="Saved"/>
/// не поднимается: первый запрос уже применён, и объявление «Данные салона сохранены.»
/// было бы неправдой — тот же приём у веба в <c>onContactsFailed</c>. Список раздела
/// перечитается сам, когда страница закроется.
/// </para>
/// <para>
/// Координаты не редактируются и не показываются: интерактивной карты на телефоне нет, а
/// отправка <c>0, 0</c> вместо настоящей точки сломала бы поиск «на карте» и сортировку по
/// расстоянию. Поэтому широта и долгота запоминаются из <see cref="BarberSalonItem"/> и
/// уходят в запрос без изменений — правка адреса не должна обнулять точку, которую владелец
/// когда-то поставил.
/// </para>
/// <para>
/// Из проверок на клиенте — только непустые город и адрес: остальное (формат сайта, телефон,
/// известность часового пояса) проверяет домен и возвращает кодами полей. Такая проверка
/// здесь не заменяет серверную, а просто не отправляет два запроса заведомо зря.
/// </para>
/// </remarks>
public sealed partial class BarberSalonEditViewModel : ObservableObject
{
    private readonly ISalonsApi _salonsApi;

    private Guid _salonId;
    private string _salonName = string.Empty;
    private PlaceKind _kind;
    private bool _isListed;
    private double _latitude;
    private double _longitude;
    private IReadOnlyList<string> _timeZones;

    /// <summary>
    /// Создаёт форму правки салона.
    /// </summary>
    /// <remarks>
    /// Экран берёт свежий экземпляр на каждый визит, а <see cref="Initialize"/> вызывается
    /// с выбранной карточкой: без неё адрес и контакты пришлось бы вводить заново.
    /// </remarks>
    /// <param name="salonsApi">Запись адреса и контактов салона.</param>
    public BarberSalonEditViewModel(ISalonsApi salonsApi)
    {
        ArgumentNullException.ThrowIfNull(salonsApi);

        _salonsApi = salonsApi;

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
    /// Город.
    /// </summary>
    [ObservableProperty]
    private string _city = string.Empty;

    /// <summary>
    /// Адрес: улица и дом без города.
    /// </summary>
    [ObservableProperty]
    private string _address = string.Empty;

    /// <summary>
    /// Страна.
    /// </summary>
    [ObservableProperty]
    private string _country = string.Empty;

    /// <summary>
    /// Телефон салона; пусто — поля нет.
    /// </summary>
    [ObservableProperty]
    private string _phoneNumber = string.Empty;

    /// <summary>
    /// Адрес сайта салона; пусто — поля нет.
    /// </summary>
    [ObservableProperty]
    private string _websiteUrl = string.Empty;

    /// <summary>
    /// Почтовый индекс; <c>null</c>, если его у салона нет.
    /// </summary>
    /// <remarks>
    /// Поле есть в контракте правки и правится на странице, как в вебе: индекс — часть
    /// адреса, и правка улицы не должна его стирать. У создания владельцем его прячут,
    /// потому что его приносят адресные подсказки; здесь он уже сохранён.
    /// </remarks>
    [ObservableProperty]
    private string? _postalCode;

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
    /// Идёт сохранение: кнопка не нажимается дважды.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveButtonText))]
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
    /// Правка сохранена: страница объявляет сообщение в разделе и закрывается.
    /// </summary>
    /// <remarks>
    /// Аргумент — «Данные салона сохранены.». Событие не поднимается, если сохранился
    /// только адрес: тогда страница остаётся открытой с причиной отказа контактов.
    /// </remarks>
    public event EventHandler<string>? Saved;

    /// <summary>
    /// Заполняет форму выбранным салоном.
    /// </summary>
    /// <remarks>
    /// Координаты запоминаются здесь и дальше не меняются: на телефоне их негде править, а
    /// без них запрос адреса обнулил бы точку салона на карте. Пояс салона вставляется в
    /// список вторым, после пояса устройства, — так <c>Picker</c> показывает текущее
    /// значение, даже если зоны нет в курированном списке.
    /// </remarks>
    /// <param name="salon">Карточка салона из раздела «Мои салоны».</param>
    public void Initialize(BarberSalonItem salon)
    {
        ArgumentNullException.ThrowIfNull(salon);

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
        ErrorMessage = null;

        // Свойства без сеттера меняются здесь, а страница может быть уже привязана:
        // без уведомлений название, тип места и список зон остались бы от прежнего салона.
        OnPropertyChanged(nameof(SalonId));
        OnPropertyChanged(nameof(SalonName));
        OnPropertyChanged(nameof(PlaceKindLine));
        OnPropertyChanged(nameof(TimeZones));
    }

    /// <summary>
    /// Сохраняет адрес и контакты салона двумя запросами.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Сначала проверяются непустые город и адрес: без них домен откажет, а второй запрос
    /// (контакты) всё равно не должен уходить при неудавшемся первом. Пустые телефон и
    /// сайт отправляются как <c>null</c> — так их понимает сервер: «поля нет».
    /// </para>
    /// <para>
    /// Запись не повторяется сама: после сбоя первого <c>PUT</c> неизвестно, применён ли он,
    /// и человек сам решает, отправить ли ещё раз. Отмена страницей ошибкой не считается.
    /// </para>
    /// <para>
    /// Если упал адрес — контакты не отправляются. Если сохранён адрес, но упали контакты —
    /// показывается причина отказа контактов, <see cref="Saved"/> не поднимается, а
    /// <see cref="IsSaving"/> снимается: страница остаётся открытой и позволяет повторить.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены, который приходит из команды страницы.</param>
    [RelayCommand]
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        if (IsSaving)
        {
            return;
        }

        ErrorMessage = null;

        if (string.IsNullOrWhiteSpace(City) || string.IsNullOrWhiteSpace(Address))
        {
            ErrorMessage = BarberSalonText.EditLocationRequired;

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
            Optional(PhoneNumber),
            Optional(WebsiteUrl));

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
                // Адрес уже применён: страница остаётся открытой с причиной отказа контактов.
                ErrorMessage = BarberSalonText.EditError(exception);

                return;
            }

            // Флаг снимается до события: страница в обработчике уже закрывает форму.
            IsSaving = false;

            Saved?.Invoke(this, BarberSalonText.EditSaved);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран ушёл: ошибку показывать некому.
        }
        catch (Exception exception)
        {
            ErrorMessage = BarberSalonText.EditError(exception);
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>
    /// Город изменился: прошлая причина отказа снимается.
    /// </summary>
    /// <remarks>
    /// Ошибка сохранения относится к отправленным данным. Пока человек правит поле, она
    /// устарела; новая попытка покажет причину заново, если она осталась.
    /// </remarks>
    /// <param name="value">Новый город.</param>
    partial void OnCityChanged(string value) => ErrorMessage = null;

    /// <summary>
    /// Адрес изменился: прошлая причина отказа снимается.
    /// </summary>
    /// <param name="value">Новый адрес.</param>
    partial void OnAddressChanged(string value) => ErrorMessage = null;

    /// <summary>
    /// Страна изменилась: прошлая причина отказа снимается.
    /// </summary>
    /// <param name="value">Новая страна.</param>
    partial void OnCountryChanged(string value) => ErrorMessage = null;

    /// <summary>
    /// Телефон изменился: прошлая причина отказа снимается.
    /// </summary>
    /// <param name="value">Новый телефон.</param>
    partial void OnPhoneNumberChanged(string value) => ErrorMessage = null;

    /// <summary>
    /// Сайт изменился: прошлая причина отказа снимается.
    /// </summary>
    /// <param name="value">Новый адрес сайта.</param>
    partial void OnWebsiteUrlChanged(string value) => ErrorMessage = null;

    /// <summary>
    /// Почтовый индекс изменился: прошлая причина отказа снимается.
    /// </summary>
    /// <param name="value">Новый индекс; <c>null</c> — поля нет.</param>
    partial void OnPostalCodeChanged(string? value) => ErrorMessage = null;

    /// <summary>
    /// Часовой пояс изменился: прошлая причина отказа снимается.
    /// </summary>
    /// <param name="value">Новый пояс.</param>
    partial void OnSelectedTimeZoneChanged(string value) => ErrorMessage = null;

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
}
