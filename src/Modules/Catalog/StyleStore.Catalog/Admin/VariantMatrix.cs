using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StyleStore.Catalog.Domain;
using StyleStore.Catalog.Infrastructure;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Catalog.Admin;

public sealed record ColourInput(string? Name, string? SwatchHex, int? SortOrder);

/// <summary>One cell of the colour × size matrix. Blank SKU = keep the current one, or make one from the pattern.</summary>
public sealed record VariantCellInput(
    Guid ColourId, string? Size, string? Sku, long? PriceMinor, long? CompareAtMinor, string? Barcode, bool? IsActive, int? OnHand, int? WeightGrams);

public sealed record VariantMatrixInput(VariantCellInput[]? Variants);

/// <summary>
/// Colours and the colour × size matrix (build plan 7.2, admin API "Colours" and "Variants"). The matrix is saved whole: cells
/// are matched by colour and size, cells that are left out are switched off (not deleted, so history stays), and on-hand
/// changes go through the Inventory module as movements. Every change is audited and emits ProductChanged.
/// </summary>
public sealed partial class VariantMatrix(CommerceDbContext db, IStockWriter stock, IOutbox outbox, IAuditLog audit, IClock clock, ProductAdmin products)
{
    public const long MaxPriceMinor = 10_00_000_00; // ₹10 lakh
    public const int MaxOnHand = 100_000;
    public const int DefaultWeightGrams = 300;

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex Hex();

    [GeneratedRegex("^[A-Z0-9][A-Z0-9-]{2,63}$")]
    private static partial Regex SkuPattern();

    [GeneratedRegex(@"^\d{8,14}$")]
    private static partial Regex BarcodePattern();

    public async Task<AdminResult<AdminProduct>> AddColourAsync(Guid actorId, Guid productId, ColourInput? input, CancellationToken cancellationToken = default)
    {
        if (!await db.Set<Product>().AnyAsync(p => p.Id == productId, cancellationToken))
        {
            return AdminResult<AdminProduct>.NotFound();
        }

        var (name, hex, errors) = await CheckColourAsync(productId, null, input, cancellationToken);
        if (errors.Count > 0)
        {
            return AdminResult<AdminProduct>.Invalid(errors);
        }

        var order = input!.SortOrder ?? (await db.Set<Colour>().Where(c => c.ProductId == productId).MaxAsync(c => (int?)c.SortOrder, cancellationToken) ?? -1) + 1;
        var colour = new Colour { Id = Guid.CreateVersion7(), ProductId = productId, Name = name!, SwatchHex = hex!, SortOrder = order };
        db.Add(colour);
        await TouchAsync(productId, cancellationToken);
        audit.Record(ProductAdmin.Actor(actorId), "colour.added", "product", productId.ToString(), after: new { colour.Id, colour.Name, colour.SwatchHex });
        outbox.Enqueue(ProductChangedHandler.Type, new { productId });
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<AdminProduct>.Created((await products.GetAsync(productId, cancellationToken))!);
    }

    public async Task<AdminResult<AdminProduct>> UpdateColourAsync(Guid actorId, Guid productId, Guid colourId, ColourInput? input, CancellationToken cancellationToken = default)
    {
        var colour = await db.Set<Colour>().FirstOrDefaultAsync(c => c.Id == colourId && c.ProductId == productId, cancellationToken);
        if (colour is null)
        {
            return AdminResult<AdminProduct>.NotFound();
        }

        var (name, hex, errors) = await CheckColourAsync(productId, colourId, input, cancellationToken);
        if (errors.Count > 0)
        {
            return AdminResult<AdminProduct>.Invalid(errors);
        }

        var before = new { colour.Name, colour.SwatchHex, colour.SortOrder };
        colour.Name = name!;
        colour.SwatchHex = hex!;
        colour.SortOrder = input!.SortOrder ?? colour.SortOrder;
        await TouchAsync(productId, cancellationToken);
        audit.Record(ProductAdmin.Actor(actorId), "colour.updated", "product", productId.ToString(), before, new { colour.Name, colour.SwatchHex, colour.SortOrder });
        outbox.Enqueue(ProductChangedHandler.Type, new { productId });
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<AdminProduct>.Ok((await products.GetAsync(productId, cancellationToken))!);
    }

