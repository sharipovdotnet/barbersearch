using System.Net;
using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.HairServices.GetHairServices;
using BarberSearch.Contracts.Reviews.GetReviews;
using BarberSearch.Contracts.Specializations.GetSpecializations;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.HairServices;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Location;
using BarberSearch.Mobile.Core.Search;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки экрана поиска: фильтры, справочники, выдача и подсказки пустого результата.
/// </summary>
public sealed class SearchViewModelTests
{
    private static readonly DateOnly Today = new(2026, 11, 15);
    private static readonly Guid SpecializationId = Guid.Parse("a1000000-0000-4000-8000-000000000001");
    private static readonly Guid HairServiceId = Guid.Parse("a1000000-0000-4000-8000-000000000002");
    private static readonly Guid BarberSpecializationId = Guid.Parse("a1000000-0000-4000-8000-000000000011");
    private static readonly Guid HairdresserSpecializationId = Guid.Parse("a1000000-0000-4000-8000-000000000012");
    private static readonly Guid UnknownSpecializationId = Guid.Parse("a1000000-0000-4000-8000-0000000000ff");
    private static readonly Guid HaircutServiceId = Guid.Parse("a1000000-0000-4000-8000-000000000021");
    private static readonly Guid BeardServiceId = Guid.Parse("a1000000-0000-4000-8000-000000000022");
    private static readonly Guid StylingServiceId = Guid.Parse("a1000000-0000-4000-8000-000000000023");
    private static readonly Guid UnknownServiceId = Guid.Parse("a1000000-0000-4000-8000-0000000000fe");
    private static readonly Guid OwnBarberProfileId = Guid.Parse("a1000000-0000-4000-8000-0000000000b1");
    private static readonly Guid AccountUserId = Guid.Parse("a1000000-0000-4000-8000-0000000000b2");

    [Fact]
    public async Task SearchAsync_FillsBarbersAndClearsError()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса"), Barber("Борис")));
        var viewModel = Create(api);

