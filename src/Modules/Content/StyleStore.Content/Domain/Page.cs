namespace StyleStore.Content.Domain;

/// <summary>
/// A page-builder page (LLD content.pages): the home page and campaign pages, keyed by a slug such as "home". The admin edits
/// <see cref="DraftBlocksJson"/>; publishing copies it to <see cref="BlocksJson"/>, which is what the store reads. The row
/// with key "navigation" holds the menu and offer strip instead of blocks.
/// </summary>
public sealed class Page
{
    public const string Home = "home";
    public const string Navigation = "navigation";

    public required string Key { get; set; }

    /// <summary>For the admin list and the page's title in the store.</summary>
    public string Title { get; set; } = "";

    /// <summary>Published blocks, as JSON: [{"id","type","data","startsAt","endsAt"}, ...] (navigation: {"menu","offers"}).</summary>
    public string BlocksJson { get; set; } = "[]";

    /// <summary>The working copy the admin edits; the same shape as <see cref="BlocksJson"/>.</summary>
    public string DraftBlocksJson { get; set; } = "[]";

    /// <summary>Last publish; null until first published (the store answers 404 until then).</summary>
    public DateTimeOffset? PublishedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The next time a published block starts or ends, so the worker can refresh the page then. Null when none.</summary>
    public DateTimeOffset? NextChangeAt { get; set; }
}
