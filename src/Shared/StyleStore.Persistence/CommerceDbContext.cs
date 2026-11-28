using Microsoft.EntityFrameworkCore;

namespace StyleStore.Persistence;

/// <summary>
/// The single EF Core context. It owns no entities itself: every module contributes its
/// own through <see cref="IModelContribution"/>, one PostgreSQL schema per module.
/// Use it for writes and migrations; hot read paths use Dapper.
/// </summary>
public sealed class CommerceDbContext(
    DbContextOptions<CommerceDbContext> options,
    IEnumerable<IModelContribution> contributions) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (var contribution in contributions)
        {
            contribution.Configure(modelBuilder);
        }
    }
}
