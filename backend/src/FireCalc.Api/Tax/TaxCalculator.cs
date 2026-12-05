using FireCalc.Api.Data;
using FireCalc.Api.Portfolio;

namespace FireCalc.Api.Tax;

/// <summary>Why a security got its tax category: the user's own choice, SKAT's list, or a guess from its name and kind.</summary>
public enum CategorySource { Choice, List, Guess }

public record TaxAccount(Guid Id, string Name, AccountTaxType TaxType, IReadOnlyList<PortfolioTransaction> Transactions);

public record TaxInstrument(Guid Id, string Name, string? Isin, string? Symbol, TaxCategory Category, CategorySource Source, bool OnPositiveList);

/// <summary>One share's value in the user's currency on (or shortly before) a date, or null when unknown.</summary>
public delegate decimal? UnitPrice(Guid instrumentId, DateOnly date);

/// <summary>
/// What one security in frie midler adds to the year's income. For shares that is the gain on what was sold
/// (with the average cost across all ordinary depots) plus dividends; for funds taxed on lager it is the
/// change in value over the year, counting what was bought and sold, plus dividends.
/// </summary>
public record TaxLine(
    Guid InstrumentId, string Name, string? Isin, string? Symbol,
    TaxCategory Category, CategorySource CategorySource, bool OnPositiveList,
    decimal Amount,
    decimal Realized, decimal Dividends,
    decimal SoldQuantity, DateOnly? LastSale,
    decimal Quantity, decimal? StartValue, decimal? EndValue,
    /// <summary>A price was missing at the start or end of the year, so cost stands in for value.</summary>
    bool PriceMissing);

public record ShareIncome(
    decimal Realized, decimal Lager, decimal Dividends, decimal Total,
    decimal CarriedLossUsed, decimal Taxable, decimal LossToCarry,
    decimal Limit, decimal LimitLeft, decimal Tax);

public record CapitalIncome(decimal Total, decimal RatePct, decimal Tax);

/// <remarks>
/// TaxPaid: tax paid or withheld from the account in the year (the bank's settlement of last year's ASK tax,
/// dividend tax abroad), less refunds. It counts as money taken out (aktiesparekontoloven § 13, stk. 2), so it is
/// added back to the return rather than lowering it.
/// </remarks>
public record StockSavingsAccount(
    Guid AccountId, string Name,
    decimal StartValue, decimal EndValue, decimal NetDepositsInYear, decimal TaxPaid, decimal Return,
    decimal TotalNetDeposits, bool PriceMissing);

/// <remarks>
/// ForeignTaxCredit: dividend tax withheld abroad, deducted from the 17 % tax up to 17 % of those dividends
/// (§ 18); what is left over carries forward as negative tax.
/// </remarks>
public record StockSavings(
    decimal Return, decimal TaxBeforeCarry, decimal ForeignTaxCredit, decimal CarriedTaxUsed, decimal Tax, decimal NegativeTaxToCarry,
    decimal DepositCap, List<StockSavingsAccount> Accounts);

public record TaxResult(
    int Year, DateOnly AsOf, bool YearComplete, bool RulesKnown,
    decimal TotalTax, decimal WithheldDividendTax,
    ShareIncome ShareIncome, CapitalIncome CapitalIncome, StockSavings StockSavings,
    List<TaxLine> Lines);

