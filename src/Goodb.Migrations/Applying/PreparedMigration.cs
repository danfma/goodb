using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing.Migrations;
using AddPolicy = Goodb.Migrations.Changes.AddPolicy;

namespace Goodb.Migrations.Applying;

/// <summary>A migration made into what runs: its identity and its statements for a database.</summary>
internal sealed class PreparedMigration
{
    private PreparedMigration(
        MigrationFileName file,
        MigrationHash hash,
        IReadOnlyList<ChangeSql> statements,
        bool runsInTransaction,
        IReadOnlyList<string> drops,
        IReadOnlyList<(string Schema, StatementSource Source)> schemas
    )
    {
        File = file;
        Hash = hash;
        Statements = statements;
        RunsInTransaction = runsInTransaction;
        Drops = drops;
        Schemas = schemas;
    }

    /// <summary>Why there is no SQL for it on this database (<c>ORM243</c>), or null.</summary>
    public MigrationRefusal? Unwritable { get; private init; }

    /// <summary>
    /// That a call in it has no name for this database (<c>ORM243</c>), for which no pending migration runs; or null.
    /// </summary>
    public MigrationRefusal? UnnamedCall { get; private init; }

    /// <summary>What is said when it runs: what of it does not run on this database.</summary>
    public IReadOnlyList<string> Notes { get; private init; } = [];

    /// <summary>
    /// The notes of its script, which looks at no database: <see cref="Notes"/>, and that the conditions of the adopted
    /// indexes and the adopted views are not compared, as <c>apply</c> compares them.
    /// </summary>
    public IReadOnlyList<string> ScriptNotes => [.. Notes, .. UncomparedNotes];

    private IReadOnlyList<string> UncomparedNotes { get; init; } = [];

    /// <summary>What it says of a table that is there, and makes nothing of (049).</summary>
    public IReadOnlyList<UnmadePolicy> Unmade { get; private init; } = [];

    /// <summary>The indexes that the database has to have before it runs (063), each with what says it.</summary>
    public IReadOnlyList<(StatedIndex Index, StatementSource Source)> Adopted
    {
        get;
        private init;
    } = [];

    /// <summary>The columns that the database has to compute before it runs (116), each with what says it.</summary>
    public IReadOnlyList<(StatedColumn Column, StatementSource Source)> AdoptedColumns
    {
        get;
        private init;
    } = [];

    /// <summary>The views that the database has to have before it runs (099), each with what says it.</summary>
    public IReadOnlyList<(StatedView View, StatementSource Source)> AdoptedViews
    {
        get;
        private init;
    } = [];

    public MigrationFileName File { get; }

    /// <summary>The hash of the file, which with the name is its identity.</summary>
    public MigrationHash Hash { get; }

    public IReadOnlyList<ChangeSql> Statements { get; }

    /// <summary>
    /// What is asked of a migration without a transaction before anything of it is done (099), as none of it can be taken back:
    /// the same as <see cref="LastQuestion"/>, of what is there then. Null when nothing is asked.
    /// </summary>
    public ChangeSql? FirstQuestion { get; private init; }

    /// <summary>
    /// What is asked of a migration without a transaction once its statements ran, and before it is recorded (099): it is
    /// none of them, and it changes nothing. Null when nothing is asked, or when <see cref="Statements"/> ends with it.
    /// </summary>
    public ChangeSql? LastQuestion { get; private init; }

    /// <summary>False for a migration that starts with <c>without transaction</c>.</summary>
    public bool RunsInTransaction { get; }

    /// <summary>
    /// Whether the migration holds a data statement, a column fill, or a <c>sql</c> block for this database (082).
    /// </summary>
    public bool TouchesRows { get; private init; }

    /// <summary>The schemas of the database that it gives another name, with all that is in them, in order.</summary>
    public IReadOnlyList<RenameSchema> SchemaRenames { get; private init; } = [];

