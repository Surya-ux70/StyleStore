using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace StyleStore.Persistence;

/// <summary>
/// The single EF Core context. It owns no entities itself: every module contributes its
/// own through <see cref="IModelContribution"/>, one PostgreSQL schema per module.
/// Use it for writes and migrations; hot read paths use Dapper.
/// </summary>
public sealed class CommerceDbContext : DbContext
{
    private readonly IReadOnlyList<IModelContribution> _contributions;

    public CommerceDbContext(DbContextOptions<CommerceDbContext> options, IEnumerable<IModelContribution> contributions)
        : base(options)
    {
        _contributions = contributions.ToList();
    }

    /// <summary>Which modules this context was built from, in order. Part of the model cache key.</summary>
    internal string ModelKey => string.Join('|', _contributions.Select(c => c.GetType().FullName));

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (var contribution in _contributions)
        {
            contribution.Configure(modelBuilder);
        }
    }
}

/// <summary>
/// EF Core compiles a model once per context type and reuses it for the rest of the process. Here the model depends on
/// which modules were registered, so the key includes them: two compositions (a test that registers three modules and
/// the API with all of them) can never silently share the wrong model. In production there is one composition per process.
/// </summary>
internal sealed class CommerceModelCacheKeyFactory(ModelCacheKeyFactoryDependencies dependencies) : ModelCacheKeyFactory(dependencies)
{
    public override object Create(DbContext context, bool designTime) =>
        context is CommerceDbContext commerce
            ? (base.Create(context, designTime), commerce.ModelKey)
            : base.Create(context, designTime);
}

public static class CommerceDbContextOptionsExtensions
{
    /// <summary>Makes the compiled-model cache aware of which modules the context was built from.</summary>
    public static DbContextOptionsBuilder<CommerceDbContext> UseModuleAwareModelCache(this DbContextOptionsBuilder<CommerceDbContext> builder) =>
        (DbContextOptionsBuilder<CommerceDbContext>)((DbContextOptionsBuilder)builder).UseModuleAwareModelCache();

    public static DbContextOptionsBuilder UseModuleAwareModelCache(this DbContextOptionsBuilder builder) =>
        builder.ReplaceService<IModelCacheKeyFactory, CommerceModelCacheKeyFactory>();
}
