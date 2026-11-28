using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Catalog.Admin;

/// <summary>What the admin sends for an automatic collection. Every kind given must match (AND); within a list any one (OR).</summary>
public sealed record CollectionRulesInput(string[]? Tags, Guid[]? CategoryIds, long? MinPriceMinor, long? MaxPriceMinor, int? NewWithinDays);

/// <summary>
/// The rules of an automatic collection (build plan 7.5: tag, category, price range, "new in last N days"), stored in
/// catalog.collections.rules. A product matches when it is active and: has any of the tags; is in any of the categories or
/// below one; has an active variant priced within the range; and was published within the last N days.
/// </summary>
public sealed record CollectionRuleSet(string[] Tags, Guid[] CategoryIds, long? MinPriceMinor, long? MaxPriceMinor, int? NewWithinDays)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>No rule at all: such a set would match every product, so it is never applied.</summary>
    public bool IsEmpty => Tags.Length == 0 && CategoryIds.Length == 0 && MinPriceMinor is null && MaxPriceMinor is null && NewWithinDays is null;

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The stored rules, or null when they are missing, not in this shape, or empty.</summary>
    public static CollectionRuleSet? FromJson(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            var rules = JsonSerializer.Deserialize<CollectionRuleSet>(json, Json);
            rules = rules is null ? null : rules with { Tags = rules.Tags ?? [], CategoryIds = rules.CategoryIds ?? [] };
            return rules is { IsEmpty: false } ? rules : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public static partial class CollectionRules
{
    public const int MaxTags = 20;
    public const int MaxCategories = 20;
    public const int MaxDays = 365;

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex TagPattern();

    /// <summary>Checks the rules; null (with <paramref name="errors"/> filled under "rules.*") when they are not usable.</summary>
    public static CollectionRuleSet? Check(CollectionRulesInput? input, Dictionary<string, string[]> errors)
    {
        if (input is null)
        {
            errors["rules"] = ["An automatic collection needs rules."];
            return null;
        }

        var tags = (input.Tags ?? []).Select(t => (t ?? "").Trim().ToLowerInvariant()).Where(t => t.Length > 0).Distinct().ToArray();
        if (tags.Length > MaxTags || tags.Any(t => t.Length > 40 || !TagPattern().IsMatch(t)))
        {
            errors["rules.tags"] = [$"Up to {MaxTags} tags of lower-case letters, digits and hyphens."];
        }

        var categories = (input.CategoryIds ?? []).Distinct().ToArray();
        if (categories.Length > MaxCategories)
        {
            errors["rules.categoryIds"] = [$"Up to {MaxCategories} categories."];
        }

        if (input.MinPriceMinor is <= 0 || input.MaxPriceMinor is <= 0)
        {
            errors["rules.minPriceMinor"] = ["Prices are positive amounts in paise."];
        }
        else if (input.MinPriceMinor > input.MaxPriceMinor)
        {
            errors["rules.maxPriceMinor"] = ["The highest price must not be below the lowest."];
        }

        if (input.NewWithinDays is < 1 or > MaxDays)
        {
            errors["rules.newWithinDays"] = [$"\"New in the last N days\" is 1 to {MaxDays} days."];
        }

        if (tags.Length == 0 && categories.Length == 0 && input.MinPriceMinor is null && input.MaxPriceMinor is null && input.NewWithinDays is null)
        {
            errors["rules"] = ["Give at least one rule: tags, categories, a price range or new in the last N days."];
        }

        return errors.Keys.Any(k => k.StartsWith("rules", StringComparison.Ordinal))
            ? null
            : new CollectionRuleSet(tags, categories, input.MinPriceMinor, input.MaxPriceMinor, input.NewWithinDays);
    }
}

/// <summary>
/// Keeps catalog.collection_products of automatic collections equal to what their rules match, newest first, so the storefront
/// reads every collection the same way. Runs on the request's connection and transaction.
/// </summary>
public sealed class CollectionMaterialiser(CommerceDbContext db, IClock clock)
{
    private const string Matching =
        """
        SELECT p.id, row_number() OVER (ORDER BY coalesce(p.published_at, p.created_at) DESC, p.id) AS position
          FROM catalog.products p
         WHERE p.status = 'active'
           AND (cardinality(@tags::text[]) = 0 OR p.tags && @tags::text[])
           AND (cardinality(@categories::uuid[]) = 0 OR p.id IN (
                 SELECT pc.product_id FROM catalog.product_categories pc
                  WHERE pc.category_id IN (
                        WITH RECURSIVE tree AS (
                          SELECT id FROM catalog.categories WHERE id = ANY(@categories::uuid[])
                          UNION
                          SELECT c.id FROM catalog.categories c JOIN tree t ON c.parent_id = t.id)
                        SELECT id FROM tree)))
           AND ((@min::bigint IS NULL AND @max::bigint IS NULL) OR EXISTS (
                 SELECT 1 FROM catalog.variants v
                  WHERE v.product_id = p.id AND v.is_active
                    AND v.price_minor >= coalesce(@min::bigint, 0) AND v.price_minor <= coalesce(@max::bigint, 9223372036854775807)))
           AND (@since::timestamptz IS NULL OR coalesce(p.published_at, p.created_at) >= @since::timestamptz)
        """;

    /// <summary>Replaces the collection's products with what the rules match now. Returns true when the list changed.</summary>
    public async Task<bool> MaterialiseAsync(Guid collectionId, CollectionRuleSet rules, CancellationToken cancellationToken = default)
    {
        if (rules.IsEmpty)
        {
            throw new ArgumentException("Empty rules would match every product.", nameof(rules));
        }

        await db.Database.OpenConnectionAsync(cancellationToken);
        var connection = db.Database.GetDbConnection();
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        var parameters = new
        {
            id = collectionId,
            tags = rules.Tags,
            categories = rules.CategoryIds,
            min = rules.MinPriceMinor,
            max = rules.MaxPriceMinor,
            since = rules.NewWithinDays is { } days ? clock.UtcNow.AddDays(-days) : (DateTimeOffset?)null,
        };

        const string Signature = "SELECT coalesce(string_agg(product_id::text || ':' || position, ',' ORDER BY position), '') FROM catalog.collection_products WHERE collection_id = @id";
        var before = await connection.ExecuteScalarAsync<string>(new CommandDefinition(Signature, parameters, transaction, cancellationToken: cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition(
            $"""
            DELETE FROM catalog.collection_products WHERE collection_id = @id;
            INSERT INTO catalog.collection_products (collection_id, product_id, position)
            SELECT @id, m.id, m.position FROM ({Matching}) m;
            """, parameters, transaction, cancellationToken: cancellationToken));
        var after = await connection.ExecuteScalarAsync<string>(new CommandDefinition(Signature, parameters, transaction, cancellationToken: cancellationToken));
        return before != after;
    }

    /// <summary>
    /// Re-applies the rules of every automatic collection. Returns how many collections changed. A collection whose stored rules
    /// cannot be read (or are empty) is left as it is rather than filled with every product.
    /// </summary>
    public async Task<int> RefreshAllAsync(CancellationToken cancellationToken = default)
    {
        var automatic = await db.Set<Domain.Collection>().AsNoTracking().Where(c => !c.IsManual && c.RulesJson != null)
            .Select(c => new { c.Id, c.RulesJson }).ToListAsync(cancellationToken);
        var changed = 0;
        foreach (var collection in automatic)
        {
            if (CollectionRuleSet.FromJson(collection.RulesJson) is { } rules && await MaterialiseAsync(collection.Id, rules, cancellationToken))
            {
                changed++;
            }
        }

        return changed;
    }
}
