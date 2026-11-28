using Microsoft.EntityFrameworkCore;

namespace StyleStore.Persistence;

/// <summary>PostgreSQL extensions the whole platform needs. Migrations enable them with CREATE EXTENSION IF NOT EXISTS.</summary>
public sealed class ExtensionsContribution : IModelContribution
{
    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("pg_trgm");
        modelBuilder.HasPostgresExtension("pgcrypto");
    }
}
