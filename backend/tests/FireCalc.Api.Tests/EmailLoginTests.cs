using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using FireCalc.Api.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace FireCalc.Api.Tests;

/// <summary>Sign-in with a code sent by email.</summary>
public partial class EmailLoginTests(EmailLoginTests.Factory factory) : IClassFixture<EmailLoginTests.Factory>
{
    public class Factory : ApiFactory
    {
        public FakeEmail Email { get; } = new();
        public FakeFirebase Firebase { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Email:SmtpHost", "smtp.example.com");
            builder.UseSetting("Email:From", "Stonks <login@example.com>");
            builder.UseSetting("RateLimit:EmailCodeSend", "1000");
            builder.UseSetting("RateLimit:EmailCodeVerify", "1000");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IEmailSender>(Email);
                services.AddSingleton<IFirebaseAdmin>(Firebase);
            });
        }
    }

    public class FakeEmail : IEmailSender
    {
        public ConcurrentQueue<EmailMessage> Sent { get; } = new();
        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            Sent.Enqueue(message);
            return Task.CompletedTask;
        }
    }

    public class FakeFirebase : IFirebaseAdmin
    {
        public Task<string> GetOrCreateVerifiedUserAsync(string email, CancellationToken ct) => Task.FromResult("uid-" + email);
        public Task<string> CreateCustomTokenAsync(string uid, CancellationToken ct) => Task.FromResult("token-for-" + uid);
    }

    [GeneratedRegex(@"\b(\d{3}) (\d{3})\b")]
    private static partial Regex CodePattern();

    private async Task<string> SendCode(string email)
    {
        var before = factory.Email.Sent.Count;
        var response = await factory.CreateClient().PostAsJsonAsync("/api/auth/email-code", new { email, lang = "da" });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(before + 1, factory.Email.Sent.Count);
        var mail = factory.Email.Sent.Last();
        Assert.Equal(email.Trim().ToLowerInvariant(), mail.To);
        var m = CodePattern().Match(mail.Subject);
        Assert.True(m.Success, mail.Subject);
        return m.Groups[1].Value + m.Groups[2].Value;
    }

    private Task<HttpResponseMessage> Verify(string email, string code) =>
        factory.CreateClient().PostAsJsonAsync("/api/auth/email-code/verify", new { email, code });

    [Fact]
    public async Task Right_code_gives_a_firebase_token_once()
    {
        var code = await SendCode(" Owner@Example.com ");
        Assert.Contains($"loginCode={code}", factory.Email.Sent.Last().Text);

        var ok = await Verify("owner@example.com", code);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var body = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("token-for-uid-owner@example.com", body.GetProperty("token").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await Verify("owner@example.com", code)).StatusCode);
    }

    [Fact]
    public async Task Five_wrong_guesses_end_the_code()
    {
        var code = await SendCode("owner1@example.com");
        var wrong = code == "000000" ? "111111" : "000000";
        for (var i = 0; i < EmailLogin.MaxAttempts; i++)
            Assert.Equal(HttpStatusCode.BadRequest, (await Verify("owner1@example.com", wrong)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Verify("owner1@example.com", code)).StatusCode);
    }

    [Fact]
    public async Task Addresses_without_access_get_no_email_but_the_same_answer()
    {
        var before = factory.Email.Sent.Count;
        var response = await factory.CreateClient().PostAsJsonAsync("/api/auth/email-code", new { email = "stranger@example.com" });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(before, factory.Email.Sent.Count);
    }

    [Fact]
    public async Task Asking_again_at_once_sends_no_second_email()
    {
        await SendCode("owner2@example.com");
        var before = factory.Email.Sent.Count;
        var again = await factory.CreateClient().PostAsJsonAsync("/api/auth/email-code", new { email = "owner2@example.com" });
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(before, factory.Email.Sent.Count);
    }

    [Fact]
    public async Task Says_codes_are_on_once_mail_is_set_up()
    {
        var body = await factory.CreateClient().GetFromJsonAsync<JsonElement>("/api/auth/email-code");
        Assert.True(body.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Not_an_email_is_rejected()
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/api/auth/email-code", new { email = "nope" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
