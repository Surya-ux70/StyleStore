namespace StyleStore.Persistence;

/// <summary>
/// PostgreSQL notification channel used to tell the API that catalog data changed (the worker sends it after
/// rebuilding a product's facets), so the API can drop its cached responses.
/// </summary>
public static class CatalogChanges
{
    public const string Channel = "catalog_changed";
}
