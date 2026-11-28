using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using StyleStore.Catalog.Domain;
using StyleStore.Catalog.Infrastructure;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Catalog.Admin;

/// <summary>One CSV row in the report: what it will create, or why it cannot.</summary>
public sealed record ProductImportLine(int Line, string Title, string Colour, string Size, string? Sku, string? Error);

public sealed record ProductImportReport(bool Applied, int Products, int Variants, int Errors, IReadOnlyList<ProductImportLine> Lines, IReadOnlyList<Guid> ProductIds);

/// <summary>
/// Bulk product import (build plan 7.3): a CSV with one row per variant: title, category, colour, size, price (rupees), stock,
/// and optionally sku, product_type, compare_at, colour_hex, description, tags (separated by |) and attribute columns named
/// after the product type's fields (fit, material ...). Rows with the same title make one product. The dry run reports every
/// row; the real run creates every product as a draft in one transaction, or nothing if any row has an error. Photos are
/// added afterwards (bulk photo upload).
/// </summary>
public sealed partial class ProductImport(CommerceDbContext db, IStockWriter stock, IOutbox outbox, IAuditLog audit, IClock clock)
{
    public const int MaxRows = 5000;

    private static readonly string[] Required = ["title", "category", "colour", "size", "price", "stock"];
    private static readonly string[] Optional = ["sku", "product_type", "compare_at", "colour_hex", "description", "tags"];

    private static readonly Dictionary<string, string> ColourHex = new(StringComparer.OrdinalIgnoreCase)
    {
        ["black"] = "#000000",
        ["white"] = "#FFFFFF",
        ["off white"] = "#F5F5F0",
        ["navy"] = "#1F2A44",
        ["blue"] = "#2F5DA8",
        ["sky blue"] = "#87CEEB",
        ["grey"] = "#808080",
        ["gray"] = "#808080",
        ["charcoal"] = "#36454F",
        ["olive"] = "#708238",
        ["green"] = "#2E7D32",
        ["red"] = "#C62828",
        ["maroon"] = "#800000",
        ["beige"] = "#D8C3A5",
        ["khaki"] = "#C3B091",
        ["brown"] = "#6D4C41",
        ["tan"] = "#D2B48C",
        ["cream"] = "#FFFDD0",
        ["pink"] = "#E91E63",
        ["yellow"] = "#F9A825",
        ["mustard"] = "#E1AD01",
        ["orange"] = "#EF6C00",
        ["purple"] = "#6A1B9A",
        ["teal"] = "#008080",
        ["indigo"] = "#3F51B5",
        ["rust"] = "#B7410E",
        ["stone"] = "#8B8680",
        ["lavender"] = "#B57EDC",
    };

    private const string FallbackHex = "#9E9E9E";

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex Hex();

    [GeneratedRegex("^[A-Z0-9][A-Z0-9-]{2,63}$")]
    private static partial Regex SkuPattern();

    private sealed class Row
    {
        public required int Line { get; init; }

        public required Dictionary<string, string> Cells { get; init; }

        public List<string> Errors { get; } = [];

        public string Get(string column) => Cells.TryGetValue(column, out var value) ? value : "";

        public string Title => Get("title");

        public string Colour => Get("colour");

        public string Size { get; set; } = "";

        public int SizeSort { get; set; }

        public string? Sku { get; set; }

        public long Price { get; set; }

        public long? CompareAt { get; set; }

        public int Stock { get; set; }
    }

    private sealed record PlannedProduct(string Title, ProductType Type, Guid CategoryId, CheckedProductDetails Details, List<Row> Rows, Dictionary<string, string> ColourHexes);

