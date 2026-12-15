using FireCalc.Api.Portfolio;

namespace FireCalc.Api.Tests;

public sealed class FakeMarketData : IMarketData
{
    /// <summary>ISIN or free-text query → symbols the search returns.</summary>
    public Dictionary<string, List<SymbolMatch>> Search { get; } = [];
    public Dictionary<string, PriceHistory> Prices { get; } = [];
    public Dictionary<string, List<DailyClose>> Fx { get; } = [];
    private int _priceRequests;
    public int PriceRequests => _priceRequests;
    /// <summary>How long every call takes, to stand in for a slow price source.</summary>
    public TimeSpan Delay { get; set; }

    public Task<List<SymbolMatch>> SearchAsync(string query, CancellationToken ct) =>
        Task.FromResult(Search.GetValueOrDefault(query) ?? []);

    public async Task<PriceHistory?> GetDailyClosesAsync(string symbol, DateOnly from, CancellationToken ct)
    {
        Interlocked.Increment(ref _priceRequests);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        return Prices.TryGetValue(symbol, out var p)
            ? p with { Closes = p.Closes.Where(c => c.Date >= from).ToList() }
            : null;
    }

    public async Task<List<DailyClose>> GetFxRatesAsync(string currency, string quote, DateOnly from, CancellationToken ct)
    {
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        return (Fx.GetValueOrDefault(currency) ?? []).Where(r => r.Date >= from).ToList();
    }
}
