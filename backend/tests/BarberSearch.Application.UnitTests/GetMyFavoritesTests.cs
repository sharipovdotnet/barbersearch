using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Application.Users.GetMyFavorites;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using Xunit;
using Shared;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// «Моё избранное»: self-only чтение, пустой список — успех, порядок задаёт репозиторий,
/// а выключенный профиль и скрытый аватар не выбрасывают строку.
/// </summary>
public class GetMyFavoritesTests
{
    [Fact]
    public async Task Get_WithoutFavorites_ReturnsEmptyList()
    {
        var userId = Guid.CreateVersion7();
        var handler = new GetMyFavoritesHandler(
            new FakeUserRepository(),
            new FakeCurrentUser(userId));

        var result = await handler.Handle(new GetMyFavoritesQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value.Items);
    }

    [Fact]
    public async Task Get_ReturnsOnlyCallersFavoritesInRepositoryOrder()
    {
        var userId = Guid.CreateVersion7();
        var repository = new FakeUserRepository();
        var newest = CreateRow("Newest barber", DateTimeOffset.UtcNow);
        var oldest = CreateRow("Oldest barber", DateTimeOffset.UtcNow.AddDays(-2));

        // Порядок задаёт SQL-репозиторий (created_at DESC); обработчик его не пересортировывает.
        repository.AddFavoriteRow(userId, newest);
        repository.AddFavoriteRow(userId, oldest);
        repository.AddFavoriteRow(Guid.CreateVersion7(), CreateRow("Чужой барбер", DateTimeOffset.UtcNow));

        var handler = new GetMyFavoritesHandler(repository, new FakeCurrentUser(userId));

        var result = await handler.Handle(new GetMyFavoritesQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { newest, oldest }, result.Value.Items);
    }

    [Fact]
    public async Task Get_InactiveProfileWithHiddenAvatar_StaysInTheList()
    {
        var userId = Guid.CreateVersion7();
        var hiddenAvatar = CreateRow(
            "Hidden avatar",
            DateTimeOffset.UtcNow,
            avatarUrl: null,
            isActive: false);
        var repository = new FakeUserRepository();
        repository.AddFavoriteRow(userId, hiddenAvatar);

        var handler = new GetMyFavoritesHandler(repository, new FakeCurrentUser(userId));

        var result = await handler.Handle(new GetMyFavoritesQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        var item = Assert.Single(result.Value.Items);
        Assert.Equal(hiddenAvatar.BarberProfileId, item.BarberProfileId);
        Assert.Null(item.AvatarUrl);
        Assert.False(item.IsActive);
    }

    [Fact]
    public async Task Get_WithoutUserClaim_ReturnsUnauthorized()
    {
        var handler = new GetMyFavoritesHandler(
            new FakeUserRepository(),
            FakeCurrentUser.Anonymous());

        var result = await handler.Handle(new GetMyFavoritesQuery(), CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ErrorType.UNAUTHORIZED, error.Type);
        Assert.Equal("auth.unauthorized", error.Code);
    }

    private static FavoriteBarberResponse CreateRow(
        string displayName,
        DateTimeOffset addedAt,
        string? avatarUrl = "https://cdn.example.com/avatar.jpg",
        bool isActive = true)
        => new(
            Guid.CreateVersion7(),
            displayName,
            avatarUrl,
            Grade.MiddleBarber,
            4.87m,
            12,
            IsVerified: true,
            isActive,
            PrimarySalonName: "Barbershop",
            City: "Екатеринбург",
            PrimaryPlaceKind: PlaceKind.Salon,
            addedAt);
}
