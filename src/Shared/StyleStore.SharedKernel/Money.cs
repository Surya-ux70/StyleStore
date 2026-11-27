namespace StyleStore.SharedKernel;

/// <summary>
/// Money is always stored as integer paise (INR only). Never use floating point for prices.
/// </summary>
public readonly record struct Money(long Minor) : IComparable<Money>
{
    public static Money Zero => new(0);

    public static Money FromRupees(long rupees) => new(checked(rupees * 100));

    public static Money operator +(Money a, Money b) => new(checked(a.Minor + b.Minor));

    public static Money operator -(Money a, Money b) => new(checked(a.Minor - b.Minor));

    public static Money operator *(Money a, int quantity) => new(checked(a.Minor * quantity));

    /// <summary>Percentage discount rounded half-up to the nearest paisa.</summary>
    public Money PercentOf(decimal percent) =>
        new((long)Math.Round(Minor * percent / 100m, 0, MidpointRounding.AwayFromZero));

    public int CompareTo(Money other) => Minor.CompareTo(other.Minor);

    /// <summary>Formats as Indian rupees, for example "Rs. 1,299.00".</summary>
    public override string ToString()
    {
        var rupees = Minor / 100;
        var paise = Math.Abs(Minor % 100);
        return $"Rs. {rupees:N0}.{paise:00}";
    }
}
