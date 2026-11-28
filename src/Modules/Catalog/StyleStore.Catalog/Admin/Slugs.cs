using System.Text.RegularExpressions;

namespace StyleStore.Catalog.Admin;

/// <summary>URL slugs: lower-case ASCII letters and digits separated by single hyphens ("oxford-shirt").</summary>
public static partial class Slugs
{
    public const int MaxLength = 120;

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex Pattern();

    public static bool IsValid(string? slug) => slug is { Length: > 0 and <= MaxLength } && Pattern().IsMatch(slug);

    /// <summary>"Oxford Shirt – Navy!" → "oxford-shirt-navy". Empty when nothing usable is left.</summary>
    public static string From(string text)
    {
        var chars = text.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray();
        var slug = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length <= MaxLength ? slug : slug[..MaxLength].TrimEnd('-');
    }
}
