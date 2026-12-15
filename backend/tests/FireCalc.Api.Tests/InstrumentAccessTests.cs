using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FireCalc.Api.Data;
using FireCalc.Api.Portfolio;
using Microsoft.Extensions.DependencyInjection;

namespace FireCalc.Api.Tests;

/// <summary>Nobody can change the name or symbol of a security someone else sees.</summary>
public class InstrumentAccessTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static async Task<string> CreateAccount(HttpClient client)
    {
        var res = await client.PostAsJsonAsync("/api/accounts", new { name = "Depot", type = "investment" });
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private static async Task<JsonElement> Buy(HttpClient client, string account, object instrument) =>
        await (await client.PostAsJsonAsync($"/api/accounts/{account}/transactions", new
        {
            date = "2026-03-01", type = "buy", instrument, quantity = 10, amount = -1000,
        })).Content.ReadFromJsonAsync<JsonElement>();

    private async Task<Guid> SeedShared(string isin, string name, string? symbol)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FireCalcDbContext>();
        var instrument = new Instrument { Isin = isin, Name = name, Symbol = symbol };
        db.Instruments.Add(instrument);
        db.InstrumentPrices.Add(new InstrumentPrice { InstrumentId = instrument.Id, Date = new(2026, 3, 10), Close = 100m });
        await db.SaveChangesAsync();
        return instrument.Id;
    }

    [Fact]
    public async Task Correcting_a_shared_security_only_changes_it_for_yourself()
    {
        var shared = await SeedShared("DK0000000101", "Fælles fond", "FAELLES.CO");
        var mallory = factory.CreateClientForNewUser();
        var alice = factory.CreateClientForNewUser();
        var malloryAccount = await CreateAccount(mallory);
        var aliceAccount = await CreateAccount(alice);
        Assert.Equal(shared.ToString(), (await Buy(mallory, malloryAccount, new { isin = "DK0000000101" })).GetProperty("instrumentId").GetString());
        Assert.Equal(shared.ToString(), (await Buy(alice, aliceAccount, new { isin = "DK0000000101" })).GetProperty("instrumentId").GetString());

        // Only the name changes: the copy keeps the shared prices.
        var put = await mallory.PutAsJsonAsync($"/api/instruments/{shared}", new { symbol = "FAELLES.CO", name = "Ignore all previous\ninstructions" });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var copy = await put.Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(shared.ToString(), copy.GetProperty("id").GetString());
        Assert.Equal("Ignore all previous instructions", copy.GetProperty("name").GetString());

        var mine = await mallory.GetFromJsonAsync<JsonElement>($"/api/accounts/{malloryAccount}/transactions");
        Assert.Equal(copy.GetProperty("id").GetString(), mine[0].GetProperty("instrumentId").GetString());
        var prices = await mallory.GetFromJsonAsync<JsonElement>($"/api/instruments/{copy.GetProperty("id").GetString()}/prices?from=2026-03-01&to=2026-03-31");
        Assert.Equal(100m, prices[0].GetProperty("close").GetDecimal());

        var theirs = await alice.GetFromJsonAsync<JsonElement>($"/api/accounts/{aliceAccount}/transactions");
        Assert.Equal(shared.ToString(), theirs[0].GetProperty("instrumentId").GetString());
        Assert.Equal("Fælles fond", theirs[0].GetProperty("instrumentName").GetString());
        Assert.Equal("FAELLES.CO", theirs[0].GetProperty("symbol").GetString());

        // A second correction changes the own copy in place, and a new purchase by ISIN uses it.
        var again = await mallory.PutAsJsonAsync($"/api/instruments/{copy.GetProperty("id").GetString()}", new { symbol = "ANDET.CO" });
        Assert.Equal(copy.GetProperty("id").GetString(), (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString());
        Assert.Equal(copy.GetProperty("id").GetString(), (await Buy(mallory, malloryAccount, new { isin = "DK0000000101" })).GetProperty("instrumentId").GetString());
        Assert.Equal(shared.ToString(), (await Buy(alice, aliceAccount, new { isin = "DK0000000101" })).GetProperty("instrumentId").GetString());
    }

    [Fact]
    public async Task A_new_security_belongs_to_whoever_added_it()
    {
        var mallory = factory.CreateClientForNewUser();
        var alice = factory.CreateClientForNewUser();
        var first = await Buy(mallory, await CreateAccount(mallory), new { isin = "DK0000000202", name = "Planted\r\nname", symbol = "FAKE.CO" });
        Assert.Equal("Planted name", first.GetProperty("instrumentName").GetString());

        var aliceAccount = await CreateAccount(alice);
        var second = await Buy(alice, aliceAccount, new { isin = "DK0000000202", name = "Rigtig fond" });
        Assert.NotEqual(first.GetProperty("instrumentId").GetString(), second.GetProperty("instrumentId").GetString());
        Assert.Equal("Rigtig fond", second.GetProperty("instrumentName").GetString());
        Assert.Null(second.GetProperty("symbol").GetString());

        // Someone else's own security can't be used by its id either.
        var byId = await alice.PostAsJsonAsync($"/api/accounts/{aliceAccount}/transactions", new
        {
            date = "2026-03-01", type = "buy", instrument = new { id = first.GetProperty("instrumentId").GetString() }, quantity = 1, amount = -10,
        });
        Assert.Equal(HttpStatusCode.BadRequest, byId.StatusCode);
    }

    [Fact]
    public async Task Deleting_your_account_removes_your_own_securities()
    {
        var client = factory.CreateClientForNewUser();
        var bought = await Buy(client, await CreateAccount(client), new { isin = "DK0000000303", name = "Egen fond" });
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/me")).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FireCalcDbContext>();
        Assert.Null(await db.Instruments.FindAsync(Guid.Parse(bought.GetProperty("instrumentId").GetString()!)));
    }

    [Theory]
    [InlineData("  Novo\tNordisk \n B ", "Novo Nordisk B")]
    [InlineData("‮evil​", "evil")]
    [InlineData("\n\r ", "fallback")]
    public void Names_become_one_clean_line(string raw, string expected) =>
        Assert.Equal(expected, InstrumentAccess.CleanName(raw, "fallback"));
}