    public async Task<AdminResult<ProductImportReport>> RunAsync(Guid actorId, string csv, bool dryRun, CancellationToken cancellationToken = default)
    {
        var records = Csv.Parse(csv);
        if (records.Count == 0)
        {
            return AdminResult<ProductImportReport>.Invalid("file", "The file is empty.");
        }

        var header = records[0].Cells.Select(c => c.Trim().TrimStart('﻿').ToLowerInvariant()).ToArray();
        var types = await db.Set<ProductType>().AsNoTracking().ToListAsync(cancellationToken);
        var attributeKeys = types.SelectMany(t => ProductInput.ParseSchema(t.AttributeSchemaJson)).Select(f => f.Key).ToHashSet();
        var missing = Required.Where(r => !header.Contains(r)).ToList();
        var unknown = header.Where(h => !Required.Contains(h) && !Optional.Contains(h) && !attributeKeys.Contains(h)).ToList();
        if (missing.Count > 0 || unknown.Count > 0 || header.Distinct().Count() != header.Length)
        {
            var problems = new List<string>();
            if (missing.Count > 0)
            {
                problems.Add($"Missing columns: {string.Join(", ", missing)}.");
            }

            if (unknown.Count > 0)
            {
                problems.Add($"Unknown columns: {string.Join(", ", unknown)} (attribute columns are named after a product type's fields, e.g. fit).");
            }

            if (header.Distinct().Count() != header.Length)
            {
                problems.Add("A column appears twice.");
            }

            return AdminResult<ProductImportReport>.Invalid("file", string.Join(" ", problems));
        }

        var rows = records.Skip(1)
            .Where(r => r.Cells.Any(c => c.Trim().Length > 0))
            .Select(r => new Row { Line = r.Line, Cells = header.Select((h, i) => (h, v: i < r.Cells.Length ? r.Cells[i].Trim() : "")).ToDictionary(x => x.h, x => x.v) })
            .ToList();
        if (rows.Count == 0)
        {
            return AdminResult<ProductImportReport>.Invalid("file", "The file has a header but no rows.");
        }

        if (rows.Count > MaxRows)
        {
            return AdminResult<ProductImportReport>.Invalid("file", $"At most {MaxRows} rows per file.");
        }

        var plans = await PlanAsync(rows, types, attributeKeys, cancellationToken);
        var lines = rows.Select(r => new ProductImportLine(r.Line, r.Title, r.Colour, r.Size.Length > 0 ? r.Size : r.Get("size"), r.Sku,
            r.Errors.Count == 0 ? null : string.Join(" ", r.Errors.Distinct()))).ToList();
        var errorCount = lines.Count(l => l.Error is not null);
        var report = new ProductImportReport(false, plans.Count, rows.Count, errorCount, lines, []);

        if (dryRun)
        {
            audit.Record(ProductAdmin.Actor(actorId), "products.import_checked", "product", null, after: new { rows = rows.Count, products = plans.Count, errors = errorCount });
            await db.SaveChangesAsync(cancellationToken);
            return AdminResult<ProductImportReport>.Ok(report);
        }

        if (errorCount > 0)
        {
            return new AdminResult<ProductImportReport>(AdminOutcome.Invalid, report, new() { ["file"] = [$"{errorCount} rows have errors; nothing was imported. Fix them and try again."] });
        }

        var ids = await CreateAsync(actorId, plans, cancellationToken);
        return AdminResult<ProductImportReport>.Ok(report with { Applied = true, ProductIds = ids });
    }

