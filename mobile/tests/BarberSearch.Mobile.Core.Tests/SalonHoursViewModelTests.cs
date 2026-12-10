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
/// Проверки секции «Часы работы» на правке салона: предзаполнение из <c>GET</c>, проверка
/// «конец позже начала», запись семи дней, объявление о мастерах за рамкой и снятие часов.
/// </summary>
/// <remarks>
/// <para>
/// Часы — три запроса: <c>GET</c> при открытии, <c>PUT</c> семи дней при сохранении и
/// <c>DELETE</c> при снятии. Подделка записывает каждый вызов, поэтому тест видит и тело
/// записи, и то, что снятие не превратилось в пустую неделю: пустой набор сервер прочитал бы
/// как «салон закрыт всегда», а не как «рамки нет».
/// </para>
/// <para>
/// Пустой <c>GET</c> — законное «часы не заданы»: секция показывает шаблон будней, а не
/// прячется. Тест проверяет именно форму, потому что владельцу нужно её заполнить.
/// </para>
/// <para>
/// Ни один тест не ходит в сеть и не спит: клиент подменён интерфейсом, а время приходит
/// из контракта.
/// </para>
/// </remarks>
public sealed class SalonHoursViewModelTests
{
    private const string LoadFailedText = "Не удалось загрузить часы работы.";

    private const string SaveFailedText = "Не удалось сохранить часы работы.";

    private const string ClearFailedText = "Не удалось сбросить часы работы.";

    private const string SavedText = "Часы работы сохранены.";

    private const string ClearedText = "Часы работы сброшены.";

    private const string AffectedText =
        "Часы сохранены. За новую рамку вышли: Иван (вт, пт), Пётр (сб). Попросите их поправить график.";

    /// <summary>
    /// Неделя, сохранённая в салоне: понедельник короче, вторник и воскресенье — выходные,
    /// суббота со своими часами. Отличается от шаблона, чтобы предзаполнение было видно.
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

    private static readonly Guid SalonId = BarberCabinetFixtures.SalonId;

    [Fact]
    public async Task LoadAsync_SalonWithHours_PrefillsSevenDays()
    {
        var harness = new Harness();

        harness.Api.Hours = (_, _) => Task.FromResult<IReadOnlyList<BarberScheduleDayResponse>>(
            SavedWeek);

        await harness.ViewModel.LoadAsync(SalonId);

        var monday = Row(harness.ViewModel, DayOfWeek.Monday);

        Assert.Equal(7, harness.ViewModel.Days.Count);
        Assert.False(monday.IsDayOff);
        Assert.Equal(new TimeSpan(9, 0, 0), monday.StartTime);
        Assert.Equal(new TimeSpan(18, 0, 0), monday.EndTime);
        Assert.True(Row(harness.ViewModel, DayOfWeek.Tuesday).IsDayOff);
        Assert.Equal(new TimeSpan(11, 0, 0), Row(harness.ViewModel, DayOfWeek.Saturday).StartTime);
        Assert.True(harness.ViewModel.HasHours);
        Assert.False(harness.ViewModel.HasNoHours);
        Assert.True(harness.ViewModel.ShowForm);
        Assert.True(harness.ViewModel.IsValid);
        Assert.True(harness.ViewModel.ShouldSave);
        Assert.Equal(SalonId, Assert.Single(harness.Api.HoursRequests));
    }

    /// <summary>
    /// Часов нет — форма не прячется, а показывает шаблон будней: владельцу как раз и нужно
    /// их задать. Но шаблон не записывается сам, пока день не поправлен. Выходные шаблона —
    /// суббота и воскресенье.
    /// </summary>
    [Fact]
    public async Task LoadAsync_EmptyWorkingHours_ShowsEmptyForm()
    {
        var harness = new Harness();

        await harness.ViewModel.LoadAsync(SalonId);

        var monday = Row(harness.ViewModel, DayOfWeek.Monday);

        Assert.False(harness.ViewModel.HasHours);
        Assert.True(harness.ViewModel.HasNoHours);
        Assert.False(monday.IsDayOff);
        Assert.Equal(new TimeSpan(10, 0, 0), monday.StartTime);
        Assert.Equal(new TimeSpan(20, 0, 0), monday.EndTime);
        Assert.True(Row(harness.ViewModel, DayOfWeek.Saturday).IsDayOff);
        Assert.True(Row(harness.ViewModel, DayOfWeek.Sunday).IsDayOff);
        Assert.True(harness.ViewModel.IsValid);
        Assert.False(harness.ViewModel.ShouldSave);
    }

