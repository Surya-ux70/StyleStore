namespace StyleStore.Web;

/// <summary>
/// Marks an endpoint as exempt from the CSRF token check. Only for requests that never come from a browser session,
/// such as payment-provider webhooks, which prove themselves with a signature instead.
/// </summary>
public sealed record CsrfExempt;
