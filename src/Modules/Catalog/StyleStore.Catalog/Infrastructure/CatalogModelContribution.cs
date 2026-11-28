using Microsoft.EntityFrameworkCore;
using NpgsqlTypes;
using StyleStore.Catalog.Domain;
using StyleStore.Persistence;

namespace StyleStore.Catalog.Infrastructure;

/// <summary>
/// EF Core mapping for the "catalog" schema, matching LLD section 8 (names, types, defaults,
/// CHECK constraints, unique constraints and indexes). Foreign keys use NO ACTION as in the
/// LLD, except variant_facets which cascades from variants.
/// </summary>
public sealed class CatalogModelContribution : IModelContribution
{
    public const string Schema = "catalog";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Brand>(e =>
        {
            e.ToTable("brands", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasIndex(x => x.Slug).IsUnique();
        });

        modelBuilder.Entity<SizeChart>(e =>
        {
            e.ToTable("size_charts", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.MeasurementsJson).HasColumnName("measurements").HasColumnType("jsonb");
        });

        modelBuilder.Entity<Product>(e =>
        {
            e.ToTable("products", Schema, t =>
                t.HasCheckConstraint("ck_products_status", "status IN ('draft','active','archived')"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Description).HasDefaultValue("");
            e.Property(x => x.AttributesJson)
                .HasColumnName("attributes").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            e.Property(x => x.Status)
                .HasConversion(new LowerCaseEnumConverter<ProductStatus>())
                .HasDefaultValue(ProductStatus.Draft);
            e.Property(x => x.SalesCount).HasDefaultValue(0);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");

            // Generated column; never written by EF and not part of the domain model.
            e.Property<NpgsqlTsVector>("SearchVector")
                .HasColumnName("search_vector")
                .HasComputedColumnSql(
                    "setweight(to_tsvector('simple', coalesce(title,'')), 'A') || " +
                    "setweight(to_tsvector('simple', coalesce(attributes->>'material','')), 'C')",
                    stored: true);

            e.HasIndex(x => x.Slug).IsUnique();
            e.HasIndex("SearchVector").HasMethod("gin").HasDatabaseName("ix_products_search");
            e.HasIndex(x => x.Title).HasMethod("gin").HasOperators("gin_trgm_ops").HasDatabaseName("ix_products_title_trgm");

            e.Property(x => x.Tags).HasDefaultValueSql("'{}'::text[]");
            e.HasIndex(x => x.Tags).HasMethod("gin");
            e.HasOne<ProductType>().WithMany().HasForeignKey(x => x.ProductType).HasPrincipalKey(t => t.Slug).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x => x.Brand).WithMany().HasForeignKey(x => x.BrandId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x => x.SizeChart).WithMany().HasForeignKey(x => x.SizeChartId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<Colour>(e =>
        {
            e.ToTable("colours", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.SwatchHex).HasColumnType("char(7)");
            e.Property(x => x.SortOrder).HasDefaultValue(0);
            e.HasIndex(x => new { x.ProductId, x.Name }).IsUnique();
            e.HasOne(x => x.Product).WithMany(p => p.Colours).HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<Variant>(e =>
        {
            e.ToTable("variants", Schema, t =>
            {
                t.HasCheckConstraint("ck_variants_price_minor", "price_minor > 0");
                t.HasCheckConstraint("ck_variants_compare_at_minor", "compare_at_minor IS NULL OR compare_at_minor >= price_minor");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.IsActive).HasDefaultValue(true);
            e.HasIndex(x => x.Sku).IsUnique();
            e.HasIndex(x => x.Barcode).IsUnique();
            e.HasIndex(x => new { x.ProductId, x.ColourId, x.Size }).IsUnique();
            e.HasOne(x => x.Product).WithMany(p => p.Variants).HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x => x.Colour).WithMany().HasForeignKey(x => x.ColourId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<VariantFacet>(e =>
        {
            e.ToTable("variant_facets", Schema);
            e.HasKey(x => new { x.VariantId, x.Key, x.Value });
            e.HasIndex(x => new { x.Key, x.Value }).HasFilter("in_stock").HasDatabaseName("ix_facets_lookup");
            // Not a declared FK in the LLD, but it is the join/delete column of every facet query.
            e.HasIndex(x => x.ProductId);
            e.HasOne(x => x.Variant).WithMany().HasForeignKey(x => x.VariantId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Media>(e =>
        {
            e.ToTable("media", Schema, t =>
            {
                t.HasCheckConstraint("ck_media_kind", "kind IN ('packshot','model','detail','lookbook')");
                t.HasCheckConstraint("ck_media_status", "status IN ('uploading','processing','ready','failed','deleted')");
                t.HasCheckConstraint("ck_media_purpose", "purpose IN ('product','banner','look','article')");
                t.HasCheckConstraint("ck_media_product", "purpose <> 'product' OR product_id IS NOT NULL");
                t.HasCheckConstraint("ck_media_crop", "crop IS NULL OR crop IN ('desktop','mobile')");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Kind).HasConversion(new LowerCaseEnumConverter<MediaKind>());
            e.Property(x => x.Status)
                .HasConversion(new LowerCaseEnumConverter<MediaStatus>())
                .HasDefaultValue(MediaStatus.Uploading);
            e.Property(x => x.Purpose)
                .HasConversion(new LowerCaseEnumConverter<MediaPurpose>())
                .HasDefaultValue(MediaPurpose.Product);
            e.Property(x => x.Crop).HasConversion(new LowerCaseEnumConverter<BannerCrop>());
            e.Property(x => x.VariantKeysJson)
                .HasColumnName("variant_keys").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            e.Property(x => x.Alt).HasDefaultValue("");
            e.Property(x => x.SortOrder).HasDefaultValue(0);
            e.Property(x => x.FailureReason).HasMaxLength(500);
            e.Property(x => x.FileName).HasMaxLength(255);
            e.Property(x => x.ContentType).HasMaxLength(100);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => new { x.Purpose, x.Status });
            e.HasOne(x => x.Product).WithMany(p => p.Media).HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x => x.Colour).WithMany().HasForeignKey(x => x.ColourId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<Category>(e =>
        {
            e.ToTable("categories", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.SortOrder).HasDefaultValue(0);
            e.HasIndex(x => x.Slug).IsUnique();
            e.HasOne(x => x.Parent).WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<ProductCategory>(e =>
        {
            e.ToTable("product_categories", Schema);
            e.HasKey(x => new { x.ProductId, x.CategoryId });
            e.HasOne(x => x.Product).WithMany(p => p.Categories).HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<Collection>(e =>
        {
            e.ToTable("collections", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.RulesJson).HasColumnName("rules").HasColumnType("jsonb");
            e.Property(x => x.IsManual).HasDefaultValue(true);
            e.HasIndex(x => x.Slug).IsUnique();
        });

        modelBuilder.Entity<CollectionProduct>(e =>
        {
            e.ToTable("collection_products", Schema);
            e.HasKey(x => new { x.CollectionId, x.ProductId });
            e.HasOne(x => x.Collection).WithMany().HasForeignKey(x => x.CollectionId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.NoAction);
        });

        // Not in the LLD's table list: the admin's product types (build plan 7.2, admin API "product-types").
        modelBuilder.Entity<ProductType>(e =>
        {
            e.ToTable("product_types", Schema, t => t.HasCheckConstraint("ck_product_types_slug", "slug ~ '^[a-z0-9]+(-[a-z0-9]+)*$'"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Slug).HasMaxLength(50);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.AttributeSchemaJson).HasColumnName("attribute_schema").HasColumnType("jsonb").HasDefaultValueSql("'{\"fields\":[]}'::jsonb");
            e.Property(x => x.Sizes).HasDefaultValueSql("'{}'::text[]");
            e.Property(x => x.HsnCode).HasMaxLength(10).HasDefaultValue("");
            e.Property(x => x.SortOrder).HasDefaultValue(0);
            e.HasIndex(x => x.Slug).IsUnique();
            e.HasData(ProductTypeSeed.All);
        });

        // Not in the LLD's table list: the "small synonyms table" the build plan asks for (M1, search).
        modelBuilder.Entity<SearchSynonym>(e =>
        {
            e.ToTable("search_synonyms", Schema, t =>
                t.HasCheckConstraint("ck_search_synonyms_form", "term = lower(term) AND synonym = lower(synonym) AND term <> synonym"));
            e.HasKey(x => new { x.Term, x.Synonym });
            e.HasIndex(x => x.Synonym);
            e.HasData(
                Pair("jeans", "denim"),
                Pair("tee", "t-shirt"),
                Pair("tee", "tshirt"),
                Pair("pant", "trousers"),
                Pair("pants", "trousers"),
                Pair("trouser", "trousers"),
                Pair("sneaker", "sneakers"),
                Pair("shoe", "shoes"),
                Pair("chino", "chinos"));
        });
    }

    private static SearchSynonym Pair(string term, string synonym) => new() { Term = term, Synonym = synonym };
}