    private async Task<List<PlannedProduct>> PlanAsync(List<Row> rows, List<ProductType> types, HashSet<string> attributeKeys, CancellationToken cancellationToken)
    {
        var categories = await db.Set<Category>().AsNoTracking().Select(c => new { c.Id, c.Slug, c.Name }).ToListAsync(cancellationToken);
        var titles = rows.Select(r => r.Title.ToLowerInvariant()).Distinct().ToList();
        var existingTitles = (await db.Set<Product>().Where(p => titles.Contains(p.Title.ToLower())).Select(p => p.Title.ToLower()).ToListAsync(cancellationToken)).ToHashSet();

        foreach (var row in rows)
        {
            if (row.Title.Length is 0 or > ProductInput.MaxTitle)
            {
                row.Errors.Add($"Title is 1 to {ProductInput.MaxTitle} characters.");
            }

            if (row.Colour.Length is 0 or > 40)
            {
                row.Errors.Add("Colour is 1 to 40 characters.");
            }

            var price = Rupees(row.Get("price"));
            if (price is not { } p || p <= 0 || p > VariantMatrix.MaxPriceMinor)
            {
                row.Errors.Add("Price is an amount in rupees, e.g. 1299 or 1299.50.");
            }
            else
            {
                row.Price = p;
                var compareText = row.Get("compare_at");
                if (compareText.Length > 0)
                {
                    var compare = Rupees(compareText);
                    if (compare is null || compare < p)
                    {
                        row.Errors.Add("compare_at is an amount in rupees, not below the price.");
                    }

                    row.CompareAt = compare;
                }
            }

            if (!int.TryParse(row.Get("stock"), NumberStyles.None, CultureInfo.InvariantCulture, out var onHand) || onHand > VariantMatrix.MaxOnHand)
            {
                row.Errors.Add($"Stock is a whole number from 0 to {VariantMatrix.MaxOnHand}.");
            }
            else
            {
                row.Stock = onHand;
            }

            var sku = row.Get("sku").ToUpperInvariant();
            if (sku.Length > 0)
            {
                if (!SkuPattern().IsMatch(sku))
                {
                    row.Errors.Add("SKU is 3 to 64 capital letters, digits and hyphens.");
                }

                row.Sku = sku;
            }

            var hex = row.Get("colour_hex");
            if (hex.Length > 0 && !Hex().IsMatch(hex))
            {
                row.Errors.Add("colour_hex looks like #1F2A44.");
            }
        }

        // SKUs: unique in the file and not used by another product.
        var givenSkus = rows.Where(r => r.Sku is not null).Select(r => r.Sku!).ToList();
        var takenSkus = (await db.Set<Variant>().Where(v => givenSkus.Contains(v.Sku)).Select(v => v.Sku).ToListAsync(cancellationToken)).ToHashSet();
        foreach (var row in rows.Where(r => r.Sku is not null))
        {
            if (takenSkus.Contains(row.Sku!))
            {
                row.Errors.Add("Another product already uses this SKU.");
            }
            else if (givenSkus.Count(s => s == row.Sku) > 1)
            {
                row.Errors.Add("This SKU appears more than once in the file.");
            }
        }

        var plans = new List<PlannedProduct>();
        foreach (var group in rows.Where(r => r.Title.Length > 0).GroupBy(r => r.Title.ToLowerInvariant()))
        {
            var productRows = group.ToList();
            var first = productRows[0];
            void ProductError(string message) => productRows.ForEach(r => r.Errors.Add(message));

            var categoryText = first.Get("category");
            var category = categories.FirstOrDefault(c => string.Equals(c.Slug, categoryText, StringComparison.OrdinalIgnoreCase) || string.Equals(c.Name, categoryText, StringComparison.OrdinalIgnoreCase));
            if (category is null)
            {
                ProductError($"Unknown category \"{categoryText}\" (use a category's name or slug).");
            }

            if (productRows.Any(r => !string.Equals(r.Get("category"), categoryText, StringComparison.OrdinalIgnoreCase)))
            {
                ProductError("Every row of a product needs the same category.");
            }

            var typeText = first.Get("product_type").ToLowerInvariant();
            var type = typeText.Length > 0
                ? types.FirstOrDefault(t => t.Slug == typeText)
                : category is null ? null : types.FirstOrDefault(t => t.Slug == category.Slug) ?? types.FirstOrDefault(t => t.Slug + "s" == category.Slug);
            if (type is null)
            {
                ProductError(typeText.Length > 0
                    ? $"Unknown product type \"{typeText}\"."
                    : "Add a product_type column: the type cannot be told from the category.");
            }

            if (productRows.Any(r => !string.Equals(r.Get("product_type"), first.Get("product_type"), StringComparison.OrdinalIgnoreCase)))
            {
                ProductError("Every row of a product needs the same product_type.");
            }

            if (existingTitles.Contains(group.Key))
            {
                ProductError("A product with this title already exists.");
            }

            if (type is null || category is null)
            {
                continue;
            }

            // Sizes, and each colour × size once.
            foreach (var row in productRows)
            {
                var index = Array.FindIndex(type.Sizes, s => string.Equals(s, row.Get("size"), StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    row.Errors.Add($"{type.Name} sizes are {string.Join(", ", type.Sizes)}.");
                    continue;
                }

                row.Size = type.Sizes[index];
                row.SizeSort = index;
                if (productRows.TakeWhile(r => r != row).Any(r => r.Size == row.Size && string.Equals(r.Colour, row.Colour, StringComparison.OrdinalIgnoreCase)))
                {
                    row.Errors.Add($"{row.Colour} {row.Size} is listed twice.");
                }
            }

            // Attributes: the first value given for each field; a different value later is a mistake.
            var attributes = new Dictionary<string, string>();
            foreach (var row in productRows)
            {
                foreach (var key in attributeKeys.Where(k => row.Get(k).Length > 0))
                {
                    if (!attributes.TryAdd(key, row.Get(key)) && attributes[key] != row.Get(key))
                    {
                        row.Errors.Add($"{key} is \"{attributes[key]}\" on an earlier row of this product.");
                    }
                }
            }

            var tags = first.Get("tags").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var description = first.Get("description");
            var details = ProductInput.Check(
                new ProductDetailsInput(first.Title, null, description.Length > 0 ? description : null, type.Slug, null, [category.Id],
                    JsonSerializer.SerializeToElement(attributes), null, null, tags, null, null, null),
                ProductInput.ParseSchema(type.AttributeSchemaJson), out var detailErrors);
            foreach (var (field, messages) in detailErrors)
            {
                ProductError($"{field.Replace("attributes.", "", StringComparison.Ordinal)}: {string.Join(" ", messages)}");
            }

            var hexes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in productRows)
            {
                var hex = row.Get("colour_hex");
                if (!hexes.ContainsKey(row.Colour))
                {
                    hexes[row.Colour] = Hex().IsMatch(hex) ? hex.ToUpperInvariant() : ColourHex.GetValueOrDefault(row.Colour, FallbackHex);
                }
            }

            if (details is not null)
            {
                plans.Add(new PlannedProduct(first.Title, type, category.Id, details, productRows, hexes));
            }
        }

        return plans;
    }

