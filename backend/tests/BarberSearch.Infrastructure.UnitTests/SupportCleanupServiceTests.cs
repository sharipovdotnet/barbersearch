using BarberSearch.Application.SupportRequests;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Web.Support;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shared;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Фоновая уборка обращений поддержки: граница ретенции считается от <see cref="TimeProvider"/>
/// и настраивается <see cref="SupportOptions.RetentionDays"/>.
/// </summary>
public class SupportCleanupServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(1)]
    [InlineData(365)]
    [InlineData(3650)]
    public async Task CleanupOnce_ComputesCutoffFromRetentionDays(int retentionDays)
    {
        var repository = new RecordingSupportRequestRepository { DeleteResult = 2 };
        using var provider = BuildProvider(repository);
        var service = new SupportRequestCleanupService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new FixedTimeProvider(Now),
            new SupportOptions { RetentionDays = retentionDays },
            NullLogger<SupportRequestCleanupService>.Instance);

        var deleted = await service.CleanupOnceAsync(CancellationToken.None);

        Assert.Equal(2, deleted);
        Assert.Equal(Now.AddDays(-retentionDays), repository.LastCutoff);
        Assert.Equal(1, repository.DeleteCallCount);
    }

    [Fact]
    public async Task CleanupOnce_WithEmptyTable_ReturnsZero()
    {
        var repository = new RecordingSupportRequestRepository { DeleteResult = 0 };
        using var provider = BuildProvider(repository);
        var service = new SupportRequestCleanupService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new FixedTimeProvider(Now),
            new SupportOptions(),
            NullLogger<SupportRequestCleanupService>.Instance);

        var deleted = await service.CleanupOnceAsync(CancellationToken.None);

        Assert.Equal(0, deleted);
        Assert.Equal(Now.AddDays(-SupportOptions.DEFAULT_RETENTION_DAYS), repository.LastCutoff);
    }

    [Fact]
    public void Constructor_WithInvalidRanges_Throws()
    {
        var repository = new RecordingSupportRequestRepository();
        using var provider = BuildProvider(repository);
        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
        var timeProvider = new FixedTimeProvider(Now);

        Assert.Throws<ArgumentOutOfRangeException>(() => new SupportRequestCleanupService(
            scopeFactory,
            timeProvider,
            new SupportOptions { RetentionDays = 0 },
            NullLogger<SupportRequestCleanupService>.Instance));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SupportRequestCleanupService(
            scopeFactory,
            timeProvider,
            new SupportOptions { CleanupIntervalMinutes = 0 },
            NullLogger<SupportRequestCleanupService>.Instance));
    }

    private static ServiceProvider BuildProvider(RecordingSupportRequestRepository repository)
    {
        var services = new ServiceCollection();
        services.AddScoped<ISupportRequestRepository>(_ => repository);

        return services.BuildServiceProvider();
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedTimeProvider(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class RecordingSupportRequestRepository : ISupportRequestRepository
    {
        public DateTimeOffset? LastCutoff { get; private set; }

        public int DeleteCallCount { get; private set; }

        public int DeleteResult { get; set; }

        public Task<int> DeleteClosedBeforeAsync(
            DateTimeOffset cutoff,
            CancellationToken cancellationToken = default)
        {
            DeleteCallCount++;
            LastCutoff = cutoff;

            return Task.FromResult(DeleteResult);
        }

        public Task<Result<SupportRequest, Failure>> GetByIdAsync(
            Guid id,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<Result<SupportRequest, Failure>> GetByIdempotencyKeyAsync(
            Guid userId,
            string idempotencyKey,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<Result<SupportRequest?, Failure>> GetActiveByUserAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<Result<bool, Failure>> HasActiveAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<Result<int, Failure>> CountUnreadForCustomerAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<Result<IReadOnlyList<SupportRequestSummaryResponse>, Failure>> GetClientPageAsync(
            Guid userId,
            SupportRequestCursor? cursor,
            int limit,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<Result<IReadOnlyList<AdminSupportRequestSummaryResponse>, Failure>> GetAdminPageAsync(
            AdminSupportRequestStatus status,
            SupportRequestCursor? cursor,
            int limit,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<Result<int, Failure>> CountAwaitingAsync(
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<UnitResult<Failure>> AddAsync(
            SupportRequest request,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<UnitResult<Failure>> UpdateAsync(
            SupportRequest request,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}
