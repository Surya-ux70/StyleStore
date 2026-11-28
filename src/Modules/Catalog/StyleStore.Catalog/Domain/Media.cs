namespace StyleStore.Catalog.Domain;

/// <summary>Stored as 'packshot' | 'model' | 'detail' | 'lookbook'.</summary>
public enum MediaKind
{
    Packshot,
    Model,
    Detail,
    Lookbook,
}

/// <summary>
/// Stored as 'uploading' | 'processing' | 'ready' | 'failed' | 'deleted'. Uploading must stay first (0): it is the column default.
/// Deleted photos keep their row until a job has removed their files.
/// </summary>
public enum MediaStatus
{
    Uploading = 0,
    Processing,
    Ready,
    Failed,
    Deleted,
}

/// <summary>What a picture is for (build plan 7.3): product photos, or library images for banners, looks and articles.</summary>
public enum MediaPurpose
{
    Product = 0,
    Banner,
    Look,
    Article,
}

/// <summary>Banners have separate desktop and mobile images.</summary>
public enum BannerCrop
{
    Desktop,
    Mobile,
}

public sealed class Media
{
    public Guid Id { get; set; }

    public MediaPurpose Purpose { get; set; } = MediaPurpose.Product;

    /// <summary>Set for product photos (required by a check constraint); empty for library images.</summary>
    public Guid? ProductId { get; set; }

    public Product? Product { get; set; }

    public Guid? ColourId { get; set; }

    public Colour? Colour { get; set; }

    public MediaKind Kind { get; set; }

    /// <summary>Key of the uploaded file in the originals bucket.</summary>
    public required string OriginalKey { get; set; }

    /// <summary>Raw JSON in a jsonb column, e.g. {"card":{"avif":"...","webp":"..."}}.</summary>
    public string VariantKeysJson { get; set; } = "{}";

    public int? Width { get; set; }

    public int? Height { get; set; }

    public string Alt { get; set; } = "";

    public int SortOrder { get; set; }

    public MediaStatus Status { get; set; } = MediaStatus.Uploading;

    /// <summary>Why processing failed, in words a photographer can act on.</summary>
    public string? FailureReason { get; set; }

    public BannerCrop? Crop { get; set; }

    /// <summary>The name the file had on the uploader's computer (for messages and bulk matching).</summary>
    public string? FileName { get; set; }

    /// <summary>What the browser said it would upload; checked against the stored object on complete.</summary>
    public string? ContentType { get; set; }

    public long? SizeBytes { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
