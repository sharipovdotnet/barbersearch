using System.Net;
using BarberSearch.Contracts.BarberProfiles.AddBarberProfileTimeOff;
using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Contracts.BarberSalons.ReplaceWorkingSchedules;
using BarberSearch.Contracts.BarberSalons.SetScheduleException;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Barber;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-чтения раздела «Расписание» кабинета мастера: недельный снимок под ключом
/// текущей недели, пометка о сохранённых данных, ошибки без кэша и онлайн-правки.
/// </summary>
/// <remarks>
/// Ридер настоящий — с <see cref="InMemoryLocalCache"/> и управляемой связью, — а API подменён
/// приватным фейком: так проверяется связка ViewModel'и с кэшем, а не фейковый ридер. Часы
/// заморожены на 22:00 UTC субботы 14 ноября 2026: неделя начинается в понедельник 9 ноября.
/// </remarks>
public sealed class BarberScheduleOfflineTests
{
    private static readonly Guid BarberProfileId =
        Guid.Parse("9e300000-0000-4000-8000-000000000001");

    private static readonly Guid SalonId =
        Guid.Parse("9e300000-0000-4000-8000-000000000002");

    private static readonly Guid TimeOffId =
        Guid.Parse("9e300000-0000-4000-8000-000000000003");

    private static readonly DateTimeOffset Now = new(2026, 11, 14, 22, 0, 0, TimeSpan.Zero);

    private const string Moscow = "Europe/Moscow";
    private const string CurrentWeekResource = "barber-schedule:2026-11-09";
    private const string PreviousWeekResource = "barber-schedule:2026-11-02";
    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    [Fact]
    public async Task ActivateAsync_OfflineWithCachedWeek_ShowsWeekExceptionsTimeOffsAndNotice()
    {
        using var harness = new Harness(online: false);
        var savedAt = Now.AddHours(-2);

        await SeedWeekAsync(
            harness,
            WeekResponse(
                exceptions: [Exception(new DateOnly(2026, 11, 20))],
                timeOffs: [TimeOff()]),
            savedAt);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(TimeSpan.FromHours(20), viewModel.Days[0].EndTime);
        Assert.Equal("Klipp · Москва", viewModel.SingleSalonText);
        Assert.Equal(new DateOnly(2026, 11, 20), Assert.Single(viewModel.Exceptions).Date);
        Assert.Equal("Отпуск", Assert.Single(viewModel.TimeOffs).ReasonText);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(savedAt), viewModel.OfflineNotice);
        Assert.Equal(0, harness.Api.GetCalls);
        Assert.False(viewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task ActivateAsync_Online_StoresWeekUnderCurrentWeekKey()
    {
        using var harness = new Harness();
        harness.Api.Get = () => Task.FromResult(WeekResponse(timeOffs: [TimeOff()]));

        await harness.ViewModel.ActivateAsync();

        var entry = await harness.Cache.ReadAsync<BarberScheduleResponse>(
            CacheKeys.User(CurrentWeekResource));

        Assert.NotNull(entry);

        var stored = entry!;

        Assert.Equal(Now, stored.SavedAt);
        Assert.Equal(SalonId, Assert.Single(stored.Value.Salons).SalonId);
        Assert.Equal(TimeOffId, Assert.Single(stored.Value.TimeOffs).Id);
        Assert.Equal(1, harness.Api.GetCalls);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
    }

    [Fact]
    public async Task ActivateAsync_OfflineLaterInSameWeek_ReusesCachedWeekAndNotice()
    {
        using var harness = new Harness(online: false);
        var savedAt = Now.AddHours(-1);

        await SeedWeekAsync(harness, WeekResponse(), savedAt);

        await harness.ViewModel.ActivateAsync();

        harness.Time.Now = Now.AddDays(1);
        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(savedAt), viewModel.OfflineNotice);
        Assert.Equal(0, harness.Api.GetCalls);
    }

