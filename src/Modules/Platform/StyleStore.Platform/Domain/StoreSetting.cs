namespace StyleStore.Platform.Domain;

/// <summary>One store-wide setting (platform.settings): a key and its JSON value. Not in the LLD's reference block; added in M5.</summary>
public sealed class StoreSetting
{
    public required string Key { get; set; }

    public required string ValueJson { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
