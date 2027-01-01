using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.SourceGeneration.Replay;

/// <summary>What the migrations give.</summary>
/// <param name="Final">The schema after the last one; only that of a replay without errors is complete.</param>
/// <param name="Steps">What was applied, in order: see <see cref="ReplayStep"/>.</param>
/// <param name="Diagnostics">
/// <c>ORM236</c>, <c>ORM237</c>, <c>ORM239</c> and the errors of a schema that the replay finds, the schema of the history among them;
/// those of the parser when a file is not valid, and then nothing was replayed.
/// </param>
internal sealed record ReplayResult(
    SchemaState Final,
    IReadOnlyList<ReplayStep> Steps,
    IReadOnlyList<DiagnosticInfo> Diagnostics
);

/// <summary>
/// Reads migrations in order into the schema they give, without a database (specs/031, FR-002). It is total: whatever
/// a set of files says, it gives diagnostics and does not throw.
/// </summary>
internal static class MigrationReplay
{
    // What says a limit that PostgreSQL alone has. A statement that does not fit says more than that, which SQLite
    // refuses too.
    private static readonly HashSet<DiagnosticDescriptor> LimitsOfPostgreSql =
    [
        DiagnosticDescriptors.NameCollision,
        DiagnosticDescriptors.StatementDoesNotFit,
        DiagnosticDescriptors.InvalidFunctionDeclaration,
        DiagnosticDescriptors.InvalidExtensionDeclaration,
        DiagnosticDescriptors.InvalidForeignKeyName,
        DiagnosticDescriptors.InvalidPolicyRole,
        DiagnosticDescriptors.TwoPolicyNames,
        DiagnosticDescriptors.TwoPoliciesOfOneName,
        DiagnosticDescriptors.UnindexableMember,
    ];

    /// <summary>
    /// The replay of files of which no project says where they run (077): as for every database, and what only
    /// one of them can hold as for it alone. With errors either way, they are told as for every database. What is over a
    /// limit of PostgreSQL proves nothing of SQLite, and is refused unless SQLite is known to be all there is (095).
    /// </summary>
    /// <param name="files">The migrations.</param>
    /// <param name="convention">How names are made.</param>
    /// <param name="isForSqlite">Whether a command is for SQLite, and no project says another database.</param>
    public static (ReplayResult Result, TargetDatabase Target) RunWhereverItHolds(
        IReadOnlyList<MigrationFile> files,
        NamingConvention convention,
        bool isForSqlite = false
    )
    {
        var every = Run(files, convention);

        if (!every.Diagnostics.Any(x => x.IsErrorBesidesTodo))
        {
            return (every, TargetDatabase.Every);
        }

        var isOverALimit =
            !isForSqlite && every.Diagnostics.Any(x => LimitsOfPostgreSql.Contains(x.Descriptor));

        TargetDatabase[] ones = isOverALimit
            ? [TargetDatabase.PostgreSql]
            : [TargetDatabase.PostgreSql, TargetDatabase.Sqlite];

        foreach (var target in ones)
        {
            var alone = Run(files, convention, target);

            if (!alone.Diagnostics.Any(x => x.IsErrorBesidesTodo))
            {
                return (alone, target);
            }
        }

        return (every, TargetDatabase.Every);
    }

