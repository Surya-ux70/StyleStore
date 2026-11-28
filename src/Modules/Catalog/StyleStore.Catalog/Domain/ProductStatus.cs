namespace StyleStore.Catalog.Domain;

/// <summary>Stored as 'draft' | 'active' | 'archived'. Draft must stay first (0): it is the column default.</summary>
public enum ProductStatus
{
    Draft = 0,
    Active,
    Archived,
}
