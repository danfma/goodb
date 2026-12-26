using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>A column as it was and as it is to be.</summary>
internal sealed record ColumnPair(PhysicalColumn Before, PhysicalColumn After);

/// <summary>The columns of one table, paired by the members that they are.</summary>
internal sealed class ColumnComparison
{
    private const string Aside = "goodb_aside_";

    private readonly PhysicalTable _before;
    private readonly PhysicalTable _after;
    private readonly MemberOrigins _origins;
    private readonly List<ColumnPair> _pairs = [];

    public ColumnComparison(PhysicalTable before, PhysicalTable after, MemberOrigins origins)
    {
        _before = before;
        _after = after;
        _origins = origins;

        foreach (var column in after.Columns)
        {
            if (
                origins.Before(new(after.Id, column.Member)) is { } was
                && Counterpart(was, column) is { } old
            )
            {
                _pairs.Add(new ColumnPair(old, column));
            }
        }
    }

    public IReadOnlyList<ColumnPair> Pairs => _pairs;

    // The column of the member that held the same part of the key. A part is the members it is read through, under the
    // names they had then; without them, as for a kept column, it is the column of the same name.
    private PhysicalColumn? Counterpart(string member, PhysicalColumn column)
    {
        var columns = _before.Columns.Where(x => x.Member == member).ToList();

        if (column.Part.Length == 0)
        {
            return columns.FirstOrDefault(x => x.Part.Length == 0);
        }

        if (column.Path.Count == 0 || columns.Any(x => x.Path.Count == 0))
        {
            return columns.FirstOrDefault(x => x.Definition.Name == column.Definition.Name);
        }

        var path = column.Path.Select(x => (x.Entity, Member: _origins.Before(x))).ToList();

        return columns.FirstOrDefault(x =>
            x.Path.Select(y => (y.Entity, Member: (string?)y.Member)).SequenceEqual(path)
        );
    }

    // A member that stays and is held by other columns than it was: nothing says what the new ones hold.
    private string? RearrangedMember()
    {
        foreach (var member in _after.Columns.GroupBy(x => x.Member))
        {
            if (_origins.Before(new(_after.Id, member.Key)) is not { } was)
            {
                continue;
            }

            var held = _before.Columns.Count(x => x.Member == was);
            var paired = _pairs.Count(x => x.After.Member == member.Key);

            if (
                held > 0
                && (held > 1 || member.Count() > 1)
                && (paired < held || paired < member.Count())
            )
            {
                return $"'{member.Key}' is held by other columns than it was; write it with 'declare'";
            }
        }

        return null;
    }

    /// <summary>The new name of each column of the table as it was; one that goes has a name that no column has.</summary>
    public IReadOnlyDictionary<string, string> Renames =>
        _before.Columns.ToDictionary(
            x => x.Definition.Name,
            x =>
                _pairs.FirstOrDefault(y => y.Before == x)?.After.Definition.Name
                ?? "\u0001" + x.Definition.Name
        );

    /// <summary>Whether the type of the column of that member of the table as it is to be changes.</summary>
    public bool Retypes(string member) => _pairs.Any(x => x.After.Member == member && IsRetyped(x));

    /// <summary>The name of each column whose type changes, as it is to be.</summary>
    public IEnumerable<string> Retyped =>
        _pairs.Where(IsRetyped).Select(x => x.After.Definition.Name);

    /// <summary>Writes the changes of the columns, or says which of them has no SQL.</summary>
    public string? Write(OrderedChanges changes)
    {
        var table = _after.Table;

        if (RearrangedMember() is { } rearranged)
        {
            return rearranged;
        }

        foreach (var column in _before.Columns.Where(x => _pairs.All(y => y.Before != x)))
        {
            changes.Add(
                ChangePhase.DroppedColumns,
                new DropColumn(_before.Table, column.Definition.Name)
            );
        }

        Rename(changes);

        foreach (var pair in _pairs)
        {
            if (Alter(pair, changes) is { } problem)
            {
                return problem;
            }
        }

        foreach (var column in _after.Columns.Where(x => _pairs.All(y => y.After != x)))
        {
            if (column.Definition.PrimaryKey || column.Definition.IsGenerated)
            {
                return $"'{column.Member}' is a key or is numbered by the database; write it with 'declare'";
            }

            var fill = _origins.Fill(new(_after.Id, column.Member), column.Definition.DslType.Name);

            changes.Add(ChangePhase.AddedColumns, new AddColumn(table, column.Definition, fill));
        }

        return null;
    }

