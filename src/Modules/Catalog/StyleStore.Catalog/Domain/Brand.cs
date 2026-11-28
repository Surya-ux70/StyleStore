namespace StyleStore.Catalog.Domain;

public sealed class Brand
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    public required string Slug { get; set; }

    public string? Story { get; set; }
}
