using Microsoft.EntityFrameworkCore;
using StyleStore.Content.Domain;
using StyleStore.Persistence;

namespace StyleStore.Content.Infrastructure;

/// <summary>
/// EF Core mapping for the "content" schema. content.pages follows the LLD (key, blocks, published_at) plus what the page
/// builder needs: a title, the draft, when it was last edited and when a scheduled block next starts or ends. Looks and
/// articles arrive in M7.
/// </summary>
public sealed class ContentModelContribution : IModelContribution
{
    public const string Schema = "content";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Page>(e =>
        {
            e.ToTable("pages", Schema, t => t.HasCheckConstraint("ck_pages_key", "key ~ '^[a-z0-9]+(-[a-z0-9]+)*$'"));
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(60);
            e.Property(x => x.Title).HasMaxLength(120).HasDefaultValue("");
            e.Property(x => x.BlocksJson).HasColumnName("blocks").HasColumnType("jsonb");
            e.Property(x => x.DraftBlocksJson).HasColumnName("draft_blocks").HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.NextChangeAt).HasFilter("next_change_at IS NOT NULL");
            e.HasData(
                new Page { Key = Page.Home, Title = "Home", BlocksJson = "[]", DraftBlocksJson = "[]", UpdatedAt = new DateTimeOffset(2026, 11, 28, 0, 0, 0, TimeSpan.Zero) },
                new Page { Key = Page.Navigation, Title = "Navigation", BlocksJson = "{}", DraftBlocksJson = "{}", UpdatedAt = new DateTimeOffset(2026, 11, 28, 0, 0, 0, TimeSpan.Zero) });
            e.HasData(StaticPages.Seed());
        });
    }
}
