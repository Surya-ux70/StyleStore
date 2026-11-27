namespace StyleStore.SharedKernel;

/// <summary>A stable, machine-readable error. <c>Code</c> values match the API error codes in the LLD.</summary>
public sealed record Error(string Code, string Message);

public readonly record struct Result<T>
{
    public T? Value { get; }
    public Error? Error { get; }
    public bool IsSuccess => Error is null;

    private Result(T? value, Error? error)
    {
        Value = value;
        Error = error;
    }

    public static Result<T> Ok(T value) => new(value, null);

    public static Result<T> Fail(string code, string message) => new(default, new Error(code, message));
}
