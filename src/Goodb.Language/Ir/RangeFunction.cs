namespace Goodb.SourceGeneration.Ir;

/// <summary>A function of PostgreSQL that makes a range of the start and the end of a period (108).</summary>
internal readonly record struct RangeFunction
{
    private RangeFunction(string name) => Name = name;

    public static RangeFunction OfInstants { get; } = new("tstzrange");

    public static RangeFunction OfWallClockTimes { get; } = new("tsrange");

    public static RangeFunction OfDays { get; } = new("daterange");

    public string Name { get; }
}
