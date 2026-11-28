namespace StyleStore.Catalog.Admin;

public enum AdminOutcome
{
    Ok,
    Created,
    NotFound,

    /// <summary>The request was understood but refused; <see cref="AdminResult{T}.Errors"/> says why, per field.</summary>
    Invalid,
}

/// <summary>Result of an admin catalog operation. Errors use the request's JSON field names.</summary>
public sealed record AdminResult<T>(AdminOutcome Outcome, T? Value = default, Dictionary<string, string[]>? Errors = null)
{
    public static AdminResult<T> Ok(T value) => new(AdminOutcome.Ok, value);

    public static AdminResult<T> Created(T value) => new(AdminOutcome.Created, value);

    public static AdminResult<T> NotFound() => new(AdminOutcome.NotFound);

    public static AdminResult<T> Invalid(Dictionary<string, string[]> errors) => new(AdminOutcome.Invalid, Errors: errors);

    public static AdminResult<T> Invalid(string field, string message) => new(AdminOutcome.Invalid, Errors: new() { [field] = [message] });
}
