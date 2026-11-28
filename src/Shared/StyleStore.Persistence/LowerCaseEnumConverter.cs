using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace StyleStore.Persistence;

/// <summary>Stores an enum as its lower-case name ('draft', 'active'), matching the text CHECK constraints in the schema.</summary>
public sealed class LowerCaseEnumConverter<TEnum>() : ValueConverter<TEnum, string>(
    value => value.ToString().ToLowerInvariant(),
    text => Enum.Parse<TEnum>(text, true))
    where TEnum : struct, Enum;
