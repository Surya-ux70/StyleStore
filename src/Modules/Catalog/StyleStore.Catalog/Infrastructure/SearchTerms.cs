using System.Text.RegularExpressions;

namespace StyleStore.Catalog.Infrastructure;

/// <summary>
/// Turns what a shopper typed into plain lower-case words. Search operators (quotes, minus, "or") are
/// deliberately not supported: every word is required, and synonyms widen each word, nothing else.
/// </summary>
public static partial class SearchTerms
{
    public const int MaxWords = 8;
    public const int MaxLength = 100;

    /// <summary>Letters and digits, optionally joined by hyphens or apostrophes ("t-shirt", "levi's").</summary>
    [GeneratedRegex(@"[\p{L}\p{N}]+(?:[-'][\p{L}\p{N}]+)*")]
    private static partial Regex WordPattern();

    public static IReadOnlyList<string> Parse(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var trimmed = query.Length > MaxLength ? query[..MaxLength] : query;
        return WordPattern().Matches(trimmed.ToLowerInvariant())
            .Select(m => m.Value)
            .Where(w => w != "or")
            .Distinct()
            .Take(MaxWords)
            .ToList();
    }
}
