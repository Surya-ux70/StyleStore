namespace StyleStore.Catalog.Domain;

public sealed class Category
{
    public Guid Id { get; set; }

    public Guid? ParentId { get; set; }

    public Category? Parent { get; set; }

    public required string Slug { get; set; }

    public required string Name { get; set; }

    public string? ImageKey { get; set; }

    public int SortOrder { get; set; }
}