/// <summary>
/// Estimates a year's Danish tax on investments from the transactions. A sketch of the rules, not a tax return:
/// <list type="bullet">
/// <item>Frie midler: shares and Danish distributing funds on the realisation principle with the average cost
/// method across all ordinary depots; funds on SKAT's list on lager; both are aktieindkomst with dividends,
/// 27 % up to the year's limit and 42 % above. Losses are netted, and what is left is carried forward.</item>
/// <item>Other investment companies (funds not on the list) on lager as kapitalindkomst, at the user's rate.</item>
/// <item>Aktiesparekonto: 17 % of the whole account's change in value, less deposits.</item>
/// <item>Pension accounts are left out.</item>
/// </list>
/// </summary>
public static class TaxCalculator
{
    public static TaxResult Calculate(
        int year, DateOnly asOf, IReadOnlyList<TaxAccount> accounts, IReadOnlyDictionary<Guid, TaxInstrument> instruments,
        UnitPrice price, TaxSettings settings)
    {
        var (rules, known) = TaxRules.For(year);
        var yearStart = new DateOnly(year, 1, 1);
        var priorYearEnd = yearStart.AddDays(-1);
        var yearComplete = asOf >= new DateOnly(year, 12, 31);

        // Frie midler: every ordinary depot is one pool, as the average cost method works per person.
        var normal = accounts.Where(a => a.TaxType == AccountTaxType.Normal).SelectMany(a => a.Transactions).ToList();
        var lines = NormalLines(normal, yearStart, priorYearEnd, asOf, instruments, price);

        var shareLines = lines.Where(l => l.Category != TaxCategory.CapitalIncome).ToList();
        var realized = shareLines.Where(l => l.Category == TaxCategory.Realized).Sum(l => l.Realized);
        var lager = shareLines.Where(l => l.Category == TaxCategory.PositiveList).Sum(l => l.Amount - l.Dividends);
        var dividends = shareLines.Sum(l => l.Dividends);
        var shareTotal = realized + lager + dividends;
        var carried = Math.Max(0, settings.CarriedLoss);
        var carriedUsed = Math.Min(carried, Math.Max(0, shareTotal));
        var taxable = Math.Max(0, shareTotal - carriedUsed);
        var lossToCarry = Math.Max(0, -shareTotal) + carried - carriedUsed;
        var limit = rules.ProgressionLimit * (settings.Married ? 2 : 1);
        var shareTax = TaxRules.ShareIncomeTax(taxable, limit);
        var share = new ShareIncome(
            Round(realized), Round(lager), Round(dividends), Round(shareTotal),
            Round(carriedUsed), Round(taxable), Round(lossToCarry), limit, Math.Max(0, limit - Round(taxable)), shareTax);

        var capitalTotal = lines.Where(l => l.Category == TaxCategory.CapitalIncome).Sum(l => l.Amount);
        var capital = new CapitalIncome(Round(capitalTotal), settings.CapitalIncomeRatePct, Math.Round(capitalTotal * settings.CapitalIncomeRatePct / 100, 0));

        var savings = StockSavingsResult(accounts.Where(a => a.TaxType == AccountTaxType.StockSavings).ToList(),
            priorYearEnd, asOf, rules.StockSavingsDepositCap, price, settings.StockSavingsCarriedTax);

        var withheld = -normal
            .Where(t => t.Type == TransactionType.Tax && t.InstrumentId is not null && t.Date >= yearStart && t.Date <= asOf)
            .Sum(t => t.Amount);

        return new TaxResult(
            year, asOf, yearComplete, known,
            shareTax + capital.Tax + savings.Tax, Math.Max(0, Round(withheld)),
            share, capital, savings,
            lines.OrderByDescending(l => Math.Abs(l.Amount)).ToList());
    }

    private static List<TaxLine> NormalLines(
        List<PortfolioTransaction> transactions, DateOnly yearStart, DateOnly priorYearEnd, DateOnly asOf,
        IReadOnlyDictionary<Guid, TaxInstrument> instruments, UnitPrice price)
    {
        var replay = new PortfolioReplay();
        var days = transactions.Where(t => t.Date <= asOf).GroupBy(t => t.Date).OrderBy(g => g.Key).ToList();
        foreach (var day in days.Where(d => d.Key < yearStart)) replay.ApplyDay(day);
        var atStart = replay.Result().Holdings.ToDictionary(h => h.InstrumentId);
        foreach (var day in days.Where(d => d.Key >= yearStart)) replay.ApplyDay(day);
        var atEnd = replay.Result().Holdings.ToDictionary(h => h.InstrumentId);

        var inYear = transactions.Where(t => t.Date >= yearStart && t.Date <= asOf && t.InstrumentId is not null).ToList();
        var lines = new List<TaxLine>();
        foreach (var id in atStart.Keys.Union(atEnd.Keys))
        {
            if (!instruments.TryGetValue(id, out var instrument)) continue;
            var start = atStart.GetValueOrDefault(id);
            var end = atEnd.GetValueOrDefault(id);
            var own = inYear.Where(t => t.InstrumentId == id).ToList();
            var sells = own.Where(t => t.Type == TransactionType.Sell).ToList();
            var dividends = own.Where(t => t.Type == TransactionType.Dividend).Sum(t => t.Amount);
            var realized = (end?.RealizedGain ?? 0) - (start?.RealizedGain ?? 0);

            var startQty = start?.Quantity ?? 0;
            var endQty = end?.Quantity ?? 0;
            if (startQty <= 0 && endQty <= 0 && own.Count == 0) continue;

            var priceMissing = false;
            decimal Value(decimal qty, decimal cost, DateOnly date)
            {
                if (qty <= 0) return 0;
                if (price(id, date) is { } unit) return Math.Round(qty * unit, 2);
                priceMissing = true;
                return cost;
            }
            var startValue = Value(startQty, start?.CostBasis ?? 0, priorYearEnd);
            var endValue = Value(endQty, end?.CostBasis ?? 0, asOf);

            var amount = instrument.Category == TaxCategory.Realized
                ? realized + dividends
                // Lager: the change in value over the year, with buys and sales counted through cost and gain.
                : endValue - (end?.CostBasis ?? 0) - (startValue - (start?.CostBasis ?? 0)) + realized + dividends;

            lines.Add(new TaxLine(
                id, instrument.Name, instrument.Isin, instrument.Symbol,
                instrument.Category, instrument.Source, instrument.OnPositiveList,
                Round(amount), Round(realized), Round(dividends),
                sells.Sum(t => t.Quantity), sells.Count == 0 ? null : sells.Max(t => t.Date),
                endQty, startQty > 0 ? startValue : null, endQty > 0 ? endValue : null,
                instrument.Category != TaxCategory.Realized && priceMissing));
        }
        return lines;
    }

