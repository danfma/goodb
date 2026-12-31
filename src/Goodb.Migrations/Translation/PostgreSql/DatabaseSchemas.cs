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

    // Where an extension may be beside the schema it is declared in: those that a later migration moves it to.
    private readonly Dictionary<string, IReadOnlyList<string>> _laterSchemas = [];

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

    /// <summary>
    /// Takes what the change of an extension does to schemas. It creates that of the extension, but for an extension that
    /// it finds where a later migration takes it. Then each of them may be there or not: who needs one still asks for
    /// it, and no other schema takes its name.
    /// </summary>
    public void Follow(ExtensionChange change)
    {
        if (change is RemoveExtension)
        {
            _laterSchemas.Remove(change.Name);
        }
        else if (change.LaterSchemas.Count == 0)
        {
            _laterSchemas.Remove(change.Name);
            _made.Add(change.Schema);
        }
        else
        {
            _laterSchemas[change.Name] = change.LaterSchemas;
            _uncertain.UnionWith([change.Schema, .. change.LaterSchemas]);
        }
    }

    /// <summary>
    /// Takes it that the schemas of the state are there, as after SQL that a person wrote. Where an extension is remains
    /// as uncertain as it was: that SQL does not say.
    /// </summary>
    public void Take(SchemaState state, IEnumerable<PhysicalTable> tables)
    {
        _made.UnionWith(tables.Select(x => x.Table.Schema!));
        _made.UnionWith(ModulesOf(state).Select(x => x.Schema));
        _made.UnionWith(state.Extensions.Select(x => x.Schema).Except(_uncertain));
    }

    /// <summary>Takes it that the database has the schema of the table.</summary>
    public void Take(PhysicalTable table) => _made.Add(table.Table.Schema!);

    /// <summary>Writes the creation of the schema, when it is not there.</summary>
    public void Ensure(string schema, OrderedChanges changes)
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
            || MayHoldAnExtension(unit.Before, from);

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
            || MayHoldAnExtension(unit.After, schema);

        if (!isUsed && _made.Remove(schema))
        {
            changes.Add(ChangePhase.DroppedSchemas, new DropSchema(schema));
        }
    }

    private bool MayHoldAnExtension(SchemaState state, string schema) =>
        state.Extensions.Any(x => x.Schema == schema)
        || _laterSchemas.Values.Any(x => x.Contains(schema));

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
