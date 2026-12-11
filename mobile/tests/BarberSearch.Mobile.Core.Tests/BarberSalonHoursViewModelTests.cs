using System.Net;
using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Contracts.Salons.CreateSalon;
using BarberSearch.Contracts.Salons.GetSalonBarbers;
using BarberSearch.Contracts.Salons.UpdateSalonContactInfo;
using BarberSearch.Contracts.Salons.UpdateSalonLocation;
using BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;
using BarberSearch.Mobile.Core.Api.Salons;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки отдельной страницы «Часы работы» салона: чтение недели, сохранение шаблона,
/// объявление о мастерах за рамкой, отказы и снятие часов.
/// </summary>
/// <remarks>
/// <para>
/// Страница оборачивает ту же секцию, что и правка данных, поэтому здесь проверяется именно
/// то, чем страница отличается: <c>force</c> при сохранении, одна кнопка и событие для
/// баннера раздела. Правила дней и проверка «конец позже начала» остаются в
/// <see cref="SalonHoursViewModelTests"/>.
/// </para>
/// <para>
/// Ни один тест не ходит в сеть и не спит: клиент салонов подменён интерфейсом, а
/// <see cref="BarberSalonHoursViewModel.LoadCompletion"/> даёт дождаться чтения без ожидания.
/// </para>
/// </remarks>
public sealed class BarberSalonHoursViewModelTests
{
    private const string SavedText = "Часы работы сохранены.";

    private const string ClearedText = "Часы работы сброшены.";

    private const string SaveFailedText = "Не удалось сохранить часы работы.";

    private const string AffectedText =
        "Часы сохранены. За новую рамку вышли: Иван (вт, пт), Пётр (сб). Попросите их поправить график.";

    /// <summary>
    /// Сохранённая неделя салона: отличается от шаблона, чтобы предзаполнение было видно.
    /// </summary>
    private static readonly BarberScheduleDayResponse[] SavedWeek =
    [
        new(DayOfWeek.Monday, false, new TimeOnly(9, 0), new TimeOnly(18, 0)),
        new(DayOfWeek.Tuesday, true, TimeOnly.MinValue, TimeOnly.MinValue),
        new(DayOfWeek.Wednesday, false, new TimeOnly(10, 0), new TimeOnly(20, 0)),
        new(DayOfWeek.Thursday, false, new TimeOnly(10, 0), new TimeOnly(20, 0)),
        new(DayOfWeek.Friday, false, new TimeOnly(10, 0), new TimeOnly(20, 0)),
        new(DayOfWeek.Saturday, false, new TimeOnly(11, 0), new TimeOnly(17, 0)),
        new(DayOfWeek.Sunday, true, TimeOnly.MinValue, TimeOnly.MinValue),
    ];

    private static readonly Guid SalonId = BarberCabinetFixtures.SalonId;

