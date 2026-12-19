using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json.Nodes;
using FireCalc.Api.Auth;
using FireCalc.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace FireCalc.Api.Endpoints;

/// <summary>
/// "Testbruger" on the admin page: copies the admin's own data to a separate user, with the personal details
/// taken out, so the app can be tried and shown with realistic data without using the real account.
///
/// What changes on the way: account, home, loan and scenario names become plain ones ("Aktiedepot 1"),
/// notes and broker ids are dropped, the birthday moves to 1 July of the same year, and every amount (and
/// share count) is multiplied by one random factor between 0.7 and 1.3 that is never stored or shown, so
/// the totals look alike without being the real ones. Dates, securities and prices stay as they are.
///
/// The test user is made as a row with only an email. Signing in with that email (magic link, password or
/// Google) takes the row over, like any account from before Firebase. Copying again replaces the test
/// user's data. Only users made here can be overwritten, never a real user.
/// </summary>
public static class TestUserEndpoints
{
    public record CopyRequest(string? Email);
    public record CopyResultDto(string Email, bool Created, int Accounts, int Transactions, int Balances, int Homes, int Scenarios);

    private const decimal MinFactor = 0.7m;
    private const decimal MaxFactor = 1.3m;

    public static void MapTestUserEndpoints(this RouteGroupBuilder admin)
    {
        admin.MapPost("/test-user", async (CopyRequest req, ClaimsPrincipal principal, FireCalcDbContext db, CancellationToken ct) =>
        {
            var source = await db.GetOrCreateUserAsync(principal, ct);
            var email = req.Email?.Trim() ?? "";
            var valid = new Validation()
                .Check(email.Length is > 0 and <= 320 && new EmailAddressAttribute().IsValid(email), "email", "Enter a valid email address.")
                .Check(!string.Equals(email, source.Email, StringComparison.OrdinalIgnoreCase), "email", "Use another email than your own.");
            if (!valid.IsValid) return valid.Problem();

            var target = await db.Users.Where(u => u.Email.ToLower() == email.ToLower()).OrderBy(u => u.CreatedAt).FirstOrDefaultAsync(ct);
            if (target is { IsTestUser: false })
                return Results.Problem("This email belongs to a real user, whose data is never overwritten.", statusCode: StatusCodes.Status409Conflict);

            var created = target is null;
            var factor = MinFactor + (decimal)Random.Shared.NextDouble() * (MaxFactor - MinFactor);
            CopyResultDto? result = null;

            // The retrying execution strategy only allows a transaction it can replay as a whole.
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var user = target is null ? null : await db.Users.SingleAsync(u => u.Id == target.Id, ct);
                if (user is null)
                {
                    user = new User { AuthSubject = $"test-user:{Guid.NewGuid():N}", Email = email, IsTestUser = true };
                    db.Users.Add(user);
                }
                else
                {
                    await ClearAsync(db, user.Id, ct);
                }
                user.Name = "Testbruger";
                user.Currency = source.Currency;
                user.BirthDate = source.BirthDate is { } b ? new DateOnly(b.Year, 7, 1) : null;
                user.OnboardedAt = source.OnboardedAt ?? DateTimeOffset.UtcNow;
                user.ChecklistHiddenAt = source.ChecklistHiddenAt;
                await db.SaveChangesAsync(ct);

                result = await CopyAsync(db, source.Id, user, factor, created, ct);
                await tx.CommitAsync(ct);
            });

            return Results.Ok(result);
        });
    }

    /// <summary>Removes everything a test user has, keeping the user (and so its sign-in) itself.</summary>
    private static async Task ClearAsync(FireCalcDbContext db, Guid userId, CancellationToken ct)
    {
        // Same order as deleting an account: snapshot entries and transactions don't cascade.
        await db.Snapshots.Where(s => s.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Accounts.Where(a => a.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Homes.Where(h => h.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Goals.Where(g => g.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Scenarios.Where(s => s.UserId == userId).ExecuteDeleteAsync(ct);
        await db.InstrumentTaxChoices.Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
        await db.TaxSettings.Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Instruments.Where(i => i.OwnerUserId == userId).ExecuteDeleteAsync(ct);
    }

    private static async Task<CopyResultDto> CopyAsync(
        FireCalcDbContext db, Guid sourceId, User target, decimal factor, bool created, CancellationToken ct)
    {
        decimal Scale(decimal amount) => Math.Round(amount * factor, 2);
        decimal? ScaleOrNull(decimal? amount) => amount is { } a ? Scale(a) : null;

        // The admin's own securities (their corrections, or ones added by hand) become the test user's own,
        // with their prices. Shared securities are used as they are.
        var ownInstruments = await db.Instruments.AsNoTracking().Where(i => i.OwnerUserId == sourceId).ToListAsync(ct);
        var instrumentIds = new Dictionary<Guid, Guid>();
        foreach (var i in ownInstruments)
        {
            var copy = new Instrument
            {
                OwnerUserId = target.Id, Isin = i.Isin, Symbol = i.Symbol, Name = i.Name, Currency = i.Currency,
                QuoteType = i.QuoteType, PricesCheckedAt = i.PricesCheckedAt,
            };
            db.Instruments.Add(copy);
            instrumentIds[i.Id] = copy.Id;
        }
        await db.SaveChangesAsync(ct);
        foreach (var (from, to) in instrumentIds)
        {
            var prices = await db.InstrumentPrices.AsNoTracking().Where(p => p.InstrumentId == from).ToListAsync(ct);
            db.InstrumentPrices.AddRange(prices.Select(p => new InstrumentPrice { InstrumentId = to, Date = p.Date, Close = p.Close }));
        }
        Guid? MapInstrument(Guid? id) => id is { } x ? instrumentIds.GetValueOrDefault(x, x) : null;

        // Accounts get a plain name by kind, numbered when there are several of a kind.
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.UserId == sourceId && !a.IsDemo)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(ct);
        var accountIds = new Dictionary<Guid, Guid>();
        var names = Numbered(accounts, AccountName);
        foreach (var a in accounts)
        {
            var copy = new Account
            {
                UserId = target.Id, Name = names[a], Type = a.Type, Archived = a.Archived, TaxType = a.TaxType, CreatedAt = a.CreatedAt,
            };
            db.Accounts.Add(copy);
            accountIds[a.Id] = copy.Id;
        }

        var balances = await db.Balances.AsNoTracking().Where(b => accountIds.Keys.Contains(b.AccountId)).ToListAsync(ct);
        db.Balances.AddRange(balances.Select(b => new AccountBalance { AccountId = accountIds[b.AccountId], Date = b.Date, Balance = Scale(b.Balance) }));

        var transactions = await db.Transactions.AsNoTracking().Where(t => accountIds.Keys.Contains(t.AccountId)).ToListAsync(ct);
        db.Transactions.AddRange(transactions.Select(t => new PortfolioTransaction
        {
            AccountId = accountIds[t.AccountId],
            InstrumentId = MapInstrument(t.InstrumentId),
            Date = t.Date,
            Type = t.Type,
            // Shares scale with the money, so price × shares still adds up to the amount.
            Quantity = Math.Round(t.Quantity * factor, 6),
            Price = t.Price,
            Amount = Scale(t.Amount),
            CostChange = ScaleOrNull(t.CostChange),
            Source = t.Source,
            CreatedAt = t.CreatedAt,
        }));

        // Homes and their loans.
        var homes = await db.Homes.AsNoTracking().Where(h => h.UserId == sourceId && !h.IsDemo).OrderBy(h => h.CreatedAt).ToListAsync(ct);
        var homeNames = Numbered(homes, _ => "Bolig");
        foreach (var h in homes)
        {
            var home = new Home { UserId = target.Id, Name = homeNames[h], Archived = h.Archived, CreatedAt = h.CreatedAt };
            db.Homes.Add(home);
            var values = await db.HomeValuations.AsNoTracking().Where(v => v.HomeId == h.Id).ToListAsync(ct);
            db.HomeValuations.AddRange(values.Select(v => new HomeValuation { HomeId = home.Id, Date = v.Date, Value = Scale(v.Value) }));

            var mortgages = await db.Mortgages.AsNoTracking().Where(m => m.HomeId == h.Id).OrderBy(m => m.CreatedAt).ToListAsync(ct);
            var loanNames = Numbered(mortgages, _ => "Lån");
            foreach (var m in mortgages)
            {
                var loan = new Mortgage
                {
                    HomeId = home.Id, Name = loanNames[m], InterestPct = m.InterestPct, ContributionPct = m.ContributionPct,
                    EndDate = m.EndDate, InterestOnlyUntil = m.InterestOnlyUntil, Archived = m.Archived, CreatedAt = m.CreatedAt,
                };
                db.Mortgages.Add(loan);
                var owed = await db.MortgageBalances.AsNoTracking().Where(x => x.MortgageId == m.Id).ToListAsync(ct);
                db.MortgageBalances.AddRange(owed.Select(x => new MortgageBalance { MortgageId = loan.Id, Date = x.Date, Balance = Scale(x.Balance) }));
            }
        }

        if (await db.Goals.AsNoTracking().FirstOrDefaultAsync(g => g.UserId == sourceId && !g.IsDemo, ct) is { } goal)
        {
            db.Goals.Add(new Goal
            {
                UserId = target.Id, Name = "FIRE", TargetAmount = RoundTo(goal.TargetAmount * factor, 1000m),
                TargetDate = goal.TargetDate, ExpectedAnnualReturnPct = goal.ExpectedAnnualReturnPct,
            });
        }

        var scenarios = await db.Scenarios.AsNoTracking().Where(s => s.UserId == sourceId && !s.IsDemo).OrderBy(s => s.CreatedAt).ToListAsync(ct);
        var n = 0;
        foreach (var s in scenarios)
        {
            db.Scenarios.Add(new Scenario
            {
                UserId = target.Id,
                Name = $"Scenarie {++n}",
                MonthlySavings = RoundTo(s.MonthlySavings * factor, 100m),
                InvestmentReturnPct = s.InvestmentReturnPct,
                SavingsReturnPct = s.SavingsReturnPct,
                HomeGrowthPct = s.HomeGrowthPct,
                InflationPct = s.InflationPct,
                FireAge = s.FireAge,
                YearlySpending = RoundTo(s.YearlySpending * factor, 1000m),
                WithdrawalPct = s.WithdrawalPct,
                Events = ScaleEvents(s.Events, factor),
                CreatedAt = s.CreatedAt,
            });
        }

        var taxChoices = await db.InstrumentTaxChoices.AsNoTracking().Where(x => x.UserId == sourceId).ToListAsync(ct);
        db.InstrumentTaxChoices.AddRange(taxChoices.Select(x => new InstrumentTaxChoice
        {
            UserId = target.Id, InstrumentId = MapInstrument(x.InstrumentId)!.Value, Category = x.Category,
        }));
        var taxSettings = await db.TaxSettings.AsNoTracking().Where(x => x.UserId == sourceId).ToListAsync(ct);
        db.TaxSettings.AddRange(taxSettings.Select(x => new TaxSettings
        {
            UserId = target.Id, Year = x.Year, Married = x.Married, CarriedLoss = Scale(x.CarriedLoss),
            StockSavingsCarriedTax = Scale(x.StockSavingsCarriedTax), CapitalIncomeRatePct = x.CapitalIncomeRatePct,
        }));

        await db.SaveChangesAsync(ct);
        return new CopyResultDto(target.Email, created, accounts.Count, transactions.Count, balances.Count, homes.Count, scenarios.Count);
    }

    /// <summary>Rounds to a whole number of <paramref name="step"/> (100, 1.000), like a person would type it.</summary>
    private static decimal RoundTo(decimal value, decimal step) => Math.Round(value / step) * step;

    private static string AccountName(Account a) => a.Type switch
    {
        AccountType.Investment => a.TaxType switch
        {
            AccountTaxType.StockSavings => "Aktiesparekonto",
            AccountTaxType.Pension => "Pension",
            _ => "Aktiedepot",
        },
        AccountType.Savings => "Opsparing",
        AccountType.Cash => "Lønkonto",
        AccountType.Loan => "Lån",
        _ => "Konto",
    };

    /// <summary>"Aktiedepot" when there is one, "Aktiedepot 1" and "Aktiedepot 2" when there are two.</summary>
    private static Dictionary<T, string> Numbered<T>(IReadOnlyList<T> items, Func<T, string> name) where T : notnull
    {
        var counts = items.GroupBy(name).ToDictionary(g => g.Key, g => g.Count());
        var seen = new Dictionary<string, int>();
        return items.ToDictionary(i => i, i =>
        {
            var baseName = name(i);
            if (counts[baseName] == 1) return baseName;
            seen[baseName] = seen.GetValueOrDefault(baseName) + 1;
            return $"{baseName} {seen[baseName]}";
        });
    }

    /// <summary>Scales the amounts of a scenario's events (one-off sums, new monthly savings); ages stay.</summary>
    private static string ScaleEvents(string json, decimal factor)
    {
        if (JsonNode.Parse(json) is not JsonArray events) return "[]";
        foreach (var e in events.OfType<JsonObject>())
        {
            var key = e.ContainsKey("amount") ? "amount" : e.ContainsKey("Amount") ? "Amount" : null;
            if (key is not null && e[key] is JsonValue v && v.TryGetValue<decimal>(out var amount))
                e[key] = RoundTo(amount * factor, 100m);
        }
        return events.ToJsonString();
    }
}
