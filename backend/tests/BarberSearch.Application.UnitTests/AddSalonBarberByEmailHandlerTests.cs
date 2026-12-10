using BarberSearch.Application.Salons.AddSalonBarberByEmail;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain;
using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using BarberSearch.Domain.Users;
using Microsoft.Extensions.Logging.Abstractions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Прикрепление барбера к салону по email: владелец находит одобренного барбера,
/// у которого ещё нет профиля, и прикрепляет его. Профиль создаётся минимальным и
/// сразу привязывается к пользователю; все отказы не оставляют мусора в транзакции.
/// </summary>
public class AddSalonBarberByEmailHandlerTests
{
    private const string BARBER_EMAIL = "barber@example.com";

    [Fact]
    public async Task Existing_profile_is_attached_and_first_salon_becomes_primary()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        var (salons, profiles, users, unitOfWork) = CreateRepositories(ownerId, salon);

        var user = CreateUser(BARBER_EMAIL, UserRole.Barber);
        users.Add(user);

        var profile = CreateProfile(user.Id, "Existing Barber");
        profiles.Add(profile);

        var result = await CreateHandler(ownerId, salons, profiles, users, unitOfWork)
            .Handle(Command(salon.Id, BARBER_EMAIL), CancellationToken.None);

        Assert.True(result.IsSuccess);

        var link = Assert.Single(profile.Salons);
        Assert.Equal(salon.Id, link.SalonId);
        Assert.True(link.IsPrimary);

        Assert.Equal(1, profiles.UpdateCallCount);
        Assert.Equal(0, profiles.AddCallCount);
        Assert.Equal(1, unitOfWork.CommitCount);
        Assert.Equal(0, unitOfWork.RollbackCount);