    /// <summary>
    /// Неполная неделя — дефект данных, а не рамка: сервер читает её так же, поэтому форма
    /// показывает «не заданы», а не шесть дней из семи.
    /// </summary>
    [Fact]
    public async Task LoadAsync_PartialWeek_ReadsAsNotSet()
    {
        var harness = new Harness();

        harness.Api.Hours = (_, _) => Task.FromResult<IReadOnlyList<BarberScheduleDayResponse>>(
            [.. SavedWeek.Take(6)]);

        await harness.ViewModel.LoadAsync(SalonId);

        Assert.False(harness.ViewModel.HasHours);
        Assert.True(harness.ViewModel.HasNoHours);
        Assert.True(Row(harness.ViewModel, DayOfWeek.Saturday).IsDayOff);
    }

    /// <summary>
    /// Повтор дня в ответе — тоже дефект: дней по-прежнему семь, но два из них один и тот же
    /// день недели.
    /// </summary>
    [Fact]
    public async Task LoadAsync_DuplicateDay_ReadsAsNotSet()
    {
        var harness = new Harness();

        harness.Api.Hours = (_, _) => Task.FromResult<IReadOnlyList<BarberScheduleDayResponse>>(
            [.. SavedWeek.Take(6), new(DayOfWeek.Monday, true, TimeOnly.MinValue, TimeOnly.MinValue)]);

        await harness.ViewModel.LoadAsync(SalonId);

        Assert.False(harness.ViewModel.HasHours);
        Assert.True(harness.ViewModel.HasNoHours);
    }

    /// <summary>
    /// Отказ чтения прячет форму: шаблон поверх неизвестных сохранённых часов записался бы
    /// поверх них при следующем сохранении страницы.
    /// </summary>
    [Fact]
    public async Task LoadAsync_Failure_ShowsReasonAndHidesForm()
    {
        var harness = new Harness();

        harness.Api.Hours = (_, _) => Task.FromException<IReadOnlyList<BarberScheduleDayResponse>>(
            BarberCabinetApiError.Create(HttpStatusCode.InternalServerError));

        await harness.ViewModel.LoadAsync(SalonId);

        Assert.True(harness.ViewModel.HasLoadError);
        Assert.Equal(LoadFailedText, harness.ViewModel.LoadError);
        Assert.False(harness.ViewModel.ShowForm);
        Assert.False(harness.ViewModel.HasNoHours);
        Assert.False(harness.ViewModel.ShouldSave);
        Assert.False(harness.ViewModel.CanClear);
    }

