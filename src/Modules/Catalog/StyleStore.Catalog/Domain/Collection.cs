namespace StyleStore.Catalog.Domain;

public sealed class Collection
{
    public Guid Id { get; set; }

    public required string Slug { get; set; }

    public required string Title { get; set; }

    /// <summary>Raw JSON in a nullable jsonb column; rules for automatic collections.</summary>
    public string? RulesJson { get; set; }

    public bool IsManual { get; set; } = true;
}
