using System.Net;
using BarberSearch.Contracts.Addresses.SuggestAddresses;
using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfileSalons;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.HairServices.GetHairServices;
using BarberSearch.Contracts.Reviews.GetReviews;
using BarberSearch.Contracts.Salons.GetSalonBarbers;
using BarberSearch.Contracts.Salons.GetSalonDirectory;
using BarberSearch.Contracts.Salons.UpdateSalonContactInfo;
using BarberSearch.Contracts.Salons.UpdateSalonLocation;
using BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;
using BarberSearch.Contracts.Specializations.GetSpecializations;
using BarberSearch.Domain;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Addresses;
using BarberSearch.Mobile.Core.Api.Salons;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.ViewModels;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки формы «Изменить данные» салона: предзаполнение, порядок двух запросов, тела
/// адреса и контактов, частичный сбой и тексты отказов.
/// </summary>
/// <remarks>
/// <para>
/// Запросов у правки два (<c>location</c>, затем <c>contact-info</c>), поэтому подделка
/// записывает порядок вызовов: при падении адреса контакты не должны уйти вовсе, а при
/// падении контактов адрес уже применён и страница обязана остаться открытой.
/// </para>
/// <para>
/// Координаты салона не редактируются: форма запоминает их при <c>Initialize</c> и
/// отправляет без изменений — тесты проверяют это по телу запроса, а не по полям,
/// которых в контракте нет. Подсказка адреса их тоже не трогает: она приносит только
/// улицу и индекс.
/// </para>
/// <para>
/// Подсказки собраны без паузы и без сети: клиенты подменены, а пауза приходит делегатом,
/// поэтому тест идёт синхронно и не зависит от таймеров.
/// </para>
/// <para>
/// Ни один тест не ходит в сеть: клиент подменён интерфейсом, отмена приходит из
/// <see cref="System.Windows.Input.ICommand"/> команды, как на странице.
/// </para>
/// </remarks>
public sealed class BarberSalonEditViewModelTests
{
    private const string SaveFailedText =
        "Не удалось сохранить данные салона. Попробуйте ещё раз.";

    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    private const string PhoneInvalidText =
        "Похоже, в номере опечатка. Нужен российский мобильный номер, например +7 900 000-00-00.";

    private const string WebsiteInvalidText =
        "Укажите сайт с доменной зоной, например example.ru.";

    private const string WebsiteServerInvalidText =
        "Сайт должен быть адресом http(s) не длиннее 2048 символов.";

    private static readonly CitySuggestionResponse MoscowSuggestion = new(
        "fias-msk",
        "г. Москва",
        "Москва",
        "Москва",
        "Россия",
        55.7558,
        37.6173);

    private static readonly AddressSuggestionResponse Lenina = new(
        "fias-lenina",
        "г. Москва, ул. Ленина, 1",
        "ул. Ленина, 1",
        "Москва",
        "Москва",
        "Россия",
        "101000",
        55.7558,
        37.6173,
        null);

    /// <summary>
    /// Полный порядок запросов правки: сначала адрес, затем контакты.
    /// </summary>
    private static readonly string[] LocationThenContacts = ["location", "contacts"];

    /// <summary>
    /// Порядок у владельца с часами: адрес, контакты, затем часы работы.
    /// </summary>
    private static readonly string[] LocationThenContactsAndHours =
        ["location", "contacts", "hours"];

    /// <summary>
    /// Порядок при отказе адреса: контакты не отправляются.
    /// </summary>
    private static readonly string[] LocationOnly = ["location"];

    /// <summary>
    /// Пояс устройства так, как его увидит форма: пустой идентификатор заменяется Москвой.
    /// </summary>
    private static string ExpectedDeviceTimeZone =>
        string.IsNullOrWhiteSpace(TimeZoneInfo.Local.Id)
            ? "Europe/Moscow"
            : TimeZoneInfo.Local.Id.Trim();

