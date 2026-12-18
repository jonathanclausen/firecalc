using System.Text.Json;
using System.Text.Json.Serialization;
using FireCalc.Api.Auth;
using FireCalc.Api.Data;
using FireCalc.Api.Endpoints;
using FireCalc.Api.Mcp;
using FireCalc.Api.Monitoring;
using FireCalc.Api.Portfolio;
using Microsoft.AspNetCore.Authentication;
using FireCalc.Api.Tax;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// Retries cover Neon's free tier: it suspends an idle database and drops open connections,
// so the first query after a pause can fail once while the database wakes up.
builder.Services.AddDbContext<FireCalcDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Default"), npgsql => npgsql.EnableRetryOnFailure()));

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    o.SerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
});

builder.Services.AddHttpClient<IMarketData, YahooMarketData>(c =>
{
    // Yahoo refuses requests without a browser-like user agent.
    c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; FireCalc/1.0)");
    c.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddSingleton<PriceRefreshState>();
builder.Services.AddScoped<PriceService>();
builder.Services.AddScoped<PortfolioValuation>();
builder.Services.AddScoped<PortfolioHistory>();
builder.Services.AddScoped<PortfolioIntraday>();
builder.Services.AddScoped<TransactionImport>();
builder.Services.AddHttpClient<IPositiveListSource, SkatPositiveListSource>(c =>
{
    c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; FireCalc/1.0)");
    c.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddSingleton<PositiveListState>();
builder.Services.AddScoped<PositiveListService>();
builder.Services.AddScoped<TaxService>();

builder.Services.AddProblemDetails();
builder.Services.AddFirebaseAuth(builder.Configuration);
builder.Services.AddSingleton<AdminAccess>();
builder.Services.AddSingleton<LastSeenThrottle>();

// Sign-in codes by email (Auth/EmailLogin): sent over SMTP, exchanged for a Firebase custom token.
builder.Services.AddSingleton(builder.Configuration.GetSection("Email").Get<EmailOptions>() ?? new EmailOptions());
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddHttpClient<IFirebaseAdmin, FirebaseRestAdmin>(c => c.Timeout = TimeSpan.FromSeconds(15));

// MCP: apps such as Claude connect at /mcp with a token from the OAuth endpoints (see Mcp/).
builder.Services.AddHttpContextAccessor();
builder.Services.AddAuthentication()
    .AddScheme<AuthenticationSchemeOptions, McpTokenHandler>(McpTokenHandler.SchemeName, null);
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(McpTokenHandler.SchemeName, p => p
        .AddAuthenticationSchemes(McpTokenHandler.SchemeName)
        .RequireClaim(McpTokenHandler.UserIdClaim));
builder.Services.AddMcpServer(o =>
    {
        o.ServerInfo = new() { Name = "Stonks", Version = "1.0.0" };
        o.ServerInstructions = FireCalcTools.Instructions;
    })
    // Stateless: every call stands alone, so any Cloud Run instance can answer it and nothing is kept between calls.
    .WithHttpTransport(o => o.Stateless = true)
    .WithTools<FireCalcTools>(FireCalcTools.Json);
// Anyone may register an app or ask for a token, so both are held to a modest pace per caller. The web server
// passes the caller's address on (see ClientAddress); one busy caller can't block everyone else's logins.
var registerLimit = builder.Configuration.GetValue("RateLimit:OAuthRegister", 10);
var tokenLimit = builder.Configuration.GetValue("RateLimit:OAuthToken", 30);
var codeSendLimit = builder.Configuration.GetValue("RateLimit:EmailCodeSend", 10);
var codeVerifyLimit = builder.Configuration.GetValue("RateLimit:EmailCodeVerify", 20);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(OAuthEndpoints.RegisterRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
        ClientAddress.Of(http), _ => new FixedWindowRateLimiterOptions { PermitLimit = registerLimit, Window = TimeSpan.FromMinutes(10) }));
    o.AddPolicy(OAuthEndpoints.TokenRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
        ClientAddress.Of(http), _ => new FixedWindowRateLimiterOptions { PermitLimit = tokenLimit, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy(EmailLogin.SendRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
        ClientAddress.Of(http), _ => new FixedWindowRateLimiterOptions { PermitLimit = codeSendLimit, Window = TimeSpan.FromMinutes(10) }));
    o.AddPolicy(EmailLogin.VerifyRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
        ClientAddress.Of(http), _ => new FixedWindowRateLimiterOptions { PermitLimit = codeVerifyLimit, Window = TimeSpan.FromMinutes(10) }));
});

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(allowedOrigins)
    .AllowAnyHeader()
    .AllowAnyMethod()));

var app = builder.Build();

if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<FireCalcDbContext>().Database.MigrateAsync();
}

app.UseRequestTiming();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/healthz", () => Results.Ok("ok"));

// The sign-in page calls this while the person picks a login, so a cold start of this service and
// a suspended Neon database are paid before the first real request rather than after it. It also
// loads Firebase's signing keys, which the first token check would otherwise fetch.
app.MapGet("/api/warmup", async (FireCalcDbContext db, IOptionsMonitor<JwtBearerOptions> jwt, CancellationToken ct) =>
{
    var keys = jwt.Get(JwtBearerDefaults.AuthenticationScheme).ConfigurationManager?.GetConfigurationAsync(ct)
        ?? Task.CompletedTask;
    await db.Database.CanConnectAsync(ct);
    try { await keys; } catch { /* the first real token check tries again */ }
    return Results.NoContent();
});

app.MapEmailLoginEndpoints();

var api = app.MapGroup("/api").RequireAuthorization(AuthSetup.OwnerPolicy).AddEndpointFilter<LastSeenFilter>();
api.MapMeEndpoints();
api.MapAccountEndpoints();
api.MapHomeEndpoints();
api.MapGoalEndpoints();
api.MapDashboardEndpoints();
api.MapPortfolioEndpoints();
api.MapScenarioEndpoints();
api.MapDemoEndpoints();
api.MapTaxEndpoints();
app.MapAdminEndpoints();
app.MapOAuthEndpoints(api);
app.MapMcp("/mcp").RequireAuthorization(McpTokenHandler.SchemeName);

app.Run();

public partial class Program;
