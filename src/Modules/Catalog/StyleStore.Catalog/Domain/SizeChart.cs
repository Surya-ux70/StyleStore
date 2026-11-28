namespace StyleStore.Catalog.Domain;

public sealed class SizeChart
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    /// <summary>Raw JSON stored in a jsonb column (rows of measurements per size).</summary>
    public string MeasurementsJson { get; set; } = "{}";
}
