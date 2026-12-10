using System.Net;
using BarberSearch.Contracts.Addresses.SuggestAddresses;
using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.HairServices.GetHairServices;
using BarberSearch.Contracts.Reviews.GetReviews;
using BarberSearch.Contracts.Salons.CreateSalon;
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
using DomainPhoneNumber = BarberSearch.Domain.Common.ValueObjects.PhoneNumber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки формы «Создать салон»: начальное состояние, тип места и каталог, проверки полей,
/// тело запроса, подсказки города и адреса и тексты отказов.
/// </summary>
/// <remarks>
/// Подсказки собраны без паузы и без сети: пауза приходит делегатом, а клиенты подменены,
/// поэтому тест идёт синхронно и не зависит от таймеров. Записи не повторяются, поэтому
/// каждый отказ проверяется одним вызовом.
/// </remarks>
public sealed class BarberSalonCreateViewModelTests
{
    private const string ListingHintText =
        "Скрытое место не попадает в каталог и не требует проверки, но остаётся доступным для записи с вашей карточки.";

    private static readonly Guid CreatedSalonId = Guid.Parse("9e100000-0000-4000-8000-0000000000e9");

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

    [Fact]
    public void Constructor_Defaults_ShowsSalonWithDeviceTimeZone()
    {
        var viewModel = new Harness().ViewModel;

        Assert.Equal(5, viewModel.KindOptions.Count);
        Assert.Same(viewModel.KindOptions[0], viewModel.SelectedKindOption);
        Assert.Equal(PlaceKind.Salon, viewModel.SelectedKindOption.Kind);
        Assert.Equal("Салон", viewModel.SelectedKindOption.Label);
        Assert.Equal("место со штатом мастеров", viewModel.SelectedKindOption.Hint);
        Assert.True(viewModel.KindOptions[0].IsSelected);
        Assert.All(viewModel.KindOptions.Skip(1), option => Assert.False(option.IsSelected));
        Assert.True(viewModel.IsListed);
        Assert.False(viewModel.CanToggleListing);
        Assert.Equal("Отправить на проверку", viewModel.SubmitText);
        Assert.True(viewModel.CanSubmit);
        Assert.Equal(ListingHintText, viewModel.ListingHint);
        Assert.Equal(string.Empty, viewModel.Name);
        Assert.Equal(string.Empty, viewModel.Address);
        Assert.Equal(string.Empty, viewModel.City);
        Assert.Equal(string.Empty, viewModel.Country);
        Assert.Equal(string.Empty, viewModel.Latitude);
        Assert.Equal(string.Empty, viewModel.Longitude);
        Assert.Equal(string.Empty, viewModel.PhoneNumber);
        Assert.Equal(string.Empty, viewModel.WebsiteUrl);
        Assert.Null(viewModel.FormError);
        Assert.False(viewModel.IsSaving);
        Assert.Null(viewModel.NameError);
        Assert.Null(viewModel.AddressError);
        Assert.Null(viewModel.CityError);
        Assert.Null(viewModel.CountryError);
        Assert.Null(viewModel.TimeZoneError);
        Assert.Null(viewModel.LatitudeError);
        Assert.Null(viewModel.LongitudeError);
        Assert.Null(viewModel.PhoneNumberError);
        Assert.Null(viewModel.WebsiteError);
        Assert.Null(viewModel.IsListedError);
        Assert.False(viewModel.CanEnterAddress);
        Assert.Equal("Сначала выберите город.", viewModel.AddressHint);

        var device = TimeZoneInfo.Local.Id;

        Assert.Equal(
            string.IsNullOrWhiteSpace(device) ? "Europe/Moscow" : device.Trim(),
            viewModel.TimeZones[0]);
        Assert.Equal(viewModel.TimeZones[0], viewModel.TimeZoneId);
    }

    [Fact]
    public void KindOptions_FollowWebOrderAndWording()
    {
        var options = new Harness().ViewModel.KindOptions;

        Assert.Equal(
            [PlaceKind.Salon, PlaceKind.RentalStudio, PlaceKind.SoloStudio, PlaceKind.Home, PlaceKind.Mobile],
            options.Select(option => option.Kind));
        Assert.Equal(
            ["Салон", "Студия", "Кабинет", "На дому", "Выезд"],
            options.Select(option => option.Label));
        Assert.Equal(
            [
                "место со штатом мастеров",
                "сдаёт кресла другим барберам",
                "принимаете только вы",
                "адрес виден в карточке",
                "приезжаете к клиенту",
            ],
            options.Select(option => option.Hint));
    }

    /// <summary>
    /// Проверяет, что группа «Тип заведения» повторяет веб: четыре формата в том же порядке,
    /// дословные подписи и подсказки, первый вариант выбран, остальные — нет.
    /// </summary>
    [Fact]
    public void Constructor_TypeOptions_FollowWebOrderAndWording()
    {
        var viewModel = new Harness().ViewModel;

        Assert.Equal(
            [
                SalonType.Barbershop,
                SalonType.HairdressingSalon,
                SalonType.ColorStudio,
                SalonType.BeautySalon,
            ],
            viewModel.TypeOptions.Select(option => option.Type));
        Assert.Equal(
            ["Барбершоп", "Парикмахерская", "Студия колористики", "Салон красоты"],
            viewModel.TypeOptions.Select(option => option.Label));
        Assert.Equal(
            [
                "Стрижки и борода, мужской формат.",
                "Классические стрижки, укладка и уход.",
                "Окрашивание, блонд и тонирование.",
                "Волосы, ногти и косметология в одном месте.",
            ],
            viewModel.TypeOptions.Select(option => option.Hint));
        Assert.Same(viewModel.TypeOptions[0], viewModel.SelectedTypeOption);
        Assert.True(viewModel.TypeOptions[0].IsSelected);
        Assert.All(viewModel.TypeOptions.Skip(1), option => Assert.False(option.IsSelected));
    }