    /// <summary>
    /// Порядок дней в запросе: понедельник первый, как на сервере.
    /// </summary>
    private static readonly DayOfWeek[] WeekOrder =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday,
    ];

    [Fact]
    public void Initialize_FillsNameTimeZoneAndDescription()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(harness.Salon);

        Assert.Equal(SalonId, harness.ViewModel.SalonId);
        Assert.Equal("Klipp", harness.ViewModel.SalonName);
        Assert.Equal(BarberCabinetFixtures.Moscow, harness.ViewModel.TimeZoneId);
        Assert.Equal(
            "Салон «Klipp»: задайте часы, в которые работают мастера. Время — в поясе салона Europe/Moscow.",
            harness.ViewModel.Description);
    }

    /// <summary>
    /// Чтение недели идёт сразу при инициализации: строки предзаполняются ответом <c>GET</c>,
    /// а тесту достаточно дождаться <see cref="BarberSalonHoursViewModel.LoadCompletion"/>.
    /// </summary>
    [Fact]
    public async Task Initialize_LoadsWeekAndPrefillsRows()
    {
        var harness = new Harness();

        harness.Api.Hours = (_, _) => Task.FromResult<IReadOnlyList<BarberScheduleDayResponse>>(
            SavedWeek);

        harness.ViewModel.Initialize(harness.Salon);

        await harness.ViewModel.LoadCompletion;

        var monday = Row(harness.ViewModel, DayOfWeek.Monday);

        Assert.Equal(SalonId, Assert.Single(harness.Api.HoursRequests));
        Assert.True(harness.ViewModel.Hours.HasHours);
        Assert.False(monday.IsDayOff);
        Assert.Equal(new TimeSpan(9, 0, 0), monday.StartTime);
        Assert.Equal(new TimeSpan(18, 0, 0), monday.EndTime);
        Assert.True(harness.ViewModel.IsSaveEnabled);
    }

    /// <summary>
    /// Отказ чтения оставляет страницу открытой с причиной в секции, но сохранять нечего:
    /// кнопка погашена, пока форма не прочитана.
    /// </summary>
    [Fact]
    public async Task Initialize_LoadFailure_DisablesSave()
    {
        var harness = new Harness();

        harness.Api.Hours = (_, _) => Task.FromException<IReadOnlyList<BarberScheduleDayResponse>>(
            BarberCabinetApiError.Create(HttpStatusCode.InternalServerError));

        harness.ViewModel.Initialize(harness.Salon);

        await harness.ViewModel.LoadCompletion;

        Assert.True(harness.ViewModel.Hours.HasLoadError);
        Assert.False(harness.ViewModel.Hours.ShowForm);
        Assert.False(harness.ViewModel.IsSaveEnabled);
    }

    /// <summary>
    /// Часов у салона нет, владелец ничего не менял — страница всё равно записывает шаблон
    /// будней: она открыта именно за часами, как пустой диалог веба.
    /// </summary>
    [Fact]
    public async Task SaveAsync_UntouchedTemplate_SendsSevenDays()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(harness.Salon);

        await harness.ViewModel.LoadCompletion;

        Assert.False(harness.ViewModel.Hours.ShouldSave);

        string? announced = null;

        harness.ViewModel.Saved += (_, message) => announced = message;

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Api.UpdateRequests);

        Assert.Equal(SalonId, request.SalonId);
        Assert.Equal(7, request.Request.Days.Count);
        Assert.Equal(
            WeekOrder,
            request.Request.Days.Select(day => day.DayOfWeek));
        Assert.Equal(SavedText, announced);
        Assert.True(harness.ViewModel.Hours.HasHours);
    }

    /// <summary>
    /// Мастера за новой рамкой приходят из ответа <c>PUT</c>: страница передаёт готовое
    /// объявление в раздел, не собирая текст сама.
    /// </summary>
    [Fact]
    public async Task SaveAsync_Affected_RaisesMessageWithBarbers()
    {
        var harness = new Harness();

        harness.Api.Update = (_, _, _) =>
            Task.FromResult<IReadOnlyList<SalonHoursViolationResponse>>(
            [
                new(
                    Guid.Parse("9e100000-0000-4000-8000-0000000000a1"),
                    "Иван",
                    [DayOfWeek.Friday, DayOfWeek.Tuesday]),
                new(
                    Guid.Parse("9e100000-0000-4000-8000-0000000000a2"),
                    "Пётр",
                    [DayOfWeek.Saturday]),
            ]);

        harness.ViewModel.Initialize(harness.Salon);

        await harness.ViewModel.LoadCompletion;

        string? announced = null;

        harness.ViewModel.Saved += (_, message) => announced = message;

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(AffectedText, announced);
    }

    /// <summary>
    /// Невалидный день не уходит вовсе: кнопка в этом состоянии погашена, и команда остаётся
    /// честной для прямого вызова.
    /// </summary>
    [Fact]
    public async Task SaveAsync_InvalidDay_SendsNothing()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(harness.Salon);

        await harness.ViewModel.LoadCompletion;

        var monday = Row(harness.ViewModel, DayOfWeek.Monday);

        monday.EndTime = monday.StartTime;

        var saved = false;

        harness.ViewModel.Saved += (_, _) => saved = true;

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.IsSaveEnabled);
        Assert.False(saved);
        Assert.Empty(harness.Api.UpdateRequests);
    }

    /// <summary>
    /// Отказ записи остаётся причиной в секции: страница не закрывается и успех не
    /// объявляется, чтобы человек мог поправить и повторить.
    /// </summary>
    [Fact]
    public async Task SaveAsync_Failure_ShowsReasonWithoutAnnouncement()
    {
        var harness = new Harness();

        harness.Api.Update = (_, _, _) => Task.FromException<IReadOnlyList<SalonHoursViolationResponse>>(
            BarberCabinetApiError.Create(HttpStatusCode.InternalServerError));

        harness.ViewModel.Initialize(harness.Salon);

        await harness.ViewModel.LoadCompletion;

        var saved = false;

        harness.ViewModel.Saved += (_, _) => saved = true;

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.False(saved);
        Assert.True(harness.ViewModel.Hours.HasError);
        Assert.Equal(SaveFailedText, harness.ViewModel.Hours.ErrorMessage);
    }

    /// <summary>
    /// «Сбросить часы» — отдельный <c>DELETE</c>, а не пустая неделя: после снятия форма
    /// возвращается к шаблону, а статус остаётся на странице.
    /// </summary>
    [Fact]
    public async Task ClearAsync_SavedHours_ResetsFormAndShowsStatus()
    {
        var harness = new Harness();

        harness.Api.Hours = (_, _) => Task.FromResult<IReadOnlyList<BarberScheduleDayResponse>>(
            SavedWeek);

        harness.ViewModel.Initialize(harness.Salon);

        await harness.ViewModel.LoadCompletion;

        Assert.True(harness.ViewModel.Hours.CanClear);

        await harness.ViewModel.Hours.ClearCommand.ExecuteAsync(null);

        Assert.Equal(SalonId, Assert.Single(harness.Api.ClearRequests));
        Assert.False(harness.ViewModel.Hours.HasHours);
        Assert.False(harness.ViewModel.Hours.CanClear);
        Assert.Equal(ClearedText, harness.ViewModel.Hours.StatusMessage);
        Assert.False(harness.ViewModel.Hours.HasError);
    }

    /// <summary>
    /// Занятость записи гасит кнопку и меняет её подпись: страница не даёт отправить неделю
    /// дважды и показывает, что запись идёт.
    /// </summary>
    [Fact]
    public async Task IsBusy_TogglesSaveButtonAndText()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(harness.Salon);

        await harness.ViewModel.LoadCompletion;

        Assert.True(harness.ViewModel.IsSaveEnabled);
        Assert.Equal("Сохранить", harness.ViewModel.SaveButtonText);

        harness.ViewModel.Hours.IsBusy = true;

        Assert.False(harness.ViewModel.IsSaveEnabled);
        Assert.Equal("Сохраняем…", harness.ViewModel.SaveButtonText);

        harness.ViewModel.Hours.IsBusy = false;

        Assert.True(harness.ViewModel.IsSaveEnabled);
        Assert.Equal("Сохранить", harness.ViewModel.SaveButtonText);
    }

    /// <summary>
    /// Строка нужного дня: порядок формы фиксирован, но тест не должен зависеть от индексов.
    /// </summary>
    /// <param name="viewModel">Страница часов.</param>
    /// <param name="dayOfWeek">День недели.</param>
    /// <returns>Строка формы.</returns>
    private static SalonHoursDayRow Row(BarberSalonHoursViewModel viewModel, DayOfWeek dayOfWeek) =>
        viewModel.Hours.Days.Single(day => day.DayOfWeek == dayOfWeek);

    /// <summary>
    /// Собранная страница: подменённый клиент салонов и карточка салона без сохранённых часов.
    /// </summary>
    private sealed class Harness
    {
        public Harness()
        {
            ViewModel = new BarberSalonHoursViewModel(Api);
        }

        public FakeSalonsApi Api { get; } = new();

        public BarberSalonHoursViewModel ViewModel { get; }

        /// <summary>
        /// Карточка салона: поле часов есть, но неделя пустая — «часы не заданы».
        /// </summary>
        public BarberSalonItem Salon { get; } = new(
            BarberCabinetData.SalonSummary(ownerUserId: BarberCabinetFixtures.CustomerId)
                with
                {
                    WorkingHours = [],
                },
            canEdit: true);
    }

    /// <summary>
    /// Подменённый клиент салонов: запоминает вызовы часов и отдаёт заданные ответы.
    /// </summary>
    /// <remarks>
    /// Методы адреса, контактов и состава честно падают: страница часов их не вызывает, и
    /// если вызов появится, тест скажет об этом, а не вернёт пустоту.
    /// </remarks>
    private sealed class FakeSalonsApi : ISalonsApi
    {
        public Func<Guid, CancellationToken, Task<IReadOnlyList<BarberScheduleDayResponse>>> Hours
        { get; set; } =
            static (_, _) => Task.FromResult<IReadOnlyList<BarberScheduleDayResponse>>([]);

        public Func<
            Guid,
            UpdateSalonWorkingHoursRequest,
            CancellationToken,
            Task<IReadOnlyList<SalonHoursViolationResponse>>> Update { get; set; } =
            static (_, _, _) => Task.FromResult<IReadOnlyList<SalonHoursViolationResponse>>([]);

        public Func<Guid, CancellationToken, Task> Clear { get; set; } =
            static (_, _) => Task.CompletedTask;

        public List<Guid> HoursRequests { get; } = [];

        public List<(Guid SalonId, UpdateSalonWorkingHoursRequest Request)> UpdateRequests { get; } = [];

        public List<Guid> ClearRequests { get; } = [];

        public async Task<IReadOnlyList<BarberScheduleDayResponse>> GetWorkingHoursAsync(
            Guid salonId,
            CancellationToken cancellationToken = default)
        {
            HoursRequests.Add(salonId);

            return await Hours(salonId, cancellationToken);
        }

        public async Task<IReadOnlyList<SalonHoursViolationResponse>> UpdateWorkingHoursAsync(
            Guid salonId,
            UpdateSalonWorkingHoursRequest request,
            CancellationToken cancellationToken = default)
        {
            UpdateRequests.Add((salonId, request));

            return await Update(salonId, request, cancellationToken);
        }

        public async Task ClearWorkingHoursAsync(
            Guid salonId,
            CancellationToken cancellationToken = default)
        {
            ClearRequests.Add(salonId);

            await Clear(salonId, cancellationToken);
        }

        public Task<Guid> CreateOwnAsync(
            CreateSalonRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница часов не создаёт салон.");

        public Task UpdateLocationAsync(
            Guid salonId,
            UpdateSalonLocationRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница часов не правит адрес салона.");

        public Task UpdateContactInfoAsync(
            Guid salonId,
            UpdateSalonContactInfoRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница часов не правит контакты салона.");

        public Task<IReadOnlyList<SalonBarberResponse>> GetBarbersAsync(
            Guid salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница часов не читает состав салона.");

        public Task<IReadOnlyList<SalonBarberResponse>> SearchBarberCandidatesAsync(
            Guid salonId,
            string? search,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница часов не ищет мастеров.");

        public Task AddBarberAsync(
            Guid salonId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница часов не прикрепляет мастеров.");

        public Task AddBarberByEmailAsync(
            Guid salonId,
            string email,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница часов не добавляет мастеров по email.");

        public Task RemoveBarberAsync(
            Guid salonId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница часов не открепляет мастеров.");
    }
}
