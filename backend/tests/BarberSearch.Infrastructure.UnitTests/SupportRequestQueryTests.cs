using BarberSearch.Application.SupportRequests;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Infrastructure.Postgresql;
using BarberSearch.Infrastructure.Postgresql.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Трансляция запросов поддержки без базы: сложные проекции очередей и броней должны
/// переводиться в SQL и доходить до открытия соединения (backend/AGENT.md §5.4).
/// </summary>
public class SupportRequestQueryTests
{
    private const string UnreachableConnection =
        "Host=127.0.0.1;Port=59999;Database=model_only;Username=test;Password=test;Timeout=1";

    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RepositoryReads_TranslateAndReachTheConnection()
    {
        using var context = CreateContext();
        var repository = new SupportRequestRepository(context);
        var userId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var cursor = new SupportRequestCursor(Now, Guid.NewGuid(), SupportRequestCursor.SCOPE_ALL);

        await AssertReachedConnectionAsync(() => repository.GetByIdAsync(Guid.NewGuid()));
        await AssertReachedConnectionAsync(() => repository.GetActiveByUserAsync(userId));
        await AssertReachedConnectionAsync(() => repository.HasActiveAsync(userId));
        await AssertReachedConnectionAsync(() => repository.CountUnreadForCustomerAsync(userId));
        await AssertReachedConnectionAsync(() => repository.GetClientPageAsync(userId, null, 11));
        await AssertReachedConnectionAsync(() => repository.GetClientPageAsync(userId, cursor, 11));
        await AssertReachedConnectionAsync(() =>
            repository.GetAdminPageAsync(AdminSupportRequestStatus.Awaiting, null, 21));
        await AssertReachedConnectionAsync(() =>
            repository.GetAdminPageAsync(AdminSupportRequestStatus.Waiting, cursor, 21));
        await AssertReachedConnectionAsync(() => repository.CountAwaitingAsync());
        await AssertReachedConnectionAsync(() => repository.DeleteClosedBeforeAsync(Now));
    }

    [Fact]
    public void RecentSupportBookingsQuery_FiltersByUserIdAndOrdersNewestFirst()
    {
        using var context = CreateContext();
        var userId = Guid.Parse("11111111-1111-1111-1111-111111111111");

        var sql = BookingRepository.BuildRecentSupportBookingsQuery(context, userId, 3)
            .ToQueryString();

        Assert.Contains("from bookings", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("user_id", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("barber_profiles", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("hair_services", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("salons", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ORDER BY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("DESC", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetAdminPageAsync_DoesNotTranslateMessagesIntoUnsupportedSql()
    {
        // Отдельная проверка: подзапросы последнего сообщения и максимума сообщений клиента
        // переводятся в SQL (при ошибке трансляции исключение было бы InvalidOperationException
        // до попытки соединения).
        using var context = CreateContext();
        var repository = new SupportRequestRepository(context);

        await AssertReachedConnectionAsync(() =>
            repository.GetAdminPageAsync(AdminSupportRequestStatus.All, null, 21));
    }

    private static async Task AssertReachedConnectionAsync(Func<Task> action)
    {
        var exception = await Record.ExceptionAsync(action);

        Assert.NotNull(exception);
        var text = exception.ToString();
        Assert.DoesNotContain(
            "could not be translated",
            text,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "Failed to connect",
            text,
            StringComparison.OrdinalIgnoreCase);
    }

    private static ApplicationDbContext CreateContext()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(UnreachableConnection)
            .Options);
}
