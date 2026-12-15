namespace FireCalc.Api.Mcp;

/// <summary>
/// The address a request came from on the internet. The API is only reachable through the web server, which
/// puts the caller's address (the one Google's front end saw) in X-FireCalc-Client-Ip; locally it is the
/// connection's own address.
/// </summary>
public static class ClientAddress
{
    public const string Header = "X-FireCalc-Client-Ip";

    public static string Of(HttpContext http) =>
        http.Request.Headers[Header].ToString() is { Length: > 0 and <= 64 } forwarded
            ? forwarded
            : http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
