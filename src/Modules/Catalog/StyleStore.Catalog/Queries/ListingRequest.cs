using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace StyleStore.Catalog.Queries;

public enum ListingSort
{
    Newest,
    PriceAsc,
    PriceDesc,
    Popular,

    /// <summary>Order of the search results; only valid together with q.</summary>
    Relevance,
}

/// <summary>The filters shared by the listing and the facet counts. Empty lists mean "no filter".</summary>
public sealed record ListingFilters(
    string? Category,
    string? Collection,
    string? Q,
    IReadOnlyList<string> Sizes,
    IReadOnlyList<string> Colours,
    IReadOnlyList<string> Fits,
    long? PriceMin,
    long? PriceMax);

public sealed record ListingRequest(ListingFilters Filters, ListingSort Sort, ListingCursor? Cursor, int Limit);

/// <summary>Where the previous page ended: the sort key of its last row and that row's id.</summary>
public sealed record ListingCursor(ListingSort Sort, string Key, Guid Id)
{
    public string Encode() => Convert.ToBase64String(
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Wire(Sort.ToString(), Key, Id))))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static ListingCursor? Decode(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 400)
        {
            return null;
        }

        try
        {
            var padded = text.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '=');
            var wire = JsonSerializer.Deserialize<Wire>(Convert.FromBase64String(padded));
            if (wire is null || !Enum.TryParse<ListingSort>(wire.S, out var sort) || string.IsNullOrEmpty(wire.K))
            {
                return null;
            }

            return new ListingCursor(sort, wire.K, wire.I);
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    private sealed record Wire(string S, string K, Guid I);
}

public static class ListingRequestParser
{
    public const int DefaultLimit = 24;
    public const int MaxLimit = 60;
    private const int MaxValuesPerFilter = 20;

    /// <summary>Reads the query string. On bad input returns null and fills <paramref name="errors"/> (field to messages).</summary>
    public static ListingRequest? Parse(IQueryCollection query, bool forFacets, out Dictionary<string, string[]> errors)
    {
        var problems = new Dictionary<string, string[]>();

        var q = Single(query, "q")?.Trim();
        if (string.IsNullOrEmpty(q))
        {
            q = null;
        }

        var filters = new ListingFilters(
            Category: Slug(query, "category", problems),
            Collection: Slug(query, "collection", problems),
            Q: q,
            Sizes: Many(query, "size").Select(s => s.ToUpperInvariant()).ToList(),
            Colours: Many(query, "colour").Select(s => s.ToLowerInvariant()).ToList(),
            Fits: Many(query, "fit").Select(s => s.ToLowerInvariant()).ToList(),
            PriceMin: Money(query, "priceMin", problems),
            PriceMax: Money(query, "priceMax", problems));

        if (filters.PriceMin > filters.PriceMax)
        {
            problems["priceMin"] = ["priceMin must not be greater than priceMax."];
        }

        var sort = ListingSort.Newest;
        ListingCursor? cursor = null;
        var limit = DefaultLimit;

        if (!forFacets)
        {
            sort = ParseSort(Single(query, "sort"), q is not null, problems);
            limit = ParseLimit(Single(query, "limit"), problems);

            var cursorText = Single(query, "cursor");
            if (cursorText is not null)
            {
                cursor = ListingCursor.Decode(cursorText);
                if (cursor is null || cursor.Sort != sort)
                {
                    problems["cursor"] = ["The cursor is not valid for this sort order. Start again without it."];
                }
            }
        }

        errors = problems;
        return problems.Count > 0 ? null : new ListingRequest(filters, sort, cursor, limit);
    }

    private static ListingSort ParseSort(string? text, bool hasQuery, Dictionary<string, string[]> problems)
    {
        if (string.IsNullOrEmpty(text))
        {
            return hasQuery ? ListingSort.Relevance : ListingSort.Newest;
        }

        switch (text.ToLowerInvariant())
        {
            case "newest": return ListingSort.Newest;
            case "price_asc": return ListingSort.PriceAsc;
            case "price_desc": return ListingSort.PriceDesc;
            case "popular": return ListingSort.Popular;
            case "relevance" when hasQuery: return ListingSort.Relevance;
            case "relevance":
                problems["sort"] = ["Sort by relevance needs a search query (q)."];
                return ListingSort.Newest;
            default:
                problems["sort"] = ["sort must be one of newest, price_asc, price_desc, popular (or relevance with q)."];
                return ListingSort.Newest;
        }
    }

    private static int ParseLimit(string? text, Dictionary<string, string[]> problems)
    {
        if (string.IsNullOrEmpty(text))
        {
            return DefaultLimit;
        }

        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) || limit < 1)
        {
            problems["limit"] = [$"limit must be a whole number from 1 to {MaxLimit}."];
            return DefaultLimit;
        }

        return Math.Min(limit, MaxLimit);
    }

    private static long? Money(IQueryCollection query, string name, Dictionary<string, string[]> problems)
    {
        var text = Single(query, name);
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var paise))
        {
            problems[name] = [$"{name} must be a whole number of paise."];
            return null;
        }

        return paise;
    }

    private static string? Slug(IQueryCollection query, string name, Dictionary<string, string[]> problems)
    {
        var text = Single(query, name)?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > 80)
        {
            problems[name] = [$"{name} is too long."];
            return null;
        }

        return text;
    }

    private static string? Single(IQueryCollection query, string name) =>
        query.TryGetValue(name, out var values) ? values.FirstOrDefault() : null;

    /// <summary>Accepts size=M&amp;size=L, size[]=M and size=M,L.</summary>
    private static List<string> Many(IQueryCollection query, string name)
    {
        var values = new List<string>();
        foreach (var key in new[] { name, name + "[]" })
        {
            if (query.TryGetValue(key, out var found))
            {
                values.AddRange(found.Where(v => v is not null).SelectMany(v => v!.Split(',')));
            }
        }

        return values.Select(v => v.Trim()).Where(v => v.Length is > 0 and <= 40).Distinct().Take(MaxValuesPerFilter).ToList();
    }
}
