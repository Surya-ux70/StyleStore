namespace StyleStore.Shipping.Serviceability;

/// <summary>
/// A deterministic stand-in for Shiprocket's serviceability lookup, good enough to build and test the store against:
/// <list type="bullet">
/// <item>the state comes from the pincode's first two or three digits (India Post's postal circles); a few big cities are named;</item>
/// <item>pincodes starting with 9 (Army Postal Service) are not serviceable; prefixes that India Post does not use do not exist;</item>
/// <item>metro cities deliver in 2–3 days, the north-east, the islands, Jammu and Kashmir and Ladakh in 6–9, the rest in 3–5;</item>
/// <item>COD is off for the north-east, the islands and Ladakh, and for any pincode ending in 99 (handy for trying the no-COD state).</item>
/// </list>
/// </summary>
public sealed class FakeServiceabilityProvider : IServiceabilityProvider
{
    private static readonly Dictionary<string, (string City, string State)> Cities = new()
    {
        ["110"] = ("New Delhi", "DL"),
        ["122"] = ("Gurugram", "HR"),
        ["160"] = ("Chandigarh", "CH"),
        ["201"] = ("Noida", "UP"),
        ["226"] = ("Lucknow", "UP"),
        ["248"] = ("Dehradun", "UK"),
        ["302"] = ("Jaipur", "RJ"),
        ["380"] = ("Ahmedabad", "GJ"),
        ["395"] = ("Surat", "GJ"),
        ["400"] = ("Mumbai", "MH"),
        ["403"] = ("Panaji", "GA"),
        ["411"] = ("Pune", "MH"),
        ["440"] = ("Nagpur", "MH"),
        ["452"] = ("Indore", "MP"),
        ["462"] = ("Bhopal", "MP"),
        ["492"] = ("Raipur", "CG"),
        ["500"] = ("Hyderabad", "TS"),
        ["530"] = ("Visakhapatnam", "AP"),
        ["560"] = ("Bengaluru", "KA"),
        ["600"] = ("Chennai", "TN"),
        ["605"] = ("Puducherry", "PY"),
        ["641"] = ("Coimbatore", "TN"),
        ["682"] = ("Kochi", "KL"),
        ["695"] = ("Thiruvananthapuram", "KL"),
        ["700"] = ("Kolkata", "WB"),
        ["751"] = ("Bhubaneswar", "OD"),
        ["781"] = ("Guwahati", "AS"),
        ["800"] = ("Patna", "BR"),
        ["834"] = ("Ranchi", "JH"),
    };

    /// <summary>Three-digit areas whose state differs from what their first two digits suggest.</summary>
    private static readonly Dictionary<string, string> AreaStates = new()
    {
        ["160"] = "CH",
        ["194"] = "LA",
        ["246"] = "UK",
        ["247"] = "UK",
        ["248"] = "UK",
        ["249"] = "UK",
        ["262"] = "UK",
        ["263"] = "UK",
        ["403"] = "GA",
        ["605"] = "PY",
        ["737"] = "SK",
        ["744"] = "AN",
        ["790"] = "AR",
        ["791"] = "AR",
        ["792"] = "AR",
        ["793"] = "ML",
        ["794"] = "ML",
        ["795"] = "MN",
        ["796"] = "MZ",
        ["797"] = "NL",
        ["798"] = "NL",
        ["799"] = "TR",
        ["814"] = "JH",
        ["815"] = "JH",
        ["816"] = "JH",
    };

    private static readonly HashSet<string> Metros = ["110", "122", "201", "400", "411", "500", "560", "600", "700", "380"];

    private static readonly HashSet<string> FarStates = ["AR", "AS", "ML", "MN", "MZ", "NL", "TR", "SK", "AN", "LD", "JK", "LA"];

    private static readonly HashSet<string> NoCodStates = ["AR", "ML", "MN", "MZ", "NL", "TR", "AN", "LD", "LA"];

    public Task<ProviderAnswer?> CheckAsync(string pincode, CancellationToken cancellationToken = default) => Task.FromResult(Answer(pincode));

    public static ProviderAnswer? Answer(string pincode)
    {
        if (pincode.Length != 6 || !pincode.All(char.IsAsciiDigit) || pincode[0] == '0')
        {
            return null;
        }

        if (pincode[0] == '9')
        {
            return new ProviderAnswer(null, null, Serviceable: false, Cod: false, null, null);
        }

        var area = pincode[..3];
        var state = AreaStates.GetValueOrDefault(area) ?? StateOf(pincode[..2]);
        if (state is null)
        {
            return null;
        }

        var city = Cities.TryGetValue(area, out var known) ? known.City : null;
        var (min, max) = Metros.Contains(area) ? (2, 3) : FarStates.Contains(state) ? (6, 9) : (3, 5);
        var cod = !NoCodStates.Contains(state) && !pincode.EndsWith("99", StringComparison.Ordinal);
        return new ProviderAnswer(city, state, Serviceable: true, cod, min, max);
    }

    private static string? StateOf(string circle) => int.Parse(circle, System.Globalization.CultureInfo.InvariantCulture) switch
    {
        11 => "DL",
        12 or 13 => "HR",
        14 or 15 or 16 => "PB",
        17 => "HP",
        18 or 19 => "JK",
        >= 20 and <= 28 => "UP",
        >= 30 and <= 34 => "RJ",
        >= 36 and <= 39 => "GJ",
        >= 40 and <= 44 => "MH",
        >= 45 and <= 48 => "MP",
        49 => "CG",
        50 => "TS",
        >= 51 and <= 53 => "AP",
        >= 56 and <= 59 => "KA",
        >= 60 and <= 64 => "TN",
        >= 67 and <= 69 => "KL",
        >= 70 and <= 74 => "WB",
        >= 75 and <= 77 => "OD",
        78 => "AS",
        79 => "TR",
        80 or 81 or 84 or 85 => "BR",
        82 or 83 => "JH",
        _ => null,
    };
}
