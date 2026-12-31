using Goodb.Migrations.Changes;
using Goodb.Migrations.Files;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;
using DropView = Goodb.SourceGeneration.Parsing.Migrations.DropView;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The external entities (049) and views (099) that the migrations declare. It alone decides what a database is asked of
/// them, and when: right before the migration that declares one, where a pending migration before that has SQL that may
/// make it, and otherwise before anything runs.
/// </summary>
internal sealed class ExternalDeclarations
{
    private readonly IReadOnlyList<DeclaringFile> _files;
    private readonly NamingConvention _convention;

    private ExternalDeclarations(IReadOnlyList<DeclaringFile> files, NamingConvention convention)
    {
        _files = files;
        _convention = convention;
    }

    /// <summary>Those of migrations that are made by hand, which declare nothing.</summary>
    public static ExternalDeclarations None { get; } = new([], NamingConvention.SnakeCase);

    /// <summary>The same up to a migration, for who runs none after it.</summary>
    public ExternalDeclarations UpTo(PreparedMigration last) =>
        new([.. _files.Where(x => x.Migration.File.Number <= last.File.Number)], _convention);

    /// <param name="pending">
    /// The migrations that are about to run. What they make themselves, and declare external afterwards, is not asked for.
    /// </param>
    public ExternalQuestions Before(IReadOnlyList<PreparedMigration> pending)
    {
        var declared = _files.LastOrDefault(x => x.Steps.Count > 0) is { } last
            ? PhysicalLowering.ExternalTablesOf(last.Steps[^1].After, _convention)
            : [];

        if (declared.Count == 0)
        {
            return ExternalQuestions.None;
        }

        var names = pending.Select(x => x.File.Name).ToHashSet();
        var running = _files.Where(x => names.Contains(x.Migration.File.Name)).ToList();
        var steps = running.SelectMany(x => x.Steps).ToList();

        // The database does not have yet what these make of a table.
        var shaped = steps
            .SelectMany(x => PhysicalLowering.ShapedBetween(x.Before, x.After, _convention))
            .ToHashSet();

        var made = ViewsLeftBy(steps);

        var asked = declared
            .Where(x => !shaped.Contains(x.Id) && !made.Contains(x.Declared.Entity!))
            .ToList();

        var firstWithSql = running.FirstOrDefault(x => x.HasSqlOfAPerson)?.Migration.File.Number;

        return new ExternalQuestions(
            asked,
            [.. asked.Select(x => QuestionOf(x, names, firstWithSql))]
        );
    }

    private ExternalQuestion QuestionOf(
        PhysicalTable external,
        HashSet<MigrationName> pending,
        int? firstWithSql
    )
    {
        var place = PlaceOfDeclaration(external);
        var file = _files[place].Migration.File;
        var isPending = pending.Contains(file.Name);

        return new ExternalQuestion(
            NamedBefore(external, 0, pending),
            NamedBefore(external, place, pending),
            isPending ? file.Name : null,
            isPending && firstWithSql < file.Number
        );
    }

    // From the last file back to the first that leaves what is asked for as the last one does.
    private int PlaceOfDeclaration(PhysicalTable external)
    {
        for (var i = _files.Count - 1; i > 0; i--)
        {
            external = BeforeRenames(external, _files[i].Migration.SchemaRenames);

            if (_files[i].Steps.Count > 0 && !_files[i].HadBefore(external))
            {
                return i;
            }
        }

        return 0;
    }

    // The schema of a module goes with its module, and what is in it: before a pending file that renames it, the database
    // has the name of before.
    private PhysicalTable NamedBefore(
        PhysicalTable external,
        int place,
        HashSet<MigrationName> pending
    ) =>
        _files
            .Skip(place)
            .Where(x => pending.Contains(x.Migration.File.Name))
            .Reverse()
            .Aggregate(
                external,
                static (table, file) => BeforeRenames(table, file.Migration.SchemaRenames)
            );

    private static PhysicalTable BeforeRenames(
        PhysicalTable external,
        IReadOnlyList<RenameSchema> renames
    ) =>
        renames
            .Reverse()
            .Aggregate(
                external,
                static (table, rename) =>
                    table.Table.Schema == rename.To ? InSchema(table, rename.From) : table
            );

    private static PhysicalTable InSchema(PhysicalTable table, string schema) =>
        table with
        {
            Declared = table.Declared with { Table = table.Table with { Schema = schema } },
        };

    // The views that these steps make, under the names that they have after them: one that is declared external
    // afterwards is not there before them. A view has no identity, so its name is followed.
    private static HashSet<string> ViewsLeftBy(IEnumerable<ReplayStep> steps)
    {
        var made = new HashSet<string>();

        foreach (var step in steps)
        {
            switch (step.Statement)
            {
                case RenameModule rename:
                    made =
                    [
                        .. made.Select(x =>
                            x.StartsWith($"{rename.From.Name}.", StringComparison.Ordinal)
                                ? rename.To.Name + x[rename.From.Name.Length..]
                                : x
                        ),
                    ];

                    break;
                case DeclareView { IsNew: true } view:
                    made.Add($"{view.View.Module}.{view.View.Name}");
                    break;
                case DropView drop:
                    made.Remove($"{drop.View.Module}.{drop.View.Name}");
                    break;
            }
        }

        return made;
    }

    /// <param name="directory">The files, in their order.</param>
    /// <param name="migrations">The same files, prepared for the database.</param>
    public static ExternalDeclarations Of(
        ReadableDirectory directory,
        IReadOnlyList<PreparedMigration> migrations
    )
    {
        var steps = directory.Replayed.Steps.ToLookup<ReplayStep, MigrationFile>(
            x => x.File,
            ReferenceEqualityComparer.Instance
        );

        return new ExternalDeclarations(
            [
                .. directory.Files.Zip(
                    migrations,
                    (file, migration) =>
                        new DeclaringFile(migration, [.. steps[file.File]], directory.Convention)
                ),
            ],
            directory.Convention
        );
    }

    // A migration with the steps of its replay.
    private sealed class DeclaringFile
    {
        private readonly Lazy<IReadOnlyDictionary<int, PhysicalTable>> _externalBefore;

        public DeclaringFile(
            PreparedMigration migration,
            IReadOnlyList<ReplayStep> steps,
            NamingConvention convention
        )
        {
            Migration = migration;
            Steps = steps;

            _externalBefore = new Lazy<IReadOnlyDictionary<int, PhysicalTable>>(() =>
                PhysicalLowering
                    .ExternalTablesOf(steps[0].Before, convention)
                    .ToDictionary(x => x.Id)
            );
        }

        public PreparedMigration Migration { get; }

        public IReadOnlyList<ReplayStep> Steps { get; }

        // It may make anything; nothing else makes what is external.
        public bool HasSqlOfAPerson => Migration.Statements.Any(x => x.IsAsWritten);

        /// <summary>Whether a database would have been asked the same of it before this file.</summary>
        public bool HadBefore(PhysicalTable external) =>
            _externalBefore.Value.TryGetValue(external.Id, out var had)
            && had.Table == external.Table
            && had.External!.IsView == external.External!.IsView
            && AskedOf(had).SequenceEqual(AskedOf(external));

        // Whether a member may be missing, and its name, are not looked for.
        private static IEnumerable<(
            string Name,
            GoodbType Type,
            DatabaseColumnType? ColumnType,
            bool IsFilled
        )> AskedOf(PhysicalTable table) =>
            table
                .Columns.Select(x => x.Definition)
                .Select(x => (x.Name, x.DslType, x.ColumnType, x.IsGenerated || x.HasDefault));
    }
}
