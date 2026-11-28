using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using StyleStore.Catalog.Domain;
using StyleStore.Persistence;

namespace StyleStore.Catalog.Admin;

public sealed record AdminProductType(
    Guid Id, string Slug, string Name, JsonElement AttributeSchema, string[] Sizes, bool RequiresSizeChart, string HsnCode, int SortOrder, int ProductCount);

/// <summary>attributeSchema: {"fields":[{"key":"fit","label":"Fit","type":"select","options":["Slim","Regular"],"required":true}]}.</summary>
public sealed record ProductTypeInput(
    string? Slug, string? Name, JsonElement? AttributeSchema, string[]? Sizes, bool? RequiresSizeChart, string? HsnCode, int? SortOrder);

/// <summary>
/// Product types (build plan 7.2): the attribute form, sizes, size-chart rule and default HSN of each kind of garment.
/// Products refer to a type by slug, so the slug of a type in use cannot change and such a type cannot be deleted.
/// Existing products keep their attributes when the form changes; they are checked against the new form when next saved.
/// </summary>
public sealed partial class ProductTypeAdmin(CommerceDbContext db, IAuditLog audit)
{
    public const int MaxFields = 20;
    public const int MaxOptions = 30;
    public const int MaxSizes = 20;

    [GeneratedRegex("^[a-z][a-z0-9_]{0,29}$")]
    private static partial Regex FieldKey();

