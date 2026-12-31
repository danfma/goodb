using Goodb.Migrations.Changes;
using Goodb.Migrations.Files;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;
using DropView = Goodb.SourceGeneration.Parsing.Migrations.DropView;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The external entities (049) and views (099) that the migrations declare. It alone decides what a database is asked of
/// them, and when. Each declaration is asked for right before its migration, where a pending one before that has SQL that
/// may make it, and otherwise before anything runs. The last one is asked for whole, and of one that another follows what the
/// last would refuse too: what runs between the two is over that table, and the database may be past the first.
/// </summary>
internal sealed class ExternalDeclarations
{
    private readonly IReadOnlyList<DeclaringFile> _files;
    private readonly NamingConvention _convention;
    private readonly Func<TableRef, string> _nameInDatabase;

    private ExternalDeclarations(
        IReadOnlyList<DeclaringFile> files,
        NamingConvention convention,
        Func<TableRef, string> nameInDatabase
    )
    {
        _files = files;
        _convention = convention;
        _nameInDatabase = nameInDatabase;
    }

    /// <summary>Those of migrations that are made by hand, which declare nothing.</summary>
    public static ExternalDeclarations None { get; } =
        new([], NamingConvention.SnakeCase, x => x.Name);

    /// <param name="pending">
    /// The migrations that are about to run. What they make themselves, and declare external afterwards, is not asked for.
    /// </param>
    /// <param name="last">
    /// The last one that runs, when the directory has others after it: they run later, and what they declare is not asked
    /// for, though it tells what a database may be past. All of them when not given.
    /// </param>
    public ExternalQuestions Before(
        IReadOnlyList<PreparedMigration> pending,
        PreparedMigration? last = null
    )
    {
        var stop =
            _files.Count(x => x.Migration.File.Number <= (last?.File.Number ?? int.MaxValue)) - 1;

        var declared = StandingAt(stop);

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

        // By the names that they have where the run stops, which a later file may change.
        var made = ViewsLeftBy(steps);

        var madeHere = LeftBy(stop)
            .Where(x => made.Contains(x.Table.Declared.Entity!))
            .Select(x => x.Table.Id)
            .ToHashSet();

        var asked = declared
            .Where(x => !shaped.Contains(x.Table.Id) && !madeHere.Contains(x.Table.Id))
            .ToList();

        var run = new PendingRun(
            names,
            last?.File.Number ?? int.MaxValue,
            running.FirstOrDefault(x => x.HasSqlOfAPerson)?.Migration.File.Number
        );

        var questions = asked.Select(x => QuestionsOf(x, run)).ToList();

        return new ExternalQuestions(
            [.. asked.Select(x => AskedExternal.Whole(x.Table))],
            [.. questions.SelectMany(x => x.BeforeAll)],
            [.. questions.SelectMany(x => x.AtTheirFiles)]
        );
    }

    // What is external once every file ran, and what is so where the run stops though no later file declares it: one that a
    // later file adopts or forgets is left declared.
    private IReadOnlyList<StandingExternal> StandingAt(int stop)
    {
        var final = LeftBy(_files.Count - 1);
        var known = final.Select(x => x.Table.Id).ToHashSet();

        return [.. final, .. LeftBy(stop).Where(x => !known.Contains(x.Table.Id))];
    }

    private IEnumerable<StandingExternal> LeftBy(int place)
    {
        while (place >= 0 && _files[place].Steps.Count == 0)
        {
            place--;
        }

        return place < 0 ? [] : _files[place].External.Select(x => new StandingExternal(x, place));
    }

    private (
        IReadOnlyList<AskedExternal> BeforeAll,
        IReadOnlyList<ExternalQuestion> AtTheirFiles
    ) QuestionsOf(StandingExternal external, PendingRun run)
    {
        var id = external.Table.Id;
        var every = PlacesOf(external).ToList();
        var places = Standing(every, run);
        var notPutOff = places.Where(x => !run.PutsOff(FileAt(x))).ToList();

        // The last one is asked for whole, and the others would refuse nothing more.
        var asked = notPutOff.Contains(every[0]) ? [every[0]] : notPutOff;

        return (
            [.. asked.Select(x => AskedAt(0, x))],
            [
                .. places
                    .Where(x => run.Runs(FileAt(x)))
                    .Select(x => new ExternalQuestion(
                        FileAt(x).Name,
                        AskedAt(x, x),
                        run.PutsOff(FileAt(x))
                    )),
            ]
        );

        // The declaration of a place, asked for right before the file of another one runs.
        AskedExternal AskedAt(int moment, int place)
        {
            var table = NamedAt(moment, _files[place].After[id], place, run);

            if (place == every[0])
            {
                return AskedExternal.Whole(table);
            }

            var last = NamedAt(moment, external.Table, external.Place, run);

            return AskedExternal.HeldBy(
                table,
                last,
                isNamedAnew: _nameInDatabase(table.Table) != _nameInDatabase(last.Table)
            );
        }
    }

