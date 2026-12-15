using System.Globalization;
using System.Text;
using FireCalc.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace FireCalc.Api.Portfolio;

/// <summary>
/// Who sees which securities. Shared rows (no owner) are read by everyone who holds them but changed only by
/// the price lookup; a user's own rows are seen and changed by that user alone. A person who corrects a shared
/// security gets an own copy, so the correction never reaches anyone else.
/// </summary>
public static class InstrumentAccess
{
    public const int MaxNameLength = 200;

    /// <summary>The shared securities and the user's own, own ones first when both match.</summary>
    public static IQueryable<Instrument> Visible(this IQueryable<Instrument> instruments, Guid userId) =>
        instruments.Where(i => i.OwnerUserId == null || i.OwnerUserId == userId).OrderBy(i => i.OwnerUserId == null);

    /// <summary>
    /// A name as it may be shown and handed to an assistant over MCP: one line of printable text. Line breaks,
    /// control and invisible formatting characters are dropped and runs of spaces become one.
    /// </summary>
    public static string CleanName(string? raw, string fallback)
    {
        var sb = new StringBuilder();
        var space = false;
        foreach (var ch in raw ?? "")
        {
            if (char.IsWhiteSpace(ch)) { space = sb.Length > 0; continue; }
            if (char.GetUnicodeCategory(ch) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
                continue;
            if (sb.Length + (space ? 1 : 0) >= MaxNameLength) break;
            if (space) sb.Append(' ');
            space = false;
            sb.Append(ch);
        }
        var name = sb.ToString();
        return name.Length > 0 ? name : fallback.Length > MaxNameLength ? fallback[..MaxNameLength] : fallback;
    }

    /// <summary>
    /// Gives the user an own copy of a shared security, moves their transactions and tax choice to it and
    /// returns it. Prices come along when the symbol stays the same; otherwise they are fetched for the new one.
    /// </summary>
    public static async Task<Instrument> CopyForUserAsync(FireCalcDbContext db, Instrument shared, Guid userId, string? symbol, string name, CancellationToken ct)
    {
        var sameSymbol = symbol == shared.Symbol;
        var copy = new Instrument
        {
            OwnerUserId = userId,
            Isin = shared.Isin,
            Symbol = symbol,
            Name = name,
            Currency = sameSymbol ? shared.Currency : null,
            QuoteType = sameSymbol ? shared.QuoteType : null,
            PricesCheckedAt = sameSymbol ? shared.PricesCheckedAt : null,
        };

        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.Instruments.Add(copy);
            await db.SaveChangesAsync(ct);
            if (sameSymbol)
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""INSERT INTO "InstrumentPrices" ("InstrumentId", "Date", "Close") SELECT {copy.Id}, "Date", "Close" FROM "InstrumentPrices" WHERE "InstrumentId" = {shared.Id}""", ct);
            await db.Transactions
                .Where(t => t.InstrumentId == shared.Id && db.Accounts.Any(a => a.Id == t.AccountId && a.UserId == userId))
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.InstrumentId, copy.Id), ct);
            await db.InstrumentTaxChoices
                .Where(c => c.UserId == userId && c.InstrumentId == shared.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.InstrumentId, copy.Id), ct);
            await tx.CommitAsync(ct);
        });
        return copy;
    }
}
