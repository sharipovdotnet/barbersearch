using BarberSearch.Infrastructure.Postgresql;
using BarberSearch.Infrastructure.Postgresql.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Поиск ожидающего подтверждения Telegram по хешу кода и админские проекции пользователя
/// должны переводиться в SQL; секретный хеш и срок в ответы не попадают.
/// </summary>
/// <remarks>
/// Соединение указывает на закрытый порт: сбой подключения доказывает, что SQL построен,
/// а непереводимое выражение упало бы раньше с «could not be translated» (AGENT.md §5.4).
/// </remarks>
public class TelegramVerificationQueryTests
{
    private const string UnreachableConnection =
        "Host=127.0.0.1;Port=59999;Database=model_only;Username=test;Password=test";

    [Fact]
    public async Task UserLookupByTelegramCodeHash_IsTranslatable()
    {
        await using var context = CreateContext();
        var repository = new UserRepository(context);

        await AssertReachedConnectionAsync(
            () => repository.FindByTelegramVerificationCodeHashAsync(new string('a', 64)));
    }

    [Fact]
    public async Task BarberProfileLookupByTelegramCodeHash_IsTranslatable()
    {
        await using var context = CreateContext();
        var repository = new BarberProfileRepository(context);

        await AssertReachedConnectionAsync(
            () => repository.FindByTelegramVerificationCodeHashAsync(new string('a', 64)));
    }

    [Fact]
    public void BuildAdminUsersQuery_ProjectsUsernameAndFlagWithoutVerificationSecret()
    {
        using var context = CreateContext();

        var sql = UserRepository.BuildAdminUsersQuery(context).ToQueryString();

        Assert.Contains("telegram_username", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("is_telegram_username_verified", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "telegram_verification_code_hash",
            sql,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "telegram_verification_expires_at",
            sql,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildAdminUserDetailQuery_ProjectsUsernameAndFlagWithoutVerificationSecret()
    {
        using var context = CreateContext();

        var sql = UserRepository
            .BuildAdminUserDetailQuery(context, Guid.CreateVersion7())
            .ToQueryString();

        Assert.Contains("telegram_username", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("is_telegram_username_verified", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "telegram_verification_code_hash",
            sql,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "telegram_verification_expires_at",
            sql,
            StringComparison.OrdinalIgnoreCase);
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
