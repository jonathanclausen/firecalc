using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;

namespace FireCalc.Api.Tests;

/// <summary>App registration is limited per caller, so one caller can't block everyone else.</summary>
public class RateLimitTests(RateLimitTests.Factory factory) : IClassFixture<RateLimitTests.Factory>
{
    public class Factory : ApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("RateLimit:OAuthRegister", "2");
        }
    }

    private Task<HttpResponseMessage> Register(string address)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-FireCalc-Client-Ip", address);
        return client.PostAsJsonAsync("/oauth/register", new { client_name = "App", redirect_uris = new[] { "https://claude.ai/cb" } });
    }

    [Fact]
    public async Task Registration_is_limited_per_caller()
    {
        Assert.Equal(HttpStatusCode.Created, (await Register("203.0.113.1")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Register("203.0.113.1")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Register("203.0.113.1")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Register("203.0.113.2")).StatusCode);
    }
}
