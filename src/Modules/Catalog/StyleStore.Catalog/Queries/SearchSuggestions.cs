using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace StyleStore.Catalog.Queries;

public sealed record SuggestedProduct(Guid Id, string Slug, string Title, long PriceMinor, CardImage? Image);

public sealed record SuggestedCategory(string Slug, string Name);

public sealed record SuggestResult(IReadOnlyList<SuggestedProduct> Products, IReadOnlyList<SuggestedCategory> Categories);

/// <summary>
/// Autocomplete (LLD section 16): products and categories whose name has a word starting with what was typed,
/// at most 8 of each. Titles that start with the text come first, then the best sellers. Only active products.
/// The pattern is a regular expression, which pg_trgm's GIN index on titles can serve.
/// </summary>
public sealed class SearchSuggestions(NpgsqlDataSource dataSource)
{
    public const int Limit = 8;
    public const int MinLength = 2;
    public const int MaxLength = 50;

    public async Task<SuggestResult> SuggestAsync(string? text, CancellationToken cancellationToken = default)
    {
        var typed = Normalise(text);
        if (typed.Length < MinLength)
        {
            return new SuggestResult([], []);
        }

        // "a word starts with the text": start of the name, or right after a character that is not a letter or digit.
        var pattern = "(^|[^[:alnum:]])" + Escape(typed);
        var parameters = new { pattern, startsWith = Escape(typed), limit = Limit };

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);

        var products = (await conn.QueryAsync<ProductRow>(new CommandDefinition(
            """
            SELECT p.id AS Id, p.slug AS Slug, p.title AS Title,
                   coalesce((SELECT min(v.price_minor) FROM catalog.variants v WHERE v.product_id = p.id AND v.is_active), 0) AS PriceMinor,
                   m.original_key AS ImageKey, m.alt AS ImageAlt, m.variant_keys::text AS ImageVariants
              FROM catalog.products p
              LEFT JOIN LATERAL (
                    SELECT original_key, alt, variant_keys FROM catalog.media
                     WHERE product_id = p.id AND status = 'ready'
                     ORDER BY (kind <> 'packshot'), sort_order, id LIMIT 1) m ON true
             WHERE p.status = 'active' AND p.title ~* @pattern
             ORDER BY (p.title ~* ('^' || @startsWith)) DESC, p.sales_count DESC, p.title
             LIMIT @limit
            """, parameters, cancellationToken: cancellationToken))).ToList();

        var categories = await conn.QueryAsync<SuggestedCategory>(new CommandDefinition(
            """
            SELECT c.slug AS Slug, c.name AS Name
              FROM catalog.categories c
             WHERE c.name ~* @pattern
               AND EXISTS (SELECT 1 FROM catalog.product_categories pc
                             JOIN catalog.products p ON p.id = pc.product_id AND p.status = 'active'
                            WHERE pc.category_id = c.id)
             ORDER BY (c.name ~* ('^' || @startsWith)) DESC, c.sort_order, c.name
             LIMIT @limit
            """, parameters, cancellationToken: cancellationToken));

        return new SuggestResult(
            products.Select(p => new SuggestedProduct(p.Id, p.Slug, p.Title, p.PriceMinor, p.ImageKey is null ? null : ToImage(p))).ToList(),
            categories.ToList());
    }

    /// <summary>Lower case, single spaces, capped length.</summary>
    internal static string Normalise(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        var collapsed = string.Join(' ', text.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length > MaxLength ? collapsed[..MaxLength].TrimEnd() : collapsed;
    }

    /// <summary>Makes text safe inside a PostgreSQL regular expression: every character that is not a letter or digit is escaped.</summary>
    internal static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length * 2);
        foreach (var ch in text)
        {
            if (!char.IsLetterOrDigit(ch) && ch != ' ')
            {
                sb.Append('\\');
            }

            sb.Append(ch);
        }

        return sb.ToString();
    }

    private static CardImage ToImage(ProductRow row)
    {
        using var doc = JsonDocument.Parse(row.ImageVariants ?? "{}");
        return new CardImage(row.ImageKey!, row.ImageAlt ?? "", doc.RootElement.Clone());
    }

    private sealed class ProductRow
    {
        public Guid Id { get; set; }

        public string Slug { get; set; } = "";

        public string Title { get; set; } = "";

        public long PriceMinor { get; set; }

        public string? ImageKey { get; set; }

        public string? ImageAlt { get; set; }

        public string? ImageVariants { get; set; }
    }
}