    /// <summary>What it deletes, with its data.</summary>
    public IReadOnlyList<string> Drops { get; }

    /// <summary>
    /// The database schemas that its changes name, each with the statement that names it; none where there are none.
    /// </summary>
    public IReadOnlyList<(string Schema, StatementSource Source)> Schemas { get; }

    /// <summary>The SQL as the history keeps it.</summary>
    public string Sql => string.Join('\n', Statements.Select(x => x.Terminated));

    // The policies whose statements its script has, to run or in comments.
    private HashSet<(TableRef Table, string Name)> Policies { get; init; } = [];

    /// <summary>Whether its script has the statements of that policy, to run or in comments.</summary>
    public bool Gives(TableRef table, string policy) => Policies.Contains((table, policy));

    /// <param name="file">The name of the file.</param>
    /// <param name="hash">The hash of the file.</param>
    /// <param name="changes">Its changes, in order.</param>
    /// <param name="writer">What writes them for the database.</param>
    /// <param name="withoutTransaction">Whether it starts with <c>without transaction</c>.</param>
    /// <param name="unwritable">Why there is no SQL for it, or null.</param>
    /// <param name="notes">What is said when it runs.</param>
    /// <param name="unnamedCall">That a call in it has no name for this database, or null.</param>
    /// <param name="hasSchemas">
    /// False for a project of SQLite alone on SQLite, where a schema is a part of the name of a table (095).
    /// </param>
    /// <exception cref="ArgumentException">
    /// Without a transaction, a change that is not a <c>sql</c> block of one statement (<c>ORM247</c>).
    /// </exception>
    public static PreparedMigration From(
        MigrationFileName file,
        MigrationHash hash,
        IReadOnlyList<SourcedChange> changes,
        IChangeWriter writer,
        bool withoutTransaction = false,
        MigrationRefusal? unwritable = null,
        IReadOnlyList<string>? notes = null,
        MigrationRefusal? unnamedCall = null,
        bool hasSchemas = true
    )
    {
        // Asked apart: a file without a transaction holds statements of a person alone.
        var asked = withoutTransaction
            ? changes.Where(x => x.Change is RefuseRowSecurity).ToList()
            : [];

        changes = [.. changes.Where(x => !asked.Contains(x))];

        var isKeptWhole = changes.All(x => x.Change is RunSql sql && writer.IsOneStatement(sql));

        if (withoutTransaction && !isKeptWhole)
        {
            throw new ArgumentException(
                $"{file.Label} runs without a transaction: it takes 'sql' blocks of one statement only."
            );
        }

        var statements = writer.Write(changes);

        var touchesRows =
            statements.Any(x => x.IsAsWritten) || changes.Any(x => x.Change.TouchesRows);

        var adopted = changes
            .Where(x => x.Change is StatedIndex)
            .Select(x => (Index: (StatedIndex)x.Change, x.Source))
            .ToList();

        var adoptedColumns = changes
            .Where(x => x.Change is StatedColumn)
            .Select(x => (Column: (StatedColumn)x.Change, x.Source))
            .ToList();

        var adoptedViews = changes
            .Where(x => x.Change is StatedView)
            .Select(x => (View: (StatedView)x.Change, x.Source))
            .ToList();

        return new PreparedMigration(
            file,
            hash,
            statements,
            !withoutTransaction,
            [.. changes.Select(x => x.Change.Deletes).OfType<string>()],
            hasSchemas
                ? [.. changes.SelectMany(x => x.Change.Schemas.Select(y => (y, x.Source)))]
                : []
        )
        {
            FirstQuestion = writer
                .Write([.. asked.Select(x => At(RowSecurityAsked.BeforeItsStatements, x))])
                .SingleOrDefault(),
            LastQuestion = writer
                .Write([.. asked.Select(x => At(RowSecurityAsked.AfterItsStatements, x))])
                .SingleOrDefault(),
            Unwritable = unwritable,
            UnnamedCall = unnamedCall,
            TouchesRows = touchesRows,
            SchemaRenames = [.. changes.Select(x => x.Change).OfType<RenameSchema>()],
            Notes = [.. notes ?? [], .. OperatorClassNotesOf(adopted)],
            UncomparedNotes =
            [
                .. ColumnNotesOf(adoptedColumns),
                .. UncomparedNotesOf(adopted),
                .. ViewNotesOf(adoptedViews),
            ],
            Adopted = adopted,
            AdoptedColumns = adoptedColumns,
            AdoptedViews = adoptedViews,
            Unmade = [.. UnmadeOf(changes, writer)],
            Policies = changes
                .Select(x => PolicyOf(x.Change))
                .OfType<AddPolicy>()
                .Select(x => (x.Table, x.Policy.Name))
                .ToHashSet(),
        };
    }

