using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FireCalc.Api.Auth;

/// <summary>
/// The few Firebase Authentication admin calls the emailed sign-in code needs: find or create the
/// Firebase user for an email, and mint a custom token the browser signs in with.
/// </summary>
public interface IFirebaseAdmin
{
    /// <summary>
    /// The Firebase user id for a person who has just proved they own <paramref name="email"/>. Firebase
    /// keeps one user per email, so this is the same user their Google or password login reaches.
    /// </summary>
    Task<string> GetOrCreateVerifiedUserAsync(string email, CancellationToken ct);

    /// <summary>A short-lived token that signs the browser in as <paramref name="uid"/>.</summary>
    Task<string> CreateCustomTokenAsync(string uid, CancellationToken ct);
}

/// <summary>
/// Calls Firebase's REST admin API as the Cloud Run service account, with the access token from the
/// metadata server. Custom tokens are signed by the same account through IAM's signJwt, so no key
/// file exists anywhere. The account needs Firebase Authentication Admin and, on itself, Service
/// Account Token Creator (deploy/setup-gcp.sh grants both).
/// With <c>FirebaseAdmin:EmulatorHost</c> set it talks to the Firebase Auth emulator instead.
/// </summary>
public class FirebaseRestAdmin(HttpClient http, AuthOptions auth, IConfiguration config) : IFirebaseAdmin
{
    private const string MetadataUrl = "http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/";
    private const string CustomTokenAudience =
        "https://identitytoolkit.googleapis.com/google.identity.identitytoolkit.v1.IdentityToolkit";

    private readonly string? _emulator = config["FirebaseAdmin:EmulatorHost"] is { Length: > 0 } h ? h : null;
    private string? _accessToken;
    private DateTimeOffset _accessTokenExpires;
    private string? _serviceAccount;

    private string Base => _emulator is null
        ? "https://identitytoolkit.googleapis.com"
        : $"http://{_emulator}/identitytoolkit.googleapis.com";

    public async Task<string> GetOrCreateVerifiedUserAsync(string email, CancellationToken ct)
    {
        var found = await PostAsync("accounts:lookup", new { email = new[] { email } }, ct);
        if (found["users"] is JsonArray { Count: > 0 } users && users[0] is JsonObject user)
        {
            var uid = user["localId"]!.GetValue<string>();
            if (user["emailVerified"]?.GetValue<bool>() == true) return uid;
            // Someone made a password login for this email but never confirmed it, so it may not even be
            // theirs. The app ignores unconfirmed logins (they have no data), and Firebase itself would
            // drop the unconfirmed password once the owner proves the email, so start that user afresh.
            await PostAsync("accounts:delete", new { localId = uid }, ct);
        }

        var created = await PostAsync("accounts", new { email, emailVerified = true }, ct);
        return created["localId"]!.GetValue<string>();
    }

    public async Task<string> CreateCustomTokenAsync(string uid, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (_emulator is not null)
        {
            // The emulator accepts unsigned tokens.
            var claims = new JsonObject
            {
                ["iss"] = "firebase-auth-emulator@example.com",
                ["sub"] = "firebase-auth-emulator@example.com",
                ["aud"] = CustomTokenAudience,
                ["iat"] = now,
                ["exp"] = now + 3600,
                ["uid"] = uid,
            };
            return $"{B64("{\"alg\":\"none\",\"typ\":\"JWT\"}")}.{B64(claims.ToJsonString())}.";
        }

        var account = await ServiceAccountAsync(ct);
        var payload = new JsonObject
        {
            ["iss"] = account,
            ["sub"] = account,
            ["aud"] = CustomTokenAudience,
            ["iat"] = now,
            ["exp"] = now + 600,
            ["uid"] = uid,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://iamcredentials.googleapis.com/v1/projects/-/serviceAccounts/{account}:signJwt")
        {
            Content = JsonContent.Create(new { payload = payload.ToJsonString() }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(ct));
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, "signJwt", ct);
        var body = await response.Content.ReadFromJsonAsync<JsonObject>(ct);
        return body!["signedJwt"]!.GetValue<string>();
    }

    private async Task<JsonObject> PostAsync(string path, object body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Base}/v1/projects/{auth.FirebaseProjectId}/{path}")
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
            _emulator is null ? await AccessTokenAsync(ct) : "owner");
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, path, ct);
        return await response.Content.ReadFromJsonAsync<JsonObject>(ct) ?? [];
    }

    private async Task<string> AccessTokenAsync(CancellationToken ct)
    {
        if (_accessToken is not null && DateTimeOffset.UtcNow < _accessTokenExpires) return _accessToken;
        using var request = new HttpRequestMessage(HttpMethod.Get, MetadataUrl + "token");
        request.Headers.Add("Metadata-Flavor", "Google");
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, "metadata token", ct);
        var body = await response.Content.ReadFromJsonAsync<JsonObject>(ct);
        _accessToken = body!["access_token"]!.GetValue<string>();
        _accessTokenExpires = DateTimeOffset.UtcNow.AddSeconds(body["expires_in"]!.GetValue<int>() - 60);
        return _accessToken;
    }

    private async Task<string> ServiceAccountAsync(CancellationToken ct)
    {
        if (_serviceAccount is not null) return _serviceAccount;
        using var request = new HttpRequestMessage(HttpMethod.Get, MetadataUrl + "email");
        request.Headers.Add("Metadata-Flavor", "Google");
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, "metadata email", ct);
        return _serviceAccount = (await response.Content.ReadAsStringAsync(ct)).Trim();
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string what, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var detail = await response.Content.ReadAsStringAsync(ct);
        throw new HttpRequestException(
            $"Firebase admin call {what} failed with {(int)response.StatusCode}: {detail[..Math.Min(detail.Length, 300)]}");
    }

    private static string B64(string s) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
