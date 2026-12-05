using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FireCalc.Api.Data;
using FireCalc.Api.Tax;

namespace FireCalc.Api.Tests;

public class TaxCalculatorTests
{
    private static readonly Guid Novo = Guid.NewGuid(), World = Guid.NewGuid(), Voo = Guid.NewGuid();
    private static readonly Guid Depot = Guid.NewGuid(), Depot2 = Guid.NewGuid(), Ask = Guid.NewGuid();

    private static readonly Dictionary<Guid, TaxInstrument> Instruments = new()
    {
        [Novo] = new(Novo, "Novo Nordisk B", "DK0062498333", null, TaxCategory.Realized, CategorySource.Guess, false),
        [World] = new(World, "iShares Core MSCI World", "IE00B4L5Y983", null, TaxCategory.PositiveList, CategorySource.List, true),
        [Voo] = new(Voo, "Vanguard S&P 500 ETF", "US9229083632", null, TaxCategory.CapitalIncome, CategorySource.Guess, false),
    };

    private static PortfolioTransaction T(Guid account, string date, TransactionType type, Guid? instrument, decimal qty, decimal amount) => new()
    {
        AccountId = account, Date = DateOnly.Parse(date), Type = type, InstrumentId = instrument, Quantity = qty, Amount = amount,
    };

    /// <summary>Prices per share in DKK: one at the end of 2024 and one at the end of 2025.</summary>
    private static decimal? Price(Guid id, DateOnly date) => (id, date.Year) switch
    {
        var (i, y) when i == Novo => y == 2024 ? 500 : 400,
        var (i, y) when i == World => y == 2024 ? 100 : 120,
        var (i, y) when i == Voo => y == 2024 ? 1000 : 1100,
        _ => null,
    };

    private static TaxResult Run(IEnumerable<TaxAccount> accounts, TaxSettings? settings = null) => TaxCalculator.Calculate(
        2025, new DateOnly(2025, 12, 31), accounts.ToList(), Instruments, Price, settings ?? new TaxSettings { Year = 2025 });

    [Fact]
    public void Shares_are_taxed_on_sales_with_average_cost_across_depots()
    {
        // 10 bought at 300 in one depot and 10 at 500 in another: the average is 400 for both.
        var result = Run([
            new(Depot, "Nordnet", AccountTaxType.Normal, [
                T(Depot, "2024-03-01", TransactionType.Buy, Novo, 10, -3000),
                T(Depot, "2025-05-01", TransactionType.Sell, Novo, 10, 4500),
                T(Depot, "2025-06-01", TransactionType.Dividend, Novo, 0, 200),
                T(Depot, "2025-06-01", TransactionType.Tax, Novo, 0, -54),
            ]),
            new(Depot2, "Saxo", AccountTaxType.Normal, [T(Depot2, "2024-04-01", TransactionType.Buy, Novo, 10, -5000)]),
        ]);

        var line = Assert.Single(result.Lines);
        Assert.Equal(500m, line.Realized); // 4500 − 10 × 400
        Assert.Equal(200m, line.Dividends);
        Assert.Equal(700m, result.ShareIncome.Total);
        Assert.Equal(189m, result.ShareIncome.Tax); // 27 %
        Assert.Equal(54m, result.WithheldDividendTax);
    }

    [Fact]
    public void Funds_on_the_list_are_taxed_on_the_years_change_including_buys_and_sales()
    {
        var result = Run([new(Depot, "Nordnet", AccountTaxType.Normal, [
            T(Depot, "2024-03-01", TransactionType.Buy, World, 100, -9000),   // worth 10.000 at the end of 2024
            T(Depot, "2025-03-01", TransactionType.Buy, World, 50, -5500),
            T(Depot, "2025-09-01", TransactionType.Sell, World, 30, 3300),
        ])]);

        // Worth 120 × 120 = 14.400 at the end; 14.400 + 3.300 − 10.000 − 5.500 = 2.200.
        var line = Assert.Single(result.Lines);
        Assert.Equal(2200m, line.Amount);
        Assert.Equal(10000m, line.StartValue);
        Assert.Equal(14400m, line.EndValue);
        Assert.Equal(2200m, result.ShareIncome.Lager);
    }

