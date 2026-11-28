using Microsoft.EntityFrameworkCore;
using StyleStore.Catalog.Domain;
using StyleStore.Catalog.Infrastructure;
using StyleStore.Persistence;

namespace StyleStore.Catalog.Admin;

public sealed record AdminBrand(Guid Id, string Name, string Slug, string? Story, int ProductCount);

public sealed record BrandInput(string? Name, string? Slug, string? Story);

/// <summary>Brands: name, slug and a short story. A brand in use cannot be deleted; a change refreshes its products' pages.</summary>
public sealed class BrandAdmin(CommerceDbContext db, IOutbox outbox, IAuditLog audit)
{
    public const int MaxStoryLength = 2000;

    public async Task<IReadOnlyList<AdminBrand>> ListAsync(CancellationToken cancellationToken = default) =>
        await db.Set<Brand>().AsNoTracking().OrderBy(b => b.Name)
            .Select(b => new AdminBrand(b.Id, b.Name, b.Slug, b.Story, db.Set<Product>().Count(p => p.BrandId == b.Id && p.Status != ProductStatus.Archived)))
            .ToListAsync(cancellationToken);

    public async Task<AdminResult<AdminBrand>> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        (await ListAsync(cancellationToken)).FirstOrDefault(b => b.Id == id) is { } brand ? AdminResult<AdminBrand>.Ok(brand) : AdminResult<AdminBrand>.NotFound();

    public async Task<AdminResult<AdminBrand>> CreateAsync(Guid actorId, BrandInput? input, CancellationToken cancellationToken = default)
    {
        var (name, slug, story, errors) = await CheckAsync(input, null, cancellationToken);
        if (errors.Count > 0)
        {
            return AdminResult<AdminBrand>.Invalid(errors);
        }

        var brand = new Brand { Id = Guid.CreateVersion7(), Name = name, Slug = slug, Story = story };
        db.Add(brand);
        audit.Record(ProductAdmin.Actor(actorId), "brand.created", "brand", brand.Id.ToString(), after: new { name, slug, story });
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<AdminBrand>.Created((await GetAsync(brand.Id, cancellationToken)).Value!);
    }

    public async Task<AdminResult<AdminBrand>> UpdateAsync(Guid actorId, Guid id, BrandInput? input, CancellationToken cancellationToken = default)
    {
        var brand = await db.Set<Brand>().FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
        if (brand is null)
        {
            return AdminResult<AdminBrand>.NotFound();
        }

        var (name, slug, story, errors) = await CheckAsync(input, id, cancellationToken);
        if (errors.Count > 0)
        {
            return AdminResult<AdminBrand>.Invalid(errors);
        }

        var before = new { brand.Name, brand.Slug, brand.Story };
        (brand.Name, brand.Slug, brand.Story) = (name, slug, story);
        audit.Record(ProductAdmin.Actor(actorId), "brand.updated", "brand", id.ToString(), before, new { name, slug, story });
        foreach (var productId in await db.Set<Product>().Where(p => p.BrandId == id).Select(p => p.Id).ToListAsync(cancellationToken))
        {
            outbox.Enqueue(ProductChangedHandler.Type, new { productId });
        }

        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<AdminResult<bool>> DeleteAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default)
    {
        var brand = await db.Set<Brand>().FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
        if (brand is null)
        {
            return AdminResult<bool>.NotFound();
        }

        var used = await db.Set<Product>().CountAsync(p => p.BrandId == id, cancellationToken);
        if (used > 0)
        {
            return AdminResult<bool>.Invalid("brand", $"{used} products use this brand. Change them first.");
        }

        db.Remove(brand);
        audit.Record(ProductAdmin.Actor(actorId), "brand.deleted", "brand", id.ToString(), new { brand.Name, brand.Slug });
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<bool>.Ok(true);
    }

    private async Task<(string Name, string Slug, string? Story, Dictionary<string, string[]> Errors)> CheckAsync(BrandInput? input, Guid? id, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var name = input?.Name?.Trim() ?? "";
        if (name.Length is 0 or > 80)
        {
            errors["name"] = ["A name of 1 to 80 characters."];
        }

        var slug = string.IsNullOrWhiteSpace(input?.Slug) ? Slugs.From(name) : input.Slug.Trim();
        if (!Slugs.IsValid(slug))
        {
            errors["slug"] = ["Lower-case letters, digits and single hyphens."];
        }
        else if (await db.Set<Brand>().AnyAsync(b => b.Slug == slug && b.Id != id, cancellationToken))
        {
            errors["slug"] = [$"Another brand already uses \"{slug}\"."];
        }

        var story = string.IsNullOrWhiteSpace(input?.Story) ? null : input.Story.Trim();
        if (story is { Length: > MaxStoryLength })
        {
            errors["story"] = [$"At most {MaxStoryLength} characters."];
        }

        return (name, slug, story, errors);
    }
}
