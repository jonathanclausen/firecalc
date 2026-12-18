using System.Net;
using System.Security.Cryptography;
using System.Text;
using FireCalc.Api.Data;
using FireCalc.Api.Mcp;
using Microsoft.EntityFrameworkCore;

namespace FireCalc.Api.Auth;

/// <summary>
/// Sign-in with a six-digit code sent by email. The code is typed into the app, so it works in an
/// installed app on iPhone, where links from mail always open in Safari instead. The email also
/// carries a link with the code for whoever reads it in the browser they sign in with. A right code
/// is exchanged for a Firebase custom token, so the rest of the app sees an ordinary Firebase login.
/// </summary>
public static class EmailLogin
{
    public const string SendRateLimit = "email-code-send";
    public const string VerifyRateLimit = "email-code-verify";

    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(15);
    public const int MaxAttempts = 5;
    /// <summary>Asking again sooner than this does not send another email.</summary>
    public static readonly TimeSpan ResendGap = TimeSpan.FromSeconds(30);
    public const int MaxEmailsPerHour = 5;

    public record SendRequest(string? Email, string? Lang);
    public record VerifyRequest(string? Email, string? Code);
    public record VerifyResponse(string Token);

    public static void MapEmailLoginEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth/email-code").AllowAnonymous();

        // The sign-in page offers codes only once mail is set up.
        group.MapGet("", (EmailOptions mail) => new { enabled = mail.Configured });

        // Always answers the same whether or not the address has an account or may use the app, so it
        // can't be used to find out who does.
        group.MapPost("", async (SendRequest req, HttpRequest http, FireCalcDbContext db, EmailOptions mail,
            IEmailSender sender, AuthOptions auth, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (!mail.Configured) return Results.Problem("Sign-in codes are not set up.", statusCode: 503);
            var email = Normalize(req.Email);
            if (email is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["Not an email address."] });
            if (!auth.MayUse(email)) return Results.NoContent();

            var now = DateTimeOffset.UtcNow;
            var row = await db.EmailLoginCodes.FindAsync([email], ct);
            if (row is not null)
            {
                if (now - row.SentAt < ResendGap) return Results.NoContent();
                if (now - row.WindowStart > TimeSpan.FromHours(1))
                {
                    row.WindowStart = now;
                    row.SentInWindow = 0;
                }
                if (row.SentInWindow >= MaxEmailsPerHour) return Results.NoContent();
            }
            else
            {
                row = new EmailLoginCode { Email = email, CodeHash = "", WindowStart = now };
                db.EmailLoginCodes.Add(row);
            }

            var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            row.CodeHash = Hash(email, code);
            row.ExpiresAt = now + CodeLifetime;
            row.Attempts = 0;
            row.SentAt = now;
            row.SentInWindow++;
            await db.SaveChangesAsync(ct);

            var link = $"{PublicUrl.Of(http)}/planner?loginEmail={Uri.EscapeDataString(email)}&loginCode={code}";
            try
            {
                await sender.SendAsync(Compose(email, code, link, req.Lang == "en"), ct);
            }
            catch (Exception e)
            {
                logs.CreateLogger(typeof(EmailLogin)).LogError(e, "Sending a sign-in code failed");
                // Nothing reached them, so let them try again at once, and with no code to guess.
                row.CodeHash = "";
                row.SentAt = DateTimeOffset.MinValue;
                row.SentInWindow--;
                await db.SaveChangesAsync(CancellationToken.None);
                return Results.Problem("The email could not be sent.", statusCode: 502);
            }
            return Results.NoContent();
        }).RequireRateLimiting(SendRateLimit);

        group.MapPost("/verify", async (VerifyRequest req, FireCalcDbContext db, IFirebaseAdmin firebase,
            AuthOptions auth, CancellationToken ct) =>
        {
            var email = Normalize(req.Email);
            var code = req.Code?.Trim().Replace(" ", "");
            if (email is null || code is not { Length: 6 }) return Wrong();

            var row = await db.EmailLoginCodes.FindAsync([email], ct);
            if (row is null || row.CodeHash.Length == 0 || row.ExpiresAt < DateTimeOffset.UtcNow || row.Attempts >= MaxAttempts)
                return Wrong("expired");

            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(row.CodeHash), Encoding.ASCII.GetBytes(Hash(email, code))))
            {
                row.Attempts++;
                await db.SaveChangesAsync(ct);
                return Wrong(row.Attempts >= MaxAttempts ? "expired" : "wrong");
            }

            // One use only. The row stays for the hourly email cap.
            row.CodeHash = "";
            await db.SaveChangesAsync(ct);
            if (!auth.MayUse(email)) return Wrong();

            var uid = await firebase.GetOrCreateVerifiedUserAsync(email, ct);
            return Results.Ok(new VerifyResponse(await firebase.CreateCustomTokenAsync(uid, ct)));
        }).RequireRateLimiting(VerifyRateLimit);
    }

    private static IResult Wrong(string reason = "wrong") =>
        Results.Problem(reason == "expired" ? "The code has expired. Ask for a new one." : "Wrong code.",
            statusCode: 400, extensions: new Dictionary<string, object?> { ["reason"] = reason });

    private static string? Normalize(string? email)
    {
        var e = email?.Trim().ToLowerInvariant();
        if (e is null || e.Length is < 3 or > 254) return null;
        var at = e.IndexOf('@');
        if (at < 1 || at != e.LastIndexOf('@') || at == e.Length - 1 || e.Any(char.IsWhiteSpace)) return null;
        return e;
    }

    private static string Hash(string email, string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{email}\n{code}")));

    private static EmailMessage Compose(string email, string code, string link, bool english)
    {
        var spaced = $"{code[..3]} {code[3..]}";
        var minutes = (int)CodeLifetime.TotalMinutes;
        var (subject, intro, orLink, button, ignore) = english
            ? ($"Your Stonks code: {spaced}",
               "Enter this code in Stonks to sign in:",
               "Or open the link in the browser you want to sign in with:",
               "Sign in to Stonks",
               $"The code works for {minutes} minutes and only once. If you didn't ask for it, ignore this email.")
            : ($"Din Stonks-kode: {spaced}",
               "Skriv koden i Stonks for at logge ind:",
               "Eller åbn linket i den browser, du vil logge ind i:",
               "Log ind i Stonks",
               $"Koden virker i {minutes} minutter og kun én gang. Har du ikke bedt om den, kan du se bort fra mailen.");

        var text = $"{intro}\n\n{spaced}\n\n{orLink}\n{link}\n\n{ignore}\n";
        var l = WebUtility.HtmlEncode(link);
        var html = $"""
            <div style="font-family:-apple-system,Segoe UI,Roboto,sans-serif;max-width:420px;margin:0 auto;padding:24px;color:#14213d">
              <p style="font-size:16px">{WebUtility.HtmlEncode(intro)}</p>
              <p style="font-size:34px;font-weight:700;letter-spacing:6px;margin:16px 0">{spaced}</p>
              <p style="font-size:14px;color:#55607a">{WebUtility.HtmlEncode(orLink)}</p>
              <p><a href="{l}" style="display:inline-block;background:#1f6f54;color:#fff;text-decoration:none;padding:12px 20px;border-radius:10px;font-weight:600">{WebUtility.HtmlEncode(button)}</a></p>
              <p style="font-size:13px;color:#7a8499">{WebUtility.HtmlEncode(ignore)}</p>
            </div>
            """;
        return new EmailMessage(email, subject, text, html);
    }
}