        // Профиль, найденный по user_id, получает недостающую привязку пользователя.
        Assert.Equal(profile.Id, user.BarberProfileId);
        Assert.Equal(1, users.UpdateCallCount);
    }

    [Fact]
    public async Task Missing_profile_is_created_with_minimal_data_and_attached()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        var (salons, profiles, users, unitOfWork) = CreateRepositories(ownerId, salon);

        var user = CreateUser(BARBER_EMAIL, UserRole.Barber);
        users.Add(user);

        var result = await CreateHandler(ownerId, salons, profiles, users, unitOfWork)
            .Handle(Command(salon.Id, BARBER_EMAIL), CancellationToken.None);

        Assert.True(result.IsSuccess);

        var profile = Assert.Single(profiles.Profiles);
        Assert.Equal(user.Id, profile.UserId);
        Assert.Equal("Ivan Petrov", profile.DisplayName.Value);
        Assert.Equal(Constants.MIN_YEARS_OF_EXPERIENCE, profile.YearsOfExperience.Value);
        Assert.Equal(Grade.None, profile.Grade);
        Assert.Equal(0, profile.BufferMinutes);
        Assert.True(profile.IsActive);
        Assert.False(profile.IsVerified);

        var link = Assert.Single(profile.Salons);
        Assert.Equal(salon.Id, link.SalonId);
        Assert.True(link.IsPrimary);

        Assert.Equal(1, profiles.AddCallCount);
        Assert.Equal(0, profiles.UpdateCallCount);
        Assert.Equal(profile.Id, user.BarberProfileId);
        Assert.Equal(1, users.UpdateCallCount);
        Assert.Equal(1, unitOfWork.CommitCount);
    }

    [Fact]
    public async Task Non_barber_is_rejected_without_creating_a_profile()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        var (salons, profiles, users, unitOfWork) = CreateRepositories(ownerId, salon);

        users.Add(CreateUser(BARBER_EMAIL, UserRole.Customer));

        var result = await CreateHandler(ownerId, salons, profiles, users, unitOfWork)
            .Handle(Command(salon.Id, BARBER_EMAIL), CancellationToken.None);

        AssertFailure(result, ErrorType.CONFLICT, ApiErrorCodes.Salon.BarberNotBarber);
        Assert.Empty(profiles.Profiles);
        Assert.Equal(0, profiles.AddCallCount);
        Assert.Equal(1, unitOfWork.RollbackCount);
    }

    [Fact]
    public async Task Unknown_email_is_reported_as_not_found()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        var (salons, profiles, users, unitOfWork) = CreateRepositories(ownerId, salon);

        var result = await CreateHandler(ownerId, salons, profiles, users, unitOfWork)
            .Handle(Command(salon.Id, "nobody@example.com"), CancellationToken.None);

        AssertFailure(result, ErrorType.NOT_FOUND, ApiErrorCodes.Salon.BarberEmailNotFound);
        Assert.Empty(profiles.Profiles);
        Assert.Equal(0, profiles.AddCallCount);
    }

    [Fact]
    public async Task Inactive_account_is_rejected()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        var (salons, profiles, users, unitOfWork) = CreateRepositories(ownerId, salon);

        users.Add(CreateUser(BARBER_EMAIL, UserRole.Barber, isActive: false));

        var result = await CreateHandler(ownerId, salons, profiles, users, unitOfWork)
            .Handle(Command(salon.Id, BARBER_EMAIL), CancellationToken.None);

        AssertFailure(result, ErrorType.CONFLICT, ApiErrorCodes.Salon.BarberAccountInactive);
        Assert.Empty(profiles.Profiles);
        Assert.Equal(0, profiles.AddCallCount);
    }

    [Fact]
    public async Task Inactive_existing_profile_is_rejected()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        var (salons, profiles, users, unitOfWork) = CreateRepositories(ownerId, salon);

        var user = CreateUser(BARBER_EMAIL, UserRole.Barber);
        users.Add(user);

        var profile = CreateProfile(user.Id, "Inactive Barber");
        Assert.True(profile.Deactivate().IsSuccess);
        profiles.Add(profile);

        var result = await CreateHandler(ownerId, salons, profiles, users, unitOfWork)
            .Handle(Command(salon.Id, BARBER_EMAIL), CancellationToken.None);

        AssertFailure(result, ErrorType.CONFLICT, ApiErrorCodes.Salon.BarberInactive);
        Assert.Empty(profile.Salons);
        Assert.Equal(0, profiles.UpdateCallCount);
    }

    [Fact]
    public async Task Duplicate_link_is_rejected_by_the_domain()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        var (salons, profiles, users, unitOfWork) = CreateRepositories(ownerId, salon);

        var user = CreateUser(BARBER_EMAIL, UserRole.Barber);
        users.Add(user);

        var profile = CreateProfile(user.Id, "Attached Barber");
        Assert.True(profile.AddSalon(salon.Id, isPrimary: true).IsSuccess);
        profiles.Add(profile);

        var result = await CreateHandler(ownerId, salons, profiles, users, unitOfWork)
            .Handle(Command(salon.Id, BARBER_EMAIL), CancellationToken.None);

        AssertFailure(result, ErrorType.CONFLICT, "barberProfile.addSalon.duplicate");
        Assert.Single(profile.Salons);
        Assert.Equal(0, profiles.UpdateCallCount);
    }

    [Fact]
    public async Task Foreign_salon_is_forbidden_before_email_validation()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        var (salons, profiles, users, unitOfWork) = CreateRepositories(ownerId, salon);

        var result = await CreateHandler(Guid.CreateVersion7(), salons, profiles, users, unitOfWork)
            .Handle(Command(salon.Id, "not-an-email"), CancellationToken.None);

        AssertFailure(result, ErrorType.FORBIDDEN, ApiErrorCodes.Auth.Forbidden);
        Assert.Equal(0, users.GetByEmailCallCount);
        Assert.Equal(0, profiles.AddCallCount);
    }

    [Fact]
    public async Task Missing_salon_is_not_found()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        var (salons, profiles, users, unitOfWork) = CreateRepositories(ownerId, salon);

        var result = await CreateHandler(ownerId, salons, profiles, users, unitOfWork)
            .Handle(Command(Guid.CreateVersion7(), BARBER_EMAIL), CancellationToken.None);

        AssertFailure(result, ErrorType.NOT_FOUND, ApiErrorCodes.Salon.NotFound);
        Assert.Equal(0, users.GetByEmailCallCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-an-email")]
    [InlineData("a@b")]
    [InlineData("user@example..com")]
    public async Task Invalid_email_is_rejected_before_the_user_lookup(string email)
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        var (salons, profiles, users, unitOfWork) = CreateRepositories(ownerId, salon);

        var result = await CreateHandler(ownerId, salons, profiles, users, unitOfWork)
            .Handle(Command(salon.Id, email), CancellationToken.None);

        AssertFailure(result, ErrorType.VALIDATION, ApiErrorCodes.Salon.BarberEmailInvalid);
        Assert.Equal(0, users.GetByEmailCallCount);
    }

    [Fact]
    public async Task Too_long_email_is_rejected()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        var (salons, profiles, users, unitOfWork) = CreateRepositories(ownerId, salon);

        var email = new string('a', 250) + "@example.com";

        var result = await CreateHandler(ownerId, salons, profiles, users, unitOfWork)
            .Handle(Command(salon.Id, email), CancellationToken.None);

        AssertFailure(result, ErrorType.VALIDATION, ApiErrorCodes.Salon.BarberEmailInvalid);
        Assert.Equal(0, users.GetByEmailCallCount);
    }

    [Fact]
    public async Task Email_with_whitespace_is_normalized()
    {
        var ownerId = Guid.CreateVersion7();
        var salon = CreateSalon(ownerId);
        var (salons, profiles, users, unitOfWork) = CreateRepositories(ownerId, salon);

        var user = CreateUser(BARBER_EMAIL, UserRole.Barber);
        users.Add(user);

        var result = await CreateHandler(ownerId, salons, profiles, users, unitOfWork)
            .Handle(Command(salon.Id, "  Barber@Example.COM  "), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(BARBER_EMAIL, users.LastGetByEmail);
        Assert.Equal(Assert.Single(profiles.Profiles).Id, user.BarberProfileId);
    }

    private static AddSalonBarberByEmailCommand Command(Guid salonId, string email)
        => new(salonId, email);

    private static AddSalonBarberByEmailHandler CreateHandler(
        Guid ownerId,
        FakeSalonRepository salons,
        FakeBarberProfileRepository profiles,
        FakeUserRepository users,
        FakeUnitOfWork unitOfWork)
        => new(
            salons,
            profiles,
            users,
            unitOfWork,
            new FakeCurrentUser(ownerId),
            NullLogger<AddSalonBarberByEmailHandler>.Instance);

    private static (
        FakeSalonRepository Salons,
        FakeBarberProfileRepository Profiles,
        FakeUserRepository Users,
        FakeUnitOfWork UnitOfWork) CreateRepositories(Guid ownerId, Salon salon)
    {
        var salons = new FakeSalonRepository();
        salons.AddSalon(salon);

        var profiles = new FakeBarberProfileRepository();
        var users = new FakeUserRepository();
        var unitOfWork = new FakeUnitOfWork(salons, profiles, users);

        return (salons, profiles, users, unitOfWork);
    }

    private static Salon CreateSalon(Guid ownerId)
        => Salon.SubmitByOwner(
            ownerId,
            "Owner Salon",
            "Tverskaya 1",
            "Moscow",
            "RU",
            "Europe/Moscow",
            55.7558,
            37.6173).Value;

    private static BarberProfile CreateProfile(Guid userId, string displayName)
        => BarberProfile.Create(
            userId: userId,
            displayName: displayName,
            yearsOfExperience: 5,
            bio: null,
            languages: [Language.Ru],
            certificatesAndTraining: null,
            achievements: null,
            paymentMethods: null,
            communicationFormat: null,
            goodies: null,
            latePolicy: null).Value;

    private static User CreateUser(
        string email,
        UserRole role,
        bool isActive = true)
    {
        var user = User.Create(email, "hash", "Ivan", "Petrov", role).Value;

        if (!isActive)
        {
            Assert.True(user.Deactivate().IsSuccess);
        }

        return user;
    }

    private static void AssertFailure(
        CSharpFunctionalExtensions.UnitResult<Shared.Failure> result,
        ErrorType expectedType,
        string expectedCode)
    {
        Assert.True(result.IsFailure);

        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(expectedType, error.Type);
        Assert.Equal(expectedCode, error.Code);
    }
}
