using FireCalc.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace FireCalc.Api.Portfolio;

/// <summary>Where one broker account's rows in a file go, and what happens to them.</summary>
/// <remarks>FirstTime: the app hasn't seen this broker account before, so the person may want to say where it goes.</remarks>
public record ImportTarget(
    string? BrokerAccount, Guid? AccountId, string AccountName, bool IsNew, AccountTaxType TaxType,
    int New, int Moved, int Duplicates, bool FirstTime = false);

/// <summary>
/// The person's choice for a broker account seen for the first time: an existing account, or (AccountId null) a new
/// one with this name and tax type. BrokerAccount null stands for rows the file doesn't tie to a broker account.
/// </summary>
public record ImportMapping(string? BrokerAccount, Guid? AccountId, string? Name, AccountTaxType? TaxType);

public class ImportMappingException(string message) : Exception(message);

public record ImportOutcome(List<ImportTarget> Targets, List<ImportRow> Fresh, int Moved, int Duplicates);

/// <summary>
/// Saves imported rows. A file can hold several broker accounts (Saxo puts the aktiesparekonto and the ordinary
/// depot in one export, told apart by "Konto ID"): each is sent to the app account that has that id, the chosen
/// account the first time, or a new account (an aktiesparekonto when the id ends in "ASK"). Rows already imported
/// into another of the user's accounts are moved rather than copied, which also splits an earlier mixed import.
/// </summary>
public sealed class TransactionImport(FireCalcDbContext db)
{
    private static readonly HashSet<TransactionType> Trades = [TransactionType.Buy, TransactionType.Sell];

    public Task<ImportOutcome> RunAsync(User user, Account chosen, string broker, List<ImportRow> rows, bool commit, CancellationToken ct) =>
        RunAsync(user, chosen, broker, rows, null, commit, ct);

