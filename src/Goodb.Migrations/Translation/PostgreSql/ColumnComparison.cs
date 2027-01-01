using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <summary>The columns of one table, paired by the members that they are.</summary>
internal sealed class ColumnComparison
{
    private const string Aside = "goodb_aside_";

    private readonly PhysicalTable _before;
    private readonly PhysicalTable _after;
    private readonly MemberOrigins _origins;
    private readonly IReadOnlyList<ColumnPair> _pairs;

    public ColumnComparison(PhysicalTable before, PhysicalTable after, MemberOrigins origins)
    {
        _before = before;
        _after = after;
        _origins = origins;
        _pairs = ColumnPair.Of(before, after, origins);
    }

    public IReadOnlyList<ColumnPair> Pairs => _pairs;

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

    /// <summary>
    /// The name, as it was, of each column whose type PostgreSQL changes, which it refuses under a policy that reads it.
    /// </summary>
    public IEnumerable<string> RetypedInDatabase =>
        _pairs
            .Where(x =>
                PostgreSqlRenderer.Instance.ColumnTypeName(x.Before.Definition)
                != PostgreSqlRenderer.Instance.ColumnTypeName(x.After.Definition)
            )
            .Select(x => x.Before.Definition.Name);

    /// <summary>Writes the changes of the columns, or says which of them has no SQL.</summary>
    public string? Write(OrderedChanges changes)
    {
        var table = _after.Table;

        if (UnwritableChange.OfTheMembers(_before, _after, _pairs, _origins) is { } rearranged)
        {
            return rearranged;
        }

        // One that the database computes goes before those that it reads (116), which PostgreSQL holds until then.
        var dropped = _before
            .Columns.Where(x => _pairs.All(y => y.Before != x))
            .OrderBy(x => x.Definition.Kept is null);

        foreach (var column in dropped)
        {
            changes.Add(
                ChangePhase.DroppedColumns,
                new DropColumn(_before.Table, column.Definition.Name)
                {
                    IsComputed = column.Definition.Kept is not null,
                }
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
            if (UnwritableChange.OfANewColumn(column) is { } problem)
            {
                return problem;
            }

            var fill = FillOf(column.Member, column.Definition);

            // What it is computed from is there, and has its values, once the others are filled.
            var phase = column.Definition.Kept is null
                ? ChangePhase.AddedColumns
                : ChangePhase.AddedComputedColumns;

            changes.Add(phase, new AddColumn(table, column.Definition, fill));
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

        if (UnwritableChange.OfAColumn(pair) is { } problem)
        {
            return problem;
        }

        if (IsRetyped(pair))
        {
            changes.Add(ChangePhase.AlteredColumns, new ChangeColumnType(table, before, after));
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
                    ColumnLiteral.OrNone(DefaultOf(after))
                )
            );
        }

        StandingDefault(pair, changes);
        Require(pair, changes);

        return null;
    }

    // A default of the session or of a function is set again under a new type, and dropped only where no literal takes
    // its place. The two are compared as PostgreSQL is told them, which says nothing of where they were declared.
    private void StandingDefault(ColumnPair pair, OrderedChanges changes)
    {
        var (before, after) = (pair.Before.Definition, pair.After.Definition);
        var (was, isNow) = (ExpressionDefaultOf(before), ExpressionDefaultOf(after));

        var isSet = isNow is not null && (was != isNow || IsRetyped(pair));
        var isDropped = was is not null && isNow is null && after.Default is null;

        if (isSet || isDropped)
        {
            changes.Add(ChangePhase.AlteredColumns, new ChangeStandingDefault(_after.Table, after));
        }
    }

    private void Require(ColumnPair pair, OrderedChanges changes)
    {
        var (before, after) = (pair.Before.Definition, pair.After.Definition);
        var table = _after.Table;
        var fill = FillOf(pair.After.Member, after);

        // A column of the key is required whatever its declaration says.
        var wasRequired = before.NotNull || before.PrimaryKey;
        var isRequired = after.NotNull || after.PrimaryKey;

        if (wasRequired && !isRequired)
        {
            changes.Add(ChangePhase.AlteredColumns, new MakeColumnOptional(table, after.Name));
        }

        var isForced =
            _before.Declared.Policies.Any(x => x.IsForced)
            && _after.Declared.Policies.Any(x => x.IsForced);

        if (!wasRequired && isRequired)
        {
            changes.Add(
                ChangePhase.FilledColumns,
                new RequireColumn(table, after.Name, fill) { IsForced = isForced }
            );
        }
        else if (!wasRequired && fill is { } value)
        {
            changes.Add(
                ChangePhase.FilledColumns,
                new FillColumn(table, after.Name, value) { IsForced = isForced }
            );
        }
    }

    private ColumnLiteral? FillOf(string member, ColumnDef column) =>
        _origins.Fill(new(_after.Id, member), column.DslType.Name) is { } fill
            ? ColumnLiteral.From(
                PostgreSqlColumnCasts.LiteralFor(column.ColumnType, column.DslType, fill)
            )
            : null;

    // A default as the column holds it, which for a 'Uuid' in a text is in lower case.
    private static string? DefaultOf(ColumnDef column) =>
        column.Default is { } value
            ? PostgreSqlColumnCasts.LiteralFor(column.ColumnType, column.DslType, value)
            : null;

    // The default that is no literal, or null.
    private static string? ExpressionDefaultOf(ColumnDef column) =>
        column.SessionDefault is not null || column.CallDefault is not null
            ? PostgreSqlRenderer.Instance.ColumnDefaultOf(column)
            : null;

    private static bool IsRetyped(ColumnPair pair) =>
        pair.Before.Definition.DslType != pair.After.Definition.DslType
        || pair.Before.Definition.ColumnType != pair.After.Definition.ColumnType;
}
