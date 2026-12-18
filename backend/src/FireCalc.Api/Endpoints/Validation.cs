namespace FireCalc.Api.Endpoints;

/// <summary>Collects field errors and turns them into a 400 ValidationProblem.</summary>
internal sealed class Validation
{
    private readonly Dictionary<string, string[]> _errors = [];

    public Validation Check(bool ok, string field, string message)
    {
        if (!ok) _errors[field] = [.. _errors.GetValueOrDefault(field, []), message];
        return this;
    }

    public bool IsValid => _errors.Count == 0;

    public IResult Problem() => Results.ValidationProblem(_errors);

    /// <summary>
    /// The latest date a person can call today, wherever they are. The browser sends its own local date, which
    /// in Denmark is already tomorrow in UTC between midnight and 1 or 2 am, so "not in the future" has to allow
    /// the earliest time zone (UTC+14) rather than compare with today in UTC.
    /// </summary>
    public static DateOnly LatestToday => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(14));
}
