namespace StyleStore.Catalog.Domain;

public sealed class CollectionProduct
{
    public Guid CollectionId { get; set; }

    public Collection? Collection { get; set; }

    public Guid ProductId { get; set; }

    public Product? Product { get; set; }

    public int Position { get; set; }
}
