using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Views;

namespace Goodb.Migrations.Translation;

/// <summary>
/// What of the translation of migrations a kind of database decides: what it keeps of a table, when two things have one
/// name in it, and which changes take its tables from one state to the next. The rest of a translation is the same for
/// every database.
/// </summary>
internal interface IDatabaseTranslation
{
    /// <summary>The dialect of the <c>sql</c> blocks that run on it.</summary>
    SqlDialects Dialect { get; }

    /// <summary>Which database it is, as a function is given its name for it.</summary>
    DatabaseName Database { get; }

    /// <summary>The name of that dialect, as a file writes it.</summary>
    string DialectName { get; }

    /// <summary>What is said of a <c>sql</c> block, at a line of a file, that does not run on it.</summary>
    string SkippedNote(string where);

    /// <summary>Of the constraints that a table is declared with, those that the database has.</summary>
    IReadOnlyList<ConstraintDef> ConstraintsKept(PhysicalTable table);

    /// <summary>A constraint as the database is told it, with its name, its columns and what it says.</summary>
    string Written(TableRef table, ConstraintDef constraint);

    /// <summary>What the database is told of an index (063); null for one that has none of it.</summary>
    string? Written(TableRef table, IndexDef index);

    /// <summary>A column as the database is told it, with its name, its type and what it computes (116).</summary>
    string Written(ColumnDef column);

    /// <summary>
    /// The changes without what makes a column of the table, which the database has already (<c>adopt</c>, 116).
    /// </summary>
    IReadOnlyList<DatabaseChange> Having(
        ColumnDef column,
        TableRef table,
        IReadOnlyList<DatabaseChange> changes
    );

    /// <summary>The indexes of a table that such a database holds (063).</summary>
    IReadOnlyList<IndexDef> IndexesKept(PhysicalTable table);

    /// <summary>Whether the condition of an index may read a column, as such a database writes it.</summary>
    bool ConditionReads(IndexDef index, string column);

    /// <summary>Whether the condition of a <c>check</c> may read the column.</summary>
    bool ConditionReads(ConstraintDef constraint, string column);

    /// <summary>What the database is told of a policy (041); null for one that holds none.</summary>
    string? Written(PolicyDef policy);

    /// <summary>The setting of the database that holds a session value (041); null for one that has no settings.</summary>
    string? SettingOf(string name);

    /// <summary>
    /// Whether two things have one name in these tables, as the database names things: a state between statements that
    /// only make sense together.
    /// </summary>
    bool NamesClash(IReadOnlyList<PhysicalTable> tables);

    /// <summary>The whole name that the database has for a table or a view, by which two of them are told apart.</summary>
    string NameInDatabase(TableRef table);

    /// <summary>Follows the migrations of one replay, from a database that has nothing.</summary>
    IDatabaseEvolution Begin(NamingConvention convention);

    /// <summary>The statement that makes a view (099), by which two of them are told apart.</summary>
    string Written(ResolvedView view);

    /// <summary>The indexes that the database has of a view (099), which are none where it keeps no rows.</summary>
    IReadOnlyList<IndexDef> IndexesKept(ResolvedView view);

    /// <summary>Whether the view has to be dropped before such a change, and made again after it (099).</summary>
    bool StandsInTheWay(ResolvedView view, DatabaseChange change);
}

/// <summary>What a database has while the statements of one replay are taken to it, one after another.</summary>
internal interface IDatabaseEvolution
{
    /// <summary>The units of a whole migration, with what the database needs between their changes.</summary>
    IReadOnlyList<TranslatedUnit> Complete(IReadOnlyList<TranslatedUnit> units) => units;

    /// <summary>
    /// The changes of a unit that changes the model, which takes the tables from <paramref name="before"/> to
    /// <paramref name="after"/>.
    /// </summary>
    UnitChanges Change(
        ReplayUnit unit,
        IReadOnlyList<PhysicalTable> before,
        IReadOnlyList<PhysicalTable> after
    );

    /// <summary>The changes that a statement about an extension makes (043); none where the database has none.</summary>
    IReadOnlyList<DatabaseChange> Extend(
        ExtensionStatement statement,
        SchemaState before,
        IReadOnlyList<string> laterSchemas
    );

    /// <summary>
    /// What the database puts off and has to have before SQL of a person runs, and at the end of a migration.
    /// </summary>
    IReadOnlyList<DatabaseChange> PutOff(IReadOnlyList<PhysicalTable> tables);

    /// <summary>
    /// Takes it that the database has what these tables say, as after SQL that a person wrote for a <c>declare</c>.
    /// </summary>
    void TakeAsMade(ReplayUnit unit, IReadOnlyList<PhysicalTable> tables);

    /// <summary>
    /// Takes it that the database has that table as it is, which a statement says without making anything (049). What
    /// is put off of the other tables stays.
    /// </summary>
    /// <returns>What a person has to know that nothing makes: the policies it is said to have.</returns>
    IReadOnlyList<DatabaseChange> TakeAsStated(PhysicalTable table);

    /// <summary>
    /// Takes the table of that entity out of those of the project, without dropping it: it is of another one (049).
    /// </summary>
    void Forget(int entity);

    /// <summary>What the database needs before a view of that schema is made (099).</summary>
    IReadOnlyList<DatabaseChange> SchemaOf(TableRef view) => [];

    /// <summary>The change that runs a data statement of a migration over <paramref name="tables"/>.</summary>
    WriteRows WriteRows(
        SqlStatement statement,
        IReadOnlyList<SqlBind> binds,
        IReadOnlyList<PhysicalTable> tables
    ) => new(statement, binds);
}

/// <summary>The changes of one unit, in the order they run, or why there is no SQL for one of them.</summary>
internal sealed record UnitChanges(IReadOnlyList<DatabaseChange> Changes, string? Problem);