        viewModel.City = "Тюмень";

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(2, viewModel.Barbers.Count);
        Assert.Equal("Алиса", viewModel.Barbers[0].DisplayName);
        Assert.False(viewModel.IsLoading);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.HasError);
        Assert.Equal("Показаны 2 мастера", viewModel.ResultsCountText);
        Assert.False(viewModel.ShowEmptyState);
        Assert.Equal("Тюмень", Assert.Single(api.SearchCalls).City);
    }

    [Fact]
    public async Task SearchAsync_ReplacesPreviousResults()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса")));
        var viewModel = Create(api);

        await viewModel.SearchCommand.ExecuteAsync(null);
        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Single(viewModel.Barbers);
        Assert.Equal(2, api.SearchCalls.Count);
    }

    [Fact]
    public async Task SearchAsync_ShowsApiErrorAndStopsLoading()
    {
        var api = FakeApi.Throwing(new BarberSearchApiException(
            HttpStatusCode.InternalServerError,
            "Сервер не смог выполнить поиск.",
            ["barberSearch.search.failed"],
            new Dictionary<string, string[]>()));
        var viewModel = Create(api);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasError);
        Assert.Equal("Не удалось загрузить мастеров.", viewModel.ErrorMessage);
        Assert.False(viewModel.IsLoading);
        Assert.Empty(viewModel.Barbers);
        Assert.False(viewModel.ShowEmptyState);
    }

    [Fact]
    public async Task SearchAsync_ShowsNetworkErrorText()
    {
        var api = FakeApi.Throwing(new HttpRequestException("Connection refused"));
        var viewModel = Create(api);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasError);
        Assert.Equal("Нет связи с сервером. Проверьте подключение и повторите попытку.", viewModel.ErrorMessage);
        Assert.False(viewModel.IsLoading);
    }

    [Fact]
    public async Task SearchAsync_SendsEveryFilterInOneRequest()
    {
        var api = FakeApi.Returning(Page());
        api.Specializations = [new SpecializationResponse(SpecializationId, "Классика", null)];
        api.HairServices =
        [
            new HairServiceResponse(
                HairServiceId,
                "Стрижка",
                ServiceCategory.Haircut,
                40,
                null,
                SpecializationId),
        ];

        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        viewModel.City = "  Тюмень  ";
        viewModel.AdditionalService = "  борода  ";
        viewModel.SelectedDate = Today.AddDays(2).ToDateTime(TimeOnly.MinValue);
        viewModel.SelectedTime = new TimeSpan(14, 30, 0);
        viewModel.SelectSpecialization(Option(SpecializationOptions(viewModel), "Классика"));
        viewModel.SelectedHairService = Assert.Single(HairServiceOptions(viewModel));
        viewModel.SelectedSalonTypeOption = viewModel.SalonTypeOptions[1];

        await viewModel.SearchCommand.ExecuteAsync(null);

        var filters = Assert.Single(api.SearchCalls);

        Assert.Equal("Тюмень", filters.City);
        Assert.Equal(Today.AddDays(2), filters.Date);
        Assert.Equal(new TimeOnly(14, 30), filters.Time);
        Assert.Equal(SalonType.Barbershop, filters.SalonType);
        Assert.Equal(SpecializationId, filters.SpecializationId);
        Assert.Equal(HairServiceId, filters.HairServiceId);
        Assert.Equal("борода", filters.AdditionalService);
    }

    [Fact]
    public async Task SearchAsync_AnySelectionsSendNoFilters()
    {
        var api = FakeApi.Returning(Page());
        var viewModel = Create(api);

        await viewModel.SearchCommand.ExecuteAsync(null);

        var filters = Assert.Single(api.SearchCalls);

        Assert.Equal(string.Empty, filters.City);
        Assert.Null(filters.Date);
        Assert.Null(filters.Time);
        Assert.Null(filters.SpecializationId);
        Assert.Null(filters.HairServiceId);
        Assert.Equal(string.Empty, filters.AdditionalService);
        Assert.Null(filters.SalonType);
    }

    [Fact]
    public void City_TwoCharacters_ShowsSuggestionsFromServer()
    {
        var api = FakeApi.Returning(Page());
        api.CitySuggestions =
        [
            Suggestion("Москва", "г. Москва"),
            Suggestion("Московский", "г. Московский"),
        ];

        var viewModel = Create(api);

        viewModel.City = "Мо";

        Assert.Equal("Мо", Assert.Single(api.CitySuggestionQueries));
        Assert.Equal(2, viewModel.CitySuggestions.Items.Count);
        Assert.True(viewModel.CitySuggestions.IsVisible);
        Assert.False(viewModel.CitySuggestions.IsEmpty);
    }

    [Fact]
    public void City_OneCharacter_DoesNotQuery()
    {
        var api = FakeApi.Returning(Page());
        var viewModel = Create(api);

        viewModel.City = "М";

        Assert.Empty(api.CitySuggestionQueries);
        Assert.False(viewModel.CitySuggestions.IsVisible);
    }

    [Fact]
    public void UseCitySuggestion_PutsBareCityAndClosesList()
    {
        var api = FakeApi.Returning(Page());
        api.CitySuggestions = [Suggestion("Москва", "г. Москва")];

        var viewModel = Create(api);

        viewModel.City = "Мо";

        var suggestion = Assert.Single(viewModel.CitySuggestions.Items);

        viewModel.UseCitySuggestionCommand.Execute(suggestion);

        // В поле — голое имя города: сервер сравнивает город точно, «г. Москва» не нашло бы салон.
        Assert.Equal("Москва", viewModel.City);
        Assert.Empty(viewModel.CitySuggestions.Items);
        Assert.False(viewModel.CitySuggestions.IsVisible);

        // Для выбранного города новый запрос не уходит: список не открывается сразу после выбора.
        Assert.Equal("Мо", Assert.Single(api.CitySuggestionQueries));
    }

    [Fact]
    public async Task SearchAsync_ClosesSuggestions()
    {
        var api = FakeApi.Returning(Page());
        api.CitySuggestions = [Suggestion("Москва", "г. Москва")];

        var viewModel = Create(api);

        viewModel.City = "Мо";

        Assert.True(viewModel.CitySuggestions.IsVisible);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.False(viewModel.CitySuggestions.IsVisible);
        Assert.Empty(viewModel.CitySuggestions.Items);
        Assert.Equal("Мо", Assert.Single(api.SearchCalls).City);
    }

    [Fact]
    public async Task City_SuggestionsFailure_HidesListWithoutBreakingSearch()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса")));
        api.CitySuggestionsFailure = new BarberSearchApiException(
            HttpStatusCode.Conflict,
            "Подсказки выключены.",
            ["addressSuggestions.unavailable"],
            new Dictionary<string, string[]>());

        var viewModel = Create(api);

        viewModel.City = "Екат";

        // Отказ подсказок — тихий: поле остаётся вводом, поиск не получает ошибку.
        Assert.False(viewModel.CitySuggestions.IsVisible);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal("Екат", viewModel.City);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Single(viewModel.Barbers);
        Assert.False(viewModel.HasError);
    }

    [Fact]
    public async Task InitializeAsync_LoadsCatalogsWithAnySelectionOutsideGroups()
    {
        var api = FakeApi.Returning(Page());
        api.Specializations = [new SpecializationResponse(SpecializationId, "Классика", null)];
        api.HairServices =
        [
            new HairServiceResponse(
                HairServiceId,
                "Стрижка",
                ServiceCategory.Haircut,
                40,
                null,
                SpecializationId),
        ];

        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        // «Любая специализация» — отсутствие выбора, а не строка сгруппированного списка.
        Assert.Equal("Любая специализация", viewModel.SpecializationFieldText);
        Assert.Null(viewModel.SelectedSpecialization!.Id);

        // Специализация без категории образует одну группу «Другое»; «Любой» строки в ней нет.
        var specializationGroup = Assert.Single(viewModel.SpecializationGroups);
        Assert.Equal("Другое", specializationGroup.Title);
        var specialization = Assert.Single(specializationGroup);
        Assert.Equal("Классика", specialization.DisplayText);
        Assert.Equal(SpecializationId, specialization.Id);

        // «Любая услуга» — отсутствие выбора, а не строка сгруппированного списка.
        Assert.Equal("Любая услуга", viewModel.HairServiceFieldText);
        Assert.Null(viewModel.SelectedHairService!.Id);

        var group = Assert.Single(viewModel.HairServiceGroups);
        Assert.Equal("Классика", group.Title);

        var service = Assert.Single(group);
        Assert.Equal("Стрижка", service.DisplayText);
        Assert.Equal(SpecializationId, service.SpecializationId);

        Assert.False(viewModel.IsCatalogsLoading);
        Assert.True(viewModel.IsCatalogsEnabled);
        Assert.True(viewModel.ShowSpecializationPicker);
        Assert.True(viewModel.ShowHairServicePicker);
        Assert.False(viewModel.HasCatalogsError);
    }

    [Fact]
    public async Task InitializeAsync_LoadsCatalogsOnlyOnce()
    {
        var api = FakeApi.Returning(Page());
        var viewModel = Create(api);

        await viewModel.InitializeAsync();
        await viewModel.InitializeAsync();

        Assert.Equal(1, api.SpecializationCalls);
    }

    [Fact]
    public async Task InitializeAsync_EmptyCatalog_HidesPicker()
    {
        var api = FakeApi.Returning(Page());
        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        Assert.Empty(viewModel.SpecializationGroups);
        Assert.Equal("Любая специализация", viewModel.SpecializationFieldText);
        Assert.Empty(viewModel.HairServiceGroups);
        Assert.Equal("Любая услуга", viewModel.HairServiceFieldText);
        Assert.False(viewModel.ShowSpecializationPicker);
        Assert.False(viewModel.ShowHairServicePicker);
    }

    [Fact]
    public async Task InitializeAsync_GroupsHairServicesBySpecializationAlphabetically()
    {
        var api = FakeApi.Returning(Page());
        api.Specializations =
        [
            Specialization(HairdresserSpecializationId, "Парикмахер"),
            Specialization(BarberSpecializationId, "Барбер"),
        ];
        api.HairServices =
        [
            HairService(StylingServiceId, "Укладка", HairdresserSpecializationId),
            HairService(HaircutServiceId, "Стрижка", BarberSpecializationId),
            HairService(BeardServiceId, "Бритьё", BarberSpecializationId),
        ];

        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        // Группы — по алфавиту названий, хотя API отдал специализации наоборот.
        Assert.Equal(
            ["Барбер", "Парикмахер"],
            viewModel.HairServiceGroups.Select(group => group.Title));

        // Внутри группы порядок ответа API, а не алфавит услуг.
        Assert.Equal(
            ["Стрижка", "Бритьё"],
            viewModel.HairServiceGroups[0].Select(option => option.DisplayText));
        Assert.Equal(
            ["Укладка"],
            viewModel.HairServiceGroups[1].Select(option => option.DisplayText));

        // Специализации без категории образуют одну группу «Другое», и внутри неё порядок
        // ответа API, а не алфавит: группировка их не сортирует.
        var specializations = Assert.Single(viewModel.SpecializationGroups);
        Assert.Equal("Другое", specializations.Title);
        Assert.Equal(
            ["Парикмахер", "Барбер"],
            specializations.Select(option => option.DisplayText));
    }

    [Fact]
    public async Task InitializeAsync_UnknownSpecializationService_LivesInOtherGroup()
    {
        var api = FakeApi.Returning(Page());
        api.Specializations = [Specialization(BarberSpecializationId, "Барбер")];
        api.HairServices =
        [
            HairService(HaircutServiceId, "Стрижка", BarberSpecializationId),
            HairService(UnknownServiceId, "Загадочная услуга", UnknownSpecializationId),
        ];

        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        Assert.Equal(
            ["Барбер", "Прочие услуги"],
            viewModel.HairServiceGroups.Select(group => group.Title));

        // Услуга с неизвестной специализацией не потеряна: она в последней группе.
        var other = viewModel.HairServiceGroups[^1];
        var service = Assert.Single(other);
        Assert.Equal("Загадочная услуга", service.DisplayText);
        Assert.Equal(UnknownSpecializationId, service.SpecializationId);

        // Выбрать её и отправить в запрос можно как любую другую услугу справочника.
        viewModel.SelectHairService(service);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(UnknownServiceId, Assert.Single(api.SearchCalls).HairServiceId);
    }

    [Fact]
    public async Task SelectedSpecialization_OtherGroup_ResetsHairServiceToAny()
    {
        var api = FakeApi.Returning(Page());

        api.Specializations =
        [
            Specialization(BarberSpecializationId, "Барбер"),
            Specialization(HairdresserSpecializationId, "Парикмахер"),
        ];
        api.HairServices =
        [
            HairService(HaircutServiceId, "Стрижка", BarberSpecializationId),
            HairService(StylingServiceId, "Укладка", HairdresserSpecializationId),
        ];

        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        viewModel.SelectedSpecialization = Option(SpecializationOptions(viewModel), "Барбер");
        viewModel.SelectHairService(Option(HairServiceOptions(viewModel), "Стрижка"));

        Assert.Equal("Стрижка", viewModel.HairServiceFieldText);

        // У услуги ровно одна специализация: прежний выбор в новый список не попадает.
        viewModel.SelectedSpecialization = Option(SpecializationOptions(viewModel), "Парикмахер");

        Assert.Null(viewModel.SelectedHairService!.Id);
        Assert.Equal("Любая услуга", viewModel.HairServiceFieldText);
        Assert.Equal(
            ["Парикмахер"],
            viewModel.HairServiceGroups.Select(group => group.Title));
        Assert.Equal(
            ["Укладка"],
            HairServiceOptions(viewModel).Select(option => option.DisplayText));

        // Противоречивая пара фильтров в запрос не уходит.
        await viewModel.SearchCommand.ExecuteAsync(null);

        var filters = Assert.Single(api.SearchCalls);
        Assert.Equal(HairdresserSpecializationId, filters.SpecializationId);
        Assert.Null(filters.HairServiceId);
    }

    [Fact]
    public async Task SelectedSpecializationWithoutServices_KeepsHairServiceFieldVisible()
    {
        var api = FakeApi.Returning(Page());

        api.Specializations =
        [
            Specialization(BarberSpecializationId, "Барбер"),
            Specialization(HairdresserSpecializationId, "Парикмахер"),
        ];
        api.HairServices = [HairService(HaircutServiceId, "Стрижка", BarberSpecializationId)];

        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        viewModel.SelectedSpecialization = Option(SpecializationOptions(viewModel), "Парикмахер");

        // У специализации нет услуг, но поле остаётся, как в вебе: оно показывает «Любую
        // услугу», а форма не прыгает и не теряет доступ к снятию фильтра.
        Assert.Empty(viewModel.HairServiceGroups);
        Assert.True(viewModel.ShowHairServicePicker);
        Assert.Equal("Любая услуга", viewModel.HairServiceFieldText);
    }

    [Fact]
    public async Task SelectedAnySpecialization_KeepsChosenHairServiceAndReturnsEveryGroup()
    {
        var api = FakeApi.Returning(Page());

        api.Specializations =
        [
            Specialization(BarberSpecializationId, "Барбер"),
            Specialization(HairdresserSpecializationId, "Парикмахер"),
        ];
        api.HairServices =
        [
            HairService(HaircutServiceId, "Стрижка", BarberSpecializationId),
            HairService(StylingServiceId, "Укладка", HairdresserSpecializationId),
            HairService(UnknownServiceId, "Загадочная услуга", UnknownSpecializationId),
        ];

        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        viewModel.SelectedSpecialization = Option(SpecializationOptions(viewModel), "Парикмахер");
        viewModel.SelectHairService(Option(HairServiceOptions(viewModel), "Укладка"));

        // Возврат к «Любой специализации» ничего не сбрасывает: выбор снова допустим.
        viewModel.SelectSpecialization(null);

        Assert.Equal(StylingServiceId, viewModel.SelectedHairService!.Id);
        Assert.Equal("Укладка", viewModel.HairServiceFieldText);
        Assert.Equal(
            ["Барбер", "Парикмахер", "Прочие услуги"],
            viewModel.HairServiceGroups.Select(group => group.Title));

        await viewModel.SearchCommand.ExecuteAsync(null);

        var filters = Assert.Single(api.SearchCalls);
        Assert.Null(filters.SpecializationId);
        Assert.Equal(StylingServiceId, filters.HairServiceId);
    }

    [Fact]
    public async Task InitializeAsync_HairServicesArriveAfterSpecializationChoice_GroupsFollowIt()
    {
        var api = FakeApi.Returning(Page());

        api.Specializations =
        [
            Specialization(BarberSpecializationId, "Барбер"),
            Specialization(HairdresserSpecializationId, "Парикмахер"),
        ];
        api.HairServicesFailure = new HttpRequestException("refused");

        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        // Услуги не пришли — специализацию можно выбрать и без них.
        Assert.Empty(viewModel.HairServiceGroups);

        viewModel.SelectedSpecialization = Option(SpecializationOptions(viewModel), "Парикмахер");

        api.HairServicesFailure = null;
        api.HairServices =
        [
            HairService(HaircutServiceId, "Стрижка", BarberSpecializationId),
            HairService(StylingServiceId, "Укладка", HairdresserSpecializationId),
        ];

        await viewModel.RetryCatalogsCommand.ExecuteAsync(null);

        // Поздний ответ услуг раскладывается по уже выбранной специализации.
        Assert.Equal(
            ["Парикмахер"],
            viewModel.HairServiceGroups.Select(group => group.Title));
        Assert.Equal(
            ["Укладка"],
            HairServiceOptions(viewModel).Select(option => option.DisplayText));
        Assert.Equal("Любая услуга", viewModel.HairServiceFieldText);
    }

    [Fact]
    public async Task SelectHairService_UpdatesSelectionAndFieldText()
    {
        var api = FakeApi.Returning(Page());
        api.Specializations = [Specialization(BarberSpecializationId, "Барбер")];
        api.HairServices = [HairService(HaircutServiceId, "Стрижка", BarberSpecializationId)];

        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        var service = Assert.Single(HairServiceOptions(viewModel));

        viewModel.SelectHairService(service);

        Assert.Same(service, viewModel.SelectedHairService);
        Assert.Equal("Стрижка", viewModel.HairServiceFieldText);
    }

    [Fact]
    public async Task SelectHairService_Null_RestoresAnyService()
    {
        var api = FakeApi.Returning(Page());
        api.Specializations = [Specialization(BarberSpecializationId, "Барбер")];
        api.HairServices = [HairService(HaircutServiceId, "Стрижка", BarberSpecializationId)];

        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        viewModel.SelectHairService(Assert.Single(HairServiceOptions(viewModel)));
        viewModel.SelectHairService(null);

        Assert.Null(viewModel.SelectedHairService!.Id);
        Assert.Equal("Любая услуга", viewModel.HairServiceFieldText);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Null(Assert.Single(api.SearchCalls).HairServiceId);
    }

    [Fact]
    public async Task SelectSpecialization_UpdatesSelectionFieldTextAndRequest()
    {
        var api = FakeApi.Returning(Page());
        api.Specializations = [Specialization(BarberSpecializationId, "Барбер")];

        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        var specialization = Assert.Single(SpecializationOptions(viewModel));

        viewModel.SelectSpecialization(specialization);

        Assert.Same(specialization, viewModel.SelectedSpecialization);
        Assert.Equal("Барбер", viewModel.SpecializationFieldText);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(BarberSpecializationId, Assert.Single(api.SearchCalls).SpecializationId);
    }

    [Fact]
    public async Task SelectSpecialization_Null_RestoresAnySpecialization()
    {
        var api = FakeApi.Returning(Page());
        api.Specializations = [Specialization(BarberSpecializationId, "Барбер")];

        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        viewModel.SelectSpecialization(Assert.Single(SpecializationOptions(viewModel)));
        viewModel.SelectSpecialization(null);

        // «Любая специализация» — отсутствие выбора: идентификатора у неё нет, фильтр не уходит.
        Assert.Null(viewModel.SelectedSpecialization!.Id);
        Assert.Equal("Любая специализация", viewModel.SpecializationFieldText);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Null(Assert.Single(api.SearchCalls).SpecializationId);
    }

    [Fact]
    public async Task InitializeAsync_WhileHairServicesLoading_FieldShowsLoadingPlaceholder()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<HairServiceResponse>>();
        var api = FakeApi.Returning(Page());
        api.Specializations = [Specialization(BarberSpecializationId, "Барбер")];
        api.HairServicesRespond = _ => gate.Task;

        var viewModel = Create(api);

        var initialization = viewModel.InitializeAsync();

        // Пока справочник услуг не ответил, поле обещает загрузку, а групп ещё нет.
        Assert.True(viewModel.IsCatalogsLoading);
        Assert.Empty(viewModel.HairServiceGroups);
        Assert.Equal("Загрузка…", viewModel.HairServiceFieldText);

        gate.SetResult([]);

        await initialization;

        Assert.False(viewModel.IsCatalogsLoading);
        Assert.Equal("Любая услуга", viewModel.HairServiceFieldText);
        Assert.Empty(viewModel.HairServiceGroups);
    }

    [Fact]
    public async Task InitializeAsync_CatalogFailure_ShowsWebTextAndKeepsSearchWorking()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса")));
        api.CatalogFailure = new HttpRequestException("Connection refused");

        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        Assert.True(viewModel.HasCatalogsError);
        Assert.Equal("Нет связи с сервером. Проверьте подключение и повторите попытку.", viewModel.CatalogsErrorText);
        Assert.False(viewModel.IsCatalogsEnabled);
        Assert.True(viewModel.ShowSpecializationPicker);
        Assert.Equal("Любая специализация", viewModel.SpecializationFieldText);
        Assert.Empty(viewModel.SpecializationGroups);

        // Упавший справочник услуг не обещает загрузку и не показывает пустых групп.
        Assert.Empty(viewModel.HairServiceGroups);
        Assert.Equal("Любая услуга", viewModel.HairServiceFieldText);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Single(viewModel.Barbers);
    }

    [Fact]
    public async Task RetryCatalogsAsync_AfterFailure_LoadsCatalogsAndClearsError()
    {
        var api = FakeApi.Returning(Page());
        api.CatalogFailure = new BarberSearchApiException(
            HttpStatusCode.InternalServerError,
            "Catalog is down.",
            ["hairServices.get.failed"],
            new Dictionary<string, string[]>());

        var viewModel = Create(api);

        await viewModel.InitializeAsync();

        Assert.Equal("Не удалось загрузить фильтры.", viewModel.CatalogsErrorText);

        api.CatalogFailure = null;
        api.Specializations = [new SpecializationResponse(SpecializationId, "Классика", null)];

        await viewModel.RetryCatalogsCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasCatalogsError);
        Assert.True(viewModel.IsCatalogsEnabled);
        Assert.Equal("Классика", Assert.Single(SpecializationOptions(viewModel)).DisplayText);
        Assert.Equal(2, api.SpecializationCalls);
    }

    [Fact]
    public void Constructor_StartsWithAnyDateAndBookingHorizon()
    {
        var viewModel = Create(FakeApi.Returning(Page()));

        Assert.Null(viewModel.SelectedDate);
        Assert.True(viewModel.IsAnyDate);
        Assert.False(viewModel.HasSelectedDate);
        Assert.Equal(Today.ToDateTime(TimeOnly.MinValue), viewModel.MinimumDate);
        Assert.Equal(Today.AddDays(30).ToDateTime(TimeOnly.MinValue), viewModel.MaximumDate);
    }

    [Fact]
    public void ClearDate_ReturnsToAnyDate()
    {
        var viewModel = Create(FakeApi.Returning(Page()));

        viewModel.SelectedDate = Today.AddDays(3).ToDateTime(TimeOnly.MinValue);
        viewModel.ClearDateCommand.Execute(null);

        Assert.Null(viewModel.SelectedDate);
        Assert.True(viewModel.IsAnyDate);
        Assert.False(viewModel.HasSelectedDate);
    }

    [Fact]
    public async Task SearchAsync_AfterClearDate_SendsNoDate()
    {
        var api = FakeApi.Returning(Page());
        var viewModel = Create(api);

        viewModel.SelectedDate = Today.AddDays(3).ToDateTime(TimeOnly.MinValue);
        viewModel.ClearDateCommand.Execute(null);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Null(Assert.Single(api.SearchCalls).Date);
    }

    [Fact]
    public void SelectedTime_WithoutDate_FillsTodayDate()
    {
        var viewModel = Create(FakeApi.Returning(Page()));

        viewModel.SelectedTime = new TimeSpan(9, 30, 0);

        // Время без даты сервер истолковал бы по-своему, поэтому форма показывает день явно.
        Assert.Equal(Today.ToDateTime(TimeOnly.MinValue), viewModel.SelectedDate);
        Assert.True(viewModel.HasSelectedDate);
        Assert.True(viewModel.HasSelectedTime);
        Assert.False(viewModel.IsAnyTime);
    }

    [Fact]
    public void SelectedTime_WithChosenDate_KeepsThatDate()
    {
        var viewModel = Create(FakeApi.Returning(Page()));
        var date = Today.AddDays(3).ToDateTime(TimeOnly.MinValue);

        viewModel.SelectedDate = date;
        viewModel.SelectedTime = new TimeSpan(9, 30, 0);

        Assert.Equal(date, viewModel.SelectedDate);
    }

    [Fact]
    public void ClearTime_ReturnsToAnyTimeAndKeepsDate()
    {
        var viewModel = Create(FakeApi.Returning(Page()));
        var date = Today.AddDays(3).ToDateTime(TimeOnly.MinValue);

        viewModel.SelectedDate = date;
        viewModel.SelectedTime = new TimeSpan(9, 30, 0);
        viewModel.ClearTimeCommand.Execute(null);

        Assert.Null(viewModel.SelectedTime);
        Assert.True(viewModel.IsAnyTime);
        Assert.False(viewModel.HasSelectedTime);

        // «×» у времени — только время: выбранный день человек мог ставить отдельно.
        Assert.Equal(date, viewModel.SelectedDate);
    }

    [Fact]
    public void ClearDate_WithChosenTime_ClearsTimeToo()
    {
        var viewModel = Create(FakeApi.Returning(Page()));

        viewModel.SelectedDate = Today.AddDays(3).ToDateTime(TimeOnly.MinValue);
        viewModel.SelectedTime = new TimeSpan(9, 30, 0);
        viewModel.ClearDateCommand.Execute(null);

        Assert.Null(viewModel.SelectedDate);
        Assert.Null(viewModel.SelectedTime);
        Assert.True(viewModel.IsAnyDate);
        Assert.True(viewModel.IsAnyTime);
    }

    [Fact]
    public async Task SearchAsync_TimeSelected_SendsTimeAndFilledDate()
    {
        var api = FakeApi.Returning(Page());
        var viewModel = Create(api);

        viewModel.SelectedTime = new TimeSpan(14, 30, 0);

        await viewModel.SearchCommand.ExecuteAsync(null);

        var filters = Assert.Single(api.SearchCalls);

        Assert.Equal(new TimeOnly(14, 30), filters.Time);
        Assert.Equal(Today, filters.Date);
    }

    [Fact]
    public async Task SearchAsync_AfterClearTime_SendsNoTime()
    {
        var api = FakeApi.Returning(Page());
        var viewModel = Create(api);

        viewModel.SelectedTime = new TimeSpan(14, 30, 0);
        viewModel.ClearTimeCommand.Execute(null);

        await viewModel.SearchCommand.ExecuteAsync(null);

        var filters = Assert.Single(api.SearchCalls);

        Assert.Null(filters.Time);

        // Дата осталась: «×» у времени снимает только время.
        Assert.Equal(Today, filters.Date);
    }

    [Fact]
    public async Task InitializeAsync_DateOutsideHorizon_ResetsToAnyDate()
    {
        var viewModel = Create(FakeApi.Returning(Page()));

        viewModel.SelectedDate = Today.AddDays(31).ToDateTime(TimeOnly.MinValue);

        await viewModel.InitializeAsync();

        Assert.Null(viewModel.SelectedDate);
        Assert.True(viewModel.IsAnyDate);
    }

    [Fact]
    public async Task InitializeAsync_DateInsideHorizon_KeepsSelectedDate()
    {
        var viewModel = Create(FakeApi.Returning(Page()));
        var date = Today.AddDays(10).ToDateTime(TimeOnly.MinValue);

        viewModel.SelectedDate = date;

        await viewModel.InitializeAsync();

        Assert.Equal(date, viewModel.SelectedDate);
    }

    [Fact]
    public void Constructor_StartsWithAnyTime()
    {
        var viewModel = Create(FakeApi.Returning(Page()));

        // Пункта «Любое время» в списке нет: пустой TimePicker и есть отсутствие фильтра.
        Assert.Null(viewModel.SelectedTime);
        Assert.True(viewModel.IsAnyTime);
        Assert.False(viewModel.HasSelectedTime);
    }

    [Fact]
    public void Constructor_SalonTypeOptions_StartWithAnyAndFollowWebOrder()
    {
        var viewModel = Create(FakeApi.Returning(Page()));

        // Пять вариантов в порядке веба: «Любой тип», затем четыре формата.
        Assert.Equal(
            [null, SalonType.Barbershop, SalonType.HairdressingSalon, SalonType.ColorStudio, SalonType.BeautySalon],
            viewModel.SalonTypeOptions.Select(option => option.Type));
        Assert.Equal(
            ["Любой тип", "Барбершоп", "Парикмахерская", "Студия колористики", "Салон красоты"],
            viewModel.SalonTypeOptions.Select(option => option.Label));
        Assert.Equal(
            [
                "Формат заведения, где принимает мастер.",
                "Стрижки и борода, мужской формат.",
                "Классические стрижки, укладка и уход.",
                "Окрашивание, блонд и тонирование.",
                "Волосы, ногти и косметология в одном месте.",
            ],
            viewModel.SalonTypeOptions.Select(option => option.Hint));

        // По умолчанию выбран «Любой тип»: подсказка общая.
        Assert.Same(viewModel.SalonTypeOptions[0], viewModel.SelectedSalonTypeOption);
        Assert.Equal("Формат заведения, где принимает мастер.", viewModel.SalonTypeHint);
    }

    [Fact]
    public void SelectedSalonTypeOption_UpdatesHint()
    {
        var viewModel = Create(FakeApi.Returning(Page()));

        var colorStudio = viewModel.SalonTypeOptions[3];

        viewModel.SelectedSalonTypeOption = colorStudio;

        Assert.Same(colorStudio, viewModel.SelectedSalonTypeOption);
        Assert.Equal(SalonType.ColorStudio, viewModel.SelectedSalonTypeOption!.Type);
        Assert.Equal("Студия колористики", viewModel.SelectedSalonTypeOption.Label);
        Assert.Equal("Окрашивание, блонд и тонирование.", viewModel.SalonTypeHint);

        // Возврат к «Любому типу» снова показывает общую подсказку.
        viewModel.SelectedSalonTypeOption = viewModel.SalonTypeOptions[0];

        Assert.Null(viewModel.SelectedSalonTypeOption!.Type);
        Assert.Equal("Формат заведения, где принимает мастер.", viewModel.SalonTypeHint);
    }

    [Fact]
    public void BeforeFirstSearch_ShowsEntryHintWithoutTitle()
    {
        var viewModel = Create(FakeApi.Returning(Page()));

        Assert.True(viewModel.ShowEmptyState);
        Assert.False(viewModel.HasEmptyTitle);
        Assert.Equal(string.Empty, viewModel.EmptyTitle);
        Assert.Equal("Введите город и нажмите «Найти»", viewModel.EmptyDescription);
    }

    [Fact]
    public async Task SearchAsync_EmptyResultWithCity_ShowsCityHint()
    {
        var viewModel = Create(FakeApi.Returning(Page()));

        viewModel.City = "Тюмень";

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.True(viewModel.ShowEmptyState);
        Assert.Equal("В этом городе никого не нашли", viewModel.EmptyTitle);
        Assert.Equal(
            "Проверьте написание — город учитывается точно, например «Москва».",
            viewModel.EmptyDescription);
    }

    [Fact]
    public async Task SearchAsync_EmptyResultWithDate_ShowsDateHint()
    {
        var viewModel = Create(FakeApi.Returning(Page()));

        viewModel.SelectedDate = Today.AddDays(1).ToDateTime(TimeOnly.MinValue);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal("На выбранную дату никого не нашли", viewModel.EmptyTitle);
        Assert.Equal(
            "Фильтр оставляет мастеров с рабочим днём в этот день недели. Попробуйте другую дату.",
            viewModel.EmptyDescription);
    }

    [Fact]
    public async Task SearchAsync_EmptyResultWithChoiceFilter_ShowsFiltersHint()
    {
        var viewModel = Create(FakeApi.Returning(Page()));

        viewModel.AdditionalService = "борода";

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal("С такими фильтрами никого не нашли", viewModel.EmptyTitle);
        Assert.Equal(
            "Попробуйте другое время, специализацию, услугу, дополнительную услугу или тип заведения.",
            viewModel.EmptyDescription);
    }

    [Fact]
    public async Task SearchAsync_EmptyResultWithTime_ShowsTimeHint()
    {
        var viewModel = Create(FakeApi.Returning(Page()));

        // Время подставляет сегодняшнюю дату, но подсказка говорит о времени: оно точнее.
        viewModel.SelectedTime = new TimeSpan(14, 30, 0);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal("На выбранное время никого не нашли", viewModel.EmptyTitle);
        Assert.Equal(
            "В это время мастера заняты или не работают. Попробуйте другое время или дату.",
            viewModel.EmptyDescription);
    }

    [Fact]
    public async Task SearchAsync_WithSalonTypeOnly_ShowsFiltersHint()
    {
        var api = FakeApi.Returning(Page());
        var viewModel = Create(api);

        // Город не заполняем: «Москву» подставляет только InitializeAsync, а проверка — про тип.
        viewModel.SelectedSalonTypeOption = viewModel.SalonTypeOptions[4];

        await viewModel.SearchCommand.ExecuteAsync(null);

        var filters = Assert.Single(api.SearchCalls);

        // Один тип заведения — уже выбор: пустая выдача объясняет его новым текстом.
        Assert.Equal(SalonType.BeautySalon, filters.SalonType);
        Assert.Equal(string.Empty, filters.City);
        Assert.True(viewModel.ShowEmptyState);
        Assert.Equal("С такими фильтрами никого не нашли", viewModel.EmptyTitle);
        Assert.Equal(
            "Попробуйте другое время, специализацию, услугу, дополнительную услугу или тип заведения.",
            viewModel.EmptyDescription);
    }

    [Fact]
    public async Task SearchAsync_EmptyResultWithoutFilters_ShowsNoBarbersHint()
    {
        var viewModel = Create(FakeApi.Returning(Page()));

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal("Мастеров пока нет", viewModel.EmptyTitle);
        Assert.Equal("Пока никто не подтверждён. Загляните позже.", viewModel.EmptyDescription);
    }

    [Fact]
    public async Task SearchAsync_Completed_RaisesSearchCompleted()
    {
        var api = FakeApi.Returning(Page());
        var viewModel = Create(api);
        var completed = 0;

        viewModel.SearchCompleted += (_, _) => completed++;

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(1, completed);
    }

    [Fact]
    public async Task SearchAsync_LocationAvailable_SendsCoordinatesAndShowsNearbySort()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса", 1.2)));
        var location = new FakeLocationService(LocationResult.Ok(new GeoPosition(56.8389, 60.6057)));
        var viewModel = Create(api, location);

        await viewModel.SearchCommand.ExecuteAsync(null);

        var filters = Assert.Single(api.SearchCalls);

        Assert.Equal(56.8389, filters.Latitude);
        Assert.Equal(60.6057, filters.Longitude);
        Assert.True(viewModel.ShowNearbySort);
        Assert.False(viewModel.HasLocationHint);
        Assert.Equal(1, location.Calls);
    }

    [Fact]
    public async Task SearchAsync_LocationDenied_SearchesWithoutCoordinatesAndShowsHint()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса")));
        var viewModel = Create(api, new FakeLocationService(LocationResult.Denied()));

        await viewModel.SearchCommand.ExecuteAsync(null);

        var filters = Assert.Single(api.SearchCalls);

        Assert.Null(filters.Latitude);
        Assert.Null(filters.Longitude);
        Assert.True(viewModel.HasLocationHint);
        Assert.Equal(
            "Геопозиция недоступна — показываем всех мастеров. Разрешите доступ в настройках телефона.",
            viewModel.LocationHint);
        Assert.False(viewModel.ShowNearbySort);
        // Отказ в геопозиции не блокирует поиск: выдача та же, просто без расстояний.
        Assert.Single(viewModel.Barbers);
    }

    [Fact]
    public async Task SearchAsync_LocationUnavailable_SearchesWithoutCoordinatesAndShowsHint()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса")));
        var viewModel = Create(api, new FakeLocationService(LocationResult.Unavailable()));

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Null(Assert.Single(api.SearchCalls).Latitude);
        Assert.True(viewModel.HasLocationHint);
        Assert.Equal(
            "Не удалось определить геопозицию — показываем всех мастеров.",
            viewModel.LocationHint);
    }

    [Fact]
    public async Task SearchAsync_LocationPresentButServerWithoutDistances_DoesNotClaimNearbySort()
    {
        // Старый сервер проигнорирует координаты и вернёт рейтинговый порядок без distanceKm:
        // подпись «сначала ближайшие» тогда была бы ложью.
        var api = FakeApi.Returning(Page(Barber("Алиса")));
        var viewModel = Create(api, new FakeLocationService(LocationResult.Ok(new GeoPosition(56.84, 60.61))));

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.False(viewModel.ShowNearbySort);
        Assert.False(viewModel.HasLocationHint);
    }

    [Fact]
    public async Task SearchAsync_SecondSearch_DoesNotReadLocationAgain()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса")));
        var location = new FakeLocationService(LocationResult.Denied());
        var viewModel = Create(api, location);

        await viewModel.SearchCommand.ExecuteAsync(null);
        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(1, location.Calls);
        Assert.Equal(2, api.SearchCalls.Count);
    }

    [Fact]
    public async Task RetryLocationCommand_AfterDenial_ReadsLocationAgainAndSendsCoordinates()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса", 0.4)));
        var location = new FakeLocationService(LocationResult.Denied());
        var viewModel = Create(api, location);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasLocationHint);

        location.Result = LocationResult.Ok(new GeoPosition(55.75, 37.62));

        await viewModel.RetryLocationCommand.ExecuteAsync(null);

        Assert.Equal(2, location.Calls);
        Assert.Equal(55.75, api.SearchCalls[^1].Latitude);
        Assert.Equal(37.62, api.SearchCalls[^1].Longitude);
        Assert.False(viewModel.HasLocationHint);
        Assert.True(viewModel.ShowNearbySort);
    }

    [Fact]
    public async Task InitializeAsync_LocationAvailable_FillsCityFromGeocoder()
    {
        var api = FakeApi.Returning(Page());
        var location = new FakeLocationService(LocationResult.Ok(new GeoPosition(56.8389, 60.6057)));
        var cityLocator = new FakeCityLocator { City = "Екатеринбург" };
        var viewModel = Create(api, location, cityLocator);

        await viewModel.InitializeAsync();
        await viewModel.CityFillCompletion;

        Assert.Equal("Екатеринбург", viewModel.City);
        // Геокодер получил ту самую точку, которую прочитал сервис геопозиции.
        Assert.Equal(new GeoPosition(56.8389, 60.6057), Assert.Single(cityLocator.Positions));
        Assert.False(viewModel.IsCityLocating);
        Assert.Equal(1, location.Calls);
    }

    [Fact]
    public async Task InitializeAsync_GeocoderReturnsPrefixedCity_StripsPrefix()
    {
        var api = FakeApi.Returning(Page());
        var location = new FakeLocationService(LocationResult.Ok(new GeoPosition(55.79, 49.12)));
        var cityLocator = new FakeCityLocator { City = "г. Казань" };
        var viewModel = Create(api, location, cityLocator);

        await viewModel.InitializeAsync();
        await viewModel.CityFillCompletion;

        // В поле идёт голое имя: сервер сравнивает город точно, «г. Казань» не нашло бы салон.
        Assert.Equal("Казань", viewModel.City);
    }

    [Fact]
    public async Task InitializeAsync_LocationDenied_FillsDefaultCity()
    {
        var api = FakeApi.Returning(Page());
        var cityLocator = new FakeCityLocator { City = "Казань" };
        var viewModel = Create(api, new FakeLocationService(LocationResult.Denied()), cityLocator);

        await viewModel.InitializeAsync();
        await viewModel.CityFillCompletion;

        Assert.Equal("Москва", viewModel.City);
        // Без координат геокодеру нечего определять: его не зовут вовсе.
        Assert.Empty(cityLocator.Positions);
        Assert.False(viewModel.IsCityLocating);
    }

    [Fact]
    public async Task InitializeAsync_LocationUnavailable_FillsDefaultCity()
    {
        var api = FakeApi.Returning(Page());
        var cityLocator = new FakeCityLocator { City = "Казань" };
        var viewModel = Create(api, new FakeLocationService(LocationResult.Unavailable()), cityLocator);

        await viewModel.InitializeAsync();
        await viewModel.CityFillCompletion;

        Assert.Equal("Москва", viewModel.City);
        Assert.Empty(cityLocator.Positions);
    }

    [Fact]
    public async Task InitializeAsync_GeocoderReturnsNull_FillsDefaultCity()
    {
        var api = FakeApi.Returning(Page());
        var location = new FakeLocationService(LocationResult.Ok(new GeoPosition(55.75, 37.62)));
        var viewModel = Create(api, location, new FakeCityLocator());

        await viewModel.InitializeAsync();
        await viewModel.CityFillCompletion;

        Assert.Equal("Москва", viewModel.City);
        Assert.Equal("Москва", SearchViewModel.DefaultCity);
    }

    [Fact]
    public async Task InitializeAsync_GeocoderThrows_FillsDefaultCity()
    {
        var api = FakeApi.Returning(Page());
        var location = new FakeLocationService(LocationResult.Ok(new GeoPosition(55.75, 37.62)));
        var cityLocator = new FakeCityLocator
        {
            Failure = new HttpRequestException("geocoder is down"),
        };
        var viewModel = Create(api, location, cityLocator);

        await viewModel.InitializeAsync();
        await viewModel.CityFillCompletion;

        // Сбой геокодера — это подсказка поля, а не ошибка экрана.
        Assert.Equal("Москва", viewModel.City);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.IsCityLocating);
    }

    [Fact]
    public async Task InitializeAsync_CityEnteredByUser_KeepsUserCity()
    {
        var api = FakeApi.Returning(Page());
        var location = new FakeLocationService(LocationResult.Ok(new GeoPosition(55.79, 49.12)));
        var cityLocator = new FakeCityLocator { City = "Казань" };
        var viewModel = Create(api, location, cityLocator);

        viewModel.City = "Тюмень";

        await viewModel.InitializeAsync();
        await viewModel.CityFillCompletion;

        // Автоподстановка не перетирает город, который человек набрал сам.
        Assert.Equal("Тюмень", viewModel.City);
    }

    [Fact]
    public async Task InitializeAsync_AutomaticCity_DoesNotRequestSuggestions()
    {
        var api = FakeApi.Returning(Page());
        var location = new FakeLocationService(LocationResult.Ok(new GeoPosition(55.79, 49.12)));
        var cityLocator = new FakeCityLocator { City = "Казань" };
        var viewModel = Create(api, location, cityLocator);

        await viewModel.InitializeAsync();
        await viewModel.CityFillCompletion;

        // Программная подстановка — не ввод: список подсказок при запуске вкладки не открывается.
        Assert.Equal("Казань", viewModel.City);
        Assert.Empty(api.CitySuggestionQueries);
        Assert.False(viewModel.CitySuggestions.IsVisible);
    }

    [Fact]
    public async Task SearchAsync_AfterCityAutoFill_SendsCityAndCoordinatesWithoutSecondRead()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса", 0.4)));
        var location = new FakeLocationService(LocationResult.Ok(new GeoPosition(55.79, 49.12)));
        var cityLocator = new FakeCityLocator { City = "Казань" };
        var viewModel = Create(api, location, cityLocator);

        await viewModel.InitializeAsync();
        await viewModel.CityFillCompletion;

        await viewModel.SearchCommand.ExecuteAsync(null);

        var filters = Assert.Single(api.SearchCalls);

        // Автоподстановка переиспользует уже прочитанную точку: второго разрешения и GPS нет.
        Assert.Equal("Казань", filters.City);
        Assert.Equal(55.79, filters.Latitude);
        Assert.Equal(49.12, filters.Longitude);
        Assert.Equal(1, location.Calls);
        Assert.Equal(1, cityLocator.Calls);
    }

    [Fact]
    public async Task InitializeAsync_SecondCall_DoesNotLocateCityAgain()
    {
        var api = FakeApi.Returning(Page());
        var location = new FakeLocationService(LocationResult.Ok(new GeoPosition(55.79, 49.12)));
        var cityLocator = new FakeCityLocator { City = "Казань" };
        var viewModel = Create(api, location, cityLocator);

        await viewModel.InitializeAsync();
        await viewModel.CityFillCompletion;

        await viewModel.InitializeAsync();
        await viewModel.CityFillCompletion;

        // Экран читает геопозицию один раз за жизнь, а не при каждом появлении вкладки.
        Assert.Equal(1, location.Calls);
        Assert.Equal(1, cityLocator.Calls);
        Assert.Equal("Казань", viewModel.City);
    }

    [Fact]
    public async Task RetryLocationCommand_AfterDeniedFirstAttempt_ReplacesDefaultCity()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса", 0.4)));
        var location = new FakeLocationService(LocationResult.Denied());
        var cityLocator = new FakeCityLocator { City = "Казань" };
        var viewModel = Create(api, location, cityLocator);

        await viewModel.InitializeAsync();
        await viewModel.CityFillCompletion;

        Assert.Equal("Москва", viewModel.City);
        Assert.Equal(1, location.Calls);

        // Человек разрешил доступ в настройках и нажал «Повторить»: «Москва» уступает городу.
        location.Result = LocationResult.Ok(new GeoPosition(55.79, 49.12));

        await viewModel.RetryLocationCommand.ExecuteAsync(null);

        Assert.Equal(2, location.Calls);
        Assert.Equal("Казань", viewModel.City);
        Assert.Equal("Казань", api.SearchCalls[^1].City);
        Assert.Equal(55.79, api.SearchCalls[^1].Latitude);
        Assert.Equal(49.12, api.SearchCalls[^1].Longitude);
    }

    [Fact]
    public async Task InitializeAsync_GeocoderPending_ReportsCityLocatingUntilCompletion()
    {
        var api = FakeApi.Returning(Page());
        var location = new FakeLocationService(LocationResult.Ok(new GeoPosition(55.79, 49.12)));
        var gate = new TaskCompletionSource();
        var cityLocator = new FakeCityLocator { City = "Казань", Gate = gate };
        var viewModel = Create(api, location, cityLocator);

        var initialization = viewModel.InitializeAsync();

        // Геокодер ещё думает: поле пустое, а экран объясняет задержку.
        Assert.True(viewModel.IsCityLocating);
        Assert.Equal(string.Empty, viewModel.City);

        gate.SetResult();

        await initialization;
        await viewModel.CityFillCompletion;

        Assert.False(viewModel.IsCityLocating);
        Assert.Equal("Казань", viewModel.City);
    }

    [Fact]
    public async Task StartAutoRetry_TransportFailure_RetriesUntilSuccess()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса")));
        var viewModel = Create(api, autoRetry: FastRetry());

        api.Respond = call => call < 3
            ? Task.FromException<PagedResponse<BarberSearchItemResponse>>(new HttpRequestException("refused"))
            : Task.FromResult(Page(Barber("Алиса")));

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasError);

        viewModel.StartAutoRetry();
        await viewModel.AutoRetryCompletion;

        Assert.Equal(3, viewModel.AutoRetry.Attempts);
        Assert.Single(viewModel.Barbers);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.IsAutoRetrying);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task StartAutoRetry_TerminalFailure_DoesNotStart(HttpStatusCode statusCode)
    {
        var api = FakeApi.Returning(Page());
        api.Respond = _ => Task.FromException<PagedResponse<BarberSearchItemResponse>>(
            new BarberSearchApiException(
                statusCode,
                "Search failed.",
                ["barberSearch.search.failed"],
                new Dictionary<string, string[]>()));

        var viewModel = Create(api, autoRetry: FastRetry());

        await viewModel.SearchCommand.ExecuteAsync(null);

        viewModel.StartAutoRetry();

        Assert.Equal(0, viewModel.AutoRetry.Attempts);
        Assert.False(viewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task StopAutoRetry_WhileWaiting_StopsFurtherAttempts()
    {
        var api = FakeApi.Returning(Page());
        api.Respond = _ => Task.FromException<PagedResponse<BarberSearchItemResponse>>(
            new HttpRequestException("refused"));

        var viewModel = Create(api, autoRetry: StopAfterFirstAttemptRetry());

        await viewModel.SearchCommand.ExecuteAsync(null);

        viewModel.StartAutoRetry();

        Assert.Equal(1, viewModel.AutoRetry.Attempts);
        Assert.True(viewModel.IsAutoRetrying);

        viewModel.StopAutoRetry();
        await viewModel.AutoRetryCompletion;

        Assert.Equal(1, viewModel.AutoRetry.Attempts);
        Assert.False(viewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task SearchCommand_WhileAutoRetrying_LoadsImmediatelyAndSuccessDoesNotRestart()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса")));
        api.Respond = call => call == 0
            ? Task.FromException<PagedResponse<BarberSearchItemResponse>>(new HttpRequestException("refused"))
            : Task.FromResult(Page(Barber("Алиса")));

        var viewModel = Create(api, autoRetry: HangingRetry());

        await viewModel.SearchCommand.ExecuteAsync(null);

        viewModel.StartAutoRetry();

        Assert.True(viewModel.IsAutoRetrying);
        Assert.Equal(0, viewModel.AutoRetry.Attempts);

        // Кнопка «Повторить» — это тот же ручной поиск: цикл останавливается, чтение идёт сразу.
        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(2, api.SearchCalls.Count);
        Assert.Equal(0, viewModel.AutoRetry.Attempts);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Single(viewModel.Barbers);
        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task SearchCommand_WhileAutoRetrying_LoadFailsRetryable_RestartsAndKeepsRetryingUntilSuccess()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса")));
        var restartGate = new TaskCompletionSource();
        var silentAttempt = new TaskCompletionSource<PagedResponse<BarberSearchItemResponse>>();

        api.Respond = call => call switch
        {
            0 or 1 => Task.FromException<PagedResponse<BarberSearchItemResponse>>(
                new HttpRequestException("refused")),
            2 => silentAttempt.Task,
            _ => Task.FromResult(Page(Barber("Алиса"))),
        };

        var viewModel = Create(api, autoRetry: StopThenGateRetry(restartGate.Task));

        await viewModel.SearchCommand.ExecuteAsync(null);

        viewModel.StartAutoRetry();

        Assert.True(viewModel.IsAutoRetrying);
        Assert.Equal(0, viewModel.AutoRetry.Attempts);

        // Кнопка при работающем цикле читает сразу: к возврату команды ручной запрос уже ушёл,
        // а перезапущенный цикл ждёт паузы — второго запроса без неё нет.
        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(2, api.SearchCalls.Count);
        Assert.Equal(0, viewModel.AutoRetry.Attempts);
        Assert.True(viewModel.IsAutoRetrying);

        // Повторяемый сбой кнопки возвращает цикл к жизни: первая же тихая попытка падает
        // снова, и цикл не сдаётся, а повторяет до успеха.
        restartGate.SetResult();
        silentAttempt.SetException(new HttpRequestException("refused"));

        await viewModel.AutoRetryCompletion;

        Assert.Equal(2, viewModel.AutoRetry.Attempts);
        Assert.Equal(4, api.SearchCalls.Count);
        Assert.Single(viewModel.Barbers);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task AutoRetry_AfterFormEdit_RetriesTheFailedFilters()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса")));
        var viewModel = Create(api, autoRetry: FastRetry());

        api.Respond = call => call == 0
            ? Task.FromException<PagedResponse<BarberSearchItemResponse>>(new HttpRequestException("refused"))
            : Task.FromResult(Page(Barber("Алиса")));

        viewModel.City = "Тюмень";

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasError);
        Assert.Equal("Тюмень", Assert.Single(api.SearchCalls).City);

        // Правка формы без «Найти»: цикл обязан повторить упавший запрос, а не собрать новый.
        viewModel.City = "Москва";

        viewModel.StartAutoRetry();
        await viewModel.AutoRetryCompletion;

        Assert.Equal(2, api.SearchCalls.Count);
        Assert.Equal("Тюмень", api.SearchCalls[1].City);
        Assert.Equal("Москва", viewModel.City);
        Assert.Null(viewModel.ErrorMessage);

        // Только «Найти» превращает правку формы в запрос — теперь с новым городом.
        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal("Москва", api.SearchCalls[^1].City);
    }

    [Fact]
    public async Task AutoRetry_FailedSilentAttempt_KeepsErrorMessage()
    {
        var api = FakeApi.Returning(Page());
        var pending = new TaskCompletionSource<PagedResponse<BarberSearchItemResponse>>();
        var viewModel = Create(api, autoRetry: StopAfterFirstAttemptRetry());

        api.Respond = _ => Task.FromException<PagedResponse<BarberSearchItemResponse>>(
            new HttpRequestException("refused"));

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal("Нет связи с сервером. Проверьте подключение и повторите попытку.", viewModel.ErrorMessage);

        // Попытка висит: тихий режим не имеет права стереть ошибку на старте, иначе экран
        // мигал бы пустым состоянием на каждой паузе между повторами.
        api.Respond = _ => pending.Task;

        viewModel.StartAutoRetry();

        Assert.Equal(1, viewModel.AutoRetry.Attempts);
        Assert.Equal("Нет связи с сервером. Проверьте подключение и повторите попытку.", viewModel.ErrorMessage);
        Assert.True(viewModel.HasError);
        Assert.False(viewModel.ShowEmptyState);

        pending.SetException(new HttpRequestException("refused"));

        Assert.Equal("Нет связи с сервером. Проверьте подключение и повторите попытку.", viewModel.ErrorMessage);
        Assert.True(viewModel.HasError);

        viewModel.StopAutoRetry();
        await viewModel.AutoRetryCompletion;

        Assert.False(viewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task AutoRetry_Timeout_ShowsNetworkText()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса")));
        var viewModel = Create(api, autoRetry: FastRetry());

        api.Respond = call => call == 0
            ? Task.FromException<PagedResponse<BarberSearchItemResponse>>(new TaskCanceledException("timeout"))
            : Task.FromResult(Page(Barber("Алиса")));

        await viewModel.SearchCommand.ExecuteAsync(null);

        // Таймаут HttpClient приходит отменой, но токен жив: для человека это «нет связи»,
        // а не тихая отмена. Раньше этот случай проглатывался.
        Assert.Equal("Нет связи с сервером. Проверьте подключение и повторите попытку.", viewModel.ErrorMessage);

        viewModel.StartAutoRetry();
        await viewModel.AutoRetryCompletion;

        Assert.Equal(1, viewModel.AutoRetry.Attempts);
        Assert.Single(viewModel.Barbers);
        Assert.False(viewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task IsAutoRetrying_TogglesWithLoopState()
    {
        var api = FakeApi.Returning(Page());
        api.Respond = _ => Task.FromException<PagedResponse<BarberSearchItemResponse>>(
            new HttpRequestException("refused"));

        var viewModel = Create(api, autoRetry: HangingRetry());

        await viewModel.SearchCommand.ExecuteAsync(null);

        viewModel.StartAutoRetry();
        Assert.True(viewModel.IsAutoRetrying);

        viewModel.StopAutoRetry();
        Assert.False(viewModel.IsAutoRetrying);

        await viewModel.AutoRetryCompletion;
    }

    [Fact]
    public async Task SearchCommand_WhenPageHidden_DoesNotStartAutoRetry()
    {
        var api = FakeApi.Returning(Page());
        api.Respond = _ => Task.FromException<PagedResponse<BarberSearchItemResponse>>(
            new HttpRequestException("refused"));

        var viewModel = Create(api, autoRetry: FastRetry());

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasError);

        // Кнопка «Повторить» — та же команда поиска; страница не сообщала о видимости, значит
        // фон не включается и на скрытом экране сеть не опрашивается.
        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(0, viewModel.AutoRetry.Attempts);
        Assert.False(viewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task StartAutoRetry_CatalogsTransportFailure_RetriesUntilSuccess()
    {
        var api = FakeApi.Returning(Page());
        api.SpecializationsRespond = call => call < 2 ? SpecializationsRefused() : SpecializationsOk();
        api.HairServicesRespond = call => call < 2 ? HairServicesRefused() : HairServicesOk();

        var viewModel = Create(api, catalogsAutoRetry: FastRetry());

        await viewModel.InitializeAsync();

        Assert.True(viewModel.HasCatalogsError);

        viewModel.StartAutoRetry();
        await viewModel.CatalogsAutoRetryCompletion;

        Assert.Equal(2, viewModel.CatalogsAutoRetry.Attempts);
        Assert.False(viewModel.HasCatalogsError);
        Assert.True(viewModel.IsCatalogsEnabled);
        Assert.Equal("Классика", Assert.Single(SpecializationOptions(viewModel)).DisplayText);
        Assert.Equal("Стрижка", Assert.Single(HairServiceOptions(viewModel)).DisplayText);
        Assert.False(viewModel.IsCatalogsAutoRetrying);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task StartAutoRetry_CatalogsTerminalFailure_DoesNotStart(HttpStatusCode statusCode)
    {
        var api = FakeApi.Returning(Page());
        api.CatalogFailure = ApiError(statusCode);

        var viewModel = Create(api, catalogsAutoRetry: FastRetry());

        await viewModel.InitializeAsync();

        viewModel.StartAutoRetry();

        Assert.Equal(0, viewModel.CatalogsAutoRetry.Attempts);
        Assert.False(viewModel.IsCatalogsAutoRetrying);
        Assert.Equal("Не удалось загрузить фильтры.", viewModel.CatalogsErrorText);
    }

    [Fact]
    public async Task ColdStartOffline_CatalogsTransportFailure_Visible_RecoversThroughLoop()
    {
        var gate = new TaskCompletionSource();
        var api = FakeApi.Returning(Page());
        api.SpecializationsRespond = call => call < 2 ? SpecializationsRefused() : SpecializationsOk();
        api.HairServicesRespond = call => call < 2 ? HairServicesRefused() : HairServicesOk();

        var viewModel = Create(api, catalogsAutoRetry: GatedRetry(gate.Task));

        // Страница видна до первой загрузки — как в OnAppearing у SearchPage.
        viewModel.StartAutoRetry();

        await viewModel.InitializeAsync();

        Assert.True(viewModel.HasCatalogsError);
        Assert.True(viewModel.IsCatalogsAutoRetrying);
        Assert.Equal(0, viewModel.CatalogsAutoRetry.Attempts);

        // Сеть вернулась: оба справочника отвечают.
        api.SpecializationsRespond = _ => SpecializationsOk();
        api.HairServicesRespond = _ => HairServicesOk();

        gate.SetResult();

        await viewModel.CatalogsAutoRetryCompletion;

        Assert.Equal(1, viewModel.CatalogsAutoRetry.Attempts);
        Assert.False(viewModel.HasCatalogsError);
        Assert.True(viewModel.IsCatalogsEnabled);
        Assert.False(viewModel.IsCatalogsAutoRetrying);
        Assert.Equal("Классика", Assert.Single(SpecializationOptions(viewModel)).DisplayText);
        Assert.Equal("Стрижка", Assert.Single(HairServiceOptions(viewModel)).DisplayText);
    }

    [Fact]
    public async Task StopAutoRetry_CatalogsWhileWaiting_StopsFurtherAttempts()
    {
        var api = FakeApi.Returning(Page());
        api.CatalogFailure = new HttpRequestException("refused");

        var viewModel = Create(api, catalogsAutoRetry: StopAfterFirstAttemptRetry());

        await viewModel.InitializeAsync();

        viewModel.StartAutoRetry();

        Assert.Equal(1, viewModel.CatalogsAutoRetry.Attempts);
        Assert.True(viewModel.IsCatalogsAutoRetrying);

        viewModel.StopAutoRetry();
        await viewModel.CatalogsAutoRetryCompletion;

        Assert.Equal(1, viewModel.CatalogsAutoRetry.Attempts);
        Assert.False(viewModel.IsCatalogsAutoRetrying);
    }

    [Fact]
    public async Task RetryCatalogsCommand_WhileAutoRetrying_LoadsImmediatelyAndSuccessDoesNotRestart()
    {
        var api = FakeApi.Returning(Page());
        api.CatalogFailure = new HttpRequestException("refused");

        var viewModel = Create(api, catalogsAutoRetry: HangingRetry());

        await viewModel.InitializeAsync();

        viewModel.StartAutoRetry();

        Assert.True(viewModel.IsCatalogsAutoRetrying);
        Assert.Equal(0, viewModel.CatalogsAutoRetry.Attempts);

        api.CatalogFailure = null;
        api.Specializations = [new SpecializationResponse(SpecializationId, "Классика", null)];
        api.HairServices = [new HairServiceResponse(HairServiceId, "Стрижка", ServiceCategory.Haircut, 40, null)];

        // Кнопка «Повторить» — та же загрузка справочников: цикл останавливается, чтение идёт сразу.
        await viewModel.RetryCatalogsCommand.ExecuteAsync(null);

        Assert.Equal(2, api.SpecializationCalls);
        Assert.Equal(0, viewModel.CatalogsAutoRetry.Attempts);
        Assert.False(viewModel.IsCatalogsAutoRetrying);
        Assert.False(viewModel.HasCatalogsError);
        Assert.Equal("Классика", Assert.Single(SpecializationOptions(viewModel)).DisplayText);
    }

    [Fact]
    public async Task RetryCatalogsCommand_WhileAutoRetrying_LoadFailsRetryable_RestartsAndKeepsRetryingUntilSuccess()
    {
        var api = FakeApi.Returning(Page());
        var restartGate = new TaskCompletionSource();
        var silentAttempt = new TaskCompletionSource<IReadOnlyList<SpecializationResponse>>();

        api.SpecializationsRespond = call => call switch
        {
            0 or 1 => SpecializationsRefused(),
            2 => silentAttempt.Task,
            _ => SpecializationsOk(),
        };
        api.HairServicesRespond = call => call < 2 ? HairServicesRefused() : HairServicesOk();

        var viewModel = Create(api, catalogsAutoRetry: StopThenGateRetry(restartGate.Task));

        await viewModel.InitializeAsync();

        viewModel.StartAutoRetry();

        Assert.True(viewModel.IsCatalogsAutoRetrying);
        Assert.Equal(0, viewModel.CatalogsAutoRetry.Attempts);

        // Кнопка при работающем цикле читает сразу: к возврату команды запрос уже ушёл,
        // а перезапущенный цикл ждёт паузы — второго запроса без неё нет.
        await viewModel.RetryCatalogsCommand.ExecuteAsync(null);

        Assert.Equal(2, api.SpecializationCalls);
        Assert.Equal(0, viewModel.CatalogsAutoRetry.Attempts);
        Assert.True(viewModel.IsCatalogsAutoRetrying);

        // Повторяемый сбой кнопки возвращает цикл к жизни: первая же тихая попытка падает
        // снова, и цикл повторяет её до успеха.
        restartGate.SetResult();
        silentAttempt.SetException(new HttpRequestException("refused"));

        await viewModel.CatalogsAutoRetryCompletion;

        Assert.Equal(2, viewModel.CatalogsAutoRetry.Attempts);
        Assert.Equal(4, api.SpecializationCalls);
        Assert.False(viewModel.HasCatalogsError);
        Assert.Equal("Классика", Assert.Single(SpecializationOptions(viewModel)).DisplayText);
        Assert.False(viewModel.IsCatalogsAutoRetrying);
    }

    [Fact]
    public async Task AutoRetry_CatalogsFailedSilentAttempt_KeepsErrorAndLoadedCatalog()
    {
        var api = FakeApi.Returning(Page());
        var silentAttempt = new TaskCompletionSource<IReadOnlyList<HairServiceResponse>>();

        api.SpecializationsRespond = _ => SpecializationsOk();
        api.HairServicesRespond = call => call == 0 ? HairServicesRefused() : silentAttempt.Task;

        var viewModel = Create(api, catalogsAutoRetry: StopAfterFirstAttemptRetry());

        await viewModel.InitializeAsync();

        Assert.True(viewModel.HasCatalogsError);
        Assert.Equal("Нет связи с сервером. Проверьте подключение и повторите попытку.", viewModel.CatalogsErrorText);
        Assert.Equal("Классика", Assert.Single(SpecializationOptions(viewModel)).DisplayText);

        viewModel.StartAutoRetry();

        // Попытка висит: тихий режим не имеет права стереть ни причину, ни загруженный справочник,
        // иначе экран мигал бы формой на каждой паузе между повторами.
        Assert.Equal(1, viewModel.CatalogsAutoRetry.Attempts);
        Assert.Equal("Нет связи с сервером. Проверьте подключение и повторите попытку.", viewModel.CatalogsErrorText);
        Assert.True(viewModel.HasCatalogsError);
        Assert.Equal("Классика", Assert.Single(SpecializationOptions(viewModel)).DisplayText);
        Assert.False(viewModel.IsCatalogsLoading);
        Assert.Equal(1, api.SpecializationCalls);

        silentAttempt.SetException(new HttpRequestException("refused"));

        Assert.True(viewModel.HasCatalogsError);
        Assert.Equal("Классика", Assert.Single(SpecializationOptions(viewModel)).DisplayText);

        viewModel.StopAutoRetry();
        await viewModel.CatalogsAutoRetryCompletion;

        Assert.False(viewModel.IsCatalogsAutoRetrying);
    }

    [Fact]
    public async Task StopAutoRetry_DuringCatalogsSilentAttempt_KeepsError()
    {
        var api = FakeApi.Returning(Page());
        var silentAttempt = new TaskCompletionSource<IReadOnlyList<HairServiceResponse>>();

        api.SpecializationsRespond = _ => SpecializationsOk();
        api.HairServicesRespond = call => call == 0 ? HairServicesRefused() : silentAttempt.Task;

        var viewModel = Create(api, catalogsAutoRetry: StopAfterFirstAttemptRetry());

        await viewModel.InitializeAsync();

        viewModel.StartAutoRetry();

        viewModel.StopAutoRetry();

        // Отмена попытки не оставляет форму пустой: причина, кнопка и загруженный справочник живы.
        Assert.True(viewModel.HasCatalogsError);
        Assert.Equal("Нет связи с сервером. Проверьте подключение и повторите попытку.", viewModel.CatalogsErrorText);
        Assert.Equal("Классика", Assert.Single(SpecializationOptions(viewModel)).DisplayText);
        Assert.False(viewModel.IsCatalogsAutoRetrying);

        silentAttempt.SetCanceled();
        await viewModel.CatalogsAutoRetryCompletion;
    }

    [Fact]
    public async Task AutoRetry_CatalogsTimeout_ShowsNetworkText()
    {
        var api = FakeApi.Returning(Page());
        api.CatalogFailure = new TaskCanceledException("timeout");

        var viewModel = Create(api, catalogsAutoRetry: FastRetry());

        await viewModel.InitializeAsync();

        // Таймаут HttpClient приходит отменой, но токен жив: для человека это «нет связи».
        Assert.Equal("Нет связи с сервером. Проверьте подключение и повторите попытку.", viewModel.CatalogsErrorText);

        api.CatalogFailure = null;

        viewModel.StartAutoRetry();
        await viewModel.CatalogsAutoRetryCompletion;

        Assert.Equal(1, viewModel.CatalogsAutoRetry.Attempts);
        Assert.False(viewModel.HasCatalogsError);
        Assert.False(viewModel.IsCatalogsAutoRetrying);
    }

    [Fact]
    public async Task IsCatalogsAutoRetrying_TogglesWithLoopState()
    {
        var api = FakeApi.Returning(Page());
        api.CatalogFailure = new HttpRequestException("refused");

        var viewModel = Create(api, catalogsAutoRetry: HangingRetry());

        await viewModel.InitializeAsync();

        viewModel.StartAutoRetry();
        Assert.True(viewModel.IsCatalogsAutoRetrying);

        viewModel.StopAutoRetry();
        Assert.False(viewModel.IsCatalogsAutoRetrying);

        await viewModel.CatalogsAutoRetryCompletion;
    }

    [Fact]
    public async Task AutoRetry_AfterServicesFailure_RetriesOnlyFailedCatalog()
    {
        var api = FakeApi.Returning(Page());

        api.SpecializationsRespond = _ => SpecializationsOk();
        api.HairServicesFailure = new HttpRequestException("refused");

        var viewModel = Create(api, catalogsAutoRetry: FastRetry());

        await viewModel.InitializeAsync();

        Assert.True(viewModel.HasCatalogsError);
        Assert.Equal("Классика", Assert.Single(SpecializationOptions(viewModel)).DisplayText);
        Assert.Equal(1, api.SpecializationCalls);
        Assert.Equal(1, api.HairServiceCalls);

        api.HairServicesFailure = null;
        api.HairServices = [new HairServiceResponse(HairServiceId, "Стрижка", ServiceCategory.Haircut, 40, null)];

        viewModel.StartAutoRetry();
        await viewModel.CatalogsAutoRetryCompletion;

        // Снимок — какие из двух запросов упали: удавшаяся специализация заново не читается.
        Assert.Equal(1, api.SpecializationCalls);
        Assert.Equal(2, api.HairServiceCalls);
        Assert.Equal(1, viewModel.CatalogsAutoRetry.Attempts);
        Assert.False(viewModel.HasCatalogsError);
        Assert.Equal("Стрижка", Assert.Single(HairServiceOptions(viewModel)).DisplayText);
    }

    [Fact]
    public async Task AutoRetry_CatalogsFailure_DoesNotStartResultsRetry()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса")));

        api.SpecializationsRespond = call => call == 0 ? SpecializationsRefused() : SpecializationsOk();
        api.HairServicesRespond = call => call == 0 ? HairServicesRefused() : HairServicesOk();

        var viewModel = Create(api, autoRetry: FastRetry(), catalogsAutoRetry: FastRetry());

        await viewModel.InitializeAsync();

        viewModel.StartAutoRetry();

        Assert.False(viewModel.AutoRetry.IsRunning);
        Assert.Equal(0, viewModel.AutoRetry.Attempts);

        await viewModel.CatalogsAutoRetryCompletion;

        // Сбой справочников не включает повтор выдачи: это два независимых чтения.
        Assert.Equal(0, viewModel.AutoRetry.Attempts);
        Assert.Empty(api.SearchCalls);
        Assert.Empty(viewModel.Barbers);
        Assert.False(viewModel.HasCatalogsError);
    }

    [Fact]
    public async Task AutoRetry_ResultsFailure_DoesNotRetryCatalogs()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса")));
        api.Respond = call => call == 0
            ? Task.FromException<PagedResponse<BarberSearchItemResponse>>(new HttpRequestException("refused"))
            : Task.FromResult(Page(Barber("Алиса")));
        api.Specializations = [new SpecializationResponse(SpecializationId, "Классика", null)];
        api.HairServices = [new HairServiceResponse(HairServiceId, "Стрижка", ServiceCategory.Haircut, 40, null)];

        var viewModel = Create(api, autoRetry: FastRetry(), catalogsAutoRetry: FastRetry());

        await viewModel.InitializeAsync();
        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasError);

        viewModel.StartAutoRetry();
        await viewModel.AutoRetryCompletion;

        // Сбой выдачи не трогает справочники: второй цикл не делает ни одной попытки.
        Assert.Equal(1, api.SpecializationCalls);
        Assert.Equal(1, api.HairServiceCalls);
        Assert.Equal(0, viewModel.CatalogsAutoRetry.Attempts);
        Assert.False(viewModel.HasCatalogsError);
        Assert.Single(viewModel.Barbers);
    }

    [Fact]
    public async Task StartAutoRetry_RateLimitedCatalogs_DoesNotStart()
    {
        var api = FakeApi.Returning(Page());
        api.CatalogFailure = ApiError(HttpStatusCode.TooManyRequests);

        var viewModel = Create(api, catalogsAutoRetry: FastRetry());

        await viewModel.InitializeAsync();

        Assert.Equal("Слишком много запросов. Подождите минуту и повторите.", viewModel.CatalogsErrorText);

        viewModel.StartAutoRetry();

        // 429 в справочниках не повторяется: лимитер просит подождать, и текст остаётся на экране.
        Assert.Equal(0, viewModel.CatalogsAutoRetry.Attempts);
        Assert.False(viewModel.IsCatalogsAutoRetrying);
        Assert.Equal("Слишком много запросов. Подождите минуту и повторите.", viewModel.CatalogsErrorText);
    }

    [Fact]
    public async Task AutoRetry_TerminalAfterRetryable_DoesNotRestart()
    {
        var api = FakeApi.Returning(Page());
        api.Respond = call => call == 0
            ? Task.FromException<PagedResponse<BarberSearchItemResponse>>(new HttpRequestException("refused"))
            : Task.FromException<PagedResponse<BarberSearchItemResponse>>(ApiError(HttpStatusCode.NotFound));

        var viewModel = Create(api, autoRetry: HangingRetry());

        await viewModel.SearchCommand.ExecuteAsync(null);

        viewModel.StartAutoRetry();

        Assert.True(viewModel.IsAutoRetrying);

        // Кнопка при работающем цикле читает сразу — и получает окончательный отказ. Старый
        // «транспорт» не должен оживить цикл на отказе, который не изменится.
        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(0, viewModel.AutoRetry.Attempts);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Equal("Не удалось загрузить мастеров.", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task AutoRetry_CatalogsTerminalAfterRetryable_DoesNotRestart()
    {
        var api = FakeApi.Returning(Page());
        api.CatalogFailure = new HttpRequestException("refused");

        var viewModel = Create(api, catalogsAutoRetry: HangingRetry());

        await viewModel.InitializeAsync();

        viewModel.StartAutoRetry();

        Assert.True(viewModel.IsCatalogsAutoRetrying);

        api.CatalogFailure = ApiError(HttpStatusCode.NotFound);

        await viewModel.RetryCatalogsCommand.ExecuteAsync(null);

        Assert.Equal(0, viewModel.CatalogsAutoRetry.Attempts);
        Assert.False(viewModel.IsCatalogsAutoRetrying);
        Assert.Equal("Не удалось загрузить фильтры.", viewModel.CatalogsErrorText);
    }

    /// <summary>
    /// Снимок со всеми фильтрами и координатами восстанавливает форму целиком и выполняет
    /// ровно один поиск — тот же, что уходил в сеть до перезапуска.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_SavedSearch_RestoresEveryFilterAndSearchesOnce()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса")));
        api.Specializations = [Specialization(SpecializationId, "Классика")];
        api.HairServices = [HairService(HairServiceId, "Стрижка", SpecializationId)];

        var location = new FakeLocationService(LocationResult.Ok(new GeoPosition(56.8389, 60.6057)));
        var cityLocator = new FakeCityLocator { City = "Тюмень" };
        var store = new InMemorySearchStateStore(Snapshot(
            city: "Тюмень",
            date: Today.AddDays(2),
            specializationId: SpecializationId,
            hairServiceId: HairServiceId,
            time: new TimeOnly(14, 30),
            additionalService: "борода",
            salonType: SalonType.Barbershop,
            latitude: 56.8389,
            longitude: 60.6057));

        var viewModel = Create(api, location, cityLocator, stateStore: store);

        await viewModel.InitializeAsync();

        Assert.Equal("Тюмень", viewModel.City);
        Assert.Equal(Today.AddDays(2).ToDateTime(TimeOnly.MinValue), viewModel.SelectedDate);
        Assert.Equal(new TimeSpan(14, 30, 0), viewModel.SelectedTime);
        Assert.Equal("борода", viewModel.AdditionalService);
        Assert.Equal(SalonType.Barbershop, viewModel.SelectedSalonTypeOption?.Type);
        Assert.Equal(SpecializationId, viewModel.SelectedSpecialization?.Id);
        Assert.Equal(HairServiceId, viewModel.SelectedHairService?.Id);

        var filters = Assert.Single(api.SearchCalls);
        Assert.Equal("Тюмень", filters.City);
        Assert.Equal(Today.AddDays(2), filters.Date);
        Assert.Equal(new TimeOnly(14, 30), filters.Time);
        Assert.Equal(SpecializationId, filters.SpecializationId);
        Assert.Equal(HairServiceId, filters.HairServiceId);
        Assert.Equal("борода", filters.AdditionalService);
        Assert.Equal(SalonType.Barbershop, filters.SalonType);
        Assert.Equal(56.8389, filters.Latitude);
        Assert.Equal(60.6057, filters.Longitude);

        // Город и координаты взяты из снимка: ни геокодер, ни GPS не вызывались.
        Assert.Equal(0, location.Calls);
        Assert.Equal(0, cityLocator.Calls);
    }

    /// <summary>
    /// Повторный показ вкладки при живом процессе ничего не восстанавливает и не ищет снова.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_SecondCall_DoesNotSearchAgain()
    {
        var api = FakeApi.Returning(Page());
        api.Specializations = [Specialization(SpecializationId, "Классика")];
        api.HairServices = [HairService(HairServiceId, "Стрижка", SpecializationId)];
        var store = new InMemorySearchStateStore(Snapshot(
            city: "Тюмень",
            specializationId: SpecializationId,
            hairServiceId: HairServiceId));

        var viewModel = Create(api, stateStore: store);

        await viewModel.InitializeAsync();

        Assert.Single(api.SearchCalls);

        // Правка формы после восстановления должна пережить обычный возврат на вкладку.
        viewModel.City = "Екатеринбург";

        await viewModel.InitializeAsync();

        Assert.Single(api.SearchCalls);
        Assert.Equal("Екатеринбург", viewModel.City);
        Assert.Equal(SpecializationId, viewModel.SelectedSpecialization?.Id);
    }

    /// <summary>
    /// Снимок старше суток не восстанавливается и удаляется: холодный старт идёт обычным путём.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_ExpiredSavedSearch_IsIgnoredAndCleared()
    {
        var api = FakeApi.Returning(Page());
        var location = new FakeLocationService(LocationResult.Ok(new GeoPosition(56.8389, 60.6057)));
        var cityLocator = new FakeCityLocator { City = "Тюмень" };
        var store = new InMemorySearchStateStore(Snapshot(
            city: "Екатеринбург",
            date: Today.AddDays(2),
            time: new TimeOnly(14, 30),
            additionalService: "борода",
            salonType: SalonType.Barbershop,
            savedAt: SavedAt(TimeSpan.FromHours(25))));

        var viewModel = Create(api, location, cityLocator, stateStore: store);

        await viewModel.InitializeAsync();
        await viewModel.CityFillCompletion;

        // Город подставила геопозиция, а не просроченный снимок; остальные фильтры пусты.
        Assert.Equal("Тюмень", viewModel.City);
        Assert.Null(viewModel.SelectedDate);
        Assert.Null(viewModel.SelectedTime);
        Assert.Equal(string.Empty, viewModel.AdditionalService);
        Assert.Null(viewModel.SelectedSalonTypeOption?.Type);
        Assert.Equal(1, cityLocator.Calls);
        Assert.Empty(api.SearchCalls);

        // Просроченный снимок удалён, чтобы следующий старт его снова не читал.
        Assert.Null(store.Read());
    }

    /// <summary>
    /// Дата, выпавшая из горизонта календаря, отбрасывается, но восстановленный поиск всё равно
    /// выполняется один раз — уже без даты.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_SavedDateOutsideCalendar_DropsDate()
    {
        var api = FakeApi.Returning(Page());
        var store = new InMemorySearchStateStore(Snapshot(date: Today.AddDays(-1)));
        var viewModel = Create(api, stateStore: store);

        await viewModel.InitializeAsync();

        Assert.Null(viewModel.SelectedDate);
        Assert.Null(Assert.Single(api.SearchCalls).Date);
    }

    /// <summary>
    /// Время ушедшего дня не переезжает на сегодня: дата вне горизонта отбрасывается вместе
    /// с ним, и восстановленный запрос уходит без обоих фильтров.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_SavedTimeOutsideCalendar_DropsTimeWithDate()
    {
        var api = FakeApi.Returning(Page());
        var store = new InMemorySearchStateStore(Snapshot(
            date: Today.AddDays(-1),
            time: new TimeOnly(14, 30)));
        var viewModel = Create(api, stateStore: store);

        await viewModel.InitializeAsync();

        Assert.Null(viewModel.SelectedDate);
        Assert.Null(viewModel.SelectedTime);

        var filters = Assert.Single(api.SearchCalls);
        Assert.Null(filters.Date);
        Assert.Null(filters.Time);
    }

    /// <summary>
    /// При сбое справочников простые фильтры восстанавливаются, но поиск не уходит: без
    /// специализации и услуги он молча выбросил бы часть фильтров.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_CatalogsFail_RestoresSimpleFiltersWithoutSearch()
    {
        var api = FakeApi.Returning(Page());
        api.CatalogFailure = new HttpRequestException("refused");
        var store = new InMemorySearchStateStore(Snapshot(
            city: "Тюмень",
            date: Today.AddDays(2),
            specializationId: SpecializationId,
            hairServiceId: HairServiceId,
            time: new TimeOnly(14, 30),
            additionalService: "борода",
            salonType: SalonType.Barbershop));

        var viewModel = Create(api, stateStore: store);

        await viewModel.InitializeAsync();

        Assert.Equal("Тюмень", viewModel.City);
        Assert.Equal(Today.AddDays(2).ToDateTime(TimeOnly.MinValue), viewModel.SelectedDate);
        Assert.Equal(new TimeSpan(14, 30, 0), viewModel.SelectedTime);
        Assert.Equal("борода", viewModel.AdditionalService);
        Assert.Equal(SalonType.Barbershop, viewModel.SelectedSalonTypeOption?.Type);
        Assert.Null(viewModel.SelectedSpecialization?.Id);
        Assert.Null(viewModel.SelectedHairService?.Id);
        Assert.True(viewModel.HasCatalogsError);
        Assert.Empty(api.SearchCalls);

        // Снимок не удалён: восстановление ждёт справочников и своего единственного поиска.
        Assert.NotNull(store.Read());
    }

    /// <summary>
    /// После успешного «Повторить» отложенное восстановление применяет id и выполняет ровно
    /// один поиск.
    /// </summary>
    [Fact]
    public async Task RetryCatalogs_AfterFailedRestore_AppliesIdsAndSearchesOnce()
    {
        var api = FakeApi.Returning(Page());
        api.CatalogFailure = new HttpRequestException("refused");
        var store = new InMemorySearchStateStore(Snapshot(
            city: "Тюмень",
            specializationId: SpecializationId,
            hairServiceId: HairServiceId));

        var viewModel = Create(api, stateStore: store);

        await viewModel.InitializeAsync();
        Assert.Empty(api.SearchCalls);

        api.CatalogFailure = null;
        api.Specializations = [Specialization(SpecializationId, "Классика")];
        api.HairServices = [HairService(HairServiceId, "Стрижка", SpecializationId)];

        await viewModel.RetryCatalogsCommand.ExecuteAsync(null);

        Assert.Equal(SpecializationId, viewModel.SelectedSpecialization?.Id);
        Assert.Equal(HairServiceId, viewModel.SelectedHairService?.Id);

        var filters = Assert.Single(api.SearchCalls);
        Assert.Equal("Тюмень", filters.City);
        Assert.Equal(SpecializationId, filters.SpecializationId);
        Assert.Equal(HairServiceId, filters.HairServiceId);
    }

    /// <summary>
    /// Ручной поиск сохраняет именно отправленные фильтры вместе с координатами и моментом
    /// отправки по UTC.
    /// </summary>
    [Fact]
    public async Task SearchAsync_SavesSentFiltersWithCoordinates()
    {
        var api = FakeApi.Returning(Page());
        var location = new FakeLocationService(LocationResult.Ok(new GeoPosition(56.8389, 60.6057)));
        var store = new InMemorySearchStateStore();
        var viewModel = Create(api, location, stateStore: store);

        viewModel.City = "Тюмень";
        viewModel.AdditionalService = "борода";
        viewModel.SelectedDate = Today.AddDays(3).ToDateTime(TimeOnly.MinValue);
        viewModel.SelectedTime = new TimeSpan(9, 30, 0);
        viewModel.SelectedSpecialization = SearchCatalogOption.From(SpecializationId, "Классика");
        viewModel.SelectedHairService = SearchCatalogOption.From(
            HairServiceId,
            "Стрижка",
            SpecializationId);
        viewModel.SelectedSalonTypeOption = viewModel.SalonTypeOptions[1];

        await viewModel.SearchCommand.ExecuteAsync(null);

        var saved = Assert.IsType<SavedSearch>(store.Read());
        Assert.Equal("Тюмень", saved.City);
        Assert.Equal(Today.AddDays(3), saved.Date);
        Assert.Equal(new TimeOnly(9, 30), saved.Time);
        Assert.Equal(SpecializationId, saved.SpecializationId);
        Assert.Equal(HairServiceId, saved.HairServiceId);
        Assert.Equal("борода", saved.AdditionalService);
        Assert.Equal(SalonType.Barbershop, saved.SalonType);
        Assert.Equal(56.8389, saved.Latitude);
        Assert.Equal(60.6057, saved.Longitude);
        Assert.Equal(
            new DateTimeOffset(Today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero),
            saved.SavedAt);
    }

    /// <summary>
    /// Исчезнувшие из справочника id — это «Любая …», а не ошибка: поиск выполняется один раз
    /// и уходит без этих фильтров.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_SavedSearchWithVanishedIds_LeavesAnySelections()
    {
        var api = FakeApi.Returning(Page());
        api.Specializations = [Specialization(SpecializationId, "Классика")];
        api.HairServices = [HairService(HairServiceId, "Стрижка", SpecializationId)];
        var store = new InMemorySearchStateStore(Snapshot(
            city: "Тюмень",
            specializationId: UnknownSpecializationId,
            hairServiceId: UnknownServiceId));

        var viewModel = Create(api, stateStore: store);

        await viewModel.InitializeAsync();

        Assert.Equal("Любая специализация", viewModel.SpecializationFieldText);
        Assert.Null(viewModel.SelectedSpecialization?.Id);
        Assert.Equal("Любая услуга", viewModel.HairServiceFieldText);
        Assert.Null(viewModel.SelectedHairService?.Id);

        var filters = Assert.Single(api.SearchCalls);
        Assert.Null(filters.SpecializationId);
        Assert.Null(filters.HairServiceId);
    }

    /// <summary>
    /// Без снимка поведение прежнее: город по-прежнему подставляет геопозиция.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_NoSavedSearch_KeepsLocationCityFill()
    {
        var api = FakeApi.Returning(Page());
        var location = new FakeLocationService(LocationResult.Ok(new GeoPosition(56.8389, 60.6057)));
        var cityLocator = new FakeCityLocator { City = "Тюмень" };
        var store = new InMemorySearchStateStore();

        var viewModel = Create(api, location, cityLocator, stateStore: store);

        await viewModel.InitializeAsync();
        await viewModel.CityFillCompletion;

        Assert.Equal("Тюмень", viewModel.City);
        Assert.Equal(1, cityLocator.Calls);
        Assert.Null(store.Read());
        Assert.Empty(api.SearchCalls);
    }

    /// <summary>
    /// Если процесс жив, повторное появление вкладки не применяет даже изменившийся снимок:
    /// восстановление выполняется ровно один раз за жизнь ViewModel.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WarmReappearance_DoesNotRestoreAgain()
    {
        var api = FakeApi.Returning(Page());
        var store = new InMemorySearchStateStore(Snapshot(city: "Тюмень"));
        var viewModel = Create(api, stateStore: store);

        await viewModel.InitializeAsync();

        Assert.Single(api.SearchCalls);

        store.Write(Snapshot(city: "Екатеринбург", additionalService: "массаж"));

        await viewModel.InitializeAsync();

        // Тёплый возврат: снимок не перечитывается, форма и единственный поиск на месте.
        Assert.Equal("Тюмень", viewModel.City);
        Assert.Equal(string.Empty, viewModel.AdditionalService);
        Assert.Single(api.SearchCalls);
    }

    /// <summary>
    /// Своя карточка вошедшего барбера не показывается, остальные сохраняют порядок выдачи.
    /// </summary>
    /// <remarks>
    /// Счётчик тоже считается по отфильтрованному списку: человек видит «Показаны 2 мастера»,
    /// а не 3 при двух карточках на экране.
    /// </remarks>
    [Fact]
    public async Task SearchAsync_SignedInBarber_HidesOwnCardAndKeepsOthersInOrder()
    {
        var api = FakeApi.Returning(Page(
            Barber("Алиса", id: OwnBarberProfileId),
            Barber("Борис"),
            Barber("Вера")));
        var identity = new FakeIdentity(ownBarberProfileId: OwnBarberProfileId);
        var viewModel = Create(api, accountApi: identity.Account, session: identity.Session);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Collection(
            viewModel.Barbers,
            barber => Assert.Equal("Борис", barber.DisplayName),
            barber => Assert.Equal("Вера", barber.DisplayName));
        Assert.Equal("Показаны 2 мастера", viewModel.ResultsCountText);
        Assert.False(viewModel.ShowEmptyState);
        Assert.Null(viewModel.ErrorMessage);
    }

    /// <summary>
    /// Выдача из одной своей карточки — это пустое состояние, а не список с одной строкой.
    /// </summary>
    [Fact]
    public async Task SearchAsync_OwnCardOnly_ShowsEmptyState()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса", id: OwnBarberProfileId)));
        var identity = new FakeIdentity(ownBarberProfileId: OwnBarberProfileId);
        var viewModel = Create(api, accountApi: identity.Account, session: identity.Session);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.Barbers);
        Assert.True(viewModel.ShowEmptyState);
        Assert.True(viewModel.HasEmptyTitle);
        Assert.False(viewModel.HasError);
    }

    /// <summary>
    /// Аккаунт без профиля мастера (<c>BarberProfileId == null</c>) видит всю выдачу.
    /// </summary>
    [Fact]
    public async Task SearchAsync_SignedInNonBarber_ShowsAllCards()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса"), Barber("Борис")));
        var identity = new FakeIdentity(ownBarberProfileId: null);
        var viewModel = Create(api, accountApi: identity.Account, session: identity.Session);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(2, viewModel.Barbers.Count);
        Assert.Equal("Алиса", viewModel.Barbers[0].DisplayName);
        Assert.Equal("Борис", viewModel.Barbers[1].DisplayName);
        Assert.Equal(1, identity.Account.Calls);
    }

    /// <summary>
    /// Без входа аккаунт не читается: фильтровать нечего, и лишнего запроса нет.
    /// </summary>
    [Fact]
    public async Task SearchAsync_SignedOut_DoesNotReadAccount()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса"), Barber("Борис")));
        var identity = new FakeIdentity(withTokens: false, ownBarberProfileId: OwnBarberProfileId);
        var viewModel = Create(api, accountApi: identity.Account, session: identity.Session);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(2, viewModel.Barbers.Count);
        Assert.Equal(0, identity.Account.Calls);
    }

    /// <summary>
    /// Сбой чтения аккаунта не роняет поиск: выдача показывается целиком, без текста ошибки.
    /// </summary>
    [Fact]
    public async Task SearchAsync_AccountReadFails_StillShowsResults()
    {
        var api = FakeApi.Returning(Page(Barber("Алиса"), Barber("Борис")));
        var identity = new FakeIdentity(ownBarberProfileId: OwnBarberProfileId);
        identity.Account.Me = () => Task.FromException<MeResponse>(new HttpRequestException("refused"));
        var viewModel = Create(api, accountApi: identity.Account, session: identity.Session);

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(2, viewModel.Barbers.Count);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.HasError);
        Assert.False(viewModel.ShowEmptyState);
    }

    /// <summary>
    /// Снимок последнего поиска для проверок: пустые фильтры по умолчанию и «снят» в полдень
    /// «сегодня» по UTC.
    /// </summary>
    private static SavedSearch Snapshot(
        string city = "",
        DateOnly? date = null,
        Guid? specializationId = null,
        Guid? hairServiceId = null,
        TimeOnly? time = null,
        string additionalService = "",
        SalonType? salonType = null,
        double? latitude = null,
        double? longitude = null,
        DateTimeOffset? savedAt = null) => new()
        {
            City = city,
            Date = date,
            SpecializationId = specializationId,
            HairServiceId = hairServiceId,
            Time = time,
            AdditionalService = additionalService,
            SalonType = salonType,
            Latitude = latitude,
            Longitude = longitude,
            SavedAt = savedAt ?? SavedAt(),
        };

    /// <summary>
    /// Момент отправки снимка: полдень «сегодня» по UTC минус заданный возраст.
    /// </summary>
    private static DateTimeOffset SavedAt(TimeSpan age = default) =>
        new DateTimeOffset(Today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero) - age;

    /// <summary>
    /// Строка справочника специализаций для проверок группировки услуг.
    /// </summary>
    private static SpecializationResponse Specialization(Guid id, string name) => new(id, name, null);

    /// <summary>
    /// Строка справочника услуг с явной специализацией.
    /// </summary>
    private static HairServiceResponse HairService(Guid id, string name, Guid specializationId) =>
        new(id, name, ServiceCategory.Haircut, 40, null, specializationId);

    /// <summary>
    /// Услуги сгруппированного списка одним потоком: пункта «Любая услуга» в группах нет.
    /// </summary>
    private static IReadOnlyList<SearchCatalogOption> HairServiceOptions(SearchViewModel viewModel) =>
        [.. viewModel.HairServiceGroups.SelectMany(group => group)];

    /// <summary>
    /// Специализации сгруппированного списка одним потоком: пункта «Любая специализация»
    /// в группах нет.
    /// </summary>
    private static IReadOnlyList<SearchCatalogOption> SpecializationOptions(
        SearchViewModel viewModel) =>
        [.. viewModel.SpecializationGroups.SelectMany(group => group)];

    /// <summary>
    /// Пункт селекта по подписи: тест называет значение, а не индекс ответа API.
    /// </summary>
    private static SearchCatalogOption Option(
        IEnumerable<SearchCatalogOption> options,
        string displayText) =>
        options.Single(option => string.Equals(option.DisplayText, displayText, StringComparison.Ordinal));

    /// <summary>
    /// Создаёт ViewModel с фиксированным «сегодня»: границы календаря не зависят от машины теста.
    /// </summary>
    /// <remarks>
    /// Без явной геопозиции подменённый сервис отвечает «недоступна»: старые проверки поиска
    /// не должны незаметно зависеть от координат. Подменённый геокодер по умолчанию города
    /// не знает, поэтому автоподстановка даёт «Москву» — город по умолчанию, и старые проверки
    /// не зависят и от него. Второй цикл передаётся отдельным параметром: у справочников своя
    /// жизнь, и общий цикл связал бы их сбои с выдачей.
    /// </remarks>
    private static SearchViewModel Create(
        FakeApi api,
        ILocationService? locationService = null,
        ICityLocator? cityLocator = null,
        AutoRetryLoop? autoRetry = null,
        AutoRetryLoop? catalogsAutoRetry = null,
        ISearchStateStore? stateStore = null,
        IAccountApi? accountApi = null,
        TokenSession? session = null) =>
        new(
            api,
            locationService ?? new FakeLocationService(LocationResult.Unavailable()),
            new FixedTimeProvider(Today),
            // Подсказки без паузы: тест набирает город и сразу видит результат, не ожидая 250 мс.
            new CitySuggestions(api, static (_, _) => Task.CompletedTask),
            cityLocator ?? new FakeCityLocator(),
            autoRetry,
            catalogsAutoRetry,
            stateStore,
            accountApi,
            session);

    /// <summary>
    /// Цикл с мгновенной паузой: секунды расписания в тесте не тратятся.
    /// </summary>
    private static AutoRetryLoop FastRetry() =>
        new(
            static (_, _) => Task.CompletedTask,
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Цикл, у которого первая пауза проходит сразу, а вторая висит до остановки: так видно
    /// состояние между попытками, не ожидая реального времени.
    /// </summary>
    private static AutoRetryLoop StopAfterFirstAttemptRetry()
    {
        var waits = 0;

        return new AutoRetryLoop(
            (_, cancellationToken) => Interlocked.Increment(ref waits) == 1
                ? Task.CompletedTask
                : WaitForCancellationAsync(cancellationToken),
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);
    }

    /// <summary>
    /// Цикл, у которого первая пауза висит до остановки, а следующая ждёт внешнего сигнала:
    /// так видно и работу цикла до нажатия кнопки, и его перезапуск после неё, без таймеров.
    /// </summary>
    private static AutoRetryLoop StopThenGateRetry(Task restartGate)
    {
        var waits = 0;

        return new AutoRetryLoop(
            (_, cancellationToken) =>
            {
                var wait = Interlocked.Increment(ref waits);

                return wait == 1
                    ? WaitForCancellationAsync(cancellationToken)
                    : wait == 2
                        ? restartGate
                        : Task.CompletedTask;
            },
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);
    }

    /// <summary>
    /// Цикл, который висит на первой же паузе: проверяется остановка до всякой попытки.
    /// </summary>
    private static AutoRetryLoop HangingRetry() =>
        new(
            (_, cancellationToken) => WaitForCancellationAsync(cancellationToken),
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Цикл, который ждёт внешнего сигнала перед каждой попыткой: так видно состояние цикла
    /// до первой попытки, не ожидая реального времени.
    /// </summary>
    private static AutoRetryLoop GatedRetry(Task gate) =>
        new(
            (_, _) => gate,
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Ожидание, которое заканчивается только отменой: Stop проверяется без таймеров.
    /// </summary>
    private static Task WaitForCancellationAsync(CancellationToken cancellationToken)
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() => pending.TrySetCanceled(cancellationToken));

        return pending.Task;
    }

    /// <summary>
    /// Успешный справочник специализаций — для проверок частичного успеха и повтора.
    /// </summary>
    private static Task<IReadOnlyList<SpecializationResponse>> SpecializationsOk() =>
        Task.FromResult<IReadOnlyList<SpecializationResponse>>(
            [new SpecializationResponse(SpecializationId, "Классика", null)]);

    /// <summary>
    /// Успешный справочник услуг — для проверок частичного успеха и повтора.
    /// </summary>
    private static Task<IReadOnlyList<HairServiceResponse>> HairServicesOk() =>
        Task.FromResult<IReadOnlyList<HairServiceResponse>>(
            [new HairServiceResponse(HairServiceId, "Стрижка", ServiceCategory.Haircut, 40, null)]);

    /// <summary>
    /// Сетевая ошибка справочника специализаций.
    /// </summary>
    private static Task<IReadOnlyList<SpecializationResponse>> SpecializationsRefused() =>
        Task.FromException<IReadOnlyList<SpecializationResponse>>(new HttpRequestException("refused"));

    /// <summary>
    /// Сетевая ошибка справочника услуг.
    /// </summary>
    private static Task<IReadOnlyList<HairServiceResponse>> HairServicesRefused() =>
        Task.FromException<IReadOnlyList<HairServiceResponse>>(new HttpRequestException("refused"));

    /// <summary>
    /// Ответ API с ошибкой без кодов: важен только статус.
    /// </summary>
    private static BarberSearchApiException ApiError(HttpStatusCode statusCode) =>
        new(statusCode, "Request failed.", [], new Dictionary<string, string[]>());

    private static PagedResponse<BarberSearchItemResponse> Page(params BarberSearchItemResponse[] items) =>
        new(items, NextCursor: null);

    private static BarberSearchItemResponse Barber(
        string displayName,
        double? distanceKm = null,
        Guid? id = null) => new(
        id ?? Guid.CreateVersion7(),
        displayName,
        Grade.SeniorBarber,
        7,
        [Language.Ru],
        4.5m,
        12,
        IsVerified: true,
        Guid.CreateVersion7(),
        "Барбершоп на Ленина",
        "Тюмень",
        PlaceKind.Salon,
        ["борода"],
        null,
        distanceKm);

    private static CitySuggestionResponse Suggestion(string city, string display) => new(
        string.Concat("fias-", city),
        display,
        city,
        "Московская обл.",
        "Россия",
        55.7558,
        37.6173);

    /// <summary>
    /// Подменённая геопозиция: запоминает число чтений и отдаёт заданный результат.
    /// </summary>
    private sealed class FakeLocationService(LocationResult result) : ILocationService
    {
        public LocationResult Result { get; set; } = result;

        public int Calls { get; private set; }

        public Task<LocationResult> GetPositionAsync(CancellationToken cancellationToken = default)
        {
            Calls++;

            return Task.FromResult(Result);
        }
    }

    /// <summary>
    /// Подменённый геокодер: запоминает полученные точки и число вызовов, отдаёт заданный город,
    /// падает заданным исключением или висит на внешнем сигнале.
    /// </summary>
    private sealed class FakeCityLocator : ICityLocator
    {
        /// <summary>
        /// Город, который «знает» геокодер; <c>null</c> — город определить не удалось.
        /// </summary>
        public string? City { get; set; }

        /// <summary>
        /// Сбой геокодера вместо ответа: экран обязан подставить город по умолчанию.
        /// </summary>
        public Exception? Failure { get; set; }

        /// <summary>
        /// Сигнал, до которого геокодер «думает»: так проверяется состояние экрана во время
        /// подстановки, не ожидая реального времени.
        /// </summary>
        public TaskCompletionSource? Gate { get; set; }

        /// <summary>
        /// Точки, которые получил геокодер, в порядке вызовов.
        /// </summary>
        public List<GeoPosition> Positions { get; } = [];

        /// <summary>
        /// Сколько раз экран спрашивал название города.
        /// </summary>
        public int Calls { get; private set; }

        public async Task<string?> GetCityAsync(
            GeoPosition position,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            Positions.Add(position);

            if (Gate is { } gate)
            {
                await gate.Task;
            }

            if (Failure is { } failure)
            {
                throw failure;
            }

            return City;
        }
    }

    /// <summary>
    /// «Сегодня» для расчёта списка дат: полдень 15 ноября 2026 года.
    /// </summary>
    /// <remarks>
    /// Пояс подменён на UTC, чтобы <see cref="TimeProvider.GetLocalNow"/> не зависел от
    /// часового пояса машины, на которой идут тесты.
    /// </remarks>
    private sealed class FixedTimeProvider(DateOnly today) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() =>
            new(today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
    }

    /// <summary>
    /// Подменённое API: отдаёт заданную страницу, справочники и запоминает параметры.
    /// </summary>
    private sealed class FakeApi : IBarberSearchApi
    {
        private readonly Func<Task<PagedResponse<BarberSearchItemResponse>>> _response;

        private FakeApi(Func<Task<PagedResponse<BarberSearchItemResponse>>> response) => _response = response;

        public IReadOnlyList<SpecializationResponse> Specializations { get; set; } = [];

        public IReadOnlyList<HairServiceResponse> HairServices { get; set; } = [];

        /// <summary>
        /// Сбой обоих справочников сразу: старый путь, который должны продолжать работать.
        /// </summary>
        public Exception? CatalogFailure { get; set; }

        /// <summary>
        /// Сбой только специализаций: частичный успех услуг проверяется отдельно.
        /// </summary>
        public Exception? SpecializationsFailure { get; set; }

        /// <summary>
        /// Сбой только услуг: частичный успех специализаций проверяется отдельно.
        /// </summary>
        public Exception? HairServicesFailure { get; set; }

        /// <summary>
        /// Ответ специализаций по номеру вызова (с нуля): так проверяется повтор до успеха.
        /// </summary>
        public Func<int, Task<IReadOnlyList<SpecializationResponse>>>? SpecializationsRespond { get; set; }

        /// <summary>
        /// Ответ услуг по номеру вызова (с нуля): так проверяется повтор до успеха.
        /// </summary>
        public Func<int, Task<IReadOnlyList<HairServiceResponse>>>? HairServicesRespond { get; set; }

        public IReadOnlyList<CitySuggestionResponse> CitySuggestions { get; set; } = [];

        public Exception? CitySuggestionsFailure { get; set; }

        public List<string> CitySuggestionQueries { get; } = [];

        public List<BarberSearchFilters> SearchCalls { get; } = [];

        public int SpecializationCalls { get; private set; }

        public int HairServiceCalls { get; private set; }

        /// <summary>
        /// Ответ выдачи по номеру вызова (с нуля): так проверяются сбои, повтор и успех после них.
        /// </summary>
        public Func<int, Task<PagedResponse<BarberSearchItemResponse>>>? Respond { get; set; }

        public static FakeApi Returning(PagedResponse<BarberSearchItemResponse> page) =>
            new(() => Task.FromResult(page));

        public static FakeApi Throwing(Exception exception) =>
            new(() => Task.FromException<PagedResponse<BarberSearchItemResponse>>(exception));

        public Task<PagedResponse<BarberSearchItemResponse>> SearchBarbersAsync(
            BarberSearchFilters filters,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default)
        {
            SearchCalls.Add(filters);

            return Respond is null ? _response() : Respond(SearchCalls.Count - 1);
        }

        public Task<IReadOnlyList<SpecializationResponse>> GetSpecializationsAsync(
            CancellationToken cancellationToken = default)
        {
            var call = SpecializationCalls++;

            if (SpecializationsRespond is { } respond)
            {
                return respond(call);
            }

            var failure = SpecializationsFailure ?? CatalogFailure;

            return failure is null
                ? Task.FromResult(Specializations)
                : Task.FromException<IReadOnlyList<SpecializationResponse>>(failure);
        }

        public Task<IReadOnlyList<HairServiceResponse>> GetHairServicesAsync(
            CancellationToken cancellationToken = default)
        {
            var call = HairServiceCalls++;

            if (HairServicesRespond is { } respond)
            {
                return respond(call);
            }

            var failure = HairServicesFailure ?? CatalogFailure;

            return failure is null
                ? Task.FromResult(HairServices)
                : Task.FromException<IReadOnlyList<HairServiceResponse>>(failure);
        }

        public Task<IReadOnlyList<CitySuggestionResponse>> GetCitySuggestionsAsync(
            string query,
            CancellationToken cancellationToken = default)
        {
            CitySuggestionQueries.Add(query);

            return CitySuggestionsFailure is null
                ? Task.FromResult(CitySuggestions)
                : Task.FromException<IReadOnlyList<CitySuggestionResponse>>(CitySuggestionsFailure);
        }

        public Task<BarberProfileResponse> GetBarberProfileAsync(
            Guid id,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не читает карточку мастера.");

        public Task<BarberSlotsResponse> GetSlotsAsync(
            Guid barberProfileId,
            DateOnly slotDate,
            Guid? hairServiceId,
            Guid? salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не читает свободное время.");

        public Task<PagedResponse<ReviewResponse>> GetReviewsAsync(
            Guid barberProfileId,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не читает отзывы.");

        public Task<IReadOnlyList<BarberSearch.Contracts.Salons.GetSalonDirectory.SalonDirectoryItemResponse>>
            SearchSalonsAsync(
                string? city,
                string? search,
                CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не читает каталог салонов.");
    }

    /// <summary>
    /// Аккаунт и сессия поиска: пара, без которой своя карточка не фильтруется.
    /// </summary>
    private sealed class FakeIdentity
    {
        public FakeIdentity(bool withTokens = true, Guid? ownBarberProfileId = null)
        {
            Store = new FakeTokenStore
            {
                Tokens = withTokens ? new StoredTokens("access-1", "refresh-1") : null,
            };
            Session = new TokenSession(Store);
            Account = new FakeAccountApi
            {
                Me = () => Task.FromResult(
                    new MeResponse(AccountUserId, "barber@example.com", "Barber", ownBarberProfileId, true)),
            };
        }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FakeAccountApi Account { get; }
    }

    /// <summary>
    /// Подменённый аккаунт: <c>/me</c> отдаёт заданного пользователя.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public Func<Task<MeResponse>> Me { get; set; } = () => Task.FromResult(
            new MeResponse(AccountUserId, "client@example.com", "Customer", null, true));

        public int Calls { get; private set; }

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default)
        {
            Calls++;

            return Me();
        }

        public Task<BarberSearch.Contracts.Users.Me.MyProfileResponse> GetMyProfileAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не читает профиль аккаунта.");

        public Task UpdateProfileAsync(
            Guid userId,
            string firstName,
            string lastName,
            string? phoneNumber,
            string? avatarUrl,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null,
            string? telegramUsername = null,
             string? maxUsername = null) =>
            throw new NotSupportedException("Поиск не правит профиль аккаунта.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Поиск не подтверждает email.");
    }

    /// <summary>
    /// Подменённое хранилище пары: вход задаётся тестом.
    /// </summary>
    private sealed class FakeTokenStore : ITokenStore
    {
        public StoredTokens? Tokens { get; set; }

        public Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Tokens);

        public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
        {
            Tokens = tokens;

            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Tokens = null;

            return Task.CompletedTask;
        }
    }
}
