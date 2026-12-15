namespace FireCalc.Api.Tax;

/// <summary>A year's limits for Danish tax on shares, from skat.dk and Skatteministeriet's yearly amounts.</summary>
public record TaxYear(
    int Year,
    /// <summary>Aktieindkomst up to this is taxed at <see cref="TaxRules.LowRatePct"/>, above it at <see cref="TaxRules.HighRatePct"/>. Doubled for a married couple.</summary>
    decimal ProgressionLimit,
    /// <summary>The most that may be paid into an aktiesparekonto (indskudsloft).</summary>
    decimal StockSavingsDepositCap);

public static class TaxRules
{
    public const decimal LowRatePct = 27m;
    public const decimal HighRatePct = 42m;
    public const decimal StockSavingsRatePct = 17m;
    /// <summary>Roughly kommuneskat plus bundskat on positive kapitalindkomst, before topskat. The user can change it.</summary>
    public const decimal DefaultCapitalIncomeRatePct = 37m;

    private static readonly Dictionary<int, TaxYear> Years = new()
    {
        [2024] = new(2024, 61_000m, 135_900m),
        [2025] = new(2025, 67_500m, 166_200m),
        [2026] = new(2026, 79_400m, 174_200m),
        [2027] = new(2027, 89_600m, 179_300m),
    };

    public static int FirstYear => Years.Keys.Min();

    /// <summary>The year's limits, or the latest known ones for a later year (marked as not yet known).</summary>
    public static (TaxYear Rules, bool Known) For(int year)
    {
        if (Years.TryGetValue(year, out var rules)) return (rules, true);
        var fallback = year < FirstYear ? Years[FirstYear] : Years[Years.Keys.Max()];
        return (fallback with { Year = year }, false);
    }

    /// <summary>Tax on a year's aktieindkomst: 27 % up to the limit, 42 % above it. Nothing on a loss.</summary>
    public static decimal ShareIncomeTax(decimal income, decimal limit)
    {
        if (income <= 0) return 0;
        var low = Math.Min(income, limit);
        return Math.Round(low * LowRatePct / 100 + (income - low) * HighRatePct / 100, 0);
    }
}
