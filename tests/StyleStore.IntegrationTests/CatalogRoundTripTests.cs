using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StyleStore.Catalog.Domain;
using StyleStore.Migrations;

namespace StyleStore.IntegrationTests;

[Collection(PostgresCollection.Name)]
public class CatalogRoundTripTests(PostgresFixture db)
{
    private static readonly DateTimeOffset FixedTime = new(2026, 11, 28, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_full_product_graph_survives_a_save_and_reload()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var brand = new Brand { Id = Guid.NewGuid(), Name = "Brand " + suffix, Slug = "brand-" + suffix, Story = "Made well." };
        var chart = new SizeChart { Id = Guid.NewGuid(), Name = "Shirts " + suffix, MeasurementsJson = """{"M":{"chest":96}}""" };
        var parent = new Category { Id = Guid.NewGuid(), Slug = "men-" + suffix, Name = "Men", SortOrder = 3 };
        var child = new Category { Id = Guid.NewGuid(), Slug = "shirts-" + suffix, Name = "Shirts", ParentId = parent.Id };
        var collection = new Collection { Id = Guid.NewGuid(), Slug = "new-" + suffix, Title = "New", IsManual = false, RulesJson = """{"tag":"new"}""" };
        var product = new Product
        {
            Id = Guid.NewGuid(),
            Slug = "oxford-" + suffix,
            Title = "Oxford Shirt",
            ProductType = "shirt",
            HsnCode = "6205",
            BrandId = brand.Id,
            SizeChartId = chart.Id,
            Status = ProductStatus.Active,
            PublishedAt = FixedTime,
            AttributesJson = """{"material":"Cotton","fit":"slim"}""",
            ModelInfo = "Model is 6'1\", wears M",
            SeoTitle = "Buy Oxford",
        };
        var colour = new Colour { Id = Guid.NewGuid(), ProductId = product.Id, Name = "Navy", SwatchHex = "#001F3F", SortOrder = 2 };
        var active = new Variant
        {
            Id = Guid.NewGuid(),
            ProductId = product.Id,
            ColourId = colour.Id,
            Size = "M",
            SizeSort = 2,
            Sku = "SKU-" + suffix + "-M",
            Barcode = "8901" + suffix[..8],
            PriceMinor = 129900,
            CompareAtMinor = 179900,
            WeightGrams = 280,
        };
        var inactive = new Variant
        {
            Id = Guid.NewGuid(),
            ProductId = product.Id,
            ColourId = colour.Id,
            Size = "L",
            SizeSort = 3,
            Sku = "SKU-" + suffix + "-L",
            PriceMinor = 129900,
            WeightGrams = 290,
            IsActive = false,
        };
        var media = new Media
        {
            Id = Guid.NewGuid(),
            ProductId = product.Id,
            ColourId = colour.Id,
            Kind = MediaKind.Lookbook,
            OriginalKey = "orig/" + suffix,
            VariantKeysJson = """{"card":{"webp":"a.webp"}}""",
            Width = 1200,
            Height = 1600,
            Alt = "Front",
            SortOrder = 1,
            Status = MediaStatus.Ready,
        };

        await using (var write = CommerceDbContextFactory.Create(db.ConnectionString))
        {
            write.AddRange(brand, chart, parent, child, collection, product, colour, active, inactive, media);
            write.AddRange(
                new ProductCategory { ProductId = product.Id, CategoryId = child.Id },
                new CollectionProduct { CollectionId = collection.Id, ProductId = product.Id, Position = 4 },
                new VariantFacet { VariantId = active.Id, ProductId = product.Id, Key = "size", Value = "M", InStock = true });
            await write.SaveChangesAsync();
        }

        await using var read = CommerceDbContextFactory.Create(db.ConnectionString);
        var loaded = await read.Set<Product>().AsNoTracking()
            .Include(p => p.Brand).Include(p => p.SizeChart).Include(p => p.Colours)
            .Include(p => p.Variants).Include(p => p.Media).Include(p => p.Categories)
            .SingleAsync(p => p.Id == product.Id);

        Assert.Equal(("Oxford Shirt", "shirt", "6205"), (loaded.Title, loaded.ProductType, loaded.HsnCode));
        Assert.Equal(ProductStatus.Active, loaded.Status);
        Assert.Equal(FixedTime, loaded.PublishedAt);
        Assert.Equal("Model is 6'1\", wears M", loaded.ModelInfo);
        Assert.Equal("Brand " + suffix, loaded.Brand!.Name);
        Assert.Equal("Made well.", loaded.Brand.Story);
        Assert.Equal(96, JsonDocument.Parse(loaded.SizeChart!.MeasurementsJson).RootElement.GetProperty("M").GetProperty("chest").GetInt32());
        Assert.Equal("Cotton", JsonDocument.Parse(loaded.AttributesJson).RootElement.GetProperty("material").GetString());
        Assert.NotEqual(default, loaded.CreatedAt);

        var c = Assert.Single(loaded.Colours);
        Assert.Equal(("Navy", "#001F3F", 2), (c.Name, c.SwatchHex, c.SortOrder));

        Assert.Equal(2, loaded.Variants.Count);
        var m = loaded.Variants.Single(v => v.Size == "M");
        Assert.Equal((129900L, 179900L, true), (m.PriceMinor, m.CompareAtMinor, m.IsActive));
        var l = loaded.Variants.Single(v => v.Size == "L");
        Assert.False(l.IsActive); // a false value must not be replaced by the column default of true
        Assert.Null(l.CompareAtMinor);
        Assert.Null(l.Barcode);

        var md = Assert.Single(loaded.Media);
        Assert.Equal((MediaKind.Lookbook, MediaStatus.Ready, 1200, 1600, "Front"), (md.Kind, md.Status, md.Width, md.Height, md.Alt));
        Assert.Equal("a.webp", JsonDocument.Parse(md.VariantKeysJson).RootElement.GetProperty("card").GetProperty("webp").GetString());

        Assert.Equal(child.Id, Assert.Single(loaded.Categories).CategoryId);
        var loadedCollection = await read.Set<Collection>().AsNoTracking().SingleAsync(x => x.Id == collection.Id);
        Assert.False(loadedCollection.IsManual); // false must survive the column default of true
        Assert.Equal("new", JsonDocument.Parse(loadedCollection.RulesJson!).RootElement.GetProperty("tag").GetString());
        Assert.Equal(parent.Id, (await read.Set<Category>().AsNoTracking().SingleAsync(x => x.Id == child.Id)).ParentId);
        Assert.Equal(4, (await read.Set<CollectionProduct>().AsNoTracking().SingleAsync(x => x.ProductId == product.Id)).Position);
    }