    /// <summary>
    /// Replays <paramref name="files"/>, in the order of their numbers. It stops after the first migration that is
    /// refused: what is missing from the schema then would be told as errors of those after it.
    /// </summary>
    public static ReplayResult Run(
        IReadOnlyList<MigrationFile> files,
        NamingConvention convention,
        TargetDatabase target = TargetDatabase.Every
    )
    {
        files = [.. files.Select(x => x.For(target))];

        if (!files.All(x => x.IsValid))
        {
            return new ReplayResult(
                SchemaState.Empty,
                [],
                [.. files.SelectMany(x => x.Diagnostics)]
            );
        }

        var database = new ReplayedDatabase(convention, target);
        var rules = new ReplayedSchemaRules(database);
        var data = new DataStatementJudge(database, rules);
        var steps = new List<ReplayStep>();
        var diagnostics = files.SelectMany(Undecided).ToList();
        var state = SchemaState.Empty;
        var usesTheHistory = default(ChangeStatement);

        foreach (var file in files)
        {
            var migration = new ReplayedMigration(database, file.Path);

            foreach (var statement in file.Statements)
            {
                if (statement is DataStatement written)
                {
                    if (data.Judge(migration, written, state) is { } plan)
                    {
                        steps.Add(
                            new DataStep(file, written, plan.Terminal, state, plan.Unavailable)
                        );
                    }

                    continue;
                }

                var log = new StepLog(database, file, state);

                // A refused statement gives no step, though some of its changes were applied.
                var result = Apply(migration, statement, log);
                data.SchemaChanged();

                if (result is { } applied)
                {
                    steps.AddRange(log.StepsOf(applied));

                    var (modules, entities) = database.TakePlaced();

                    if (HistorySchemaRule.IsBrokenBy(database, modules, entities))
                    {
                        usesTheHistory ??= applied;
                    }
                }

                state = database.Snapshot();
            }

            if (!migration.IsRefused)
            {
                rules.Check(migration);
            }

            if (!migration.IsRefused && file.Statements.Count > 0)
            {
                ReplayedViewRules.Check(
                    migration,
                    state,
                    rules,
                    file.Statements[file.Statements.Count - 1]
                );
            }

            diagnostics.AddRange(migration.Diagnostics);

            if (migration.IsRefused)
            {
                break;
            }
        }

        // Applied here, so that no caller of a replay has to remember it.
        diagnostics.AddRange(HistorySchemaRule.Problems(usesTheHistory, diagnostics, target));

        return new ReplayResult(state, steps, diagnostics);
    }

    // The statement as applied, with its names in full, or null when it was refused.
    private static ChangeStatement? Apply(
        ReplayedMigration migration,
        ChangeStatement statement,
        StepLog log
    ) =>
        statement switch
        {
            ModuleScope scope => Enter(migration, scope),
            StructuralStatement structural => Change(migration, structural, log),
            Declare declare => Declared(migration, declare),
            _ => statement,
        };

    private static ModuleScope Enter(ReplayedMigration migration, ModuleScope statement)
    {
        migration.Scope = statement.Module.Name;

        return statement;
    }

    private static Declare Declared(ReplayedMigration migration, Declare statement)
    {
        migration.IsDeclared = true;

        var changes = statement
            .Changes.Select(x => Change(migration, x, log: null))
            .OfType<StructuralStatement>()
            .ToArray();

        migration.IsDeclared = false;

        return statement with
        {
            Changes = new EquatableArray<StructuralStatement>(changes),
        };
    }

