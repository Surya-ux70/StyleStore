using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;

namespace StyleStore.Content.Admin;

/// <summary>A stored block: its type's data plus an optional schedule (shown from startsAt, hidden from endsAt).</summary>
public sealed record PageBlock(Guid Id, string Type, JsonElement Data, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt)
{
    public bool ShowsAt(DateTimeOffset at) => (StartsAt is null || StartsAt <= at) && (EndsAt is null || at < EndsAt);
}

/// <summary>A block as the store gets it: references (categories, collections) already resolved.</summary>
public sealed record PublicBlock(Guid Id, string Type, JsonElement Data);

public static class BlockTypes
{
    public const string Hero = "hero";
    public const string CategoryTiles = "category_tiles";
    public const string ProductRail = "product_rail";
    public const string LooksRail = "looks_rail";
    public const string OfferStrip = "offer_strip";
    public const string ImageGrid = "image_grid";
    public const string Text = "text";

    public static readonly string[] All = [Hero, CategoryTiles, ProductRail, LooksRail, OfferStrip, ImageGrid, Text];
}

/// <summary>
/// The page-builder blocks (build plan 7.5) and their rules. Every block is {id, type, data, startsAt?, endsAt?}:
/// <list type="bullet">
/// <item>hero: {slides: [{desktopImageKey, mobileImageKey, alt, headline?, subheadline?, ctaLabel?, href}]} (1–5 slides);</item>
/// <item>category_tiles: {title?, categoryIds: [...]} (1–12);</item>
/// <item>product_rail: {title, collectionId, limit} (limit 4–24, default 12);</item>
/// <item>looks_rail: {title, limit} (2–12, default 6; looks arrive in M7);</item>
/// <item>offer_strip: {text, href?};</item>
/// <item>image_grid: {title?, columns, items: [{imageKey, alt, caption?, href?}]} (columns 2–4, 1–8 items);</item>
/// <item>text: {title?, markdown} (up to 20,000 characters; the store renders Markdown without raw HTML), for about and policy pages.</item>
/// </list>
/// Image keys must be processed photos from the media library; links are store paths ("/collections/new") or https URLs.
/// </summary>
public sealed partial class PageBlocks(NpgsqlDataSource dataSource)
{
    public const int MaxBlocks = 30;

    public const int MaxMarkdown = 20_000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [GeneratedRegex(@"^(/(?!/)\S{0,299}|https://\S{1,290})$")]
    private static partial Regex HrefPattern();

    public static bool IsValidHref(string? href) => href is not null && HrefPattern().IsMatch(href);

    public static IReadOnlyList<PageBlock> Parse(string json) =>
        JsonSerializer.Deserialize<List<PageBlock>>(json, Json) ?? [];

    public static string Serialize(IReadOnlyList<PageBlock> blocks) => JsonSerializer.Serialize(blocks, Json);

    /// <summary>The next time after <paramref name="now"/> that any block starts or ends; null when none is scheduled.</summary>
    public static DateTimeOffset? NextChange(IEnumerable<PageBlock> blocks, DateTimeOffset now) =>
        blocks.SelectMany(b => new[] { b.StartsAt, b.EndsAt }).Where(t => t > now).Min();

    /// <summary>Checks what the editor sent; returns the tidy blocks, or null with errors keyed like "blocks[2].data.slides[0].href".</summary>
    public async Task<IReadOnlyList<PageBlock>?> CheckAsync(JsonElement? input, Dictionary<string, string[]> errors, CancellationToken cancellationToken = default)
    {
        if (input is not { ValueKind: JsonValueKind.Array } array)
        {
            errors["blocks"] = ["Send the blocks as a list (it may be empty)."];
            return null;
        }

        var items = array.EnumerateArray().ToList();
        if (items.Count > MaxBlocks)
        {
            errors["blocks"] = [$"At most {MaxBlocks} blocks per page."];
            return null;
        }

        var check = new Checker(errors);
        var blocks = new List<PageBlock>();
        for (var i = 0; i < items.Count; i++)
        {
            if (check.Block(items[i], $"blocks[{i}]") is { } block)
            {
                blocks.Add(block);
            }
        }

        if (blocks.Select(b => b.Id).Distinct().Count() != blocks.Count)
        {
            errors["blocks"] = ["Each block id is used once."];
        }

        await check.ReferencesExistAsync(dataSource, cancellationToken);
        return errors.Count > 0 ? null : blocks;
    }