    // It has SQL alone, which gives no view of the schema another name, so the same views are asked about at both ends.
    private static SourcedChange At(RowSecurityAsked moment, SourcedChange asked) =>
        asked with
        {
            Change = new RefuseRowSecurity(((RefuseRowSecurity)asked.Change).Views)
            {
                Asked = moment,
            },
        };

    // How a unique index tells two values apart is its operator classes too, so who adopts such an index is told.
    private static IEnumerable<string> OperatorClassNotesOf(
        IEnumerable<(StatedIndex Index, StatementSource Source)> adopted
    ) =>
        adopted
            .Where(x => x.Index.Index.IsUnique)
            .Select(x =>
                $"{x.Source}: the operator classes of the adopted unique index \"{x.Index.Index.Name}\" "
                + "are not compared with those of its columns, so it may take for one value what the column tells apart."
            );

    private static IEnumerable<string> UncomparedNotesOf(
        IEnumerable<(StatedIndex Index, StatementSource Source)> adopted
    ) =>
        adopted
            .Where(x => x.Index.Index is { Condition: not null, Period: null })
            .Select(x =>
                $"{x.Source}: the condition of the adopted index \"{x.Index.Index.Name}\" is not compared with that of "
                + "the database."
            )
            .Concat(
                adopted.Select(x =>
                    x.Index.Index.Period is null
                        ? $"{x.Source}: the calls and the collations in the key of the adopted index "
                            + $"\"{x.Index.Index.Name}\" are not compared with those of the database."
                        : $"{x.Source}: the adopted constraint \"{x.Index.Index.Name}\" is not compared with that of "
                            + "the database."
                )
            );

    private static IEnumerable<string> ColumnNotesOf(
        IEnumerable<(StatedColumn Column, StatementSource Source)> adopted
    ) =>
        adopted.Select(x =>
            $"{x.Source}: what the adopted column \"{x.Column.Column.Name}\" is computed from is not compared with that "
            + "of the database."
        );

    private static IEnumerable<string> ViewNotesOf(
        IEnumerable<(StatedView View, StatementSource Source)> adopted
    ) =>
        adopted.Select(x =>
            $"{x.Source}: the adopted view \"{x.View.View.Name.Name}\" is not compared with that of the database."
        );

    // What makes a policy, says one that is there already (049), or makes one that a table lacks.
    private static AddPolicy? PolicyOf(DatabaseChange change) =>
        change switch
        {
            AddPolicy x => x,
            StatedPolicy x => x.Policy,
            RestatePolicy x => x.Policy,
            _ => null,
        };

    private static IEnumerable<UnmadePolicy> UnmadeOf(
        IReadOnlyList<SourcedChange> changes,
        IChangeWriter writer
    )
    {
        for (var i = 0; i < changes.Count; i++)
        {
            if (changes[i].Change is StatedPolicy stated)
            {
                yield return new UnmadePolicy(
                    writer.Write([.. changes.Take(i)]).Count,
                    stated.Policy,
                    writer.Write([new SourcedChange(stated.Policy, changes[i].Source)])
                );
            }
        }
    }
}
