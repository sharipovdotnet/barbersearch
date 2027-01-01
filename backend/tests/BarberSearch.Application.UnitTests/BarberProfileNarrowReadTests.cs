using BarberSearch.Application.BarberProfiles.ActivateBarberProfile;
using BarberSearch.Application.BarberProfiles.AddBarberProfileSalon;
using BarberSearch.Application.BarberProfiles.AddBarberProfileService;
using BarberSearch.Application.BarberProfiles.AddBarberProfileSpecialization;
using BarberSearch.Application.BarberProfiles.AddBarberProfileTimeOff;
using BarberSearch.Application.BarberProfiles.ChangeBarberProfileGrade;
using BarberSearch.Application.BarberProfiles.FindBarberProfileSalon;
using BarberSearch.Application.BarberProfiles.RemoveBarberProfileService;
using BarberSearch.Application.BarberProfiles.ReorderBarberProfilePhoto;
using BarberSearch.Application.BarberProfiles.SetBarberProfilePrimarySalon;
using BarberSearch.Application.BarberProfiles.UpdateBarberProfile;
using BarberSearch.Application.BarberSalons.AddBarberSalonWorkingSchedule;
using BarberSearch.Application.PortfolioPhotos.UnpublishPortfolioPhoto;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.BarberProfiles.FindBarberProfileSalon;
using BarberSearch.Contracts.BarberProfiles.UpdateBarberProfile;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using BarberSearch.Domain.WorkingSchedules;
using Microsoft.Extensions.Logging.Abstractions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// R-12: write-обработчики не грузят полный агрегат профиля. Каждый сценарий проверяет,
/// что репозиторий вызвал ровно одно узкое чтение, а доменный инвариант при этом сохранён.
/// </summary>
public class BarberProfileNarrowReadTests
{
    private static BarberProfile CreateProfile(
        Guid userId,
        int bufferMinutes = 0,
        string? phoneNumber = null,
        string? telegramUsername = null,
        string? maxUsername = null)
        => BarberProfile.Create(
            userId,
            "Master Barber",
            5,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            bufferMinutes: bufferMinutes,
            phoneNumber: phoneNumber,
            telegramUsername: telegramUsername,
            maxUsername: maxUsername).Value;

