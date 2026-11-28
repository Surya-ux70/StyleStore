using System.Text;
using Dapper;
using Npgsql;

namespace StyleStore.Catalog.Infrastructure;

/// <summary>One search result. <see cref="Fuzzy"/> is true when it was found by the typo fallback.</summary>
public sealed record SearchHit(Guid Id, string Slug, string Title, bool Fuzzy);

/// <summary>
/// Product search (LLD section 16): the query is normalised, each word is widened with its synonyms,
/// matched with websearch_to_tsquery('simple', ...) against products.search_vector and ranked by
/// ts_rank then sales. If that finds fewer than <see cref="MinStrictResults"/> products, pg_trgm
/// word similarity on titles adds near-misses ("jens" finds jeans) after the exact matches.
/// Only active products are searched; stock and other filters belong to the listing query.
/// </summary>
public sealed class ProductSearch(NpgsqlDataSource dataSource)
{
    public const int MinStrictResults = 5;
    public const int MaxAlternativesPerWord = 5;

    /// <summary>pg_trgm word-similarity cut-off for the typo fallback (the extension default is 0.6, too strict for typos).</summary>
    public const double FuzzyThreshold = 0.3;

    public async Task<IReadOnlyList<SearchHit>> FindAsync(string? query, int limit = 24, CancellationToken cancellationToken = default)
    {
        var words = SearchTerms.Parse(query);
        if (words.Count == 0 || limit <= 0)
        {
            return [];
        }

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var alternatives = await ExpandAsync(conn, words, cancellationToken);

        var parameters = new DynamicParameters();
        parameters.Add("limit", limit);
        var tsQuery = BuildTsQuery(alternatives, parameters);

        var strict = (await conn.QueryAsync<SearchHit>(new CommandDefinition(
            $"""
            SELECT p.id AS Id, p.slug AS Slug, p.title AS Title, false AS Fuzzy
              FROM catalog.products p
             WHERE p.status = 'active' AND p.search_vector @@ {tsQuery}
             ORDER BY ts_rank(p.search_vector, {tsQuery}) DESC, p.sales_count DESC, p.title
             LIMIT @limit
            """, parameters, cancellationToken: cancellationToken))).ToList();

        if (strict.Count >= MinStrictResults || strict.Count >= limit)
        {
            return strict;
        }

        var fuzzy = await FindSimilarAsync(conn, string.Join(' ', words), strict.Select(h => h.Id).ToArray(), limit - strict.Count, cancellationToken);
        return [.. strict, .. fuzzy];
    }

    /// <summary>For each word: the word itself first, then its synonyms (either direction), at most a handful.</summary>
    private static async Task<List<List<string>>> ExpandAsync(NpgsqlConnection conn, IReadOnlyList<string> words, CancellationToken cancellationToken)
    {
        var pairs = await conn.QueryAsync<(string Term, string Synonym)>(new CommandDefinition(
            "SELECT term, synonym FROM catalog.search_synonyms WHERE term = ANY(@words) OR synonym = ANY(@words) ORDER BY term, synonym",
            new { words = words.ToArray() }, cancellationToken: cancellationToken));
        var list = pairs.ToList();

        return words.Select(word =>
        {
            var found = new List<string> { word };
            foreach (var (term, synonym) in list)
            {
                if (term == word && !found.Contains(synonym))
                {
                    found.Add(synonym);
                }
                else if (synonym == word && !found.Contains(term))
                {
                    found.Add(term);
                }
            }

            return found.Take(MaxAlternativesPerWord).ToList();
        }).ToList();
    }

    /// <summary>(a || b) && (c || d): any synonym of a word will do, but every word must be matched.</summary>
    private static string BuildTsQuery(List<List<string>> alternatives, DynamicParameters parameters)
    {
        var sql = new StringBuilder("(");
        for (var i = 0; i < alternatives.Count; i++)
        {
            sql.Append(i == 0 ? "(" : " && (");
            for (var j = 0; j < alternatives[i].Count; j++)
            {
                var name = $"w{i}_{j}";
                parameters.Add(name, alternatives[i][j]);
                sql.Append(j == 0 ? "" : " || ").Append("websearch_to_tsquery('simple', @").Append(name).Append(')');
            }

            sql.Append(')');
        }

        return sql.Append(')').ToString();
    }

    private static async Task<IEnumerable<SearchHit>> FindSimilarAsync(
        NpgsqlConnection conn, string text, Guid[] alreadyFound, int limit, CancellationToken cancellationToken)
    {
        // The threshold is a session setting that the <% operator reads; keep it inside this transaction.
        await using var tx = await conn.BeginTransactionAsync(cancellationToken);
        await conn.ExecuteAsync(new CommandDefinition(
            "SELECT set_config('pg_trgm.word_similarity_threshold', @threshold, true)",
            new { threshold = FuzzyThreshold.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            tx, cancellationToken: cancellationToken));

        var hits = await conn.QueryAsync<SearchHit>(new CommandDefinition(
            """
            SELECT p.id AS Id, p.slug AS Slug, p.title AS Title, true AS Fuzzy
              FROM catalog.products p
             WHERE p.status = 'active' AND @text <% p.title AND p.id <> ALL(@found)
             ORDER BY word_similarity(@text, p.title) DESC, p.sales_count DESC, p.title
             LIMIT @limit
            """, new { text, found = alreadyFound, limit }, tx, cancellationToken: cancellationToken));
        var result = hits.ToList();
        await tx.CommitAsync(cancellationToken);
        return result;
    }
}
