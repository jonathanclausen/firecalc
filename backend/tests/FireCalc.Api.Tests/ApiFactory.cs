using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using FireCalc.Api.Data;
using FireCalc.Api.Portfolio;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace FireCalc.Api.Tests;

/// <summary>
/// Runs the API against a throwaway Postgres database and swaps Firebase's signing keys for a local test key,
/// so tests can mint ID tokens that go through the real issuer, audience and allow-list checks.
/// Set FIRECALC_TEST_POSTGRES to point at a server (defaults to postgres/postgres on localhost).
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string ProjectId = "firecalc-test";
    public const string OwnerEmail = "owner@example.com";
    /// <summary>Allowed in like the owner, but not an admin.</summary>
    public const string MemberEmail = "member@example.com";

    private static readonly SymmetricSecurityKey SigningKey = new(Encoding.UTF8.GetBytes(new string('k', 64)));

    private const int MaxNewUsers = 200;

    private readonly string _connectionString;
    private int _newUsers;

    /// <summary>Stands in for Yahoo and Frankfurter so tests never call the internet.</summary>
    public FakeMarketData MarketData { get; } = new();

    /// <summary>Stands in for SKAT's positive list download.</summary>
    public FakePositiveList PositiveList { get; } = new();

    public ApiFactory()
    {
        var server = Environment.GetEnvironmentVariable("FIRECALC_TEST_POSTGRES")
            ?? "Host=localhost;Port=5432;Username=postgres;Password=postgres";
        _connectionString = $"{server};Database=firecalc_test_{Guid.NewGuid():N}";
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", _connectionString);
        builder.UseSetting("Auth:FirebaseProjectId", ProjectId);
        builder.UseSetting("Auth:AllowedEmails:0", OwnerEmail);
        for (var i = 1; i <= MaxNewUsers; i++)
            builder.UseSetting($"Auth:AllowedEmails:{i}", $"owner{i}@example.com");
        builder.UseSetting($"Auth:AllowedEmails:{MaxNewUsers + 1}", MemberEmail);
        builder.UseSetting("Auth:AdminEmails:0", OwnerEmail);
        // Every test client shares one address, so the per-caller OAuth limits are raised (RateLimitTests uses its own).
        builder.UseSetting("RateLimit:OAuthRegister", "1000");
        builder.UseSetting("RateLimit:OAuthToken", "1000");

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IMarketData>(MarketData);
            services.AddSingleton<FireCalc.Api.Tax.IPositiveListSource>(PositiveList);
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
            {
                o.ConfigurationManager = null;
                o.TokenValidationParameters.IssuerSigningKey = SigningKey;
            });
        });
    }

    public HttpClient CreateClientFor(string email = OwnerEmail, string subject = "google-sub-1", bool emailVerified = true, string audience = ProjectId, string issuer = "https://securetoken.google.com/" + ProjectId, string? signInProvider = null)
    {
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Expires = DateTime.UtcNow.AddHours(1),
            Subject = new ClaimsIdentity([new Claim("sub", subject), new Claim("name", "Test Owner")]),
            Claims = signInProvider is null
                ? new Dictionary<string, object> { ["email"] = email, ["email_verified"] = emailVerified }
                : new Dictionary<string, object>
                {
                    ["email"] = email,
                    ["email_verified"] = emailVerified,
                    ["firebase"] = new Dictionary<string, object> { ["sign_in_provider"] = signInProvider },
                },
            SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha256),
        });

        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>
    /// A client for a fresh allowed user. Each gets its own email, since logins sharing a verified email
    /// are the same user.
    /// </summary>
    public HttpClient CreateClientForNewUser()
    {
        var n = Interlocked.Increment(ref _newUsers);
        if (n > MaxNewUsers) throw new InvalidOperationException($"Raise {nameof(MaxNewUsers)}.");
        return CreateClientFor(email: $"owner{n}@example.com", subject: Guid.NewGuid().ToString());
    }

    public Task InitializeAsync() => Task.CompletedTask;

    async Task IAsyncLifetime.DisposeAsync()
    {
        using (var scope = Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<FireCalcDbContext>().Database.EnsureDeletedAsync();
        await DisposeAsync();
    }
}