    [Fact]
    public void Funds_not_on_the_list_are_capital_income_at_the_users_rate()
    {
        var result = Run(
            [new(Depot, "Nordnet", AccountTaxType.Normal, [T(Depot, "2024-03-01", TransactionType.Buy, Voo, 10, -9000)])],
            new TaxSettings { Year = 2025, CapitalIncomeRatePct = 40 });

        Assert.Equal(1000m, result.CapitalIncome.Total);
        Assert.Equal(400m, result.CapitalIncome.Tax);
        Assert.Equal(0m, result.ShareIncome.Total);
    }

    [Fact]
    public void Share_income_above_the_limit_is_taxed_at_42_and_married_couples_double_it()
    {
        Assert.Equal(Math.Round(67_500m * 0.27m + 32_500m * 0.42m), TaxRules.ShareIncomeTax(100_000m, 67_500m));
        Assert.Equal(27_000m, TaxRules.ShareIncomeTax(100_000m, 135_000m));
        Assert.Equal(0m, TaxRules.ShareIncomeTax(-5_000m, 67_500m));
    }

    [Fact]
    public void Losses_are_netted_and_carried_forward()
    {
        var accounts = new List<TaxAccount> { new(Depot, "Nordnet", AccountTaxType.Normal, [
            T(Depot, "2024-03-01", TransactionType.Buy, Novo, 10, -5000),
            T(Depot, "2025-03-01", TransactionType.Sell, Novo, 10, 4000),   // −1.000
            T(Depot, "2024-03-01", TransactionType.Buy, World, 10, -1000),  // +200 on lager
        ]) };

        var loss = Run(accounts);
        Assert.Equal(-800m, loss.ShareIncome.Total);
        Assert.Equal(0m, loss.ShareIncome.Tax);
        Assert.Equal(800m, loss.ShareIncome.LossToCarry);

        var gain = Run([new(Depot, "Nordnet", AccountTaxType.Normal, [T(Depot, "2024-03-01", TransactionType.Buy, World, 100, -9000)])],
            new TaxSettings { Year = 2025, CarriedLoss = 1500 });
        Assert.Equal(2000m, gain.ShareIncome.Total);
        Assert.Equal(1500m, gain.ShareIncome.CarriedLossUsed);
        Assert.Equal(500m, gain.ShareIncome.Taxable);
        Assert.Equal(135m, gain.ShareIncome.Tax);
    }

    [Fact]
    public void Stock_savings_account_pays_17_percent_of_its_return_and_pension_is_left_out()
    {
        var result = Run([
            new(Ask, "Aktiesparekonto", AccountTaxType.StockSavings, [
                T(Ask, "2024-02-01", TransactionType.Deposit, null, 0, 10000),
                T(Ask, "2024-02-01", TransactionType.Buy, Novo, 20, -10000),  // 20 × 500 = 10.000 at the end of 2024
                T(Ask, "2025-02-01", TransactionType.Deposit, null, 0, 1000),
            ]),
            new(Depot, "Pension", AccountTaxType.Pension, [T(Depot, "2024-03-01", TransactionType.Buy, Voo, 10, -9000)]),
        ]);

        var account = Assert.Single(result.StockSavings.Accounts);
        Assert.Equal(10000m, account.StartValue);
        Assert.Equal(9000m, account.EndValue); // 20 × 400 + 1.000 cash
        Assert.Equal(-2000m, account.Return);
        Assert.Equal(0m, result.StockSavings.Tax);
        Assert.Equal(340m, result.StockSavings.NegativeTaxToCarry);
        Assert.Equal(11000m, account.TotalNetDeposits);
        Assert.Equal(166_200m, result.StockSavings.DepositCap);
        Assert.Empty(result.Lines);
        Assert.Equal(0m, result.TotalTax);
    }