    private async Task<List<Guid>> CreateAsync(Guid actorId, List<PlannedProduct> plans, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var slugs = new HashSet<string>();
        var created = new List<(Product Product, Guid CategoryId, List<(Variant Variant, int Stock)> Variants)>();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var plan in plans)
        {
            var product = new Product
            {
                Id = Guid.CreateVersion7(),
                Slug = await UniqueSlugAsync(plan.Title, slugs, cancellationToken),
                Title = plan.Details.Title,
                ProductType = plan.Type.Slug,
                HsnCode = plan.Type.HsnCode,
                Status = ProductStatus.Draft,
                CreatedAt = now,
                UpdatedAt = now,
            };
            ProductAdmin.Apply(product, plan.Details);
            db.Add(product);
            db.Add(new ProductCategory { ProductId = product.Id, CategoryId = plan.CategoryId });

            var colours = new Dictionary<string, Colour>(StringComparer.OrdinalIgnoreCase);
            var variants = new List<(Variant, int)>();
            foreach (var row in plan.Rows)
            {
                if (!colours.TryGetValue(row.Colour, out var colour))
                {
                    colour = new Colour { Id = Guid.CreateVersion7(), ProductId = product.Id, Name = row.Colour, SwatchHex = plan.ColourHexes[row.Colour], SortOrder = colours.Count };
                    colours[row.Colour] = colour;
                    db.Add(colour);
                }

                var variant = new Variant
                {
                    Id = Guid.CreateVersion7(),
                    ProductId = product.Id,
                    ColourId = colour.Id,
                    Size = row.Size,
                    SizeSort = row.SizeSort,
                    Sku = row.Sku ?? VariantMatrix.DefaultSku(product.Id, colour.Name, row.Size),
                    PriceMinor = row.Price,
                    CompareAtMinor = row.CompareAt,
                    IsActive = true,
                    WeightGrams = VariantMatrix.DefaultWeightGrams,
                };
                db.Add(variant);
                variants.Add((variant, row.Stock));
            }

            created.Add((product, plan.CategoryId, variants));
        }