    [Fact]
    public async Task ActivateAsync_OfflineInNextWeek_DoesNotUsePreviousWeekSnapshot()
    {
        using var harness = new Harness(online: false);

        await SeedWeekAsync(harness, WeekResponse(), Now.AddHours(-1));

        harness.Time.Now = Now.AddDays(2);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Equal(0, harness.Api.GetCalls);
    }

    [Fact]
    public async Task ActivateAsync_OnlineInNextWeek_WritesSeparateWeekSnapshots()
    {
        using var harness = new Harness();
        harness.Time.Now = Now.AddDays(-7);

        await harness.ViewModel.ActivateAsync();

        harness.Time.Now = Now;
        harness.Api.Get = () => Task.FromResult(WeekResponse(mondayEndHour: 18));

        await harness.ViewModel.ActivateAsync();

        var previous = await harness.Cache.ReadAsync<BarberScheduleResponse>(
            CacheKeys.User(PreviousWeekResource));
        var current = await harness.Cache.ReadAsync<BarberScheduleResponse>(
            CacheKeys.User(CurrentWeekResource));

        Assert.NotNull(previous);
        Assert.NotNull(current);

        var previousEntry = previous!;
        var currentEntry = current!;

        Assert.Equal(new TimeOnly(20, 0), previousEntry.Value.Salons[0].Weekly[0].EndTime);
        Assert.Equal(new TimeOnly(18, 0), currentEntry.Value.Salons[0].Weekly[0].EndTime);
    }

    [Fact]
    public async Task ActivateAsync_OfflineWithExpiredWeek_ShowsNetworkError()
    {
        using var harness = new Harness(online: false);

        await SeedWeekAsync(
            harness,
            WeekResponse(),
            Now - CacheDurations.UserData - TimeSpan.FromSeconds(1));

        await harness.ViewModel.ActivateAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(0, harness.Api.GetCalls);
    }

    [Fact]
    public async Task ActivateAsync_OfflineWithoutCache_ShowsNetworkErrorWithoutRequests()
    {
        using var harness = new Harness(online: false);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.True(viewModel.IsAutoRetrying);
        Assert.Equal(0, harness.Api.GetCalls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "Сессия истекла — войдите снова.")]
    [InlineData(HttpStatusCode.NotFound, "Профиль или салон не найдены. Обновите страницу.")]
    public async Task ActivateAsync_OnlineTerminalError_DoesNotFallBackToCachedWeek(
        HttpStatusCode statusCode,
        string expectedMessage)
    {
        using var harness = new Harness();

        await SeedWeekAsync(harness, WeekResponse(), Now.AddMinutes(-5));

        harness.Api.Get = () => Task.FromException<BarberScheduleResponse>(
            BarberCabinetApiError.Create(statusCode, "barberSchedule.test"));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.Equal(expectedMessage, viewModel.ErrorMessage);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.GetCalls);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.False(viewModel.ReadAutoRetry.IsRunning);

        var entry = await harness.Cache.ReadAsync<BarberScheduleResponse>(
            CacheKeys.User(CurrentWeekResource));