    [Fact]
    public void Stock_savings_tax_paid_from_the_account_is_added_back_and_dividend_tax_abroad_is_credited()
    {
        var result = Run([
            new(Ask, "Aktiesparekonto", AccountTaxType.StockSavings, [
                T(Ask, "2024-02-01", TransactionType.Deposit, null, 0, 10000),
                T(Ask, "2024-02-01", TransactionType.Buy, Novo, 20, -10000),     // worth 10.000 at the end of 2024
                T(Ask, "2025-01-15", TransactionType.Tax, null, 0, -300),         // last year's ASK tax, paid by the bank
                T(Ask, "2025-03-01", TransactionType.Dividend, Voo, 0, 1000),
                T(Ask, "2025-03-01", TransactionType.Tax, Voo, 0, -150),          // withheld abroad
            ]),
        ]);

        var account = Assert.Single(result.StockSavings.Accounts);
        Assert.Equal(450m, account.TaxPaid);
        // 8.000 shares + 550 cash − 10.000 + 450 paid in tax = −1.000
        Assert.Equal(-1000m, account.Return);
        Assert.Equal(150m, result.StockSavings.ForeignTaxCredit);
        Assert.Equal(170m + 150m, result.StockSavings.NegativeTaxToCarry);
    }

    [Theory]
    [InlineData("Novo Nordisk B", "DK0062498333", "EQUITY", false, TaxCategory.Realized)]
    [InlineData("iShares Core MSCI World UCITS ETF", "IE00B4L5Y983", null, true, TaxCategory.PositiveList)]
    [InlineData("Vanguard S&P 500 ETF", "US9229083632", "ETF", false, TaxCategory.CapitalIncome)]
    [InlineData("Sparindex Index Globale Aktier KL", "DK0060747822", "MUTUALFUND", false, TaxCategory.Realized)]
    [InlineData("Apple Inc", "US0378331005", null, false, TaxCategory.Realized)]
    public void Guesses_the_category(string name, string isin, string? quoteType, bool listed, TaxCategory expected) =>
        Assert.Equal(expected, TaxService.Guess(name, isin, quoteType, listed));

    [Fact]
    public void Reads_skats_positive_list_workbook()
    {
        var bytes = Workbook(("Forside", [["Forside"]]), ("2026", [
            ["Skattemæssigt hjemsted/Tax residence", "ISIN-kode/-Code", "Navn andelsklasse/Name Shareclass", "LEI-kode/-Code", "CVR/SE/TIN", "Navn afdeling/Name Sub-fund"],
            ["Ireland (IE)", "IE00B4L5Y983", "iShares Core MSCI World", "[tom]", "1", "iShares plc"],
            ["Denmark (DK)", "Udstedt uden", "[tom]", "[tom]", "2", "Grünbaum"],
            ["Ireland (IE)", "ie00b3wjkg14", "[tom]", "[tom]", "3", "S&P 500 Info Tech"],
        ]));

        var file = SkatPositiveListSource.Parse(bytes, "test");

        var year = Assert.Single(file.Years);
        Assert.Equal(2026, year.Key);
        Assert.Equal(["IE00B4L5Y983", "IE00B3WJKG14"], year.Value.Select(e => e.Isin));
        Assert.Equal("S&P 500 Info Tech", year.Value[1].Name);
    }

    /// <summary>A minimal .xlsx with inline strings, one sheet per entry.</summary>
    internal static byte[] Workbook(params (string Name, string[][] Rows)[] sheets)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Write(string path, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                w.Write(xml);
            }
            const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            const string r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            Write("xl/workbook.xml", $"""<workbook xmlns="{ns}" xmlns:r="{r}"><sheets>{string.Concat(sheets.Select((s, i) => $"""<sheet name="{s.Name}" sheetId="{i + 1}" r:id="rId{i + 1}"/>"""))}</sheets></workbook>""");
            Write("xl/_rels/workbook.xml.rels", $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">{string.Concat(sheets.Select((_, i) => $"""<Relationship Id="rId{i + 1}" Target="worksheets/sheet{i + 1}.xml" Type="x"/>"""))}</Relationships>""");
            for (var i = 0; i < sheets.Length; i++)
            {
                var rows = string.Concat(sheets[i].Rows.Select(row =>
                    "<row>" + string.Concat(row.Select(c => $"""<c t="inlineStr"><is><t>{System.Security.SecurityElement.Escape(c)}</t></is></c>""")) + "</row>"));
                Write($"xl/worksheets/sheet{i + 1}.xml", $"""<worksheet xmlns="{ns}"><sheetData>{rows}</sheetData></worksheet>""");
            }
        }
        return ms.ToArray();
    }
}

