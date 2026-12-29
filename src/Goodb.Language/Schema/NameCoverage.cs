using System;
using System.Collections.Generic;
using System.Linq;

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

    public static NameCoverage UniqueOver(IEnumerable<string> columns)
    {
        var over = columns.ToList();

        return over.Count > 0
            ? new NameCoverage("unique " + string.Join(",", over))
            : throw new ArgumentException("A 'unique' is over a column at least.", nameof(columns));
    }

    /// <summary>A foreign key over these columns (076).</summary>
    public static NameCoverage ForeignKeyOver(IEnumerable<string> columns)
    {
        var over = columns.ToList();

        return over.Count > 0
            ? new NameCoverage("foreign key " + string.Join(",", over))
            : throw new ArgumentException(
                "A foreign key is over a column at least.",
                nameof(columns)
            );
    }

    /// <summary>An index, which is one with the one of its name alone.</summary>
    public static NameCoverage Index(string name) => new("index " + name);

    /// <summary>A constraint that is one with no other, told by its place among those of its entity.</summary>
    public static NameCoverage ItsOwn(int position) =>
        position > 0
            ? new NameCoverage("own " + position)
            : throw new ArgumentOutOfRangeException(nameof(position));

    public static implicit operator string(NameCoverage self) => self.Written;

    public override string ToString() => Written;
}