    /// <summary>The blocks the store shows at <paramref name="at"/>, with categories and collections looked up now.</summary>
    public async Task<IReadOnlyList<PublicBlock>> ResolveAsync(IEnumerable<PageBlock> blocks, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        var showing = blocks.Where(b => b.ShowsAt(at)).ToList();
        var categoryIds = showing.Where(b => b.Type == BlockTypes.CategoryTiles).SelectMany(b => Guids(b.Data, "categoryIds")).Distinct().ToArray();
        var collectionIds = showing.Where(b => b.Type == BlockTypes.ProductRail).Select(b => b.Data.GetProperty("collectionId").GetGuid()).Distinct().ToArray();

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var categories = categoryIds.Length == 0 ? [] : (await conn.QueryAsync<(Guid Id, string Slug, string Name, string? ImageKey)>(new CommandDefinition(
            "SELECT id, slug, name, image_key FROM catalog.categories WHERE id = ANY(@ids)", new { ids = categoryIds }, cancellationToken: cancellationToken))).ToDictionary(c => c.Id);
        var collections = collectionIds.Length == 0 ? [] : (await conn.QueryAsync<(Guid Id, string Slug, string Title)>(new CommandDefinition(
            "SELECT id, slug, title FROM catalog.collections WHERE id = ANY(@ids)", new { ids = collectionIds }, cancellationToken: cancellationToken))).ToDictionary(c => c.Id);

        var result = new List<PublicBlock>();
        foreach (var block in showing)
        {
            switch (block.Type)
            {
                case BlockTypes.CategoryTiles:
                    var tiles = Guids(block.Data, "categoryIds").Where(categories.ContainsKey).Select(id => categories[id])
                        .Select(c => new { c.Id, c.Slug, c.Name, c.ImageKey, href = $"/collections/{c.Slug}" }).ToArray();
                    if (tiles.Length > 0)
                    {
                        result.Add(new PublicBlock(block.Id, block.Type, JsonSerializer.SerializeToElement(new { title = Text(block.Data, "title"), tiles }, Json)));
                    }

                    break;
                case BlockTypes.ProductRail:
                    if (collections.TryGetValue(block.Data.GetProperty("collectionId").GetGuid(), out var collection))
                    {
                        result.Add(new PublicBlock(block.Id, block.Type, JsonSerializer.SerializeToElement(new
                        {
                            title = Text(block.Data, "title"),
                            limit = block.Data.GetProperty("limit").GetInt32(),
                            collection = new { collection.Id, collection.Slug, collection.Title, href = $"/collections/{collection.Slug}" },
                        }, Json)));
                    }

                    break;
                default:
                    result.Add(new PublicBlock(block.Id, block.Type, block.Data));
                    break;
            }
        }

        return result;
    }