    [Fact]
    public void Initialize_PrefillsFieldsAndRemembersSalon()
    {
        var harness = new Harness();

        var viewModel = harness.ViewModel;

        Assert.Equal(BarberCabinetFixtures.SalonId, viewModel.SalonId);
        Assert.Equal("Klipp", viewModel.SalonName);
        Assert.Equal("Екатеринбург", viewModel.City);
        Assert.Equal("Ленина, 10", viewModel.Address);
        Assert.Equal("Россия", viewModel.Country);
        Assert.Equal("+7 999 123-45-67", viewModel.PhoneNumber);
        Assert.Equal("https://klipp.example", viewModel.WebsiteUrl);
        Assert.Equal("620000", viewModel.PostalCode);
        Assert.Equal("Europe/Moscow", viewModel.SelectedTimeZone);
        Assert.Contains("Europe/Moscow", viewModel.TimeZones);
        Assert.False(viewModel.IsSaving);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.HasError);
        Assert.Equal("Сохранить", viewModel.SaveButtonText);
    }

    /// <summary>
    /// Поле «Тип места» повторяет веб: вид, видимость в каталоге и напоминание, что тип
    /// задаётся при создании.
    /// </summary>
    [Fact]
    public void Initialize_ListedPlace_ShowsWebPlaceKindLine()
    {
        var harness = new Harness();

        Assert.Equal(
            "Салон · в каталоге. Тип места задаётся при создании.",
            harness.ViewModel.PlaceKindLine);
    }

    /// <summary>
    /// Скрытый салон читается как «не в каталоге»: видимость — отдельный признак карточки,
    /// а не статус модерации.
    /// </summary>
    [Fact]
    public void Initialize_NotListedPlace_ShowsNotInCatalogLine()
    {
        var harness = new Harness(Salon(kind: PlaceKind.Home, isListed: false));

        Assert.Equal(
            "На дому · не в каталоге. Тип места задаётся при создании.",
            harness.ViewModel.PlaceKindLine);
    }

    /// <summary>
    /// Пояс салона, которого нет в курированном списке, встаёт вторым — сразу после пояса
    /// устройства, иначе <c>Picker</c> показал бы пустую строку вместо текущей зоны.
    /// </summary>
    [Fact]
    public void Initialize_SalonTimeZoneOutsideList_InsertsItSecond()
    {
        var harness = new Harness(Salon(timeZoneId: "America/New_York"));

        var zones = harness.ViewModel.TimeZones;

        Assert.Equal(ExpectedDeviceTimeZone, zones[0]);
        Assert.Equal("America/New_York", zones[1]);
        Assert.Equal("America/New_York", harness.ViewModel.SelectedTimeZone);
        Assert.Single(zones, zone => string.Equals(zone, "America/New_York", StringComparison.Ordinal));
        Assert.Equal(zones.Count, zones.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>
    /// Пояс салона из курированного списка не дублируется: двух одинаковых строк в пикере
    /// быть не должно, а выбранным остаётся пояс салона, а не пояс устройства.
    /// </summary>
    [Fact]
    public void Initialize_SalonTimeZoneInList_KeepsListWithoutDuplicates()
    {
        var harness = new Harness(Salon(timeZoneId: "  Asia/Yekaterinburg  "));

        var zones = harness.ViewModel.TimeZones;

        Assert.Equal(ExpectedDeviceTimeZone, zones[0]);
        Assert.Equal("Asia/Yekaterinburg", harness.ViewModel.SelectedTimeZone);
        Assert.Equal(zones.Count, zones.Distinct(StringComparer.Ordinal).Count());
        Assert.Single(zones, zone => string.Equals(zone, "Asia/Yekaterinburg", StringComparison.Ordinal));
    }

    [Fact]
    public void Initialize_BlankSalonTimeZone_SelectsDeviceZone()
    {
        var harness = new Harness(Salon(timeZoneId: "   "));

        Assert.Equal(ExpectedDeviceTimeZone, harness.ViewModel.SelectedTimeZone);
    }

    /// <summary>
    /// Секция часов видна владельцу и сразу читает сохранённые часы: карточка «Мои салоны»
    /// их не несёт, поэтому нужен отдельный <c>GET</c>.
    /// </summary>
    [Fact]
    public async Task Initialize_Owner_ShowsHoursSectionAndLoadsHours()
    {
        var harness = new Harness(Salon(canEdit: true));

        await harness.ViewModel.HoursLoadCompletion;

        Assert.True(harness.ViewModel.IsHoursVisible);
        Assert.True(harness.ViewModel.Hours.ShowForm);
        Assert.False(harness.ViewModel.Hours.HasHours);
        Assert.Equal(
            BarberCabinetFixtures.SalonId,
            Assert.Single(harness.Api.WorkingHoursRequests));
    }

    /// <summary>
    /// Не владельцу секция не показывается и запрос не уходит: рамку задаёт владелец, и
    /// сервер ответил бы <c>403</c>.
    /// </summary>
    [Fact]
    public void Initialize_NonOwner_HidesHoursSectionAndSkipsRequest()
    {
        var harness = new Harness(Salon(canEdit: false));

        Assert.False(harness.ViewModel.IsHoursVisible);
        Assert.Empty(harness.Api.WorkingHoursRequests);
    }

    /// <summary>
    /// Невалидный день часов гасит кнопку сохранения всей страницы: адрес, контакты и часы
    /// уходят одной формой, и сохранить её половину нельзя.
    /// </summary>
    [Fact]
    public async Task SaveAsync_InvalidHours_BlocksWholeSave()
    {
        var harness = new Harness(Salon(canEdit: true));
        var viewModel = harness.ViewModel;
        var monday = viewModel.Hours.Days[0];

        monday.EndTime = monday.StartTime;

        Assert.False(viewModel.IsSaveEnabled);

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Empty(harness.Api.Calls);
    }

    /// <summary>
    /// У владельца сохранение идёт тремя записями, а объявление часов с мастерами за новой
    /// рамкой заменяет общее «данные сохранены»: владелец должен увидеть имена и дни.
    /// </summary>
    [Fact]
    public async Task SaveAsync_OwnerWithChangedHours_SendsHoursAndAnnouncesAffected()
    {
        var harness = new Harness(Salon(canEdit: true));
        var viewModel = harness.ViewModel;
        string? saved = null;

        viewModel.Saved += (_, text) => saved = text;

        harness.Api.UpdateWorkingHours = (_, _, _) =>
            Task.FromResult<IReadOnlyList<SalonHoursViolationResponse>>(
            [
                new(
                    Guid.Parse("9e100000-0000-4000-8000-0000000000a1"),
                    "Иван",
                    [DayOfWeek.Tuesday, DayOfWeek.Friday]),
            ]);

        viewModel.Hours.Days[0].StartTime = new TimeSpan(9, 0, 0);

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(LocationThenContactsAndHours, harness.Api.Calls);

        var hours = Assert.Single(harness.Api.WorkingHoursUpdates);

        Assert.Equal(BarberCabinetFixtures.SalonId, hours.SalonId);
        Assert.Equal(7, hours.Request.Days.Count);
        Assert.Equal(
            "Часы сохранены. За новую рамку вышли: Иван (вт, пт). Попросите их поправить график.",
            saved);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.IsSaving);
    }

    /// <summary>
    /// Часов у салона нет и владелец их не трогал — сохранение контактов не должно молча
    /// записывать шаблон и сужать слоты мастеров: уходят ровно адрес и контакты.
    /// </summary>
    [Fact]
    public async Task SaveAsync_OwnerWithHoursNotSetAndUntouched_SendsLocationThenContactsOnly()
    {
        var harness = new Harness(Salon(canEdit: true));

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(LocationThenContacts, harness.Api.Calls);
        Assert.Empty(harness.Api.WorkingHoursUpdates);
    }

    /// <summary>
    /// Часы уже заданы — страница пишет их при сохранении, даже если владелец правил только
    /// адрес: в форме видна сохранённая рамка, и «Сохранить» сохраняет форму.
    /// </summary>
    [Fact]
    public async Task SaveAsync_OwnerWithSavedHours_SendsHoursOnPageSave()
    {
        var harness = new Harness(Salon(canEdit: true));

        harness.Api.WorkingHours = (_, _) =>
            Task.FromResult<IReadOnlyList<BarberScheduleDayResponse>>(HoursWeek());

        await harness.ViewModel.Hours.LoadAsync(BarberCabinetFixtures.SalonId);

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(LocationThenContactsAndHours, harness.Api.Calls);
        Assert.Equal(7, Assert.Single(harness.Api.WorkingHoursUpdates).Request.Days.Count);
    }

    /// <summary>
    /// Отказ часов не притворяется успехом: адрес и контакты уже сохранены, страница остаётся
    /// открытой с причиной в секции, а объявление не поднимается. Повтор отправит все три
    /// записи снова — так же, как после отказа контактов.
    /// </summary>
    [Fact]
    public async Task SaveAsync_HoursFail_KeepsPageOpenWithHoursReason()
    {
        var harness = new Harness(Salon(canEdit: true));
        var viewModel = harness.ViewModel;
        string? saved = null;

        viewModel.Saved += (_, text) => saved = text;

        harness.Api.UpdateWorkingHours = (_, _, _) =>
            Task.FromException<IReadOnlyList<SalonHoursViolationResponse>>(
                BarberCabinetApiError.Create(HttpStatusCode.Forbidden));

        viewModel.Hours.Days[0].StartTime = new TimeSpan(9, 0, 0);

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(LocationThenContactsAndHours, harness.Api.Calls);
        Assert.Null(saved);
        Assert.True(viewModel.Hours.HasError);
        Assert.Equal("Нет доступа к салону.", viewModel.Hours.ErrorMessage);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.IsSaving);
    }

    [Fact]
    public async Task SaveAsync_ValidForm_SendsLocationThenContactsAndRaisesSaved()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;
        string? saved = null;

        viewModel.Saved += (_, text) => saved = text;

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(LocationThenContacts, harness.Api.Calls);

        var location = Assert.Single(harness.Api.LocationRequests);

        Assert.Equal(BarberCabinetFixtures.SalonId, location.SalonId);
        Assert.Equal("Ленина, 10", location.Request.Address);
        Assert.Equal("Екатеринбург", location.Request.City);
        Assert.Equal("Россия", location.Request.Country);
        Assert.Equal("Europe/Moscow", location.Request.TimeZoneId);
        Assert.Equal(56.8389, location.Request.Latitude);
        Assert.Equal(60.6057, location.Request.Longitude);
        Assert.Equal("620000", location.Request.PostalCode);

        var contacts = Assert.Single(harness.Api.ContactRequests);

        Assert.Equal(BarberCabinetFixtures.SalonId, contacts.SalonId);
        Assert.Equal("+7 999 123-45-67", contacts.Request.PhoneNumber);
        Assert.Equal("https://klipp.example", contacts.Request.WebsiteUrl);

        Assert.Equal("Данные салона сохранены.", saved);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.HasError);
        Assert.False(viewModel.IsSaving);
    }

    /// <summary>
    /// Сайт без схемы принимается, а на сервер уходит абсолютным: <c>https://</c> дописывается
    /// перед отправкой, потому что сервер понимает только <c>http(s)</c>-адрес.
    /// </summary>
    [Fact]
    public async Task SaveAsync_WebsiteWithoutScheme_IsSentWithHttps()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.WebsiteUrl = "example.ru";

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(LocationThenContacts, harness.Api.Calls);
        Assert.Equal(
            "https://example.ru",
            Assert.Single(harness.Api.ContactRequests).Request.WebsiteUrl);
        Assert.Null(viewModel.WebsiteError);
    }

    /// <summary>
    /// Координаты не редактируются, поэтому уходят ровно те, что пришли в карточке: и
    /// настоящая точка, и <c>0, 0</c> у салона без координат.
    /// </summary>
    [Theory]
    [InlineData(56.8389, 60.6057)]
    [InlineData(0, 0)]
    public async Task SaveAsync_SendsStoredCoordinatesUnchanged(double latitude, double longitude)
    {
        var harness = new Harness(Salon(latitude: latitude, longitude: longitude));

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Api.LocationRequests).Request;

        Assert.Equal(latitude, request.Latitude);
        Assert.Equal(longitude, request.Longitude);
    }

    [Fact]
    public async Task SaveAsync_Payload_TrimsFieldsAndSendsEmptyContactsAsNull()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.City = "  Екатеринбург  ";
        viewModel.Address = "  Ленина, 10  ";
        viewModel.Country = "  Россия  ";
        viewModel.SelectedTimeZone = "  Asia/Yekaterinburg  ";
        viewModel.PhoneNumber = "  ";
        viewModel.WebsiteUrl = string.Empty;
        viewModel.PostalCode = "   ";

        await viewModel.SaveCommand.ExecuteAsync(null);

        var location = Assert.Single(harness.Api.LocationRequests).Request;

        Assert.Equal("Екатеринбург", location.City);
        Assert.Equal("Ленина, 10", location.Address);
        Assert.Equal("Россия", location.Country);
        Assert.Equal("Asia/Yekaterinburg", location.TimeZoneId);
        Assert.Null(location.PostalCode);

        var contacts = Assert.Single(harness.Api.ContactRequests).Request;

        Assert.Null(contacts.PhoneNumber);
        Assert.Null(contacts.WebsiteUrl);
    }

    [Theory]
    [InlineData("", "Ленина, 10")]
    [InlineData("Екатеринбург", "   ")]
    [InlineData(" ", "")]
    public async Task SaveAsync_EmptyCityOrAddress_ShowsErrorWithoutRequest(
        string city,
        string address)
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.City = city;
        viewModel.Address = address;

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Заполните город и адрес.", viewModel.ErrorMessage);
        Assert.True(viewModel.HasError);
        Assert.Empty(harness.Api.Calls);
        Assert.False(viewModel.IsSaving);
    }

    [Fact]
    public async Task SaveAsync_AfterError_EditingFieldClearsReason()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.City = string.Empty;

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.NotNull(viewModel.ErrorMessage);

        viewModel.City = "Екатеринбург";

        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.HasError);
    }

    /// <summary>
    /// Опечатка в телефоне блокирует оба запроса: контакты не должны уйти при непроверенном
    /// номере, а адрес — сохраниться отдельно, иначе правка применилась бы наполовину. Общая
    /// строка ошибки не поднимается: причина стоит под полем.
    /// </summary>
    /// <param name="phone">Недопустимый телефон.</param>
    [Theory]
    [InlineData("+7 999 12")]
    [InlineData("+7 343 000-00-00")]
    public async Task SaveAsync_InvalidPhone_BlocksRequestsAndShowsFieldError(string phone)
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.PhoneNumber = phone;

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(PhoneInvalidText, viewModel.PhoneNumberError);
        Assert.Null(viewModel.WebsiteError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.HasError);
        Assert.Empty(harness.Api.Calls);
        Assert.False(viewModel.IsSaving);
    }

    /// <summary>
    /// Сайт без доменной зоны или с чужой схемой блокирует оба запроса и объясняет причину
    /// под полем: проверка та же, что у создания салона.
    /// </summary>
    /// <param name="website">Недопустимый адрес сайта.</param>
    [Theory]
    [InlineData("example")]
    [InlineData(".ru")]
    [InlineData("example.c")]
    [InlineData("ftp://example.ru")]
    [InlineData("example .ru")]
    public async Task SaveAsync_InvalidWebsite_BlocksRequestsAndShowsFieldError(string website)
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.WebsiteUrl = website;

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(WebsiteInvalidText, viewModel.WebsiteError);
        Assert.Null(viewModel.PhoneNumberError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.HasError);
        Assert.Empty(harness.Api.Calls);
        Assert.False(viewModel.IsSaving);
    }

    /// <summary>
    /// Одно начало <c>+7</c> без цифр национальной части — ещё не номер: правка проходит,
    /// а телефон уходит как <c>null</c>, как его понимает веб.
    /// </summary>
    [Fact]
    public async Task SaveAsync_PrefixOnlyPhone_SavesWithoutPhone()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;
        string? saved = null;

        viewModel.Saved += (_, text) => saved = text;
        viewModel.PhoneNumber = "+7";

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(LocationThenContacts, harness.Api.Calls);
        Assert.Null(Assert.Single(harness.Api.ContactRequests).Request.PhoneNumber);
        Assert.Null(viewModel.PhoneNumberError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal("Данные салона сохранены.", saved);
    }

    /// <summary>
    /// Серверный код <c>salon.phoneNumber</c> на контактах встаёт под телефон общим текстом
    /// профиля и создания салона. Адрес к этому моменту уже сохранён, поэтому общая причина
    /// отказа контактов остаётся, как и раньше.
    /// </summary>
    [Fact]
    public async Task SaveAsync_ServerPhoneCode_FillsPhoneFieldError()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        harness.Api.UpdateContacts = (_, _, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.BadRequest, "salon.phoneNumber"));

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(LocationThenContacts, harness.Api.Calls);
        Assert.Equal(PhoneInvalidText, viewModel.PhoneNumberError);
        Assert.Null(viewModel.WebsiteError);
        Assert.Equal(SaveFailedText, viewModel.ErrorMessage);
        Assert.False(viewModel.IsSaving);
    }

    /// <summary>
    /// Серверный код <c>salon.websiteUrl</c> на контактах показывает дословный текст веба из
    /// <c>SALON_FIELD_MESSAGES</c>, а не клиентскую формулировку про начало адреса.
    /// </summary>
    [Fact]
    public async Task SaveAsync_ServerWebsiteCode_FillsWebsiteFieldError()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        harness.Api.UpdateContacts = (_, _, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.BadRequest, "salon.websiteUrl"));

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(LocationThenContacts, harness.Api.Calls);
        Assert.Equal(WebsiteServerInvalidText, viewModel.WebsiteError);
        Assert.Null(viewModel.PhoneNumberError);
        Assert.Equal(SaveFailedText, viewModel.ErrorMessage);
        Assert.False(viewModel.IsSaving);
    }

    /// <summary>
    /// Правка контактного поля снимает только его собственную ошибку: соседнее поле остаётся
    /// помеченным, пока человек не исправит и его.
    /// </summary>
    [Fact]
    public async Task EditingContactField_ClearsOnlyItsOwnError()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.PhoneNumber = "+7 999 12";
        viewModel.WebsiteUrl = "klipp";

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.NotNull(viewModel.PhoneNumberError);
        Assert.NotNull(viewModel.WebsiteError);

        viewModel.PhoneNumber = "+7 999 123-45-67";

        Assert.Null(viewModel.PhoneNumberError);
        Assert.NotNull(viewModel.WebsiteError);

        viewModel.WebsiteUrl = "https://klipp.example";

        Assert.Null(viewModel.WebsiteError);
    }

    /// <summary>
    /// Пределы полей правки — константы домена, включая индекс, который правится только здесь.
    /// </summary>
    [Fact]
    public void MaxLengths_MatchDomainConstants()
    {
        var viewModel = new Harness().ViewModel;

        Assert.Equal(Constants.MAX_SALON_NAME_LENGTH, viewModel.MaxNameLength);
        Assert.Equal(Constants.MAX_SALON_ADDRESS_LENGTH, viewModel.MaxAddressLength);
        Assert.Equal(Constants.MAX_SALON_CITY_LENGTH, viewModel.MaxCityLength);
        Assert.Equal(Constants.MAX_SALON_COUNTRY_LENGTH, viewModel.MaxCountryLength);
        Assert.Equal(Constants.MAX_TIME_ZONE_ID_LENGTH, viewModel.MaxTimeZoneLength);
        Assert.Equal(Constants.MAX_SALON_POSTAL_CODE_LENGTH, viewModel.MaxPostalCodeLength);
        Assert.Equal(WebsiteAddress.MaxLength, viewModel.MaxWebsiteLength);
    }

    /// <summary>
    /// Индекс ровно в предел домена сохраняется без обрезки и без ошибки поля.
    /// </summary>
    [Fact]
    public async Task SaveAsync_PostalCodeAtMaxLength_IsAccepted()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.PostalCode = new string('9', viewModel.MaxPostalCodeLength);

        await viewModel.SaveCommand.ExecuteAsync(null);

        var location = Assert.Single(harness.Api.LocationRequests).Request;

        Assert.Equal(viewModel.MaxPostalCodeLength, location.PostalCode!.Length);
        Assert.Null(viewModel.PostalCodeError);
        Assert.Equal(LocationThenContacts, harness.Api.Calls);
    }

    /// <summary>
    /// Индекс на символ длиннее предела — ошибка под полем, и ни один запрос правки не
    /// уходит: форма не сохраняет адрес наполовину.
    /// </summary>
    [Fact]
    public async Task SaveAsync_PostalCodeOverMaxLength_ShowsFieldErrorWithoutRequest()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.PostalCode = new string('9', viewModel.MaxPostalCodeLength + 1);

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(
            $"Почтовый индекс — не длиннее {viewModel.MaxPostalCodeLength} символов.",
            viewModel.PostalCodeError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.HasError);
        Assert.Empty(harness.Api.Calls);
        Assert.False(viewModel.IsSaving);
    }

    /// <summary>
    /// Значение на символ длиннее предела даёт ошибку своего поля, и ни один запрос не
    /// уходит: длины проверяются до формирования тел <c>PUT</c>. Подсказка города или адреса
    /// и предзаполнение карточкой кладут строку в обход <c>MaxLength</c> поля.
    /// </summary>
    /// <param name="field">Поле, которое выходит за предел.</param>
    [Theory]
    [InlineData("city")]
    [InlineData("address")]
    [InlineData("country")]
    [InlineData("timezone")]
    public async Task SaveAsync_LocationFieldOverMaxLength_ShowsFieldErrorWithoutRequest(
        string field)
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        switch (field)
        {
            case "city":
                viewModel.City = new string('Г', viewModel.MaxCityLength + 1);
                break;
            case "address":
                viewModel.Address = new string('А', viewModel.MaxAddressLength + 1);
                break;
            case "country":
                viewModel.Country = new string('С', viewModel.MaxCountryLength + 1);
                break;
            case "timezone":
                viewModel.SelectedTimeZone = new string('Z', viewModel.MaxTimeZoneLength + 1);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(field));
        }

        await viewModel.SaveCommand.ExecuteAsync(null);

        var expectedError = field switch
        {
            "city" => $"Город — не длиннее {viewModel.MaxCityLength} символов.",
            "address" => $"Адрес — не длиннее {viewModel.MaxAddressLength} символов.",
            "country" => $"Страна — не длиннее {viewModel.MaxCountryLength} символов.",
            "timezone" => $"Часовой пояс — не длиннее {viewModel.MaxTimeZoneLength} символов.",
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var actualError = field switch
        {
            "city" => viewModel.CityError,
            "address" => viewModel.AddressError,
            "country" => viewModel.CountryError,
            "timezone" => viewModel.TimeZoneError,
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var otherErrors = field switch
        {
            "city" => new[] { viewModel.AddressError, viewModel.CountryError, viewModel.TimeZoneError },
            "address" => new[] { viewModel.CityError, viewModel.CountryError, viewModel.TimeZoneError },
            "country" => new[] { viewModel.CityError, viewModel.AddressError, viewModel.TimeZoneError },
            "timezone" => new[] { viewModel.CityError, viewModel.AddressError, viewModel.CountryError },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };

        Assert.Equal(expectedError, actualError);
        Assert.All(otherErrors, error => Assert.Null(error));
        Assert.Null(viewModel.PostalCodeError);
        Assert.Null(viewModel.PhoneNumberError);
        Assert.Null(viewModel.WebsiteError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Empty(harness.Api.Calls);
        Assert.False(viewModel.IsSaving);
    }

    /// <summary>
    /// Строки ровно в предел домена проходят без обрезки: форма отправляет их как есть и не
    /// показывает ошибки поля. Пояс берётся из карточки салона, чтобы он был в списке пикера.
    /// </summary>
    [Fact]
    public async Task SaveAsync_LocationFieldsAtMaxLength_AreAccepted()
    {
        var harness = new Harness(
            Salon(timeZoneId: new string('Z', Constants.MAX_TIME_ZONE_ID_LENGTH)));
        var viewModel = harness.ViewModel;

        viewModel.City = new string('Г', viewModel.MaxCityLength);
        viewModel.Address = new string('А', viewModel.MaxAddressLength);
        viewModel.Country = new string('С', viewModel.MaxCountryLength);

        await viewModel.SaveCommand.ExecuteAsync(null);

        var location = Assert.Single(harness.Api.LocationRequests).Request;

        Assert.Equal(viewModel.MaxCityLength, location.City.Length);
        Assert.Equal(viewModel.MaxAddressLength, location.Address.Length);
        Assert.Equal(viewModel.MaxCountryLength, location.Country.Length);
        Assert.Equal(viewModel.MaxTimeZoneLength, location.TimeZoneId.Length);
        Assert.Null(viewModel.CityError);
        Assert.Null(viewModel.AddressError);
        Assert.Null(viewModel.CountryError);
        Assert.Null(viewModel.TimeZoneError);
        Assert.NotEmpty(harness.Api.Calls);
    }

    [Fact]
    public async Task SaveAsync_LocationFails_DoesNotSendContacts()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;
        string? saved = null;

        viewModel.Saved += (_, text) => saved = text;

        harness.Api.UpdateLocation = (_, _, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.NotFound));

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(LocationOnly, harness.Api.Calls);
        Assert.Empty(harness.Api.ContactRequests);
        Assert.Equal("Салон больше не доступен.", viewModel.ErrorMessage);
        Assert.Null(saved);
        Assert.False(viewModel.IsSaving);
    }

    [Fact]
    public async Task SaveAsync_ContactsFail_ShowsReasonAndKeepsPageOpen()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;
        string? saved = null;

        viewModel.Saved += (_, text) => saved = text;

        harness.Api.UpdateContacts = (_, _, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.Forbidden));

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(LocationThenContacts, harness.Api.Calls);
        Assert.Equal("Нет доступа к салону.", viewModel.ErrorMessage);
        Assert.True(viewModel.HasError);
        Assert.Null(saved);
        Assert.False(viewModel.IsSaving);
    }

    [Fact]
    public async Task SaveAsync_ContactsTransportFailure_ShowsConnectionMessage()
    {
        var harness = new Harness();

        harness.Api.UpdateContacts = (_, _, _) => Task.FromException(
            new HttpRequestException("Connection refused"));

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.IsSaving);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "Сессия истекла — войдите снова.")]
    [InlineData(HttpStatusCode.Forbidden, "Нет доступа к салону.")]
    [InlineData(HttpStatusCode.NotFound, "Салон больше не доступен.")]
    [InlineData(
        HttpStatusCode.TooManyRequests,
        "Слишком много запросов. Подождите минуту и повторите.")]
    [InlineData(HttpStatusCode.InternalServerError, SaveFailedText)]
    public async Task SaveAsync_ServerFailure_ShowsReason(
        HttpStatusCode statusCode,
        string expected)
    {
        var harness = new Harness();

        harness.Api.UpdateLocation = (_, _, _) => Task.FromException(
            BarberCabinetApiError.Create(statusCode));

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(expected, harness.ViewModel.ErrorMessage);
        Assert.Empty(harness.Api.ContactRequests);
    }

    [Fact]
    public async Task SaveAsync_TransportFailure_ShowsConnectionMessage()
    {
        var harness = new Harness();

        harness.Api.UpdateLocation = (_, _, _) => Task.FromException(
            new HttpRequestException("Connection refused"));

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.IsSaving);
    }

    [Fact]
    public async Task SaveAsync_CancelledByPage_IsSilent()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? saved = null;

        viewModel.Saved += (_, text) => saved = text;

        harness.Api.UpdateLocation = async (_, _, cancellationToken) =>
        {
            started.TrySetResult();

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        };

        var run = viewModel.SaveCommand.ExecuteAsync(null);

        await started.Task;

        Assert.True(viewModel.IsSaving);

        viewModel.SaveCommand.Cancel();

        await run;

        Assert.Null(viewModel.ErrorMessage);
        Assert.Null(saved);
        Assert.False(viewModel.IsSaving);
    }

    [Fact]
    public async Task SaveAsync_SecondTapWhileSaving_SendsSingleRequest()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Api.UpdateLocation = async (_, _, cancellationToken) =>
        {
            started.TrySetResult();

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        };

        var run = viewModel.SaveCommand.ExecuteAsync(null);

        await started.Task;

        // Повторный Execute команды Toolkit отменяет предыдущий запуск и вызывает делегат
        // снова; новый вход сразу возвращается по проверке IsSaving, поэтому запрос
        // остаётся ровно один, а отменённый первый завершается молча.
        viewModel.SaveCommand.Execute(null);

        Assert.Single(harness.Api.LocationRequests);
        Assert.Empty(harness.Api.ContactRequests);

        await run;

        Assert.Single(harness.Api.LocationRequests);
        Assert.False(viewModel.IsSaving);
    }

    [Fact]
    public void SaveButtonText_WhileSaving_UsesProgressWord()
    {
        var viewModel = new Harness().ViewModel;

        viewModel.IsSaving = true;

        Assert.Equal("Сохраняем…", viewModel.SaveButtonText);

        viewModel.IsSaving = false;

        Assert.Equal("Сохранить", viewModel.SaveButtonText);
    }

    /// <summary>
    /// Предзаполнение карточкой не запрашивает подсказки и не оставляет открытых списков:
    /// на правке они открываются только набором.
    /// </summary>
    [Fact]
    public async Task Initialize_ClosesSuggestionsWithoutQuerying()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        harness.CityApi.Suggestions = _ => Task.FromResult<IReadOnlyList<CitySuggestionResponse>>(
            [MoscowSuggestion]);
        harness.AddressesApi.Suggestions = (_, _, _) =>
            Task.FromResult<IReadOnlyList<AddressSuggestionResponse>>([Lenina]);

        // Поля очищаются до предзаполнения: иначе Initialize получил бы те же значения,
        // сеттеры не сработали бы, и защита от запросов осталась бы непроверенной.
        viewModel.City = string.Empty;
        viewModel.Address = string.Empty;

        await viewModel.CitySuggestions.QueryAsync("Мо");
        await viewModel.AddressSuggestions.QueryAsync("Ленина", "Москва", "fias-msk");

        Assert.True(viewModel.CitySuggestions.IsVisible);
        Assert.True(viewModel.AddressSuggestions.IsVisible);

        harness.CityApi.Queries.Clear();
        harness.AddressesApi.Calls.Clear();

        viewModel.Initialize(Salon());

        Assert.Empty(harness.CityApi.Queries);
        Assert.Empty(harness.AddressesApi.Calls);
        Assert.False(viewModel.CitySuggestions.IsVisible);
        Assert.False(viewModel.AddressSuggestions.IsVisible);
    }

    /// <summary>
    /// Набранный город запрашивает подсказки, а выбранная строка подставляет город и страну
    /// и запоминает провайдера для адресных подсказок.
    /// </summary>
    [Fact]
    public async Task TypingCity_QueriesSuggestionsAndSelectionFillsCityCountryAndProvider()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.City = "  Москва  ";

        await viewModel.CityQueryCompletion;

        Assert.Equal("Москва", Assert.Single(harness.CityApi.Queries));

        viewModel.UseCitySuggestionCommand.Execute(MoscowSuggestion);

        Assert.Equal("Москва", viewModel.City);
        Assert.Equal("Россия", viewModel.Country);
        Assert.False(viewModel.CitySuggestions.IsVisible);
        Assert.False(viewModel.AddressSuggestions.IsVisible);

        // Выбор не открывает список заново: тот же город уже запомнен подсказками.
        Assert.Single(harness.CityApi.Queries);

        viewModel.Address = "Ленина";

        await viewModel.AddressQueryCompletion;

        var call = Assert.Single(harness.AddressesApi.Calls);

        Assert.Equal("Ленина", call.Query);
        Assert.Equal("Москва", call.City);
        Assert.Equal("fias-msk", call.CityProviderId);
    }

    /// <summary>
    /// Адрес ищется внутри города, а выбранная строка подставляет улицу и почтовый индекс.
    /// </summary>
    [Fact]
    public async Task TypingAddress_QueriesWithCityAndSelectionFillsAddressAndPostalCode()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.Address = "Ленина";

        await viewModel.AddressQueryCompletion;

        var typed = Assert.Single(harness.AddressesApi.Calls);

        Assert.Equal("Ленина", typed.Query);
        Assert.Equal("Екатеринбург", typed.City);
        Assert.Null(typed.CityProviderId);

        viewModel.UseAddressSuggestionCommand.Execute(Lenina);

        Assert.Equal("ул. Ленина, 1", viewModel.Address);
        Assert.Equal("101000", viewModel.PostalCode);
        Assert.False(viewModel.AddressSuggestions.IsVisible);

        // Выбор не запрашивает подсказки заново: подставленное значение уже запомнено.
        Assert.Single(harness.AddressesApi.Calls);
    }

    /// <summary>
    /// Подсказка адреса не трогает сохранённые координаты: страница их не показывает и не
    /// редактирует, поэтому подставленная провайдером точка не должна затирать точку салона.
    /// </summary>
    [Fact]
    public async Task UseAddressSuggestion_KeepsStoredCoordinates()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.UseAddressSuggestionCommand.Execute(Lenina);

        await viewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Api.LocationRequests).Request;

        Assert.Equal(56.8389, request.Latitude);
        Assert.Equal(60.6057, request.Longitude);
    }

    /// <summary>
    /// Ручная правка улицы снимает индекс выбранного дома: он относился к прежней подсказке.
    /// </summary>
    [Fact]
    public async Task ManualAddressEdit_ClearsSuggestedPostalCode()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.UseAddressSuggestionCommand.Execute(Lenina);

        Assert.Equal("101000", viewModel.PostalCode);

        viewModel.Address = "ул. Ленина, 2";

        await viewModel.AddressQueryCompletion;

        Assert.Equal("ул. Ленина, 2", viewModel.Address);
        Assert.Null(viewModel.PostalCode);
    }

    /// <summary>
    /// Смена города снимает адрес и индекс, которые всё ещё равны выбранной подсказке.
    /// </summary>
    [Fact]
    public async Task CityChange_ClearsSuggestedAddressAndPostalCode()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.UseAddressSuggestionCommand.Execute(Lenina);

        Assert.Equal("ул. Ленина, 1", viewModel.Address);
        Assert.Equal("101000", viewModel.PostalCode);

        viewModel.City = "Тверь";

        await viewModel.CityQueryCompletion;

        Assert.Equal(string.Empty, viewModel.Address);
        Assert.Null(viewModel.PostalCode);
    }

    /// <summary>
    /// Без города подсказки адреса не запрашиваются, но поле остаётся доступным и объясняет,
    /// чего не хватает: в вебе выключаются только подсказки, а не ввод.
    /// </summary>
    [Fact]
    public async Task TypingAddress_WithoutCity_ClosesSuggestionsAndShowsHint()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        harness.AddressesApi.Suggestions = (_, _, _) =>
            Task.FromResult<IReadOnlyList<AddressSuggestionResponse>>([Lenina]);

        viewModel.City = string.Empty;

        await viewModel.CityQueryCompletion;

        viewModel.Address = "Ленина";

        await viewModel.AddressQueryCompletion;

        Assert.Empty(harness.AddressesApi.Calls);
        Assert.False(viewModel.AddressSuggestions.IsVisible);
        Assert.Equal("Сначала выберите город.", viewModel.AddressHint);
        Assert.Equal("Ленина", viewModel.Address);

        viewModel.City = "Москва";

        Assert.Equal(string.Empty, viewModel.AddressHint);
    }

    /// <summary>
    /// Сохранённые часы салона: будни 10:00–20:00, выходные — суббота и воскресенье.
    /// </summary>
    /// <returns>Семь дней недельного шаблона.</returns>
    private static IReadOnlyList<BarberScheduleDayResponse> HoursWeek() =>
    [
        new(DayOfWeek.Monday, false, new TimeOnly(10, 0), new TimeOnly(20, 0)),
        new(DayOfWeek.Tuesday, false, new TimeOnly(10, 0), new TimeOnly(20, 0)),
        new(DayOfWeek.Wednesday, false, new TimeOnly(10, 0), new TimeOnly(20, 0)),
        new(DayOfWeek.Thursday, false, new TimeOnly(10, 0), new TimeOnly(20, 0)),
        new(DayOfWeek.Friday, false, new TimeOnly(10, 0), new TimeOnly(20, 0)),
        new(DayOfWeek.Saturday, true, TimeOnly.MinValue, TimeOnly.MinValue),
        new(DayOfWeek.Sunday, true, TimeOnly.MinValue, TimeOnly.MinValue),
    ];

    /// <summary>
    /// Салона из ответа «Мои салоны»: по умолчанию — полный набор полей в Екатеринбурге.
    /// </summary>
    /// <param name="timeZoneId">Пояс салона.</param>
    /// <param name="latitude">Широта.</param>
    /// <param name="longitude">Долгота.</param>
    /// <param name="phoneNumber">Телефон; <c>null</c> — не указан.</param>
    /// <param name="websiteUrl">Сайт; <c>null</c> — не указан.</param>
    /// <param name="postalCode">Почтовый индекс; <c>null</c> — не указан.</param>
    /// <param name="kind">Вид места приёма.</param>
    /// <param name="isListed">Место показано в каталоге.</param>
    /// <param name="canEdit">Салон принадлежит текущему аккаунту.</param>
    /// <returns>Строка списка «Мои салоны».</returns>
    private static BarberSalonItem Salon(
        string timeZoneId = "Europe/Moscow",
        double latitude = 56.8389,
        double longitude = 60.6057,
        string? phoneNumber = "+7 999 123-45-67",
        string? websiteUrl = "https://klipp.example",
        string? postalCode = "620000",
        PlaceKind kind = PlaceKind.Salon,
        bool isListed = true,
        bool canEdit = false) =>
        new(new BarberSalonSummaryResponse(
            BarberCabinetFixtures.SalonId,
            "Klipp",
            "Екатеринбург",
            "Ленина, 10",
            timeZoneId,
            true,
            "Россия",
            postalCode,
            latitude,
            longitude,
            phoneNumber,
            websiteUrl,
            BarberCabinetFixtures.CustomerId,
            SalonModerationStatus.Active,
            null,
            kind,
            isListed),
            canEdit);

    /// <summary>
    /// Собранная форма: подменённые клиенты, подсказки без паузы и карточка салона.
    /// </summary>
    private sealed class Harness
    {
        public Harness(BarberSalonItem? salon = null)
        {
            CitySuggestions = new CitySuggestions(
                CityApi,
                static (_, _) => Task.CompletedTask);
            AddressSuggestions = new AddressSuggestions(
                AddressesApi,
                static (_, _) => Task.CompletedTask);
            ViewModel = new BarberSalonEditViewModel(
                Api,
                CitySuggestions,
                AddressSuggestions);

            ViewModel.Initialize(salon ?? Salon());
        }

        public FakeSalonsApi Api { get; } = new();

        public FakeCitySearchApi CityApi { get; } = new();

        public FakeAddressesApi AddressesApi { get; } = new();

        public CitySuggestions CitySuggestions { get; }

        public AddressSuggestions AddressSuggestions { get; }

        public BarberSalonEditViewModel ViewModel { get; }
    }

    /// <summary>
    /// Подменённый клиент салонов: запоминает порядок вызовов и тела запросов, отдаёт
    /// заданные ответы.
    /// </summary>
    /// <remarks>
    /// Методы состава салона честно падают: правка их не вызывает, и если вызов появится,
    /// тест скажет об этом, а не вернёт пустоту.
    /// </remarks>
    private sealed class FakeSalonsApi : ISalonsApi
    {
        public Func<Guid, UpdateSalonLocationRequest, CancellationToken, Task> UpdateLocation { get; set; } =
            static (_, _, _) => Task.CompletedTask;

        public Func<Guid, UpdateSalonContactInfoRequest, CancellationToken, Task> UpdateContacts { get; set; } =
            static (_, _, _) => Task.CompletedTask;

        public Func<Guid, CancellationToken, Task<IReadOnlyList<BarberScheduleDayResponse>>> WorkingHours { get; set; } =
            static (_, _) => Task.FromResult<IReadOnlyList<BarberScheduleDayResponse>>([]);

        public Func<
            Guid,
            UpdateSalonWorkingHoursRequest,
            CancellationToken,
            Task<IReadOnlyList<SalonHoursViolationResponse>>> UpdateWorkingHours { get; set; } =
            static (_, _, _) => Task.FromResult<IReadOnlyList<SalonHoursViolationResponse>>([]);

        public Func<Guid, CancellationToken, Task> ClearWorkingHours { get; set; } =
            static (_, _) => Task.CompletedTask;

        public List<string> Calls { get; } = [];

        public List<(Guid SalonId, UpdateSalonLocationRequest Request)> LocationRequests { get; } = [];

        public List<(Guid SalonId, UpdateSalonContactInfoRequest Request)> ContactRequests { get; } = [];

        public List<Guid> WorkingHoursRequests { get; } = [];

        public List<(Guid SalonId, UpdateSalonWorkingHoursRequest Request)> WorkingHoursUpdates { get; } = [];

        public List<Guid> WorkingHoursClears { get; } = [];

        public async Task UpdateLocationAsync(
            Guid salonId,
            UpdateSalonLocationRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls.Add("location");
            LocationRequests.Add((salonId, request));

            await UpdateLocation(salonId, request, cancellationToken);
        }

        public async Task UpdateContactInfoAsync(
            Guid salonId,
            UpdateSalonContactInfoRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls.Add("contacts");
            ContactRequests.Add((salonId, request));

            await UpdateContacts(salonId, request, cancellationToken);
        }

        public async Task<IReadOnlyList<BarberScheduleDayResponse>> GetWorkingHoursAsync(
            Guid salonId,
            CancellationToken cancellationToken = default)
        {
            WorkingHoursRequests.Add(salonId);

            return await WorkingHours(salonId, cancellationToken);
        }

        public async Task<IReadOnlyList<SalonHoursViolationResponse>> UpdateWorkingHoursAsync(
            Guid salonId,
            UpdateSalonWorkingHoursRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls.Add("hours");
            WorkingHoursUpdates.Add((salonId, request));

            return await UpdateWorkingHours(salonId, request, cancellationToken);
        }

        public async Task ClearWorkingHoursAsync(
            Guid salonId,
            CancellationToken cancellationToken = default)
        {
            Calls.Add("clear-hours");
            WorkingHoursClears.Add(salonId);

            await ClearWorkingHours(salonId, cancellationToken);
        }

        public Task<Guid> CreateOwnAsync(
            BarberSearch.Contracts.Salons.CreateSalon.CreateSalonRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Правка не создаёт салон.");

        public Task<IReadOnlyList<SalonBarberResponse>> GetBarbersAsync(
            Guid salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Правка не читает состав салона.");

        public Task<IReadOnlyList<SalonBarberResponse>> SearchBarberCandidatesAsync(
            Guid salonId,
            string? search,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Правка не ищет мастеров.");

        public Task AddBarberAsync(
            Guid salonId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Правка не прикрепляет мастеров.");

        public Task AddBarberByEmailAsync(
            Guid salonId,
            string email,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Правка не добавляет мастеров по email.");

        public Task RemoveBarberAsync(
            Guid salonId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Правка не открепляет мастеров.");
    }

    /// <summary>
    /// Подменённые подсказки адреса: запоминают параметры и отдают заданный ответ.
    /// </summary>
    private sealed class FakeAddressesApi : IAddressesApi
    {
        public Func<string, string?, string?, Task<IReadOnlyList<AddressSuggestionResponse>>> Suggestions { get; set; } =
            static (_, _, _) => Task.FromResult<IReadOnlyList<AddressSuggestionResponse>>([]);

        public List<AddressCall> Calls { get; } = [];

        public Task<IReadOnlyList<AddressSuggestionResponse>> GetAddressSuggestionsAsync(
            string query,
            string? city,
            string? cityProviderId,
            CancellationToken cancellationToken = default)
        {
            Calls.Add(new AddressCall(query, city, cityProviderId));

            return Suggestions(query, city, cityProviderId);
        }
    }

    /// <summary>
    /// Запрос подсказок адреса, ушедший в подменённый клиент.
    /// </summary>
    /// <param name="Query">Строка запроса.</param>
    /// <param name="City">Свободный текст города.</param>
    /// <param name="CityProviderId">Провайдерский токен города.</param>
    private sealed record AddressCall(string Query, string? City, string? CityProviderId);

    /// <summary>
    /// Подменённое публичное API: правка использует только подсказки города.
    /// </summary>
    /// <remarks>
    /// Остальные чтения честно падают: если форма внезапно начнёт их звать, тест скажет об
    /// этом, а не вернёт пустоту.
    /// </remarks>
    private sealed class FakeCitySearchApi : IBarberSearchApi
    {
        public Func<string, Task<IReadOnlyList<CitySuggestionResponse>>> Suggestions { get; set; } =
            static _ => Task.FromResult<IReadOnlyList<CitySuggestionResponse>>([]);

        public List<string> Queries { get; } = [];

        public Task<IReadOnlyList<CitySuggestionResponse>> GetCitySuggestionsAsync(
            string query,
            CancellationToken cancellationToken = default)
        {
            Queries.Add(query);

            return Suggestions(query);
        }

        public Task<PagedResponse<BarberSearchItemResponse>> SearchBarbersAsync(
            BarberSearchFilters filters,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Правка салона не ищет мастеров.");

        public Task<IReadOnlyList<SpecializationResponse>> GetSpecializationsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Правка салона не читает справочники.");

        public Task<IReadOnlyList<HairServiceResponse>> GetHairServicesAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Правка салона не читает справочники.");

        public Task<BarberProfileResponse> GetBarberProfileAsync(
            Guid id,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Правка салона не читает карточки.");

        public Task<BarberSlotsResponse> GetSlotsAsync(
            Guid barberProfileId,
            DateOnly slotDate,
            Guid? hairServiceId,
            Guid? salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Правка салона не читает слоты.");

        public Task<PagedResponse<ReviewResponse>> GetReviewsAsync(
            Guid barberProfileId,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Правка салона не читает отзывы.");

        public Task<IReadOnlyList<SalonDirectoryItemResponse>> SearchSalonsAsync(
            string? city,
            string? search,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Правка салона не читает каталог.");
    }
}
