using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Application.Users.AddUserFavorite;
using BarberSearch.Application.Users.RemoveUserFavorite;
using BarberSearch.Application.Users.UpdateUserProfile;
using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.Users;
using Microsoft.Extensions.Logging.Abstractions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

public class UserOwnershipTests
{
    private static User CreateUser(
        string? telegramUsername = null,
        string? maxUsername = null)
        => User.Create(
            $"user-{Guid.NewGuid():N}@example.com",
            "hash",
            "First",
            "Last",
            telegramUsername: telegramUsername,
            maxUsername: maxUsername).Value;

    private static BarberProfile CreateProfile()
        => BarberProfile.Create(
            Guid.CreateVersion7(),
            "Master Barber",
            5,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null).Value;

    [Fact]
    public async Task UpdateProfile_BySelf_Succeeds()
    {
        var user = CreateUser("ivan_barber");
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(user.Id),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(user.Id, "Updated", "Name", "+79990000000", null),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("Updated", user.FirstName);
        Assert.Equal("+79990000000", user.PhoneNumber?.Value);
    }

    [Fact]
    public async Task UpdateProfile_ByStranger_ReturnsForbidden()
    {
        var user = CreateUser();
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(Guid.CreateVersion7()),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(user.Id, "Hacked", "Name", null, null),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.FORBIDDEN, result.Error.Errors[0].Type);
        Assert.Equal("First", user.FirstName);
    }

    [Fact]
    public async Task UpdateProfile_ByAdmin_Succeeds()
    {
        var user = CreateUser("ivan_barber");
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(Guid.CreateVersion7(), isAdmin: true),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(user.Id, "Admin", "Edit", null, null),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task UpdateProfile_WithTelegramUsername_StoresCanonicalValue()
    {
        var user = CreateUser();
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(user.Id),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(
                user.Id,
                "Updated",
                "Name",
                null,
                null,
                TelegramUsername: "  @Ivan_Barber  "),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("ivan_barber", user.TelegramUsername?.Value);
        Assert.False(user.IsTelegramUsernameVerified);
    }

    [Fact]
    public async Task UpdateProfile_WithoutTelegramUsername_KeepsStoredValue()
    {
        var user = CreateUser("ivan_barber");
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(user.Id),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(
                user.Id,
                "Updated",
                "Name",
                null,
                null,
                TelegramUsername: null),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        // null в команде — «не менять»: старый клиент не очищает имя.
        Assert.Equal("ivan_barber", user.TelegramUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_WithEmptyTelegramUsername_ClearsStoredValue()
    {
        var user = CreateUser("ivan_barber", "max_barber");
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(user.Id),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(
                user.Id,
                "Updated",
                "Name",
                null,
                null,
                TelegramUsername: "   "),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Null(user.TelegramUsername);
        Assert.Equal("max_barber", user.MaxUsername?.Value);
        Assert.False(user.IsTelegramUsernameVerified);
    }

    [Fact]
    public async Task UpdateProfile_WithInvalidTelegramUsername_ReturnsValidation()
    {
        var user = CreateUser("ivan_barber");
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(user.Id),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(
                user.Id,
                "Updated",
                "Name",
                null,
                null,
                TelegramUsername: "not a telegram username"),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("user.updateProfile.telegramUsername", error.Code);
        Assert.Equal("telegramUsername", error.InvalidField);
        Assert.Equal("ivan_barber", user.TelegramUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_WithMaxUsername_StoresCanonicalValue()
    {
        var user = CreateUser();
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(user.Id),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(
                user.Id,
                "Updated",
                "Name",
                null,
                null,
                MaxUsername: "  @Ivan_Barber  "),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("ivan_barber", user.MaxUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_WithoutMaxUsername_KeepsStoredValue()
    {
        var user = CreateUser(maxUsername: "ivan_barber");
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(user.Id),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(
                user.Id,
                "Updated",
                "Name",
                null,
                null,
                MaxUsername: null),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        // null в команде — «не менять»: старый клиент не очищает имя MAX.
        Assert.Equal("ivan_barber", user.MaxUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_WithEmptyMaxUsername_ClearsStoredValue()
    {
        var user = CreateUser("telegram_barber", "ivan_barber");
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(user.Id),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(
                user.Id,
                "Updated",
                "Name",
                null,
                null,
                MaxUsername: "   "),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Null(user.MaxUsername);
        Assert.Equal("telegram_barber", user.TelegramUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_WithInvalidMaxUsername_ReturnsValidation()
    {
        var user = CreateUser(maxUsername: "ivan_barber");
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(user.Id),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(
                user.Id,
                "Updated",
                "Name",
                null,
                null,
                MaxUsername: "not a max username"),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("user.updateProfile.maxUsername", error.Code);
        Assert.Equal("maxUsername", error.InvalidField);
        Assert.Equal("ivan_barber", user.MaxUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_WithoutAnyUsername_ReturnsValidationAndDoesNotSave()
    {
        var user = CreateUser();
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(user.Id),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(user.Id, "Updated", "Name", null, null),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("user.updateProfile.usernameRequired", error.Code);
        Assert.Null(error.InvalidField);
        Assert.Equal("First", user.FirstName);
        Assert.Equal(0, repository.UpdateCallCount);
    }

    [Fact]
    public async Task UpdateProfile_ClearingOnlyUsername_ReturnsValidationAndDoesNotSave()
    {
        var user = CreateUser(telegramUsername: "ivan_barber");
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(user.Id),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(
                user.Id,
                "Updated",
                "Name",
                null,
                null,
                TelegramUsername: "   "),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("user.updateProfile.usernameRequired", error.Code);
        Assert.Equal("ivan_barber", user.TelegramUsername?.Value);
        Assert.Equal(0, repository.UpdateCallCount);
    }

    [Fact]
    public async Task AddFavorite_BySelf_AddsFavorite()
    {
        var user = CreateUser();
        var repository = new FakeUserRepository();
        repository.Add(user);
        var profile = CreateProfile();
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var handler = new AddUserFavoriteHandler(
            repository,
            profiles,
            new FakeUnitOfWork(),
            new FakeCurrentUser(user.Id),
            new FakeSyncTombstones(),
            NullLogger<AddUserFavoriteHandler>.Instance);

        var result = await handler.Handle(
            new AddUserFavoriteCommand(user.Id, profile.Id),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        var favorite = Assert.Single(user.FavoriteBarbers);
        Assert.Equal(profile.Id, favorite.BarberProfileId);
    }

    [Fact]
    public async Task AddFavorite_UnknownBarberProfile_ReturnsNotFound()
    {
        var user = CreateUser();
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new AddUserFavoriteHandler(
            repository,
            new FakeBarberProfileRepository(),
            new FakeUnitOfWork(),
            new FakeCurrentUser(user.Id),
            new FakeSyncTombstones(),
            NullLogger<AddUserFavoriteHandler>.Instance);

        var result = await handler.Handle(
            new AddUserFavoriteCommand(user.Id, Guid.CreateVersion7()),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NOT_FOUND, result.Error.Errors[0].Type);
        Assert.Equal("user.addFavorite.barberProfileNotFound", result.Error.Errors[0].Code);
        Assert.Empty(user.FavoriteBarbers);
    }

    [Fact]
    public async Task AddFavorite_ByStranger_ReturnsForbidden()
    {
        var user = CreateUser();
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new AddUserFavoriteHandler(
            repository,
            new FakeBarberProfileRepository(),
            new FakeUnitOfWork(),
            new FakeCurrentUser(Guid.CreateVersion7()),
            new FakeSyncTombstones(),
            NullLogger<AddUserFavoriteHandler>.Instance);

        var result = await handler.Handle(
            new AddUserFavoriteCommand(user.Id, Guid.CreateVersion7()),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.FORBIDDEN, result.Error.Errors[0].Type);
        Assert.Empty(user.FavoriteBarbers);
    }

    [Fact]
    public async Task RemoveFavorite_ByStranger_ReturnsForbidden()
    {
        var user = CreateUser();
        var barberProfileId = Guid.CreateVersion7();
        user.AddFavorite(barberProfileId);
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new RemoveUserFavoriteHandler(
            repository,
            new FakeUnitOfWork(),
            new FakeCurrentUser(Guid.CreateVersion7()),
            new FakeSyncTombstones(),
            new FakeTimeProvider(DateTimeOffset.UtcNow),
            NullLogger<RemoveUserFavoriteHandler>.Instance);

        var result = await handler.Handle(
            new RemoveUserFavoriteCommand(user.Id, barberProfileId),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.FORBIDDEN, result.Error.Errors[0].Type);
        Assert.Single(user.FavoriteBarbers);
    }
}
