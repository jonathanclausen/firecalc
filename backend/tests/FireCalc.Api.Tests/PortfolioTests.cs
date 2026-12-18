using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FireCalc.Api.Data;
using FireCalc.Api.Portfolio;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FireCalc.Api.Tests;

public class PortfolioTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient NewOwner() => factory.CreateClientForNewUser();

    // Header and row shapes copied from a real Nordnet export (Danish, UTF-16, tab-separated).
    private const string Header =
        "Id\tBogføringsdag\tHandelsdag\tValørdag\tDepot\tTransaktionstype\tVærdipapirer\tVærdipapirtype\tISIN\tAntal\tKurs\tRente\tSamlede afgifter\tValuta\tBeløb\tValuta\tIndkøbsværdi\tValuta\tResultat\tValuta\tTotalt antal\tSaldo\tVekslingskurs\tTransaktionstekst\tMakuleringsdato\tNotanummer\tVerifikationsnummer\tKurtage\tValuta";

    private static string Row(string id, string date, string type, string name, string isin, string qty, string price, string amount, string cancelled = "") =>
        $"{id}\t{date}\t{date}\t{date}\t9999\t{type}\t{name}\tAktier\t{isin}\t{qty}\t{price}\t0\t0\tDKK\t{amount}\tDKK\t0\tDKK\t0\tDKK\t0\t0\t1\t\t{cancelled}\t1\t1\t0\tDKK";

    private static byte[] Utf16(params string[] lines) =>
        [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(string.Join("\r\n", lines) + "\r\n")];

    private static readonly byte[] Export = Utf16(
        Header,
        Row("105", "2026-03-02", "UDBYTTE", "NOVO B", "DK0062498333", "10", "5", "50"),
        Row("104", "2026-02-20", "SOLGT", "NOVO B", "DK0062498333", "5", "450", "2.250"),
        Row("103", "2026-02-10", "KØBT", "TSLA", "US88160R1014", "2", "200", "-2.800,00"),
        Row("102", "2026-02-02", "KØBT", "NOVO B", "DK0062498333", "15", "400", "-6.000"),
        Row("101", "2026-02-02", "KØBT", "NOVO B", "DK0062498333", "1", "400", "-400", cancelled: "2026-02-03"),
        Row("100", "2026-02-01", "INDBETALING", "", "", "NA", "NA", "10.000"),
        "");

    private static async Task<string> CreateAccount(HttpClient client, string name = "Nordnet", string type = "investment", string? taxType = null)
    {
        var res = await client.PostAsJsonAsync("/api/accounts", new { name, type, taxType });
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private static Task<HttpResponseMessage> Import(HttpClient client, string accountId, byte[] file, bool commit)
    {
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return client.PostAsync($"/api/accounts/{accountId}/import/nordnet?commit={commit.ToString().ToLowerInvariant()}", content);
    }

    private void SeedPrices()
    {
        var m = factory.MarketData;
        m.Search["DK0062498333"] = [new("NOVO-B.ST", "Novo (Stockholm)", "STO", "EQUITY"), new("NOVO-B.CO", "Novo Nordisk B", "CPH", "EQUITY")];
        m.Search["US88160R1014"] = [new("TSLA", "Tesla", "NMS", "EQUITY")];
        m.Prices["NOVO-B.CO"] = new("DKK", [new(new(2026, 3, 9), 480m), new(new(2026, 3, 10), 500m)]);
        m.Prices["TSLA"] = new("USD", [new(new(2026, 3, 9), 210m), new(new(2026, 3, 10), 200m)]);
        m.Fx["USD"] = [new(new(2026, 3, 9), 7m), new(new(2026, 3, 10), 7m)];
    }

    [Fact]
    public void Parser_reads_a_danish_utf16_export()
    {
        var result = NordnetCsv.Parse(Export, "DKK");

        Assert.Null(result.Error);
        Assert.Equal(5, result.Rows.Count);
        Assert.Contains(result.Skipped, s => s.Reason.Contains("Cancelled"));

        var buy = result.Rows.Single(r => r.ExternalId == "103");
        Assert.Equal(TransactionType.Buy, buy.Type);
        Assert.Equal(new DateOnly(2026, 2, 10), buy.Date);
        Assert.Equal("US88160R1014", buy.Isin);
        Assert.Equal(2m, buy.Quantity);
        Assert.Equal(-2800m, buy.Amount);

        Assert.Equal(TransactionType.Sell, result.Rows.Single(r => r.ExternalId == "104").Type);
        Assert.Equal(TransactionType.Dividend, result.Rows.Single(r => r.ExternalId == "105").Type);
        var deposit = result.Rows.Single(r => r.ExternalId == "100");
        Assert.Equal(TransactionType.Deposit, deposit.Type);
        Assert.Equal(10000m, deposit.Amount);
        Assert.Null(deposit.Isin);
    }

    [Fact]
    public void Parser_reads_the_older_latin1_semicolon_export()
    {
        var text = "Id;Bogføringsdag;Handelsdag;Valørdag;Transaktionstype;Værdipapirer;Instrumenttype;ISIN;Antal;Kurs;Rente;Afgifter;Beløb;Valuta\n"
            + "123456789;2019-01-02;2019-01-02;2019-01-04;KØBT;DANSKE;Aktie;DK0010274414;10;100,00;0,00;29,00;-1.029,00;DKK\n";
        var result = NordnetCsv.Parse(Encoding.Latin1.GetBytes(text), "DKK");

        var row = Assert.Single(result.Rows);
        Assert.Equal(TransactionType.Buy, row.Type);
        Assert.Equal(-1029m, row.Amount);
    }

    [Theory]
    [InlineData("UDBYTTESKAT", TransactionType.Tax)]
    [InlineData("HÆVNING", TransactionType.Withdrawal)]
    [InlineData("INDSÆTTELSE", TransactionType.Deposit)]
    [InlineData("DEBITRENTE", TransactionType.Interest)]
    [InlineData("KÖPT", TransactionType.Buy)]
    [InlineData("SÅLT", TransactionType.Sell)]
    public void Transaction_types_are_classified(string raw, TransactionType expected) =>
        Assert.Equal(expected, NordnetCsv.Classify(raw, -1, 0, false));

    [Fact]
    public void Calculator_uses_average_cost_and_carries_cost_through_a_split()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        PortfolioTransaction Tx(int day, TransactionType type, Guid? id, decimal qty, decimal amount) =>
            new() { Date = new(2026, 1, day), Type = type, InstrumentId = id, Quantity = qty, Amount = amount, CreatedAt = DateTimeOffset.UnixEpoch.AddMinutes(day) };

        var result = PortfolioCalculator.Calculate(
        [
            Tx(1, TransactionType.Deposit, null, 0, 5000),
            Tx(2, TransactionType.Buy, a, 10, -1000),
            Tx(3, TransactionType.Buy, a, 10, -2000),
            Tx(4, TransactionType.Sell, a, 5, 1000),
            // A split booked as the old line out and the new line in.
            Tx(5, TransactionType.SecurityIn, b, 30, 0),
            Tx(5, TransactionType.SecurityOut, a, 15, 0),
            Tx(6, TransactionType.Dividend, b, 0, 90),
            Tx(6, TransactionType.Tax, b, 0, -24),
        ], new DateOnly(2026, 12, 31));

        Assert.Equal(5000 - 1000 - 2000 + 1000 + 90 - 24, result.Cash);
        Assert.Equal(5000, result.NetDeposits);
        Assert.Equal(250, result.RealizedGain); // 1000 received for 5 shares that cost 150 each.
        var newLine = result.Holdings.Single(h => h.InstrumentId == b);
        Assert.Equal(30, newLine.Quantity);
        Assert.Equal(2250, newLine.CostBasis);
        Assert.Equal(66, newLine.Dividends);
        Assert.Equal(0, result.Holdings.Single(h => h.InstrumentId == a).Quantity);
    }

    [Fact]
    public async Task Import_previews_then_saves_and_skips_rows_already_imported()
    {
        var client = NewOwner();
        var account = await CreateAccount(client);

        var preview = await (await Import(client, account, Export, commit: false)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(preview.GetProperty("committed").GetBoolean());
        Assert.Equal(5, preview.GetProperty("new").GetInt32());
        Assert.Empty(await client.GetFromJsonAsync<JsonElement[]>($"/api/accounts/{account}/transactions") ?? []);

        var saved = await (await Import(client, account, Export, commit: true)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(saved.GetProperty("committed").GetBoolean());
        Assert.Equal(5, (await client.GetFromJsonAsync<JsonElement[]>($"/api/accounts/{account}/transactions"))!.Length);

        var again = await (await Import(client, account, Export, commit: true)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, again.GetProperty("new").GetInt32());
        Assert.Equal(5, again.GetProperty("duplicates").GetInt32());
    }

    [Fact]
    public async Task Import_rejects_files_that_are_not_nordnet_exports()
    {
        var client = NewOwner();
        var account = await CreateAccount(client);
        var res = await Import(client, account, Encoding.UTF8.GetBytes("foo,bar\n1,2\n"), commit: false);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Transactions_only_go_into_investment_accounts()
    {
        var client = NewOwner();
        var savings = await CreateAccount(client, "Opsparing", "savings");
        var res = await client.PostAsJsonAsync($"/api/accounts/{savings}/transactions", new { date = "2026-01-01", type = "deposit", amount = 100 });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Portfolio_values_positions_with_prices_and_exchange_rates()
    {
        SeedPrices();
        var client = NewOwner();
        var account = await CreateAccount(client);
        await Import(client, account, Export, commit: true);

        var portfolio = await client.GetFromJsonAsync<JsonElement>("/api/portfolio?date=2026-03-10");
        var acc = Assert.Single(portfolio.GetProperty("accounts").EnumerateArray());
        var positions = acc.GetProperty("positions").EnumerateArray().ToList();

        // 10 Novo at 500 kr, and 2 Tesla at 200 USD × 7.
        var novo = positions.Single(p => p.GetProperty("isin").GetString() == "DK0062498333");
        Assert.Equal("NOVO-B.CO", novo.GetProperty("symbol").GetString());
        Assert.Equal(5000m, novo.GetProperty("value").GetDecimal());
        Assert.Equal(4000m, novo.GetProperty("costBasis").GetDecimal());
        Assert.Equal(200m, novo.GetProperty("dayChange").GetDecimal());
        var tesla = positions.Single(p => p.GetProperty("isin").GetString() == "US88160R1014");
        Assert.Equal(2800m, tesla.GetProperty("value").GetDecimal());
        Assert.Equal("USD", tesla.GetProperty("currency").GetString());

        // Cash: 10.000 in, 6.000 + 2.800 out, 2.250 + 50 back.
        Assert.Equal(3500m, acc.GetProperty("cash").GetDecimal());
        Assert.Equal(11300m, acc.GetProperty("value").GetDecimal());
        Assert.Equal(1300m, acc.GetProperty("growth").GetDecimal());
        Assert.Equal(250m, acc.GetProperty("realizedGain").GetDecimal());
        Assert.Equal(11300m, portfolio.GetProperty("value").GetDecimal());

        var values = await client.GetFromJsonAsync<JsonElement>("/api/portfolio/values?date=2026-03-10");
        Assert.Equal(11300m, values[0].GetProperty("value").GetDecimal());
    }

    [Fact]
    public async Task Prices_fetched_in_the_last_hours_are_not_fetched_again()
    {
        SeedPrices();
        var client = NewOwner();
        var account = await CreateAccount(client);
        await Import(client, account, Export, commit: true);
        await client.GetFromJsonAsync<JsonElement>("/api/portfolio?date=2026-03-10");

        var before = factory.MarketData.PriceRequests;
        await client.GetFromJsonAsync<JsonElement>("/api/portfolio?date=2026-03-10");
        await client.GetFromJsonAsync<JsonElement>("/api/portfolio/history");
        await client.GetFromJsonAsync<JsonElement>("/api/dashboard");
        Assert.Equal(before, factory.MarketData.PriceRequests);
    }

    private async Task SetPricesCheckedAt(string instrumentId, DateTimeOffset at)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FireCalcDbContext>();
        var id = Guid.Parse(instrumentId);
        await db.Instruments.Where(i => i.Id == id).ExecuteUpdateAsync(s => s.SetProperty(i => i.PricesCheckedAt, at));
    }

    [Fact]
    public async Task Old_prices_are_brought_up_to_date_before_answering()
    {
        var m = factory.MarketData;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        m.Prices["AGE.CO"] = new("DKK", [new(today.AddDays(-30), 100m), new(today.AddDays(-1), 110m)]);
        var client = NewOwner();
        var account = await CreateAccount(client);
        var tx = await (await client.PostAsJsonAsync($"/api/accounts/{account}/transactions", new
        {
            date = today.AddDays(-30).ToString("yyyy-MM-dd"), type = "buy", instrument = new { symbol = "AGE.CO", name = "Old prices" }, quantity = 10, amount = -1000,
        })).Content.ReadFromJsonAsync<JsonElement>();
        var instrumentId = tx.GetProperty("instrumentId").GetString()!;
        static decimal Value(JsonElement p) => p.GetProperty("accounts")[0].GetProperty("positions")[0].GetProperty("value").GetDecimal();
        Assert.Equal(1100m, Value(await client.GetFromJsonAsync<JsonElement>("/api/portfolio")));

        Assert.False((await client.GetFromJsonAsync<JsonElement>("/api/prices/status")).GetProperty("fetching").GetBoolean());

        // Seven hours later the source has a new close: the page shows it, never the old one, and the
        // app can tell beforehand that it will wait for it.
        await SetPricesCheckedAt(instrumentId, DateTimeOffset.UtcNow.AddHours(-7));
        Assert.True((await client.GetFromJsonAsync<JsonElement>("/api/prices/status")).GetProperty("fetching").GetBoolean());
        m.Prices["AGE.CO"] = new("DKK", [new(today.AddDays(-30), 100m), new(today.AddDays(-1), 110m), new(today, 130m)]);
        Assert.Equal(1300m, Value(await client.GetFromJsonAsync<JsonElement>("/api/portfolio")));
        Assert.False((await client.GetFromJsonAsync<JsonElement>("/api/prices/status")).GetProperty("fetching").GetBoolean());
    }

    [Fact]
    public async Task A_fresh_start_does_not_fetch_exchange_rates_already_stored_for_today()
    {
        var m = factory.MarketData;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var latest = today.DayOfWeek switch { DayOfWeek.Saturday => today.AddDays(-1), DayOfWeek.Sunday => today.AddDays(-2), _ => today };
        // A currency no other test uses, as rates are shared by everyone.
        m.Prices["FXW.IC"] = new("ISK", [new(today.AddDays(-30), 100m), new(today, 100m)]);
        m.Fx["ISK"] = [new(today.AddDays(-30), 0.6m), new(latest, 0.6m)];
        var client = NewOwner();
        var account = await CreateAccount(client);
        await client.PostAsJsonAsync($"/api/accounts/{account}/transactions", new
        {
            date = today.AddDays(-30).ToString("yyyy-MM-dd"), type = "buy", instrument = new { symbol = "FXW.IC", name = "Icelandic share" }, quantity = 10, amount = -600,
        });
        await client.GetFromJsonAsync<JsonElement>("/api/portfolio");

        // A new server remembers no checks, but today's rate is already stored.
        var state = factory.Services.GetRequiredService<PriceRefreshState>();
        state.FxCheckedAt.Clear();
        var before = m.FxRequests;
        Assert.False((await client.GetFromJsonAsync<JsonElement>("/api/prices/status")).GetProperty("fetching").GetBoolean());
        await client.GetFromJsonAsync<JsonElement>("/api/portfolio");
        Assert.Equal(before, m.FxRequests);

        // Rates that stop before the latest trading day are fetched again.
        state.FxCheckedAt.Clear();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FireCalcDbContext>();
            await db.FxRates.Where(r => r.Currency == "ISK" && r.Date == latest).ExecuteDeleteAsync();
        }
        Assert.True((await client.GetFromJsonAsync<JsonElement>("/api/prices/status")).GetProperty("fetching").GetBoolean());
        await client.GetFromJsonAsync<JsonElement>("/api/portfolio");
        Assert.Equal(before + 1, m.FxRequests);
    }

    [Fact]
    public async Task Positions_without_a_price_fall_back_to_cost()
    {
        var client = NewOwner();
        var account = await CreateAccount(client);
        var res = await client.PostAsJsonAsync($"/api/accounts/{account}/transactions", new
        {
            date = "2026-01-05",
            type = "buy",
            instrument = new { symbol = "NOPRICE.CO", name = "Unknown fund" },
            quantity = 4,
            amount = -1000,
        });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var portfolio = await client.GetFromJsonAsync<JsonElement>("/api/portfolio?date=2026-03-10");
        var position = portfolio.GetProperty("accounts")[0].GetProperty("positions")[0];
        Assert.True(position.GetProperty("priceMissing").GetBoolean());
        Assert.Equal(1000m, position.GetProperty("value").GetDecimal());
    }

    [Fact]
    public async Task Manual_transactions_can_be_edited_and_deleted_and_validate_signs()
    {
        var client = NewOwner();
        var account = await CreateAccount(client);

        var bad = await client.PostAsJsonAsync($"/api/accounts/{account}/transactions", new { date = "2026-01-05", type = "buy", instrument = new { symbol = "AAA" }, quantity = 1, amount = 100 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var created = await (await client.PostAsJsonAsync($"/api/accounts/{account}/transactions", new { date = "2026-01-05", type = "deposit", amount = 100 }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("id").GetString();

        var edit = await client.PutAsJsonAsync($"/api/transactions/{id}", new { date = "2026-01-06", type = "deposit", amount = 200, note = "løn" });
        Assert.Equal(200m, (await edit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("amount").GetDecimal());

        var other = NewOwner();
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/transactions/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/accounts/{account}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/transactions/{id}")).StatusCode);
    }

    [Fact]
    public async Task Correcting_a_symbol_fetches_prices_for_the_new_one()
    {
        var client = NewOwner();
        var account = await CreateAccount(client);
        var tx = await (await client.PostAsJsonAsync($"/api/accounts/{account}/transactions", new
        {
            date = "2026-03-01", type = "buy", instrument = new { isin = "DK0000000001", name = "Lokal fond" }, quantity = 10, amount = -1000,
        })).Content.ReadFromJsonAsync<JsonElement>();
        var instrumentId = tx.GetProperty("instrumentId").GetString();

        factory.MarketData.Prices["LOKAL.CO"] = new("DKK", [new(new(2026, 3, 10), 120m)]);
        var put = await client.PutAsJsonAsync($"/api/instruments/{instrumentId}", new { symbol = "lokal.co" });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var portfolio = await client.GetFromJsonAsync<JsonElement>("/api/portfolio?date=2026-03-10");
        Assert.Equal(1200m, portfolio.GetProperty("accounts")[0].GetProperty("positions")[0].GetProperty("value").GetDecimal());
    }

    [Fact]
    public async Task Setting_a_share_count_books_the_change_without_touching_cash()
    {
        var m = factory.MarketData;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        m.Prices["VWS.CO"] = new("DKK", [new(today.AddDays(-1), 100m), new(today, 110m)]);
        m.Prices["ERIC-B.ST"] = new("SEK", [new(today, 80m)]);
        m.Fx["SEK"] = [new(today.AddDays(-1), 0.6m)];
        var client = NewOwner();
        var account = await CreateAccount(client);

        var quote = await client.GetFromJsonAsync<JsonElement>("/api/instruments/quote?symbol=VWS.CO");
        Assert.Equal(110m, quote.GetProperty("price").GetDecimal());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/instruments/quote?symbol=NOPE")).StatusCode);

        // The first shares need what was paid, so the return means something.
        var missing = await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "VWS.CO", name = "Vestas" }, quantity = 10 });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        var first = await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "VWS.CO", name = "Vestas" }, quantity = 10, unitPrice = 90 });
        Assert.Equal(900m, (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("amount").GetDecimal());

        // Buying more without a price uses today's close.
        var more = await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "VWS.CO" }, quantity = 12 });
        Assert.Equal(220m, (await more.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("amount").GetDecimal());

        // Selling 6 for a total you type yourself.
        var sold = await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "VWS.CO" }, quantity = 6, amount = 600 });
        Assert.Equal(-6m, (await sold.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("change").GetDecimal());

        // A Swedish share priced in kronor is converted at the stored rate.
        var ericsson = await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "ERIC-B.ST" }, quantity = 2, unitPrice = 150 });
        Assert.Equal(180m, (await ericsson.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("amount").GetDecimal());

        var acc = (await client.GetFromJsonAsync<JsonElement>("/api/portfolio")).GetProperty("accounts")[0];
        var vestas = acc.GetProperty("positions").EnumerateArray().Single(p => p.GetProperty("symbol").GetString() == "VWS.CO");
        Assert.Equal(6m, vestas.GetProperty("quantity").GetDecimal());
        Assert.Equal(560m, vestas.GetProperty("costBasis").GetDecimal()); // (900 + 220) / 12 × 6
        Assert.Equal(0m, acc.GetProperty("cash").GetDecimal());
    }

    [Fact]
    public async Task Setting_a_share_count_without_any_price_asks_for_one()
    {
        var client = NewOwner();
        var account = await CreateAccount(client);
        await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "UNKNOWN.CO" }, quantity = 5, amount = 250 });

        var res = await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "UNKNOWN.CO" }, quantity = 8 });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("unitPrice", await res.Content.ReadAsStringAsync());

        var ok = await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "UNKNOWN.CO" }, quantity = 8, unitPrice = 52 });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        // A new GAK with the new count is enough when there is no price to trade at.
        var withGak = await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "UNKNOWN.CO" }, quantity = 10, averagePrice = 51 });
        Assert.Equal(HttpStatusCode.OK, withGak.StatusCode);
        var position = (await client.GetFromJsonAsync<JsonElement>("/api/portfolio")).GetProperty("accounts")[0].GetProperty("positions")[0];
        Assert.Equal(10m, position.GetProperty("quantity").GetDecimal());
        Assert.Equal(510m, position.GetProperty("costBasis").GetDecimal());
    }
    [Fact]
    public async Task A_purchase_date_converts_at_that_days_exchange_rate()
    {
        var m = factory.MarketData;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var bought = today.AddDays(-200);
        m.Prices["EQNR.OL"] = new("NOK", [new(today, 250m)]);
        m.Prices["DNB.OL"] = new("NOK", [new(today, 200m)]);
        m.Fx["NOK"] = [new(bought.AddDays(-1), 0.6m), new(today.AddDays(-1), 0.7m)];
        var client = NewOwner();
        var account = await CreateAccount(client);

        // Today's rate first, so the rates are already checked when the older date comes in.
        var dnb = await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "DNB.OL" }, quantity = 1, unitPrice = 200 });
        Assert.Equal(140m, (await dnb.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("amount").GetDecimal());

        var res = await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "EQNR.OL" }, quantity = 10, unitPrice = 150, date = bought });
        Assert.Equal(900m, (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("amount").GetDecimal()); // 10 × 150 × 0.60

        var acc = (await client.GetFromJsonAsync<JsonElement>("/api/portfolio")).GetProperty("accounts")[0];
        var equinor = acc.GetProperty("positions").EnumerateArray().Single(p => p.GetProperty("symbol").GetString() == "EQNR.OL");
        Assert.Equal(1750m, equinor.GetProperty("value").GetDecimal()); // 10 × 250 × 0.70
        Assert.Equal(850m, equinor.GetProperty("gain").GetDecimal()); // share and currency rise together

        var future = await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "EQNR.OL" }, quantity = 12, unitPrice = 150, date = today.AddDays(2) });
        Assert.Equal(HttpStatusCode.BadRequest, future.StatusCode);
    }
    [Fact]
    public async Task Correcting_the_average_price_rescales_what_was_paid()
    {
        var m = factory.MarketData;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        m.Prices["NESN.SW"] = new("CHF", [new(today, 30m)]);
        m.Fx["CHF"] = [new(today.AddDays(-1), 8m)];
        var client = NewOwner();
        var account = await CreateAccount(client);

        // A typo: 90 instead of 24.07, then 3 more bought at today's price.
        await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "NESN.SW" }, quantity = 537, unitPrice = 90 });
        await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "NESN.SW" }, quantity = 540 });

        var res = await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "NESN.SW" }, quantity = 540, averagePrice = 24.07m });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var acc = (await client.GetFromJsonAsync<JsonElement>("/api/portfolio")).GetProperty("accounts")[0];
        var position = acc.GetProperty("positions")[0];
        Assert.Equal(540m, position.GetProperty("quantity").GetDecimal());
        Assert.InRange(position.GetProperty("costBasis").GetDecimal(), 540 * 24.07m * 8 - 0.05m, 540 * 24.07m * 8 + 0.05m);
        Assert.Equal(0m, acc.GetProperty("cash").GetDecimal());
    }
    [Fact]
    public async Task The_average_price_of_imported_shares_can_be_corrected()
    {
        var client = NewOwner();
        var account = await CreateAccount(client);
        var file = Utf16(
            Header,
            Row("201", "2026-03-01", "KØBT", "NOVO B", "DK0062498333", "15", "400", "-6.000"),
            Row("200", "2023-03-30", "INDLÆG  OVERF.", "cBrain", "DK0060030286", "40", "0", "0"),
            "");
        await Import(client, account, file, commit: true);
        var cbrain = (await client.GetFromJsonAsync<JsonElement>("/api/portfolio")).GetProperty("accounts")[0]
            .GetProperty("positions").EnumerateArray().Single(p => p.GetProperty("isin").GetString() == "DK0060030286");
        Assert.Equal(0m, cbrain.GetProperty("costBasis").GetDecimal());

        var instrument = cbrain.GetProperty("instrumentId").GetString();
        var res = await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { id = instrument }, quantity = 40, averagePrice = 52.5m });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        // Importing the same file again keeps the correction, and no money moved.
        await Import(client, account, file, commit: true);
        var acc = (await client.GetFromJsonAsync<JsonElement>("/api/portfolio")).GetProperty("accounts")[0];
        var corrected = acc.GetProperty("positions").EnumerateArray().Single(p => p.GetProperty("isin").GetString() == "DK0060030286");
        Assert.Equal(2100m, corrected.GetProperty("costBasis").GetDecimal());
        Assert.Equal(-6000m, acc.GetProperty("cash").GetDecimal());

        // Correcting the bought shares keeps their cost in line with what Nordnet charged per share.
        var novo = acc.GetProperty("positions").EnumerateArray().Single(p => p.GetProperty("isin").GetString() == "DK0062498333");
        await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { id = novo.GetProperty("instrumentId").GetString() }, quantity = 15, averagePrice = 380 });
        var after = (await client.GetFromJsonAsync<JsonElement>("/api/portfolio")).GetProperty("accounts")[0]
            .GetProperty("positions").EnumerateArray().Single(p => p.GetProperty("isin").GetString() == "DK0062498333");
        Assert.Equal(5700m, after.GetProperty("costBasis").GetDecimal());

        // A purchase entered afterwards with an earlier date still adds to the corrected cost.
        await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { id = novo.GetProperty("instrumentId").GetString() }, quantity = 20, unitPrice = 420, date = new DateOnly(2026, 3, 2) });
        var later = (await client.GetFromJsonAsync<JsonElement>("/api/portfolio")).GetProperty("accounts")[0]
            .GetProperty("positions").EnumerateArray().Single(p => p.GetProperty("isin").GetString() == "DK0062498333");
        Assert.Equal(20m, later.GetProperty("quantity").GetDecimal());
        Assert.Equal(7800m, later.GetProperty("costBasis").GetDecimal()); // 5,700 + 5 × 420
    }
    // The shape of Saxo's export: one sheet, shared strings, dates as Excel serial numbers.
    private static byte[] SaxoXlsx(params object[][] rows) =>
        SaxoWorkbook(("Transaktioner", ["Kunde-id", "Handelsdato", "Valørdato", "Type", "Instrument", "Instrumentets ISIN", "Instrumentvaluta", "Børsbeskrivelse", "Instrumentsymbol", "Begivenhed", "Beløb", "Ordre-ID", "Omregningssats"], rows));

    private static byte[] SaxoWorkbook(params (string Name, string[] Header, object[][] Rows)[] sheets)
    {
        var strings = new List<string>();
        static string Ref(int col, int row) => (col < 26 ? $"{(char)('A' + col)}" : $"{(char)('A' + col / 26 - 1)}{(char)('A' + col % 26)}") + row;
        string Cell(object v, int col, int row)
        {
            var r = Ref(col, row);
            if (v is DateOnly d) return $"<x:c r=\"{r}\"><x:v>{d.ToDateTime(TimeOnly.MinValue).ToOADate()}</x:v></x:c>";
            if (v is decimal or int) return $"<x:c r=\"{r}\"><x:v>{Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)}</x:v></x:c>";
            if (v is null) return "";
            strings.Add((string)v);
            return $"<x:c r=\"{r}\" t=\"s\"><x:v>{strings.Count - 1}</x:v></x:c>";
        }
        const string ns = "xmlns:x=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
        var sheetXml = sheets.Select(sh =>
        {
            var sheetRows = new[] { sh.Header.Cast<object>().ToArray() }.Concat(sh.Rows)
                .Select((cells, i) => $"<x:row r=\"{i + 1}\">{string.Concat(cells.Select((c, col) => Cell(c, col, i + 1)))}</x:row>");
            return $"<x:worksheet {ns}><x:sheetData>{string.Concat(sheetRows)}</x:sheetData></x:worksheet>";
        }).ToList();
        var shared = $"<x:sst {ns}>{string.Concat(strings.Select(t => $"<x:si><x:t>{System.Security.SecurityElement.Escape(t)}</x:t></x:si>"))}</x:sst>";
        using var stream = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create))
        {
            void Add(string path, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(path).Open());
                w.Write(xml);
            }
            Add("xl/workbook.xml", $"<x:workbook {ns}><x:sheets>{string.Concat(sheets.Select((sh, i) => $"<x:sheet name=\"{sh.Name}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 2}\" />"))}</x:sheets></x:workbook>");
            // The newer export writes absolute targets ("/xl/worksheets/sheet1.xml").
            Add("xl/_rels/workbook.xml.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{string.Concat(sheets.Select((_, i) => $"<Relationship Id=\"rId{i + 2}\" Type=\"worksheet\" Target=\"{(i == 0 ? "" : "/xl/")}worksheets/sheet{i + 1}.xml\" />"))}</Relationships>");
            for (var i = 0; i < sheetXml.Count; i++) Add($"xl/worksheets/sheet{i + 1}.xml", sheetXml[i]);
            Add("xl/sharedStrings.xml", shared);
        }
        return stream.ToArray();
    }

    // Saxo's export since late 2026: "Transaktionstype" and "Bogført beløb", "Type" is the instrument type,
    // and the order id sits on a separate "Handler" sheet keyed by the trade id.
    private static readonly string[] NewSaxoHeader =
        ["Kunde-id", "Handelsdato", "Valørdato", "Konto ID", "Handels-ID", "Transaktionstype", "Begivenhed", "Bogført beløb", "Valuta", "Omregningssats", "Instrument", "Instrumentsymbol", "Instrumentets ISIN", "Instrumentvaluta", "Type"];

    [Fact]
    public async Task Saxo_export_with_new_column_names_imports_and_matches_older_imports()
    {
        var client = NewOwner();
        var account = await CreateAccount(client, "Saxo ASK", taxType: "stockSavings");
        const string qdve = "iShares S&P 500 Info Technology Sector UCITS ETF";

        // An earlier import in the old layout: the same purchase, keyed on its order id.
        var old = SaxoXlsx(["1", new DateOnly(2026, 9, 22), new DateOnly(2026, 9, 24), "Handel", qdve, "IE00B3WJKG14", "EUR", "Xetra", "QDVE:xetr", "Købt 66 @ 46.63 EUR", -23061.96m, "5445589278", 7.49m]);
        Assert.Equal(1, (await (await client.PostAsync($"/api/accounts/{account}/import/saxo?commit=true", new ByteArrayContent(old))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("new").GetInt32());

        object[][] rows =
        [
            ["1", new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 3), "116642ASK", "5467878961", "Handel", "Købt 41 @ 57.92 ", null!, null!, 1, "Xtrackers NASDAQ 100 UCITS ETF", "XNAS:xetr", null!, null!, "Etf"],
            ["1", new DateOnly(2026, 11, 11), new DateOnly(2026, 11, 13), "116642ASK", "6937908483", "Handel", "Købt 8 @ 172.64 USD", -9341.72m, "DKK", 6.758494m, "NVIDIA Corp.", "NVDA:xnas", "US67066G1040", "USD", "Stock"],
            ["1", new DateOnly(2026, 9, 22), new DateOnly(2026, 9, 24), "116642ASK", "6874284279", "Handel", "Købt 66 @ 46.63 EUR", -23061.96m, "DKK", 7.494339m, qdve, "QDVE:xetr", "IE00B3WJKG14", "EUR", "Etf"],
            ["1", new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 1), "116642ASK", "", "Corporate action", "Kontantudbytte", 11.22m, "DKK", 6.6m, "NVIDIA Corp.", "NVDA:xnas", "US67066G1040", "USD", "Stock"],
            ["1", new DateOnly(2026, 2, 16), new DateOnly(2026, 2, 16), "116642ASK", "", "Kontantbeløb", "Kildeskat, ASK-konto", -2005.95m, "DKK", 1, "", "", "", "DKK", "Cash"],
            ["1", new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 2), "116642ASK", "7842297472", "Kontantoverførsel", "Indbetaling", 40000m, "DKK", 1, "", "", "", "DKK", "Cash"],
        ];
        var file = SaxoWorkbook(
            ("Transaktioner", NewSaxoHeader, rows),
            ("Handler", ["Konto ID", "Handels-ID", "Begivenhed", "Ordre-ID", "Antal", "Pris"],
            [
                ["116642ASK", "6937908483", "Købt 8 @ 172.64 USD", "5460989033", 8, 172.64m],
                ["116642ASK", "6874284279", "Købt 66 @ 46.63 EUR", "5445589278", 66, 46.625m],
            ]));

        var res = await client.PostAsync($"/api/accounts/{account}/import/saxo?commit=true", new ByteArrayContent(file));
        Assert.Equal(System.Net.HttpStatusCode.OK, res.StatusCode);
        var result = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(4, result.GetProperty("new").GetInt32()); // the QDVE purchase was already imported
        Assert.Contains("not settled", result.GetProperty("skipped")[0].GetProperty("reason").GetString());

        var again = await client.PostAsync($"/api/accounts/{account}/import/saxo?commit=true", new ByteArrayContent(file));
        Assert.Equal(0, (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("new").GetInt32());

        // The plain export is the same sheet without "Handler", so trades have no order id but must still match.
        var plain = SaxoWorkbook(("Transaktioner", NewSaxoHeader, rows));
        var plainResult = await (await client.PostAsync($"/api/accounts/{account}/import/saxo?commit=true", new ByteArrayContent(plain))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, plainResult.GetProperty("new").GetInt32());

        var acc = (await client.GetFromJsonAsync<JsonElement>("/api/portfolio")).GetProperty("accounts")[0];
        Assert.Equal(40000 - 9341.72m - 23061.96m + 11.22m - 2005.95m, acc.GetProperty("cash").GetDecimal());
        var positions = acc.GetProperty("positions").EnumerateArray().ToList();
        Assert.Equal(66m, positions.Single(p => p.GetProperty("isin").GetString() == "IE00B3WJKG14").GetProperty("quantity").GetDecimal());
        var nvda = positions.Single(p => p.GetProperty("isin").GetString() == "US67066G1040");
        Assert.Equal(8m, nvda.GetProperty("quantity").GetDecimal());
        Assert.Equal("NVDA", nvda.GetProperty("symbol").GetString());
    }

    [Fact]
    public async Task Plain_Saxo_export_imports_trades_keyed_on_trade_id()
    {
        var client = NewOwner();
        var account = await CreateAccount(client, "Saxo ASK", taxType: "stockSavings");
        var file = SaxoWorkbook(("Transaktioner", NewSaxoHeader,
        [
            ["1", new DateOnly(2026, 11, 11), new DateOnly(2026, 11, 13), "116642ASK", "6937908483", "Handel", "Købt 8 @ 172.64 USD", -9341.72m, "DKK", 6.758494m, "NVIDIA Corp.", "NVDA:xnas", "US67066G1040", "USD", "Stock"],
            ["1", new DateOnly(2026, 11, 11), new DateOnly(2026, 11, 13), "116642ASK", "6937908484", "Handel", "Købt 2 @ 172.64 USD", -2335.43m, "DKK", 6.758494m, "NVIDIA Corp.", "NVDA:xnas", "US67066G1040", "USD", "Stock"],
        ]));
        var result = await (await client.PostAsync($"/api/accounts/{account}/import/saxo?commit=true", new ByteArrayContent(file))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, result.GetProperty("new").GetInt32());
        var acc = (await client.GetFromJsonAsync<JsonElement>("/api/portfolio")).GetProperty("accounts")[0];
        Assert.Equal(10m, acc.GetProperty("positions")[0].GetProperty("quantity").GetDecimal());
    }

    [Fact]
    public async Task Equal_Saxo_trades_on_one_day_both_import_across_files()
    {
        var client = NewOwner();
        var account = await CreateAccount(client, "Saxo ASK", taxType: "stockSavings");
        object[] Buy(string tradeId) => ["1", new DateOnly(2026, 11, 11), new DateOnly(2026, 11, 13), "116642ASK", tradeId, "Handel", "Købt 8 @ 172.64 USD", -9341.72m, "DKK", 6.758494m, "NVIDIA Corp.", "NVDA:xnas", "US67066G1040", "USD", "Stock"];
        async Task<int> Import(params object[][] rows) =>
            (await (await client.PostAsync($"/api/accounts/{account}/import/saxo?commit=true", new ByteArrayContent(SaxoWorkbook(("Transaktioner", NewSaxoHeader, rows))))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("new").GetInt32();

        Assert.Equal(1, await Import(Buy("6937908483")));
        // A later export covering the same day also has a second, identical purchase.
        Assert.Equal(1, await Import(Buy("6937908483"), Buy("6937908999")));
        Assert.Equal(0, await Import(Buy("6937908483"), Buy("6937908999")));
        var acc = (await client.GetFromJsonAsync<JsonElement>("/api/portfolio")).GetProperty("accounts")[0];
        Assert.Equal(16m, acc.GetProperty("positions")[0].GetProperty("quantity").GetDecimal());
    }

    [Fact]
    public async Task Saxo_export_imports_trades_dividends_and_cash()
    {
        var client = NewOwner();
        var account = await CreateAccount(client, "Saxo");
        var file = SaxoXlsx(
            ["1", new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 1), "Corporate action", "iShares S&P 500 Info Technology Sector UCITS ETF", "IE00B3WJKG14", "EUR", "Xetra", "QDVE:xetr", "Kontantudbytte", 10m, "", 7.46m],
            ["1", new DateOnly(2026, 9, 22), new DateOnly(2026, 9, 24), "Handel", "iShares S&P 500 Info Technology Sector UCITS ETF", "IE00B3WJKG14", "EUR", "Xetra", "QDVE:xetr", "Købt 66 @ 46.63 EUR", -23061.96m, "5445589278", 7.49m],
            ["1", new DateOnly(2026, 2, 5), new DateOnly(2026, 2, 9), "Handel", "Novo Nordisk B A/S", "DK0062498333", "DKK", "Copenhagen", "NOVOb:xcse", "Solgt -5 @ 2,203.00 DKK", 11005m, "5369220793", 1m],
            ["1", new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 7), "Handel", "Novo Nordisk B A/S", "DK0062498333", "DKK", "Copenhagen", "NOVOb:xcse", "Købt 9 @ 2,000.00 DKK", -18000m, "5369220700", 1m],
            ["1", new DateOnly(2024, 12, 16), new DateOnly(2024, 12, 17), "Corporate action", "Palo Alto Networks Inc.", "US6974351057", "USD", "NASDAQ", "PANW:xnas", "Aktiesplit", 0m, "0", 1m],
            ["1", new DateOnly(2025, 3, 2), new DateOnly(2025, 3, 2), "Kontantbeløb", "", "", "DKK", "Unknown", "", "Renter", 24.41m, "", 1m],
            ["1", new DateOnly(2025, 3, 2), new DateOnly(2025, 3, 2), "Kontantbeløb", "", "", "DKK", "Unknown", "", "Renter", 24.41m, "", 1m],
            ["1", new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 1), "Kontantoverførsel", "", "", "DKK", "Unknown", "", "Indbetaling", 40000m, "", 1m]);

        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var res = await client.PostAsync($"/api/accounts/{account}/import/saxo?commit=true", content);
        var result = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(7, result.GetProperty("new").GetInt32()); // the two equal interest rows both count
        Assert.Contains("split", result.GetProperty("skipped")[0].GetProperty("reason").GetString());

        var again = await client.PostAsync($"/api/accounts/{account}/import/saxo?commit=true", new ByteArrayContent(file));
        Assert.Equal(0, (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("new").GetInt32());

        var acc = (await client.GetFromJsonAsync<JsonElement>("/api/portfolio")).GetProperty("accounts")[0];
        Assert.Equal(40000 - 18000 + 11005 - 23061.96m + 10 + 48.82m, acc.GetProperty("cash").GetDecimal());
        var positions = acc.GetProperty("positions").EnumerateArray().ToList();
        var qdve = positions.Single(p => p.GetProperty("isin").GetString() == "IE00B3WJKG14");
        Assert.Equal(66m, qdve.GetProperty("quantity").GetDecimal());
        Assert.Equal("QDVE.DE", qdve.GetProperty("symbol").GetString());
        var novo = positions.Single(p => p.GetProperty("isin").GetString() == "DK0062498333");
        Assert.Equal(4m, novo.GetProperty("quantity").GetDecimal());
        Assert.Equal("NOVO-B.CO", novo.GetProperty("symbol").GetString());
    }

    [Theory]
    [InlineData("QDVE:xetr", "QDVE.DE")]
    [InlineData("NOVOb:xcse", "NOVO-B.CO")]
    [InlineData("NDA_FI:xhel", "NDA-FI.HE")]
    [InlineData("NVDA:xnas", "NVDA")]
    [InlineData("ABC:xunknown", null)]
    public void Saxo_symbols_map_to_price_symbols(string saxo, string? expected) =>
        Assert.Equal(expected, FireCalc.Api.Portfolio.SaxoXlsx.YahooSymbol(saxo));
    [Fact]
    public async Task Intraday_scales_todays_value_by_the_5_minute_prices()
    {
        var m = factory.MarketData;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        m.Prices["INTRA.CO"] = new("DKK", [new(today.AddDays(-1), 100m), new(today, 120m)]);
        var open = new DateTimeOffset(today.ToDateTime(new TimeOnly(8, 0)), TimeSpan.Zero);
        m.Intraday["INTRA.CO"] = new(100m, [new(open, 110m), new(open.AddMinutes(5), 120m)]);
        // A market that hasn't opened today stays flat at its latest value.
        m.Prices["LATE.CO"] = new("DKK", [new(today.AddDays(-1), 50m)]);
        m.Intraday["LATE.CO"] = new(40m, [new(open.AddDays(-1), 50m)]);
        var client = NewOwner();
        var account = await CreateAccount(client);
        await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "INTRA.CO" }, quantity = 10, unitPrice = 100, date = today.AddDays(-1) });
        await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "LATE.CO" }, quantity = 2, unitPrice = 50, date = today.AddDays(-1) });

        var day = await client.GetFromJsonAsync<JsonElement>("/api/portfolio/intraday");
        var values = day.GetProperty("points").EnumerateArray().Select(p => p.GetProperty("value").GetDecimal()).ToList();
        Assert.Equal([1200m, 1300m], values);
        Assert.Equal(1100m, day.GetProperty("previousClose").GetDecimal());
    }

    [Fact]
    public async Task History_shows_value_and_a_return_that_ignores_deposits()
    {
        var m = factory.MarketData;
        var d0 = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-10);
        m.Prices["TWR.CO"] = new("DKK", [new(d0, 100m), new(d0.AddDays(1), 110m), new(d0.AddDays(3), 121m)]);
        var client = NewOwner();
        var account = await CreateAccount(client);

        // 10 shares at 100, then the price rises 10 %, 10 more are bought with new money, and it rises 10 % again.
        await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "TWR.CO" }, quantity = 10, unitPrice = 100, date = d0 });
        await client.PutAsJsonAsync($"/api/accounts/{account}/holdings", new { instrument = new { symbol = "TWR.CO" }, quantity = 20, unitPrice = 110, date = d0.AddDays(2) });

        var all = await client.GetFromJsonAsync<JsonElement>($"/api/portfolio/history?to={d0.AddDays(3):yyyy-MM-dd}");
        var points = all.GetProperty("points").EnumerateArray().ToList();
        Assert.Equal(d0.ToString("yyyy-MM-dd"), points[0].GetProperty("date").GetString());
        var last = points[^1];
        Assert.Equal(2420m, last.GetProperty("value").GetDecimal());
        Assert.Equal(2100m, last.GetProperty("netDeposits").GetDecimal());
        Assert.Equal(21m, last.GetProperty("returnPct").GetDecimal()); // 1.1 × 1.1, the new money doesn't count

        // A later start measures from that day.
        var part = await client.GetFromJsonAsync<JsonElement>($"/api/portfolio/history?from={d0.AddDays(1):yyyy-MM-dd}&to={d0.AddDays(3):yyyy-MM-dd}");
        var partPoints = part.GetProperty("points").EnumerateArray().ToList();
        Assert.Equal(0m, partPoints[0].GetProperty("returnPct").GetDecimal());
        Assert.Equal(10m, partPoints[^1].GetProperty("returnPct").GetDecimal());
    }

    [Fact]
    public async Task History_counts_shares_moved_in_as_money_put_in_not_as_a_gain()
    {
        var m = factory.MarketData;
        var d0 = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-10);
        m.Prices["MOVE.CO"] = new("DKK", [new(d0, 100m), new(d0.AddDays(2), 120m)]);
        var client = NewOwner();
        var account = await CreateAccount(client);

        await client.PostAsJsonAsync($"/api/accounts/{account}/transactions", new { date = d0, type = "deposit", amount = 1000 });
        // 10 shares arrive from another broker the next day, worth 1,000 at that day's price.
        var res = await client.PostAsJsonAsync($"/api/accounts/{account}/transactions", new
        {
            date = d0.AddDays(1),
            type = "securityIn",
            instrument = new { symbol = "MOVE.CO" },
            quantity = 10,
            amount = 0,
        });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var history = await client.GetFromJsonAsync<JsonElement>($"/api/portfolio/history?to={d0.AddDays(2):yyyy-MM-dd}");
        var points = history.GetProperty("points").EnumerateArray().ToList();
        Assert.Equal(0m, points[1].GetProperty("returnPct").GetDecimal());
        Assert.Equal(2000m, points[1].GetProperty("netDeposits").GetDecimal());
        // Then the shares rise 20 %: 200 gained on 2,000.
        Assert.Equal(2200m, points[2].GetProperty("value").GetDecimal());
        Assert.Equal(10m, points[2].GetProperty("returnPct").GetDecimal());
    }

    [Fact]
    public async Task History_lists_how_each_security_did_in_the_period_per_account()
    {
        var m = factory.MarketData;
        var d0 = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-10);
        m.Prices["PER.CO"] = new("DKK", [new(d0, 100m), new(d0.AddDays(2), 120m), new(d0.AddDays(4), 150m)]);
        m.Prices["SOLD.CO"] = new("DKK", [new(d0, 50m), new(d0.AddDays(3), 60m)]);
        var client = NewOwner();
        var a = await CreateAccount(client, "Nordnet");
        var b = await CreateAccount(client, "Saxo");

        await client.PutAsJsonAsync($"/api/accounts/{a}/holdings", new { instrument = new { symbol = "PER.CO" }, quantity = 10, unitPrice = 100, date = d0 });
        await client.PutAsJsonAsync($"/api/accounts/{a}/holdings", new { instrument = new { symbol = "SOLD.CO" }, quantity = 10, unitPrice = 50, date = d0 });
        await client.PutAsJsonAsync($"/api/accounts/{b}/holdings", new { instrument = new { symbol = "PER.CO" }, quantity = 5, unitPrice = 100, date = d0 });
        // In the period: 5 more bought at 120 in Saxo, all of SOLD sold at 60, and a dividend of 30 on PER in Nordnet.
        await client.PutAsJsonAsync($"/api/accounts/{b}/holdings", new { instrument = new { symbol = "PER.CO" }, quantity = 10, unitPrice = 120, date = d0.AddDays(2) });
        await client.PostAsJsonAsync($"/api/accounts/{a}/transactions", new { date = d0.AddDays(3), type = "sell", instrument = new { symbol = "SOLD.CO" }, quantity = 10, amount = 600 });
        await client.PostAsJsonAsync($"/api/accounts/{a}/transactions", new { date = d0.AddDays(3), type = "dividend", instrument = new { symbol = "PER.CO" }, amount = 30 });

        var h = await client.GetFromJsonAsync<JsonElement>($"/api/portfolio/history?from={d0.AddDays(1):yyyy-MM-dd}&to={d0.AddDays(4):yyyy-MM-dd}");
        var rows = h.GetProperty("securities").EnumerateArray().ToList();
        JsonElement Row(string account, string symbol) => rows.Single(r => r.GetProperty("accountId").GetString() == account && r.GetProperty("symbol").GetString() == symbol);

        // Nordnet PER: 1,000 → 1,500 plus 30 dividend.
        Assert.Equal(530m, Row(a, "PER.CO").GetProperty("gain").GetDecimal());
        Assert.Equal(30m, Row(a, "PER.CO").GetProperty("dividends").GetDecimal());
        Assert.Equal(1000m, Row(a, "PER.CO").GetProperty("invested").GetDecimal());
        // Saxo PER: 500 at the start, 600 bought, worth 1,500 at the end.
        Assert.Equal(400m, Row(b, "PER.CO").GetProperty("gain").GetDecimal());
        Assert.Equal(1100m, Row(b, "PER.CO").GetProperty("invested").GetDecimal());
        Assert.Equal(10m, Row(b, "PER.CO").GetProperty("quantity").GetDecimal());
        // SOLD: 500 at the start, sold for 600.
        var s = Row(a, "SOLD.CO");
        Assert.Equal(100m, s.GetProperty("gain").GetDecimal());
        Assert.Equal(0m, s.GetProperty("quantity").GetDecimal());
        Assert.Equal(0m, s.GetProperty("value").GetDecimal());

        // The accounts' gains add up to the combined gain over the period.
        var points = h.GetProperty("points").EnumerateArray().ToList();
        var combined = points[^1].GetProperty("value").GetDecimal() - points[^1].GetProperty("netDeposits").GetDecimal()
            - (points[0].GetProperty("value").GetDecimal() - points[0].GetProperty("netDeposits").GetDecimal());
        var accounts = h.GetProperty("accounts").EnumerateArray().ToList();
        Assert.Equal(combined, accounts.Sum(x => x.GetProperty("gain").GetDecimal()));
        Assert.Equal(1030m, combined);
        Assert.Contains(accounts, x => x.GetProperty("name").GetString() == "Saxo");

        // The security's own price chart.
        var perId = rows.First(r => r.GetProperty("symbol").GetString() == "PER.CO").GetProperty("instrumentId").GetString();
        var prices = await client.GetFromJsonAsync<JsonElement>($"/api/instruments/{perId}/prices?from={d0:yyyy-MM-dd}&to={d0.AddDays(4):yyyy-MM-dd}");
        Assert.Equal([100m, 120m, 150m], prices.EnumerateArray().Select(x => x.GetProperty("close").GetDecimal()).ToArray());

        // Its buys and sells in the period, from both accounts; the dividend and the earlier buys are left out.
        var trades = (await client.GetFromJsonAsync<JsonElement>($"/api/instruments/{perId}/trades?from={d0.AddDays(1):yyyy-MM-dd}&to={d0.AddDays(4):yyyy-MM-dd}")).EnumerateArray().ToList();
        var buy = Assert.Single(trades);
        Assert.Equal("buy", buy.GetProperty("type").GetString());
        Assert.Equal(5m, buy.GetProperty("quantity").GetDecimal());
        Assert.Equal("Saxo", buy.GetProperty("accountName").GetString());
        var soldId = rows.First(r => r.GetProperty("symbol").GetString() == "SOLD.CO").GetProperty("instrumentId").GetString();
        var sold = (await client.GetFromJsonAsync<JsonElement>($"/api/instruments/{soldId}/trades?from={d0:yyyy-MM-dd}&to={d0.AddDays(4):yyyy-MM-dd}")).EnumerateArray().ToList();
        Assert.Equal(["buy", "sell"], sold.Select(x => x.GetProperty("type").GetString()!).ToArray());
        Assert.Equal(600m, sold[1].GetProperty("amount").GetDecimal());
        var stranger = NewOwner();
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/instruments/{perId}/prices")).StatusCode);
        Assert.Empty((await stranger.GetFromJsonAsync<JsonElement>($"/api/instruments/{perId}/trades")).EnumerateArray());
    }

    [Fact]
    public async Task Saxo_export_with_two_accounts_splits_them_and_moves_earlier_mixed_imports()
    {
        var client = NewOwner();
        var saxo = await CreateAccount(client, "Saxo");
        object[] Row(string konto, string tradeId, string evt, decimal amount, string name = "", string isin = "", string type = "Handel") =>
            ["1", new DateOnly(2026, 11, 11), new DateOnly(2026, 11, 13), konto, tradeId, type, evt, amount, "DKK", 1, name, "", isin, "DKK", "Stock"];
        object[][] rows =
        [
            Row("116642", "1001", "Købt 10 @ 100 DKK", -1000m, "Novo Nordisk B", "DK0062498333"),
            Row("116642ASK", "2001", "Købt 5 @ 200 DKK", -1000m, "Vestas", "DK0061539921"),
            Row("116642ASK", "2002", "Indbetaling", 5000m, type: "Kontantoverførsel"),
        ];

        // An earlier import of the ASK rows into the ordinary account (no Konto ID to go by back then).
        var mixed = SaxoWorkbook(("Transaktioner", NewSaxoHeader.Where(h => h != "Konto ID").ToArray(),
            rows.Skip(1).Select(r => r.Where((_, i) => i != 3).ToArray()).ToArray()));
        Assert.Equal(2, (await (await client.PostAsync($"/api/accounts/{saxo}/import/saxo?commit=true", new ByteArrayContent(mixed))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("new").GetInt32());

        var file = SaxoWorkbook(("Transaktioner", NewSaxoHeader, rows));
        var preview = await (await client.PostAsync($"/api/accounts/{saxo}/import/saxo", new ByteArrayContent(file))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, preview.GetProperty("new").GetInt32());
        Assert.Equal(2, preview.GetProperty("moved").GetInt32());
        var targets = preview.GetProperty("accounts").EnumerateArray().ToList();
        Assert.Equal(2, targets.Count);
        var ask = targets.Single(t => t.GetProperty("brokerAccount").GetString() == "116642ASK");
        Assert.True(ask.GetProperty("isNew").GetBoolean());
        Assert.Equal("stockSavings", ask.GetProperty("taxType").GetString());

        var result = await (await client.PostAsync($"/api/accounts/{saxo}/import/saxo?commit=true", new ByteArrayContent(file))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, result.GetProperty("new").GetInt32());
        Assert.Equal(2, result.GetProperty("moved").GetInt32());

        var accounts = await client.GetFromJsonAsync<JsonElement>("/api/accounts");
        var askAccount = accounts.EnumerateArray().Single(a => a.GetProperty("taxType").GetString() == "stockSavings");
        Assert.Equal("Saxo aktiesparekonto", askAccount.GetProperty("name").GetString());
        var portfolio = (await client.GetFromJsonAsync<JsonElement>("/api/portfolio")).GetProperty("accounts").EnumerateArray().ToList();
        var ordinary = portfolio.Single(a => a.GetProperty("accountId").GetString() == saxo);
        Assert.Equal("DK0062498333", Assert.Single(ordinary.GetProperty("positions").EnumerateArray()).GetProperty("isin").GetString());
        var savings = portfolio.Single(a => a.GetProperty("accountId").GetString() != saxo);
        Assert.Equal(4000m, savings.GetProperty("cash").GetDecimal());

        // Importing again changes nothing, and the ASK rows now go straight to their own account.
        var again = await (await client.PostAsync($"/api/accounts/{saxo}/import/saxo?commit=true", new ByteArrayContent(file))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, again.GetProperty("new").GetInt32());
        Assert.Equal(0, again.GetProperty("moved").GetInt32());
        Assert.Equal(2, (await client.GetFromJsonAsync<JsonElement>("/api/accounts")).GetArrayLength());
    }

    [Fact]
    public async Task Import_without_an_account_creates_them_and_follows_the_mapping()
    {
        var client = NewOwner();
        object[] Row(string konto, string tradeId, string evt, decimal amount, string name = "", string isin = "", string type = "Handel") =>
            ["1", new DateOnly(2026, 11, 11), new DateOnly(2026, 11, 13), konto, tradeId, type, evt, amount, "DKK", 1, name, "", isin, "DKK", "Stock"];
        var file = SaxoWorkbook(("Transaktioner", NewSaxoHeader,
        [
            Row("116642", "1001", "Købt 10 @ 100 DKK", -1000m, "Novo Nordisk B", "DK0062498333"),
            Row("116642ASK", "2001", "Købt 5 @ 200 DKK", -1000m, "Vestas", "DK0061539921"),
            Row("777", "3001", "Indbetaling", 300m, type: "Kontantoverførsel"),
        ]));

        // With no accounts at all, the preview suggests new ones, all seen for the first time.
        var preview = await (await client.PostAsync("/api/import/saxo", new ByteArrayContent(file))).Content.ReadFromJsonAsync<JsonElement>();
        var targets = preview.GetProperty("accounts").EnumerateArray().ToDictionary(t => t.GetProperty("brokerAccount").GetString()!);
        Assert.All(targets.Values, t => Assert.True(t.GetProperty("firstTime").GetBoolean() && t.GetProperty("isNew").GetBoolean()));
        Assert.Equal("Saxo", targets["116642"].GetProperty("accountName").GetString());
        Assert.Equal("Saxo aktiesparekonto", targets["116642ASK"].GetProperty("accountName").GetString());
        Assert.Equal("Saxo 777", targets["777"].GetProperty("accountName").GetString());

        // The person renames the ASK, sends 777 to an existing savings depot and keeps the rest.
        var other = await CreateAccount(client, "Børneopsparing");
        var mapping = JsonSerializer.Serialize(new object[]
        {
            new { brokerAccount = "116642ASK", accountId = (string?)null, name = "Min ASK", taxType = "stockSavings" },
            new { brokerAccount = "777", accountId = other, name = (string?)null, taxType = (string?)null },
        });
        var url = $"/api/import/saxo?commit=true&mapping={Uri.EscapeDataString(mapping)}";
        var result = await (await client.PostAsync(url, new ByteArrayContent(file))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, result.GetProperty("new").GetInt32());

        var accounts = (await client.GetFromJsonAsync<JsonElement>("/api/accounts")).EnumerateArray()
            .ToDictionary(a => a.GetProperty("name").GetString()!);
        Assert.Equal(["Børneopsparing", "Min ASK", "Saxo"], accounts.Keys.Order().ToArray());
        Assert.Equal("stockSavings", accounts["Min ASK"].GetProperty("taxType").GetString());

        // Next time everything is known, so nothing asks again.
        var again = await (await client.PostAsync("/api/import/saxo", new ByteArrayContent(file))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, again.GetProperty("new").GetInt32());
        Assert.All(again.GetProperty("accounts").EnumerateArray(), t => Assert.False(t.GetProperty("firstTime").GetBoolean()));
        Assert.Equal(other, again.GetProperty("accounts").EnumerateArray().Single(t => t.GetProperty("brokerAccount").GetString() == "777").GetProperty("accountId").GetString());

        // Someone else's account can't be a target.
        var bad = JsonSerializer.Serialize(new[] { new { brokerAccount = (string?)null, accountId = Guid.NewGuid() } });
        var file2 = SaxoWorkbook(("Transaktioner", NewSaxoHeader.Where(h => h != "Konto ID").ToArray(),
            [Row("x", "4001", "Indbetaling", 1m, type: "Kontantoverførsel").Where((_, i) => i != 3).ToArray()]));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/import/saxo?mapping={Uri.EscapeDataString(bad)}", new ByteArrayContent(file2))).StatusCode);
    }
}
