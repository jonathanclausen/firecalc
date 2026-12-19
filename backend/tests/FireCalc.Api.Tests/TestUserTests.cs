using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace FireCalc.Api.Tests;

public class TestUserTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string TestEmail = "owner150@example.com";

    private HttpClient Admin() => factory.CreateClientFor(subject: "admin-sub");

    private static async Task<string> Id(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

    [Fact]
    public async Task An_admin_copies_their_data_to_a_test_user_without_names_notes_or_real_amounts()
    {
        var admin = Admin();
        await admin.PutAsJsonAsync("/api/me/profile", new { birthDate = "1990-03-14" });
        var savings = await Id(await admin.PostAsJsonAsync("/api/accounts", new { name = "Opsparing hos Lunar til Sofie", type = "savings" }));
        await admin.PutAsJsonAsync($"/api/accounts/{savings}/balances", new { date = "2026-09-30", balance = 100_000m });
        await admin.PutAsJsonAsync($"/api/accounts/{savings}/balances", new { date = "2026-10-31", balance = 200_000m });
        var depot = await Id(await admin.PostAsJsonAsync("/api/accounts", new { name = "Nordnet Jonas", type = "investment" }));
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync($"/api/accounts/{depot}/transactions",
            new { date = "2026-01-05", type = "deposit", amount = 50_000m, note = "Fra mormor" })).StatusCode);
        var home = await Id(await admin.PostAsJsonAsync("/api/homes", new { name = "Vestergade 12" }));
        await admin.PutAsJsonAsync($"/api/homes/{home}/values", new { date = "2026-06-01", value = 3_000_000m });
        await admin.PutAsJsonAsync("/api/goal", new { targetAmount = 8_000_000m });
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/scenarios", new
        {
            name = "Barsel med Sofie", monthlySavings = 10_000m, investmentReturnPct = 7m, savingsReturnPct = 1m, homeGrowthPct = 2m,
            inflationPct = 2m, fireAge = 50m, yearlySpending = 300_000m, withdrawalPct = 4m,
            events = new object[] { new { kind = "lumpSum", age = 40m, amount = -200_000m } },
        })).StatusCode);

        var res = await admin.PostAsJsonAsync("/api/admin/test-user", new { email = TestEmail });
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        var result = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(result.GetProperty("created").GetBoolean());
        Assert.Equal(2, result.GetProperty("accounts").GetInt32());

        // Signing in with the email takes the copy over.
        var tester = factory.CreateClientFor(email: TestEmail, subject: "tester-sub");
        var me = await tester.GetFromJsonAsync<JsonElement>("/api/me");
        Assert.Equal("1990-07-01", me.GetProperty("birthDate").GetString());

        var raw = await tester.GetStringAsync("/api/accounts");
        Assert.DoesNotContain("Lunar", raw);
        Assert.DoesNotContain("Jonas", raw);
        var accounts = JsonDocument.Parse(raw).RootElement.EnumerateArray().ToList();
        Assert.Contains(accounts, a => a.GetProperty("name").GetString() == "Opsparing");
        Assert.Contains(accounts, a => a.GetProperty("name").GetString() == "Aktiedepot");

        // Amounts are the real ones times one hidden factor: alike, but not the same.
        var copySavings = accounts.Single(a => a.GetProperty("name").GetString() == "Opsparing").GetProperty("id").GetString();
        var balances = await tester.GetFromJsonAsync<JsonElement[]>($"/api/accounts/{copySavings}/balances");
        var factor = balances!.Single(b => b.GetProperty("date").GetString() == "2026-09-30").GetProperty("balance").GetDecimal() / 100_000m;
        Assert.InRange(factor, 0.7m, 1.3m);
        var later = balances!.Single(b => b.GetProperty("date").GetString() == "2026-10-31").GetProperty("balance").GetDecimal();
        Assert.InRange(later, 200_000m * factor - 1, 200_000m * factor + 1);

        var copyDepot = accounts.Single(a => a.GetProperty("name").GetString() == "Aktiedepot").GetProperty("id").GetString();
        var transactions = await tester.GetStringAsync($"/api/accounts/{copyDepot}/transactions");
        Assert.DoesNotContain("mormor", transactions);

        var homes = await tester.GetStringAsync("/api/homes");
        Assert.DoesNotContain("Vestergade", homes);
        var scenarios = await tester.GetStringAsync("/api/scenarios");
        Assert.DoesNotContain("Sofie", scenarios);
        Assert.Contains("Scenarie 1", scenarios);

        // The admin's own data is untouched.
        Assert.Contains("Lunar", await admin.GetStringAsync("/api/accounts"));

        // Copying again replaces the test user's data instead of adding to it.
        var again = await (await admin.PostAsJsonAsync("/api/admin/test-user", new { email = TestEmail })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(again.GetProperty("created").GetBoolean());
        Assert.Equal(2, (await tester.GetFromJsonAsync<JsonElement[]>("/api/accounts"))!.Length);

        // Test users are listed for the admin but left out of the totals.
        var overview = await admin.GetFromJsonAsync<JsonElement>("/api/admin/overview");
        var users = overview.GetProperty("users").EnumerateArray().ToList();
        Assert.True(users.Single(u => u.GetProperty("email").GetString() == TestEmail).GetProperty("isTestUser").GetBoolean());
        Assert.Equal(users.Count - 1, overview.GetProperty("totals").GetProperty("users").GetInt32());
    }

    [Fact]
    public async Task A_real_users_data_is_never_overwritten()
    {
        var member = factory.CreateClientFor(email: ApiFactory.MemberEmail, subject: "member-sub");
        await member.GetAsync("/api/me");

        var admin = Admin();
        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PostAsJsonAsync("/api/admin/test-user", new { email = ApiFactory.MemberEmail })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync("/api/admin/test-user", new { email = ApiFactory.OwnerEmail })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync("/api/admin/test-user", new { email = "not an email" })).StatusCode);

        // Only admins can make one.
        Assert.Equal(HttpStatusCode.NotFound,
            (await member.PostAsJsonAsync("/api/admin/test-user", new { email = "owner151@example.com" })).StatusCode);
    }
}
