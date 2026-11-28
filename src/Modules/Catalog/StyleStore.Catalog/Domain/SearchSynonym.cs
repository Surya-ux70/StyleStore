namespace StyleStore.Catalog.Domain;

/// <summary>Two words that mean the same thing when shoppers search ("jeans" and "denim"). Works in both directions.</summary>
public sealed class SearchSynonym
{
    /// <summary>Lower case.</summary>
    public required string Term { get; set; }

    /// <summary>Lower case, different from <see cref="Term"/>.</summary>
    public required string Synonym { get; set; }
}