    private static StockSavings StockSavingsResult(
        List<TaxAccount> accounts, DateOnly priorYearEnd, DateOnly asOf, decimal cap, UnitPrice price, decimal carriedTax)
    {
        var results = accounts.Select(account =>
        {
            var priceMissing = false;
            decimal ValueOn(DateOnly date)
            {
                var holdings = PortfolioCalculator.Calculate(account.Transactions, date);
                var value = holdings.Cash;
                foreach (var h in holdings.Holdings.Where(h => h.Quantity > 0))
                {
                    if (price(h.InstrumentId, date) is { } unit) value += h.Quantity * unit;
                    else { value += h.CostBasis; priceMissing = true; }
                }
                return Math.Round(value, 2);
            }

            var startValue = ValueOn(priorYearEnd);
            var endValue = ValueOn(asOf);
            var deposits = account.Transactions
                .Where(t => t.Date > priorYearEnd && t.Date <= asOf && t.Type is TransactionType.Deposit or TransactionType.Withdrawal)
                .Sum(t => t.Amount);
            var totalDeposits = account.Transactions
                .Where(t => t.Date <= asOf && t.Type is TransactionType.Deposit or TransactionType.Withdrawal)
                .Sum(t => t.Amount);
            // Tax rows are negative when paid and positive when refunded.
            var taxPaid = -account.Transactions
                .Where(t => t.Date > priorYearEnd && t.Date <= asOf && t.Type == TransactionType.Tax)
                .Sum(t => t.Amount);
            return new StockSavingsAccount(account.Id, account.Name, startValue, endValue, Round(deposits), Round(taxPaid),
                Round(endValue - startValue - deposits + taxPaid), Round(totalDeposits), priceMissing);
        }).ToList();

        var inYear = accounts.SelectMany(a => a.Transactions).Where(t => t.Date > priorYearEnd && t.Date <= asOf && t.InstrumentId is not null).ToList();
        var credit = inYear.GroupBy(t => t.InstrumentId).Sum(g =>
        {
            var withheld = -g.Where(t => t.Type == TransactionType.Tax).Sum(t => t.Amount);
            var dividends = g.Where(t => t.Type == TransactionType.Dividend).Sum(t => t.Amount);
            return Math.Max(0, Math.Min(withheld, dividends * TaxRules.StockSavingsRatePct / 100));
        });
        credit = Math.Round(credit, 0);

        var total = results.Sum(r => r.Return);
        var before = Math.Round(total * TaxRules.StockSavingsRatePct / 100, 0);
        var afterCredit = before - credit;
        var carried = Math.Max(0, carriedTax);
        var used = Math.Min(carried, Math.Max(0, afterCredit));
        var tax = Math.Max(0, afterCredit - used);
        var toCarry = Math.Max(0, -afterCredit) + carried - used;
        return new StockSavings(total, before, credit, used, tax, toCarry, cap, results);
    }

    private static decimal Round(decimal v) => Math.Round(v, 2);
}