    private static (BarberProfile Profile, FakeBarberProfileRepository Repository, Guid OwnerId) CreateOwner()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId, telegramUsername: "master_barber");
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);

        return (profile, repository, ownerId);
    }

    [Fact]
    public async Task Activate_LoadsOnlyRoot()
    {
        var (profile, repository, ownerId) = CreateOwner();
        var handler = new ActivateBarberProfileHandler(
            repository,
            NullLogger<ActivateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));

        var result = await handler.Handle(
            new ActivateBarberProfileCommand(profile.Id),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(["root"], repository.LoadCalls);
    }

    [Fact]
    public async Task UpdateProfile_LoadsOnlyRoot()
    {
        var (profile, repository, ownerId) = CreateOwner();
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: []);

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(["root"], repository.LoadCalls);
        Assert.Equal("Updated Barber", profile.DisplayName.Value);
    }

    [Fact]
    public async Task UpdateProfile_WithoutBufferField_KeepsTheStoredBuffer()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(
            ownerId,
            bufferMinutes: 15,
            telegramUsername: "master_barber");
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: []);

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        // null в запросе — «не менять»: старый клиент не сбрасывает буфер в ноль.
        Assert.Equal(15, profile.BufferMinutes);
    }

    [Fact]
    public async Task UpdateProfile_ChangesWorkPhoneToCanonicalValue()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(
            ownerId,
            phoneNumber: "9991234567",
            telegramUsername: "master_barber");
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: [],
            PhoneNumber: "8 (999) 765-43-21");

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("+79997654321", profile.PhoneNumber?.Value);
        Assert.Equal(1, repository.UpdateCallCount);
    }

    [Fact]
    public async Task UpdateProfile_WithoutWorkPhone_KeepsStoredValue()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(
            ownerId,
            phoneNumber: "9991234567",
            telegramUsername: "master_barber");
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: []);

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("+79991234567", profile.PhoneNumber?.Value);
    }

    [Fact]
    public async Task UpdateProfile_ChangesTelegramUsernameToCanonicalValue()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId, telegramUsername: "old_barber");
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: [],
            TelegramUsername: "  @Ivan_Barber  ");

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("ivan_barber", profile.TelegramUsername?.Value);
        Assert.False(profile.IsTelegramUsernameVerified);
        Assert.Equal(1, repository.UpdateCallCount);
    }

    [Fact]
    public async Task UpdateProfile_WithoutTelegramUsername_KeepsStoredValue()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId, telegramUsername: "ivan_barber");
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: []);

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        // null в запросе — «не менять»: старый клиент не знает о поле и не очищает имя.
        Assert.Equal("ivan_barber", profile.TelegramUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_WithEmptyTelegramUsername_ClearsStoredValue()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(
            ownerId,
            telegramUsername: "ivan_barber",
            maxUsername: "max_barber");
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: [],
            TelegramUsername: "   ");

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Null(profile.TelegramUsername);
        Assert.Equal("max_barber", profile.MaxUsername?.Value);
        Assert.False(profile.IsTelegramUsernameVerified);
    }

    [Fact]
    public async Task UpdateProfile_WithInvalidTelegramUsername_ReturnsValidationAndDoesNotSave()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId, telegramUsername: "ivan_barber");
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: [],
            TelegramUsername: "not a telegram username");

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("barberProfile.telegramUsername", error.Code);
        Assert.Equal("telegramUsername", error.InvalidField);
        Assert.Equal("ivan_barber", profile.TelegramUsername?.Value);
        Assert.Equal(0, repository.UpdateCallCount);
    }

    [Fact]
    public async Task UpdateProfile_ChangesMaxUsernameToCanonicalValue()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId, maxUsername: "old_barber");
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: [],
            MaxUsername: "  @Ivan_Barber  ");

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("ivan_barber", profile.MaxUsername?.Value);
        Assert.Equal(1, repository.UpdateCallCount);
    }

    [Fact]
    public async Task UpdateProfile_WithoutMaxUsername_KeepsStoredValue()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId, maxUsername: "ivan_barber");
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: []);

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        // null в запросе — «не менять»: старый клиент не знает о поле и не очищает имя MAX.
        Assert.Equal("ivan_barber", profile.MaxUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_WithEmptyMaxUsername_ClearsStoredValue()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(
            ownerId,
            telegramUsername: "telegram_barber",
            maxUsername: "ivan_barber");
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: [],
            MaxUsername: "   ");

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Null(profile.MaxUsername);
        Assert.Equal("telegram_barber", profile.TelegramUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_WithInvalidMaxUsername_ReturnsValidationAndDoesNotSave()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId, maxUsername: "ivan_barber");
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: [],
            MaxUsername: "not a max username");

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("barberProfile.updateProfile.maxUsername", error.Code);
        Assert.Equal("maxUsername", error.InvalidField);
        Assert.Equal("ivan_barber", profile.MaxUsername?.Value);
        Assert.Equal(0, repository.UpdateCallCount);
    }

    [Fact]
    public async Task UpdateProfile_WithoutAnyUsername_ReturnsValidationAndDoesNotSave()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId);
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: []);

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("barberProfile.updateProfile.usernameRequired", error.Code);
        Assert.Null(error.InvalidField);
        Assert.Equal("Master Barber", profile.DisplayName.Value);
        Assert.Equal(0, repository.UpdateCallCount);
    }

    [Fact]
    public async Task UpdateProfile_ClearingOnlyUsername_ReturnsValidationAndDoesNotSave()
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(ownerId, maxUsername: "ivan_barber");
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: [],
            MaxUsername: "   ");

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("barberProfile.updateProfile.usernameRequired", error.Code);
        Assert.Equal("ivan_barber", profile.MaxUsername?.Value);
        Assert.Equal(0, repository.UpdateCallCount);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("4951234567")]
    public async Task UpdateProfile_WithEmptyOrInvalidWorkPhone_ReturnsValidationAndDoesNotSave(
        string phoneNumber)
    {
        var ownerId = Guid.CreateVersion7();
        var profile = CreateProfile(
            ownerId,
            phoneNumber: "9991234567",
            telegramUsername: "master_barber");
        var repository = new FakeBarberProfileRepository();
        repository.Add(profile);
        var handler = new UpdateBarberProfileHandler(
            repository,
            NullLogger<UpdateBarberProfileHandler>.Instance,
            new FakeCurrentUser(ownerId));
        var request = new BarberProfileUpdateRequest(
            DisplayName: "Updated Barber",
            YearsOfExperience: 7,
            Bio: "New bio",
            Languages: [Language.Ru],
            CertificatesAndTraining: [],
            Achievements: [],
            PaymentMethods: [],
            CommunicationFormat: [],
            Goodies: [],
            LatePolicy: "10 minutes",
            AdditionalServices: [],
            PhoneNumber: phoneNumber);

        var result = await handler.Handle(
            new UpdateBarberProfileCommand(profile.Id, request),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("barberProfile.phoneNumber", error.Code);
        Assert.Equal("phoneNumber", error.InvalidField);
        Assert.Equal("+79991234567", profile.PhoneNumber?.Value);
        Assert.Equal(0, repository.UpdateCallCount);
    }

    [Fact]
    public async Task ChangeGrade_LoadsOnlyRoot()
    {
        var (profile, repository, _) = CreateOwner();
        var handler = new ChangeBarberProfileGradeHandler(
            repository,
            NullLogger<ChangeBarberProfileGradeHandler>.Instance);

        var result = await handler.Handle(
            new ChangeBarberProfileGradeCommand(profile.Id, Grade.SeniorBarber),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(["root"], repository.LoadCalls);
        Assert.Equal(Grade.SeniorBarber, profile.Grade);
    }

    [Fact]
    public async Task AddSalon_LoadsOnlySalons()
    {
        var (profile, repository, ownerId) = CreateOwner();
        var salonId = Guid.CreateVersion7();
        var salons = new FakeSalonRepository();
        salons.AddExisting(salonId);
        var handler = new AddBarberProfileSalonHandler(
            repository,
            salons,
            new FakeUnitOfWork(),
            NullLogger<AddBarberProfileSalonHandler>.Instance,
            new FakeCurrentUser(ownerId));

        var result = await handler.Handle(
            new AddBarberProfileSalonCommand(profile.Id, salonId, IsPrimary: false),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(["salons"], repository.LoadCalls);
        Assert.Contains(profile.Salons, link => link.SalonId == salonId);
    }

    [Fact]
    public async Task SetPrimarySalon_LoadsOnlySalons()
    {
        var (profile, repository, ownerId) = CreateOwner();
        var firstSalonId = Guid.CreateVersion7();
        var secondSalonId = Guid.CreateVersion7();
        profile.AddSalon(firstSalonId, isPrimary: true);
        profile.AddSalon(secondSalonId);
        var handler = new SetBarberProfilePrimarySalonHandler(
            repository,
            NullLogger<SetBarberProfilePrimarySalonHandler>.Instance,
            new FakeCurrentUser(ownerId));

        var result = await handler.Handle(
            new SetBarberProfilePrimarySalonCommand(profile.Id, secondSalonId),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(["salons"], repository.LoadCalls);
        Assert.Equal(
            secondSalonId,
            Assert.Single(profile.Salons, link => link.IsPrimary).SalonId);
    }

    [Fact]
    public async Task AddService_LoadsOnlyServices()
    {
        var (profile, repository, ownerId) = CreateOwner();
        var hairServiceId = Guid.CreateVersion7();
        var hairServices = new FakeHairServiceRepository();
        hairServices.AddExisting(hairServiceId);
        var handler = new AddBarberProfileServiceHandler(
            repository,
            hairServices,
            new FakeUnitOfWork(),
            NullLogger<AddBarberProfileServiceHandler>.Instance,
            new FakeCurrentUser(ownerId));

        var result = await handler.Handle(
            new AddBarberProfileServiceCommand(profile.Id, hairServiceId, 1500m, 30),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(["services"], repository.LoadCalls);
        Assert.Contains(profile.Services, service => service.HairServiceId == hairServiceId);
    }

    [Fact]
    public async Task RemoveService_LoadsOnlyServices()
    {
        var (profile, repository, ownerId) = CreateOwner();
        var hairServiceId = Guid.CreateVersion7();
        profile.AddService(hairServiceId, 1500m, 30);
        var handler = new RemoveBarberProfileServiceHandler(
            repository,
            NullLogger<RemoveBarberProfileServiceHandler>.Instance,
            new FakeCurrentUser(ownerId));

        var result = await handler.Handle(
            new RemoveBarberProfileServiceCommand(profile.Id, hairServiceId),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(["services"], repository.LoadCalls);

        // «Удаление» — деактивация: строка остаётся, флаг снят.
        var service = Assert.Single(profile.Services);
        Assert.Equal(hairServiceId, service.HairServiceId);
        Assert.False(service.IsActive);
    }

    [Fact]
    public async Task AddSpecialization_LoadsOnlySpecializations()
    {
        var (profile, repository, ownerId) = CreateOwner();
        var specializationId = Guid.CreateVersion7();
        var specializations = new FakeSpecializationRepository();
        specializations.AddExisting(specializationId);
        var handler = new AddBarberProfileSpecializationHandler(
            repository,
            specializations,
            new FakeUnitOfWork(),
            NullLogger<AddBarberProfileSpecializationHandler>.Instance,
            new FakeCurrentUser(ownerId));

        var result = await handler.Handle(
            new AddBarberProfileSpecializationCommand(profile.Id, specializationId),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(["specializations"], repository.LoadCalls);
        Assert.Contains(
            profile.BarberSpecializations,
            link => link.SpecializationId == specializationId);
    }

    [Fact]
    public async Task AddTimeOff_LoadsTheScheduleAggregate()
    {
        var (profile, repository, ownerId) = CreateOwner();
        var handler = new AddBarberProfileTimeOffHandler(
            repository,
            new FakeBookingRepository(),
            new FakeUnitOfWork(repository),
            NullLogger<AddBarberProfileTimeOffHandler>.Instance,
            new FakeCurrentUser(ownerId),
            new FakeTimeProvider(new DateTimeOffset(2026, 10, 30, 0, 0, 0, TimeSpan.Zero)));
        var startAt = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

        var result = await handler.Handle(
            new AddBarberProfileTimeOffCommand(profile.Id, startAt, startAt.AddDays(2), "Trip"),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(["schedule"], repository.LoadCalls);
        Assert.Single(profile.TimeOffs);
    }

    [Fact]
    public async Task ReorderPhoto_LoadsOnlyPhotos()
    {
        var (profile, repository, ownerId) = CreateOwner();
        profile.AddPhoto("https://example.com/photo.jpg");
        var photo = Assert.Single(profile.PortfolioPhotos);
        var handler = new ReorderBarberProfilePhotoHandler(
            repository,
            NullLogger<ReorderBarberProfilePhotoHandler>.Instance,
            new FakeCurrentUser(ownerId));

        var result = await handler.Handle(
            new ReorderBarberProfilePhotoCommand(profile.Id, photo.Id, 3),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(["photos"], repository.LoadCalls);
        Assert.Equal(3, photo.SortOrder);
    }

    [Fact]
    public async Task UnpublishPhoto_LoadsOnlyPhotos()
    {
        var (profile, repository, ownerId) = CreateOwner();
        profile.AddPhoto("https://example.com/photo.jpg");
        var photo = Assert.Single(profile.PortfolioPhotos);
        var handler = new UnpublishPortfolioPhotoHandler(
            repository,
            NullLogger<UnpublishPortfolioPhotoHandler>.Instance,
            new FakeCurrentUser(ownerId));

        var result = await handler.Handle(
            new UnpublishPortfolioPhotoCommand(profile.Id, photo.Id),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(["photos"], repository.LoadCalls);
        Assert.False(photo.IsPublished);
    }

    [Fact]
    public async Task AddWorkingSchedule_LoadsSalonsAndSchedules()
    {
        var (profile, repository, ownerId) = CreateOwner();
        var salon = CreateSalon();
        profile.AddSalon(salon.Id);
        var salons = new FakeSalonRepository();
        salons.AddSalon(salon);
        var handler = new AddBarberSalonWorkingScheduleHandler(
            repository,
            salons,
            NullLogger<AddBarberSalonWorkingScheduleHandler>.Instance,
            new FakeCurrentUser(ownerId));

        var result = await handler.Handle(
            new AddBarberSalonWorkingScheduleCommand(
                profile.Id,
                salon.Id,
                DayOfWeek.Monday,
                new TimeOnly(9, 0),
                new TimeOnly(18, 0)),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(["salons+schedules"], repository.LoadCalls);
        Assert.Equal(1, salons.GetByIdCalls);
        var link = Assert.Single(profile.Salons);
        Assert.Single(link.WorkingSchedules);
    }

    [Fact]
    public async Task AddWorkingSchedule_OutsideSalonHours_ReturnsConflictAndDoesNotSave()
    {
        var (profile, repository, ownerId) = CreateOwner();
        var salon = CreateSalon();
        Assert.True(
            salon.ReplaceWorkingHours(Week(new TimeOnly(10, 0), new TimeOnly(20, 0)))
                .IsSuccess);
        profile.AddSalon(salon.Id);
        var salons = new FakeSalonRepository();
        salons.AddSalon(salon);
        var handler = new AddBarberSalonWorkingScheduleHandler(
            repository,
            salons,
            NullLogger<AddBarberSalonWorkingScheduleHandler>.Instance,
            new FakeCurrentUser(ownerId));

        var result = await handler.Handle(
            new AddBarberSalonWorkingScheduleCommand(
                profile.Id,
                salon.Id,
                DayOfWeek.Monday,
                new TimeOnly(10, 0),
                new TimeOnly(21, 0)),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(
            ApiErrorCodes.Schedule.OutsideSalonHours,
            Assert.Single(result.Error.Errors).Code);
        Assert.Equal(0, repository.UpdateCallCount);
        Assert.Empty(Assert.Single(profile.Salons).WorkingSchedules);
    }

    private static Salon CreateSalon()
        => Salon.Create(
            "Barbershop",
            "Lenina, 1",
            "Yekaterinburg",
            "Russia",
            "Asia/Yekaterinburg",
            56.83,
            60.60).Value;

    private static WorkingDaySchedule[] Week(TimeOnly start, TimeOnly end)
        =>
        [
            new WorkingDaySchedule(DayOfWeek.Monday, IsDayOff: false, start, end),
            new WorkingDaySchedule(DayOfWeek.Tuesday, IsDayOff: false, start, end),
            new WorkingDaySchedule(DayOfWeek.Wednesday, IsDayOff: false, start, end),
            new WorkingDaySchedule(DayOfWeek.Thursday, IsDayOff: false, start, end),
            new WorkingDaySchedule(DayOfWeek.Friday, IsDayOff: false, start, end),
            new WorkingDaySchedule(DayOfWeek.Saturday, IsDayOff: false, start, end),
            new WorkingDaySchedule(DayOfWeek.Sunday, IsDayOff: false, start, end)
        ];

    [Fact]
    public async Task FindSalon_LoadsOwnerAndOneSalon()
    {
        var (profile, repository, ownerId) = CreateOwner();
        var salonId = Guid.CreateVersion7();
        profile.AddSalon(salonId, isPrimary: true);
        var salon = Assert.Single(profile.Salons);
        salon.AddWorkingSchedule(
            DayOfWeek.Monday,
            new TimeOnly(9, 0),
            new TimeOnly(18, 0));
        salon.AddDayOff(DayOfWeek.Sunday);
        var mondaySchedule = Assert.Single(
            salon.WorkingSchedules,
            schedule => schedule.DayOfWeek == DayOfWeek.Monday);
        var handler = new FindBarberProfileSalonHandler(
            repository,
            NullLogger<FindBarberProfileSalonHandler>.Instance,
            new FakeCurrentUser(ownerId));

        var result = await handler.Handle(
            new FindBarberProfileSalonQuery(profile.Id, salonId),
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        // Доменная сущность с навигацией на профиль наружу не выходит: обработчик отвечает DTO.
        var response = Assert.IsType<BarberSalonResponse>(result.Value);
        Assert.Equal(salon.Id, response.Id);
        Assert.Equal(profile.Id, response.BarberProfileId);
        Assert.Equal(salonId, response.SalonId);
        Assert.True(response.IsPrimary);
        Assert.Equal(2, response.WorkingSchedules.Count);

        var monday = Assert.Single(
            response.WorkingSchedules,
            schedule => schedule.DayOfWeek == DayOfWeek.Monday);
        Assert.Equal(mondaySchedule.Id, monday.Id);
        Assert.Equal(new TimeOnly(9, 0), monday.StartTime);
        Assert.Equal(new TimeOnly(18, 0), monday.EndTime);
        Assert.False(monday.IsDayOff);

        var sunday = Assert.Single(
            response.WorkingSchedules,
            schedule => schedule.DayOfWeek == DayOfWeek.Sunday);
        Assert.True(sunday.IsDayOff);
        Assert.Equal(["owner", "salon"], repository.LoadCalls);
    }

    [Fact]
    public async Task AddSalon_ForStranger_StopsBeforeReferenceCheck()
    {
        var (profile, repository, _) = CreateOwner();
        var salonId = Guid.CreateVersion7();
        var salons = new FakeSalonRepository();
        salons.AddExisting(salonId);
        var handler = new AddBarberProfileSalonHandler(
            repository,
            salons,
            new FakeUnitOfWork(),
            NullLogger<AddBarberProfileSalonHandler>.Instance,
            new FakeCurrentUser(Guid.CreateVersion7()));

        var result = await handler.Handle(
            new AddBarberProfileSalonCommand(profile.Id, salonId, IsPrimary: false),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(["salons"], repository.LoadCalls);
        Assert.Empty(profile.Salons);
    }
}