    // The log takes the changes of an 'alter entity' one by one; a 'declare' is one step, and gives none.
    private static StructuralStatement? Change(
        ReplayedMigration migration,
        StructuralStatement statement,
        StepLog? log
    )
    {
        if (Qualified(migration, statement) is not { } named)
        {
            return null;
        }

        var qualified = named.WithLanguageCalls(migration.Database).WithOwnSessions();

        var applied = qualified switch
        {
            CreateExtension x => ExtensionStatements.Create(migration, x),
            AlterExtension x => ExtensionStatements.Alter(migration, x),
            KeepExtension x => ExtensionStatements.Keep(migration, x),
            RestoreExtension x => ExtensionStatements.Restore(migration, x),
            DropExtension x => ExtensionStatements.Drop(migration, x),
            CreateModule x => ModuleStatements.Create(migration, x),
            AlterModule x => ModuleStatements.Alter(migration, x),
            RenameModule x => ModuleStatements.Rename(migration, x),
            CreateSession x => SessionStatements.Create(migration, x),
            AlterSession x => SessionStatements.Alter(migration, x),
            DropSession x => SessionStatements.Drop(migration, x),
            CreateFunction x => FunctionStatements.Create(migration, x),
            AlterFunction x => FunctionStatements.Alter(migration, x),
            DropFunction x => FunctionStatements.Drop(migration, x),
            DeclareView x => ViewStatements.Declare(migration, x),
            DropView x => ViewStatements.Drop(migration, x),
            CreateEntity x => EntityStatements.Create(migration, x),
            AlterEntity x => EntityAlteration.Apply(migration, x, log),
            RenameEntity x => EntityStatements.Rename(migration, x),
            KeepDeclaration { Kind: DeclarationKind.Module } x => ModuleStatements.Keep(
                migration,
                x
            ),
            KeepDeclaration x => EntityStatements.Keep(migration, x),
            RestoreDeclaration { Kind: DeclarationKind.Module } x => ModuleStatements.Restore(
                migration,
                x
            ),
            RestoreDeclaration x => EntityStatements.Restore(migration, x),
            DropDeclaration { Kind: DeclarationKind.Module } x => ModuleStatements.Drop(
                migration,
                x
            ),
            DropDeclaration x => EntityStatements.Drop(migration, x),
            _ => throw new System.NotSupportedException(qualified.GetType().Name),
        };

        migration.JudgeLaterKeys();
        migration.Database.HoldPartColumns();

        return applied ? qualified : null;
    }

    // With the module in every name of an entity, as it is at this statement.
    private static StructuralStatement? Qualified(
        ReplayedMigration migration,
        StructuralStatement statement
    )
    {
        DeclarationName? Full(DeclarationName name) =>
            migration.ModuleNameOf(name) is { } module ? name with { Module = module } : null;

        return statement switch
        {
            CreateEntity x => Full(x.Entity) is { } name ? x with { Entity = name } : null,
            AlterEntity x => Full(x.Entity) is { } name ? x with { Entity = name } : null,
            DeclareView x => Full(x.View) is { } name ? x with { View = name } : null,
            DropView x => Full(x.View) is { } name ? x with { View = name } : null,
            // Without a module of its own, the new name stays in that of the old one.
            RenameEntity x => Full(x.From) is { } from
                ? x with
                {
                    From = from,
                    To = x.To with { Module = x.To.Module ?? from.Module },
                }
                : null,
            KeepDeclaration { Kind: DeclarationKind.Entity } x => Full(x.Name) is { } name
                ? x with
                {
                    Name = name,
                }
                : null,
            RestoreDeclaration { Kind: DeclarationKind.Entity } x => Full(x.Name) is { } name
                ? x with
                {
                    Name = name,
                }
                : null,
            DropDeclaration { Kind: DeclarationKind.Entity } x => Full(x.Name) is { } name
                ? x with
                {
                    Name = name,
                }
                : null,
            _ => statement,
        };
    }

    // ORM237 for each 'todo' of a file, wherever it stands: it does not change what the rest means.
    private static IEnumerable<DiagnosticInfo> Undecided(MigrationFile file) =>
        file.Statements.SelectMany(Undecided);

    private static IEnumerable<DiagnosticInfo> Undecided(ChangeStatement statement) =>
        statement switch
        {
            Todo todo => [Left(todo.Location)],
            Declare declare => declare
                .Changes.Cast<ChangeStatement>()
                .Concat(declare.Run)
                .SelectMany(Undecided),
            CreateEntity create => create.Members.SelectMany(Undecided),
            AlterEntity alter => alter.Changes.SelectMany(x =>
                x switch
                {
                    AddMember add => Undecided(add.Member),
                    AlterMember altered => Undecided(altered.Member),
                    RestoreMember restore => Undecided(restore.Member),
                    _ => [],
                }
            ),
            _ => [],
        };

    private static IEnumerable<DiagnosticInfo> Undecided(MigrationMember member) =>
        member.Fill is UndecidedFill fill ? [Left(fill.Location)] : [];

    private static DiagnosticInfo Left(LocationInfo location) =>
        new(DiagnosticDescriptors.UndecidedChange, location, new EquatableArray<string>([]));
}
