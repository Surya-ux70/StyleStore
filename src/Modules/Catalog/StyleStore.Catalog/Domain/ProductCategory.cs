namespace StyleStore.Catalog.Domain;

public sealed class ProductCategory
{
    public Guid ProductId { get; set; }

    public Product? Product { get; set; }

    public Guid CategoryId { get; set; }

    public Category? Category { get; set; }
}
