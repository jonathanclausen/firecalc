using System.Text.RegularExpressions;
using FireCalc.Api.Data;
using FireCalc.Api.Portfolio;
using Microsoft.EntityFrameworkCore;

namespace FireCalc.Api.Tax;

/// <summary>SKAT's list of aktiebaserede investeringsselskaber, as downloaded: ISINs per calendar year.</summary>
public record PositiveListFile(string Source, Dictionary<int, List<(string Isin, string Name)>> Years);

public interface IPositiveListSource
{
    /// <summary>Downloads the newest list, or null when skat.dk can't be reached or the file isn't found.</summary>
    Task<PositiveListFile?> FetchAsync(CancellationToken ct);
}

/// <summary>
/// Finds the list on skat.dk's page for investeringsforeninger (the file name changes with each release, so it is
/// looked up from the page's link) and reads it. The workbook has one sheet per year, named by the year.
/// </summary>
public sealed partial class SkatPositiveListSource(HttpClient http, ILogger<SkatPositiveListSource> log) : IPositiveListSource
{
    public const string PageUrl = "https://skat.dk/erhverv/ekapital/vaerdipapirer/beviser-og-aktier-i-investeringsforeninger-og-selskaber-ifpa";

    [GeneratedRegex("""href="(?<url>[^"]*abis[^"]*\.xlsx)"[^>]*>(?<text>[^<]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex ListLink();

    public async Task<PositiveListFile?> FetchAsync(CancellationToken ct)
    {
        try
        {
            var page = await http.GetStringAsync(PageUrl, ct);
            var match = ListLink().Match(page);
            if (!match.Success)
            {
                log.LogWarning("No positive list link found on {Page}", PageUrl);
                return null;
            }
            var url = new Uri(new Uri(PageUrl), System.Net.WebUtility.HtmlDecode(match.Groups["url"].Value));
            var bytes = await http.GetByteArrayAsync(url, ct);
            return Parse(bytes, url.ToString());
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidDataException or System.Xml.XmlException or KeyNotFoundException)
        {
            log.LogWarning(e, "Could not fetch SKAT's positive list");
            return null;
        }
    }

    /// <summary>Reads each sheet named by a year; rows whose ISIN column holds a 12-character ISIN.</summary>
    public static PositiveListFile Parse(byte[] bytes, string source)
    {
        var years = new Dictionary<int, List<(string, string)>>();
        foreach (var (name, rows) in Xlsx.ReadSheets(bytes))
        {
            if (!int.TryParse(name.Trim(), out var year) || year < 2000 || year > 2100 || rows.Count == 0) continue;
            var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
            var isin = header.FindIndex(h => h.StartsWith("isin"));
            var shareClass = header.FindIndex(h => h.StartsWith("navn andelsklasse"));
            var subFund = header.FindIndex(h => h.StartsWith("navn afdeling"));
            if (isin < 0) continue;

            string Cell(List<string> row, int i) => i >= 0 && i < row.Count && row[i].Trim() != "[tom]" ? row[i].Trim() : "";
            var list = new List<(string, string)>();
            foreach (var row in rows.Skip(1))
            {
                var code = Cell(row, isin).ToUpperInvariant();
                if (!IsIsin(code)) continue;
                var title = Cell(row, shareClass) is { Length: > 0 } c ? c : Cell(row, subFund);
                list.Add((code, title.Length > 300 ? title[..300] : title));
            }
            years[year] = list.DistinctBy(x => x.Item1).ToList();
        }
        return new PositiveListFile(source, years);
    }

    private static bool IsIsin(string s) =>
        s.Length == 12 && char.IsAsciiLetterUpper(s[0]) && char.IsAsciiLetterUpper(s[1]) && s.All(char.IsAsciiLetterOrDigit);
}

/// <summary>Keeps the stored positive list fresh: fetched when the tax page is opened and the copy is a week old.</summary>
public sealed class PositiveListService(FireCalcDbContext db, IPositiveListSource source, PositiveListState state, ILogger<PositiveListService> log)
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);

    public async Task<PositiveListImport?> RefreshAsync(CancellationToken ct)
    {
        await state.Lock.WaitAsync(ct);
        try
        {
            var latest = await db.PositiveListImports.AsNoTracking().OrderByDescending(i => i.FetchedAt).FirstOrDefaultAsync(ct);
            var now = DateTimeOffset.UtcNow;
            if (latest is not null && now - latest.FetchedAt < MaxAge) return latest;
            if (state.FailedAt is { } failed && now - failed < RetryAfterFailure) return latest;

            var file = await source.FetchAsync(ct);
            if (file is null || file.Years.Count == 0)
            {
                state.FailedAt = now;
                return latest;
            }

            // Only the years the tax page can show are kept.
            var kept = file.Years.Where(y => y.Key >= TaxRules.FirstYear).ToDictionary();
            var import = new PositiveListImport { FetchedAt = now, Source = file.Source, Entries = kept.Sum(y => y.Value.Count) };
            // Neon's retrying strategy needs the whole replace to run as one retriable unit.
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var years = kept.Keys.ToList();
                await db.PositiveListEntries.Where(e => years.Contains(e.Year)).ExecuteDeleteAsync(ct);
                db.PositiveListEntries.AddRange(kept.SelectMany(y =>
                    y.Value.Select(e => new PositiveListEntry { Year = y.Key, Isin = e.Isin, Name = e.Name })));
                db.PositiveListImports.Add(new PositiveListImport { FetchedAt = import.FetchedAt, Source = import.Source, Entries = import.Entries });
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            });
            db.ChangeTracker.Clear();
            state.FailedAt = null;
            log.LogInformation("Stored SKAT's positive list from {Source}: {Count} rows", file.Source, import.Entries);
            return import;
        }
        finally
        {
            state.Lock.Release();
        }
    }

    /// <summary>
    /// The ISINs on the list for a year. Before SKAT publishes a year's list, the latest earlier year stands in;
    /// <c>ListYear</c> says which year was used.
    /// </summary>
    public async Task<(int? ListYear, HashSet<string> Isins)> ForYearAsync(int year, IEnumerable<string> isins, CancellationToken ct)
    {
        var listYear = await db.PositiveListEntries.Where(e => e.Year <= year).Select(e => (int?)e.Year).MaxAsync(ct);
        if (listYear is null) return (null, []);
        var wanted = isins.Distinct().ToList();
        var found = await db.PositiveListEntries.Where(e => e.Year == listYear && wanted.Contains(e.Isin)).Select(e => e.Isin).ToListAsync(ct);
        return (listYear, found.ToHashSet());
    }
}

public sealed class PositiveListState
{
    public SemaphoreSlim Lock { get; } = new(1, 1);
    public DateTimeOffset? FailedAt { get; set; }
}
