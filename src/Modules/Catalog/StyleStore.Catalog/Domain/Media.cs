namespace StyleStore.Catalog.Domain;

/// <summary>Stored as 'packshot' | 'model' | 'detail' | 'lookbook'.</summary>
public enum MediaKind
{
    Packshot,
    Model,
    Detail,
    Lookbook,
}

/// <summary>Stored as 'uploading' | 'processing' | 'ready' | 'failed'. Uploading must stay first (0): it is the column default.</summary>
public enum MediaStatus
{
    Uploading = 0,
    Processing,
    Ready,
    Failed,
}

public sealed class Media
{
    public Guid Id { get; set; }

    public Guid ProductId { get; set; }

    public Product? Product { get; set; }

    public Guid? ColourId { get; set; }

    public Colour? Colour { get; set; }

    public MediaKind Kind { get; set; }

    public required string OriginalKey { get; set; }

    /// <summary>Raw JSON in a jsonb column, e.g. {"card":{"avif":"...","webp":"..."}}.</summary>
    public string VariantKeysJson { get; set; } = "{}";

    public int? Width { get; set; }

    public int? Height { get; set; }

    public string Alt { get; set; } = "";

    public int SortOrder { get; set; }

    public MediaStatus Status { get; set; } = MediaStatus.Uploading;
}
