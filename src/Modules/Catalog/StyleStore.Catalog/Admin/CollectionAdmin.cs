using Microsoft.EntityFrameworkCore;
using StyleStore.Catalog.Domain;
using StyleStore.Catalog.Infrastructure;
using StyleStore.Persistence;

namespace StyleStore.Catalog.Admin;

public sealed record AdminCollectionRow(Guid Id, string Slug, string Title, bool IsManual, int ProductCount);

public sealed record AdminCollectionProduct(Guid Id, string Title, string Slug, string Status, int Position);

public sealed record AdminCollection(
    Guid Id, string Slug, string Title, bool IsManual, CollectionRuleSet? Rules, int ProductCount, IReadOnlyList<AdminCollectionProduct> Products);

/// <summary>
/// isManual true: productIds is the list in display order (left out on PUT keeps the current list). isManual false: rules
/// decide, and the list is worked out from them.
/// </summary>
public sealed record CollectionInput(string? Title, string? Slug, bool? IsManual, Guid[]? ProductIds, CollectionRulesInput? Rules);

/// <summary>
/// Collections (build plan 7.5): a hand-picked list of products, or rules (tag, category, price range, new in the last N
/// days) whose matches are written to collection_products at once and kept up to date by the RefreshCollections job.
/// </summary>
public sealed class CollectionAdmin(CommerceDbContext db, CollectionMaterialiser materialiser, IOutbox outbox, IAuditLog audit)
{
    public const int MaxProducts = 500;
    public const int MaxTitleLength = 80;

    public async Task<IReadOnlyList<AdminCollectionRow>> ListAsync(CancellationToken cancellationToken = default) =>
        await db.Set<Collection>().AsNoTracking().OrderBy(c => c.Title)
            .Select(c => new AdminCollectionRow(c.Id, c.Slug, c.Title, c.IsManual, db.Set<CollectionProduct>().Count(cp => cp.CollectionId == c.Id)))
            .ToListAsync(cancellationToken);

    public async Task<AdminResult<AdminCollection>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var collection = await db.Set<Collection>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (collection is null)
        {
            return AdminResult<AdminCollection>.NotFound();
        }