        Assert.NotNull(entry);
    }

    [Fact]
    public async Task ActivateAsync_AfterCachedWeek_FreshResponseClearsNoticeAndUpdatesSnapshot()
    {
        using var harness = new Harness(online: false);

        await SeedWeekAsync(harness, WeekResponse(), Now.AddHours(-2));

        await harness.ViewModel.ActivateAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Api.Get = () => Task.FromResult(WeekResponse(mondayEndHour: 18));

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(TimeSpan.FromHours(18), viewModel.Days[0].EndTime);
        Assert.Equal(1, harness.Api.GetCalls);

        var entry = await harness.Cache.ReadAsync<BarberScheduleResponse>(
            CacheKeys.User(CurrentWeekResource));

        Assert.NotNull(entry);

        var stored = entry!;

        Assert.Equal(Now, stored.SavedAt);
        Assert.Equal(new TimeOnly(18, 0), stored.Value.Salons[0].Weekly[0].EndTime);
    }

    [Fact]
    public async Task SaveCommand_Offline_ShowsErrorAndDoesNotChangeShownWeekOrCache()
    {
        using var harness = new Harness(online: false);
        var savedAt = Now.AddHours(-1);

        await SeedWeekAsync(harness, WeekResponse(), savedAt);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;

        viewModel.Days[0].EndTime = TimeSpan.FromHours(18);
        harness.Api.Replace = () => Task.FromException(new HttpRequestException("offline"));

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(1, harness.Api.WeekWrites);
        Assert.Equal(NetworkText, viewModel.SaveError);
        Assert.False(viewModel.IsSaving);
        Assert.True(viewModel.IsDirty);
        Assert.Equal(TimeSpan.FromHours(18), viewModel.Days[0].EndTime);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(0, harness.Api.GetCalls);

        var entry = await harness.Cache.ReadAsync<BarberScheduleResponse>(
            CacheKeys.User(CurrentWeekResource));

        Assert.NotNull(entry);

        var stored = entry!;

        Assert.Equal(savedAt, stored.SavedAt);
        Assert.Equal(new TimeOnly(20, 0), stored.Value.Salons[0].Weekly[0].EndTime);
    }

    [Fact]
    public async Task AddExceptionAndTimeOff_Offline_ShowErrorsWithoutChangingShownDataOrCache()
    {
        using var harness = new Harness(online: false);
        var savedAt = Now.AddHours(-1);

        await SeedWeekAsync(harness, WeekResponse(), savedAt);

        await harness.ViewModel.ActivateAsync();

        var viewModel = harness.ViewModel;
        harness.Api.SetException = () => Task.FromException(new HttpRequestException("offline"));
        harness.Api.AddTimeOff = () => Task.FromException(new HttpRequestException("offline"));

        await viewModel.AddExceptionCommand.ExecuteAsync(null);
        await viewModel.AddTimeOffCommand.ExecuteAsync(null);

        Assert.Equal(1, harness.Api.ExceptionWrites);
        Assert.Equal(1, harness.Api.TimeOffWrites);
        Assert.Equal(NetworkText, viewModel.ExceptionError);
        Assert.Equal(NetworkText, viewModel.TimeOffError);
        Assert.False(viewModel.HasExceptions);
        Assert.False(viewModel.HasTimeOffs);
        Assert.False(viewModel.IsSaving);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(0, harness.Api.GetCalls);

        var entry = await harness.Cache.ReadAsync<BarberScheduleResponse>(
            CacheKeys.User(CurrentWeekResource));

        Assert.NotNull(entry);

        var stored = entry!;

        Assert.Equal(savedAt, stored.SavedAt);
        Assert.Empty(stored.Value.Salons[0].Exceptions);
        Assert.Empty(stored.Value.TimeOffs);
    }

    [Fact]
    public async Task ActivateAsync_WithoutOfflineReader_KeepsDirectApiBehavior()
    {
        using var success = new Harness(useOffline: false);
        success.Api.Get = () => Task.FromResult(WeekResponse(mondayEndHour: 18));

        await success.ViewModel.ActivateAsync();

        Assert.True(success.ViewModel.ShowContent);
        Assert.False(success.ViewModel.HasOfflineNotice);
        Assert.Equal(TimeSpan.FromHours(18), success.ViewModel.Days[0].EndTime);
        Assert.Equal(1, success.Api.GetCalls);

        using var failure = new Harness(online: false, useOffline: false);
        failure.Api.Get = () => Task.FromException<BarberScheduleResponse>(
            new HttpRequestException("offline"));

        await failure.ViewModel.ActivateAsync();

        Assert.True(failure.ViewModel.ShowError);
        Assert.Equal(NetworkText, failure.ViewModel.ErrorMessage);
        Assert.False(failure.ViewModel.HasOfflineNotice);
        Assert.Equal(1, failure.Api.GetCalls);
    }

    /// <summary>
    /// Ответ расписания с одним салоном в Москве и неделей по умолчанию.
    /// </summary>
    /// <param name="exceptions">Исключения на даты.</param>
    /// <param name="timeOffs">Отпуска профиля.</param>
    /// <param name="mondayEndHour">Окончание рабочего понедельника.</param>
    /// <returns>Ответ для раздела.</returns>
    private static BarberScheduleResponse WeekResponse(
        IReadOnlyList<BarberScheduleExceptionResponse>? exceptions = null,
        IReadOnlyList<BarberScheduleTimeOffResponse>? timeOffs = null,
        int mondayEndHour = 20) =>
        new(
            BarberProfileId,
            [
                new BarberScheduleSalonResponse(
                    SalonId,
                    "Klipp",
                    "Москва",
                    Moscow,
                    true,
                    Week(mondayEndHour),
                    exceptions ?? [],
                    PlaceKind.Salon),
            ],
            timeOffs ?? []);

    /// <summary>
    /// Недельный шаблон: будни 10:00–20:00, выходные — суббота и воскресенье.
    /// </summary>
    /// <param name="mondayEndHour">Окончание рабочего понедельника.</param>
    /// <returns>Семь дней, понедельник первый.</returns>
    private static IReadOnlyList<BarberScheduleDayResponse> Week(int mondayEndHour) =>
    [
        Day(DayOfWeek.Monday, endHour: mondayEndHour),
        Day(DayOfWeek.Tuesday),
        Day(DayOfWeek.Wednesday),
        Day(DayOfWeek.Thursday),
        Day(DayOfWeek.Friday),
        Day(DayOfWeek.Saturday, isDayOff: true),
        Day(DayOfWeek.Sunday, isDayOff: true),
    ];

    /// <summary>
    /// Один день недельного шаблона.
    /// </summary>
    /// <param name="dayOfWeek">День недели.</param>
    /// <param name="isDayOff">Выходной ли день.</param>
    /// <param name="startHour">Начало работы.</param>
    /// <param name="endHour">Окончание работы.</param>
    /// <returns>День ответа расписания.</returns>
    private static BarberScheduleDayResponse Day(
        DayOfWeek dayOfWeek,
        bool isDayOff = false,
        int startHour = 10,
        int endHour = 20) =>
        new(
            dayOfWeek,
            isDayOff,
            new TimeOnly(startHour, 0),
            new TimeOnly(endHour, 0));

    /// <summary>
    /// Исключение-выходной на дату.
    /// </summary>
    /// <param name="date">Локальная дата салона.</param>
    /// <returns>Исключение ответа расписания.</returns>
    private static BarberScheduleExceptionResponse Exception(DateOnly date) =>
        new(date, true, TimeOnly.MinValue, TimeOnly.MinValue, "Съёмки");

    /// <summary>
    /// Отпуск 15–17 ноября в Москве.
    /// </summary>
    /// <returns>Отпуск ответа расписания.</returns>
    private static BarberScheduleTimeOffResponse TimeOff() =>
        new(
            TimeOffId,
            new DateTimeOffset(2026, 11, 14, 21, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 17, 21, 0, 0, TimeSpan.Zero),
            "Отпуск");

    /// <summary>
    /// Кладёт снимок недели в кэш с заданным моментом сохранения и возвращает часы на «сейчас».
    /// </summary>
    /// <param name="harness">Собранное окружение.</param>
    /// <param name="schedule">Ответ расписания.</param>
    /// <param name="savedAt">Момент сохранения в UTC.</param>
    /// <returns>Задача записи.</returns>
    private static async Task SeedWeekAsync(
        Harness harness,
        BarberScheduleResponse schedule,
        DateTimeOffset savedAt)
    {
        harness.Time.Now = savedAt;
        await harness.Cache.WriteAsync(CacheKeys.User(CurrentWeekResource), schedule);
        harness.Time.Now = Now;
    }

    /// <summary>
    /// Пауза цикла повтора, которая ждёт отмены: тест не ждёт настоящих секунд.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены цикла.</param>
    /// <returns>Задача до отмены.</returns>
    private static Task WaitForCancellationAsync(CancellationToken cancellationToken)
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        cancellationToken.Register(() => pending.TrySetCanceled(cancellationToken));

        return pending.Task;
    }

    /// <summary>
    /// Замороженные часы: момент сохранения в кэше, TTL и «сейчас» экрана.
    /// </summary>
    /// <param name="now">Зафиксированный момент.</param>
    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// Подменённая связь: тест сам решает, есть ли сеть.
    /// </summary>
    private sealed class FakeConnectivity : IConnectivity
    {
        public bool IsOnline { get; set; }

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }

    /// <summary>
    /// Подменённый клиент расписания: отдаёт заданный ответ и считает чтения и записи.
    /// </summary>
    private sealed class FakeScheduleApi : IBarberScheduleApi
    {
        public Func<Task<BarberScheduleResponse>> Get { get; set; } =
            () => Task.FromResult(WeekResponse());

        public Func<Task> Replace { get; set; } =
            () => throw new NotSupportedException("Тест не сохраняет неделю.");

        public Func<Task> SetException { get; set; } =
            () => throw new NotSupportedException("Тест не ставит исключение.");

        public Func<Task> AddTimeOff { get; set; } =
            () => throw new NotSupportedException("Тест не добавляет отпуск.");

        public int GetCalls { get; private set; }

        public int WeekWrites { get; private set; }

        public int ExceptionWrites { get; private set; }

        public int TimeOffWrites { get; private set; }

        public Task<BarberScheduleResponse> GetAsync(
            Guid barberProfileId,
            DateOnly? from = null,
            DateOnly? toDate = null,
            CancellationToken cancellationToken = default)
        {
            GetCalls++;

            return Get();
        }

        public Task ReplaceWorkingSchedulesAsync(
            Guid barberProfileId,
            Guid salonId,
            ReplaceWorkingSchedulesRequest request,
            bool force = false,
            CancellationToken cancellationToken = default)
        {
            WeekWrites++;

            return Replace();
        }

        public Task SetScheduleExceptionAsync(
            Guid barberProfileId,
            Guid salonId,
            DateOnly exceptionDate,
            SetScheduleExceptionRequest request,
            bool force = false,
            CancellationToken cancellationToken = default)
        {
            ExceptionWrites++;

            return SetException();
        }

        public Task RemoveScheduleExceptionAsync(
            Guid barberProfileId,
            Guid salonId,
            DateOnly exceptionDate,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест не снимает исключение.");

        public Task AddTimeOffAsync(
            Guid barberProfileId,
            AddBarberProfileTimeOffRequest request,
            bool force = false,
            CancellationToken cancellationToken = default)
        {
            TimeOffWrites++;

            return AddTimeOff();
        }

        public Task RemoveTimeOffAsync(
            Guid barberProfileId,
            Guid timeOffId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест не удаляет отпуск.");
    }

    /// <summary>
    /// Собранный раздел с настоящим ридером, кэшем в памяти и подменённым API.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(bool online = true, bool useOffline = true)
        {
            Connectivity = new FakeConnectivity { IsOnline = online };
            Cache = new InMemoryLocalCache(Time);

            var reader = new OfflineReader(Cache, Connectivity, Time);

            ViewModel = new BarberScheduleViewModel(
                Api,
                Time,
                new AutoRetryLoop(
                    static (_, cancellationToken) => WaitForCancellationAsync(cancellationToken),
                    [TimeSpan.FromSeconds(1)]),
                useOffline ? reader : null);
            ViewModel.Initialize(BarberProfileId);
        }

        public FakeScheduleApi Api { get; } = new();

        public MutableTimeProvider Time { get; } = new(Now);

        public FakeConnectivity Connectivity { get; }

        public InMemoryLocalCache Cache { get; }

        public BarberScheduleViewModel ViewModel { get; }

        public void Dispose() => ViewModel.Deactivate();
    }
}