    /// <summary>
    /// Проверяет, что выбор формата заведения отмечает ровно одну карточку и не трогает
    /// вид места с флагом каталога: формат ортогонален устройству приёма и видимости.
    /// </summary>
    [Fact]
    public void SelectingType_MarksExactlyOneCardWithoutTouchingKindOrListing()
    {
        var viewModel = new Harness().ViewModel;

        SelectKind(viewModel, PlaceKind.SoloStudio);

        var kind = viewModel.SelectedKindOption;

        Assert.False(viewModel.IsListed);

        SelectType(viewModel, SalonType.HairdressingSalon);

        Assert.True(
            viewModel.TypeOptions
                .Single(option => option.Type == SalonType.HairdressingSalon)
                .IsSelected);
        Assert.Single(viewModel.TypeOptions, option => option.IsSelected);
        Assert.All(
            viewModel.TypeOptions.Where(option => option.Type != SalonType.HairdressingSalon),
            option => Assert.False(option.IsSelected));
        Assert.Same(kind, viewModel.SelectedKindOption);
        Assert.Equal(PlaceKind.SoloStudio, viewModel.SelectedKindOption.Kind);
        Assert.False(viewModel.IsListed);
    }

    [Fact]
    public void SelectingKind_MarksExactlyOneRadioCard()
    {
        var viewModel = new Harness().ViewModel;

        Assert.True(viewModel.KindOptions[0].IsSelected);
        Assert.All(viewModel.KindOptions.Skip(1), option => Assert.False(option.IsSelected));

        SelectKind(viewModel, PlaceKind.Home);

        Assert.True(
            viewModel.KindOptions.Single(option => option.Kind == PlaceKind.Home).IsSelected);
        Assert.Single(viewModel.KindOptions, option => option.IsSelected);
        Assert.All(
            viewModel.KindOptions.Where(option => option.Kind != PlaceKind.Home),
            option => Assert.False(option.IsSelected));
    }

    [Fact]
    public void KindHelpers_RepeatWebRules()
    {
        Assert.True(BarberSalonKindOption.DefaultIsListed(PlaceKind.Salon));
        Assert.True(BarberSalonKindOption.DefaultIsListed(PlaceKind.RentalStudio));
        Assert.False(BarberSalonKindOption.DefaultIsListed(PlaceKind.SoloStudio));
        Assert.False(BarberSalonKindOption.DefaultIsListed(PlaceKind.Home));
        Assert.False(BarberSalonKindOption.DefaultIsListed(PlaceKind.Mobile));

        Assert.True(BarberSalonKindOption.IsListedAllowed(PlaceKind.Salon));
        Assert.True(BarberSalonKindOption.IsListedAllowed(PlaceKind.RentalStudio));
        Assert.True(BarberSalonKindOption.IsListedAllowed(PlaceKind.SoloStudio));
        Assert.False(BarberSalonKindOption.IsListedAllowed(PlaceKind.Home));
        Assert.False(BarberSalonKindOption.IsListedAllowed(PlaceKind.Mobile));
    }

    [Fact]
    public void SelectedKind_SoloStudio_AllowsToggleAndDefaultsHidden()
    {
        var viewModel = new Harness().ViewModel;

        SelectKind(viewModel, PlaceKind.SoloStudio);

        Assert.False(viewModel.IsListed);
        Assert.True(viewModel.CanToggleListing);
        Assert.Equal("принимаете только вы", viewModel.SelectedKindOption.Hint);
        Assert.Equal("Создать место", viewModel.SubmitText);

        viewModel.IsListed = true;

        Assert.Equal("Отправить на проверку", viewModel.SubmitText);
    }

    [Fact]
    public void SelectedKind_Home_ForcesHiddenAndDisablesToggle()
    {
        var viewModel = new Harness().ViewModel;

        SelectKind(viewModel, PlaceKind.Home);

        Assert.False(viewModel.IsListed);
        Assert.False(viewModel.CanToggleListing);
        Assert.Equal("адрес виден в карточке", viewModel.SelectedKindOption.Hint);
        Assert.Equal("Создать место", viewModel.SubmitText);
    }

    [Fact]
    public void SelectedKind_SalonAndRentalStudio_ForceListed()
    {
        var viewModel = new Harness().ViewModel;

        SelectKind(viewModel, PlaceKind.SoloStudio);
        viewModel.IsListed = true;

        SelectKind(viewModel, PlaceKind.RentalStudio);

        Assert.True(viewModel.IsListed);
        Assert.False(viewModel.CanToggleListing);

        viewModel.IsListed = false;

        SelectKind(viewModel, PlaceKind.Salon);

        Assert.True(viewModel.IsListed);
        Assert.False(viewModel.CanToggleListing);
    }

    [Fact]
    public void SubmitText_WhileSaving_UsesProgressWord()
    {
        var viewModel = new Harness().ViewModel;

        viewModel.IsSaving = true;

        Assert.Equal("Отправляем…", viewModel.SubmitText);
        Assert.False(viewModel.CanSubmit);

        viewModel.IsListed = false;

        Assert.Equal("Создаём…", viewModel.SubmitText);

        viewModel.IsSaving = false;

        Assert.Equal("Создать место", viewModel.SubmitText);
        Assert.True(viewModel.CanSubmit);
    }

