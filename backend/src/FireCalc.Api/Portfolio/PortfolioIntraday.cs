namespace FireCalc.Api.Portfolio;

public record IntradayPoint(DateTimeOffset Time, decimal Value);
public record PortfolioIntradayDto(string Currency, decimal PreviousClose, List<IntradayPoint> Points);

/// <summary>
/// Today's portfolio value in 5-minute steps, for the "1d" chart. Each position held now is scaled by
/// its intraday price relative to its latest price, so currency rates stay as in today's valuation;
/// cash and positions without intraday prices stay flat. Trades made today are not replayed.
/// </summary>
public sealed class PortfolioIntraday(PortfolioValuation valuation, IMarketData market)
{
    public async Task<PortfolioIntradayDto> BuildAsync(Guid userId, string currency, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var accounts = await valuation.ValueAsync(userId, currency, today, refresh: false, ct);
        var total = accounts.Sum(a => a.Value);

        // One request per symbol, however many accounts hold it.
        var held = accounts.SelectMany(a => a.Positions)
            .Where(p => p.Quantity > 0 && !string.IsNullOrEmpty(p.Symbol) && !p.PriceMissing)
            .GroupBy(p => p.Symbol!)
            .Select(g => (Symbol: g.Key, Value: g.Sum(p => p.Value)))
            .ToList();
        var fetched = await Task.WhenAll(held.Select(async h => (h.Symbol, h.Value, Prices: await market.GetIntradayAsync(h.Symbol, ct))));

        var series = new List<(decimal Value, decimal Previous, List<IntradayPrice> Prices, decimal Last)>();
        foreach (var (_, value, prices) in fetched)
        {
            if (prices is null || prices.Prices.Count == 0 || prices.Prices[^1].Price == 0) continue;
            var last = prices.Prices[^1].Price;
            series.Add((value, prices.PreviousClose ?? prices.Prices[0].Price, prices.Prices, last));
        }

        // Markets in other time zones may still show an earlier session; those count as flat today.
        var day = series.Count == 0 ? (DateOnly?)null : series.Max(s => DateOnly.FromDateTime(s.Prices[^1].Time.UtcDateTime));
        var flat = total - series.Sum(s => s.Value);
        var previousClose = flat;
        var live = new List<(decimal Value, decimal Previous, List<IntradayPrice> Prices, decimal Last)>();
        foreach (var s in series)
        {
            if (DateOnly.FromDateTime(s.Prices[^1].Time.UtcDateTime) != day)
            {
                flat += s.Value;
                previousClose += s.Value;
                continue;
            }
            previousClose += s.Value * s.Previous / s.Last;
            live.Add((s.Value, s.Previous, s.Prices.Where(p => DateOnly.FromDateTime(p.Time.UtcDateTime) == day).ToList(), s.Last));
        }

        var times = live.SelectMany(s => s.Prices.Select(p => p.Time)).Distinct().Order().ToList();
        var points = new List<IntradayPoint>(times.Count);
        var index = new int[live.Count];
        foreach (var t in times)
        {
            var value = flat;
            for (var i = 0; i < live.Count; i++)
            {
                var (v, previous, prices, last) = live[i];
                while (index[i] + 1 < prices.Count && prices[index[i] + 1].Time <= t) index[i]++;
                // Before a market opens, its position sits at yesterday's close.
                var price = prices[index[i]].Time <= t ? prices[index[i]].Price : previous;
                value += v * price / last;
            }
            points.Add(new IntradayPoint(t, Math.Round(value, 2)));
        }
        return new PortfolioIntradayDto(currency, Math.Round(previousClose, 2), points);
    }
}
