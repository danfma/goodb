using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using AddPolicy = Goodb.Migrations.Changes.AddPolicy;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <inheritdoc cref="IDatabaseEvolution"/>
/// <remarks>
/// PostgreSQL alters what is there. A table is created without its foreign keys, which are added once every table they
/// refer to exists (031, "Order").
/// </remarks>
internal sealed class PostgreSqlEvolution(NamingConvention convention) : IDatabaseEvolution
{
    private readonly DatabaseSchemas _schemas = new(convention);
    private readonly ForeignKeysInDatabase _foreignKeys = new();

    public IReadOnlyList<TranslatedUnit> Complete(IReadOnlyList<TranslatedUnit> units) =>
        ForeignKeyCheckSwitches.Between(units);

    public UnitChanges Change(
        ReplayUnit unit,
        IReadOnlyList<PhysicalTable> before,
        IReadOnlyList<PhysicalTable> after
    )
    {
        var changes = new OrderedChanges();
        var kept = Kept(after);
        var was = _schemas.Follow(unit, Kept(before), kept, changes);
        var origins = MemberOrigins.Of(unit);

        // A renamed schema took its tables with it above, so only the tables as they came in say that one moved.
        var elsewhere = before
            .Where(x => after.Any(y => y.Id == x.Id && y.Table != x.Table))
            .Select(x => x.Id)
            .ToHashSet();

        var problem = TableComparison.Write(was, kept, origins, elsewhere, _foreignKeys, changes);
        var tables = was.ToDictionary(x => x.Id, x => x.Table);

        // A schema is asked for by a table that is new or that goes to it.
        _schemas.Ensure(
            kept.Where(x => !tables.TryGetValue(x.Id, out var table) || table != x.Table),
            changes
        );

        return new UnitChanges([.. changes.InOrder()], problem);
    }

    public IReadOnlyList<DatabaseChange> Extend(
        ExtensionStatement statement,
        SchemaState before,
        IReadOnlyList<string> laterSchemas
    )
    {
        var changes = ExtensionTranslation.Of(statement, before, laterSchemas);

        foreach (var change in changes.OfType<ExtensionChange>())
        {
            _schemas.Follow(change);
        }

        return changes;
    }

    public IReadOnlyList<DatabaseChange> PutOff(IReadOnlyList<PhysicalTable> tables) =>
        [.. _foreignKeys.Missing(tables)];

    public void TakeAsMade(ReplayUnit unit, IReadOnlyList<PhysicalTable> tables)
    {
        _schemas.Take(unit.After, tables);
        _foreignKeys.Take(tables, MemberOrigins.Of(unit));
    }

    public IReadOnlyList<DatabaseChange> TakeAsStated(PhysicalTable table)
    {
        _schemas.Take(table);
        _foreignKeys.Take(table);

        return
        [
            .. table.Declared.Policies.Select(x => new StatedPolicy(new AddPolicy(table.Table, x))),
        ];
    }

    public IReadOnlyList<DatabaseChange> SchemaOf(TableRef view)
    {
        var changes = new OrderedChanges();
        _schemas.Ensure(view.Schema!, changes);

        return [.. changes.InOrder()];
    }

    public void Forget(int entity) => _foreignKeys.Forget(entity);

    public WriteRows WriteRows(
        SqlStatement statement,
        IReadOnlyList<SqlBind> binds,
        IReadOnlyList<PhysicalTable> tables
    )
    {
        var forced = tables
            .Where(x => x.Declared.Policies.Any(p => p.IsForced))
            .Select(x => x.Table)
            .ToHashSet();

        if (forced.Count == 0)
        {
            return new WriteRows(statement, binds);
        }

        var touched = StatementTables
            .Of(statement)
            .Where(forced.Contains)
            .OrderBy(x => x.Schema, StringComparer.Ordinal)
            .ThenBy(x => x.Name, StringComparer.Ordinal)
            .ToList();

        return new WriteRows(statement, binds) { ForcedTables = touched };
    }

    // The tables with the constraints that PostgreSQL has of those they are declared with.
    private static IReadOnlyList<PhysicalTable> Kept(IReadOnlyList<PhysicalTable> tables) =>
        [
            .. tables.Select(x =>
                x with
                {
                    Constraints = PostgreSqlTranslation.Instance.ConstraintsKept(x),
                }
            ),
        ];
}