    /// <summary>
    /// Deletes a colour with its sizes and photos. Refused while any of its sizes has stock on hand or reserved: set those
    /// sizes to zero or switch them off instead.
    /// </summary>
    public async Task<AdminResult<AdminProduct>> DeleteColourAsync(Guid actorId, Guid productId, Guid colourId, CancellationToken cancellationToken = default)
    {
        var colour = await db.Set<Colour>().FirstOrDefaultAsync(c => c.Id == colourId && c.ProductId == productId, cancellationToken);
        if (colour is null)
        {
            return AdminResult<AdminProduct>.NotFound();
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var variants = await db.Set<Variant>().Where(v => v.ColourId == colourId).ToListAsync(cancellationToken);
        if (!await stock.TryRemoveAsync([.. variants.Select(v => v.Id)], cancellationToken))
        {
            return AdminResult<AdminProduct>.Invalid("colour", "Some sizes of this colour have stock on hand or reserved. Set them to zero or switch them off instead.");
        }

        await db.Set<Media>().Where(m => m.ColourId == colourId && m.Status != MediaStatus.Deleted)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, MediaStatus.Deleted).SetProperty(m => m.ColourId, (Guid?)null), cancellationToken);
        db.RemoveRange(variants);
        db.Remove(colour);
        await TouchAsync(productId, cancellationToken);
        audit.Record(ProductAdmin.Actor(actorId), "colour.deleted", "product", productId.ToString(),
            new { colour.Id, colour.Name, sizes = variants.Select(v => v.Size).ToArray() });
        outbox.Enqueue(ProductChangedHandler.Type, new { productId });
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return AdminResult<AdminProduct>.Ok((await products.GetAsync(productId, cancellationToken))!);
    }

    public async Task<AdminResult<AdminProduct>> SaveMatrixAsync(Guid actorId, Guid productId, VariantMatrixInput? input, CancellationToken cancellationToken = default)
    {
        var product = await db.Set<Product>().FirstOrDefaultAsync(p => p.Id == productId, cancellationToken);
        if (product is null)
        {
            return AdminResult<AdminProduct>.NotFound();
        }

        var type = await db.Set<ProductType>().AsNoTracking().FirstAsync(t => t.Slug == product.ProductType, cancellationToken);
        var colours = await db.Set<Colour>().Where(c => c.ProductId == productId).ToDictionaryAsync(c => c.Id, cancellationToken);
        var existing = await db.Set<Variant>().Where(v => v.ProductId == productId).ToListAsync(cancellationToken);
        var cells = input?.Variants ?? [];
        var errors = new Dictionary<string, string[]>();
        if (cells.Length > 500)
        {
            return AdminResult<AdminProduct>.Invalid("variants", "At most 500 sizes per product.");
        }

        var planned = new List<(VariantCellInput Cell, string Size, int SizeSort, string Sku, string? Barcode, Variant? Current)>();
        for (var i = 0; i < cells.Length; i++)
        {
            var cell = cells[i];
            var at = $"variants[{i}]";
            if (!colours.TryGetValue(cell.ColourId, out var colour))
            {
                errors[$"{at}.colourId"] = ["This colour does not belong to the product."];
                continue;
            }

            var sizeIndex = Array.FindIndex(type.Sizes, s => string.Equals(s, cell.Size?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (sizeIndex < 0)
            {
                errors[$"{at}.size"] = [$"{type.Name} sizes are {string.Join(", ", type.Sizes)}."];
                continue;
            }

            var size = type.Sizes[sizeIndex];
            if (planned.Any(p => p.Cell.ColourId == cell.ColourId && p.Size == size))
            {
                errors[$"{at}.size"] = [$"{colour.Name} {size} is listed twice."];
                continue;
            }

            if (cell.PriceMinor is not { } price || price <= 0 || price > MaxPriceMinor)
            {
                errors[$"{at}.priceMinor"] = ["Price (in paise) must be more than zero."];
            }
            else if (cell.CompareAtMinor is { } compare && compare < price)
            {
                errors[$"{at}.compareAtMinor"] = ["The compare-at price cannot be below the price."];
            }

            if (cell.OnHand is < 0 or > MaxOnHand)
            {
                errors[$"{at}.onHand"] = [$"On hand is 0 to {MaxOnHand}."];
            }

            if (cell.WeightGrams is <= 0 or > 30_000)
            {
                errors[$"{at}.weightGrams"] = ["Weight is 1 to 30,000 grams."];
            }

            var current = existing.FirstOrDefault(v => v.ColourId == cell.ColourId && v.Size == size);
            var sku = string.IsNullOrWhiteSpace(cell.Sku) ? current?.Sku ?? DefaultSku(productId, colour.Name, size) : cell.Sku.Trim().ToUpperInvariant();
            if (!SkuPattern().IsMatch(sku))
            {
                errors[$"{at}.sku"] = ["SKU is 3 to 64 capital letters, digits and hyphens."];
            }
            else if (planned.Any(p => p.Sku == sku))
            {
                errors[$"{at}.sku"] = ["This SKU is used twice in the matrix."];
            }

            var barcode = string.IsNullOrWhiteSpace(cell.Barcode) ? null : cell.Barcode.Trim();
            if (barcode is not null && !BarcodePattern().IsMatch(barcode))
            {
                errors[$"{at}.barcode"] = ["A barcode is 8 to 14 digits."];
            }

            planned.Add((cell, size, sizeIndex, sku, barcode, current));
        }

        var skus = planned.Select(p => p.Sku).ToList();
        var takenSkus = await db.Set<Variant>().Where(v => v.ProductId != productId && skus.Contains(v.Sku)).Select(v => v.Sku).ToListAsync(cancellationToken);
        var barcodes = planned.Where(p => p.Barcode is not null).Select(p => p.Barcode!).ToList();
        var takenBarcodes = await db.Set<Variant>().Where(v => v.ProductId != productId && v.Barcode != null && barcodes.Contains(v.Barcode)).Select(v => v.Barcode!).ToListAsync(cancellationToken);
        for (var i = 0; i < planned.Count; i++)
        {
            var index = Array.IndexOf(cells, planned[i].Cell);
            if (takenSkus.Contains(planned[i].Sku))
            {
                errors[$"variants[{index}].sku"] = ["Another product already uses this SKU."];
            }

            if (planned[i].Barcode is { } code && (takenBarcodes.Contains(code) || planned.Count(p => p.Barcode == code) > 1))
            {
                errors[$"variants[{index}].barcode"] = ["This barcode is already used."];
            }
        }

        if (errors.Count > 0)
        {
            return AdminResult<AdminProduct>.Invalid(errors);
        }

        var before = await products.GetAsync(productId, cancellationToken);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var saved = new List<(Variant Variant, int? OnHand, int Index)>();
        foreach (var (cell, size, sizeSort, sku, barcode, current) in planned)
        {
            var variant = current ?? new Variant { Id = Guid.CreateVersion7(), ProductId = productId, ColourId = cell.ColourId, Size = size, Sku = sku };
            variant.SizeSort = sizeSort;
            variant.Sku = sku;
            variant.Barcode = barcode;
            variant.PriceMinor = cell.PriceMinor!.Value;
            variant.CompareAtMinor = cell.CompareAtMinor;
            variant.IsActive = cell.IsActive ?? true;
            variant.WeightGrams = cell.WeightGrams ?? (current?.WeightGrams is > 0 ? current.WeightGrams : DefaultWeightGrams);
            if (current is null)
            {
                db.Add(variant);
            }

            saved.Add((variant, cell.OnHand ?? (current is null ? 0 : null), Array.IndexOf(cells, cell)));
        }

        foreach (var missing in existing.Where(v => planned.All(p => p.Current != v)))
        {
            missing.IsActive = false;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return AdminResult<AdminProduct>.Invalid("variants", "A SKU or barcode was taken by another product meanwhile. Check and save again.");
        }

        foreach (var (variant, onHand, index) in saved.Where(s => s.OnHand is not null))
        {
            var change = await stock.SetOnHandAsync(variant.Id, onHand!.Value, "admin_set", productId, cancellationToken);
            if (!change.Ok)
            {
                return AdminResult<AdminProduct>.Invalid($"variants[{index}].onHand", $"{change.Reserved} are reserved for checkouts; on hand cannot go below that.");
            }
        }

        product.UpdatedAt = clock.UtcNow;
        var after = await products.GetAsync(productId, cancellationToken);
        audit.Record(ProductAdmin.Actor(actorId), "product.variants_saved", "product", productId.ToString(), Summary(before), Summary(after));
        outbox.Enqueue(ProductChangedHandler.Type, new { productId });
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return AdminResult<AdminProduct>.Ok((await products.GetAsync(productId, cancellationToken))!);
    }

    /// <summary>
    /// SS-{product code}-{COLOUR}-{SIZE}, e.g. SS-7F3A91C2-NAVY-M (the build plan pattern with a short product code). The code is the
    /// last 8 hex digits of the product id: ids are UUIDv7, whose first digits are a timestamp shared by products made in the same
    /// minute, while the last ones are random.
    /// </summary>
    public static string DefaultSku(Guid productId, string colourName, string size)
    {
        var colourCode = new string([.. colourName.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit)]);
        colourCode = colourCode.Length > 10 ? colourCode[..10] : colourCode;
        var sizeCode = new string([.. size.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit)]);
        return $"SS-{productId.ToString("N")[^8..].ToUpperInvariant()}-{colourCode}-{sizeCode}";
    }

    private async Task<(string? Name, string? Hex, Dictionary<string, string[]> Errors)> CheckColourAsync(
        Guid productId, Guid? colourId, ColourInput? input, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var name = input?.Name?.Trim() ?? "";
        if (name.Length is 0 or > 40)
        {
            errors["name"] = ["Colour name is required, at most 40 characters."];
        }
        else if (await db.Set<Colour>().AnyAsync(c => c.ProductId == productId && c.Id != colourId && c.Name.ToLower() == name.ToLower(), cancellationToken))
        {
            errors["name"] = ["This product already has that colour."];
        }

        var hex = input?.SwatchHex?.Trim() ?? "";
        if (!Hex().IsMatch(hex))
        {
            errors["swatchHex"] = ["Swatch colour is a hex value like #1F2A44."];
        }

        if (input?.SortOrder is < 0 or > 1000)
        {
            errors["sortOrder"] = ["Sort order is 0 to 1000."];
        }

        return (name, hex.ToUpperInvariant(), errors);
    }

    private async Task TouchAsync(Guid productId, CancellationToken cancellationToken)
    {
        var product = await db.Set<Product>().FirstAsync(p => p.Id == productId, cancellationToken);
        product.UpdatedAt = clock.UtcNow;
    }

    private static object? Summary(AdminProduct? product) => product?.Variants
        .Select(v => new { colour = product.Colours.FirstOrDefault(c => c.Id == v.ColourId)?.Name, v.Size, v.Sku, v.PriceMinor, v.CompareAtMinor, v.IsActive, v.OnHand })
        .ToArray();
}
