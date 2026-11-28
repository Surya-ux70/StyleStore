using Microsoft.EntityFrameworkCore;

namespace StyleStore.Persistence;

/// <summary>
/// Implemented once per module. Each module registers only its own entity configurations
/// (and its own PostgreSQL schema) into the shared <see cref="CommerceDbContext"/>.
/// </summary>
public interface IModelContribution
{
    void Configure(ModelBuilder modelBuilder);
}
