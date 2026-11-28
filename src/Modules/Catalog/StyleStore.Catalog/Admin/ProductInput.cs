using System.Text.Json;
using System.Text.RegularExpressions;

namespace StyleStore.Catalog.Admin;

/// <summary>The Details tab of the product editor (build plan 7.2). Create and update both send the whole set.</summary>
public sealed record ProductDetailsInput(
    string? Title,
    string? Slug,
    string? Description,
    string? ProductType,
    Guid? BrandId,
    Guid[]? CategoryIds,
    JsonElement? Attributes,
    string? ModelInfo,
    Guid? SizeChartId,
    string[]? Tags,
    string? SeoTitle,
    string? SeoDescription,
    string? HsnCode);

/// <summary>The checked and tidied version of <see cref="ProductDetailsInput"/>.</summary>
public sealed record CheckedProductDetails(
    string Title,
    string? Slug,
    string Description,
    string ProductType,
    Guid? BrandId,
    Guid[] CategoryIds,
    Dictionary<string, string> Attributes,
    string? ModelInfo,
    Guid? SizeChartId,
    string[] Tags,
    string? SeoTitle,
    string? SeoDescription,
    string? HsnCode);

/// <summary>One field of a product type's attribute form (see ProductType.AttributeSchemaJson).</summary>
public sealed record AttributeField(string Key, string Label, string Type, string[] Options, bool Required);

/// <summary>Checks what the editor sent. Field names in errors match the request's JSON names.</summary>
public static partial class ProductInput
{
    public const int MaxTitle = 200;
    public const int MaxDescription = 20_000;
    public const int MaxModelInfo = 200;
    public const int MaxTags = 20;
    public const int MaxSeoTitle = 120;
    public const int MaxSeoDescription = 320;
    public const int MaxAttributeText = 200;

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"^\d{4,8}$")]
    private static partial Regex HsnPattern();

    public static IReadOnlyList<AttributeField> ParseSchema(string schemaJson)
    {
        using var doc = JsonDocument.Parse(schemaJson);
        if (!doc.RootElement.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return fields.EnumerateArray().Select(f => new AttributeField(
            f.GetProperty("key").GetString()!,
            f.TryGetProperty("label", out var label) ? label.GetString() ?? "" : "",
            f.TryGetProperty("type", out var type) ? type.GetString() ?? "text" : "text",
            f.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array ? [.. options.EnumerateArray().Select(o => o.GetString() ?? "")] : [],
            f.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.True)).ToList();
    }

    /// <summary>
    /// Returns tidy details, or null with <paramref name="errors"/> filled. <paramref name="schema"/> is the product type's
    /// form, or null when the type does not exist (then "productType" is reported).
    /// </summary>
    public static CheckedProductDetails? Check(ProductDetailsInput? input, IReadOnlyList<AttributeField>? schema, out Dictionary<string, string[]> errors)
    {
        errors = [];
        if (input is null)
        {
            errors["body"] = ["Send the product details."];
            return null;
        }

        var title = (input.Title ?? "").Trim();
        if (title.Length is 0 or > MaxTitle)
        {
            errors["title"] = [$"Title is required, at most {MaxTitle} characters."];
        }

        var slug = string.IsNullOrWhiteSpace(input.Slug) ? null : input.Slug.Trim().ToLowerInvariant();
        if (slug is not null && !Slugs.IsValid(slug))
        {
            errors["slug"] = ["Use lower-case letters, digits and single hyphens, e.g. oxford-shirt."];
        }

        var description = (input.Description ?? "").Trim();
        if (description.Length > MaxDescription)
        {
            errors["description"] = [$"At most {MaxDescription} characters."];
        }

        var productType = (input.ProductType ?? "").Trim().ToLowerInvariant();
        if (productType.Length == 0 || schema is null)
        {
            errors["productType"] = ["Choose a product type."];
        }

        var modelInfo = Optional(input.ModelInfo);
        if (modelInfo?.Length > MaxModelInfo)
        {
            errors["modelInfo"] = [$"At most {MaxModelInfo} characters."];
        }

        var tags = (input.Tags ?? []).Select(t => (t ?? "").Trim().ToLowerInvariant()).Where(t => t.Length > 0).Distinct().ToArray();
        if (tags.Length > MaxTags || tags.Any(t => t.Length > 40 || !TagPattern().IsMatch(t)))
        {
            errors["tags"] = [$"Up to {MaxTags} tags of lower-case letters, digits and hyphens (e.g. linen, summer-sale)."];
        }

        var seoTitle = Optional(input.SeoTitle);
        if (seoTitle?.Length > MaxSeoTitle)
        {
            errors["seoTitle"] = [$"At most {MaxSeoTitle} characters."];
        }

        var seoDescription = Optional(input.SeoDescription);
        if (seoDescription?.Length > MaxSeoDescription)
        {
            errors["seoDescription"] = [$"At most {MaxSeoDescription} characters."];
        }

        var hsn = Optional(input.HsnCode);
        if (hsn is not null && !HsnPattern().IsMatch(hsn))
        {
            errors["hsnCode"] = ["HSN code is 4 to 8 digits."];
        }

        var categoryIds = (input.CategoryIds ?? []).Distinct().ToArray();
        if (categoryIds.Length > 10)
        {
            errors["categoryIds"] = ["At most 10 categories."];
        }

        var attributes = schema is null ? [] : CheckAttributes(input.Attributes, schema, errors);
        return errors.Count > 0
            ? null
            : new CheckedProductDetails(title, slug, description, productType, input.BrandId, categoryIds, attributes, modelInfo, input.SizeChartId, tags, seoTitle, seoDescription, hsn);
    }

    private static Dictionary<string, string> CheckAttributes(JsonElement? input, IReadOnlyList<AttributeField> schema, Dictionary<string, string[]> errors)
    {
        var values = new Dictionary<string, string>();
        if (input is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined } element)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                errors["attributes"] = ["attributes is an object of field values."];
                return values;
            }

            foreach (var property in element.EnumerateObject())
            {
                var field = schema.FirstOrDefault(f => f.Key == property.Name);
                if (field is null)
                {
                    errors[$"attributes.{property.Name}"] = ["This product type has no such attribute."];
                    continue;
                }

                var text = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString()!.Trim() : null;
                if (text is null)
                {
                    errors[$"attributes.{property.Name}"] = ["Attribute values are text."];
                }
                else if (text.Length == 0)
                {
                    // empty means "not set"
                }
                else if (field.Type == "select" && !field.Options.Contains(text))
                {
                    errors[$"attributes.{property.Name}"] = [$"{field.Label} must be one of: {string.Join(", ", field.Options)}."];
                }
                else if (text.Length > MaxAttributeText)
                {
                    errors[$"attributes.{property.Name}"] = [$"At most {MaxAttributeText} characters."];
                }
                else
                {
                    values[field.Key] = text;
                }
            }
        }

        foreach (var field in schema.Where(f => f.Required && !values.ContainsKey(f.Key) && !errors.ContainsKey($"attributes.{f.Key}")))
        {
            errors[$"attributes.{field.Key}"] = [$"{field.Label} is required."];
        }

        return values;
    }

    private static string? Optional(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
