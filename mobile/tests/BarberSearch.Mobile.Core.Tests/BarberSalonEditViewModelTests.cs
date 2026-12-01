using System.Net;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfileSalons;
using BarberSearch.Contracts.Salons.GetSalonBarbers;
using BarberSearch.Contracts.Salons.UpdateSalonContactInfo;
using BarberSearch.Contracts.Salons.UpdateSalonLocation;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api.Salons;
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
/// которых в контракте нет.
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

    /// <summary>
    /// Полный порядок запросов правки: сначала адрес, затем контакты.
    /// </summary>
    private static readonly string[] LocationThenContacts = ["location", "contacts"];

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
        Assert.Equal("Hairo", viewModel.SalonName);
        Assert.Equal("Екатеринбург", viewModel.City);
        Assert.Equal("Ленина, 10", viewModel.Address);
        Assert.Equal("Россия", viewModel.Country);
        Assert.Equal("+7 343 000-00-00", viewModel.PhoneNumber);
        Assert.Equal("https://hairo.example", viewModel.WebsiteUrl);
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
        Assert.Equal("+7 343 000-00-00", contacts.Request.PhoneNumber);
        Assert.Equal("https://hairo.example", contacts.Request.WebsiteUrl);

        Assert.Equal("Данные салона сохранены.", saved);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.HasError);
        Assert.False(viewModel.IsSaving);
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
    /// <returns>Строка списка «Мои салоны».</returns>
    private static BarberSalonItem Salon(
        string timeZoneId = "Europe/Moscow",
        double latitude = 56.8389,
        double longitude = 60.6057,
        string? phoneNumber = "+7 343 000-00-00",
        string? websiteUrl = "https://hairo.example",
        string? postalCode = "620000",
        PlaceKind kind = PlaceKind.Salon,
        bool isListed = true) =>
        new(new BarberSalonSummaryResponse(
            BarberCabinetFixtures.SalonId,
            "Hairo",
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
            isListed));

    /// <summary>
    /// Собранная форма: подменённый клиент и карточка салона.
    /// </summary>
    private sealed class Harness
    {
        public Harness(BarberSalonItem? salon = null)
        {
            ViewModel = new BarberSalonEditViewModel(Api);

            ViewModel.Initialize(salon ?? Salon());
        }

        public FakeSalonsApi Api { get; } = new();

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

        public List<string> Calls { get; } = [];

        public List<(Guid SalonId, UpdateSalonLocationRequest Request)> LocationRequests { get; } = [];

        public List<(Guid SalonId, UpdateSalonContactInfoRequest Request)> ContactRequests { get; } = [];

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

        public Task RemoveBarberAsync(
            Guid salonId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Правка не открепляет мастеров.");
    }
}