    /// <summary>
    /// «Повторить» после отказа возвращает форму: страница остаётся открытой, и чтение можно
    /// повторить без её переоткрытия.
    /// </summary>
    [Fact]
    public async Task ReloadAsync_AfterFailure_ShowsFormAgain()
    {
        var harness = new Harness();

        harness.Api.Hours = (_, _) => Task.FromException<IReadOnlyList<BarberScheduleDayResponse>>(
            BarberCabinetApiError.Create(HttpStatusCode.InternalServerError));

        await harness.ViewModel.LoadAsync(SalonId);

        Assert.True(harness.ViewModel.HasLoadError);

        harness.Api.Hours = (_, _) => Task.FromResult<IReadOnlyList<BarberScheduleDayResponse>>(
            SavedWeek);

        await harness.ViewModel.ReloadCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.HasLoadError);
        Assert.True(harness.ViewModel.ShowForm);
        Assert.True(harness.ViewModel.HasHours);
    }

    /// <summary>
    /// Конец не позже начала — ошибка строки и всей формы: страница по ней гасит сохранение.
    /// </summary>
    [Fact]
    public async Task EndNotAfterStart_MarksDayAndFormInvalid()
    {
        var harness = new Harness();

        await harness.ViewModel.LoadAsync(SalonId);

        var monday = Row(harness.ViewModel, DayOfWeek.Monday);

        monday.EndTime = monday.StartTime;

        Assert.True(monday.IsInvalid);
        Assert.False(harness.ViewModel.IsValid);
    }

    /// <summary>
    /// У выходного дня время не проверяется: сервер его не смотрит, а владелец не должен
    /// ловить ошибку на строке, где полей времени даже не видно.
    /// </summary>
    [Fact]
    public async Task DayOffWithEqualTimes_DoesNotInvalidateForm()
    {
        var harness = new Harness();

        await harness.ViewModel.LoadAsync(SalonId);

        var saturday = Row(harness.ViewModel, DayOfWeek.Saturday);

        saturday.StartTime = new TimeSpan(10, 0, 0);
        saturday.EndTime = new TimeSpan(10, 0, 0);

        Assert.False(saturday.IsInvalid);
        Assert.True(harness.ViewModel.IsValid);
    }

    /// <summary>
    /// Запись всегда отправляет семь дней: частично сохранённых часов не бывает. Выходной
    /// уходит с <see cref="TimeOnly.MinValue"/> — так его понимает контракт.
    /// </summary>
    [Fact]
    public async Task SaveAsync_ValidForm_SendsSevenDays()
    {
        var harness = new Harness();

        await harness.ViewModel.LoadAsync(SalonId);

        var monday = Row(harness.ViewModel, DayOfWeek.Monday);

        monday.StartTime = new TimeSpan(9, 0, 0);
        monday.EndTime = new TimeSpan(18, 0, 0);

        var message = await harness.ViewModel.SaveAsync(SalonId);

        var request = Assert.Single(harness.Api.UpdateRequests);

        Assert.Equal(SalonId, request.SalonId);
        Assert.Equal(7, request.Request.Days.Count);
        Assert.Equal(
            WeekOrder,
            request.Request.Days.Select(day => day.DayOfWeek));

        var mondayRequest = request.Request.Days[0];

        Assert.False(mondayRequest.IsDayOff);
        Assert.Equal(new TimeOnly(9, 0), mondayRequest.StartTime);
        Assert.Equal(new TimeOnly(18, 0), mondayRequest.EndTime);

        var saturdayRequest = request.Request.Days[5];

        Assert.True(saturdayRequest.IsDayOff);
        Assert.Equal(TimeOnly.MinValue, saturdayRequest.StartTime);
        Assert.Equal(TimeOnly.MinValue, saturdayRequest.EndTime);
        Assert.Equal(SavedText, message);
        Assert.True(harness.ViewModel.HasHours);
        Assert.False(harness.ViewModel.HasError);
    }

    /// <summary>
    /// Часов у салона нет и владелец не трогал секцию: сохранение страницы не должно
    /// записывать шаблон — иначе один адрес молча сузил бы слоты всех мастеров.
    /// </summary>
    [Fact]
    public async Task SaveAsync_HoursNotSetAndUntouched_SendsNothing()
    {
        var harness = new Harness();

        await harness.ViewModel.LoadAsync(SalonId);

        var message = await harness.ViewModel.SaveAsync(SalonId);

        Assert.Null(message);
        Assert.Empty(harness.Api.UpdateRequests);
        Assert.False(harness.ViewModel.ShouldSave);
    }

    /// <summary>
    /// Флаг <c>force</c> снимает запрет «шаблон не пишется без правки дня»: отдельная страница
    /// «Часы работы» открыта именно за часами, и её «Сохранить» задаёт рамку у салона, где её
    /// ещё нет, — как пустой диалог веба.
    /// </summary>
    [Fact]
    public async Task SaveAsync_Force_WritesTemplateWithoutEdits()
    {
        var harness = new Harness();

        await harness.ViewModel.LoadAsync(SalonId);

        Assert.False(harness.ViewModel.ShouldSave);

        var message = await harness.ViewModel.SaveAsync(SalonId, force: true);

        var request = Assert.Single(harness.Api.UpdateRequests);

        Assert.Equal(7, request.Request.Days.Count);
        Assert.Equal(SavedText, message);
        Assert.True(harness.ViewModel.HasHours);
        Assert.False(harness.ViewModel.HasError);
    }

    /// <summary>
    /// Флаг <c>force</c> не обходит проверку недели: невалидный день не уходит и с ним, иначе
    /// страница записала бы график, который сервер всё равно отклонит.
    /// </summary>
    [Fact]
    public async Task SaveAsync_ForceWithInvalidDay_SendsNothing()
    {
        var harness = new Harness();

        await harness.ViewModel.LoadAsync(SalonId);

        var monday = Row(harness.ViewModel, DayOfWeek.Monday);

        monday.EndTime = monday.StartTime;

        var message = await harness.ViewModel.SaveAsync(SalonId, force: true);

        Assert.Null(message);
        Assert.Empty(harness.Api.UpdateRequests);
    }

    /// <summary>
    /// Владелец поправил день — шаблон перестаёт быть предложением и уходит семью днями.
    /// </summary>
    [Fact]
    public async Task SaveAsync_HoursNotSetThenEdited_SendsSevenDays()
    {
        var harness = new Harness();

        await harness.ViewModel.LoadAsync(SalonId);

        Assert.False(harness.ViewModel.ShouldSave);

        Row(harness.ViewModel, DayOfWeek.Monday).StartTime = new TimeSpan(9, 0, 0);

        Assert.True(harness.ViewModel.ShouldSave);

        await harness.ViewModel.SaveAsync(SalonId);

        Assert.Equal(7, Assert.Single(harness.Api.UpdateRequests).Request.Days.Count);
    }

    /// <summary>
    /// Мастера за новой рамкой показываются текстом: имена и дни, дни — в недельном порядке,
    /// даже если сервер прислал их вразнобой.
    /// </summary>
    [Fact]
    public async Task SaveAsync_Affected_RendersNamesAndDaysAsText()
    {
        var harness = new Harness();

        harness.Api.Hours = (_, _) => Task.FromResult<IReadOnlyList<BarberScheduleDayResponse>>(
            SavedWeek);

        await harness.ViewModel.LoadAsync(SalonId);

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

        var message = await harness.ViewModel.SaveAsync(SalonId);

        Assert.Equal(AffectedText, message);
    }

    /// <summary>
    /// Отказ записи остаётся причиной в секции и не выдаёт себя за успех: адрес и контакты
    /// к этому моменту уже сохранены, страница остаётся открытой.
    /// </summary>
    /// <param name="statusCode">Код ответа сервера.</param>
    /// <param name="expected">Ожидаемая причина.</param>
    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "Нет доступа к салону.")]
    [InlineData(HttpStatusCode.InternalServerError, SaveFailedText)]
    public async Task SaveAsync_Failure_ShowsReasonWithoutSuccess(
        HttpStatusCode statusCode,
        string expected)
    {
        var harness = new Harness();

        harness.Api.Hours = (_, _) => Task.FromResult<IReadOnlyList<BarberScheduleDayResponse>>(
            SavedWeek);

        await harness.ViewModel.LoadAsync(SalonId);

        harness.Api.Update = (_, _, _) =>
            Task.FromException<IReadOnlyList<SalonHoursViolationResponse>>(
                BarberCabinetApiError.Create(statusCode));

        var message = await harness.ViewModel.SaveAsync(SalonId);

        Assert.Null(message);
        Assert.Equal(expected, harness.ViewModel.ErrorMessage);
        Assert.True(harness.ViewModel.HasError);
    }

    /// <summary>
    /// Невалидный день не отправляется вовсе: кнопка сохранения страницы в этом состоянии
    /// погашена, и метод секции остаётся честным для прямого вызова.
    /// </summary>
    [Fact]
    public async Task SaveAsync_InvalidDay_SendsNothing()
    {
        var harness = new Harness();

        await harness.ViewModel.LoadAsync(SalonId);

        var monday = Row(harness.ViewModel, DayOfWeek.Monday);

        monday.EndTime = monday.StartTime;

        var message = await harness.ViewModel.SaveAsync(SalonId);

        Assert.Null(message);
        Assert.Empty(harness.Api.UpdateRequests);
    }

    /// <summary>
    /// Снятие часов — отдельный <c>DELETE</c>: пустая неделя в <c>PUT</c> значила бы «салон
    /// закрыт всегда». После снятия форма возвращается к шаблону, а кнопка пропадает.
    /// </summary>
    [Fact]
    public async Task ClearAsync_SavedHours_SendsDeleteAndResetsForm()
    {
        var harness = new Harness();

        harness.Api.Hours = (_, _) => Task.FromResult<IReadOnlyList<BarberScheduleDayResponse>>(
            SavedWeek);

        await harness.ViewModel.LoadAsync(SalonId);

        Assert.True(harness.ViewModel.CanClear);

        await harness.ViewModel.ClearCommand.ExecuteAsync(null);

        Assert.Equal(SalonId, Assert.Single(harness.Api.ClearRequests));
        Assert.False(harness.ViewModel.HasHours);
        Assert.False(harness.ViewModel.CanClear);
        Assert.True(harness.ViewModel.IsCleared);
        Assert.False(harness.ViewModel.ShouldSave);
        Assert.Equal(ClearedText, harness.ViewModel.StatusMessage);
        Assert.False(Row(harness.ViewModel, DayOfWeek.Monday).IsDayOff);
        Assert.Equal(new TimeSpan(10, 0, 0), Row(harness.ViewModel, DayOfWeek.Monday).StartTime);
        Assert.True(Row(harness.ViewModel, DayOfWeek.Sunday).IsDayOff);
        Assert.True(harness.ViewModel.IsValid);
    }

    /// <summary>
    /// После снятия сохранение страницы не возвращает рамку: иначе владелец стёр бы часы, а
    /// следующее сохранение контактов записало бы шаблон. Правка любого дня снимает запрет.
    /// </summary>
    [Fact]
    public async Task SaveAsync_AfterClearWithoutEdits_SkipsHours()
    {
        var harness = new Harness();

        harness.Api.Hours = (_, _) => Task.FromResult<IReadOnlyList<BarberScheduleDayResponse>>(
            SavedWeek);

        await harness.ViewModel.LoadAsync(SalonId);
        await harness.ViewModel.ClearCommand.ExecuteAsync(null);

        var message = await harness.ViewModel.SaveAsync(SalonId);

        Assert.Null(message);
        Assert.Empty(harness.Api.UpdateRequests);

        Row(harness.ViewModel, DayOfWeek.Monday).StartTime = new TimeSpan(9, 0, 0);

        await harness.ViewModel.SaveAsync(SalonId);

        Assert.Single(harness.Api.UpdateRequests);
    }

    /// <summary>
    /// Отказ снятия оставляет сохранённые часы и их форму: повторять есть что, а причина
    /// стоит в секции.
    /// </summary>
    [Fact]
    public async Task ClearAsync_Failure_ShowsReasonAndKeepsHours()
    {
        var harness = new Harness();

        harness.Api.Hours = (_, _) => Task.FromResult<IReadOnlyList<BarberScheduleDayResponse>>(
            SavedWeek);

        await harness.ViewModel.LoadAsync(SalonId);

        harness.Api.Clear = (_, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.InternalServerError));

        await harness.ViewModel.ClearCommand.ExecuteAsync(null);

        Assert.Equal(ClearFailedText, harness.ViewModel.ErrorMessage);
        Assert.True(harness.ViewModel.HasHours);
        Assert.True(harness.ViewModel.CanClear);
        Assert.Null(harness.ViewModel.StatusMessage);
    }

    /// <summary>
    /// Строка нужного дня: порядок формы фиксирован, но тест не должен зависеть от индексов.
    /// </summary>
    /// <param name="viewModel">Секция часов.</param>
    /// <param name="dayOfWeek">День недели.</param>
    /// <returns>Строка формы.</returns>
    private static SalonHoursDayRow Row(SalonHoursViewModel viewModel, DayOfWeek dayOfWeek) =>
        viewModel.Days.Single(day => day.DayOfWeek == dayOfWeek);

    /// <summary>
    /// Секция с подменённым клиентом салонов.
    /// </summary>
    private sealed class Harness
    {
        public Harness()
        {
            ViewModel = new SalonHoursViewModel(Api);
        }

        public FakeSalonsApi Api { get; } = new();

        public SalonHoursViewModel ViewModel { get; }
    }

    /// <summary>
    /// Подменённый клиент салонов: запоминает вызовы часов и отдаёт заданные ответы.
    /// </summary>
    /// <remarks>
    /// Методы адреса, контактов и состава честно падают: секция часов их не вызывает, и если
    /// вызов появится, тест скажет об этом, а не вернёт пустоту.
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
            throw new NotSupportedException("Секция часов не создаёт салон.");

        public Task UpdateLocationAsync(
            Guid salonId,
            UpdateSalonLocationRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Секция часов не правит адрес салона.");

        public Task UpdateContactInfoAsync(
            Guid salonId,
            UpdateSalonContactInfoRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Секция часов не правит контакты салона.");

        public Task<IReadOnlyList<SalonBarberResponse>> GetBarbersAsync(
            Guid salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Секция часов не читает состав салона.");

        public Task<IReadOnlyList<SalonBarberResponse>> SearchBarberCandidatesAsync(
            Guid salonId,
            string? search,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Секция часов не ищет мастеров.");

        public Task AddBarberAsync(
            Guid salonId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Секция часов не прикрепляет мастеров.");

        public Task AddBarberByEmailAsync(
            Guid salonId,
            string email,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Секция часов не добавляет мастеров по email.");

        public Task RemoveBarberAsync(
            Guid salonId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Секция часов не открепляет мастеров.");
    }
}