        await db.SaveChangesAsync(cancellationToken);
        foreach (var (product, categoryId, variants) in created)
        {
            foreach (var (variant, onHand) in variants.Where(v => v.Stock > 0))
            {
                await stock.SetOnHandAsync(variant.Id, onHand, "csv_import", product.Id, cancellationToken);
            }

            audit.Record(ProductAdmin.Actor(actorId), "product.created", "product", product.Id.ToString(),
                after: new { source = "csv_import", snapshot = ProductAdmin.Snapshot(product, [categoryId]), variants = variants.Count });
            outbox.Enqueue(ProductChangedHandler.Type, new { productId = product.Id });
        }

        audit.Record(ProductAdmin.Actor(actorId), "products.imported", "product", null, after: new { products = created.Count, variants = created.Sum(c => c.Variants.Count) });
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return [.. created.Select(c => c.Product.Id)];
    }

    private async Task<string> UniqueSlugAsync(string title, HashSet<string> batch, CancellationToken cancellationToken)
    {
        var baseSlug = Slugs.From(title);
        if (baseSlug.Length == 0)
        {
            baseSlug = "product-" + Guid.NewGuid().ToString("N")[..8];
        }

        var taken = (await db.Set<Product>().Where(p => p.Slug == baseSlug || p.Slug.StartsWith(baseSlug + "-")).Select(p => p.Slug).ToListAsync(cancellationToken)).ToHashSet();
        taken.UnionWith(batch);
        var slug = baseSlug;
        for (var n = 2; taken.Contains(slug); n++)
        {
            slug = $"{baseSlug}-{n}";
        }

        batch.Add(slug);
        return slug;
    }

    /// <summary>"1299", "1,299.50" or "₹1299" → paise; null when it is not an amount with at most two decimals.</summary>
    private static long? Rupees(string text)
    {
        var clean = text.Replace("₹", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal).Trim();
        return decimal.TryParse(clean, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rupees) && decimal.Round(rupees, 2) == rupees
            ? (long)(rupees * 100)
            : null;
    }
}

/// <summary>A small RFC 4180 reader: commas, quoted fields with "" for a quote and line breaks inside quotes.</summary>
public static class Csv
{
    public sealed record Record(int Line, string[] Cells);

    public static List<Record> Parse(string text)
    {
        var records = new List<Record>();
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        var line = 1;
        var recordLine = 1;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    line += c == '\n' ? 1 : 0;
                    cell.Append(c);
                }

                continue;
            }

            switch (c)
            {
                case '"' when cell.Length == 0:
                    quoted = true;
                    break;
                case ',':
                    cells.Add(cell.ToString());
                    cell.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    cells.Add(cell.ToString());
                    cell.Clear();
                    records.Add(new Record(recordLine, [.. cells]));
                    cells.Clear();
                    line++;
                    recordLine = line;
                    break;
                default:
                    cell.Append(c);
                    break;
            }
        }

        if (cell.Length > 0 || cells.Count > 0)
        {
            cells.Add(cell.ToString());
            records.Add(new Record(recordLine, [.. cells]));
        }

        return records;
    }
}
