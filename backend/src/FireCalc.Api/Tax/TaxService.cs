using System.Text.RegularExpressions;
using FireCalc.Api.Data;
using FireCalc.Api.Portfolio;
using Microsoft.EntityFrameworkCore;

namespace FireCalc.Api.Tax;

public record TaxAccountDto(Guid Id, string Name, AccountTaxType TaxType, bool Archived);

public record PositiveListInfo(DateTimeOffset? FetchedAt, string? Source, int? ListYear);

public record TaxReport(
    string Currency,
    TaxResult Result,
    TaxSettingsDto Settings,
    PositiveListInfo PositiveList,
    List<TaxAccountDto> Accounts);

public record TaxSettingsDto(bool Married, decimal CarriedLoss, decimal StockSavingsCarriedTax, decimal CapitalIncomeRatePct);

/// <summary>Gathers a user's investment accounts, prices and the positive list, and runs <see cref="TaxCalculator"/>.</summary>
public sealed partial class TaxService(FireCalcDbContext db, PriceService prices, PositiveListService positiveList)
{
    private const int MaxPriceAgeDays = 30;

    [GeneratedRegex(@"\b(ETF|ETC|UCITS|iShares|Xtrackers|Vanguard|SPDR|Amundi|Invesco|Lyxor|WisdomTree|VanEck|Fund|Index|Acc|Dist)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FundName();

    /// <summary>
    /// How a security is taxed when the user hasn't said: on SKAT's list it is lager aktieindkomst; a fund that
    /// isn't on it is an investment company taxed as kapitalindkomst, unless it is Danish (most Danish funds that
    /// aren't on the list are distributing investeringsforeninger, taxed like shares); anything else is a share.
    /// </summary>
    public static TaxCategory Guess(string name, string? isin, string? quoteType, bool onPositiveList)
    {
        if (onPositiveList) return TaxCategory.PositiveList;
        var fund = quoteType is "ETF" or "MUTUALFUND" || FundName().IsMatch(name);
        if (!fund) return TaxCategory.Realized;
        return isin is not null && isin.StartsWith("DK", StringComparison.Ordinal) ? TaxCategory.Realized : TaxCategory.CapitalIncome;
    }

    public async Task<TaxReport> BuildAsync(User user, int year, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var yearEnd = new DateOnly(year, 12, 31);
        var asOf = yearEnd < today ? yearEnd : today;
        var priorYearEnd = new DateOnly(year - 1, 12, 31);

        var import = await positiveList.RefreshAsync(ct);

        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.UserId == user.Id && a.Type == AccountType.Investment)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(ct);
        var accountIds = accounts.Select(a => a.Id).ToList();
        var transactions = (await db.Transactions.AsNoTracking()
                .Where(t => accountIds.Contains(t.AccountId) && t.Date <= asOf)
                .ToListAsync(ct))
            .ToLookup(t => t.AccountId);

        var instrumentIds = transactions.SelectMany(g => g).Select(t => t.InstrumentId).OfType<Guid>().Distinct().ToList();
        if (instrumentIds.Count > 0)
            await prices.RefreshAsync(instrumentIds, priorYearEnd.AddDays(-MaxPriceAgeDays), user.Currency, ct);

        var instruments = await db.Instruments.AsNoTracking().Where(i => instrumentIds.Contains(i.Id)).ToListAsync(ct);
        var choices = await db.InstrumentTaxChoices.AsNoTracking()
            .Where(c => c.UserId == user.Id)
            .ToDictionaryAsync(c => c.InstrumentId, c => c.Category, ct);
        var (listYear, listed) = await positiveList.ForYearAsync(year, instruments.Select(i => i.Isin).OfType<string>(), ct);

        var taxInstruments = instruments.ToDictionary(i => i.Id, i =>
        {
            var onList = i.Isin is not null && listed.Contains(i.Isin);
            var (category, source) = choices.TryGetValue(i.Id, out var chosen)
                ? (chosen, CategorySource.Choice)
                : (Guess(i.Name, i.Isin, i.QuoteType, onList), onList ? CategorySource.List : CategorySource.Guess);
            return new TaxInstrument(i.Id, i.Name, i.Isin, i.Symbol, category, source, onList);
        });

        var price = await PriceLookupAsync(instruments, user.Currency, priorYearEnd, asOf, ct);
        var settings = await db.TaxSettings.AsNoTracking().SingleOrDefaultAsync(s => s.UserId == user.Id && s.Year == year, ct)
            ?? new TaxSettings { UserId = user.Id, Year = year };

        var result = TaxCalculator.Calculate(
            year, asOf,
            accounts.Select(a => new TaxAccount(a.Id, a.Name, a.TaxType, transactions[a.Id].ToList())).ToList(),
            taxInstruments, price, settings);

        return new TaxReport(
            user.Currency, result,
            new TaxSettingsDto(settings.Married, settings.CarriedLoss, settings.StockSavingsCarriedTax, settings.CapitalIncomeRatePct),
            new PositiveListInfo(import?.FetchedAt, import?.Source, listYear),
            accounts.Where(a => transactions[a.Id].Any()).Select(a => new TaxAccountDto(a.Id, a.Name, a.TaxType, a.Archived)).ToList());
    }

    /// <summary>Loads the closes and rates around the two dates that matter and answers from memory.</summary>
    private async Task<UnitPrice> PriceLookupAsync(List<Instrument> instruments, string currency, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var ids = instruments.Select(i => i.Id).ToList();
        var windowStart = from.AddDays(-MaxPriceAgeDays);
        var closes = (await db.InstrumentPrices.AsNoTracking()
                .Where(p => ids.Contains(p.InstrumentId) && p.Date >= windowStart && p.Date <= to)
                .ToListAsync(ct))
            .GroupBy(p => p.InstrumentId)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.Date).ToList());
        var currencies = instruments.Select(i => i.Currency).OfType<string>().Where(c => c != currency).Distinct().ToList();
        var rates = (await db.FxRates.AsNoTracking()
                .Where(r => currencies.Contains(r.Currency) && r.QuoteCurrency == currency && r.Date >= windowStart && r.Date <= to)
                .ToListAsync(ct))
            .GroupBy(r => r.Currency)
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Date).ToList());
        var byId = instruments.ToDictionary(i => i.Id);

        return (id, date) =>
        {
            var earliest = date.AddDays(-MaxPriceAgeDays);
            var close = closes.GetValueOrDefault(id)?.LastOrDefault(p => p.Date <= date && p.Date >= earliest)?.Close;
            if (close is null) return null;
            var instrumentCurrency = byId[id].Currency;
            if (instrumentCurrency is null || instrumentCurrency == currency) return close;
            var rate = rates.GetValueOrDefault(instrumentCurrency)?.LastOrDefault(r => r.Date <= date && r.Date >= earliest)?.Rate;
            return rate is null ? null : close * rate;
        };
    }
}
