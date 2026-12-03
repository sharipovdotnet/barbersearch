using BarberSearch.Application.Salons;
using BarberSearch.Application.Salons.UpdateSalonWorkingHours;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Salons;
using BarberSearch.Domain.WorkingSchedules;
using Microsoft.Extensions.Logging.Abstractions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Часы работы салона: замена рамки возвращает мастеров, чьи графики вылезли за неё,
/// чтение отдаёт неделю, снятие опустошает набор. Чужой салон закрыт.
/// </summary>
/// <remarks>
/// Салон создаётся фабрикой <see cref="Salon.SubmitByOwner"/>, поэтому владелец — связь
/// <c>OwnerUserId</c>, а не роль пользователя. Сравнение с рамкой делает
/// <c>SalonHoursGuard.FindOutsideDays</c> — тот же код, что отвечает <c>409</c> на записи
/// графика, поэтому здесь проверяется только склейка: кто попал в ответ и почему.
/// </remarks>
public class SalonWorkingHoursTests
{
    private const string FIRST_BARBER = "Ivan";
    private const string SECOND_BARBER = "Petr";

    [Fact]
    public async Task Update_returns_barbers_whose_schedule_is_outside_the_new_frame()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        Assert.True(salon.ReplaceWorkingHours(
            Week(new TimeOnly(9, 0), new TimeOnly(22, 0))).IsSuccess);

        var salons = new FakeSalonRepository();
        salons.AddSalon(salon);

        var late = BarberWithLateDay(
            FIRST_BARBER,
            DayOfWeek.Tuesday,
            new TimeOnly(10, 0),
            new TimeOnly(21, 0));
        var inside = BarberWithFixedHours(SECOND_BARBER, new TimeOnly(11, 0), new TimeOnly(19, 0));
        salons.AddBarberSchedule(salon.Id, late);
        salons.AddBarberSchedule(salon.Id, inside);

        var handler = new UpdateSalonWorkingHoursHandler(
            salons,
            new FakeCurrentUser(ownerId),
            NullLogger<UpdateSalonWorkingHoursHandler>.Instance);

        var result = await handler.Handle(
            NewCommand(salon.Id, new TimeOnly(10, 0), new TimeOnly(20, 0)),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        var affected = Assert.Single(result.Value.Affected);
        Assert.Equal(late.BarberProfileId, affected.BarberProfileId);
        Assert.Equal(FIRST_BARBER, affected.DisplayName);
        var day = Assert.Single(affected.Days);
        Assert.Equal(DayOfWeek.Tuesday, day);

        // Рамка сохранена целиком: смена часов не блокируется и графики не отменяет.
        Assert.Equal(1, salons.UpdateCalls);
        Assert.Equal(7, salon.WorkingHours.Count);
        Assert.All(
            salon.WorkingHours,
            hours => Assert.Equal(new TimeOnly(20, 0), hours.EndTime));
    }

