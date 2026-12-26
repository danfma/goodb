using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <summary>The database schemas that the migrations have made so far.</summary>
internal sealed class DatabaseSchemas(NamingConvention convention)
{
    // Every database has 'public'.
    private const string Always = "public";

    private readonly HashSet<string> _made = [Always];

    // Those that are there or not, which only the database knows.
    private readonly HashSet<string> _uncertain = [];

    /// <summary>
    /// Writes what the statements on modules ask for, and gives the tables as they are before the rest of the unit: a
    /// renamed schema takes its tables with it.
    /// </summary>
    public IReadOnlyList<PhysicalTable> Follow(
        ReplayUnit unit,
        IReadOnlyList<PhysicalTable> before,
        IReadOnlyList<PhysicalTable> after,
        OrderedChanges changes
    )
    {
        var tables = before;

        foreach (var statement in unit.Steps.Select(x => x.Statement).Distinct())
        {
            switch (statement)
            {
                case CreateModule create:
                    Ensure(SchemaOf(unit.After, create.Module.Name), changes);
                    break;
                case RenameModule rename:
                    tables = Rename(unit, rename, tables, changes);
                    break;
                case DropDeclaration { Kind: DeclarationKind.Module } drop:
                    Drop(unit, drop.Name.Name, after, changes);
                    break;
            }
        }

        return tables;
    }

    /// <summary>Writes the creation of each schema that a new or moved table needs.</summary>
    public void Ensure(IEnumerable<PhysicalTable> tables, OrderedChanges changes)
    {
        foreach (var table in tables)
        {
            Ensure(table.Table.Schema!, changes);
        }
    }

    /// <summary>Takes it that the schema is there, as one that another statement creates.</summary>
    public void TakeAsMade(string schema) => _made.Add(schema);

    /// <summary>
    /// Takes it that the schema may be there: who needs it still asks for it, and no other schema takes its name.
    /// </summary>
    public void TakeAsUncertain(string schema) => _uncertain.Add(schema);

    /// <summary>Takes it that these schemas are there, as after SQL that a person wrote.</summary>
    public void Take(SchemaState state, IEnumerable<PhysicalTable> tables)
    {
        _made.UnionWith(tables.Select(x => x.Table.Schema!));
        _made.UnionWith(ModulesOf(state).Select(x => x.Schema));
        _made.UnionWith(state.Extensions.Select(x => x.Schema));
    }

    private void Ensure(string schema, OrderedChanges changes)
    {
        if (_made.Add(schema))
        {
            changes.Add(ChangePhase.NewSchemas, new CreateSchema(schema));
        }
    }

    // ALTER SCHEMA only when nothing else is in it; otherwise the tables move one by one.
    private IReadOnlyList<PhysicalTable> Rename(
        ReplayUnit unit,
        RenameModule rename,
        IReadOnlyList<PhysicalTable> before,
        OrderedChanges changes
    )
    {
        var from = SchemaOf(unit.Before, rename.From.Name);
        var to = SchemaOf(unit.After, rename.To.Name);

        var isShared =
            ModulesOf(unit.Before).Any(x => x.Name != rename.From.Name && x.Schema == from)
            || before.Any(x => x.Table.Schema == from && x.Module != rename.From.Name)
            || unit.Before.Extensions.Any(x => x.Schema == from);

        var isFree = !_made.Contains(to) && !_uncertain.Contains(to);

        if (from == to || from == Always || isShared || !isFree || !_made.Contains(from))
        {
            return before;
        }

        changes.Add(ChangePhase.RenamedSchemas, new RenameSchema(from, to));
        _made.Remove(from);
        _made.Add(to);

        return
        [
            .. before.Select(x =>
                x.Table.Schema == from
                    ? x with
                    {
                        Declared = x.Declared with { Table = x.Table with { Schema = to } },
                    }
                    : x
            ),
        ];
    }

    private void Drop(
        ReplayUnit unit,
        string module,
        IReadOnlyList<PhysicalTable> after,
        OrderedChanges changes
    )
    {
        var schema = SchemaOf(unit.Before, module);

        var isUsed =
            schema == Always
            || after.Any(x => x.Table.Schema == schema)
            || ModulesOf(unit.After).Any(x => x.Schema == schema)
            || unit.After.Extensions.Any(x => x.Schema == schema);

        if (!isUsed && _made.Remove(schema))
        {
            changes.Add(ChangePhase.DroppedSchemas, new DropSchema(schema));
        }
    }

    private string SchemaOf(SchemaState state, string module) =>
        ModulesOf(state).First(x => x.Name == module).Schema;

    // Every module, kept or live, with its database schema.
    private IEnumerable<(string Name, string Schema)> ModulesOf(SchemaState state) =>
        state
            .Modules.Select(x => (x.ModuleName, EntityTables.SchemaOf(x, convention)))
            .Concat(
                state.KeptModules.Select(x =>
                    (x.Name, EntityTables.SchemaOf(x.Name, x.Schema, convention))
                )
            );
}
