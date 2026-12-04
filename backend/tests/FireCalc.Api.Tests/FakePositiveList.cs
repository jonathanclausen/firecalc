using FireCalc.Api.Tax;

namespace FireCalc.Api.Tests;

public sealed class FakePositiveList : IPositiveListSource
{
    public Dictionary<int, List<(string Isin, string Name)>> Years { get; } = [];
    public int Requests { get; private set; }

    public Task<PositiveListFile?> FetchAsync(CancellationToken ct)
    {
        Requests++;
        return Task.FromResult<PositiveListFile?>(Years.Count == 0 ? null : new PositiveListFile("test", Years));
    }
}
