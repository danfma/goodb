using System.Collections.Generic;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What a reserved name is the name of, within its table: two of one name that cover the same are one thing. No two
/// kinds are written alike, whatever the columns are called.
/// </summary>
internal readonly record struct NameCoverage
{
    private NameCoverage(string written) => Written = written;

    private string Written { get; }

    public static NameCoverage Table { get; } = new("table");

    public static NameCoverage Key { get; } = new("key");

    public static NameCoverage UniqueOver(IEnumerable<string> columns) =>
        new("unique " + string.Join(",", columns));

    /// <summary>A constraint that is one with no other, told by its place among those of its entity.</summary>
    public static NameCoverage ItsOwn(int position) => new("own " + position);

    public override string ToString() => Written;
}