    // Where it is declared, the newest first: each file that leaves otherwise what a database is asked of it.
    private IEnumerable<int> PlacesOf(StandingExternal external) =>
        Enumerable
            .Range(0, external.Place + 1)
            .Reverse()
            .Where(x => _files[x].Declares(external.Table.Id, _nameInDatabase));

    // The newest that the database has already, and those that run after it.
    private List<int> Standing(IReadOnlyList<int> places, PendingRun run)
    {
        var known = places.Where(x => !run.IsAfter(FileAt(x))).ToList();
        var had = known.FindIndex(x => !run.Runs(FileAt(x)));

        return had < 0 ? known : known[..(had + 1)];
    }

    private MigrationFileName FileAt(int place) => _files[place].Migration.File;

    // The schema of a module goes with its module, and what is in it. So a table, as the file of a place leaves it, has at a
    // moment the name without the renames that did not run by then, and with those of later files that did.
    private PhysicalTable NamedAt(int moment, PhysicalTable table, int place, PendingRun run)
    {
        var before = Enumerable
            .Range(0, place + 1)
            .Where(x => !HasRun(x))
            .Reverse()
            .Aggregate(
                table,
                (named, x) => BeforeRenames(named, _files[x].Migration.SchemaRenames)
            );

        return Enumerable
            .Range(place + 1, _files.Count - place - 1)
            .Where(HasRun)
            .SelectMany(x => _files[x].Migration.SchemaRenames)
            .Aggregate(before, static (named, rename) => Renamed(named, rename.From, rename.To));

        bool HasRun(int file) =>
            !run.IsAfter(FileAt(file)) && (file < moment || !run.Runs(FileAt(file)));
    }

    private static PhysicalTable BeforeRenames(
        PhysicalTable external,
        IReadOnlyList<RenameSchema> renames
    ) =>
        renames
            .Reverse()
            .Aggregate(external, static (table, rename) => Renamed(table, rename.To, rename.From));

    private static PhysicalTable Renamed(PhysicalTable table, string from, string to) =>
        table.Table.Schema == from
            ? table with
            {
                Declared = table.Declared with { Table = table.Table with { Schema = to } },
            }
            : table;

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
    /// <param name="translation">What the database says of its tables.</param>
    public static ExternalDeclarations Of(
        ReadableDirectory directory,
        IReadOnlyList<PreparedMigration> migrations,
        IDatabaseTranslation translation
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
            directory.Convention,
            translation.NameInDatabase
        );
    }

    // What is external as the file of a place leaves it, which no later file declares anew.
    private readonly record struct StandingExternal(PhysicalTable Table, int Place);

    // What is about to run: these migrations, up to a number, the first with SQL of a person being that of another.
    private sealed record PendingRun(IReadOnlySet<MigrationName> Names, int Last, int? FirstWithSql)
    {
        public bool Runs(MigrationFileName file) => Names.Contains(file.Name);

        /// <summary>Whether the file runs once all of these did, at another time.</summary>
        public bool IsAfter(MigrationFileName file) => file.Number > Last;

        /// <summary>Whether what the file declares may be made by what runs before it.</summary>
        public bool PutsOff(MigrationFileName file) => Runs(file) && FirstWithSql < file.Number;
    }

    // A migration with the steps of its replay.
    private sealed class DeclaringFile
    {
        private readonly Lazy<IReadOnlyDictionary<int, PhysicalTable>> _before;
        private readonly Lazy<IReadOnlyDictionary<int, PhysicalTable>> _after;

        public DeclaringFile(
            PreparedMigration migration,
            IReadOnlyList<ReplayStep> steps,
            NamingConvention convention
        )
        {
            Migration = migration;
            Steps = steps;
            _before = ExternalIn(() => steps[0].Before, convention);
            _after = ExternalIn(() => steps[^1].After, convention);
        }

        public PreparedMigration Migration { get; }

        public IReadOnlyList<ReplayStep> Steps { get; }

        /// <summary>What is external once the file ran, in the order of the schema. The file has a step.</summary>
        public IEnumerable<PhysicalTable> External => After.Values;

        /// <summary>The same, by identity.</summary>
        public IReadOnlyDictionary<int, PhysicalTable> After => _after.Value;

        // It may make anything. An extension may too, and is not waited for.
        public bool HasSqlOfAPerson => Migration.Statements.Any(x => x.IsAsWritten);

        /// <summary>Whether a database is asked otherwise for it once this file ran.</summary>
        public bool Declares(int external, Func<TableRef, string> nameInDatabase) =>
            Steps.Count > 0
            && After.TryGetValue(external, out var table)
            && !(
                _before.Value.TryGetValue(external, out var had)
                && nameInDatabase(had.Table)
                    == nameInDatabase(BeforeRenames(table, Migration.SchemaRenames).Table)
                && AskedExternal.IsSame(had, table)
            );

        private static Lazy<IReadOnlyDictionary<int, PhysicalTable>> ExternalIn(
            Func<SchemaState> state,
            NamingConvention convention
        ) =>
            new(() =>
                PhysicalLowering.ExternalTablesOf(state(), convention).ToDictionary(x => x.Id)
            );
    }
}
