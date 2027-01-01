using BarberSearch.Application.Reviews;
using BarberSearch.Application.Reviews.DeleteReview;
using BarberSearch.Application.Reviews.UpdateReview;
using BarberSearch.Application.Sync;
using BarberSearch.Application.Sync.GetSyncBookings;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Application.Users.AddUserFavorite;
using BarberSearch.Application.Users.GetMyProfile;
using BarberSearch.Application.Users.RemoveUserFavorite;
using BarberSearch.Application.Users.UpdateUserProfile;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Reviews;
using BarberSearch.Domain.Users;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging.Abstractions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Delta-синхронизация в Application: tombstone в обработчиках избранного и удаления отзыва,
/// условные записи правки отзыва/профиля, лимит и курсор delta-запроса,
/// версия профиля в <c>GetMyProfile</c>.
/// </summary>
public class SyncHandlerTests
{
    private static readonly Guid SalonId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 15, 0, TimeSpan.Zero);

    [Fact]
    public async Task AddFavorite_WithExistingTombstone_ClearsDeletion()
    {
        var user = CreateUser();
        var profile = CreateProfile();
        var repository = new FakeUserRepository();
        repository.Add(user);
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var tombstones = new FakeSyncTombstones();
        await tombstones.StageDeletionAsync(
            user.Id,
            SyncResources.Tombstoned.Favorites,
            profile.Id,
            Now);

        var handler = new AddUserFavoriteHandler(
            repository,
            profiles,
            new FakeUnitOfWork(repository, tombstones),
            new FakeCurrentUser(user.Id),
            tombstones,
            NullLogger<AddUserFavoriteHandler>.Instance);

        var result = await handler.Handle(
            new AddUserFavoriteCommand(user.Id, profile.Id),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Contains(user.FavoriteBarbers, favorite => favorite.BarberProfileId == profile.Id);
        Assert.Empty(tombstones.Rows);
    }

    [Fact]
    public async Task RemoveFavorite_Success_StagesTombstoneWithTimeProvider()
    {
        var user = CreateUser();
        var profileId = Guid.CreateVersion7();
        user.AddFavorite(profileId);
        var repository = new FakeUserRepository();
        repository.Add(user);
        var tombstones = new FakeSyncTombstones();
        var handler = new RemoveUserFavoriteHandler(
            repository,
            new FakeUnitOfWork(repository, tombstones),
            new FakeCurrentUser(user.Id),
            tombstones,
            new FakeTimeProvider(Now),
            NullLogger<RemoveUserFavoriteHandler>.Instance);

        var result = await handler.Handle(
            new RemoveUserFavoriteCommand(user.Id, profileId),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Empty(user.FavoriteBarbers);
        var row = Assert.Single(tombstones.Rows);
        Assert.Equal(user.Id, row.UserId);
        Assert.Equal(SyncResources.Tombstoned.Favorites, row.Resource);
        Assert.Equal(profileId, row.EntityId);
        Assert.Equal(Now, row.DeletedAt);
    }

    [Fact]
    public async Task RemoveFavorite_SaveFailure_RollsBackTombstone()
    {
        var user = CreateUser();
        var profileId = Guid.CreateVersion7();
        user.AddFavorite(profileId);
        var repository = new FakeUserRepository();
        repository.Add(user);
        repository.UpdateBehavior = _ => UnitResult.Failure<Failure>(new Failure(
            Error.Failure("internal.database", "save failed")));
        var tombstones = new FakeSyncTombstones();
        var handler = new RemoveUserFavoriteHandler(
            repository,
            new FakeUnitOfWork(repository, tombstones),
            new FakeCurrentUser(user.Id),
            tombstones,
            new FakeTimeProvider(Now),
            NullLogger<RemoveUserFavoriteHandler>.Instance);

        var result = await handler.Handle(
            new RemoveUserFavoriteCommand(user.Id, profileId),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Empty(tombstones.Rows);
    }

    [Fact]
    public async Task DeleteReview_Success_StagesTombstone()
    {
        var authorId = Guid.CreateVersion7();
        var profile = CreateProfile();
        var review = CreateReview(CreateBooking(authorId, profile.Id), 5);
        var reviews = new FakeReviewRepository();
        reviews.Add(review);
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var tombstones = new FakeSyncTombstones();

        var handler = CreateDeleteHandler(
            reviews,
            profiles,
            authorId,
            tombstones);

        var result = await handler.Handle(
            new DeleteReviewCommand(review.Id),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Empty(reviews.Reviews);
        var row = Assert.Single(tombstones.Rows);
        Assert.Equal(SyncResources.Tombstoned.Reviews, row.Resource);
        Assert.Equal(review.Id, row.EntityId);
        Assert.Equal(Now, row.DeletedAt);
    }

    [Fact]
    public async Task DeleteReview_MismatchedVersion_ReturnsConflictWithoutDelete()
    {
        var authorId = Guid.CreateVersion7();
        var profile = CreateProfile();
        var review = CreateReview(CreateBooking(authorId, profile.Id), 5);
        var reviews = new FakeReviewRepository();
        reviews.Add(review);
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var tombstones = new FakeSyncTombstones();
        var handler = CreateDeleteHandler(reviews, profiles, authorId, tombstones);

        var result = await handler.Handle(
            new DeleteReviewCommand(review.Id, review.UpdatedAt.AddMinutes(-1)),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(
            ApiErrorCodes.Review.DeleteConcurrencyConflict,
            result.Error.Errors[0].Code);
        Assert.Contains(review, reviews.Reviews);
        Assert.Empty(tombstones.Rows);
    }

    [Fact]
    public async Task UpdateReview_MismatchedVersion_WhenStateAlreadySame_ReturnsSuccessWithoutWrite()
    {
        var authorId = Guid.CreateVersion7();
        var profile = CreateProfile();
        var review = CreateReview(CreateBooking(authorId, profile.Id), 5);
        var before = review.UpdatedAt;
        var reviews = new FakeReviewRepository();
        reviews.Add(review);
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var handler = CreateUpdateHandler(reviews, profiles, authorId);

        var result = await handler.Handle(
            new UpdateReviewCommand(review.Id, 5, " Original ", before.AddMinutes(-1)),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(before, result.Value.UpdatedAt);
        Assert.Equal(before, review.UpdatedAt);
    }

    [Fact]
    public async Task UpdateReview_MismatchedVersion_WhenStateDiffers_ReturnsConflictWithoutWrite()
    {
        var authorId = Guid.CreateVersion7();
        var profile = CreateProfile();
        var review = CreateReview(CreateBooking(authorId, profile.Id), 5);
        var reviews = new FakeReviewRepository();
        reviews.Add(review);
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var handler = CreateUpdateHandler(reviews, profiles, authorId);

        var result = await handler.Handle(
            new UpdateReviewCommand(review.Id, 4, "Changed", review.UpdatedAt.AddMinutes(-1)),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Review.UpdateConcurrencyConflict, result.Error.Errors[0].Code);
        Assert.Equal(5, review.Rating);
        Assert.Equal("Original", review.Text);
    }

    [Fact]
    public async Task UpdateReview_MatchingVersion_AppliesEdit()
    {
        var authorId = Guid.CreateVersion7();
        var profile = CreateProfile();
        var review = CreateReview(CreateBooking(authorId, profile.Id), 5);
        var reviews = new FakeReviewRepository();
        reviews.Add(review);
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var handler = CreateUpdateHandler(reviews, profiles, authorId);

        var result = await handler.Handle(
            new UpdateReviewCommand(review.Id, 4, "Changed", review.UpdatedAt),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(4, review.Rating);
        Assert.Equal("Changed", review.Text);
    }

    [Fact]
    public async Task UpdateReview_WithoutVersion_KeepsLegacyBehavior()
    {
        var authorId = Guid.CreateVersion7();
        var profile = CreateProfile();
        var review = CreateReview(CreateBooking(authorId, profile.Id), 5);
        var reviews = new FakeReviewRepository();
        reviews.Add(review);
        var profiles = new FakeBarberProfileRepository();
        profiles.Add(profile);
        var handler = CreateUpdateHandler(reviews, profiles, authorId);

        var result = await handler.Handle(
            new UpdateReviewCommand(review.Id, 4, "Changed"),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(4, review.Rating);
    }

    [Fact]
    public async Task UpdateProfile_MismatchedVersion_WhenStateSameAfterNormalization_ReturnsSuccessWithoutWrite()
    {
        var user = CreateUser("ivan_barber");
        user.UpdateProfile("First", "Last", "+79991234567", null);
        var updatedAt = user.UpdatedAt;
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(user.Id),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(
                user.Id,
                "First",
                "Last",
                "8 999 123-45-67",
                null,
                updatedAt.AddMinutes(-1)),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, repository.UpdateCallCount);
        Assert.Equal(updatedAt, user.UpdatedAt);
    }

    [Fact]
    public async Task UpdateProfile_MismatchedVersion_WhenTelegramUsernameSameAfterNormalization_ReturnsSuccessWithoutWrite()
    {
        var user = CreateUser("ivan_barber");
        user.UpdateProfile("First", "Last", "+79991234567", null, telegramUsername: "ivan_barber");
        var updatedAt = user.UpdatedAt;
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(user.Id),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(
                user.Id,
                "First",
                "Last",
                "8 999 123-45-67",
                null,
                updatedAt.AddMinutes(-1),
                "  @Ivan_Barber  "),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, repository.UpdateCallCount);
        Assert.Equal(updatedAt, user.UpdatedAt);
        Assert.Equal("ivan_barber", user.TelegramUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_MismatchedVersion_WhenTelegramUsernameDiffers_ReturnsConflictWithoutWrite()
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
                "First",
                "Last",
                null,
                null,
                user.UpdatedAt.AddMinutes(-1),
                "other_barber"),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.User.UpdateConcurrencyConflict, result.Error.Errors[0].Code);
        Assert.Equal(0, repository.UpdateCallCount);
        Assert.Equal("ivan_barber", user.TelegramUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_MismatchedVersion_WhenTelegramUsernameInvalid_ReturnsConflictWithoutWrite()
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
                "First",
                "Last",
                null,
                null,
                user.UpdatedAt.AddMinutes(-1),
                "not a valid username"),
            CancellationToken.None);

        // Невалидный ввод не считается «тем же состоянием»: сокращение не срабатывает.
        // Домен вернёт свою 400-ошибку, когда версия совпадёт и обработчик дойдёт до мутации.
        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.User.UpdateConcurrencyConflict, result.Error.Errors[0].Code);
        Assert.Equal(0, repository.UpdateCallCount);
        Assert.Equal("ivan_barber", user.TelegramUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_MismatchedVersion_WhenMaxUsernameSameAfterNormalization_ReturnsSuccessWithoutWrite()
    {
        var user = CreateUser(maxUsername: "ivan_barber");
        user.UpdateProfile("First", "Last", "+79991234567", null, maxUsername: "ivan_barber");
        var updatedAt = user.UpdatedAt;
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new UpdateUserProfileHandler(
            repository,
            new FakeCurrentUser(user.Id),
            NullLogger<UpdateUserProfileHandler>.Instance);

        var result = await handler.Handle(
            new UpdateUserProfileCommand(
                user.Id,
                "First",
                "Last",
                "8 999 123-45-67",
                null,
                updatedAt.AddMinutes(-1),
                null,
                "  @Ivan_Barber  "),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, repository.UpdateCallCount);
        Assert.Equal(updatedAt, user.UpdatedAt);
        Assert.Equal("ivan_barber", user.MaxUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_MismatchedVersion_WhenMaxUsernameDiffers_ReturnsConflictWithoutWrite()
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
                "First",
                "Last",
                null,
                null,
                user.UpdatedAt.AddMinutes(-1),
                null,
                "other_barber"),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.User.UpdateConcurrencyConflict, result.Error.Errors[0].Code);
        Assert.Equal(0, repository.UpdateCallCount);
        Assert.Equal("ivan_barber", user.MaxUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_MismatchedVersion_WhenMaxUsernameInvalid_ReturnsConflictWithoutWrite()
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
                "First",
                "Last",
                null,
                null,
                user.UpdatedAt.AddMinutes(-1),
                null,
                "not a valid username"),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.User.UpdateConcurrencyConflict, result.Error.Errors[0].Code);
        Assert.Equal(0, repository.UpdateCallCount);
        Assert.Equal("ivan_barber", user.MaxUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_MismatchedVersion_WhenStateDiffers_ReturnsConflictWithoutWrite()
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
                "Other",
                "Name",
                null,
                null,
                user.UpdatedAt.AddMinutes(-1)),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.User.UpdateConcurrencyConflict, result.Error.Errors[0].Code);
        Assert.Equal(0, repository.UpdateCallCount);
        Assert.Equal("First", user.FirstName);
    }

    [Fact]
    public async Task UpdateProfile_MismatchedVersion_WhenProfileHasNoUsername_ReturnsValidationWithoutWrite()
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
                "First",
                "Last",
                null,
                null,
                user.UpdatedAt.AddMinutes(-1)),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("user.updateProfile.usernameRequired", error.Code);
        Assert.Equal(0, repository.UpdateCallCount);
        Assert.Equal("First", user.FirstName);
    }

    [Fact]
    public async Task UpdateProfile_MismatchedVersion_WhenProfileHasBothUsernames_ReturnsValidationWithoutWrite()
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
                "First",
                "Last",
                null,
                null,
                user.UpdatedAt.AddMinutes(-1)),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("user.updateProfile.usernameRequired", error.Code);
        Assert.Equal(0, repository.UpdateCallCount);
        Assert.Equal("First", user.FirstName);
        Assert.Equal("ivan_barber", user.TelegramUsername?.Value);
        Assert.Equal("max_barber", user.MaxUsername?.Value);
    }

    [Fact]
    public async Task UpdateProfile_MatchingVersion_AppliesEdit()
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
                "Other",
                "Name",
                null,
                null,
                user.UpdatedAt),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, repository.UpdateCallCount);
        Assert.Equal("Other", user.FirstName);
    }

    [Fact]
    public async Task GetMyProfile_ReturnsUpdatedAt()
    {
        var user = CreateUser();
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new GetMyProfileHandler(repository, new FakeCurrentUser(user.Id));

        var result = await handler.Handle(new GetMyProfileQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(user.UpdatedAt, result.Value.UpdatedAt);
    }

    [Fact]
    public async Task GetMyProfile_ReturnsMaxUsername()
    {
        var user = CreateUser(maxUsername: "ivan_barber");
        var repository = new FakeUserRepository();
        repository.Add(user);
        var handler = new GetMyProfileHandler(repository, new FakeCurrentUser(user.Id));

        var result = await handler.Handle(new GetMyProfileQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("ivan_barber", result.Value.MaxUsername);
    }

    [Fact]
    public async Task GetSyncBookings_EmptyFullPage_ReturnsNullCursor()
    {
        var repository = new FakeSyncRepository();
        var handler = CreateSyncHandler(repository, Guid.CreateVersion7());

        var result = await handler.Handle(new GetSyncBookingsQuery(null, null), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value.Items);
        Assert.Null(result.Value.NextCursor);
        Assert.False(result.Value.HasMore);
        Assert.Equal(SyncOptions.DEFAULT_PAGE_LIMIT + 1, repository.LastLimit);
    }

    [Fact]
    public async Task GetSyncBookings_OneFullItem_ReturnsNextCursorWithoutMore()
    {
        var userId = Guid.CreateVersion7();
        var repository = CreateSyncRepositoryWithOneChange();
        var handler = CreateSyncHandler(repository, userId);

        var result = await handler.Handle(new GetSyncBookingsQuery(null, null), CancellationToken.None);

        Assert.True(result.IsSuccess);
        var item = Assert.Single(result.Value.Items);
        Assert.NotNull(item.UpdatedAt);
        Assert.Null(item.DeletedAt);
        Assert.NotNull(item.Data);
        Assert.NotNull(result.Value.NextCursor);
        Assert.False(result.Value.HasMore);
    }

    [Fact]
    public async Task GetSyncBookings_TombstoneItem_HasDeletedAtAndNoData()
    {
        var userId = Guid.CreateVersion7();
        var repository = new FakeSyncRepository
        {
            BookingPage = new SyncPage<BarberSearch.Contracts.Bookings.GetBookings.BookingResponse>(
                [new SyncChange<BarberSearch.Contracts.Bookings.GetBookings.BookingResponse>(
                    Guid.CreateVersion7(),
                    Now,
                    true,
                    null)])
        };
        var handler = CreateSyncHandler(repository, userId);

        var result = await handler.Handle(new GetSyncBookingsQuery(null, null), CancellationToken.None);

        Assert.True(result.IsSuccess);
        var item = Assert.Single(result.Value.Items);
        Assert.Null(item.UpdatedAt);
        Assert.Equal(Now, item.DeletedAt);
        Assert.Null(item.Data);
    }

    [Fact]
    public async Task GetSyncBookings_MalformedCursor_ReturnsInvalid()
    {
        var repository = new FakeSyncRepository();
        var handler = CreateSyncHandler(repository, Guid.CreateVersion7());

        var result = await handler.Handle(
            new GetSyncBookingsQuery("not-a-cursor", null),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Sync.CursorInvalid, result.Error.Errors[0].Code);
        Assert.Null(repository.LastLimit);
    }

    [Fact]
    public async Task GetSyncBookings_ForeignCursor_ReturnsReset()
    {
        var repository = new FakeSyncRepository();
        var userId = Guid.CreateVersion7();
        var cursor = SyncCursorCodec.Encode(
            1,
            Guid.CreateVersion7(),
            SyncResources.Bookings,
            Now,
            Guid.CreateVersion7());
        var handler = CreateSyncHandler(repository, userId);

        var result = await handler.Handle(
            new GetSyncBookingsQuery(cursor, null),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Sync.CursorReset, result.Error.Errors[0].Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public async Task GetSyncBookings_LimitOutOfRange_ReturnsLimitInvalid(int limit)
    {
        var repository = new FakeSyncRepository();
        var handler = CreateSyncHandler(repository, Guid.CreateVersion7());

        var result = await handler.Handle(new GetSyncBookingsQuery(null, limit), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Sync.LimitInvalid, result.Error.Errors[0].Code);
    }

    [Fact]
    public async Task GetSyncBookings_Anonymous_ReturnsUnauthorized()
    {
        var repository = new FakeSyncRepository();
        var handler = new GetSyncBookingsHandler(
            repository,
            FakeCurrentUser.Anonymous(),
            new SyncOptions(),
            new FakeTimeProvider(Now));

        var result = await handler.Handle(new GetSyncBookingsQuery(null, null), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Auth.Unauthorized, result.Error.Errors[0].Code);
    }

    [Fact]
    public async Task GetSyncBookings_CursorOlderThanRetention_ReturnsResetWithoutReading()
    {
        var repository = new FakeSyncRepository();
        var userId = Guid.CreateVersion7();
        var staleCursor = SyncCursorCodec.Encode(
            1,
            userId,
            SyncResources.Bookings,
            Now - TimeSpan.FromDays(SyncOptions.DEFAULT_TOMBSTONE_RETENTION_DAYS + 1),
            Guid.CreateVersion7());
        var handler = CreateSyncHandler(repository, userId);

        var result = await handler.Handle(
            new GetSyncBookingsQuery(staleCursor, null),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Sync.CursorReset, result.Error.Errors[0].Code);
        Assert.Null(repository.LastLimit);
        Assert.Null(repository.LastCursor);
    }

    [Fact]
    public async Task GetSyncBookings_CursorInsideRetention_ReadsIncrement()
    {
        var repository = new FakeSyncRepository();
        var userId = Guid.CreateVersion7();
        var freshCursor = SyncCursorCodec.Encode(
            1,
            userId,
            SyncResources.Bookings,
            Now - TimeSpan.FromDays(SyncOptions.DEFAULT_TOMBSTONE_RETENTION_DAYS - 1),
            Guid.CreateVersion7());
        var handler = CreateSyncHandler(repository, userId);

        var result = await handler.Handle(
            new GetSyncBookingsQuery(freshCursor, null),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.NotNull(repository.LastCursor);
        Assert.Equal(SyncOptions.DEFAULT_PAGE_LIMIT + 1, repository.LastLimit);
    }

    private static GetSyncBookingsHandler CreateSyncHandler(FakeSyncRepository repository, Guid userId)
        => new(
            repository,
            new FakeCurrentUser(userId),
            new SyncOptions(),
            new FakeTimeProvider(Now));

    private static FakeSyncRepository CreateSyncRepositoryWithOneChange()
        => new()
        {
            BookingPage = new SyncPage<BarberSearch.Contracts.Bookings.GetBookings.BookingResponse>(
                [new SyncChange<BarberSearch.Contracts.Bookings.GetBookings.BookingResponse>(
                    Guid.CreateVersion7(),
                    Now,
                    false,
                    CreateBookingResponse())])
        };

    private static BarberSearch.Contracts.Bookings.GetBookings.BookingResponse CreateBookingResponse()
        => new(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            SalonId,
            Now,
            Now.AddMinutes(30),
            45m,
            BookingStatus.Pending,
            "key",
            null,
            null,
            null,
            Now,
            false,
            null,
            Now);

    private static DeleteReviewHandler CreateDeleteHandler(
        FakeReviewRepository reviews,
        FakeBarberProfileRepository profiles,
        Guid currentUserId,
        FakeSyncTombstones tombstones)
        => new(
            reviews,
            new FakeUnitOfWork(reviews, profiles, tombstones),
            new ReviewRatingRecalculator(profiles, reviews),
            new FakeCurrentUser(currentUserId),
            tombstones,
            new FakeTimeProvider(Now),
            NullLogger<DeleteReviewHandler>.Instance);

    private static UpdateReviewHandler CreateUpdateHandler(
        FakeReviewRepository reviews,
        FakeBarberProfileRepository profiles,
        Guid currentUserId)
        => new(
            reviews,
            new FakeUnitOfWork(reviews, profiles),
            new ReviewRatingRecalculator(profiles, reviews),
            new FakeCurrentUser(currentUserId),
            NullLogger<UpdateReviewHandler>.Instance);

    private static User CreateUser(
        string? telegramUsername = null,
        string? maxUsername = null)
        => User.Create(
            $"sync-{Guid.NewGuid():N}@example.com",
            "hash",
            "First",
            "Last",
            telegramUsername: telegramUsername,
            maxUsername: maxUsername).Value;

    private static BarberProfile CreateProfile()
        => BarberProfile.Create(
            Guid.CreateVersion7(),
            "Sync Barber",
            5,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null).Value;

    private static Booking CreateBooking(Guid clientId, Guid barberProfileId)
    {
        var startAt = Now.AddHours(-2);
        var booking = Booking.Create(
            clientId,
            barberProfileId,
            Guid.CreateVersion7(),
            SalonId,
            startAt,
            startAt.AddMinutes(45),
            1500m,
            $"key-{Guid.NewGuid()}").Value;

        booking.Confirm();
        booking.Complete();

        return booking;
    }

    private static Review CreateReview(Booking booking, int rating)
    {
        var review = Review.Create(booking, booking.UserId!.Value, rating, "Original").Value;
        review.Publish();

        return review;
    }
}