    /// <param name="chosen">The account picked for the import, or null to work it out from the file (and the
    /// account names) and create what's missing.</param>
    public async Task<ImportOutcome> RunAsync(
        User user, Account? chosen, string broker, List<ImportRow> rows, IReadOnlyList<ImportMapping>? mapping, bool commit, CancellationToken ct)
    {
        var accounts = await db.Accounts.Where(a => a.UserId == user.Id && a.Type == AccountType.Investment).ToListAsync(ct);
        var label = Label(broker);
        // Without a pick, an unlinked account named after the broker ("Saxo") is the natural place.
        chosen ??= accounts.Where(a => !a.Archived && a.BrokerAccountId is null && a.Name.Contains(label, StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.TaxType == AccountTaxType.Normal ? 0 : 1).ThenBy(a => a.CreatedAt).FirstOrDefault();
        var plan = Route(user, chosen, broker, rows, accounts, mapping ?? []);
        var accountIds = accounts.Select(a => a.Id).ToList();

        var ids = rows.Select(r => r.ExternalId).Distinct().ToList();
        var stored = await db.Transactions
            .Where(t => accountIds.Contains(t.AccountId) && t.Source == broker && ids.Contains(t.ExternalId!))
            .ToListAsync(ct);

        var targets = new List<ImportTarget>();
        var allFresh = new List<ImportRow>();
        var toMove = new List<(PortfolioTransaction Tx, Account To)>();
        foreach (var (brokerAccount, target, isNew, firstTime, group) in plan)
        {
            var inTarget = stored.Where(t => t.AccountId == target.Id).Select(t => t.ExternalId!).ToHashSet();
            var elsewhere = stored.Where(t => t.AccountId != target.Id).GroupBy(t => t.ExternalId!).ToDictionary(g => g.Key, g => g.First());
            var unique = group.DistinctBy(r => r.ExternalId).ToList();
            var fresh = new List<ImportRow>();
            var moved = new List<PortfolioTransaction>();
            foreach (var r in unique)
            {
                if (inTarget.Contains(r.ExternalId)) continue;
                // Without a broker account in the file there is nothing to say where a row belongs, so only the
                // chosen account counts, as before.
                if (brokerAccount is not null && elsewhere.TryGetValue(r.ExternalId, out var tx))
                {
                    moved.Add(tx);
                    continue;
                }
                fresh.Add(r);
            }

            if (broker == "saxo" && fresh.Any(r => Trades.Contains(r.Type)))
            {
                var claimedInTarget = unique.Where(r => inTarget.Contains(r.ExternalId)).ToList();
                fresh = await MatchBookedTradesAsync(target, claimedInTarget, fresh, accountIds, broker, brokerAccount is not null, moved, ct);
            }

            toMove.AddRange(moved.Select(t => (t, target)));
            allFresh.AddRange(fresh.Select(r => r with { BrokerAccount = brokerAccount }));
            targets.Add(new ImportTarget(brokerAccount, isNew ? null : target.Id, target.Name, isNew, target.TaxType,
                fresh.Count, moved.Count, unique.Count - fresh.Count - moved.Count, firstTime));
        }

        if (commit)
        {
            foreach (var (brokerAccount, target, isNew, _, _) in plan)
            {
                // A new account is only made when it gets something.
                if (isNew && targets.First(t => t.BrokerAccount == brokerAccount) is { } t && t.New + t.Moved > 0) db.Accounts.Add(target);
                else if (brokerAccount is not null) target.BrokerAccountId ??= brokerAccount;
            }
            foreach (var (tx, to) in toMove) tx.AccountId = to.Id;
            await AddAsync(plan, allFresh, broker, user.Id, ct);
            await db.SaveChangesAsync(ct);
        }

        return new ImportOutcome(targets, allFresh, toMove.Count, targets.Sum(t => t.Duplicates));
    }

    private static string Label(string broker) => broker == "saxo" ? "Saxo" : "Nordnet";

    private static List<(string? BrokerAccount, Account Account, bool IsNew, bool FirstTime, List<ImportRow> Rows)> Route(
        User user, Account? chosen, string broker, List<ImportRow> rows, List<Account> accounts, IReadOnlyList<ImportMapping> mapping)
    {
        static bool IsStockSavings(string id) => id.EndsWith("ASK", StringComparison.OrdinalIgnoreCase);
        var label = Label(broker);
        var plan = new List<(string?, Account, bool, bool, List<ImportRow>)>();
        var names = accounts.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var picked = new HashSet<Guid>();
        var chosenTaken = false;

        Account New(string name, AccountTaxType taxType, string? id)
        {
            names.Add(name);
            return new Account { UserId = user.Id, Name = name, Type = AccountType.Investment, TaxType = taxType, BrokerAccountId = id };
        }
        Account Pick(Guid accountId)
        {
            var account = accounts.FirstOrDefault(a => a.Id == accountId)
                ?? throw new ImportMappingException("The chosen account isn't one of your investment accounts.");
            if (!picked.Add(account.Id)) throw new ImportMappingException("Each account can take only one account from the file.");
            chosenTaken |= account.Id == chosen?.Id;
            return account;
        }

        // The chosen account's own id first, then ordinary depots, so it keeps the depot it was used for.
        var groups = rows.GroupBy(r => r.BrokerAccount)
            .OrderBy(g => g.Key is not null && g.Key == chosen?.BrokerAccountId ? 0 : 1)
            .ThenBy(g => g.Key is not null && IsStockSavings(g.Key) ? 1 : 0)
            .ThenBy(g => g.Key)
            .ToList();
        // Accounts the person mapped can't also be picked by default for another group.
        foreach (var m in mapping.Where(m => m.AccountId is not null)) chosenTaken |= m.AccountId == chosen?.Id;

        foreach (var g in groups)
        {
            var id = g.Key;
            if (id is not null && accounts.FirstOrDefault(a => a.BrokerAccountId == id) is { } known)
            {
                chosenTaken |= known.Id == chosen?.Id;
                picked.Add(known.Id);
                plan.Add((id, known, false, false, g.ToList()));
                continue;
            }
            // A file without broker accounts can't be remembered, so it's "first time" whenever nothing was picked.
            var firstTime = id is not null || chosen is null;
            if (mapping.FirstOrDefault(m => m.BrokerAccount == id) is { } choice)
            {
                if (choice.AccountId is { } accountId) plan.Add((id, Pick(accountId), false, firstTime, g.ToList()));
                else
                {
                    var taxType = choice.TaxType ?? (id is not null && IsStockSavings(id) ? AccountTaxType.StockSavings : AccountTaxType.Normal);
                    var name = string.IsNullOrWhiteSpace(choice.Name) ? DefaultName(id, taxType) : choice.Name.Trim();
                    plan.Add((id, New(name.Length <= 100 ? name : name[..100], taxType, id), true, firstTime, g.ToList()));
                }
                continue;
            }
            if (id is null)
            {
                if (chosen is not null) plan.Add((null, chosen, false, firstTime, g.ToList()));
                else plan.Add((null, New(DefaultName(null, AccountTaxType.Normal), AccountTaxType.Normal, null), true, true, g.ToList()));
                continue;
            }
            var stockSavings = IsStockSavings(id);
            if (chosen is not null && !chosenTaken && chosen.BrokerAccountId is null && stockSavings == (chosen.TaxType == AccountTaxType.StockSavings))
            {
                chosenTaken = true;
                picked.Add(chosen.Id);
                plan.Add((id, chosen, false, true, g.ToList()));
                continue;
            }
            var type = stockSavings ? AccountTaxType.StockSavings : AccountTaxType.Normal;
            plan.Add((id, New(DefaultName(id, type), type, id), true, true, g.ToList()));
        }
        return plan;

        // "Saxo" for the first ordinary depot when the name is free, "Saxo 116642" after that.
        string DefaultName(string? id, AccountTaxType taxType)
        {
            if (taxType == AccountTaxType.StockSavings && !names.Contains($"{label} aktiesparekonto")) return $"{label} aktiesparekonto";
            if (!names.Contains(label)) return label;
            var name = id is null ? label : $"{label} {id}";
            for (var n = 2; names.Contains(name); n++) name = $"{label} {id ?? ""} {n}".Replace("  ", " ");
            return name;
        }
    }

    /// <summary>
    /// Saxo's trades are keyed on the order id, which only the extended export carries (the plain one has the trade
    /// id). So a trade is also already imported when the same buy or sale is booked from Saxo before: in the target
    /// it is a duplicate, and in another account (with a broker account to go by) it is moved.
    /// </summary>
    private async Task<List<ImportRow>> MatchBookedTradesAsync(
        Account target, List<ImportRow> claimedInTarget, List<ImportRow> fresh, List<Guid> accountIds, string broker,
        bool canMove, List<PortfolioTransaction> moved, CancellationToken ct)
    {
        var dates = fresh.Select(r => r.Date).Distinct().ToList();
        var movedIds = moved.Select(t => t.Id).ToHashSet();
        var booked = await db.Transactions.Include(t => t.Instrument)
            .Where(t => accountIds.Contains(t.AccountId) && t.Source == broker && dates.Contains(t.Date)
                && (t.Type == TransactionType.Buy || t.Type == TransactionType.Sell))
            .ToListAsync(ct);
        static (DateOnly, TransactionType, string?, decimal, decimal) Key(ImportRow r) => (r.Date, r.Type, r.Isin, r.Quantity, r.Amount);
        static (DateOnly, TransactionType, string?, decimal, decimal) TxKey(PortfolioTransaction t) => (t.Date, t.Type, t.Instrument?.Isin, t.Quantity, t.Amount);

        var inTarget = booked.Where(t => t.AccountId == target.Id).GroupBy(TxKey).ToDictionary(g => g.Key, g => g.Count());
        var others = booked.Where(t => t.AccountId != target.Id && !movedIds.Contains(t.Id)).GroupBy(TxKey).ToDictionary(g => g.Key, g => new Queue<PortfolioTransaction>(g));
        // Trades in this file found by id already account for their booked twin, so each booked trade
        // matches at most one row: two equal trades on one day still both import.
        foreach (var r in claimedInTarget)
            if (inTarget.GetValueOrDefault(Key(r)) > 0) inTarget[Key(r)]--;

        return fresh.Where(r =>
        {
            if (!Trades.Contains(r.Type)) return true;
            if (inTarget.GetValueOrDefault(Key(r)) > 0)
            {
                inTarget[Key(r)]--;
                return false;
            }
            if (canMove && others.TryGetValue(Key(r), out var queue) && queue.Count > 0)
            {
                moved.Add(queue.Dequeue());
                return false;
            }
            return true;
        }).ToList();
    }

    private async Task AddAsync(
        List<(string? BrokerAccount, Account Account, bool IsNew, bool FirstTime, List<ImportRow> Rows)> plan, List<ImportRow> fresh, string broker, Guid userId, CancellationToken ct)
    {
        if (fresh.Count == 0) return;
        var isins = fresh.Select(r => r.Isin).OfType<string>().Distinct().ToList();
        // The person's own copy of a security wins over the shared one.
        var instruments = (await db.Instruments.Visible(userId).Where(i => isins.Contains(i.Isin!)).ToListAsync(ct))
            .GroupBy(i => i.Isin!).ToDictionary(g => g.Key, g => g.First());
        foreach (var row in fresh.Where(r => r.Isin is not null))
        {
            if (!instruments.TryGetValue(row.Isin!, out var instrument))
            {
                // New securities are the person's own, so the name in their file is never shown to anyone else.
                instrument = new Instrument { OwnerUserId = userId, Isin = row.Isin, Name = InstrumentAccess.CleanName(row.Name, row.Isin!) };
                instruments[row.Isin!] = instrument;
                db.Instruments.Add(instrument);
            }
            if (instrument.OwnerUserId == userId) instrument.Symbol ??= row.Symbol;
            // Older transactions may need price history that isn't stored yet.
            instrument.PricesCheckedAt = null;
        }

        var accountFor = plan.ToDictionary(p => p.BrokerAccount ?? "", p => p.Account);
        db.Transactions.AddRange(fresh.Select(r => new PortfolioTransaction
        {
            AccountId = accountFor[r.BrokerAccount ?? ""].Id,
            Instrument = r.Isin is null ? null : instruments[r.Isin],
            Date = r.Date,
            Type = r.Type,
            Quantity = r.Quantity,
            Price = r.Price,
            Amount = r.Amount,
            Note = r.Type == TransactionType.Other ? Truncate(r.RawType, 500) : null,
            Source = broker,
            ExternalId = Truncate(r.ExternalId, 64),
            // Keeps the file's order for rows on the same day (Nordnet lists newest first).
            CreatedAt = DateTimeOffset.UtcNow.AddTicks(-r.Line),
        }));
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