    [Fact]
    public async Task SubmitAsync_EmptyForm_ShowsEveryRequiredErrorWithoutRequest()
    {
        var harness = new Harness();

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.Equal("Введите название.", viewModel.NameError);
        Assert.Equal("Введите адрес.", viewModel.AddressError);
        Assert.Equal("Введите город.", viewModel.CityError);
        Assert.Equal("Введите страну.", viewModel.CountryError);
        Assert.Null(viewModel.TimeZoneError);
        Assert.Equal("От -90 до 90.", viewModel.LatitudeError);
        Assert.Equal("От -180 до 180.", viewModel.LongitudeError);
        Assert.Null(viewModel.PhoneNumberError);
        Assert.Null(viewModel.WebsiteError);
        Assert.Null(viewModel.FormError);
        Assert.Empty(harness.Salons.Requests);
        Assert.False(viewModel.IsSaving);
    }

    [Fact]
    public async Task SubmitAsync_EmptyTimeZone_ShowsTimeZoneError()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.ViewModel.TimeZoneId = string.Empty;

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal("Выберите часовой пояс из списка.", harness.ViewModel.TimeZoneError);
        Assert.Empty(harness.Salons.Requests);
    }

    [Theory]
    [InlineData("91", "37.6173", "От -90 до 90.", null)]
    [InlineData("abc", "37.6173", "От -90 до 90.", null)]
    [InlineData("", "37.6173", "От -90 до 90.", null)]
    [InlineData("55.7558", "-181", null, "От -180 до 180.")]
    [InlineData("55.7558", "", null, "От -180 до 180.")]
    public async Task SubmitAsync_InvalidCoordinates_ShowsRangeError(
        string latitude,
        string longitude,
        string? expectedLatitudeError,
        string? expectedLongitudeError)
    {
        var harness = new Harness();

        harness.FillValid();
        harness.ViewModel.Latitude = latitude;
        harness.ViewModel.Longitude = longitude;

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(expectedLatitudeError, harness.ViewModel.LatitudeError);
        Assert.Equal(expectedLongitudeError, harness.ViewModel.LongitudeError);
        Assert.Empty(harness.Salons.Requests);
    }

    [Fact]
    public async Task SubmitAsync_CommaCoordinates_AreAcceptedAsDecimalSeparator()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.ViewModel.Latitude = "55,7558";
        harness.ViewModel.Longitude = "37,6173";

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Salons.Requests);

        Assert.Equal(55.7558, request.Latitude);
        Assert.Equal(37.6173, request.Longitude);
        Assert.Null(harness.ViewModel.LatitudeError);
        Assert.Null(harness.ViewModel.LongitudeError);
    }

    [Theory]
    [InlineData("example")]
    [InlineData(".ru")]
    [InlineData("example.c")]
    [InlineData("ftp://example.ru")]
    [InlineData("example .ru")]
    public async Task SubmitAsync_WebsiteWithoutDomainZone_ShowsWebsiteError(string website)
    {
        var harness = new Harness();

        harness.FillValid();
        harness.ViewModel.WebsiteUrl = website;

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Укажите сайт с доменной зоной, например example.ru.",
            harness.ViewModel.WebsiteError);
        Assert.Empty(harness.Salons.Requests);
    }

    [Fact]
    public async Task SubmitAsync_TooLongWebsite_ShowsWebsiteError()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.ViewModel.WebsiteUrl = string.Concat("https://", new string('a', 2050));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Укажите сайт с доменной зоной, например example.ru.",
            harness.ViewModel.WebsiteError);
        Assert.Empty(harness.Salons.Requests);
    }

    [Theory]
    [InlineData("example.ru", "https://example.ru")]
    [InlineData("https://example.ru", "https://example.ru")]
    [InlineData("  example.ru  ", "https://example.ru")]
    public async Task SubmitAsync_WebsiteWithoutScheme_IsAcceptedAndSentWithHttps(
        string website,
        string expected)
    {
        var harness = new Harness();

        harness.FillValid();
        harness.ViewModel.WebsiteUrl = website;

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Null(harness.ViewModel.WebsiteError);
        Assert.Equal(expected, Assert.Single(harness.Salons.Requests).WebsiteUrl);
    }

    [Fact]
    public async Task SubmitAsync_ValidWebsite_IsSentTrimmed()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.ViewModel.WebsiteUrl = "  https://example.com  ";

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Null(harness.ViewModel.WebsiteError);
        Assert.Equal("https://example.com", Assert.Single(harness.Salons.Requests).WebsiteUrl);
    }

    [Fact]
    public async Task SubmitAsync_TooLongPhone_ShowsPhoneError()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.ViewModel.PhoneNumber = string.Concat("+7", new string('9', 31));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal("Не длиннее 32 символов.", harness.ViewModel.PhoneNumberError);
        Assert.Empty(harness.Salons.Requests);
    }

    /// <summary>
    /// Пределы полей — константы домена, а не числа формы: расхождение с колонками сервера
    /// должно падать здесь, а не отказом после отправки.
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
        Assert.Equal(DomainPhoneNumber.MAX_INPUT_LENGTH, BarberSalonCreateViewModel.MaxPhoneLength);
        Assert.Equal(WebsiteAddress.MaxLength, viewModel.MaxWebsiteLength);
    }

    /// <summary>
    /// Строка ровно в предел домена проходит: форма не режет ввод раньше колонки.
    /// </summary>
    [Fact]
    public async Task SubmitAsync_FieldsAtMaxLength_AreAccepted()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        harness.FillValid();
        viewModel.Name = new string('Н', viewModel.MaxNameLength);
        viewModel.Address = new string('А', viewModel.MaxAddressLength);
        viewModel.City = new string('Г', viewModel.MaxCityLength);
        viewModel.Country = new string('С', viewModel.MaxCountryLength);
        viewModel.TimeZoneId = new string('Z', viewModel.MaxTimeZoneLength);

        await viewModel.SubmitCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Salons.Requests);

        Assert.Equal(viewModel.MaxNameLength, request.Name.Length);
        Assert.Equal(viewModel.MaxAddressLength, request.Address.Length);
        Assert.Equal(viewModel.MaxCityLength, request.City.Length);
        Assert.Equal(viewModel.MaxCountryLength, request.Country.Length);
        Assert.Equal(viewModel.MaxTimeZoneLength, request.TimeZoneId.Length);
        Assert.Null(viewModel.NameError);
        Assert.Null(viewModel.AddressError);
        Assert.Null(viewModel.CityError);
        Assert.Null(viewModel.CountryError);
        Assert.Null(viewModel.TimeZoneError);
    }

    /// <summary>
    /// Строка на символ длиннее предела даёт ошибку своего поля и не отправляет форму:
    /// молчаливой обрезки нет.
    /// </summary>
    /// <param name="field">Поле, которое выходит за предел.</param>
    [Theory]
    [InlineData("name")]
    [InlineData("address")]
    [InlineData("city")]
    [InlineData("country")]
    [InlineData("timezone")]
    public async Task SubmitAsync_FieldOverMaxLength_ShowsFieldErrorWithoutRequest(string field)
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        harness.FillValid();

        switch (field)
        {
            case "name":
                viewModel.Name = new string('Н', viewModel.MaxNameLength + 1);
                break;
            case "address":
                viewModel.Address = new string('А', viewModel.MaxAddressLength + 1);
                break;
            case "city":
                viewModel.City = new string('Г', viewModel.MaxCityLength + 1);
                break;
            case "country":
                viewModel.Country = new string('С', viewModel.MaxCountryLength + 1);
                break;
            case "timezone":
                viewModel.TimeZoneId = new string('Z', viewModel.MaxTimeZoneLength + 1);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(field));
        }

        await viewModel.SubmitCommand.ExecuteAsync(null);

        var expectedError = field switch
        {
            "name" => $"Название — не длиннее {viewModel.MaxNameLength} символов.",
            "address" => $"Адрес — не длиннее {viewModel.MaxAddressLength} символов.",
            "city" => $"Город — не длиннее {viewModel.MaxCityLength} символов.",
            "country" => $"Страна — не длиннее {viewModel.MaxCountryLength} символов.",
            "timezone" => $"Часовой пояс — не длиннее {viewModel.MaxTimeZoneLength} символов.",
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var actualError = field switch
        {
            "name" => viewModel.NameError,
            "address" => viewModel.AddressError,
            "city" => viewModel.CityError,
            "country" => viewModel.CountryError,
            "timezone" => viewModel.TimeZoneError,
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };

        Assert.Equal(expectedError, actualError);
        Assert.Empty(harness.Salons.Requests);
        Assert.False(viewModel.IsSaving);
    }

    [Fact]
    public async Task SubmitAsync_IncompletePhone_ShowsTypoError()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.ViewModel.PhoneNumber = "+7999123456";

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Похоже, в номере опечатка. Нужен российский мобильный номер, например +7 900 000-00-00.",
            harness.ViewModel.PhoneNumberError);
        Assert.Null(harness.ViewModel.FormError);
        Assert.Empty(harness.Salons.Requests);
    }

    [Fact]
    public async Task SubmitAsync_ValidPhone_IsAccepted()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.ViewModel.PhoneNumber = "+7 999 123-45-67";

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Null(harness.ViewModel.PhoneNumberError);
        Assert.Equal("+7 999 123-45-67", Assert.Single(harness.Salons.Requests).PhoneNumber);
    }

    [Fact]
    public async Task SubmitAsync_PrefixOnlyPhone_SendsNoPhone()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.ViewModel.PhoneNumber = "+7";

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Null(harness.ViewModel.PhoneNumberError);
        Assert.Null(Assert.Single(harness.Salons.Requests).PhoneNumber);
    }

    [Fact]
    public void TypingNationalPhone_AddsCountryCode()
    {
        var viewModel = new Harness().ViewModel;

        viewModel.PhoneNumber = "9991234567";

        Assert.Equal("+79991234567", viewModel.PhoneNumber);
    }

    [Fact]
    public async Task SubmitAsync_ServerPhoneCode_FillsPhoneError()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.Salons.Create = (_, _) => Task.FromException<Guid>(
            BarberCabinetApiError.Create(HttpStatusCode.BadRequest, "salon.phoneNumber"));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Похоже, в номере опечатка. Нужен российский мобильный номер, например +7 900 000-00-00.",
            harness.ViewModel.PhoneNumberError);
        Assert.Null(harness.ViewModel.FormError);
    }

    [Fact]
    public async Task FieldChange_ClearsOnlyItsOwnError()
    {
        var harness = new Harness();

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.NotNull(harness.ViewModel.NameError);
        Assert.NotNull(harness.ViewModel.CityError);

        harness.ViewModel.Name = "Hairo";

        Assert.Null(harness.ViewModel.NameError);
        Assert.NotNull(harness.ViewModel.CityError);
    }

    [Fact]
    public async Task SubmitAsync_EmptyOptionalFields_SendsNulls()
    {
        var harness = new Harness();

        harness.FillValid();

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Salons.Requests);

        Assert.Null(request.PostalCode);
        Assert.Null(request.PhoneNumber);
        Assert.Null(request.WebsiteUrl);
    }

    [Fact]
    public async Task SubmitAsync_Payload_TrimsFieldsAndMapsKindAndListing()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.ViewModel.Name = "  Hairo  ";
        harness.ViewModel.City = "  Москва  ";
        harness.ViewModel.Address = "  Ленина, 1  ";
        harness.ViewModel.Country = "  Россия  ";
        harness.ViewModel.TimeZoneId = "  Europe/Moscow  ";
        harness.ViewModel.PhoneNumber = "  +7 999 000-00-00  ";
        harness.ViewModel.WebsiteUrl = "  https://example.com  ";

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Salons.Requests);

        Assert.Equal("Hairo", request.Name);
        Assert.Equal("Москва", request.City);
        Assert.Equal("Ленина, 1", request.Address);
        Assert.Equal("Россия", request.Country);
        Assert.Equal("Europe/Moscow", request.TimeZoneId);
        Assert.Equal("+7 999 000-00-00", request.PhoneNumber);
        Assert.Equal("https://example.com", request.WebsiteUrl);
        Assert.Equal(PlaceKind.Salon, request.Kind);
        Assert.True(request.IsListed);
    }

    /// <summary>
    /// Проверяет, что без выбора формата в запрос уходит серверный дефолт — «Барбершоп».
    /// </summary>
    [Fact]
    public async Task SubmitAsync_DefaultType_SendsBarbershop()
    {
        var harness = new Harness();

        harness.FillValid();

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(SalonType.Barbershop, Assert.Single(harness.Salons.Requests).Type);
    }

    /// <summary>
    /// Проверяет, что выбранный формат уходит в запрос и не подменяет вид места и флаг каталога.
    /// </summary>
    [Fact]
    public async Task SubmitAsync_ChosenType_SendsItInRequest()
    {
        var harness = new Harness();

        SelectType(harness.ViewModel, SalonType.HairdressingSalon);
        SelectKind(harness.ViewModel, PlaceKind.Salon);
        harness.FillValid();
        harness.ViewModel.IsListed = true;

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Salons.Requests);

        Assert.Equal(SalonType.HairdressingSalon, request.Type);
        Assert.Equal(PlaceKind.Salon, request.Kind);
        Assert.True(request.IsListed);
    }

    [Fact]
    public async Task SubmitAsync_SalonKind_ForcesListingEvenWhenFlagWasCleared()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.ViewModel.IsListed = false;

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.True(Assert.Single(harness.Salons.Requests).IsListed);
        Assert.Null(harness.ViewModel.IsListedError);
    }

    [Fact]
    public async Task SubmitAsync_HomeKind_ForcesHiddenEvenWhenFlagWasSet()
    {
        var harness = new Harness();

        SelectKind(harness.ViewModel, PlaceKind.Home);
        harness.FillValid();
        harness.ViewModel.IsListed = true;

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Salons.Requests);

        Assert.Equal(PlaceKind.Home, request.Kind);
        Assert.False(request.IsListed);
    }

    [Fact]
    public async Task SubmitAsync_HiddenSoloStudio_RaisesCreatedMessage()
    {
        var harness = new Harness();
        string? message = null;

        harness.ViewModel.Saved += (_, text) => message = text;

        SelectKind(harness.ViewModel, PlaceKind.SoloStudio);
        harness.FillValid();

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.False(Assert.Single(harness.Salons.Requests).IsListed);
        Assert.Equal("Место приёма создано.", message);
        Assert.False(harness.ViewModel.IsSaving);
        Assert.True(harness.ViewModel.CanSubmit);
        Assert.Null(harness.ViewModel.FormError);
    }

    [Fact]
    public async Task SubmitAsync_ListedRentalStudio_RaisesPendingMessage()
    {
        var harness = new Harness();
        string? message = null;

        harness.ViewModel.Saved += (_, text) => message = text;

        SelectKind(harness.ViewModel, PlaceKind.RentalStudio);
        harness.FillValid();

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.True(Assert.Single(harness.Salons.Requests).IsListed);
        Assert.Equal("Салон отправлен на проверку.", message);
    }

    [Fact]
    public async Task SubmitAsync_ServerFieldCodes_FillFieldsWithoutFormError()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.Salons.Create = (_, _) => Task.FromException<Guid>(
            BarberCabinetApiError.Create(
                HttpStatusCode.BadRequest,
                "salon.name",
                "salon.city"));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal("Введите название.", harness.ViewModel.NameError);
        Assert.Equal("Введите город.", harness.ViewModel.CityError);
        Assert.Null(harness.ViewModel.FormError);
    }

    [Fact]
    public async Task SubmitAsync_ServerWebsiteAndTimeZoneCodes_FillBothFields()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.Salons.Create = (_, _) => Task.FromException<Guid>(
            BarberCabinetApiError.Create(
                HttpStatusCode.BadRequest,
                "salon.websiteUrl",
                "salon.timeZoneId.unknown"));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Укажите сайт с доменной зоной, например example.ru.",
            harness.ViewModel.WebsiteError);
        Assert.Equal("Выберите часовой пояс из списка.", harness.ViewModel.TimeZoneError);
        Assert.Null(harness.ViewModel.FormError);
    }

    [Fact]
    public async Task SubmitAsync_ServerIsListedCode_FillsListingError()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.Salons.Create = (_, _) => Task.FromException<Guid>(
            BarberCabinetApiError.Create(HttpStatusCode.BadRequest, "salon.isListed.kind"));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Салон и студию нельзя скрыть из каталога.",
            harness.ViewModel.IsListedError);
        Assert.Null(harness.ViewModel.FormError);
    }

    [Fact]
    public async Task SubmitAsync_ForbiddenWithoutProfile_ShowsProfileMessage()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.Salons.Create = (_, _) => Task.FromException<Guid>(
            BarberCabinetApiError.Create(HttpStatusCode.Forbidden, "barberProfile.notFound"));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Профиль барбера не найден. Создайте профиль и повторите.",
            harness.ViewModel.FormError);
    }

    [Fact]
    public async Task SubmitAsync_ForbiddenForeignSalon_ShowsOwnerMessage()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.Salons.Create = (_, _) => Task.FromException<Guid>(
            BarberCabinetApiError.Create(HttpStatusCode.Forbidden, "auth.forbidden"));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Это чужой салон — править его может только владелец.",
            harness.ViewModel.FormError);
    }

    [Fact]
    public async Task SubmitAsync_ConflictConcurrency_ShowsReloadMessage()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.Salons.Create = (_, _) => Task.FromException<Guid>(
            BarberCabinetApiError.Create(
                HttpStatusCode.Conflict,
                "salon.update.concurrencyConflict"));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal("Запись изменили одновременно. Обновите список.", harness.ViewModel.FormError);
    }

    [Fact]
    public async Task SubmitAsync_UnknownKind_ShowsRefreshMessage()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.Salons.Create = (_, _) => Task.FromException<Guid>(
            BarberCabinetApiError.Create(HttpStatusCode.BadRequest, "salon.kind.unknown"));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Неизвестный тип места. Обновите страницу и попробуйте ещё раз.",
            harness.ViewModel.FormError);
    }

    /// <summary>
    /// Проверяет, что серверный код неизвестного формата даёт русский текст обновления,
    /// а не серверный <c>detail</c>.
    /// </summary>
    [Fact]
    public async Task SubmitAsync_ServerTypeCode_ShowsRefreshMessage()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.Salons.Create = (_, _) => Task.FromException<Guid>(
            BarberCabinetApiError.Create(HttpStatusCode.BadRequest, "salon.type.unknown"));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Неизвестный формат заведения. Обновите страницу и попробуйте ещё раз.",
            harness.ViewModel.FormError);
    }

    [Fact]
    public async Task SubmitAsync_TooManyRequests_ShowsWaitMessage()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.Salons.Create = (_, _) => Task.FromException<Guid>(
            BarberCabinetApiError.Create(HttpStatusCode.TooManyRequests));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Слишком много действий подряд. Подождите минуту.",
            harness.ViewModel.FormError);
    }

    [Fact]
    public async Task SubmitAsync_Unauthorized_ShowsSessionMessage()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.Salons.Create = (_, _) => Task.FromException<Guid>(
            BarberCabinetApiError.Create(HttpStatusCode.Unauthorized));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal("Сессия истекла — войдите снова.", harness.ViewModel.FormError);
    }

    [Fact]
    public async Task SubmitAsync_NetworkFailure_ShowsConnectionMessage()
    {
        var harness = new Harness();

        harness.FillValid();
        harness.Salons.Create = (_, _) => Task.FromException<Guid>(
            new HttpRequestException("Connection refused"));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            harness.ViewModel.FormError);
    }

    [Fact]
    public async Task SubmitAsync_CancelledByScreen_IsSilent()
    {
        var harness = new Harness();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.FillValid();
        harness.Salons.Create = async (_, cancellationToken) =>
        {
            started.TrySetResult();

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

            return CreatedSalonId;
        };

        var run = harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        await started.Task;

        Assert.True(harness.ViewModel.IsSaving);

        harness.ViewModel.SubmitCommand.Cancel();

        await run;

        Assert.Null(harness.ViewModel.FormError);
        Assert.False(harness.ViewModel.IsSaving);
    }

    [Fact]
    public async Task CityTyping_EnablesAddressAndQueriesCitySuggestions()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.City = "  Москва  ";

        Assert.True(viewModel.CanEnterAddress);
        Assert.Equal(string.Empty, viewModel.AddressHint);

        await viewModel.CityQueryCompletion;

        Assert.Equal("Москва", Assert.Single(harness.CityApi.Queries));
    }

    [Fact]
    public async Task TypingAddress_ClosesCitySuggestions()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        harness.CityApi.Suggestions = _ => Task.FromResult<IReadOnlyList<CitySuggestionResponse>>(
            [MoscowSuggestion]);

        viewModel.City = "Мо";

        await viewModel.CityQueryCompletion;

        Assert.True(viewModel.CitySuggestions.IsVisible);

        viewModel.Address = "Ленина";

        await viewModel.AddressQueryCompletion;

        Assert.False(viewModel.CitySuggestions.IsVisible);
        Assert.Empty(viewModel.CitySuggestions.Items);
    }

    [Fact]
    public async Task UseCitySuggestion_FillsCityCountryAndAddressProvider()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.UseCitySuggestionCommand.Execute(MoscowSuggestion);

        Assert.Equal("Москва", viewModel.City);
        Assert.Equal("Россия", viewModel.Country);
        Assert.True(viewModel.CanEnterAddress);
        Assert.False(viewModel.AddressSuggestions.IsVisible);

        await viewModel.CityQueryCompletion;

        Assert.Empty(harness.CityApi.Queries);

        viewModel.Address = "Ленина";

        await viewModel.AddressQueryCompletion;

        var call = Assert.Single(harness.AddressesApi.Calls);

        Assert.Equal("Ленина", call.Query);
        Assert.Equal("Москва", call.City);
        Assert.Equal("fias-msk", call.CityProviderId);
    }

    [Fact]
    public async Task UseCitySuggestion_EmptyCountry_KeepsTypedCountry()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.Country = "Россия";

        viewModel.UseCitySuggestionCommand.Execute(MoscowSuggestion with { Country = "  " });

        Assert.Equal("Россия", viewModel.Country);
    }

    [Fact]
    public async Task TypingCity_ClearsRememberedAddressProvider()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.UseCitySuggestionCommand.Execute(MoscowSuggestion);
        viewModel.City = "Тверь";
        viewModel.Address = "Советская";

        await viewModel.AddressQueryCompletion;

        var call = Assert.Single(harness.AddressesApi.Calls);

        Assert.Equal("Тверь", call.City);
        Assert.Null(call.CityProviderId);
    }

    [Fact]
    public void UseAddressSuggestion_FillsAddressAndCoordinates()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.City = "Москва";
        viewModel.UseAddressSuggestionCommand.Execute(Lenina);

        Assert.Equal("ул. Ленина, 1", viewModel.Address);
        Assert.Equal("55.7558", viewModel.Latitude);
        Assert.Equal("37.6173", viewModel.Longitude);
        Assert.False(viewModel.AddressSuggestions.IsVisible);
        Assert.Null(viewModel.AddressError);
    }

    [Fact]
    public void UseAddressSuggestion_WithoutAddress_UsesDisplay()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.City = "Москва";
        viewModel.UseAddressSuggestionCommand.Execute(
            Lenina with { Address = null, Display = "Москва, Ленина, 1" });

        Assert.Equal("Москва, Ленина, 1", viewModel.Address);
    }

    [Fact]
    public void UseAddressSuggestion_WithoutCoordinates_KeepsTypedCoordinate()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.City = "Москва";
        viewModel.Latitude = "1";

        viewModel.UseAddressSuggestionCommand.Execute(
            Lenina with { Latitude = null, Longitude = null });

        Assert.Equal("1", viewModel.Latitude);
        Assert.Equal(string.Empty, viewModel.Longitude);
    }

    [Fact]
    public void ManualAddressEdit_ClearsSuggestedCoordinates()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.City = "Москва";
        viewModel.UseAddressSuggestionCommand.Execute(Lenina);

        viewModel.Address = "ул. Ленина, 2";

        Assert.Equal("ул. Ленина, 2", viewModel.Address);
        Assert.Equal(string.Empty, viewModel.Latitude);
        Assert.Equal(string.Empty, viewModel.Longitude);
    }

    [Fact]
    public void ManualAddressEdit_KeepsCoordinatesTypedByHand()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.City = "Москва";
        viewModel.UseAddressSuggestionCommand.Execute(Lenina);
        viewModel.Latitude = "1";

        viewModel.Address = "ул. Ленина, 2";

        Assert.Equal("1", viewModel.Latitude);
        Assert.Equal(string.Empty, viewModel.Longitude);
    }

    [Fact]
    public async Task CityChange_ClearsSuggestedAddressAndCoordinates()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.City = "Москва";
        viewModel.UseAddressSuggestionCommand.Execute(Lenina);

        viewModel.City = "Тверь";

        await viewModel.CityQueryCompletion;

        Assert.Equal(string.Empty, viewModel.Address);
        Assert.Equal(string.Empty, viewModel.Latitude);
        Assert.Equal(string.Empty, viewModel.Longitude);
    }

    [Fact]
    public async Task CityChange_KeepsAddressTypedByHand()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        viewModel.City = "Москва";
        viewModel.Address = "Ленина, 1";

        viewModel.City = "Тверь";

        await viewModel.CityQueryCompletion;

        Assert.Equal("Ленина, 1", viewModel.Address);
    }

    [Fact]
    public async Task CityChange_ClosesAddressSuggestions()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        harness.AddressesApi.Suggestions = (_, _, _) =>
            Task.FromResult<IReadOnlyList<AddressSuggestionResponse>>([Lenina]);

        viewModel.City = "Москва";
        viewModel.Address = "Ленина";

        await viewModel.AddressQueryCompletion;

        Assert.True(viewModel.AddressSuggestions.IsVisible);

        viewModel.City = "Тверь";

        await viewModel.CityQueryCompletion;

        Assert.False(viewModel.AddressSuggestions.IsVisible);
    }

    [Fact]
    public void ClearingAddress_ClosesAddressSuggestions()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        harness.AddressesApi.Suggestions = (_, _, _) =>
            Task.FromResult<IReadOnlyList<AddressSuggestionResponse>>([Lenina]);

        viewModel.City = "Москва";
        viewModel.Address = "Ленина";
        viewModel.Address = string.Empty;

        Assert.False(viewModel.AddressSuggestions.IsVisible);
    }

    [Fact]
    public void SalonTimeZones_DeviceZoneFirstWithoutDuplicates()
    {
        var zones = SalonTimeZones.Build("Europe/Moscow");

        Assert.Equal("Europe/Moscow", zones[0]);
        Assert.Equal(zones.Count, zones.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("Europe/Kaliningrad", zones);
        Assert.Contains("Asia/Kamchatka", zones);
        Assert.Contains("Asia/Dubai", zones);
        Assert.Contains("UTC", zones);
    }

    [Fact]
    public void SalonTimeZones_BlankDevice_FallsBackToMoscow()
    {
        Assert.Equal("Europe/Moscow", SalonTimeZones.Build("   ")[0]);
        Assert.Equal("Europe/Moscow", SalonTimeZones.Build(string.Empty)[0]);
    }

    [Fact]
    public void SalonTimeZones_DeviceOutsideCurated_IsPrepended()
    {
        var zones = SalonTimeZones.Build("  America/New_York  ");

        Assert.Equal("America/New_York", zones[0]);
        Assert.DoesNotContain("America/New_York", zones.Skip(1));
    }

    [Fact]
    public void SalonTimeZones_KeepsWestToEastOrder()
    {
        // Пояс устройства вне курированного списка встаёт первым и не сдвигает порядок зон.
        var zones = SalonTimeZones.Build("America/New_York").ToList();

        Assert.True(zones.IndexOf("Europe/Kaliningrad") < zones.IndexOf("Europe/Moscow"));
        Assert.True(zones.IndexOf("Europe/Moscow") < zones.IndexOf("Asia/Yekaterinburg"));
        Assert.True(zones.IndexOf("Asia/Kamchatka") < zones.IndexOf("UTC"));
    }

    /// <summary>
    /// Выбирает тип места так же, как это сделает пикер.
    /// </summary>
    private static void SelectKind(BarberSalonCreateViewModel viewModel, PlaceKind kind) =>
        viewModel.SelectedKindOption = viewModel.KindOptions.Single(option => option.Kind == kind);

    /// <summary>
    /// Выбирает формат заведения так же, как это сделает карточка радио-группы.
    /// </summary>
    private static void SelectType(BarberSalonCreateViewModel viewModel, SalonType type) =>
        viewModel.SelectedTypeOption = viewModel.TypeOptions.Single(option => option.Type == type);

    /// <summary>
    /// Собранная форма: подменённые клиенты и подсказки без паузы.
    /// </summary>
    private sealed class Harness
    {
        public Harness()
        {
            CitySuggestions = new CitySuggestions(
                CityApi,
                static (_, _) => Task.CompletedTask);
            AddressSuggestions = new AddressSuggestions(
                AddressesApi,
                static (_, _) => Task.CompletedTask);
            ViewModel = new BarberSalonCreateViewModel(
                Salons,
                CitySuggestions,
                AddressSuggestions);
        }

        public FakeSalonsApi Salons { get; } = new();

        public FakeCitySearchApi CityApi { get; } = new();

        public FakeAddressesApi AddressesApi { get; } = new();

        public CitySuggestions CitySuggestions { get; }

        public AddressSuggestions AddressSuggestions { get; }

        public BarberSalonCreateViewModel ViewModel { get; }

        /// <summary>
        /// Заполняет обязательные поля корректными значениями.
        /// </summary>
        public void FillValid()
        {
            ViewModel.Name = "Hairo";
            ViewModel.City = "Москва";
            ViewModel.Address = "Ленина, 1";
            ViewModel.Country = "Россия";
            ViewModel.Latitude = "55.7558";
            ViewModel.Longitude = "37.6173";
        }
    }

    /// <summary>
    /// Подменённый клиент создания салона: запоминает тела и отдаёт заданный ответ.
    /// </summary>
    private sealed class FakeSalonsApi : ISalonsApi
    {
        public Func<CreateSalonRequest, CancellationToken, Task<Guid>> Create { get; set; } =
            static (_, _) => Task.FromResult(CreatedSalonId);

        public List<CreateSalonRequest> Requests { get; } = [];

        public Task<Guid> CreateOwnAsync(
            CreateSalonRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);

            return Create(request, cancellationToken);
        }

        public Task UpdateLocationAsync(
            Guid salonId,
            UpdateSalonLocationRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма создания не правит адрес.");

        public Task UpdateContactInfoAsync(
            Guid salonId,
            UpdateSalonContactInfoRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма создания не правит контакты.");

        public Task<IReadOnlyList<SalonBarberResponse>> GetBarbersAsync(
            Guid salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма создания не читает состав салона.");

        public Task<IReadOnlyList<SalonBarberResponse>> SearchBarberCandidatesAsync(
            Guid salonId,
            string? search,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма создания не ищет мастеров салона.");

        public Task AddBarberAsync(
            Guid salonId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма создания не прикрепляет мастеров.");

        public Task AddBarberByEmailAsync(
            Guid salonId,
            string email,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма создания не добавляет мастеров по email.");

        public Task RemoveBarberAsync(
            Guid salonId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма создания не открепляет мастеров.");

        public Task<IReadOnlyList<BarberScheduleDayResponse>> GetWorkingHoursAsync(
            Guid salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма создания не читает часы салона.");

        public Task<IReadOnlyList<SalonHoursViolationResponse>> UpdateWorkingHoursAsync(
            Guid salonId,
            UpdateSalonWorkingHoursRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма создания не задаёт часы салона.");

        public Task ClearWorkingHoursAsync(
            Guid salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма создания не снимает часы салона.");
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
    /// Подменённое публичное API: форма использует только подсказки города.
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
            throw new NotSupportedException("Форма салона не ищет мастеров.");

        public Task<IReadOnlyList<SpecializationResponse>> GetSpecializationsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма салона не читает справочники.");

        public Task<IReadOnlyList<HairServiceResponse>> GetHairServicesAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма салона не читает справочники.");

        public Task<BarberProfileResponse> GetBarberProfileAsync(
            Guid id,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма салона не читает карточки.");

        public Task<BarberSlotsResponse> GetSlotsAsync(
            Guid barberProfileId,
            DateOnly slotDate,
            Guid? hairServiceId,
            Guid? salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма салона не читает слоты.");

        public Task<PagedResponse<ReviewResponse>> GetReviewsAsync(
            Guid barberProfileId,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма салона не читает отзывы.");

        public Task<IReadOnlyList<SalonDirectoryItemResponse>> SearchSalonsAsync(
            string? city,
            string? search,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Форма салона не читает каталог.");
    }
}