        var products = await db.Set<CollectionProduct>().AsNoTracking().Where(cp => cp.CollectionId == id).OrderBy(cp => cp.Position)
            .Select(cp => new { cp.ProductId, cp.Product!.Title, cp.Product.Slug, cp.Product.Status, cp.Position })
            .ToListAsync(cancellationToken);
        return AdminResult<AdminCollection>.Ok(new AdminCollection(
            collection.Id, collection.Slug, collection.Title, collection.IsManual, collection.IsManual ? null : CollectionRuleSet.FromJson(collection.RulesJson),
            products.Count,
            [.. products.Take(MaxProducts).Select(p => new AdminCollectionProduct(p.ProductId, p.Title, p.Slug, p.Status.ToString().ToLowerInvariant(), p.Position))]));
    }

    public async Task<AdminResult<AdminCollection>> CreateAsync(Guid actorId, CollectionInput? input, CancellationToken cancellationToken = default)
    {
        var (checkedInput, errors) = await CheckAsync(input, null, cancellationToken);
        if (checkedInput is null)
        {
            return AdminResult<AdminCollection>.Invalid(errors);
        }

        var collection = new Collection { Id = Guid.CreateVersion7(), Title = checkedInput.Title, Slug = checkedInput.Slug };
        db.Add(collection);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await ApplyAsync(collection, checkedInput, cancellationToken);
        audit.Record(ProductAdmin.Actor(actorId), "collection.created", "collection", collection.Id.ToString(), after: Snapshot(collection, checkedInput.ProductIds));
        outbox.Enqueue(CatalogStructureChangedHandler.Type, new { what = "collection" });
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return AdminResult<AdminCollection>.Created((await GetAsync(collection.Id, cancellationToken)).Value!);
    }

    public async Task<AdminResult<AdminCollection>> UpdateAsync(Guid actorId, Guid id, CollectionInput? input, CancellationToken cancellationToken = default)
    {
        var collection = await db.Set<Collection>().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (collection is null)
        {
            return AdminResult<AdminCollection>.NotFound();
        }

        var (checkedInput, errors) = await CheckAsync(input, id, cancellationToken);
        if (checkedInput is null)
        {
            return AdminResult<AdminCollection>.Invalid(errors);
        }

        var current = await db.Set<CollectionProduct>().Where(cp => cp.CollectionId == id).OrderBy(cp => cp.Position).Select(cp => cp.ProductId).ToArrayAsync(cancellationToken);
        var before = Snapshot(collection, current);
        collection.Title = checkedInput.Title;
        collection.Slug = checkedInput.Slug;

        // Switching to (or staying) manual without a list keeps the products it has now, in the same order.
        var list = checkedInput with { ProductIds = checkedInput.IsManual ? checkedInput.ProductIds ?? current : null };
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await ApplyAsync(collection, list, cancellationToken);
        audit.Record(ProductAdmin.Actor(actorId), "collection.updated", "collection", id.ToString(), before, Snapshot(collection, list.ProductIds));
        outbox.Enqueue(CatalogStructureChangedHandler.Type, new { what = "collection" });
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<AdminResult<bool>> DeleteAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default)
    {
        var collection = await db.Set<Collection>().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (collection is null)
        {
            return AdminResult<bool>.NotFound();
        }

        if (await ContentReferences.PagesUsingAsync(db, id, cancellationToken) is { Count: > 0 } pages)
        {
            return AdminResult<bool>.Invalid("collection", $"Used on {ContentReferences.Describe(pages)}. Remove it there first.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Set<CollectionProduct>().Where(cp => cp.CollectionId == id).ExecuteDeleteAsync(cancellationToken);
        db.Remove(collection);
        audit.Record(ProductAdmin.Actor(actorId), "collection.deleted", "collection", id.ToString(), new { collection.Title, collection.Slug, collection.IsManual, rules = collection.RulesJson });
        outbox.Enqueue(CatalogStructureChangedHandler.Type, new { what = "collection" });
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return AdminResult<bool>.Ok(true);
    }

    private sealed record CheckedCollection(string Title, string Slug, bool IsManual, Guid[]? ProductIds, CollectionRuleSet? Rules);

    private async Task<(CheckedCollection? Value, Dictionary<string, string[]> Errors)> CheckAsync(CollectionInput? input, Guid? id, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var title = input?.Title?.Trim() ?? "";
        if (title.Length is 0 or > MaxTitleLength)
        {
            errors["title"] = [$"A title of 1 to {MaxTitleLength} characters."];
        }

        var slug = string.IsNullOrWhiteSpace(input?.Slug) ? Slugs.From(title) : input.Slug.Trim();
        if (!Slugs.IsValid(slug))
        {
            errors["slug"] = ["Lower-case letters, digits and single hyphens, e.g. \"new-drops\"."];
        }
        else if (await CatalogSlugs.TakenAsync(db, slug, id, cancellationToken) is { } owner)
        {
            errors["slug"] = [$"\"{slug}\" is already used by {owner}."];
        }

        var manual = input?.IsManual ?? true;
        CollectionRuleSet? rules = null;
        Guid[]? productIds = null;
        if (manual)
        {
            if (input?.Rules is not null)
            {
                errors["rules"] = ["A hand-picked collection has no rules; set isManual to false to use rules."];
            }

            if (input?.ProductIds is { } ids)
            {
                productIds = [.. ids.Distinct()];
                if (productIds.Length > MaxProducts)
                {
                    errors["productIds"] = [$"Up to {MaxProducts} products."];
                }
                else
                {
                    var known = await db.Set<Product>().Where(p => productIds.Contains(p.Id) && p.Status != ProductStatus.Archived).Select(p => p.Id).ToListAsync(cancellationToken);
                    if (known.Count != productIds.Length)
                    {
                        errors["productIds"] = [$"{productIds.Length - known.Count} of the products do not exist or are archived."];
                    }
                }
            }
        }
        else
        {
            if (input?.ProductIds is not null)
            {
                errors["productIds"] = ["An automatic collection's products come from its rules."];
            }

            rules = CollectionRules.Check(input?.Rules, errors);
            if (rules is not null && rules.CategoryIds.Length > 0)
            {
                var known = await db.Set<Category>().CountAsync(c => rules.CategoryIds.Contains(c.Id), cancellationToken);
                if (known != rules.CategoryIds.Length)
                {
                    errors["rules.categoryIds"] = ["Unknown category."];
                }
            }
        }

        return errors.Count > 0 ? (null, errors) : (new CheckedCollection(title, slug, manual, productIds, rules), errors);
    }

    /// <summary>Writes the manual list, or the rules and what they match. Expects an open transaction.</summary>
    private async Task ApplyAsync(Collection collection, CheckedCollection input, CancellationToken cancellationToken)
    {
        collection.IsManual = input.IsManual;
        collection.RulesJson = input.Rules?.ToJson();
        await db.SaveChangesAsync(cancellationToken);
        if (input.Rules is { } rules)
        {
            await materialiser.MaterialiseAsync(collection.Id, rules, cancellationToken);
            return;
        }

        if (input.ProductIds is { } ids)
        {
            await db.Set<CollectionProduct>().Where(cp => cp.CollectionId == collection.Id).ExecuteDeleteAsync(cancellationToken);
            db.AddRange(ids.Select((productId, i) => new CollectionProduct { CollectionId = collection.Id, ProductId = productId, Position = i + 1 }));
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private static object Snapshot(Collection collection, Guid[]? productIds) =>
        new { collection.Title, collection.Slug, collection.IsManual, rules = collection.RulesJson, productIds };
}