    [GeneratedRegex(@"^\d{4,8}$")]
    private static partial Regex Hsn();

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<AdminProductType>> ListAsync(CancellationToken cancellationToken = default)
    {
        var rows = await db.Set<ProductType>().AsNoTracking().OrderBy(t => t.SortOrder).ThenBy(t => t.Name)
            .Select(t => new { Type = t, Products = db.Set<Product>().Count(p => p.ProductType == t.Slug) })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new AdminProductType(
            r.Type.Id, r.Type.Slug, r.Type.Name, JsonDocument.Parse(r.Type.AttributeSchemaJson).RootElement.Clone(), r.Type.Sizes, r.Type.RequiresSizeChart,
            r.Type.HsnCode, r.Type.SortOrder, r.Products))];
    }

    public async Task<AdminResult<AdminProductType>> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        (await ListAsync(cancellationToken)).FirstOrDefault(t => t.Id == id) is { } type ? AdminResult<AdminProductType>.Ok(type) : AdminResult<AdminProductType>.NotFound();

    public async Task<AdminResult<AdminProductType>> CreateAsync(Guid actorId, ProductTypeInput? input, CancellationToken cancellationToken = default)
    {
        var (value, errors) = await CheckAsync(input, null, cancellationToken);
        if (value is null)
        {
            return AdminResult<AdminProductType>.Invalid(errors);
        }

        value.Id = Guid.CreateVersion7();
        db.Add(value);
        audit.Record(ProductAdmin.Actor(actorId), "product_type.created", "product_type", value.Id.ToString(), after: Snapshot(value));
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<AdminProductType>.Created((await GetAsync(value.Id, cancellationToken)).Value!);
    }

    public async Task<AdminResult<AdminProductType>> UpdateAsync(Guid actorId, Guid id, ProductTypeInput? input, CancellationToken cancellationToken = default)
    {
        var type = await db.Set<ProductType>().FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (type is null)
        {
            return AdminResult<AdminProductType>.NotFound();
        }

        var (value, errors) = await CheckAsync(input, id, cancellationToken);
        if (value is not null && value.Slug != type.Slug && await db.Set<Product>().AnyAsync(p => p.ProductType == type.Slug, cancellationToken))
        {
            errors["slug"] = ["Products use this type, so its slug cannot change."];
        }

        if (value is null || errors.Count > 0)
        {
            return AdminResult<AdminProductType>.Invalid(errors);
        }

        var before = Snapshot(type);
        type.Slug = value.Slug;
        type.Name = value.Name;
        type.AttributeSchemaJson = value.AttributeSchemaJson;
        type.Sizes = value.Sizes;
        type.RequiresSizeChart = value.RequiresSizeChart;
        type.HsnCode = value.HsnCode;
        type.SortOrder = value.SortOrder;
        audit.Record(ProductAdmin.Actor(actorId), "product_type.updated", "product_type", id.ToString(), before, Snapshot(type));
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<AdminResult<bool>> DeleteAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default)
    {
        var type = await db.Set<ProductType>().FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (type is null)
        {
            return AdminResult<bool>.NotFound();
        }

        var used = await db.Set<Product>().CountAsync(p => p.ProductType == type.Slug, cancellationToken);
        if (used > 0)
        {
            return AdminResult<bool>.Invalid("productType", $"{used} products are of this type. Change them first.");
        }

        db.Remove(type);
        audit.Record(ProductAdmin.Actor(actorId), "product_type.deleted", "product_type", id.ToString(), Snapshot(type));
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<bool>.Ok(true);
    }

    private async Task<(ProductType? Value, Dictionary<string, string[]> Errors)> CheckAsync(ProductTypeInput? input, Guid? id, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var name = input?.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100)
        {
            errors["name"] = ["A name of 1 to 100 characters."];
        }

        var slug = string.IsNullOrWhiteSpace(input?.Slug) ? Slugs.From(name) : input.Slug.Trim();
        if (!Slugs.IsValid(slug) || slug.Length > 50)
        {
            errors["slug"] = ["Up to 50 lower-case letters, digits and single hyphens, e.g. \"polo-shirt\"."];
        }
        else if (await db.Set<ProductType>().AnyAsync(t => t.Slug == slug && t.Id != id, cancellationToken))
        {
            errors["slug"] = [$"Another product type already uses \"{slug}\"."];
        }

        var sizes = (input?.Sizes ?? []).Select(s => (s ?? "").Trim()).ToArray();
        if (sizes.Length is 0 or > MaxSizes || sizes.Any(s => s.Length is 0 or > 10) || sizes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != sizes.Length)
        {
            errors["sizes"] = [$"1 to {MaxSizes} sizes in display order, each 1 to 10 characters and used once."];
        }

        var hsn = input?.HsnCode?.Trim() ?? "";
        if (hsn.Length > 0 && !Hsn().IsMatch(hsn))
        {
            errors["hsnCode"] = ["An HSN code is 4 to 8 digits."];
        }

        var schema = CheckSchema(input?.AttributeSchema, errors);
        return errors.Count > 0
            ? (null, errors)
            : (new ProductType
            {
                Slug = slug,
                Name = name,
                AttributeSchemaJson = schema,
                Sizes = sizes,
                RequiresSizeChart = input?.RequiresSizeChart ?? false,
                HsnCode = hsn,
                SortOrder = input?.SortOrder ?? 0,
            }, errors);
    }

    /// <summary>Checks the attribute form and returns it in the stored shape (see <see cref="ProductInput.ParseSchema"/>).</summary>
    public static string CheckSchema(JsonElement? input, Dictionary<string, string[]> errors)
    {
        if (input is null || input.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return "{\"fields\":[]}";
        }

        if (input.Value.ValueKind != JsonValueKind.Object || !input.Value.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array)
        {
            errors["attributeSchema"] = ["Send {\"fields\": [...]}."];
            return "{}";
        }

        var list = fields.EnumerateArray().ToList();
        if (list.Count > MaxFields)
        {
            errors["attributeSchema"] = [$"At most {MaxFields} fields."];
            return "{}";
        }

        var result = new List<AttributeField>();
        for (var i = 0; i < list.Count; i++)
        {
            var f = list[i];
            var at = $"attributeSchema.fields[{i}]";
            string? Text(string property) => f.ValueKind == JsonValueKind.Object && f.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : null;

            var key = Text("key") ?? "";
            var label = Text("label") ?? "";
            var type = Text("type") ?? "text";
            var options = f.ValueKind == JsonValueKind.Object && f.TryGetProperty("options", out var o) && o.ValueKind == JsonValueKind.Array
                ? o.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()!.Trim() : "").ToArray()
                : [];
            var required = f.ValueKind == JsonValueKind.Object && f.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.True;

            if (!FieldKey().IsMatch(key) || result.Any(x => x.Key == key))
            {
                errors[$"{at}.key"] = ["Keys are lower case with underscores (e.g. \"fit\"), each used once."];
            }

            if (label.Length is 0 or > 50)
            {
                errors[$"{at}.label"] = ["A label of 1 to 50 characters."];
            }

            if (type is not ("text" or "select"))
            {
                errors[$"{at}.type"] = ["The type is \"text\" or \"select\"."];
            }
            else if (type == "select" && (options.Length is 0 or > MaxOptions || options.Any(x => x.Length is 0 or > 50) || options.Distinct().Count() != options.Length))
            {
                errors[$"{at}.options"] = [$"A select needs 1 to {MaxOptions} different options of up to 50 characters."];
            }

            result.Add(new AttributeField(key, label, type, type == "select" ? options : [], required));
        }

        return JsonSerializer.Serialize(new { fields = result }, Json);
    }

    private static object Snapshot(ProductType t) =>
        new { t.Slug, t.Name, attributeSchema = t.AttributeSchemaJson, t.Sizes, t.RequiresSizeChart, t.HsnCode, t.SortOrder };
}