    [Fact]
    public async Task Update_returns_empty_list_when_every_barber_is_inside_the_new_frame()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);

        var salons = new FakeSalonRepository();
        salons.AddSalon(salon);
        salons.AddBarberSchedule(
            salon.Id,
            BarberWithFixedHours(FIRST_BARBER, new TimeOnly(11, 0), new TimeOnly(19, 0)));
        salons.AddBarberSchedule(
            salon.Id,
            BarberWithFixedHours(SECOND_BARBER, new TimeOnly(10, 0), new TimeOnly(20, 0)));

        var handler = new UpdateSalonWorkingHoursHandler(
            salons,
            new FakeCurrentUser(ownerId),
            NullLogger<UpdateSalonWorkingHoursHandler>.Instance);

        var result = await handler.Handle(
            NewCommand(salon.Id, new TimeOnly(10, 0), new TimeOnly(20, 0)),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value.Affected);
        Assert.Equal(1, salons.UpdateCalls);
    }

    [Fact]
    public async Task Update_by_foreign_user_returns_forbidden_and_saves_nothing()
    {
        var salon = CreateSalon(Guid.CreateVersion7());
        var salons = new FakeSalonRepository();
        salons.AddSalon(salon);

        var handler = new UpdateSalonWorkingHoursHandler(
            salons,
            new FakeCurrentUser(Guid.CreateVersion7()),
            NullLogger<UpdateSalonWorkingHoursHandler>.Instance);

        var result = await handler.Handle(
            NewCommand(salon.Id, new TimeOnly(10, 0), new TimeOnly(20, 0)),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.FORBIDDEN, result.Error.Errors[0].Type);
        Assert.Equal(ApiErrorCodes.Auth.Forbidden, result.Error.Errors[0].Code);
        Assert.Equal(0, salons.UpdateCalls);
        Assert.Equal(0, salons.GetBarberSchedulesCalls);
        Assert.Empty(salon.WorkingHours);
    }

    [Fact]
    public async Task Admin_can_replace_hours_of_a_salon_without_owner()
    {
        var salon = CreateAdminSalon();
        Assert.Null(salon.OwnerUserId);

        var salons = new FakeSalonRepository();
        salons.AddSalon(salon);

        var handler = new UpdateSalonWorkingHoursHandler(
            salons,
            new FakeCurrentUser(Guid.CreateVersion7(), isAdmin: true),
            NullLogger<UpdateSalonWorkingHoursHandler>.Instance);

        var result = await handler.Handle(
            NewCommand(salon.Id, new TimeOnly(10, 0), new TimeOnly(20, 0)),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(7, salon.WorkingHours.Count);
        Assert.Equal(1, salons.UpdateCalls);
    }

    [Fact]
    public async Task Update_when_barber_schedules_cannot_be_read_keeps_the_frame_and_saves_nothing()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        Assert.True(salon.ReplaceWorkingHours(
            Week(new TimeOnly(9, 0), new TimeOnly(22, 0))).IsSuccess);

        var salons = new FakeSalonRepository();
        salons.AddSalon(salon);

        var failure = new Failure(Error.Failure(
            "salon.barberSchedules.read",
            "Reading barber schedules failed."));
        salons.GetBarberSchedulesFailure = failure;

        var handler = new UpdateSalonWorkingHoursHandler(
            salons,
            new FakeCurrentUser(ownerId),
            NullLogger<UpdateSalonWorkingHoursHandler>.Instance);

        var result = await handler.Handle(
            NewCommand(salon.Id, new TimeOnly(10, 0), new TimeOnly(20, 0)),
            CancellationToken.None);

        // Чтение графиков падает до замены рамки: агрегат не тронут, сохранения нет.
        Assert.True(result.IsFailure);
        Assert.Same(failure, result.Error);
        Assert.Equal(0, salons.UpdateCalls);
        Assert.Equal(7, salon.WorkingHours.Count);
        Assert.All(
            salon.WorkingHours,
            hours => Assert.Equal(new TimeOnly(22, 0), hours.EndTime));
    }

    [Fact]
    public async Task Update_with_incomplete_week_is_rejected_by_the_domain_and_saves_nothing()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        var salons = new FakeSalonRepository();
        salons.AddSalon(salon);

        var handler = new UpdateSalonWorkingHoursHandler(
            salons,
            new FakeCurrentUser(ownerId),
            NullLogger<UpdateSalonWorkingHoursHandler>.Instance);

        var sixDays = Week(new TimeOnly(10, 0), new TimeOnly(20, 0)).Take(6).ToList();

        var result = await handler.Handle(
            new UpdateSalonWorkingHoursCommand(salon.Id, sixDays),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.VALIDATION, result.Error.Errors[0].Type);
        Assert.Equal("salon.replaceWorkingHours.days", result.Error.Errors[0].Code);
        Assert.Equal(0, salons.UpdateCalls);
        Assert.Empty(salon.WorkingHours);
    }

    [Fact]
    public async Task Get_returns_empty_array_when_hours_are_not_set()
    {
        var salon = CreateSalon(Guid.CreateVersion7());
        var salons = new FakeSalonRepository();
        salons.AddSalon(salon);

        var result = await new GetSalonWorkingHoursHandler(
                salons,
                NullLogger<GetSalonWorkingHoursHandler>.Instance)
            .Handle(new GetSalonWorkingHoursQuery(salon.Id), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value.WorkingHours);
    }

    [Fact]
    public async Task Get_returns_seven_days_from_monday_to_sunday_when_hours_are_set()
    {
        var salon = CreateSalon(Guid.CreateVersion7());
        Assert.True(salon.ReplaceWorkingHours(
            Week(new TimeOnly(10, 0), new TimeOnly(20, 0), DayOfWeek.Sunday)).IsSuccess);

        var salons = new FakeSalonRepository();
        salons.AddSalon(salon);

        var result = await new GetSalonWorkingHoursHandler(
                salons,
                NullLogger<GetSalonWorkingHoursHandler>.Instance)
            .Handle(new GetSalonWorkingHoursQuery(salon.Id), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(7, result.Value.WorkingHours.Count);
        Assert.Equal(DayOfWeek.Monday, result.Value.WorkingHours[0].DayOfWeek);
        Assert.Equal(DayOfWeek.Sunday, result.Value.WorkingHours[6].DayOfWeek);
        Assert.Equal(new TimeOnly(10, 0), result.Value.WorkingHours[0].StartTime);
        Assert.Equal(new TimeOnly(20, 0), result.Value.WorkingHours[0].EndTime);
        Assert.True(result.Value.WorkingHours[6].IsDayOff);
    }

    [Fact]
    public async Task Get_unknown_salon_returns_not_found()
    {
        var salons = new FakeSalonRepository();

        var result = await new GetSalonWorkingHoursHandler(
                salons,
                NullLogger<GetSalonWorkingHoursHandler>.Instance)
            .Handle(new GetSalonWorkingHoursQuery(Guid.CreateVersion7()), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NOT_FOUND, result.Error.Errors[0].Type);
        Assert.Equal(ApiErrorCodes.Salon.NotFound, result.Error.Errors[0].Code);
    }

    [Fact]
    public async Task Delete_clears_salon_hours()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        Assert.True(salon.ReplaceWorkingHours(
            Week(new TimeOnly(10, 0), new TimeOnly(20, 0))).IsSuccess);

        var salons = new FakeSalonRepository();
        salons.AddSalon(salon);

        var handler = new ClearSalonWorkingHoursHandler(
            salons,
            new FakeCurrentUser(ownerId),
            NullLogger<ClearSalonWorkingHoursHandler>.Instance);

        var result = await handler.Handle(
            new ClearSalonWorkingHoursCommand(salon.Id),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Empty(salon.WorkingHours);
        Assert.Equal(1, salons.UpdateCalls);
    }

    [Fact]
    public async Task Delete_by_foreign_user_returns_forbidden_and_keeps_the_frame()
    {
        var salon = CreateSalon(Guid.CreateVersion7());
        Assert.True(salon.ReplaceWorkingHours(
            Week(new TimeOnly(10, 0), new TimeOnly(20, 0))).IsSuccess);

        var salons = new FakeSalonRepository();
        salons.AddSalon(salon);

        var handler = new ClearSalonWorkingHoursHandler(
            salons,
            new FakeCurrentUser(Guid.CreateVersion7()),
            NullLogger<ClearSalonWorkingHoursHandler>.Instance);

        var result = await handler.Handle(
            new ClearSalonWorkingHoursCommand(salon.Id),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.FORBIDDEN, result.Error.Errors[0].Type);
        Assert.Equal(0, salons.UpdateCalls);
        Assert.Equal(7, salon.WorkingHours.Count);
    }

    private static UpdateSalonWorkingHoursCommand NewCommand(
        Guid salonId,
        TimeOnly start,
        TimeOnly end)
        => new(salonId, Week(start, end));

    private static IReadOnlyList<WorkingDaySchedule> Week(
        TimeOnly start,
        TimeOnly end,
        DayOfWeek? dayOff = null)
        => [.. Enum.GetValues<DayOfWeek>().Select(day => day == dayOff
            ? new WorkingDaySchedule(day, true, TimeOnly.MinValue, TimeOnly.MinValue)
            : new WorkingDaySchedule(day, false, start, end))];

    private static BarberScheduleSnapshot BarberWithFixedHours(
        string displayName,
        TimeOnly start,
        TimeOnly end)
        => new(
            Guid.CreateVersion7(),
            displayName,
            [.. Enum.GetValues<DayOfWeek>()
                .Select(day => new WorkingDaySchedule(day, false, start, end))]);

    private static BarberScheduleSnapshot BarberWithLateDay(
        string displayName,
        DayOfWeek lateDay,
        TimeOnly lateStart,
        TimeOnly lateEnd)
        => new(
            Guid.CreateVersion7(),
            displayName,
            [.. Enum.GetValues<DayOfWeek>().Select(day => day == lateDay
                ? new WorkingDaySchedule(day, false, lateStart, lateEnd)
                : new WorkingDaySchedule(day, false, new TimeOnly(11, 0), new TimeOnly(19, 0)))]);

    private static Salon CreateSalon(Guid ownerUserId)
        => Salon.SubmitByOwner(
            ownerUserId,
            "Owner Salon",
            "Tverskaya 1",
            "Moscow",
            "RU",
            "Europe/Moscow",
            55.7558,
            37.6173).Value;

    private static Salon CreateAdminSalon()
        => Salon.Create(
            "Admin Salon",
            "Tverskaya 1",
            "Moscow",
            "RU",
            "Europe/Moscow",
            55.7558,
            37.6173).Value;
}