    // Names that are exchanged, or passed on, go through one aside.
    private void Rename(OrderedChanges changes)
    {
        var renamed = _pairs
            .Where(x => x.Before.Definition.Name != x.After.Definition.Name)
            .Select(x => (From: x.Before.Definition.Name, To: x.After.Definition.Name))
            .ToList();

        var isInTheWay = renamed.Any(x => renamed.Any(y => y.From == x.To));

        if (isInTheWay)
        {
            foreach (var (from, i) in renamed.Select((x, i) => (x.From, i)))
            {
                changes.Add(
                    ChangePhase.RenamedColumns,
                    new RenameColumn(_after.Table, from, Aside + i)
                );
            }
        }

        foreach (var (rename, i) in renamed.Select((x, i) => (x, i)))
        {
            changes.Add(
                ChangePhase.RenamedColumns,
                new RenameColumn(_after.Table, isInTheWay ? Aside + i : rename.From, rename.To)
            );
        }
    }

    private string? Alter(ColumnPair pair, OrderedChanges changes)
    {
        var (before, after) = (pair.Before.Definition, pair.After.Definition);
        var table = _after.Table;
        var name = after.Name;

        if (before.IsGenerated != after.IsGenerated)
        {
            return $"'{pair.After.Member}' gains or loses '@generated'; write it with 'declare'";
        }

        if (IsRetyped(pair))
        {
            if (!TypeWidening.Allows(before.DslType.Name, after.DslType.Name))
            {
                return $"'{pair.After.Member}' does not widen from {before.DslType.Name} to "
                    + $"{after.DslType.Name}; write it with 'declare'";
            }

            changes.Add(
                ChangePhase.AlteredColumns,
                new ChangeColumnType(table, name, before.DslType, after.DslType)
            );
        }

        // A default is set again under a new type, so that it is written as one that the column was created with.
        var was = IsRetyped(pair) && after.Default is not null ? null : before.Default;

        if (was != after.Default)
        {
            changes.Add(
                ChangePhase.AlteredColumns,
                new ChangeColumnDefault(
                    table,
                    name,
                    ColumnLiteral.OrNone(was),
                    ColumnLiteral.OrNone(after.Default)
                )
            );
        }

        DefaultOfSession(pair, changes);
        Require(pair, changes);

        return null;
    }

    // It is set again under a new type, and dropped only where no literal takes its place.
    private void DefaultOfSession(ColumnPair pair, OrderedChanges changes)
    {
        var (before, after) = (pair.Before.Definition, pair.After.Definition);

        var isSet =
            after.SessionDefault is not null
            && (before.SessionDefault != after.SessionDefault || IsRetyped(pair));

        var isDropped =
            before.SessionDefault is not null
            && after.SessionDefault is null
            && after.Default is null;

        if (isSet || isDropped)
        {
            changes.Add(
                ChangePhase.AlteredColumns,
                new ChangeSessionDefault(_after.Table, after.Name, after.SessionDefault)
            );
        }
    }

    private void Require(ColumnPair pair, OrderedChanges changes)
    {
        var (before, after) = (pair.Before.Definition, pair.After.Definition);
        var table = _after.Table;
        var fill = _origins.Fill(new(_after.Id, pair.After.Member), after.DslType.Name);

        // A column of the key is required whatever its declaration says.
        var wasRequired = before.NotNull || before.PrimaryKey;
        var isRequired = after.NotNull || after.PrimaryKey;

        if (wasRequired && !isRequired)
        {
            changes.Add(ChangePhase.AlteredColumns, new MakeColumnOptional(table, after.Name));
        }

        if (!wasRequired && isRequired)
        {
            changes.Add(ChangePhase.FilledColumns, new RequireColumn(table, after.Name, fill));
        }
        else if (!wasRequired && fill is { } value)
        {
            changes.Add(ChangePhase.FilledColumns, new FillColumn(table, after.Name, value));
        }
    }

    private static bool IsRetyped(ColumnPair pair) =>
        pair.Before.Definition.DslType != pair.After.Definition.DslType;
}
