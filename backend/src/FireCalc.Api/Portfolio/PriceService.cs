using System.Collections.Concurrent;
using FireCalc.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace FireCalc.Api.Portfolio;

/// <summary>
/// Keeps stored daily prices and exchange rates up to date. Prices are fetched when a portfolio is
/// looked at and the stored ones are more than a few hours old, so no scheduled job is needed.
/// Only missing history is waited for: prices that are merely a few hours old are shown as they are
/// while newer ones are fetched alongside (see <see cref="PriceRefresher"/>).
/// </summary>
public sealed class PriceService(FireCalcDbContext db, IMarketData market, PriceRefreshState state, PriceRefresher refresher, ILogger<PriceService> log)
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(6);
    private const int MaxParallelFetches = 8;

    /// <summary>
    /// Makes sure prices and rates reach back to <paramref name="from"/>. History that is missing is
    /// fetched before this returns. Stored prices that are just old are refreshed alongside, and this
    /// only waits a moment for that, so a slow price source never holds up the page for long.
    /// </summary>
    public async Task RefreshAsync(IReadOnlyCollection<Guid> instrumentIds, DateOnly from, string currency, CancellationToken ct)
    {
        if (instrumentIds.Count == 0) return;
        switch (await NeedAsync(instrumentIds, from, currency, ct))
        {
            case Need.Now:
                await RefreshNowAsync(instrumentIds, from, currency, ct);
                break;
            case Need.Soon:
                await refresher.RefreshSoonAsync(instrumentIds, from, currency, ct);
                break;
        }
    }

    private enum Need { Nothing, Soon, Now }

    /// <summary>
    /// Whether anything must be fetched before the page can be shown (Now), only to bring stored
    /// prices up to date (Soon), or not at all. Reads the database only; it never calls the price source.
    /// </summary>
    private async Task<Need> NeedAsync(IReadOnlyCollection<Guid> instrumentIds, DateOnly from, string currency, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var need = Need.Nothing;
        var instruments = await db.Instruments.AsNoTracking()
            .Where(i => instrumentIds.Contains(i.Id))
            .Select(i => new { i.Id, i.PricesCheckedAt, i.Currency })
            .ToListAsync(ct);

        var stale = instruments.Where(i => i.PricesCheckedAt is null || now - i.PricesCheckedAt >= MaxAge).ToList();
        // Never checked, or its prices were reset (a new symbol, older transactions): nothing to show yet.
        if (stale.Any(i => i.PricesCheckedAt is null)) return Need.Now;
        if (stale.Count > 0)
        {
            var staleIds = stale.Select(i => i.Id).ToList();
            var firstDates = await db.InstrumentPrices
                .Where(p => staleIds.Contains(p.InstrumentId))
                .GroupBy(p => p.InstrumentId)
                .Select(g => new { g.Key, First = g.Min(p => p.Date) })
                .ToDictionaryAsync(x => x.Key, x => x.First, ct);
            // An instrument the source had no prices for stays without history; asking again can wait.
            if (firstDates.Values.Any(first => first > from.AddDays(7))) return Need.Now;
            need = Need.Soon;
        }

        foreach (var fx in instruments.Select(i => i.Currency).OfType<string>().Where(c => c != currency).Distinct())
        {
            var key = $"{fx}/{currency}";
            if (state.FxCheckedAt.TryGetValue(key, out var checkedAt) && checkedAt.From <= from
                && now - checkedAt.At < (checkedAt.Complete ? MaxAge : TimeSpan.FromMinutes(5))) continue;
            // Not checked since this server started. Rates that are already stored reach far enough
            // back to show the page, so a fresh start doesn't wait on the price source for them.
            var first = await db.FxRates.Where(r => r.Currency == fx && r.QuoteCurrency == currency)
                .MinAsync(r => (DateOnly?)r.Date, ct);
            if (first is null || first > from.AddDays(7)) return Need.Now;
            need = Need.Soon;
        }
        return need;
    }

    /// <summary>Finds missing symbols and fetches prices and rates back to <paramref name="from"/>.</summary>
    internal async Task RefreshNowAsync(IReadOnlyCollection<Guid> instrumentIds, DateOnly from, string currency, CancellationToken ct)
    {
        if (instrumentIds.Count == 0) return;
        await state.Lock.WaitAsync(ct);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var instruments = await db.Instruments.Where(i => instrumentIds.Contains(i.Id)).ToListAsync(ct);
            // Adding older transactions clears PricesCheckedAt, so missing history is fetched right away.
            var stale = instruments.Where(i => i.PricesCheckedAt is null || now - i.PricesCheckedAt >= MaxAge).ToList();
            if (stale.Count > 0)
            {
                var staleIds = stale.Select(i => i.Id).ToList();
                var stored = await db.InstrumentPrices
                    .Where(p => staleIds.Contains(p.InstrumentId))
                    .GroupBy(p => p.InstrumentId)
                    .Select(g => new { g.Key, First = g.Min(p => p.Date), Last = g.Max(p => p.Date) })
                    .ToDictionaryAsync(x => x.Key, x => (x.First, x.Last), ct);

                // Each instrument is a separate request to the price source, so they run a few at a time
                // rather than one after another. Only the network calls run side by side; the database
                // context is used again once they are all back.
                using var gate = new SemaphoreSlim(MaxParallelFetches);
                var fetched = await Task.WhenAll(stale.Select(async instrument =>
                {
                    await gate.WaitAsync(ct);
                    try
                    {
                        var symbol = instrument.Symbol ?? await FindSymbolAsync(instrument, ct);
                        if (symbol is null) return (instrument, symbol, From: from, History: (PriceHistory?)null);
                        var (first, last) = stored.TryGetValue(instrument.Id, out var range) ? range : ((DateOnly?)null, (DateOnly?)null);
                        var missingHistory = first is null || first > from.AddDays(7);
                        var fetchFrom = missingHistory || last is null ? from : last.Value.AddDays(-7);
                        return (instrument, symbol, From: fetchFrom, History: await market.GetDailyClosesAsync(symbol, fetchFrom, ct));
                    }
                    finally
                    {
                        gate.Release();
                    }
                }));

                foreach (var (instrument, symbol, fetchFrom, history) in fetched)
                {
                    instrument.PricesCheckedAt = now;
                    instrument.Symbol = symbol;
                    if (history is null) continue;

                    instrument.Currency = history.Currency;
                    await db.InstrumentPrices.Where(p => p.InstrumentId == instrument.Id && p.Date >= fetchFrom).ExecuteDeleteAsync(ct);
                    db.InstrumentPrices.AddRange(history.Closes
                        .Where(c => c.Date >= fetchFrom)
                        .DistinctBy(c => c.Date)
                        .Select(c => new InstrumentPrice { InstrumentId = instrument.Id, Date = c.Date, Close = c.Close }));
                }
                await db.SaveChangesAsync(ct);
            }

            var currencies = instruments.Select(i => i.Currency).OfType<string>().Where(c => c != currency).Distinct();
            foreach (var fx in currencies)
                await RefreshFxAsync(fx, currency, from, now, ct);
        }
        finally
        {
            state.Lock.Release();
        }
    }

    public async Task<List<SymbolMatch>> SearchAsync(string query, CancellationToken ct) => await market.SearchAsync(query, ct);

    /// <summary>The latest close for a symbol, so people can check a search result against their broker.</summary>
    public async Task<(string Currency, DailyClose Close)?> QuoteAsync(string symbol, CancellationToken ct)
    {
        var history = await market.GetDailyClosesAsync(symbol, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-10), ct);
        return history?.Closes.LastOrDefault() is { } last ? (history.Currency, last) : null;
    }

    /// <summary>Forgets an instrument's stored prices, e.g. after its symbol was corrected.</summary>
    public async Task ResetPricesAsync(Instrument instrument, CancellationToken ct)
    {
        await db.InstrumentPrices.Where(p => p.InstrumentId == instrument.Id).ExecuteDeleteAsync(ct);
        instrument.PricesCheckedAt = null;
        instrument.Currency = null;
    }

    private async Task<string?> FindSymbolAsync(Instrument instrument, CancellationToken ct)
    {
        if (instrument.Isin is null) return null;
        var matches = await market.SearchAsync(instrument.Isin, ct);
        // Prefer the home market: Copenhagen for Danish ISINs, and so on.
        var home = instrument.Isin[..2] switch
        {
            "DK" => ".CO",
            "SE" => ".ST",
            "NO" => ".OL",
            "FI" => ".HE",
            _ => null,
        };
        var pick = (home is null ? null : matches.FirstOrDefault(m => m.Symbol.EndsWith(home, StringComparison.OrdinalIgnoreCase)))
            ?? matches.FirstOrDefault();
        if (pick is null) log.LogInformation("No price symbol found for {Isin}", instrument.Isin);
        // Kept to tell funds from shares on the tax page. Only this instrument's own fields are set, so it is
        // safe while other instruments are looked up side by side.
        if (pick?.Type is { Length: > 0 and <= 20 } type) instrument.QuoteType = type;
        return pick?.Symbol;
    }

    private async Task RefreshFxAsync(string fx, string quote, DateOnly from, DateTimeOffset now, CancellationToken ct)
    {
        var key = $"{fx}/{quote}";
        // A check only counts if it reached back as far as this one needs. When the source had no rates
        // that far back, it is asked again sooner in case they turn up.
        if (state.FxCheckedAt.TryGetValue(key, out var checkedAt) && checkedAt.From <= from
            && now - checkedAt.At < (checkedAt.Complete ? MaxAge : TimeSpan.FromMinutes(5))) return;

        var stored = await db.FxRates.Where(r => r.Currency == fx && r.QuoteCurrency == quote)
            .GroupBy(r => 1)
            .Select(g => new { First = g.Min(r => r.Date), Last = g.Max(r => r.Date) })
            .SingleOrDefaultAsync(ct);
        var missingHistory = stored is null || stored.First > from.AddDays(7);
        var fetchFrom = missingHistory || stored is null ? from : stored.Last.AddDays(-7);
        var rates = await market.GetFxRatesAsync(fx, quote, fetchFrom, ct);
        var first = new[] { stored?.First, rates.Count > 0 ? rates.Min(r => r.Date) : null }.Min();
        state.FxCheckedAt[key] = (now, from, first is not null && first <= from.AddDays(7));
        if (rates.Count == 0) return;

        await db.FxRates.Where(r => r.Currency == fx && r.QuoteCurrency == quote && r.Date >= fetchFrom).ExecuteDeleteAsync(ct);
        db.FxRates.AddRange(rates.DistinctBy(r => r.Date).Select(r => new FxRate { Currency = fx, QuoteCurrency = quote, Date = r.Date, Rate = r.Close }));
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>App-wide refresh bookkeeping: one refresh at a time, and when each rate was last asked for.</summary>
public sealed class PriceRefreshState
{
    public SemaphoreSlim Lock { get; } = new(1, 1);
    public ConcurrentDictionary<string, (DateTimeOffset At, DateOnly From, bool Complete)> FxCheckedAt { get; } = new();
}

/// <summary>
/// Brings stored prices up to date beside the request that noticed they were old. The request waits a
/// short while, so a quick price source still gives fresh prices at once; past that it answers with the
/// stored ones and the refresh finishes on its own, with its own database context. One refresh runs at a
/// time, and requests that come while it runs share its waiting time instead of adding their own.
/// </summary>
public sealed class PriceRefresher(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, ILogger<PriceRefresher> log)
{
    /// <summary>How long a request waits for a refresh before it uses the stored prices.</summary>
    public TimeSpan WaitBudget { get; set; } = TimeSpan.FromSeconds(1.5);

    private readonly Lock _gate = new();
    private Task _running = Task.CompletedTask;
    private DateTimeOffset _waitUntil;

    public async Task RefreshSoonAsync(IReadOnlyCollection<Guid> instrumentIds, DateOnly from, string currency, CancellationToken ct)
    {
        Task running;
        TimeSpan wait;
        lock (_gate)
        {
            if (_running.IsCompleted)
            {
                // A request that comes while another refresh runs doesn't start its own: its instruments are
                // still old the next time they are looked at, and are refreshed then.
                var ids = instrumentIds.ToList();
                _running = Task.Run(() => RunAsync(ids, from, currency));
                _waitUntil = DateTimeOffset.UtcNow + WaitBudget;
            }
            running = _running;
            wait = _waitUntil - DateTimeOffset.UtcNow;
        }
        if (wait > TimeSpan.Zero)
            await Task.WhenAny(running, Task.Delay(wait, ct));
    }

    private async Task RunAsync(List<Guid> instrumentIds, DateOnly from, string currency)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PriceService>()
                .RefreshNowAsync(instrumentIds, from, currency, lifetime.ApplicationStopping);
        }
        catch (Exception e)
        {
            // When shutting down, the next look at the portfolio simply tries again.
            if (!lifetime.ApplicationStopping.IsCancellationRequested)
                log.LogWarning(e, "Refreshing prices in the background failed");
        }
    }
}