public class TaxApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Tax_page_uses_the_positive_list_account_types_and_choices()
    {
        factory.PositiveList.Years[2025] = [("IE00B4L5Y983", "iShares Core MSCI World")];
        var m = factory.MarketData;
        m.Search["IE00B4L5Y983"] = [new("IWDA.AS", "iShares Core MSCI World", "AMS", "ETF")];
        m.Search["US9229083632"] = [new("VOO", "Vanguard S&P 500 ETF", "NYQ", "ETF")];
        m.Prices["IWDA.AS"] = new("DKK", [new(new(2024, 12, 30), 100m), new(new(2025, 12, 30), 120m)]);
        m.Prices["VOO"] = new("DKK", [new(new(2024, 12, 30), 1000m), new(new(2025, 12, 30), 1100m)]);

        var client = factory.CreateClientForNewUser();
        var depot = await CreateAccount(client, "Nordnet");
        var ask = await CreateAccount(client, "Min ASK", "stockSavings");

        async Task Buy(string account, string isin, string name, decimal qty, decimal amount) =>
            (await client.PostAsJsonAsync($"/api/accounts/{account}/transactions", new
            {
                date = "2024-06-01", type = "buy", instrument = new { isin, name }, quantity = qty, amount,
            })).EnsureSuccessStatusCode();
        await Buy(depot, "IE00B4L5Y983", "iShares Core MSCI World", 100, -9000);
        await Buy(depot, "US9229083632", "Vanguard S&P 500 ETF", 10, -9000);
        await Buy(ask, "IE00B4L5Y983", "iShares Core MSCI World", 50, -5000);

        var report = await Get(client, 2025);
        var result = report.GetProperty("result");
        Assert.Equal(2000m, result.GetProperty("shareIncome").GetProperty("lager").GetDecimal());
        Assert.Equal(1000m, result.GetProperty("capitalIncome").GetProperty("total").GetDecimal());
        Assert.Equal(1000m, result.GetProperty("stockSavings").GetProperty("return").GetDecimal()); // 6.000 − 5.000
        Assert.Equal(170m, result.GetProperty("stockSavings").GetProperty("tax").GetDecimal());
        Assert.Equal(2025, report.GetProperty("positiveList").GetProperty("listYear").GetInt32());
        var world = result.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("isin").GetString() == "IE00B4L5Y983");
        Assert.Equal("list", world.GetProperty("categorySource").GetString());

        // Saying the US fund is a share moves it out of kapitalindkomst; it isn't sold, so nothing is taxed.
        var voo = result.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("isin").GetString() == "US9229083632");
        var put = await client.PutAsJsonAsync($"/api/tax/instruments/{voo.GetProperty("instrumentId").GetString()}", new { category = "realized" });
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        (await client.PutAsJsonAsync("/api/tax/2025/settings", new { married = true, carriedLoss = 500 })).EnsureSuccessStatusCode();

        report = await Get(client, 2025);
        result = report.GetProperty("result");
        Assert.Equal(0m, result.GetProperty("capitalIncome").GetProperty("total").GetDecimal());
        Assert.Equal(1500m, result.GetProperty("shareIncome").GetProperty("taxable").GetDecimal());
        Assert.Equal(135_000m, result.GetProperty("shareIncome").GetProperty("limit").GetDecimal());
        Assert.True(report.GetProperty("settings").GetProperty("married").GetBoolean());

        // Pension accounts are left out entirely.
        (await client.PutAsJsonAsync($"/api/accounts/{ask}", new { name = "Min ASK", type = "investment", archived = false, taxType = "pension" })).EnsureSuccessStatusCode();
        result = (await Get(client, 2025)).GetProperty("result");
        Assert.Empty(result.GetProperty("stockSavings").GetProperty("accounts").EnumerateArray());
    }

    [Fact]
    public async Task Other_users_cant_change_how_a_security_is_taxed_and_future_years_are_not_found()
    {
        var client = factory.CreateClientForNewUser();
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync($"/api/tax/instruments/{Guid.NewGuid()}", new { category = "realized" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/tax/{DateTime.UtcNow.Year + 1}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/tax/2025/settings", new { capitalIncomeRatePct = 80 })).StatusCode);
    }

    private static async Task<string> CreateAccount(HttpClient client, string name, string? taxType = null)
    {
        var res = await client.PostAsJsonAsync("/api/accounts", new { name, type = "investment", taxType });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private static async Task<JsonElement> Get(HttpClient client, int year)
    {
        var res = await client.GetAsync($"/api/tax/{year}");
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }
}
