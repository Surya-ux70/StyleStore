namespace StyleStore.SharedKernel;

/// <summary>Injectable clock so time-dependent rules (OTP expiry, reservations) can be tested.</summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