    [Fact]
    public async Task Enums_are_stored_as_lower_case_text()
    {
        var id = Guid.NewGuid();
        await using (var write = CommerceDbContextFactory.Create(db.ConnectionString))
        {
            write.Add(new Product { Id = id, Slug = "e-" + id.ToString("N"), Title = "T", ProductType = "shirt", HsnCode = "6205", Status = ProductStatus.Archived });
            await write.SaveChangesAsync();
        }

        var status = await TestDb.ScalarAsync<string>(db.ConnectionString, "SELECT status FROM catalog.products WHERE id = @id", ("id", id));
        Assert.Equal("archived", status);
    }

    [Fact]
    public async Task A_product_saved_without_a_status_defaults_to_draft()
    {
        var id = Guid.NewGuid();
        await using (var write = CommerceDbContextFactory.Create(db.ConnectionString))
        {
            write.Add(new Product { Id = id, Slug = "d-" + id.ToString("N"), Title = "T", ProductType = "shirt", HsnCode = "6205" });
            await write.SaveChangesAsync();
        }

        await using var read = CommerceDbContextFactory.Create(db.ConnectionString);
        Assert.Equal(ProductStatus.Draft, (await read.Set<Product>().AsNoTracking().SingleAsync(p => p.Id == id)).Status);
    }
}