    private static Guid[] Guids(JsonElement data, string name) =>
        data.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray().Select(g => g.GetGuid())] : [];

    private static string? Text(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Checks one request's blocks and collects the references to look up in one go at the end.</summary>
    private sealed class Checker(Dictionary<string, string[]> errors)
    {
        private readonly Dictionary<string, List<string>> _imageKeys = [];
        private readonly Dictionary<Guid, List<string>> _categories = [];
        private readonly Dictionary<Guid, List<string>> _collections = [];

        public PageBlock? Block(JsonElement item, string at)
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                errors[at] = ["Each block is an object {type, data}."];
                return null;
            }

            var type = Str(item, "type");
            if (type is null || !BlockTypes.All.Contains(type))
            {
                errors[$"{at}.type"] = [$"The type is one of: {string.Join(", ", BlockTypes.All)}."];
                return null;
            }

            var id = Guid.CreateVersion7();
            if (item.TryGetProperty("id", out var idValue) && idValue.ValueKind != JsonValueKind.Null && !idValue.TryGetGuid(out id))
            {
                errors[$"{at}.id"] = ["The id is a UUID (or leave it out for a new block)."];
            }

            var startsAt = Time(item, "startsAt", at);
            var endsAt = Time(item, "endsAt", at);
            if (startsAt is not null && endsAt is not null && endsAt <= startsAt)
            {
                errors[$"{at}.endsAt"] = ["The end must be after the start."];
            }

            if (!item.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                errors[$"{at}.data"] = ["Each block needs its data."];
                return null;
            }

            object? tidy = type switch
            {
                BlockTypes.Hero => Hero(data, $"{at}.data"),
                BlockTypes.CategoryTiles => CategoryTiles(data, $"{at}.data"),
                BlockTypes.ProductRail => ProductRail(data, $"{at}.data"),
                BlockTypes.LooksRail => new { title = Required(data, "title", 60, $"{at}.data"), limit = Number(data, "limit", 2, 12, 6, $"{at}.data") },
                BlockTypes.OfferStrip => new { text = Required(data, "text", 120, $"{at}.data"), href = Link(data, "href", required: false, $"{at}.data") },
                BlockTypes.Text => new { title = Optional(data, "title", 80, $"{at}.data"), markdown = Required(data, "markdown", MaxMarkdown, $"{at}.data") },
                _ => ImageGrid(data, $"{at}.data"),
            };
            return tidy is null ? null : new PageBlock(id, type, JsonSerializer.SerializeToElement(tidy, Json), startsAt, endsAt);
        }

        public async Task ReferencesExistAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
        {
            if (_imageKeys.Count + _categories.Count + _collections.Count == 0)
            {
                return;
            }

            await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
            var keys = (await conn.QueryAsync<string>(new CommandDefinition(
                """
                SELECT f.key FROM catalog.media m, jsonb_each(m.variant_keys) s(size, formats), jsonb_each_text(s.formats) f(format, key)
                 WHERE m.status = 'ready' AND f.key = ANY(@keys)
                """, new { keys = _imageKeys.Keys.ToArray() }, cancellationToken: cancellationToken))).ToHashSet();
            Report(_imageKeys.Where(k => !keys.Contains(k.Key)).SelectMany(k => k.Value), "Pick a processed photo from the media library.");

            var categories = (await conn.QueryAsync<Guid>(new CommandDefinition(
                "SELECT id FROM catalog.categories WHERE id = ANY(@ids)", new { ids = _categories.Keys.ToArray() }, cancellationToken: cancellationToken))).ToHashSet();
            Report(_categories.Where(c => !categories.Contains(c.Key)).SelectMany(c => c.Value), "Unknown category.");

            var collections = (await conn.QueryAsync<Guid>(new CommandDefinition(
                "SELECT id FROM catalog.collections WHERE id = ANY(@ids)", new { ids = _collections.Keys.ToArray() }, cancellationToken: cancellationToken))).ToHashSet();
            Report(_collections.Where(c => !collections.Contains(c.Key)).SelectMany(c => c.Value), "Unknown collection.");
        }

        private void Report(IEnumerable<string> fields, string message)
        {
            foreach (var field in fields)
            {
                errors[field] = [message];
            }
        }

        private object? Hero(JsonElement data, string at)
        {
            var slides = List(data, "slides", 1, 5, at);
            return slides is null ? null : new
            {
                slides = slides.Select((s, i) => new
                {
                    desktopImageKey = Image(s, "desktopImageKey", $"{at}.slides[{i}]"),
                    mobileImageKey = Image(s, "mobileImageKey", $"{at}.slides[{i}]"),
                    alt = Required(s, "alt", 150, $"{at}.slides[{i}]"),
                    headline = Optional(s, "headline", 80, $"{at}.slides[{i}]"),
                    subheadline = Optional(s, "subheadline", 160, $"{at}.slides[{i}]"),
                    ctaLabel = Optional(s, "ctaLabel", 30, $"{at}.slides[{i}]"),
                    href = Link(s, "href", required: true, $"{at}.slides[{i}]"),
                }).ToArray(),
            };
        }

        private object? CategoryTiles(JsonElement data, string at)
        {
            var ids = List(data, "categoryIds", 1, 12, at);
            if (ids is null)
            {
                return null;
            }

            var categoryIds = new List<Guid>();
            for (var i = 0; i < ids.Count; i++)
            {
                if (ids[i].ValueKind != JsonValueKind.String || !ids[i].TryGetGuid(out var id) || categoryIds.Contains(id))
                {
                    errors[$"{at}.categoryIds[{i}]"] = ["A category id, each used once."];
                    continue;
                }

                categoryIds.Add(id);
                Remember(_categories, id, $"{at}.categoryIds[{i}]");
            }

            return new { title = Optional(data, "title", 60, at), categoryIds };
        }

        private object? ProductRail(JsonElement data, string at)
        {
            var title = Required(data, "title", 60, at);
            var limit = Number(data, "limit", 4, 24, 12, at);
            if (!data.TryGetProperty("collectionId", out var value) || value.ValueKind != JsonValueKind.String || !value.TryGetGuid(out var collectionId))
            {
                errors[$"{at}.collectionId"] = ["Pick the collection the rail shows."];
                return null;
            }

            Remember(_collections, collectionId, $"{at}.collectionId");
            return new { title, collectionId, limit };
        }

        private object? ImageGrid(JsonElement data, string at)
        {
            var items = List(data, "items", 1, 8, at);
            return items is null ? null : new
            {
                title = Optional(data, "title", 60, at),
                columns = Number(data, "columns", 2, 4, 2, at),
                items = items.Select((item, i) => new
                {
                    imageKey = Image(item, "imageKey", $"{at}.items[{i}]"),
                    alt = Required(item, "alt", 150, $"{at}.items[{i}]"),
                    caption = Optional(item, "caption", 60, $"{at}.items[{i}]"),
                    href = Link(item, "href", required: false, $"{at}.items[{i}]"),
                }).ToArray(),
            };
        }

        private List<JsonElement>? List(JsonElement data, string name, int min, int max, string at)
        {
            if (!data.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() < min || list.GetArrayLength() > max)
            {
                errors[$"{at}.{name}"] = [$"{min} to {max} entries."];
                return null;
            }

            var entries = list.EnumerateArray().ToList();
            for (var i = 0; i < entries.Count; i++)
            {
                if (entries[i].ValueKind is not (JsonValueKind.Object or JsonValueKind.String))
                {
                    errors[$"{at}.{name}[{i}]"] = ["Not a valid entry."];
                }
            }

            return entries;
        }

        private string Required(JsonElement data, string name, int max, string at)
        {
            var value = Str(data, name);
            if (value is null || value.Length == 0 || value.Length > max)
            {
                errors[$"{at}.{name}"] = [$"1 to {max} characters."];
            }

            return value ?? "";
        }

        private string? Optional(JsonElement data, string name, int max, string at)
        {
            var value = Str(data, name);
            if (value is { Length: > 0 } && value.Length > max)
            {
                errors[$"{at}.{name}"] = [$"At most {max} characters."];
            }

            return string.IsNullOrEmpty(value) ? null : value;
        }

        private string? Link(JsonElement data, string name, bool required, string at)
        {
            var value = Str(data, name);
            if (string.IsNullOrEmpty(value))
            {
                if (required)
                {
                    errors[$"{at}.{name}"] = ["Where the block links to, e.g. /collections/new-drops."];
                }

                return null;
            }

            if (!IsValidHref(value))
            {
                errors[$"{at}.{name}"] = ["A store path starting with / (e.g. /collections/new-drops) or an https:// link."];
            }

            return value;
        }

        private string Image(JsonElement data, string name, string at)
        {
            var value = Str(data, name);
            if (string.IsNullOrEmpty(value))
            {
                errors[$"{at}.{name}"] = ["Pick a photo."];
                return "";
            }

            Remember(_imageKeys, value, $"{at}.{name}");
            return value;
        }

        private int Number(JsonElement data, string name, int min, int max, int fallback, string at)
        {
            if (!data.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                return fallback;
            }

            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number < min || number > max)
            {
                errors[$"{at}.{name}"] = [$"A whole number from {min} to {max}."];
                return fallback;
            }

            return number;
        }

        private DateTimeOffset? Time(JsonElement item, string name, string at)
        {
            if (!item.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var time))
            {
                return time.ToUniversalTime();
            }

            errors[$"{at}.{name}"] = ["A date and time such as 2026-12-01T09:00:00+05:30."];
            return null;
        }

        private static string? Str(JsonElement data, string name) =>
            data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : null;

        private static void Remember<TKey>(Dictionary<TKey, List<string>> references, TKey key, string field)
            where TKey : notnull
        {
            if (!references.TryGetValue(key, out var fields))
            {
                references[key] = fields = [];
            }

            fields.Add(field);
        }
    }
}
